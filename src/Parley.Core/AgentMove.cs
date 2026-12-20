namespace Parley.Core;

/// <summary>What a person's move of a repository waits for (SPEC.md §14).</summary>
public enum MoveStep
{
    /// <summary>The agent's process has not gone yet: it finishes its turn first, however long that takes.</summary>
    Stopping,

    /// <summary>A session the person opened themselves is attached. Only they can close it.</summary>
    OpenOutside,

    /// <summary>A process a node that is gone left running is attached. Only a person's kill ends it.</summary>
    LeftRunning,

    /// <summary>The agent's machine is not connected, so nothing can say whether its process has gone.</summary>
    NoNode,

    /// <summary>Nothing of Parley's has the folder open, and nothing can start the agent: the folder can be moved.</summary>
    Safe,
}

/// <summary>A person's move of an agent's repository, as one project's broker sees it (SPEC.md §14).</summary>
/// <param name="Started">When they started it.</param>
/// <param name="From">The folder it is leaving, on one neutralised line.</param>
/// <param name="Step">What it waits for now.</param>
/// <param name="Stopped">When the broker heard the agent's process go, or null when it did not hear it, as after a start of the broker.</param>
public sealed record AgentMove(DateTimeOffset Started, string From, MoveStep Step, DateTimeOffset? Stopped = null)
{
    /// <summary>Gets whether the agent is still frozen when the move ends, because the person had frozen it before they started it.</summary>
    public bool StaysFrozen { get; init; }
}
