namespace Parley.Core;

/// <summary>What became of an agent's process when it was stopped (SPEC.md §14).</summary>
public enum StopProcess
{
    /// <summary>Its node was asked to stop it: once its turn is over, or at once where the person said not to wait.</summary>
    Stopping,

    /// <summary>Nothing was attached under the name and no turn was running. A node that started its process is told all the same.</summary>
    NotRunning,

    /// <summary>It runs only as a process Parley did not start (§11.7), so no node can end it. It is stopped all the same: nothing will start it again.</summary>
    OpenOutside,

    /// <summary>
    /// It runs as a process a node that is gone left running (§11.1), which no node can stop at the end of its turn: only a
    /// person's kill ends it. It is stopped all the same: nothing will start it again.
    /// </summary>
    LeftRunning,

    /// <summary>No node that starts it is joined for its machine, so nothing could be asked. The stop is recorded and stands when the node returns.</summary>
    NoNode
}

/// <summary>What stopping an agent did, in one project.</summary>
/// <param name="Changed"><see langword="false"/> when the agent was stopped already.</param>
/// <param name="Process">What became of its process.</param>
/// <remarks>
/// A stop is recorded whatever the process did: what a person decided is that nothing starts the agent, and that stays true
/// when its process cannot be ended from here.
/// </remarks>
public sealed record StopResult(bool Changed, StopProcess Process)
{
    /// <summary>Gets whether it did anything: the agent was not stopped before, or its node was asked to end its process.</summary>
    public bool Acted => Changed || Process == StopProcess.Stopping;
}
