using Parley.Client;
using Parley.Client.Views;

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
    public static readonly TimeSpan ReadFor = RunnerReading.ReadFor;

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
    public async Task<(IReadOnlyList<WorkHold> Holds, IReadOnlyList<RunnerCleared> Cleared)> NowAsync(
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
                var read = await RunnerReading.ReadAsync(directory, cancellationToken).ConfigureAwait(false);

                Take(read.Holds, read.Working, read.Complete);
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
    public void Take(IReadOnlyList<WorkHold> holds, IReadOnlySet<string> working, bool complete = true)
    {
        ArgumentNullException.ThrowIfNull(holds);
        ArgumentNullException.ThrowIfNull(working);

        var now = _clock.GetUtcNow();

        lock (_lock)
        {
            holds = RunnerReading.Kept(new RunnerRead(holds, working, complete), _shown.Holds);

            var keys = holds.Select(hold => hold.Key).ToHashSet(StringComparer.Ordinal);
            var gone = _shown.Holds
                .Where(hold => !keys.Contains(hold.Key))
                .Select(hold => hold with { Agents = [.. hold.Agents.Where(agent => hold.PastIt(agent, working))] })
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
    public static string Working(string project, string agent) => RunnerReading.Working(project, agent);

    /// <summary>What the last read said of one agent whose setup holds it, so a page says the count its banner says.</summary>
    /// <param name="project">A project it is in.</param>
    /// <param name="agent">Its name there.</param>
    /// <returns>The agent as its banner names it, or null when the last read had none.</returns>
    public HeldAgent? Unready(string project, string agent) =>
        Current.Holds.OfType<SetupHold>()
            .SelectMany(hold => hold.Agents)
            .FirstOrDefault(held => held.Projects.Contains(new ActIn(project, agent)));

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

    private (IReadOnlyList<WorkHold>, IReadOnlyList<RunnerCleared>) Said(Shown shown)
    {
        var now = _clock.GetUtcNow();

        return (shown.Holds, [.. shown.Cleared.Where(line => now - line.Cleared < SaidFor)]);
    }

    private sealed record Shown(IReadOnlyList<WorkHold> Holds, IReadOnlyList<RunnerCleared> Cleared, DateTimeOffset At);
}
