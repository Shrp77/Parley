using Parley.Client;
using Parley.Client.Views;
using Parley.Core;

namespace Parley.Web;

/// <summary>
/// The banners the frame draws on every page while an agent's runner cannot take turns, and the short line after one goes
/// (feature 049, FR-005, FR-008).
/// </summary>
/// <param name="directory">The projects and their brokers.</param>
/// <param name="clock">The clock, or null for the system's.</param>
/// <remarks>
/// <para>
/// <b>Every project, on every page</b>: a sign-in is a machine's, not a project's, so a page inside one project still says
/// the machine is signed out for the agents of another.
/// </para>
/// <para>
/// <b>Read at most every few seconds, and kept by the console</b>, because every page asks: a fresh read waits for every
/// broker's registry, and the wait-for graph only where a reason is held. A page that must not wait for a broker takes what
/// was last read. In memory only; a console that restarts reads again.
/// </para>
/// <para>
/// <b>A banner that goes says so for a short while</b>, as the confirmation the owner approved: the console remembers what it
/// last showed, and a banner missing from the next read becomes a line naming who were restarted. Only the agents that are
/// working again are named, and with none, nothing is said: a banner also goes when the person stops or freezes an agent,
/// when a node or broker goes, or when the reason changes, and none of those is Claude working again.
/// </para>
/// </remarks>
public sealed class RunnerBanners(BrokerDirectory directory, TimeProvider? clock = null)
{
    /// <summary>How long one read serves every page.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(5);

    /// <summary>How long one project's broker is given to answer a read, both calls together.</summary>
    public static readonly TimeSpan ReadFor = TimeSpan.FromSeconds(5);

    /// <summary>How long the line after a banner goes is said.</summary>
    public static readonly TimeSpan SaidFor = TimeSpan.FromMinutes(2);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim _reading = new(1, 1);
    private readonly Lock _lock = new();
    private Shown _shown = new([], [], DateTimeOffset.MinValue);

    /// <summary>What to draw now.</summary>
    /// <param name="wait">Whether the page may wait for brokers; false takes what was last read.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The banners, and the lines for banners that went.</returns>
    public async Task<(IReadOnlyList<RunnerHold> Holds, IReadOnlyList<RunnerCleared> Cleared)> NowAsync(
        bool wait, CancellationToken cancellationToken)
    {
        if (!wait || _clock.GetUtcNow() - Current.At < Fresh)
        {
            return Said(Current);
        }

        await _reading.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            // Another page may have read while this one waited.
            if (_clock.GetUtcNow() - Current.At >= Fresh)
            {
                var (holds, working, complete) = await ReadAsync(cancellationToken).ConfigureAwait(false);

                Take(holds, working, complete);
            }
        }
        finally
        {
            _ = _reading.Release();
        }

        return Said(Current);
    }

    /// <summary>Takes a read, keeping a line for each banner it no longer has.</summary>
    /// <param name="holds">The banners as read now.</param>
    /// <param name="working">Each agent that works again (<see cref="RunnerHolds.WorksAgain"/>), as <see cref="Working"/>
    /// names it in its project: the only ones a line may say were restarted.</param>
    /// <param name="complete">Whether every project was read. A banner missing from a read that left a project out may only
    /// have been in that project, so it is kept as it was rather than said to have gone.</param>
    public void Take(IReadOnlyList<RunnerHold> holds, IReadOnlySet<string> working, bool complete = true)
    {
        ArgumentNullException.ThrowIfNull(holds);
        ArgumentNullException.ThrowIfNull(working);

        var now = _clock.GetUtcNow();

        lock (_lock)
        {
            if (!complete)
            {
                var read = holds.Select(hold => hold.Key).ToHashSet(StringComparer.Ordinal);

                holds = [.. holds, .. _shown.Holds.Where(hold => !read.Contains(hold.Key))];
            }

            var keys = holds.Select(hold => hold.Key).ToHashSet(StringComparer.Ordinal);
            var gone = _shown.Holds
                .Where(hold => !keys.Contains(hold.Key))
                .Select(hold => hold with { Agents = [.. hold.Agents.Where(agent => agent.Projects.Any(at => working.Contains(Working(at.Project, at.Name))))] })
                .Where(hold => hold.Agents.Count > 0)
                .Select(hold => new RunnerCleared(hold, now));
            var cleared = _shown.Cleared
                .Where(line => !keys.Contains(line.Was.Key) && now - line.Cleared < SaidFor)
                .Concat(gone)
                .ToList();

            _shown = new Shown(holds, cleared, now);
        }
    }

    /// <summary>How <see cref="Take"/>'s working set names an agent: its project and its name there.</summary>
    /// <param name="project">The project.</param>
    /// <param name="agent">The agent's name in it.</param>
    /// <returns>The entry.</returns>
    public static string Working(string project, string agent) => project + "\n" + agent;

    private Shown Current
    {
        get
        {
            lock (_lock)
            {
                return _shown;
            }
        }
    }

    private (IReadOnlyList<RunnerHold>, IReadOnlyList<RunnerCleared>) Said(Shown shown)
    {
        var now = _clock.GetUtcNow();

        return (shown.Holds, [.. shown.Cleared.Where(line => now - line.Cleared < SaidFor)]);
    }

    // Every project at once, each on its own guard, so one broker that is down costs one wait and hides only its own agents.
    // A broker that answers nothing is given ReadFor, not the client's whole patience: every page that waits for brokers
    // waits for this read, so one hung broker would otherwise hold every page. Not read in time counts as not read, so the
    // banners it last showed are kept (Take).
    private async Task<(IReadOnlyList<RunnerHold> Holds, IReadOnlySet<string> Working, bool Complete)> ReadAsync(CancellationToken cancellationToken)
    {
        var reads = await Task.WhenAll(directory.Projects.Select(async settings =>
        {
            using var within = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            within.CancelAfter(ReadFor);
            var token = within.Token;

            var read = await BrokerDirectory.ReadAsync(async () =>
            {
                var client = new BrokerClient(directory.ClientFor(settings));
                var agents = await client.RegistryAsync(token).ConfigureAwait(false);

                // The wait-for graph is a second call, only made where there is a banner to count for.
                IReadOnlyList<WaitingEdge>? waiting = agents.Any(agent => RunnerHolds.HeldBy(agent) is not null)
                    ? await client.WaitingAsync(token).ConfigureAwait(false)
                    : [];

                return (Agents: agents, Waiting: waiting);
            }).ConfigureAwait(false);

            return (Project: settings.Name.Value, read.Value.Agents, read.Value.Waiting, Read: read.Problem is null);
        })).ConfigureAwait(false);

        var read = reads.Where(one => one.Read).ToList();

        return (
            RunnerHolds.From(read.Select(one => (one.Project, (IReadOnlyList<AgentRecord>?)one.Agents, (IReadOnlyList<WaitingEdge>?)one.Waiting))),
            read.SelectMany(one => one.Agents.Where(RunnerHolds.WorksAgain).Select(agent => Working(one.Project, agent.Name.Value)))
                .ToHashSet(StringComparer.Ordinal),
            reads.All(one => one.Read));
    }

    private sealed record Shown(IReadOnlyList<RunnerHold> Holds, IReadOnlyList<RunnerCleared> Cleared, DateTimeOffset At);
}
