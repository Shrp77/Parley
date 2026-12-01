using System.Globalization;
using Grpc.Core;
using Parley.Configuration;
using Wire = Parley.Transport;

namespace Parley.Mcp;

/// <summary>
/// This adapter's connections: one <see cref="BrokerLink"/> per project this machine's Agents registry includes the agent
/// in, kept in step with the registry while the adapter runs (SPEC.md §4.1.2).
/// </summary>
/// <remarks>
/// <para>
/// <b>One project's failure stays in that project.</b> A broker that is down, refuses the agent or has retired it stops
/// that connection, which says why, and the others carry on. Before, any of those ended the process, which was right when
/// one process was one project and is wrong when it is several.
/// </para>
/// <para>
/// <b>The registry is looked at again every <see cref="LookEvery"/></b>, within FR-012's minute: a new inclusion connects,
/// a withdrawn one disconnects, and a changed one, a new address or a new line, is attached again. A read that is not clean,
/// a registry being saved or a project file being replaced, changes nothing, as the serve watcher's does, so nothing is
/// disconnected on the strength of a file somebody is halfway through writing.
/// </para>
/// <para>
/// <b>The name is not looked at again.</b> It was read once (<see cref="ServerOptions"/>), and a rename takes effect at the
/// next start. A checkout that had no name when it started stays without one, since what it would be called was not known
/// before its first turn.
/// </para>
/// <para>
/// <b>Unreachable is tried again at every look; a refusal is not.</b> A broker that is down comes back. A retirement or a
/// name another repository holds refuses identically until a person acts, and asking again every few seconds says nothing
/// new; a change to the inclusion, or a new session, tries again.
/// </para>
/// </remarks>
public sealed class AdapterLinks : IAsyncDisposable
{
    /// <summary>How often the registry is looked at again.</summary>
    /// <remarks>
    /// Ten seconds: well inside the minute FR-012 allows, and reading one small file and a project file or two that often
    /// costs nothing worth measuring. Shorter would mostly re-read files nobody changed.
    /// </remarks>
    public static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(10);

    private readonly ServerOptions _options;
    private readonly TimeSpan _every;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Slot> _slots = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _cancellation = new();
    private Task _watch = Task.CompletedTask;
    private int _disposed;

    private AdapterLinks(ServerOptions options, TimeSpan every)
    {
        _options = options;
        _every = every;
    }

    /// <summary>One project's connection, mutable under <see cref="_gate"/>.</summary>
    private sealed class Slot(LinkTarget target)
    {
        public LinkTarget Target { get; } = target;

        public LinkState State { get; set; } = LinkState.Unreachable;

        public string? Reason { get; set; } = "not attached yet";

        public BrokerLink? Link { get; set; }
    }

    /// <summary>Gets the agent every link speaks for.</summary>
    public Core.AgentName Agent => _options.Agent;

    /// <summary>Raised when any link's broker sends a notice; the sender is that <see cref="BrokerLink"/>.</summary>
    public event EventHandler? NoticeReceived;

    /// <summary>Raised when any link has recorded a collection; the sender is that <see cref="BrokerLink"/>.</summary>
    public event EventHandler? Collected;

    /// <summary>Gets every project this agent is included in here, and what became of its connection.</summary>
    public IReadOnlyList<ProjectLink> Projects
    {
        get
        {
            lock (_gate)
            {
                return
                [
                    .. _slots.Values
                        .OrderBy(slot => slot.Target.Project, StringComparer.Ordinal)
                        .Select(slot => new ProjectLink(slot.Target.Project, slot.State, slot.Reason, slot.Link))
                ];
            }
        }
    }

    /// <summary>Gets what is waiting across every attached project, as of each broker's last notice.</summary>
    /// <remarks>
    /// Summed, for the wake-up notice until it counts per project (feature 034, T026). A count and nothing more: no words
    /// from any message.
    /// </remarks>
    public Wire.Notice Waiting
    {
        get
        {
            var total = new Wire.Notice();

            foreach (var link in Projects.Select(project => project.Link).OfType<BrokerLink>())
            {
                var waiting = link.Waiting;

                total.MessagesWaiting += waiting.MessagesWaiting;
                total.ClosurePollsWaiting += waiting.ClosurePollsWaiting;
                total.FileNoticesWaiting += waiting.FileNoticesWaiting;
                total.RoadmapNoticesWaiting += waiting.RoadmapNoticesWaiting;
            }

            return total;
        }
    }

    /// <summary>Connects to every project the registry includes this agent in, and starts watching the registry.</summary>
    /// <param name="options">Who this adapter speaks for, and where the registry and this machine's projects are.</param>
    /// <param name="cancellationToken">Cancels the first attaches.</param>
    /// <returns>The links, whatever became of each.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    /// <remarks>Never throws for one project's failure: each says why in <see cref="Projects"/>.</remarks>
    public static Task<AdapterLinks> StartAsync(ServerOptions options, CancellationToken cancellationToken = default) =>
        StartAsync(options, LookEvery, cancellationToken);

    /// <summary>As <see cref="StartAsync(ServerOptions, CancellationToken)"/>, looking at the registry as often as given.</summary>
    /// <param name="options">Who this adapter speaks for.</param>
    /// <param name="every">How often to look at the registry again.</param>
    /// <param name="cancellationToken">Cancels the first attaches.</param>
    /// <returns>The links.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="every"/> is not positive.</exception>
    /// <remarks>
    /// A seam for tests, which cannot wait ten seconds a look. A checkout with no name watches nothing, for the reason the
    /// class gives.
    /// </remarks>
    public static async Task<AdapterLinks> StartAsync(
        ServerOptions options,
        TimeSpan every,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(every, TimeSpan.Zero);

        var links = new AdapterLinks(options, every);

        if (options.NotEnrolled is not null)
        {
            return links;
        }

        if (Read(options, strict: false) is { } targets)
        {
            await links.ApplyAsync(targets, cancellationToken).ConfigureAwait(false);
        }

        links._watch = Task.Run(links.WatchAsync, CancellationToken.None);

        return links;
    }

    /// <summary>Reads which projects the registry includes this agent in, and where each is.</summary>
    /// <param name="options">Who, and where the registry and this machine's projects are.</param>
    /// <param name="strict">Whether anything left out of a read makes the whole read unclean.</param>
    /// <returns>One target per inclusion, or null when the read was not clean.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    /// <remarks>
    /// <para>
    /// Strict while watching, so a file being saved changes nothing. Not strict at the start, so a project file somebody
    /// broke is reported as that project's problem rather than leaving every project unconnected with nothing said.
    /// </para>
    /// <para>
    /// An inclusion with no address is found in this machine's own projects. One that is not there is <see cref="LinkState.Gone"/>,
    /// said once and not retried, as the spec's edge case for a removed or renamed project asks.
    /// </para>
    /// </remarks>
    public static IReadOnlyDictionary<string, LinkTarget>? Read(ServerOptions options, bool strict)
    {
        ArgumentNullException.ThrowIfNull(options);

        var targets = new Dictionary<string, LinkTarget>(StringComparer.Ordinal);

        if (options.NotEnrolled is not null || options.Registry is not { } registry || !options.Identity.Known)
        {
            return targets;
        }

        if (!NodeCatalogue.TryReadFrom(registry, out var catalogue, out _))
        {
            return null;
        }

        // An entry made unusable is a hand edit, likely mid-way. Changing nothing waits for it to read again.
        if (catalogue.ProblemOf(options.Identity) is not null)
        {
            return strict ? null : targets;
        }

        var inclusions = catalogue.ProjectsOf(options.Identity);
        IReadOnlyList<Core.ProjectSettings> projects = [];
        string? leftOut = null;

        if (inclusions.Values.Any(inclusion => inclusion.Broker is null) && options.Root is { } root)
        {
            var readable = ProjectManifest.TryRead(root, out projects, out leftOut);

            if (strict && (!readable || leftOut is { Length: > 0 }))
            {
                return null;
            }
        }

        foreach (var (project, inclusion) in inclusions)
        {
            var broker = inclusion.Broker
                ?? projects.FirstOrDefault(p => string.Equals(p.Name.Value, project, StringComparison.Ordinal))?.Endpoint;

            targets[project] = broker is not null
                ? new LinkTarget(project, broker, inclusion.Owns)
                : new LinkTarget(
                    project, null, inclusion.Owns,
                    $"this machine has no project named {project}" +
                    (leftOut is { Length: > 0 } ? $" that it could read ({leftOut})" : string.Empty) +
                    "; a person names it again, or withdraws this agent from it");
        }

        return targets;
    }

    /// <summary>Chooses the one link an act goes through, while the tools take no project (until feature 034, T025).</summary>
    /// <param name="link">The link, when this returns true.</param>
    /// <param name="why">Why there is none to choose, in words for the agent, when this returns false.</param>
    /// <returns>True when this agent is in exactly one project here and attached there.</returns>
    /// <remarks>
    /// <b>Several projects refuse, naming them, and never pick one</b> (FR-009): exchange numbers and names repeat across
    /// projects, so nothing an act carries can say which was meant.
    /// </remarks>
    public bool TryChoose(out BrokerLink link, out string why)
    {
        link = null!;

        if (_options.NotEnrolled is { } notEnrolled)
        {
            why = notEnrolled;

            return false;
        }

        var projects = Projects;

        switch (projects.Count)
        {
            case 0:
                why = "This checkout is enrolled on this machine and is in no project here. A person adds it to one with " +
                      $"`parley enroll {_options.Workspace ?? "<folder>"} --into <project>`, and this session connects " +
                      "within a minute.";

                return false;
            case 1 when projects[0].Link is { } only:
                link = only;
                why = string.Empty;

                return true;
            case 1:
                why = $"Parley cannot act in {projects[0].Project}: {projects[0].Reason}.";

                return false;
            default:
                why = "project is required: this agent is in " + Listed(projects.Select(project => project.Project));

                return false;
        }
    }

    /// <summary>Stops every link and the watch.</summary>
    /// <returns>A task that completes when every broker has been told this agent has gone.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        await _cancellation.CancelAsync().ConfigureAwait(false);

        try
        {
            await _watch.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected: the watch was cancelled above.
        }

        List<BrokerLink> links;

        lock (_gate)
        {
            links = [.. _slots.Values.Select(slot => slot.Link).OfType<BrokerLink>()];
            _slots.Clear();
        }

        foreach (var link in links)
        {
            await StopAsync(link).ConfigureAwait(false);
        }

        _cancellation.Dispose();
    }

    /// <summary>Joins project names as a person would write them.</summary>
    /// <param name="names">The names, in order.</param>
    /// <returns><c>acme</c>, <c>acme and beta</c>, or <c>acme, beta and gamma</c>.</returns>
    private static string Listed(IEnumerable<string> names)
    {
        var all = names.ToList();

        return all.Count < 2
            ? string.Concat(all)
            : string.Join(", ", all.Take(all.Count - 1)) + " and " + all[^1];
    }

    /// <summary>Looks at the registry every <see cref="_every"/> until disposed.</summary>
    private async Task WatchAsync()
    {
        var token = _cancellation.Token;

        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_every, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            IReadOnlyDictionary<string, LinkTarget>? targets;

            try
            {
                targets = Read(_options, strict: true);
            }
            catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // Said by every command a person runs against the file. Said here every few seconds, it would be noise, and
                // nothing is stopped on the strength of it.
                targets = null;
            }

            if (targets is null)
            {
                continue;
            }

            try
            {
                await ApplyAsync(targets, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Brings the links in step with what the registry says now.</summary>
    /// <param name="targets">One target per inclusion.</param>
    /// <param name="cancellationToken">Cancels the attaches.</param>
    /// <returns>A task that completes when every new or changed project has been tried.</returns>
    /// <remarks>
    /// Called only from the start and then from the one watch loop, so two never run at once. A changed project's old link
    /// is stopped before its new one attaches, so the broker never holds two sessions for one adapter.
    /// </remarks>
    private async Task ApplyAsync(IReadOnlyDictionary<string, LinkTarget> targets, CancellationToken cancellationToken)
    {
        var stopping = new List<BrokerLink>();
        var connecting = new List<Slot>();

        lock (_gate)
        {
            foreach (var project in _slots.Keys.Where(project => !targets.ContainsKey(project)).ToList())
            {
                if (_slots[project].Link is { } withdrawn)
                {
                    stopping.Add(withdrawn);
                }

                _slots.Remove(project);
            }

            foreach (var (project, target) in targets)
            {
                if (_slots.TryGetValue(project, out var held) && held.Target == target)
                {
                    if (held.State == LinkState.Unreachable)
                    {
                        connecting.Add(held);
                    }

                    continue;
                }

                if (held?.Link is { } changed)
                {
                    stopping.Add(changed);
                }

                var slot = new Slot(target);

                _slots[project] = slot;
                connecting.Add(slot);
            }
        }

        foreach (var link in stopping)
        {
            await StopAsync(link).ConfigureAwait(false);
        }

        await Task.WhenAll(connecting.Select(slot => ConnectAsync(slot, cancellationToken))).ConfigureAwait(false);
    }

    /// <summary>Attaches one project, and records what became of it.</summary>
    /// <param name="slot">The project.</param>
    /// <param name="cancellationToken">Cancels the attach.</param>
    /// <returns>A task that completes when the attach succeeded or was refused.</returns>
    private async Task ConnectAsync(Slot slot, CancellationToken cancellationToken)
    {
        var target = slot.Target;

        if (target.Broker is null)
        {
            Record(slot, LinkState.Gone, target.Gone ?? $"this machine has no address for {target.Project}");

            return;
        }

        BrokerLink link;

        try
        {
            link = await BrokerLink.StartAsync(_options, target, cancellationToken).ConfigureAwait(false);
        }
        catch (BrokerUnreachableException)
        {
            Record(slot, LinkState.Unreachable,
                $"{target.Project}'s broker cannot be reached at {target.Broker}; Parley tries again every " +
                string.Create(CultureInfo.InvariantCulture, $"{_every.TotalSeconds:0} seconds"));

            return;
        }
        catch (AgentRetiredException)
        {
            Record(slot, LinkState.Retired, $"this agent is retired in {target.Project}; a person reinstates it there");

            return;
        }
        catch (RpcException refused)
        {
            Record(slot, LinkState.Refused, $"{target.Project}'s broker refused this agent: {refused.Status.Detail}");

            return;
        }
        catch (InvalidOperationException refused)
        {
            Record(slot, LinkState.Refused, $"{target.Project}'s broker refused this agent: {refused.Message}");

            return;
        }

        link.NoticeReceived += OnNotice;
        link.Collected += OnCollected;
        link.Ended += OnEnded;

        bool kept;

        lock (_gate)
        {
            // Still the project's current slot, and nobody is disposing: otherwise the registry moved on during the attach.
            kept = _disposed == 0 && _slots.TryGetValue(target.Project, out var current) && ReferenceEquals(current, slot);

            // Refused on a re-attach before it was recorded here, so OnEnded found nothing to stop.
            if (kept && link.Stopped is { } stopped)
            {
                slot.State = link.StoppedRetired ? LinkState.Retired : LinkState.Refused;
                slot.Reason = stopped;
                kept = false;
            }
            else if (kept)
            {
                slot.Link = link;
                slot.State = LinkState.Attached;
                slot.Reason = null;
            }
        }

        if (!kept)
        {
            await StopAsync(link).ConfigureAwait(false);
        }
    }

    /// <summary>Records a project that is not attached, when it is still the project's current slot.</summary>
    /// <param name="slot">The project.</param>
    /// <param name="state">What became of it.</param>
    /// <param name="reason">What to tell the agent.</param>
    private void Record(Slot slot, LinkState state, string reason)
    {
        lock (_gate)
        {
            slot.Link = null;
            slot.State = state;
            slot.Reason = reason;
        }
    }

    /// <summary>Stops one project whose link the broker refused to re-attach (SPEC.md §4.1.2), and only that one.</summary>
    /// <param name="sender">The link.</param>
    /// <param name="e">Nothing.</param>
    private void OnEnded(object? sender, EventArgs e)
    {
        if (sender is not BrokerLink link)
        {
            return;
        }

        lock (_gate)
        {
            if (_slots.TryGetValue(link.Project, out var slot) && ReferenceEquals(slot.Link, link))
            {
                slot.Link = null;
                slot.State = link.StoppedRetired ? LinkState.Retired : LinkState.Refused;
                slot.Reason = link.Stopped;
            }
        }

        // Not awaited: this runs on the link's own pump, which disposing waits for.
        _ = Task.Run(() => StopAsync(link), CancellationToken.None);
    }

    private void OnNotice(object? sender, EventArgs e) => NoticeReceived?.Invoke(sender, e);

    private void OnCollected(object? sender, EventArgs e) => Collected?.Invoke(sender, e);

    /// <summary>Unhooks and disposes one link, which tells its broker this agent has gone there.</summary>
    /// <param name="link">The link.</param>
    /// <returns>A task that completes when it is closed.</returns>
    private async Task StopAsync(BrokerLink link)
    {
        link.NoticeReceived -= OnNotice;
        link.Collected -= OnCollected;
        link.Ended -= OnEnded;

        await link.DisposeAsync().ConfigureAwait(false);
    }
}
