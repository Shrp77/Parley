using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using Parley.Core;
using Parley.Headless;

namespace Parley.Cli;

/// <summary>Holds this machine's starts and turns while memory is low, and lets them through one at a time.</summary>
/// <remarks>
/// <para>
/// <b>One for each table of running agents</b>, so one for the machine: every project this process hosts shares that table, and
/// two queues would each let work through on the same free memory.
/// </para>
/// <para>
/// <b>Nothing is lost if the process ends.</b> What waits is work the store still holds, and the broker asks for it again when
/// it next starts (SPEC.md §14). A start a person asked for with nothing waiting is the exception.
/// </para>
/// </remarks>
internal sealed class MemoryGate
{
    private static readonly ConditionalWeakTable<ConcurrentDictionary<AgentIdentity, ResidentAgent>, MemoryGate> Gates = [];

    private readonly WorkQueue _queue;
    private readonly Lock _releasing = new();
    private readonly Dictionary<string, Told> _told = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Room> _rooms = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<CommandWatch, int> _watched = new();
    private bool _runs;
    private int _kept;

    // Not 0 once work has begun to wait since the last reading: a wait shorter than the time between two still shows.
    private int _heldSince;

    // Why what was learnt could not be kept, as it was last said, or null.
    private string? _unkept;

    // From the clock, so a node that starts again is never behind what the one before it said.
    private long _sequence = DateTimeOffset.UtcNow.Ticks;

    private readonly Func<long, MemoryLimits> _limits;

    private MemoryGate()
    {
        (_limits, Problem) = MemoryLimits.Read(Environment.GetEnvironmentVariable(MemoryLimits.Variable));
        _queue = new WorkQueue(() => Read(), TimeProvider.System, _limits);
    }

    /// <summary>What is wrong with the amount a person set, or null.</summary>
    internal string? Problem { get; }

    /// <summary>How a new gate reads memory. Tests replace it, or their results would depend on the machine they run on.</summary>
    internal static Func<MachineMemory?> ReadByDefault { get; set; } = MachineMemory.Read;

    /// <summary>How this gate reads memory.</summary>
    internal Func<MachineMemory?> Read { get; set; } = ReadByDefault;

    /// <summary>How often a queue with work in it looks for room.</summary>
    internal TimeSpan Every { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>How long a wait is left unsaid once said, unless the reading changed.</summary>
    /// <remarks>Said again at all because a broker that restarted, or that this node joined again, holds none of it.</remarks>
    internal TimeSpan SaidAgain { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long an agent told that there is room has to start its command before it must ask again.</summary>
    internal TimeSpan RoomKept { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>What each kind of command was measured to take here.</summary>
    internal LearntMemory Learnt { get; set; } = new();

    /// <summary>Keeps what is learnt in a file beside the node's own configuration, and reads what is there. Once: one machine has one.</summary>
    /// <param name="configuration">The node's configuration file.</param>
    internal void KeepLearntBeside(string configuration)
    {
        if (Interlocked.Exchange(ref _kept, 1) == 0)
        {
            Learnt = new LearntMemory(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configuration))!, "memory-use.json"));
            _ = RememberAsync(new WeakReference<MemoryGate>(this));
        }
    }

    /// <summary>What this machine's memory was, for a person to see.</summary>
    internal MemoryHistory History { get; } = new();

    // It ends with the gate, which ends with the agents it is for: no one project may end it, because the machine's node goes on.
    private static async Task RememberAsync(WeakReference<MemoryGate> of)
    {
        while (Note(of))
        {
            await Task.Delay(MemoryHistory.Every).ConfigureAwait(false);
        }

        // Its own method, so that nothing here holds the gate while it waits.
        static bool Note(WeakReference<MemoryGate> of)
        {
            if (!of.TryGetTarget(out var gate))
            {
                return false;
            }

            gate.Remember();

            return true;
        }
    }

    /// <summary>Takes one reading into <see cref="History"/>. Where memory cannot be read there is none, and so a gap.</summary>
    internal void Remember()
    {
        if (_queue.Left() is { } memory)
        {
            History.Add(new MemoryPoint(
                DateTimeOffset.UtcNow, memory.FreeBytes, memory.AvailableRamBytes, Volatile.Read(ref _heldSince) > 0 || _queue.Waiting.Count > 0));
            Volatile.Write(ref _heldSince, 0);
        }
    }

    /// <summary>The most points a report carries.</summary>
    internal const int MostPoints = 180;

    /// <summary>This machine's memory as it is now, for the person who asked (feature 081).</summary>
    /// <param name="over">How far back its readings go.</param>
    /// <param name="agents">The processes of the agents this node runs.</param>
    /// <param name="project">The project whose broker asks, or null. What waits for another is counted and not named.</param>
    /// <param name="repositories">The agents of that project here, by role. What was learnt in another repository is left out: the broker may be another machine's.</param>
    /// <returns>The report. Where memory cannot be read it says so, and what waits is empty because nothing is held there.</returns>
    internal MemoryReport Report(TimeSpan over, IReadOnlyCollection<int> agents, string? project, IReadOnlySet<string> repositories)
    {
        var now = DateTimeOffset.UtcNow;

        if (Read() is not { } memory)
        {
            return new MemoryReport(now, MemoryCount.NotRead, 0, 0, 0, 0, 0, 0, 0, ExpectedMemory.Command.Bytes, LearntMemory.RunsNeeded);
        }

        // Of the same reading, or what programs took between two would show as set aside.
        var left = _queue.Left(memory);
        var limits = _limits(memory.TotalBytes);

        return new MemoryReport(
            now,
            OperatingSystem.IsWindows() ? MemoryCount.Promised : MemoryCount.AvailableAndSwap,
            memory.TotalBytes,
            left.FreeBytes,
            Math.Max(0, memory.FreeBytes - left.FreeBytes),
            memory.RamBytes,
            memory.AvailableRamBytes,
            limits.HoldBelow,
            limits.ReleaseAt,
            ExpectedMemory.Command.Bytes,
            LearntMemory.RunsNeeded)
        {
            Waiting = [.. _queue.Waiting.Select(work => WaiterOf(work, memory.TotalBytes, project)).OfType<MemoryWaiter>()],
            Holders = MemoryHolders.Largest(ProcessTree.List(), ProcessTree.Reserved, agents),
            Points = History.Over(now, over, MostPoints),
            Kinds =
            [
                .. Learnt.Kinds
                    .Where(kind => repositories.Contains(kind.Repository))
                    .Select(kind => new MemoryKind(
                        kind.Kind, kind.Repository, Learnt.Expected(kind.Kind, kind.Repository, memory.TotalBytes).Bytes, kind.Runs.Count, kind.Known))
                    .OrderByDescending(kind => kind.Known)
                    .ThenByDescending(kind => kind.SetsAsideBytes)
                    .ThenBy(kind => kind.Kind, StringComparer.Ordinal)
                    .Take(MostKinds),
            ],
        };
    }

    /// <summary>Drops what was learnt of a kind, for a broker that is told of it.</summary>
    /// <param name="kind">The kind.</param>
    /// <param name="repository">The repository.</param>
    /// <param name="repositories">As <see cref="Report"/> takes them.</param>
    /// <returns>Whether anything was known that this broker is told of.</returns>
    internal bool Forget(string kind, string repository, IReadOnlySet<string> repositories) =>
        repositories.Contains(repository) && Learnt.Forget(kind, repository);

    // Far more than a person reads, and far under what one message of the wire carries.
    private const int MostKinds = 100;

    // Null when it went while the list was read.
    private MemoryWaiter? WaiterOf(WaitingWork work, long totalBytes, string? project)
    {
        if (_queue.ExpectedFor(work.Key) is not { } expects)
        {
            return null;
        }

        var of = OfAgent(work.Key);
        var its = Key(string.Empty, project);

        return new MemoryWaiter(
            of.StartsWith(its, StringComparison.Ordinal) ? of[its.Length..] : string.Empty, work.SinceUtc, _queue.NeededFor(work.Key, totalBytes), expects.Kind ?? string.Empty, expects.Bytes, expects.Learnt,
            Command: of != work.Key);
    }

    /// <summary>How a command is watched. Tests replace it.</summary>
    internal Func<CommandWatch> Watching { get; set; } = static () => new CommandWatch();

    /// <summary>How often a command that runs is looked at.</summary>
    internal TimeSpan LooksEvery { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>What waits, in the order it is looked at: a small one may go before a large one that has no room.</summary>
    internal IReadOnlyList<WaitingWork> Waiting => _queue.Waiting;

    /// <summary>The gate for a table of running agents.</summary>
    /// <param name="residents">The table.</param>
    /// <returns>Its gate.</returns>
    internal static MemoryGate For(ConcurrentDictionary<AgentIdentity, ResidentAgent> residents) =>
        Gates.GetValue(residents, static _ => new MemoryGate());

    /// <summary>Does work now if there is room, and otherwise when there is.</summary>
    /// <param name="agent">The agent it is for.</param>
    /// <param name="project">The project that asked, or null.</param>
    /// <param name="person">Whether a person asked.</param>
    /// <param name="go">The work.</param>
    /// <param name="tell">Tells the project's broker that it waits, or with null that it does not, and in what order that was read.</param>
    /// <param name="output">Where to report.</param>
    /// <param name="cancellationToken">Ends with the node.</param>
    /// <param name="wanted">Whether the process it is for still runs, or null when it is for none.</param>
    /// <returns>A task that completes once it is done or queued.</returns>
    internal async Task PassAsync(
        string agent, string? project, bool person, Func<Task> go, Func<MemoryWait?, long, Task> tell, TextWriter output,
        CancellationToken cancellationToken, Func<bool>? wanted = null)
    {
        _ = await AskAsync(Key(agent, project), agent, person, go, ExpectedMemory.Turn, now: null, "waiting for memory", tell, output, cancellationToken, wanted)
            .ConfigureAwait(false);
    }

    /// <summary>Whether an agent may start a heavy command now; when it may not, it waits and is told when there is room.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="project">The project that asked, or null.</param>
    /// <param name="wake">Tells the agent that there is room, once there is.</param>
    /// <param name="tell">As for <see cref="PassAsync"/>.</param>
    /// <param name="output">Where to report.</param>
    /// <param name="cancellationToken">Ends with the node.</param>
    /// <param name="wanted">Whether the process that asks still runs, or null when it is not this node's.</param>
    /// <param name="opened">Whether a session a person opened asks: it waits beside the agent's own process, never in its place.</param>
    /// <param name="helper">Whether a sub-agent asks. It waits as its agent does, and never takes the place kept for its agent, which was
    /// told to run its own command and would find the place gone.</param>
    /// <param name="kind">The kind of command, such as <c>dotnet test</c>, or null when the hook did not say.</param>
    /// <param name="process">The agent's process, whose next command is measured, or 0 when this node does not run it.</param>
    /// <returns>Null when it may start now, or how much there is and how much it needs.</returns>
    internal async Task<MemoryWait?> AskRoomAsync(
        string agent, string? project, Func<Task> wake, Func<MemoryWait?, long, Task> tell, TextWriter output,
        CancellationToken cancellationToken, Func<bool>? wanted = null, bool opened = false, bool helper = false, string? kind = null, int process = 0)
    {
        var key = Key(agent, project) + (opened ? OpenedSuffix : CommandSuffix);

        var watch = Watching();
        var expected = Learnt.Expected(kind, RoleOf(agent), Read()?.TotalBytes ?? 0) with { Taken = () => watch.Taken, Kind = kind };

        // It waited its turn already, so it does not wait a second time for the same command, or for one that takes no more. A larger
        // one was never given that room, and leaves the place for the command it was kept for.
        if (!helper && _rooms.TryGetValue(key, out var kept) && (kept.For.Kind == kind || expected.Bytes <= kept.For.Bytes)
            && _rooms.TryRemove(KeyValuePair.Create(key, kept)) && Environment.TickCount64 < kept.Until)
        {
            Measure(kept.Watch, agent, kind, process, output);

            return null;
        }

        var may = await AskAsync(
            key,
            agent,
            person: false,
            () =>
            {
                _rooms[key] = new Room(Environment.TickCount64 + (long)RoomKept.TotalMilliseconds, watch, expected);

                return wake();
            },
            expected,

            // Let through as it asks: it is told by the answer, and a turn for it would be one too many.
            now: static () => Task.CompletedTask,
            "its command is waiting for memory", tell, output, cancellationToken, wanted).ConfigureAwait(false);

        if (may)
        {
            Measure(watch, agent, kind, process, output);

            return null;
        }

        var work = _queue.Waiting.FirstOrDefault(one => one.Key == key);

        // Gone from the queue already: there was room meanwhile, and asking again finds it kept.
        return work is not null ? WaitOf(work) : null;
    }

    // One agent is one repository on a machine, and its role is the name that stays the same in every project.
    private static string RoleOf(string agent) => agent.Split('@')[0];

    // Never waited for: the command runs while it is watched, and a watch that fails must stop nothing.
    private void Measure(CommandWatch watch, string agent, string? kind, int process, TextWriter output)
    {
        if (kind is null || !watch.Begin(process))
        {
            return;
        }

        _watched[watch] = process;
        _ = WatchAsync();

        async Task WatchAsync()
        {
            try
            {
                do
                {
                    await Task.Delay(LooksEvery).ConfigureAwait(false);
                }
                while (watch.Look([.. _watched.Where(one => one.Value == process && one.Key != watch).Select(one => one.Key.Command)]));

                Learnt.Ran(kind, RoleOf(agent), watch.Most);

                // Once, and again only when it was put right in between.
                if (Learnt.Problem is var unkept && Interlocked.Exchange(ref _unkept, unkept) != unkept && unkept is not null)
                {
                    await output.WriteLineAsync($"  {unkept}").ConfigureAwait(false);
                }
            }
#pragma warning disable CA1031 // What cannot be measured is not learnt, and the command goes on.
            catch (Exception)
            {
                // The first guess stands.
            }
#pragma warning restore CA1031
            finally
            {
                _ = _watched.TryRemove(watch, out _);
            }
        }
    }

    private async Task<bool> AskAsync(
        string key, string agent, bool person, Func<Task> go, ExpectedMemory expects, Func<Task>? now, string state, Func<MemoryWait?, long, Task> tell,
        TextWriter output, CancellationToken cancellationToken, Func<bool>? wanted)
    {
        var waited = _queue.Waiting.Any(work => work.Key == key);

        if (await _queue.AskAsync(key, person, go, expects, now, wanted).ConfigureAwait(false))
        {
            return true;
        }

        Volatile.Write(ref _heldSince, 1);

        lock (_told)
        {
            _told[OfAgent(key)] = new Told(tell, output, cancellationToken);
        }

        // Asked again by a broker that may hold nothing of it.
        Say(key);

        // Whether or not it waited already: whatever is queued has a loop that lets it go.
        lock (_releasing)
        {
            if (!_runs)
            {
                _runs = true;
                _ = ReleaseAsync();
            }
        }

        if (!waited)
        {
            await output.WriteLineAsync($"  {Inert.Line(agent)}: {state}. {Said(key)}").ConfigureAwait(false);
        }

        return false;
    }

    // One project of several may end while the machine's node goes on. Its broker asks again when it is joined again.
    private void DropEnded()
    {
        lock (_told)
        {
            foreach (var key in _told.Where(one => one.Value.Ends.IsCancellationRequested).Select(one => one.Key).ToList())
            {
                _ = _queue.Remove(key) | _queue.Remove(key + CommandSuffix) | _queue.Remove(key + OpenedSuffix);
                _ = _told.Remove(key);
            }
        }
    }

    // A process that ended, by a stop, a crash or a restart, takes with it what waited for it. Left in the queue it read as work that
    // Parley would start, for as long as memory stayed low, and then started nothing. What the agent owes stays owed.
    private async Task DropUnwantedAsync()
    {
        foreach (var key in _queue.RemoveUnwanted())
        {
            await WriteAsync(key, $"  {Named(key)}: no longer waits for memory, because its process has gone.").ConfigureAwait(false);
            Say(key);
        }
    }

    private async Task WriteAsync(string key, string line)
    {
        Told? told;

        lock (_told)
        {
            _ = _told.TryGetValue(OfAgent(key), out told);
        }

        if (told is not null)
        {
            await told.Output.WriteLineAsync(line).ConfigureAwait(false);
        }
    }

    /// <summary>Takes an agent's waiting work out, as a stop of it does.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="project">The project that asked, or null.</param>
    /// <param name="startOnly">Whether a command it waits to run stays: a session a person opened may still run one.</param>
    /// <returns>Whether anything was taken out.</returns>
    internal bool Remove(string agent, string? project, bool startOnly = false)
    {
        var key = Key(agent, project);
        var removed = _queue.Remove(key);

        if (!startOnly)
        {
            foreach (var command in new[] { key + CommandSuffix, key + OpenedSuffix })
            {
                removed |= _queue.Remove(command);
                _ = _rooms.TryRemove(command, out _);
            }
        }

        if (removed)
        {
            Say(key);
        }

        return removed;
    }

    /// <summary>Takes out the command that a session somebody opened waited to run, once that session has closed.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="project">The project that asked, or null.</param>
    /// <returns>Whether it waited.</returns>
    internal bool RemoveOpened(string agent, string? project)
    {
        var key = Key(agent, project) + OpenedSuffix;
        _ = _rooms.TryRemove(key, out _);

        if (!_queue.Remove(key))
        {
            return false;
        }

        Say(key);

        return true;
    }

    /// <summary>Does an agent's waiting work now, whatever the room, because the person asked for it anyway.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="project">The project that asked, or null.</param>
    /// <param name="output">Where to report.</param>
    /// <returns>A task that completes once it is done, or at once when nothing waits.</returns>
    internal async Task GoAnywayAsync(string agent, string? project, TextWriter output)
    {
        var key = Key(agent, project);

        if (_queue.Waiting.Any(work => OfAgent(work.Key) == key))
        {
            await output.WriteLineAsync($"  {Inert.Line(agent)}: the person asked for it anyway, so it goes on. {Said()}").ConfigureAwait(false);
        }

        try
        {
            // Its turn or its command, whichever waits: one agent is one line on a person's screen.
            _ = await _queue.GoNowAsync(key).ConfigureAwait(false);
            _ = await _queue.GoNowAsync(key + CommandSuffix).ConfigureAwait(false);
            _ = await _queue.GoNowAsync(key + OpenedSuffix).ConfigureAwait(false);
        }
        finally
        {
            Say(key);
        }
    }

    // No agent's name holds this character, so a command's key never reads as another agent's.
    private const string CommandSuffix = "#command";

    // The command of a session a person opened, which may be open beside the agent's own process (SPEC.md §11.7).
    private const string OpenedSuffix = "#opened";

    private static string Key(string agent, string? project) => $"{project}/{agent}";

    private static string OfAgent(string key) =>
        key.EndsWith(CommandSuffix, StringComparison.Ordinal) ? key[..^CommandSuffix.Length]
        : IsOpened(key) ? key[..^OpenedSuffix.Length]
        : key;

    private static bool IsOpened(string key) => key.EndsWith(OpenedSuffix, StringComparison.Ordinal);

    private static string Named(string key) => Inert.Line(OfAgent(key)[(key.IndexOf('/', StringComparison.Ordinal) + 1)..]);

    private MemoryWait? WaitOf(WaitingWork work) => _queue.Left() is { } memory
        ? new MemoryWait(work.SinceUtc, memory.FreeBytes, _queue.NeededFor(work.Key, memory.TotalBytes), IsOpened(work.Key))
        : null;

    /// <summary>Tells a broker how one piece of work stands now.</summary>
    /// <remarks>
    /// <b>The order is taken with the standing, under one lock</b>, and the broker keeps the latest: so a wait read just before the
    /// work went, and told just after, never stays on a screen. Not waited for, or a slow broker would hold every start up.
    /// </remarks>
    private void Say(string of)
    {
        var key = OfAgent(of);
        Func<Task> tell;

        lock (_told)
        {
            if (!_told.TryGetValue(key, out var told))
            {
                return;
            }

            // The agent's own before that of a session somebody opened: only its own goes on by itself.
            var work = _queue.Waiting.Where(one => OfAgent(one.Key) == key).OrderBy(one => IsOpened(one.Key)).FirstOrDefault();
            var wait = work is not null ? WaitOf(work) : null;
            var sequence = ++_sequence;

            if (work is null)
            {
                _ = _told.Remove(key);
            }
            else
            {
                _told[key] = told with { Wait = wait, At = Environment.TickCount64 };
            }

            tell = () => told.Tell(wait, sequence);
        }

        _ = tell();
    }

    /// <summary>Says again each wait whose reading a person would see change, or that has not been said for a while.</summary>
    private void SayWaits()
    {
        List<string> due;

        lock (_told)
        {
            var free = _queue.Left()?.FreeBytes ?? 0;

            due =
            [
                .. _told.Where(one => Environment.TickCount64 - one.Value.At >= SaidAgain.TotalMilliseconds
                    || Gigabytes(one.Value.Wait?.FreeBytes ?? 0) != Gigabytes(free)).Select(one => one.Key),
            ];
        }

        due.ForEach(Say);
    }

    private static string Gigabytes(long bytes) => (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>The place kept for a command that waited: until when, what watches it, and what it was let through for.</summary>
    private sealed record Room(long Until, CommandWatch Watch, ExpectedMemory For);

    /// <summary>How to tell one piece of work's broker, and what it was last told.</summary>
    private sealed record Told(
        Func<MemoryWait?, long, Task> Tell, TextWriter Output, CancellationToken Ends, MemoryWait? Wait = null, long At = 0);

    /// <summary>What is left, for the log.</summary>
    /// <param name="waits">What waits, so that the amount it goes on at is said too, or null for work that goes on.</param>
    private string Said(string? waits = null) => _queue.Left() is not { } memory ? string.Empty
        : $"{Gigabytes(memory.FreeBytes)} GB is left for new work"
            + (waits is null ? "." : $", and it goes on at {Gigabytes(_queue.NeededFor(waits, memory.TotalBytes))} GB.");

    /// <summary>Lets work go, one at a time, until nothing waits.</summary>
    /// <remarks><b>It ends with the queue and with no project</b>: the queue is the machine's, and one project ending must not leave
    /// another's work with nothing to let it go.</remarks>
    private async Task ReleaseAsync()
    {
        var output = TextWriter.Null;

        while (true)
        {
            try
            {
                await Task.Delay(Every).ConfigureAwait(false);
                DropEnded();
                await DropUnwantedAsync().ConfigureAwait(false);

                lock (_told)
                {
                    output = _told.Values.FirstOrDefault()?.Output ?? output;
                }

                if (await _queue.ReleaseAsync().ConfigureAwait(false) is { } went)
                {
                    await WriteAsync(went.Key, $"  {Named(went.Key)}: there is memory again, so it goes on. {Said()}")
                        .ConfigureAwait(false);
                    Say(went.Key);
                }
            }
#pragma warning disable CA1031 // One piece of work that fails must not leave the rest waiting for ever.
            catch (Exception failed)
            {
                try
                {
                    await output.WriteLineAsync($"  work that waited for memory failed: {Inert.Line(failed.Message)}").ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Nowhere to say it.
                }
            }
#pragma warning restore CA1031

            // Also takes back one whose work failed as it went.
            SayWaits();

            lock (_releasing)
            {
                if (_queue.Waiting.Count == 0)
                {
                    _runs = false;

                    return;
                }
            }
        }
    }
}
