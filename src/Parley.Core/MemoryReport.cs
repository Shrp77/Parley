namespace Parley.Core;

/// <summary>How a computer counts its memory, which decides what the amounts of a <see cref="MemoryReport"/> mean.</summary>
public enum MemoryCount
{
    /// <summary>It cannot be read there, so nothing waits for it.</summary>
    NotRead,

    /// <summary>By what the system can still promise, as on Windows: a program is refused when a promise is.</summary>
    Promised,

    /// <summary>By what is available with what of the swap is free, as on Linux, which promises more than it has.</summary>
    AvailableAndSwap,
}

/// <summary>One reading of a computer's memory.</summary>
/// <param name="At">When.</param>
/// <param name="LeftBytes">What was left for new work.</param>
/// <param name="AvailableBytes">The RAM no program was using, as the system's own tools show it.</param>
/// <param name="Held">Whether work waited for memory then.</param>
public sealed record MemoryPoint(DateTimeOffset At, long LeftBytes, long AvailableBytes, bool Held);

/// <summary>One piece of work that waits for memory, in the order it is looked at: a small one may go before a large one that has no room.</summary>
/// <param name="Agent">The agent it is of, or empty for one of another project on the same computer: only its own broker is told whose it is.</param>
/// <param name="Since">When it began to wait.</param>
/// <param name="NeedsBytes">What must be left before it goes on.</param>
/// <param name="Kind">The kind of command, or empty for a start or a turn, and for a command whose kind is not known.</param>
/// <param name="ExpectsBytes">What it is expected to take.</param>
/// <param name="Learnt">Whether that was measured, and is not the first guess.</param>
/// <param name="Command">Whether a command waits, and not the agent's start or turn.</param>
public sealed record MemoryWaiter(
    string Agent, DateTimeOffset Since, long NeedsBytes, string Kind, long ExpectsBytes, bool Learnt, bool Command);

/// <summary>What the processes of one program have reserved together.</summary>
/// <param name="Program">The program's file name. Never its command line or a window's title, which may be private.</param>
/// <param name="Processes">How many there are.</param>
/// <param name="Bytes">What they have reserved.</param>
/// <param name="OfAnAgent">Whether an agent that Parley started, or something it started, runs them.</param>
public sealed record MemoryHolder(string Program, int Processes, long Bytes, bool OfAnAgent);

/// <summary>What a kind of command was measured to take in one repository.</summary>
/// <param name="Kind">The kind, such as <c>dotnet test</c>.</param>
/// <param name="Repository">The agent whose repository it ran in, without its machine.</param>
/// <param name="SetsAsideBytes">What is set aside for the next.</param>
/// <param name="Runs">How many runs are gone by.</param>
/// <param name="Known">Whether that is enough to go by. While it is not, what is set aside is the first guess.</param>
public sealed record MemoryKind(string Kind, string Repository, long SetsAsideBytes, int Runs, bool Known);

/// <summary>A computer's memory as its node reads it when a person asks (SPEC.md §11.6).</summary>
/// <param name="At">When it was read.</param>
/// <param name="Count">How this computer counts.</param>
/// <param name="LimitBytes">The most it can give out.</param>
/// <param name="LeftBytes">What is left for new work, less <paramref name="SetAsideBytes"/>.</param>
/// <param name="SetAsideBytes">What work just let through is still expected to take, which no program has reserved yet.</param>
/// <param name="RamBytes">The RAM it has.</param>
/// <param name="AvailableBytes">The RAM no program is using, as the system's own tools show it.</param>
/// <param name="HoldBelowBytes">Under this new work waits, or 0 where nothing is held.</param>
/// <param name="ReleaseAtBytes">At this waiting work goes on.</param>
/// <param name="GuessBytes">What is set aside for a command whose kind is not known yet.</param>
/// <param name="RunsNeeded">How many runs it takes before a kind is known.</param>
public sealed record MemoryReport(
    DateTimeOffset At,
    MemoryCount Count,
    long LimitBytes,
    long LeftBytes,
    long SetAsideBytes,
    long RamBytes,
    long AvailableBytes,
    long HoldBelowBytes,
    long ReleaseAtBytes,
    long GuessBytes,
    int RunsNeeded)
{
    /// <summary>What waits, in the order it is looked at: a small one may go before a large one that has no room.</summary>
    public IReadOnlyList<MemoryWaiter> Waiting { get; init; } = [];

    /// <summary>The programs that have reserved the most, the largest first.</summary>
    public IReadOnlyList<MemoryHolder> Holders { get; init; } = [];

    /// <summary>What was read over the time asked for, the oldest first. Nothing stands for a time nobody read.</summary>
    public IReadOnlyList<MemoryPoint> Points { get; init; } = [];

    /// <summary>What was learnt of each kind of command, the largest first.</summary>
    public IReadOnlyList<MemoryKind> Kinds { get; init; } = [];
}
