using System.Globalization;
using Parley.Client.Rendering;
using Parley.Core;

namespace Parley.Client.Views;

/// <summary>What every surface says about an agent whose start or turn waits until its machine has memory for it.</summary>
/// <remarks>
/// One place for the words, so no surface can come to call it stopped or say there is nothing to do: it has work, and goes on by
/// itself. "Left for new work" and not "free": on Windows it is what the system can still promise, which can be far less than what Task
/// Manager shows as free, and what work just let through is expected to take is counted as gone.
/// </remarks>
public static class MemoryHolds
{
    /// <summary>What it is doing, with no times, so one state is one heading.</summary>
    public const string Reason = "waiting for memory";

    /// <summary>What a person may do about it.</summary>
    public const string Act = "Start anyway";

    /// <summary>What opens the page that shows how the memory of its computer stands.</summary>
    public const string See = "See memory";

    /// <summary>What happens if the person does nothing, when the agent's own start, turn or command waits.</summary>
    public const string Next = "Parley starts it by itself when there is room.";

    /// <summary>What happens if the person does nothing, for a session that somebody opened: Parley gives it no turn.</summary>
    public const string NextOutside = "It is for a session opened outside Parley, which tries again itself.";

    /// <summary>What was done once the person pressed <see cref="Act"/>.</summary>
    public const string LetThrough = "It was let through, though the machine is short of memory.";

    /// <summary>What is said when it had stopped waiting before the press landed.</summary>
    public const string NoLonger = "It no longer waits for memory, so nothing was asked.";

    /// <summary>What <see cref="Act"/> comes to, before a person agrees to it.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The words.</returns>
    public static string Asks(string agent) =>
        $"'{agent}' goes on now, though its machine is short of memory. If memory runs out, programs on that machine can fail, "
        + "Parley among them. Nothing is lost by waiting.";

    /// <summary>The wait that holds an agent up, or null: what every surface says it is doing goes by this.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>As <see cref="AnyFor"/>, and null when only a command of a session opened beside the agent's own process waits: the
    /// agent is then as busy, as idle or as stopped as it would be without it.</returns>
    public static MemoryWait? HeldBy(AgentRecord agent) => AgentAtWork.MemoryHeld(agent);

    /// <summary>Whatever waits for an agent, so what <see cref="Act"/> would let through, or null.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>Null while a turn runs, since it is then at work, and for one held, retired or being moved. A session a person opened
    /// has one when a command of its waits.</returns>
    public static MemoryWait? AnyFor(AgentRecord agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return agent is { Held: false, Move: null, Turns: { RunningSince: null, Memory: { } wait } }
            && agent.Status != AgentStatus.Retired
                ? wait
                : null;
    }

    /// <summary>What a list says it is doing.</summary>
    /// <param name="wait">The wait.</param>
    /// <param name="now">Now, or null for the system's.</param>
    /// <param name="clock">The zone, or null for this machine's.</param>
    /// <returns><c>waiting for memory since 19:20</c>, with the day when it is not today.</returns>
    public static string State(MemoryWait wait, DateTimeOffset? now = null, PersonClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(wait);

        clock ??= PersonClock.Here;
        var today = clock.DayOf(wait.Since) == clock.DayOf(now ?? DateTimeOffset.UtcNow);

        return $"{Reason} since {(today ? string.Empty : LocalTime.DayMonth(wait.Since, clock) + " at ")}{LocalTime.ShortClock(wait.Since, clock)}";
    }

    /// <summary>How much there is and how much it needs.</summary>
    /// <param name="wait">The wait.</param>
    /// <returns><c>2.0 GB is left for new work and it needs 8.0 GB.</c></returns>
    public static string Amounts(MemoryWait wait)
    {
        ArgumentNullException.ThrowIfNull(wait);

        return $"{Gigabytes(wait.FreeBytes)} GB is left for new work and it needs {Gigabytes(wait.NeedsBytes)} GB.";
    }

    /// <summary>The whole sentence.</summary>
    /// <param name="agent">What the surface calls the agent.</param>
    /// <param name="wait">The wait.</param>
    /// <returns><c>orders is waiting for memory since 19:20. 2.0 GB is left for new work and it needs 8.0 GB.</c></returns>
    public static string Says(string agent, MemoryWait wait) => $"{agent} is {State(wait)}. {Amounts(wait)}";

    /// <summary>An amount with one decimal and no unit.</summary>
    /// <param name="bytes">The amount.</param>
    /// <returns><c>7.6</c></returns>
    internal static string Gigabytes(long bytes) => (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture);
}
