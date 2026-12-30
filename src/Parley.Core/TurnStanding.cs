namespace Parley.Core;

/// <summary>What an agent's node has said about the turns it gives it (SPEC.md §11.6).</summary>
/// <param name="Reported">
/// Whether anybody reports this agent's turns at all. False for an agent attached from somebody's editor, which no
/// node gives a turn: such an agent is unknown, never stopped.
/// </param>
/// <param name="RunningSince">When the turn running now began, or null when none is.</param>
/// <param name="LastEnded">When the most recent turn ended, or null before the first.</param>
/// <param name="LastClean">Whether that turn finished cleanly.</param>
/// <param name="LastPermissionDenials">How many tool calls that turn had refused for want of permission.</param>
/// <param name="BackgroundTasks">
/// How many background tasks the agent has running, as its node last said: sub-agents or commands it started and did not
/// wait for. Its turn has ended, but it is not idle: it begins a turn of its own when one finishes.
/// </param>
/// <param name="Tasks">
/// Each running task by name, as far as the node listed them (feature 043), or null when nobody named any. There may be
/// fewer than <paramref name="BackgroundTasks"/>: the count is what the runner said, the list is bounded.
/// </param>
/// <param name="Problem">
/// Why the agent's runner cannot take turns, as its node last said, or null when nothing is known to stop it.
/// </param>
/// <param name="Setup">
/// Why the agent's checkout gives its tools no name, as its node last read it, or null when nothing is known to stop it.
/// Never while a session of it is attached: that one took its name before the file changed, and works.
/// </param>
/// <param name="SetupRight">
/// Whether its node has read the checkout since it joined and found it set up. False while nothing has been read, which is not
/// the same as nothing being wrong.
/// </param>
/// <param name="Memory">The start or turn its node holds until the machine has memory for it, or null when none waits.</param>
/// <param name="Linked">
/// The background work the agent linked to an exchange or a conversation and that has ended: what its next turn is still to read, and
/// what it stopped working on. Null when nothing is known.
/// </param>
/// <remarks>
/// <para>
/// <b>Why it exists</b>: an agent that tried a command nobody was there to approve ends its turn without a
/// word, and "picked up and not answered" is all a surface could otherwise see, which an agent mid-task and an
/// agent that has stopped both look like. The node knows the difference, so it says.
/// </para>
/// <para>
/// One record rather than five fields on <see cref="AgentRecord"/>, because they are one fact about the agent and travel
/// or do not travel together. Operator-only: the agent roster carries none of it (§10.1).
/// </para>
/// </remarks>
public sealed record TurnStanding(
    bool Reported,
    DateTimeOffset? RunningSince,
    DateTimeOffset? LastEnded,
    bool LastClean,
    int LastPermissionDenials,
    int BackgroundTasks = 0,
    IReadOnlyList<BackgroundTask>? Tasks = null,
    RunnerProblem? Problem = null,
    SetupProblem? Setup = null,
    bool SetupRight = false,
    MemoryWait? Memory = null,
    IReadOnlyList<LinkedWork>? Linked = null)
{
    /// <summary>Each running task by name; empty when none is listed.</summary>
    public IReadOnlyList<BackgroundTask> Named => Tasks ?? [];

    /// <summary>The linked work that ended; empty when none is known.</summary>
    public IReadOnlyList<LinkedWork> Ended => Linked ?? [];

    /// <summary>Nobody reports this agent's turns.</summary>
    public static TurnStanding Unreported { get; } = new(false, null, null, false, 0);
}
