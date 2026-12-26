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
    private readonly ConcurrentDictionary<string, long> _rooms = new(StringComparer.Ordinal);
    private bool _runs;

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

    /// <summary>What waits, in the order it will go.</summary>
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
    /// <returns>A task that completes once it is done or queued.</returns>
    internal async Task PassAsync(
        string agent, string? project, bool person, Func<Task> go, Func<MemoryWait?, long, Task> tell, TextWriter output,
        CancellationToken cancellationToken)
    {
        _ = await AskAsync(Key(agent, project), agent, person, go, ExpectedMemory.Turn, now: null, "waiting for memory", tell, output, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Whether an agent may start a heavy command now; when it may not, it waits and is told when there is room.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="project">The project that asked, or null.</param>
    /// <param name="wake">Tells the agent that there is room, once there is.</param>
    /// <param name="tell">As for <see cref="PassAsync"/>.</param>
    /// <param name="output">Where to report.</param>
    /// <param name="cancellationToken">Ends with the node.</param>
    /// <returns>Null when it may start now, or how much there is and how much it needs.</returns>
    internal async Task<MemoryWait?> AskRoomAsync(
        string agent, string? project, Func<Task> wake, Func<MemoryWait?, long, Task> tell, TextWriter output,
        CancellationToken cancellationToken)
    {
        var key = Key(agent, project) + CommandSuffix;

        // It waited its turn already, so it does not wait a second time for the same command.
        if (_rooms.TryRemove(key, out var kept) && Environment.TickCount64 < kept)
        {
            return null;
        }

        var may = await AskAsync(
            key,
            agent,
            person: false,
            () =>
            {
                _rooms[key] = Environment.TickCount64 + (long)RoomKept.TotalMilliseconds;

                return wake();
            },
            ExpectedMemory.Command,

            // Let through as it asks: it is told by the answer, and a turn for it would be one too many.
            now: static () => Task.CompletedTask,
            "its command is waiting for memory", tell, output, cancellationToken).ConfigureAwait(false);

        if (may)
        {
            return null;
        }

        var work = _queue.Waiting.FirstOrDefault(one => one.Key == key);

        // Gone from the queue already: there was room meanwhile, and asking again finds it kept.
        return work is not null ? WaitOf(work) : null;
    }

    private async Task<bool> AskAsync(
        string key, string agent, bool person, Func<Task> go, ExpectedMemory expects, Func<Task>? now, string state, Func<MemoryWait?, long, Task> tell,
        TextWriter output, CancellationToken cancellationToken)
    {
        var waited = _queue.Waiting.Any(work => work.Key == key);

        if (await _queue.AskAsync(key, person, go, expects, now).ConfigureAwait(false))
        {
            return true;
        }

        lock (_told)
        {
            _told[OfAgent(key)] = new Told(tell);
        }

        // Asked again by a broker that may hold nothing of it.
        Say(key);

        if (waited)
        {
            return false;
        }

        await output.WriteLineAsync($"  {Inert.Line(agent)}: {state}. {Said()}").ConfigureAwait(false);

        lock (_releasing)
        {
            if (_runs)
            {
                return false;
            }

            _runs = true;
        }

        _ = ReleaseAsync(output, cancellationToken);

        return false;
    }

    /// <summary>Takes an agent's waiting work out, as a stop or a freeze of it does.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="project">The project that asked, or null.</param>
    internal void Remove(string agent, string? project)
    {
        var key = Key(agent, project);

        if (_queue.Remove(key) | _queue.Remove(key + CommandSuffix))
        {
            Say(key);
        }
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
        }
        finally
        {
            Say(key);
        }
    }

    // No agent's name holds this character, so a command's key never reads as another agent's.
    private const string CommandSuffix = "#command";

    private static string Key(string agent, string? project) => $"{project}/{agent}";

    private static string OfAgent(string key) => key.EndsWith(CommandSuffix, StringComparison.Ordinal) ? key[..^CommandSuffix.Length] : key;

    private MemoryWait? WaitOf(WaitingWork work) => Read() is { } memory
        ? new MemoryWait(work.SinceUtc, memory.FreeBytes, _limits(memory.TotalBytes).ReleaseAt)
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

            var work = _queue.Waiting.FirstOrDefault(one => OfAgent(one.Key) == key);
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
            var free = Read()?.FreeBytes ?? 0;

            due =
            [
                .. _told.Where(one => Environment.TickCount64 - one.Value.At >= SaidAgain.TotalMilliseconds
                    || Gigabytes(one.Value.Wait?.FreeBytes ?? 0) != Gigabytes(free)).Select(one => one.Key),
            ];
        }

        due.ForEach(Say);
    }

    private static string Gigabytes(long bytes) => (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>How to tell one piece of work's broker, and what it was last told.</summary>
    private sealed record Told(Func<MemoryWait?, long, Task> Tell, MemoryWait? Wait = null, long At = 0);

    private string Said()
    {
        if (Read() is not { } memory)
        {
            return string.Empty;
        }

        return $"{Gigabytes(memory.FreeBytes)} GB is free, and it goes on at {Gigabytes(_limits(memory.TotalBytes).ReleaseAt)} GB.";
    }

    private async Task ReleaseAsync(TextWriter output, CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                await Task.Delay(Every, cancellationToken).ConfigureAwait(false);

                if (await _queue.ReleaseAsync().ConfigureAwait(false) is { } went)
                {
                    Say(went.Key);
                    await output.WriteLineAsync($"  {Inert.Line(OfAgent(went.Key)[(went.Key.IndexOf('/', StringComparison.Ordinal) + 1)..])}: there is memory again, so it goes on.")
                        .ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The node is stopping: the broker asks again for what waited when it next starts.
                lock (_releasing)
                {
                    _runs = false;
                }

                return;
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
