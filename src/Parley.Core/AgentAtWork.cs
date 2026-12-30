namespace Parley.Core;

/// <summary>Whether an agent is at work, as far as anybody reports.</summary>
public enum Busy
{
    /// <summary>It has no turn and no background work that a turn can follow.</summary>
    No,

    /// <summary>Nobody can say: it is attached, and nobody reports its turns.</summary>
    Unknown,

    /// <summary>A turn runs for it.</summary>
    Turn,

    /// <summary>Its turn ended, and background work it started runs on.</summary>
    Background,
}

/// <summary>Whether one agent is at work, and what it said that work is for.</summary>
/// <param name="Agent">The agent.</param>
/// <param name="Now">Whether it is at work.</param>
/// <param name="Links">What its running tasks are linked to, and those that ended and whose result it has not finished reading. Empty
/// where such work does not count.</param>
/// <remarks>
/// <b>The one rule for busy</b> (SPEC.md §11.6). The broker reads it for the list of conversations and to archive, and every surface
/// for the conversation it shows.
/// </remarks>
public sealed record AgentAtWork(AgentName Agent, Busy Now, IReadOnlyList<TaskLink> Links)
{
    /// <summary>How many of its running tasks nobody said the place of: linked to no exchange and no conversation, or not listed. None
    /// where such work does not count.</summary>
    public int Unplaced { get; init; }

    /// <summary>Reads an agent's row.</summary>
    /// <param name="agent">The row, with what its node reported.</param>
    /// <returns>Whether it is at work, and on what it said.</returns>
    public static AgentAtWork Of(AgentRecord agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        var now = BusyOf(agent);
        var turns = agent.Turns ?? TurnStanding.Unreported;

        // A start that waits for memory does not end work that already runs, nor the turn that is to read its result.
        var counts = now is Busy.Turn or Busy.Background
            || (now == Busy.No && Heard(agent) && !agent.Stopped && RunnerHeld(agent) is null);

        return new AgentAtWork(agent.Name, now, !counts ? [] :
        [
            .. turns.Named.Select(task => task.Link)
                .Concat(turns.Ended.Where(work => work.Stopped is null).Select(work => work.Link))
                .OfType<TaskLink>()
                .Where(LinkedWork.Places)
                .Distinct(),
        ])
        {
            // The count is what the runner said and the list is bounded, so a task that is not listed has no known place either.
            Unplaced = counts ? Math.Max(0, turns.BackgroundTasks - turns.Named.Count(task => LinkedWork.Places(task.Link))) : 0,
        };
    }

    /// <summary>Whether an agent is at work.</summary>
    /// <param name="agent">Its row, with what its node reported.</param>
    /// <returns>Never <see cref="Busy.No"/> where nobody can say.</returns>
    public static Busy BusyOf(AgentRecord agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        if (PersonSeat.Is(agent.Name) || Facilitation.Is(agent.Name))
        {
            return Busy.No;
        }

        var turns = agent.Turns ?? TurnStanding.Unreported;

        // What its node last said describes another process than the one somebody opened (SPEC.md §11.7).
        if (agent.OpenOutside || !turns.Reported)
        {
            return agent.Presence == AgentPresence.Running ? Busy.Unknown : Busy.No;
        }

        if (turns.RunningSince is not null)
        {
            return Busy.Turn;
        }

        // Background work counts only where a turn can follow it.
        return turns.BackgroundTasks > 0 && Heard(agent) && !agent.Stopped
            && RunnerHeld(agent) is null && MemoryHeld(agent) is null
                ? Busy.Background
                : Busy.No;
    }

    /// <summary>Whether an agent is attached here and not known to be in a turn, so another project may have given it one.</summary>
    /// <param name="agent">Its row.</param>
    /// <returns>True when the other projects are worth asking (SPEC.md §11.6).</returns>
    public static bool MayTurnElsewhere(AgentRecord agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return !PersonSeat.Is(agent.Name) && !agent.OpenOutside && agent.Presence == AgentPresence.Running
            && agent.Turns?.RunningSince is null;
    }

    /// <summary>A row with the turn another project reports of the same agent.</summary>
    /// <param name="agent">The row.</param>
    /// <param name="since">When that turn began.</param>
    /// <returns>The row, changed only where <see cref="MayTurnElsewhere"/>.</returns>
    public static AgentRecord WithTurnElsewhere(AgentRecord agent, DateTimeOffset since)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return MayTurnElsewhere(agent)
            ? agent with { Turns = (agent.Turns ?? TurnStanding.Unreported) with { Reported = true, RunningSince = since } }
            : agent;
    }

    /// <summary>Why an agent's runner keeps it from turns, or null: only of a running agent that nothing else holds.</summary>
    /// <param name="agent">Its row.</param>
    /// <returns>The reason.</returns>
    public static RunnerProblem? RunnerHeld(AgentRecord agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return agent.Presence == AgentPresence.Running && !agent.Held ? agent.Turns?.Problem : null;
    }

    /// <summary>The wait for memory that holds an agent up, or null.</summary>
    /// <param name="agent">Its row.</param>
    /// <returns>Null while a turn runs, for an agent that is held, retired or being moved, and where only a command of a session
    /// opened beside the agent's own process waits.</returns>
    public static MemoryWait? MemoryHeld(AgentRecord agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return agent is { Held: false, Move: null, Turns: { RunningSince: null, Memory: { } wait } }
            && agent.Status != AgentStatus.Retired
            && (!wait.Opened || agent.OpenOutside)
                ? wait
                : null;
    }

    private static bool Heard(AgentRecord agent) =>
        agent is { Presence: AgentPresence.Running, OpenOutside: false, Turns.Reported: true };
}
