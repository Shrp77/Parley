using System.Globalization;
using Grpc.Core;
using Parley.Configuration;

namespace Parley.Mcp;

/// <summary>
/// This adapter's connections: one <see cref="BrokerLink"/> per project this machine's Agents registry includes the agent
/// in, kept in step with the registry while the adapter runs (SPEC.md §4.1.2).
/// </summary>
/// <remarks>
/// <para>
/// <b>One project's failure stays in that project.</b> A broker that is down, refuses the agent or has retired it stops
/// that connection, which says why, and the others carry on. Before, any of those ended the process, which was right when
/// one process was one project and is wrong when it is several. So is one that takes the connection and never answers:
/// each attach runs on its own and is bounded (<see cref="BrokerLink.AttachWithin"/>), the watch waits on none, and the
/// session is served after <see cref="StartupGrace"/> at most (review, round 11).
/// </para>
/// <para>
/// <b>The registry is looked at again every <see cref="LookEvery"/></b>, within FR-012's minute: a new inclusion connects,
/// a withdrawn one disconnects, and a changed one, a new address or a new line, is attached again. A registry that does not
/// read cleanly, because it is being saved, changes nothing, as the serve watcher's does, so nothing is disconnected on the
/// strength of a file somebody is halfway through writing. A project file that does not read holds back that project and
/// no other: a broken folder elsewhere under the projects directory stopped every change before (review, round 10).
/// </para>
/// <para>
/// <b>A changed project is attached again before its old link goes, and the old link goes only once every act that chose it
/// has finished.</b> Stopping first left the broker a moment with no session for the agent, and an attach into that moment
/// hands back every exchange the agent had collected and not answered, each time a line changed; closing a link under a call
/// cut the call off and told the agent nothing was sent when the broker had recorded it (review, round 10, PR #122).
/// </para>
/// <para>
/// <b>A name, once taken, is not looked at again.</b> A rename takes effect at the next start. A session that started with
/// no name, because its checkout was not enrolled yet or a person had its setup to put right, asks again at every look
/// (<see cref="ServerOptions.Again"/>), and takes the first name the registry gives it for the rest of the session (the
/// owner, 2026-12-01, exchange #68). Until then each look also refreshes what its tools say is wrong, so a person who fixes
/// half of a setup is told the half that is left.
/// </para>
/// <para>
/// <b>Unreachable is tried again at every look; a refusal every sixth look, a minute at <see cref="LookEvery"/>.</b> A
/// broker that is down comes back. A retirement or a name another repository holds refuses identically until a person acts,
/// and asking every few seconds says nothing new; but a person who reinstates the agent is told it rejoins, so it must, and
/// a minute is soon enough (review, round 10). One refused because a session in another folder still holds the agent is let in
/// at such a look, once that session has gone. A change to the inclusion tries again at once.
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

    private readonly TimeSpan _every;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Slot> _slots = new(StringComparer.Ordinal);
    private readonly List<BrokerLink> _retiring = [];
    private readonly List<Task> _attaches = [];
    private readonly List<Task> _closes = [];

    // Every link an attach made that is not closed yet, so Unowned can say whether each still has an owner. Under _gate.
    private readonly HashSet<BrokerLink> _made = [];
    private readonly CancellationTokenSource _cancellation = new();
    private Task _watch = Task.CompletedTask;
    private string? _collectedLastFrom;
    private int _disposed;

    // Replaced only while it has no name, and only by the watch: from unnamed to named once, or from one reason for having
    // no name to another. Read without the gate, as one reference.
    private ServerOptions _options;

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

        public string? Reason { get; set; } = $"Parley is still connecting to {target.Project}'s broker; try again in a few seconds";

        public BrokerLink? Link { get; set; }

        /// <summary>Gets or sets the link this slot took over, still serving acts until its replacement has attached.</summary>
        /// <remarks>
        /// Null, or the same link as <see cref="Link"/>: what a slot owns is that one link, and an attach that settles the
        /// slot replaces both in one step under the gate, so a look never sees an attach half-recorded (review, round 12).
        /// </remarks>
        public BrokerLink? Previous { get; set; }

        /// <summary>Gets or sets when the last attach ended, as <see cref="Environment.TickCount64"/>.</summary>
        /// <remarks>From the end, so a refusal that took long to come is still asked again a whole minute later (round 11).</remarks>
        public long Tried { get; set; }

        /// <summary>Gets or sets this project's attach, while one runs.</summary>
        public Task? Attaching { get; set; }

        /// <summary>Gets or sets a value indicating whether the link is the one from before a change, kept because the new one did not attach.</summary>
        /// <remarks>
        /// So the agent is never left with no session for a broker that was briefly out of reach, and the change is tried
        /// again at every look until it attaches (review, round 13).
        /// </remarks>
        public bool Behind { get; set; }
    }

    /// <summary>Gets how often a refused or retired project is asked again: every sixth look, a minute at <see cref="LookEvery"/>.</summary>
    private TimeSpan RetryRefusedEvery => _every * 6;

    /// <summary>Gets or sets what runs after an attach has recorded what became of it and before the attach ends.</summary>
    /// <remarks>A seam for tests, which hold an attach open there while they make the registry's next look.</remarks>
    internal Func<string, Task>? AfterAttach { get; set; }

    /// <summary>Looks at the registry once, as the watch does, and returns the attaches the look started.</summary>
    /// <returns>The attaches, or none when the registry did not read cleanly.</returns>
    /// <remarks>A seam for tests, which make looks one at a time with a watch that never looks on its own.</remarks>
    internal List<Task> LookOnce() => Read(Options, strict: true) is { } targets ? Apply(targets) : [];

    /// <summary>Every link an attach made that is not closed, not closing and not any project's.</summary>
    /// <returns>The links nothing will ever close: empty, always.</returns>
    /// <remarks>
    /// The invariant a look's handover and a withdrawal keep: every link is a project's, or closing, or closed, at every
    /// moment the gate is free (review, round 12, PR #122). A link in none of them holds the agent attached in a project
    /// for the life of the process.
    /// </remarks>
    internal IReadOnlyList<BrokerLink> Unowned()
    {
        lock (_gate)
        {
            return
            [
                .. _made.Where(link => !link.Closed
                    && !_retiring.Contains(link)
                    && !_slots.Values.Any(slot => ReferenceEquals(slot.Link, link) || ReferenceEquals(slot.Previous, link))),
            ];
        }
    }

    /// <summary>What a refusal says about when it is asked again.</summary>
    private string AskedAgain =>
        RetryRefusedEvery == TimeSpan.FromMinutes(1)
            ? "Parley asks again every minute"
            : string.Create(CultureInfo.InvariantCulture, $"Parley asks again every {RetryRefusedEvery.TotalSeconds:0.#} seconds");

    /// <summary>Gets who this adapter speaks for now: the options it started with, or the first that gave it a name.</summary>
    /// <remarks>
    /// Every tool reads the caller from here rather than from options of its own, so a session that takes its name after
    /// it started acts under that name and no other. Once it has a name this never changes.
    /// </remarks>
    public ServerOptions Options => Volatile.Read(ref _options);

    /// <summary>Gets the agent every link speaks for, or the default while the session has no name.</summary>
    public Core.AgentName Agent => Options.Agent;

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

    /// <summary>Gets what is waiting in each attached project, as of each broker's last notice, in project order.</summary>
    /// <remarks>
    /// Per project, so a wake-up notice says where the work is (SPEC.md §4.1.2) and a fall in one project cannot hide a
    /// rise in another. Counts and nothing more: no words from any message.
    /// </remarks>
    public IReadOnlyList<WaitingIn> WaitingByProject =>
    [
        .. Projects
            .Where(project => project.Link is not null)
            .Select(project => new WaitingIn(
                project.Project, project.Link!.Waiting.MessagesWaiting, project.Link.Waiting.ClosurePollsWaiting))
    ];

    /// <summary>Gets or sets the project the last collection that carried messages took them from.</summary>
    /// <remarks>
    /// So the next collection across projects starts after it, and a project with a steady stream of mail cannot keep
    /// another's waiting for good. Held here because the tools are built afresh for every call.
    /// </remarks>
    internal string? CollectedLastFrom
    {
        get => Volatile.Read(ref _collectedLastFrom);
        set => Volatile.Write(ref _collectedLastFrom, value);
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
    /// A seam for tests, which cannot wait ten seconds a look. A session with no name and nothing to read it again from
    /// watches nothing: it can never be named, so it can never be in a project.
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
            if (options.Again is not null)
            {
                links._watch = Task.Run(links.WatchAsync, CancellationToken.None);
            }

            return links;
        }

        if (Read(options, strict: false) is { } targets)
        {
            // Served once every project has attached or failed, or once the grace has passed, whichever is first: a broker
            // that takes the connection and never answers holds up its own project and not the session (review, round 11).
            var first = links.Apply(targets);

            _ = await Task.WhenAny(Task.WhenAll(first), Task.Delay(StartupGrace, cancellationToken)).ConfigureAwait(false);
        }

        links._watch = Task.Run(links.WatchAsync, CancellationToken.None);

        return links;
    }

    /// <summary>How long a start waits for its projects' first attaches before the session is served.</summary>
    /// <remarks>
    /// Three seconds: a broker that is down refuses at once and one that is up answers in milliseconds, so this is waited out
    /// only for a broker that is slow or silent, and a project still attaching then says so to the agent and attaches on
    /// its own. Before, the session waited for every project's attach, which nothing bounded (review, round 11, PR #122).
    /// </remarks>
    public static readonly TimeSpan StartupGrace = TimeSpan.FromSeconds(3);

    /// <summary>Reads which projects the registry includes this agent in, and where each is.</summary>
    /// <param name="options">Who, and where the registry and this machine's projects are.</param>
    /// <param name="strict">Whether an entry for this agent that does not read makes the whole read unclean.</param>
    /// <returns>One target per inclusion, or null when the registry did not read cleanly.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    /// <remarks>
    /// <para>
    /// Strict while watching, so an entry being saved changes nothing. Not strict at the start, so an entry somebody broke
    /// leaves the session in no project rather than waiting with nothing said.
    /// </para>
    /// <para>
    /// An inclusion with no address is found in this machine's own projects. One that is not there is <see cref="LinkState.Gone"/>,
    /// said once and not retried, as the spec's edge case for a removed or renamed project asks.
    /// </para>
    /// <para>
    /// <b>A project whose own file does not read is held back, and only it</b> (<see cref="LinkTarget.HeldBack"/>): it keeps
    /// whatever link it has, and says why when it has none. Before, anything left out of the projects directory, a folder
    /// that is not a project included, made the whole read unclean, and the adapter stopped following the registry for every
    /// project (review, round 10, PR #122).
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

        // The agent was moved, and this session is in the folder it left: it lets go of every project, so the one in the new
        // folder is let in and nothing takes the agent back here (SPEC.md §4.1.1). Not a process a node started.
        if (MovedAway(catalogue, options))
        {
            return targets;
        }

        var inclusions = catalogue.ProjectsOf(options.Identity);
        IReadOnlyList<Core.ProjectSettings> projects = [];
        string? leftOut = null;
        var listed = true;
        var root = options.Root;

        if (inclusions.Values.Any(inclusion => inclusion.Broker is null) && root is not null)
        {
            listed = ProjectManifest.TryRead(root, out projects, out leftOut);
        }

        foreach (var (project, inclusion) in inclusions)
        {
            var broker = inclusion.Broker
                ?? projects.FirstOrDefault(p => string.Equals(p.Name.Value, project, StringComparison.Ordinal))?.Endpoint;

            if (broker is not null)
            {
                targets[project] = new LinkTarget(project, broker, inclusion.Owns);
            }
            else if (root is not null && Unreadable(root, project, listed, leftOut) is { } unreadable)
            {
                targets[project] = new LinkTarget(
                    project, null, inclusion.Owns,
                    $"this machine's project {project} could not be read ({unreadable}); Parley reads it again at every look",
                    HeldBack: true);
            }
            else
            {
                targets[project] = new LinkTarget(
                    project, null, inclusion.Owns,
                    $"this machine has no project named {project}" +
                    (leftOut is { Length: > 0 } ? $" that it could read ({leftOut})" : string.Empty) +
                    "; a person names it again, or withdraws this agent from it");
            }
        }

        return targets;
    }

    /// <summary>Whether the registry has this session's agent in another folder than the session's.</summary>
    /// <param name="catalogue">The registry, read now.</param>
    /// <param name="options">Who, and the folder it was in when it took its name.</param>
    /// <returns>True when the registry names another folder; false when either is not known, or a node started it.</returns>
    /// <remarks>
    /// <para>
    /// Asked at every look and not only when the name is taken, because a folder can be moved under a running session.
    /// </para>
    /// <para>
    /// <b>Never true of a session a node started.</b> Its node replaces it once it is idle (SPEC.md §4.1.2). Letting go by
    /// itself, it did so in the middle of a turn: its Result was refused, and what it had collected was never answered.
    /// </para>
    /// </remarks>
    private static bool MovedAway(NodeCatalogue catalogue, ServerOptions options) =>
        options.LaunchToken is null
        && options.Workspace is { Length: > 0 } here
        && catalogue.WorkspaceFor(options.Identity) is { Length: > 0 } now
        && !LocalFolder.Same(now, here);

    /// <summary>Whether a session in no project is in none because its agent was moved to another folder.</summary>
    /// <param name="options">Who, and where the registry is.</param>
    /// <returns>True when the registry reads and says so.</returns>
    private static bool MovedAway(ServerOptions options)
    {
        try
        {
            return options.Registry is { } registry
                && NodeCatalogue.TryReadFrom(registry, out var catalogue, out _)
                && MovedAway(catalogue, options);
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Why one of this machine's projects could not be read, or null when it read or is not there.</summary>
    /// <param name="root">This machine's root.</param>
    /// <param name="project">The project's name, as the registry has it.</param>
    /// <param name="listed">Whether the projects directory could be listed.</param>
    /// <param name="problem">What listing it said.</param>
    /// <returns>Why, or null.</returns>
    /// <remarks>
    /// Its own file only: what is wrong with another folder is that folder's (review, round 10). A directory that cannot be
    /// listed at all holds back every project found in it, because none of them can be told apart from a removed one.
    /// </remarks>
    private static string? Unreadable(string root, string project, bool listed, string? problem)
    {
        if (!listed)
        {
            return problem ?? "the projects directory could not be listed";
        }

        if (!Core.ProjectName.TryCreate(project, out var name))
        {
            return null;
        }

        try
        {
            return !ProjectFolder.TryRead(root, name, out _, out var fault) && fault is { Length: > 0 } ? fault : null;
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return unreadable.Message;
        }
    }

    /// <summary>Holds one link that is already attached, as the only project, watching no registry.</summary>
    /// <param name="link">The link.</param>
    /// <param name="options">Who it speaks for.</param>
    /// <returns>Links holding that one.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <remarks>
    /// For tools bound to a link somebody else attached and will close, as tests bind them: the choice still goes through
    /// <see cref="Choose"/>, so the rule is the same one, and this never disposes the link.
    /// </remarks>
    internal static AdapterLinks Over(BrokerLink link, ServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(options);

        var links = new AdapterLinks(options, LookEvery);

        links._slots[link.Project] = new Slot(new LinkTarget(link.Project, null, null))
        {
            Link = link,
            State = LinkState.Attached,
            Reason = null,
        };

        return links;
    }

    /// <summary>Chooses the link an act goes through: the one link-choosing rule every tool uses (SPEC.md §4.1.2).</summary>
    /// <param name="project">The project the agent named, or null or blank when it named none.</param>
    /// <returns>The project and its link, or the refusal and why, naming the candidates.</returns>
    /// <remarks>
    /// <para>
    /// <b>Several projects and none named is refused, naming every one, and never guessed</b> (FR-009): exchange numbers,
    /// conversation identifiers and names repeat across projects, so nothing else an act carries can say which was meant.
    /// </para>
    /// <para>
    /// A project named that is not one of this agent's is refused listing its projects, which this agent was already shown;
    /// one whose link has stopped is refused with that project's reason, and the others are untouched (FR-010).
    /// Names compare ordinally, as a project's folder and the registry's key do.
    /// </para>
    /// </remarks>
    public LinkChoice Choose(string? project)
    {
        var options = Options;
        var projects = Projects;
        var names = projects.Select(each => each.Project).ToList();

        if (options.NotEnrolled is { } notEnrolled)
        {
            return new LinkChoice(null, null, "notenrolled", notEnrolled, names);
        }

        if (projects.Count == 0 && MovedAway(options))
        {
            return new LinkChoice(
                null, null, "moved",
                $"This agent was moved: this machine's Agents registry has it in another folder, not {options.Workspace}. So " +
                "this session is in no project. Close it, and open the agent in its new folder.",
                names);
        }

        if (projects.Count == 0)
        {
            return new LinkChoice(
                null, null, "noproject",
                "This checkout is enrolled on this machine and is in no project here. A person adds it to one with " +
                $"`parley enroll {options.Workspace ?? "<folder>"} --into <project>`, and this session connects within a " +
                "minute.",
                names);
        }

        ProjectLink chosen;

        if (string.IsNullOrWhiteSpace(project))
        {
            if (projects.Count > 1)
            {
                return new LinkChoice(
                    null, null, "projectrequired", "project is required: this agent is in " + Listed(names), names);
            }

            chosen = projects[0];
        }
        else if (projects.FirstOrDefault(each => string.Equals(each.Project, project, StringComparison.Ordinal)) is { } named)
        {
            chosen = named;
        }
        else
        {
            return new LinkChoice(
                null, null, "notyourproject",
                $"This agent is not in a project called {project} on this machine. It is in {Listed(names)}.",
                names);
        }

        string? reason;
        List<string> now;

        // Entered under the gate, while the link is still its project's: a link is retired only after it has left its slot,
        // so an act that chose it is always counted before the link can close (review, round 10, PR #122).
        lock (_gate)
        {
            if (_slots.TryGetValue(chosen.Project, out var slot))
            {
                if (slot.Link is { } link && link.Enter())
                {
                    return LinkChoice.Holding(chosen.Project, link, names);
                }

                reason = slot.Reason;
                now = names;
            }
            else
            {
                reason = null;
                now = [.. _slots.Keys.Order(StringComparer.Ordinal)];
            }
        }

        // Closing, which empties every slot: said as that, never as a withdrawal from a project the agent is still in
        // (review, round 21, PR #122).
        if (Volatile.Read(ref _disposed) != 0)
        {
            return new LinkChoice(
                chosen.Project, null, "projectstopped",
                $"Parley cannot act in {chosen.Project}: this session's connection to Parley is closing.", names);
        }

        // Withdrawn between the look at the projects and this one: said as a project that is not this agent's, with why, never
        // as a stop with nothing after the colon (review, round 11).
        return reason is null
            ? new LinkChoice(
                null, null, "notyourproject",
                $"This agent was taken out of {chosen.Project} on this machine just now." +
                (now.Count > 0 ? $" It is in {Listed(now)}." : " It is in no project here now."),
                now)
            : new LinkChoice(
                chosen.Project, null, "projectstopped", $"Parley cannot act in {chosen.Project}: {reason}.", names);
    }

    /// <summary>Chooses every project a collection or a listing reads (SPEC.md §4.1.2's two exceptions).</summary>
    /// <param name="project">The project the agent named, or null or blank to read every one.</param>
    /// <returns>
    /// One choice per project, in project order, each attached or saying why not; or the one choice <see cref="Choose"/>
    /// makes when a project was named, there is at most one, or the agent is in none.
    /// </returns>
    /// <remarks>
    /// Each project's choice is <see cref="Choose"/>'s own for that name, so there is still one rule. Disposing the result
    /// lets go of every link chosen.
    /// </remarks>
    public LinkChoices ChooseEach(string? project)
    {
        var names = Projects.Select(each => each.Project).ToList();

        return new LinkChoices(
            !string.IsNullOrWhiteSpace(project) || names.Count < 2 || Options.NotEnrolled is not null
                ? [Choose(project)]
                : [.. names.Select(Choose)]);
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

        // Attaches still under way end with the cancellation above, each within its own deadline at worst, and a link one
        // made after it is closed there (it finds the adapter disposing).
        Task[] attaching;

        lock (_gate)
        {
            attaching = [.. _attaches];
            _attaches.Clear();
        }

        // An attach records its own failure in its slot and does not throw; one that did must not stop the rest closing.
        await Task.WhenAll(attaching.Select(Quietly)).ConfigureAwait(false);

        List<BrokerLink> links;
        Task[] closing;

        // Every link, those still finishing acts for a project the registry moved on from included: the process is ending,
        // so nothing is left to finish them for.
        lock (_gate)
        {
            links =
            [
                .. _slots.Values.SelectMany(slot => new[] { slot.Link, slot.Previous }).OfType<BrokerLink>()
                    .Concat(_retiring).Distinct(),
            ];
            _slots.Clear();
            _retiring.Clear();
        }

        foreach (var link in links)
        {
            await StopAsync(link).ConfigureAwait(false);
        }

        // And every close already under way, which closing its link above lets finish (review, round 12).
        lock (_gate)
        {
            closing = [.. _closes];
            _closes.Clear();
            _made.Clear();
        }

        await Task.WhenAll(closing.Select(Quietly)).ConfigureAwait(false);

        _cancellation.Dispose();
    }

    /// <summary>Waits for a task, whatever became of it.</summary>
    /// <param name="task">The task.</param>
    /// <returns>A task that completes when it has, and never faults.</returns>
    private static async Task Quietly(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception ended) when (ended is not OutOfMemoryException)
        {
            // Its project's, and already said there; the adapter is closing.
        }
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

            if (!Named())
            {
                continue;
            }

            IReadOnlyDictionary<string, LinkTarget>? targets;

            try
            {
                targets = Read(Options, strict: true);
            }
            catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // Said by every command a person runs against the file. Said here every few seconds, it would be noise, and
                // nothing is stopped on the strength of it.
                targets = null;
            }

            if (targets is not null)
            {
                // Not awaited: each project attaches on its own, so this look, and the next, wait on none of them.
                _ = Apply(targets);
            }
        }
    }

    /// <summary>Whether this session has a name, asking again for one when it has none.</summary>
    /// <returns>True when it has a name, now or from before.</returns>
    /// <remarks>
    /// <para>
    /// <b>Asked only while there is no name, and the first name is kept</b> (decision 3, 2026-12-01): a rename after that
    /// takes effect at the next start, as one before the first turn always did. Only this loop replaces the options, so two
    /// answers never race.
    /// </para>
    /// <para>
    /// A read that throws is a refusal a start would have made, such as an entry that now sets the registry's location. It
    /// is said in place of the old reason and the session stays unnamed: the process's environment came from the entry as
    /// it was when the client started it, so nothing the file says now could make this process trustworthy.
    /// </para>
    /// </remarks>
    private bool Named()
    {
        var current = Options;

        if (current.NotEnrolled is null)
        {
            return true;
        }

        if (current.Again is not { } again)
        {
            return false;
        }

        ServerOptions fresh;

        try
        {
            fresh = again();
        }
        catch (InvalidOperationException refused)
        {
            fresh = current with { NotEnrolled = refused.Message };
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            // A file between two writes. The next look reads it again.
            return false;
        }

        Volatile.Write(ref _options, fresh);

        return fresh.NotEnrolled is null;
    }

    /// <summary>Brings the links in step with what the registry says now.</summary>
    /// <param name="targets">One target per inclusion.</param>
    /// <returns>The attaches this started, one per new, changed or retried project, each running on its own.</returns>
    /// <remarks>
    /// <para>
    /// Called only from the start and then from the one watch loop, so two never run at once. <b>It waits on no attach</b>:
    /// a broker that takes the connection and never answers held up every project's changes, and the session's start, for as
    /// long as it took (review, round 11, PR #122). A project still attaching is not started again until that attach ends.
    /// </para>
    /// <para>
    /// <b>A changed project keeps acting through its old link until the new one has attached</b>, and the old one then
    /// retires (<see cref="BrokerLink.CloseWhenIdleAsync"/>). The broker holds two sessions for the agent for that moment, which it
    /// allows (SPEC.md §14), and so never sees the agent with none: an attach with no session beside it hands back every
    /// exchange the agent collected and has not answered (review, round 10, PR #122).
    /// </para>
    /// </remarks>
    private List<Task> Apply(IReadOnlyDictionary<string, LinkTarget> targets)
    {
        var started = new List<Task>();
        var now = Environment.TickCount64;
        var token = _cancellation.Token;

        lock (_gate)
        {
            foreach (var project in _slots.Keys.Where(project => !targets.ContainsKey(project)).ToList())
            {
                var gone = _slots[project];

                // Everything it owns goes to closing in this one step, so an attach still under way for it finds nothing
                // left to close, and nothing is left to nobody (review, round 12).
                LetGo(gone);
                _slots.Remove(project);
            }

            foreach (var (project, target) in targets)
            {
                _slots.TryGetValue(project, out var held);

                // Its own file did not read: what it has, it keeps, until a look reads it (review, round 10).
                if (held is not null && target.HeldBack)
                {
                    continue;
                }

                if (held is not null && held.Target == target)
                {
                    var due = held.State == LinkState.Unreachable
                        || held.Behind
                        || (held.State is LinkState.Retired or LinkState.Refused
                            && now - held.Tried >= (long)RetryRefusedEvery.TotalMilliseconds);

                    if (due && held.Attaching is not { IsCompleted: false })
                    {
                        started.Add(Start(held, token));
                    }

                    continue;
                }

                // The link serving the project goes on serving until this attach ends, handed over whole: the old slot keeps
                // nothing, so an unfinished attach on it finds itself replaced and closes only what it made. A slot owns one
                // link (Previous is null or the same), settled in one step, so what is handed is never stale (round 12).
                var serving = held?.Link;
                var slot = serving is not null
                    ? new Slot(target) { Link = serving, Previous = serving, State = LinkState.Attached, Reason = null }
                    : new Slot(target);

                if (held is not null)
                {
                    if (held.Previous is { } stray && !ReferenceEquals(stray, serving))
                    {
                        CloseWhenIdle(stray);
                    }

                    held.Link = null;
                    held.Previous = null;
                }

                _slots[project] = slot;
                started.Add(Start(slot, token));
            }
        }

        return started;
    }

    /// <summary>Sends every link a slot owns to closing and leaves it owning none. Called under <see cref="_gate"/>.</summary>
    /// <param name="slot">The slot.</param>
    private void LetGo(Slot slot)
    {
        foreach (var link in new[] { slot.Link, slot.Previous }.OfType<BrokerLink>().Distinct())
        {
            CloseWhenIdle(link);
        }

        slot.Link = null;
        slot.Previous = null;
    }

    /// <summary>Starts one project's attach on its own. Called under <see cref="_gate"/>.</summary>
    /// <param name="slot">The project.</param>
    /// <param name="cancellationToken">Ends the attach when the adapter is disposed.</param>
    /// <returns>The attach.</returns>
    private Task Start(Slot slot, CancellationToken cancellationToken)
    {
        var attach = Task.Run(() => ConnectAsync(slot, cancellationToken), CancellationToken.None);

        slot.Attaching = attach;
        _ = _attaches.RemoveAll(task => task.IsCompleted);
        _attaches.Add(attach);

        return attach;
    }

    /// <summary>Attaches one project, and records what became of it.</summary>
    /// <param name="slot">The project.</param>
    /// <param name="cancellationToken">Cancels the attach.</param>
    /// <returns>A task that completes when the attach succeeded or was refused.</returns>
    /// <remarks>
    /// A slot that took over a changed project's link keeps it serving through the attach, and it retires once the attach
    /// has succeeded or failed, so acts in the project never meet a moment with no link (review, round 10).
    /// </remarks>
    private async Task ConnectAsync(Slot slot, CancellationToken cancellationToken)
    {
        try
        {
            await AttachAsync(slot, cancellationToken).ConfigureAwait(false);

            if (AfterAttach is { } pause)
            {
                await pause(slot.Target.Project).ConfigureAwait(false);
            }
        }
        finally
        {
            lock (_gate)
            {
                slot.Tried = Environment.TickCount64;

                // Still holding the link it took over, and not kept on purpose, only when the attach ended without recording
                // anything (the adapter closing): that link is the project's no longer.
                if (slot.Previous is not null && !slot.Behind)
                {
                    LetGo(slot);
                    slot.State = LinkState.Unreachable;
                    slot.Reason = $"Parley is still connecting to {slot.Target.Project}'s broker; try again in a few seconds";
                }
            }
        }
    }

    /// <summary>Tries the attach and records what became of it.</summary>
    /// <param name="slot">The project.</param>
    /// <param name="cancellationToken">Cancels the attach.</param>
    /// <returns>A task that completes when the attach succeeded or was refused.</returns>
    private async Task AttachAsync(Slot slot, CancellationToken cancellationToken)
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
            link = await BrokerLink.StartAsync(Options, target, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The adapter is closing.
            return;
        }
        catch (RpcException cancelled) when (cancelled.StatusCode == StatusCode.Cancelled && cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (BrokerSilentException silent)
        {
            Record(slot, LinkState.Unreachable,
                $"{silent.Message}; Parley tries again every " +
                string.Create(CultureInfo.InvariantCulture, $"{_every.TotalSeconds:0} seconds"));

            return;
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
            Record(slot, LinkState.Retired, $"this agent is retired in {target.Project}; a person reinstates it there, and {AskedAgain}");

            return;
        }
        catch (RpcException lost) when (BrokerLink.IsTransport(lost))
        {
            // The connection failing is not the broker's word on the agent: tried again at the next look (review, round 13).
            Record(slot, LinkState.Unreachable,
                $"the connection to {target.Project}'s broker at {target.Broker} failed ({lost.Status.Detail}); Parley tries " +
                "again every " + string.Create(CultureInfo.InvariantCulture, $"{_every.TotalSeconds:0} seconds"));

            return;
        }
        catch (RpcException refused)
        {
            Record(slot, LinkState.Refused, $"{target.Project}'s broker refused this agent: {refused.Status.Detail}; {AskedAgain}");

            return;
        }
        catch (InvalidOperationException refused)
        {
            Record(slot, LinkState.Refused, $"{target.Project}'s broker refused this agent: {refused.Message}; {AskedAgain}");

            return;
        }
        catch (Exception unexpected) when (unexpected is not OutOfMemoryException)
        {
            // Said and tried again at the next look, never left saying it is still connecting (review, round 12).
            Record(slot, LinkState.Unreachable,
                $"Parley could not attach to {target.Project}'s broker at {target.Broker}: {unexpected.Message}; it tries " +
                "again every " + string.Create(CultureInfo.InvariantCulture, $"{_every.TotalSeconds:0} seconds"));

            return;
        }

        link.NoticeReceived += OnNotice;
        link.Collected += OnCollected;
        link.Ended += OnEnded;

        lock (_gate)
        {
            _made.Add(link);

            // Still the project's current slot, and nobody is disposing: otherwise the registry moved on during the attach.
            var kept = _disposed == 0 && _slots.TryGetValue(target.Project, out var current) && ReferenceEquals(current, slot);

            if (!kept)
            {
                CloseWhenIdle(link);
            }
            else if (link.Stopped is { } stopped)
            {
                // Refused on a re-attach before it was recorded here, so OnEnded found nothing to stop.
                CloseWhenIdle(link);
                Settle(slot, null, link.StoppedRetired ? LinkState.Retired : LinkState.Refused, $"{stopped}; {AskedAgain}");
            }
            else
            {
                Settle(slot, link, LinkState.Attached, null);
            }
        }
    }

    /// <summary>Records a project that is not attached, when it is still the project's current slot.</summary>
    /// <param name="slot">The project.</param>
    /// <param name="state">What became of it.</param>
    /// <param name="reason">What to tell the agent.</param>
    /// <remarks>
    /// A changed project whose new attach found its broker out of reach keeps the link it had, still attached, and tries the
    /// change again at the next look: SPEC.md §4.1.2's agent is never left with no session there (review, round 13). A
    /// refusal or a retirement is the broker's word on the agent, and the old link goes with it.
    /// </remarks>
    private void Record(Slot slot, LinkState state, string reason)
    {
        lock (_gate)
        {
            if (state == LinkState.Unreachable && slot.Previous is { } serving && ReferenceEquals(slot.Link, serving))
            {
                slot.Behind = true;

                return;
            }

            Settle(slot, null, state, reason);
        }
    }

    /// <summary>Records what an attach came to, and lets go of the link it took over, in one step. Under <see cref="_gate"/>.</summary>
    /// <param name="slot">The project.</param>
    /// <param name="link">Its link now, or null.</param>
    /// <param name="state">What became of it.</param>
    /// <param name="reason">What to tell the agent, or null when it is attached.</param>
    /// <remarks>
    /// <b>One step</b>, so a look never finds a slot holding its new link beside the stale one it took over: a withdrawal there
    /// closed the new link and left the old one attached for the life of the process, and a change handed over the stale
    /// one (review, round 12, PR #122).
    /// </remarks>
    private void Settle(Slot slot, BrokerLink? link, LinkState state, string? reason)
    {
        if (slot.Previous is { } previous && !ReferenceEquals(previous, link))
        {
            CloseWhenIdle(previous);
        }

        slot.Previous = null;
        slot.Behind = false;
        slot.Link = link;
        slot.State = state;
        slot.Reason = reason;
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
                // The link it owns, as Link and as the Previous an attach under way took over: neither is kept.
                slot.Previous = null;
                slot.Behind = false;
                slot.Link = null;
                slot.State = link.StoppedRetired ? LinkState.Retired : LinkState.Refused;
                slot.Reason = $"{link.Stopped}; {AskedAgain}";
                slot.Tried = Environment.TickCount64;
            }

            // Closing it waits for the link's own pump, which is running this, so the close runs on another thread; it is
            // closing from here on, so it is owned at every moment.
            CloseWhenIdle(link);
        }
    }

    private void OnNotice(object? sender, EventArgs e) => NoticeReceived?.Invoke(sender, e);

    private void OnCollected(object? sender, EventArgs e) => Collected?.Invoke(sender, e);

    /// <summary>Unhooks one link the registry has moved on from, and closes it once every act that chose it has finished.</summary>
    /// <param name="link">The link, already out of its slot, so no act can choose it again.</param>
    /// <remarks>
    /// Not awaited, so one slow act holds up nothing but its own link: the watch goes on following the registry. The link is
    /// kept until it has closed, so disposing the adapter can close it at once.
    /// </remarks>
    private void CloseWhenIdle(BrokerLink link)
    {
        link.NoticeReceived -= OnNotice;
        link.Collected -= OnCollected;
        link.Ended -= OnEnded;

        // Under the gate, which callers may already hold (it is re-entrant), so the link is closing in the same step that it
        // stops being a project's.
        lock (_gate)
        {
            if (_retiring.Contains(link))
            {
                return;
            }

            _ = _closes.RemoveAll(task => task.IsCompleted);

            if (_disposed != 0)
            {
                // The adapter is closing and has already gathered its links: this one closes now, with them.
                _closes.Add(Task.Run(() => link.DisposeAsync().AsTask(), CancellationToken.None));

                return;
            }

            _retiring.Add(link);
            _closes.Add(Task.Run(
                async () =>
                {
                    await link.CloseWhenIdleAsync().ConfigureAwait(false);

                    lock (_gate)
                    {
                        _ = _retiring.Remove(link);
                        _ = _made.Remove(link);
                    }
                },
                CancellationToken.None));
        }
    }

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
