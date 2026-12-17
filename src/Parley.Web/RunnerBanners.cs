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
/// last showed, and a banner missing from the next read becomes a line naming who were restarted.
/// </para>
/// </remarks>
public sealed class RunnerBanners(BrokerDirectory directory, TimeProvider? clock = null)
{
    /// <summary>How long one read serves every page.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(5);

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
                var (holds, complete) = await ReadAsync(cancellationToken).ConfigureAwait(false);

                Take(holds, complete);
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
    /// <param name="complete">Whether every project was read. A banner missing from a read that left a project out may only
    /// have been in that project, so it is kept as it was rather than said to have gone.</param>
    internal void Take(IReadOnlyList<RunnerHold> holds, bool complete = true)
    {
        ArgumentNullException.ThrowIfNull(holds);

        var now = _clock.GetUtcNow();

        lock (_lock)
        {
            if (!complete)
            {
                var read = holds.Select(hold => hold.Key).ToHashSet(StringComparer.Ordinal);

                holds = [.. holds, .. _shown.Holds.Where(hold => !read.Contains(hold.Key))];
            }

            var keys = holds.Select(hold => hold.Key).ToHashSet(StringComparer.Ordinal);
            var gone = _shown.Holds.Where(hold => !keys.Contains(hold.Key)).Select(hold => new RunnerCleared(hold, now));
            var cleared = _shown.Cleared
                .Where(line => !keys.Contains(line.Was.Key) && now - line.Cleared < SaidFor)
                .Concat(gone)
                .ToList();

            _shown = new Shown(holds, cleared, now);
        }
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

    private (IReadOnlyList<RunnerHold>, IReadOnlyList<RunnerCleared>) Said(Shown shown)
    {
        var now = _clock.GetUtcNow();

        return (shown.Holds, [.. shown.Cleared.Where(line => now - line.Cleared < SaidFor)]);
    }

    // Every project at once, each on its own guard, so one broker that is down costs one wait and hides only its own agents.
    private async Task<(IReadOnlyList<RunnerHold> Holds, bool Complete)> ReadAsync(CancellationToken cancellationToken)
    {
        var reads = await Task.WhenAll(directory.Projects.Select(async settings =>
        {
            var read = await BrokerDirectory.ReadAsync(async () =>
            {
                var client = new BrokerClient(directory.ClientFor(settings));
                var agents = await client.RegistryAsync(cancellationToken).ConfigureAwait(false);

                // The wait-for graph is a second call, only made where there is a banner to count for.
                IReadOnlyList<WaitingEdge>? waiting = agents.Any(agent => agent.Turns?.Problem is not null)
                    ? await client.WaitingAsync(cancellationToken).ConfigureAwait(false)
                    : [];

                return (Agents: agents, Waiting: waiting);
            }).ConfigureAwait(false);

            return (Project: settings.Name.Value, read.Value.Agents, read.Value.Waiting, Read: read.Problem is null);
        })).ConfigureAwait(false);

        return (
            RunnerHolds.From(reads.Where(read => read.Read).Select(read => (read.Project, (IReadOnlyList<AgentRecord>?)read.Agents, (IReadOnlyList<WaitingEdge>?)read.Waiting))),
            reads.All(read => read.Read));
    }

    private sealed record Shown(IReadOnlyList<RunnerHold> Holds, IReadOnlyList<RunnerCleared> Cleared, DateTimeOffset At);
}
