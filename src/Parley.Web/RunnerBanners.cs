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
/// working again are named, and with none, nothing is said: a banner also goes when the person stops an agent,
/// when a node or broker goes, or when the reason changes, and none of those is Claude working again.
/// </para>
/// <para>Beside them, the moves of a repository that stand, and the ones that have just ended (SPEC.md §14, feature 067).</para>
/// </remarks>
public sealed class RunnerBanners(BrokerDirectory directory, TimeProvider? clock = null)
{
    /// <summary>How long one read serves every page.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(5);

    /// <summary>How long one project's broker is given to answer a read, both calls together.</summary>
    public static readonly TimeSpan ReadFor = RunnerReading.ReadFor;

    /// <summary>How long the line after a banner goes is said.</summary>
    public static readonly TimeSpan SaidFor = TimeSpan.FromMinutes(2);

    /// <summary>How long an agent's page says that its move is done: the person may come back to it later than a glance.</summary>
    public static readonly TimeSpan MovedFor = TimeSpan.FromHours(1);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim _reading = new(1, 1);
    private readonly Lock _lock = new();
    private Shown _shown = new(new BannersShown([], []), [], DateTimeOffset.MinValue);

    /// <summary>What to draw now.</summary>
    /// <param name="wait">Whether the page may wait for brokers; false takes what was last read.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <param name="again">Whether to read whatever is known, for a page whose own act has just changed it.</param>
    /// <returns>The banners, the moves, and the lines for banners that went.</returns>
    public async Task<BannersShown> NowAsync(bool wait, CancellationToken cancellationToken, bool again = false)
    {
        if (!wait || (!again && _clock.GetUtcNow() - Current.At < Fresh))
        {
            return Said(Current);
        }

        await _reading.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            // Another page may have read while this one waited.
            if (again || _clock.GetUtcNow() - Current.At >= Fresh)
            {
                Take(await RunnerReading.ReadAsync(directory, cancellationToken).ConfigureAwait(false));
            }
        }
        finally
        {
            _ = _reading.Release();
        }

        return Said(Current);
    }

    /// <summary>Takes a read, keeping a line for each banner it no longer has.</summary>
    /// <param name="read">What was read. Only the agents it names as working again may be said to have been restarted, and a
    /// banner or a move missing from one that left a project out may only have been in that project, so it is kept as it was
    /// rather than said to have gone.</param>
    public void Take(RunnerRead read)
    {
        ArgumentNullException.ThrowIfNull(read);

        var now = _clock.GetUtcNow();

        lock (_lock)
        {
            var shown = _shown.Banners;
            var holds = RunnerReading.Kept(read, shown.Holds);
            var moves = RunnerReading.KeptMoves(read, shown.Moves);
            var keys = holds.Select(hold => hold.Key).ToHashSet(StringComparer.Ordinal);
            var gone = shown.Holds
                .Where(hold => !keys.Contains(hold.Key))
                .Select(hold => (Hold: hold, Past: hold.Agents.Where(agent => hold.PastIt(agent, read.Working)).ToList()))
                .Where(one => one.Past.Count > 0)
                .Select(one => new RunnerCleared(one.Hold.Only(one.Past), now));
            var cleared = shown.Cleared
                .Where(line => !keys.Contains(line.Was.Key) && now - line.Cleared < SaidFor)
                .Concat(gone)
                .ToList();

            var moved = _shown.Moved
                .Where(one => !moves.Any(one.Move.Was.Same) && now - one.At < MovedFor)
                .Concat(shown.Moves
                    .Where(move => !moves.Any(move.Same))
                    .Select(move => read.MovedTo(move) is { } folder ? new RepositoryMoved(move, folder) : null)
                    .OfType<RepositoryMoved>()
                    .Select(done => (done, now)))
                .ToList();

            _shown = new Shown(new BannersShown(holds, cleared) { Moves = moves, Stops = read.Stops }, moved, now);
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
        Current.Banners.Holds.OfType<SetupHold>()
            .SelectMany(hold => hold.Agents)
            .FirstOrDefault(held => held.Projects.Contains(new ActIn(project, agent)));

    /// <summary>The move of an agent's repository that stood at the last read.</summary>
    /// <param name="project">A project it is in.</param>
    /// <param name="agent">Its name there.</param>
    /// <returns>The move, or null when none stands.</returns>
    public RepositoryMove? MoveOf(string project, string agent) =>
        Current.Banners.Moves.FirstOrDefault(move => move.Is(project, agent));

    /// <summary>The move of an agent's repository that has just ended in another folder.</summary>
    /// <param name="project">A project it is in.</param>
    /// <param name="agent">Its name there.</param>
    /// <returns>What to say it did, or null when there is nothing to say any more.</returns>
    public RepositoryMoved? MovedOf(string project, string agent)
    {
        var now = _clock.GetUtcNow();

        return Current.Moved.Where(one => now - one.At < MovedFor && one.Move.Was.Is(project, agent)).Select(one => one.Move).FirstOrDefault();
    }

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

    private BannersShown Said(Shown shown)
    {
        var now = _clock.GetUtcNow();

        return shown.Banners with { Cleared = [.. shown.Banners.Cleared.Where(line => now - line.Cleared < SaidFor)] };
    }

    private sealed record Shown(
        BannersShown Banners, IReadOnlyList<(RepositoryMoved Move, DateTimeOffset At)> Moved, DateTimeOffset At);
}

/// <summary>What the frame draws at the top of every page.</summary>
/// <param name="Holds">A banner for each machine and reason where agents cannot work.</param>
/// <param name="Cleared">A line for each that has just gone.</param>
public sealed record BannersShown(IReadOnlyList<WorkHold> Holds, IReadOnlyList<RunnerCleared> Cleared)
{
    /// <summary>Gets the moves of a repository that stand. One is a banner only while the person has something to do.</summary>
    public IReadOnlyList<RepositoryMove> Moves { get; init; } = [];

    /// <summary>Gets who is stopping and who is stopped, or null where the page says it itself.</summary>
    public StopNotice? Stops { get; init; }
}
