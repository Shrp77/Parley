namespace Parley.Headless;

/// <summary>One piece of work that waits for memory.</summary>
/// <param name="Key">What it is for: one key waits once.</param>
/// <param name="SinceUtc">When it began to wait.</param>
/// <param name="FromPerson">Whether the person asked for it, which puts it before what nobody asked for.</param>
public sealed record WaitingWork(string Key, DateTimeOffset SinceUtc, bool FromPerson);

/// <summary>This machine's one queue of work held back while memory is low.</summary>
/// <remarks>
/// <para>
/// <b>Nothing here is ever dropped or timed out.</b> Work waits until there is room, a person asks for it anyway, or a stop
/// takes it out.
/// </para>
/// <para>
/// <b>What is let through counts as memory taken for a while.</b> A program takes seconds to grow, so without this ten starts
/// would all pass on the one reading made before any of them had grown.
/// </para>
/// </remarks>
public sealed class WorkQueue(Func<MachineMemory?> read, TimeProvider clock, Func<long, MemoryLimits>? limits = null)
{
    /// <summary>What a piece of work is expected to need until a reading can show it.</summary>
    public const long ExpectedBytes = 1L << 30;

    /// <summary>How long that is counted for.</summary>
    public static readonly TimeSpan CountedFor = TimeSpan.FromSeconds(20);

    private readonly Lock _gate = new();
    private readonly List<(WaitingWork Work, Func<Task> Go)> _waiting = [];
    private readonly List<DateTimeOffset> _counted = [];
    private readonly Func<long, MemoryLimits> _limits = limits ?? MemoryLimits.For;

    /// <summary>What waits, in the order it will go.</summary>
    public IReadOnlyList<WaitingWork> Waiting
    {
        get
        {
            lock (_gate)
            {
                return [.. InOrder().Select(entry => entry.Work)];
            }
        }
    }

    /// <summary>Does work now when there is room and nothing waits before it, and otherwise queues it.</summary>
    /// <param name="key">What it is for. Work already waiting under it keeps its place and takes this act.</param>
    /// <param name="fromPerson">Whether the person asked for it.</param>
    /// <param name="go">The work. When it is queued, <see cref="ReleaseAsync"/> does it.</param>
    /// <returns>Whether it was done now. False means it waits.</returns>
    public async Task<bool> AskAsync(string key, bool fromPerson, Func<Task> go)
    {
        ArgumentNullException.ThrowIfNull(go);

        lock (_gate)
        {
            var at = _waiting.FindIndex(entry => string.Equals(entry.Work.Key, key, StringComparison.Ordinal));

            if (at >= 0)
            {
                var work = _waiting[at].Work;
                _waiting[at] = (work with { FromPerson = work.FromPerson || fromPerson }, go);

                return false;
            }

            if (_waiting.Count > 0 || !HasRoom(goingOn: false))
            {
                _waiting.Add((new WaitingWork(key, clock.GetUtcNow(), fromPerson), go));

                return false;
            }

            _counted.Add(clock.GetUtcNow());
        }

        await go().ConfigureAwait(false);

        return true;
    }

    /// <summary>Does the next waiting work when there is room for it: at most one, so memory is read again before another.</summary>
    /// <returns>What was let through, or null when nothing was.</returns>
    public async Task<WaitingWork?> ReleaseAsync()
    {
        (WaitingWork Work, Func<Task> Go) next;

        lock (_gate)
        {
            if (_waiting.Count == 0 || !HasRoom(goingOn: true))
            {
                return null;
            }

            next = InOrder().First();
            _ = _waiting.Remove(next);
            _counted.Add(clock.GetUtcNow());
        }

        await next.Go().ConfigureAwait(false);

        return next.Work;
    }

    /// <summary>Does one piece of waiting work now, whatever the room: only the person may ask for that.</summary>
    /// <param name="key">What it is for.</param>
    /// <returns>Whether any waited.</returns>
    public async Task<bool> GoNowAsync(string key)
    {
        Func<Task> go;

        lock (_gate)
        {
            var at = _waiting.FindIndex(entry => string.Equals(entry.Work.Key, key, StringComparison.Ordinal));

            if (at < 0)
            {
                return false;
            }

            go = _waiting[at].Go;
            _waiting.RemoveAt(at);
            _counted.Add(clock.GetUtcNow());
        }

        await go().ConfigureAwait(false);

        return true;
    }

    /// <summary>Takes work out without doing it, as a stop or a freeze of its agent does.</summary>
    /// <param name="key">What it is for.</param>
    /// <returns>Whether any waited.</returns>
    public bool Remove(string key)
    {
        lock (_gate)
        {
            return _waiting.RemoveAll(entry => string.Equals(entry.Work.Key, key, StringComparison.Ordinal)) > 0;
        }
    }

    private IEnumerable<(WaitingWork Work, Func<Task> Go)> InOrder() =>
        _waiting.OrderByDescending(entry => entry.Work.FromPerson).ThenBy(entry => entry.Work.SinceUtc);

    private bool HasRoom(bool goingOn)
    {
        // Memory nobody can read holds nothing: a check that is down must not stop work.
        if (read() is not { } memory)
        {
            return true;
        }

        var now = clock.GetUtcNow();
        _ = _counted.RemoveAll(since => now - since >= CountedFor);

        var limit = _limits(memory.TotalBytes);

        return memory.FreeBytes - (_counted.Count * ExpectedBytes) >= (goingOn ? limit.ReleaseAt : limit.HoldBelow);
    }
}
