namespace Parley.Headless;

/// <summary>One piece of work that waits for memory.</summary>
/// <param name="Key">What it is for: one key waits once.</param>
/// <param name="SinceUtc">When it began to wait.</param>
/// <param name="FromPerson">Whether the person asked for it, which puts it before what nobody asked for.</param>
public sealed record WaitingWork(string Key, DateTimeOffset SinceUtc, bool FromPerson);

/// <summary>How much memory a piece of work is expected to take that no reading shows yet, and for how long that is counted.</summary>
/// <param name="Bytes">How much.</param>
/// <param name="For">How long.</param>
/// <param name="Learnt">Whether it was measured for work of this kind, and is not the first guess.</param>
/// <param name="Taken">What the work is seen to have taken already, which every reading shows, or null when nobody watches it.</param>
public readonly record struct ExpectedMemory(long Bytes, TimeSpan For, bool Learnt = false, Func<long>? Taken = null)
{
    /// <summary>The kind of command, or null for an agent's start or turn, and when it is not known.</summary>
    public string? Kind { get; init; }

    /// <summary>An agent's start or turn.</summary>
    public static ExpectedMemory Turn { get; } = new(1L << 30, TimeSpan.FromSeconds(20));

    /// <summary>A build, a test run, a container or a sub-agent, which takes more and is slower to reach it.</summary>
    public static ExpectedMemory Command { get; } = new(3L << 30, TimeSpan.FromSeconds(60));
}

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
/// <para>
/// <b>What needs less may pass what needs more</b>, or a large build with no room for it would hold a small test that has room.
/// For every other <see cref="Passed"/> nothing passes, so that a row of small ones cannot keep it waiting for ever, and one that
/// never gets its room cannot stop the machine. The turns are the whole queue's, counted from when it last began to fill: were each
/// to have its own, two that began at other times could leave no moment for anything else, and were they counted from the oldest
/// that waits, one that leaves would move them.
/// </para>
/// </remarks>
public sealed class WorkQueue(Func<MachineMemory?> read, TimeProvider clock, Func<long, MemoryLimits>? limits = null)
{
    /// <summary>How long what needs less may pass, before as long in which nothing passes.</summary>
    internal static readonly TimeSpan Passed = TimeSpan.FromMinutes(10);

    private readonly Lock _gate = new();
    private readonly List<(WaitingWork Work, Func<Task> Go, ExpectedMemory Expects, Func<bool>? Wanted)> _waiting = [];
    private readonly List<(DateTimeOffset Until, ExpectedMemory Work)> _counted = [];
    private readonly Func<long, MemoryLimits> _limits = limits ?? MemoryLimits.For;

    // When the first of those that wait came to an empty queue. It may have left since.
    private DateTimeOffset _filledSince;

    /// <summary>What waits, in the order it is looked at: a small one may go before a large one that has no room.</summary>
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

    /// <summary>What a piece of waiting work is expected to take.</summary>
    /// <param name="key">What it is for.</param>
    /// <returns>That, or null when nothing waits under the key.</returns>
    public ExpectedMemory? ExpectedFor(string key)
    {
        lock (_gate)
        {
            var at = _waiting.FindIndex(entry => string.Equals(entry.Work.Key, key, StringComparison.Ordinal));

            return at < 0 ? null : _waiting[at].Expects;
        }
    }

    /// <summary>Does work now when there is room and nothing waits that it may not pass, and otherwise queues it.</summary>
    /// <param name="key">What it is for. Work already waiting under it keeps its place and takes this act.</param>
    /// <param name="fromPerson">Whether the person asked for it.</param>
    /// <param name="go">The work. When it is queued, <see cref="ReleaseAsync"/> does it.</param>
    /// <param name="expects">What it is expected to take, or null for <see cref="ExpectedMemory.Turn"/>.</param>
    /// <param name="now">Done in place of <paramref name="go"/> when it need not wait, or null for the same.</param>
    /// <param name="wanted">Whether anything is still there to take it, or null when it is wanted until it is done or taken out. Asked
    /// under this queue's lock, so it only looks.</param>
    /// <returns>Whether it was done now. False means it waits.</returns>
    public async Task<bool> AskAsync(
        string key, bool fromPerson, Func<Task> go, ExpectedMemory? expects = null, Func<Task>? now = null, Func<bool>? wanted = null)
    {
        ArgumentNullException.ThrowIfNull(go);

        var expected = expects ?? ExpectedMemory.Turn;

        lock (_gate)
        {
            var at = _waiting.FindIndex(entry => string.Equals(entry.Work.Key, key, StringComparison.Ordinal));

            if (at >= 0)
            {
                var work = _waiting[at].Work;
                _waiting[at] = (work with { FromPerson = work.FromPerson || fromPerson }, go, expected, wanted);

                return false;
            }

            var left = Left();

            if (!HasRoom(expected, left, goingOn: _waiting.Count > 0) || !MayPassAll(expected, left))
            {
                var since = clock.GetUtcNow();
                _filledSince = _waiting.Count == 0 ? since : _filledSince;
                _waiting.Add((new WaitingWork(key, since, fromPerson), go, expected, wanted));

                return false;
            }

            Count(expected);
        }

        await (now ?? go)().ConfigureAwait(false);

        return true;
    }

    /// <summary>Does the first waiting work that there is room for: at most one, so memory is read again before another.</summary>
    /// <returns>What was let through, or null when nothing was.</returns>
    public async Task<WaitingWork?> ReleaseAsync()
    {
        (WaitingWork Work, Func<Task> Go, ExpectedMemory Expects, Func<bool>? Wanted) next;

        lock (_gate)
        {
            var left = Left();
            next = InOrder().Take(MayPass() ? _waiting.Count : 1).FirstOrDefault(entry => HasRoom(entry.Expects, left, goingOn: true));

            if (next.Work is null)
            {
                return null;
            }

            _ = _waiting.Remove(next);
            Count(next.Expects);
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
            Count(_waiting[at].Expects);
            _waiting.RemoveAt(at);
        }

        await go().ConfigureAwait(false);

        return true;
    }

    /// <summary>Takes work out without doing it, as a stop of its agent does.</summary>
    /// <param name="key">What it is for.</param>
    /// <returns>Whether any waited.</returns>
    public bool Remove(string key)
    {
        lock (_gate)
        {
            return _waiting.RemoveAll(entry => string.Equals(entry.Work.Key, key, StringComparison.Ordinal)) > 0;
        }
    }

    /// <summary>Takes out the work that nothing is left to take, such as a turn for a process that has ended.</summary>
    /// <returns>What it was for.</returns>
    /// <remarks>One act with the asking: work asked again under the same key for a new process is never taken out for the old one.</remarks>
    public IReadOnlyList<string> RemoveUnwanted()
    {
        lock (_gate)
        {
            var gone = _waiting.Where(entry => entry.Wanted is { } wanted && !wanted()).Select(entry => entry.Work.Key).ToList();
            _ = _waiting.RemoveAll(entry => gone.Contains(entry.Work.Key));

            return gone;
        }
    }

    private void Count(ExpectedMemory expected) => _counted.Add((clock.GetUtcNow() + expected.For, expected));

    private IEnumerable<(WaitingWork Work, Func<Task> Go, ExpectedMemory Expects, Func<bool>? Wanted)> InOrder() =>
        _waiting.OrderByDescending(entry => entry.Work.FromPerson).ThenBy(entry => entry.Work.SinceUtc);

    /// <summary>This machine's memory less what work just let through is still expected to take: what every decision goes by.</summary>
    /// <returns>The reading, or null where it cannot be read.</returns>
    public MachineMemory? Left() => read() is { } memory ? Left(memory) : null;

    /// <summary>A reading less what work just let through is still expected to take.</summary>
    /// <param name="memory">The reading.</param>
    /// <returns>What is left of it.</returns>
    public MachineMemory Left(MachineMemory memory)
    {
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            _ = _counted.RemoveAll(taken => now >= taken.Until);

            return memory with { FreeBytes = Math.Max(0, memory.FreeBytes - _counted.Sum(StillToCome)) };
        }
    }

    // What it has taken already is in the reading, so only the rest is counted, or it would be counted twice.
    private static long StillToCome((DateTimeOffset Until, ExpectedMemory Work) counted) =>
        Math.Max(0, counted.Work.Bytes - Math.Max(0, counted.Work.Taken?.Invoke() ?? 0));

    /// <summary>How much must be left before a piece of waiting work goes on.</summary>
    /// <param name="key">What it is for.</param>
    /// <param name="totalBytes">The most memory the machine can give out.</param>
    /// <returns>The bytes, for the first guess when nothing waits under the key. While nothing may pass, no less than the first in the
    /// queue needs, because that is what it waits for.</returns>
    public long NeededFor(string key, long totalBytes)
    {
        lock (_gate)
        {
            var at = _waiting.FindIndex(entry => string.Equals(entry.Work.Key, key, StringComparison.Ordinal));

            var needs = For(at < 0 ? ExpectedMemory.Turn : _waiting[at].Expects, totalBytes).ReleaseAt;

            return MayPass() ? needs : Math.Max(needs, For(InOrder().First().Expects, totalBytes).ReleaseAt);
        }
    }

    /// <summary>The amounts that hold one piece of work and let it go.</summary>
    /// <remarks>
    /// The amount for a machine is what stays free, with the first guess for a command in it. Once a kind was measured, what it takes
    /// stands in place of the guess: a small one waits for less and a large one for more. At least half the amount always stays, and
    /// nothing goes on only at more than half the machine, or it might wait for ever, unless a person set that.
    /// </remarks>
    private MemoryLimits For(ExpectedMemory work, long totalBytes)
    {
        var limits = _limits(totalBytes);

        return limits.HoldBelow <= 0 || !work.Learnt
            ? limits
            : new MemoryLimits(Math.Min(
                Math.Max(limits.HoldBelow / 2, limits.HoldBelow - ExpectedMemory.Command.Bytes) + work.Bytes,
                Math.Max(limits.HoldBelow, totalBytes / 5 * 2)));
    }

    private bool MayPass() => _waiting.Count == 0 || (long)((clock.GetUtcNow() - _filledSince) / Passed) % 2 == 0;

    // Only what needs less than each that waits: of two that need the same, the one that asked first goes first.
    private bool MayPassAll(ExpectedMemory work, MachineMemory? left) => left is not { } memory || (MayPass() && _waiting.All(entry =>
        For(work, memory.TotalBytes).ReleaseAt < For(entry.Expects, memory.TotalBytes).ReleaseAt));

    private bool HasRoom(ExpectedMemory work, MachineMemory? left, bool goingOn)
    {
        // Memory nobody can read holds nothing: a check that is down must not stop work.
        if (left is not { } memory)
        {
            return true;
        }

        var limit = For(work, memory.TotalBytes);

        // A person who set it to nothing turned it off, whatever is expected to be taken.
        return limit.HoldBelow <= 0 || memory.FreeBytes >= (goingOn ? limit.ReleaseAt : limit.HoldBelow);
    }
}
