namespace Parley.Core;

/// <summary>What came of a person's start or restart of an agent (SPEC.md §10.2).</summary>
/// <param name="Asked">Whether a node was asked, and did not answer that it cannot.</param>
/// <param name="Setup">Why its checkout stopped it, as its node read it just now; null when nothing did, or it did not say.</param>
/// <param name="Memory">The wait, when the start was taken and its machine is short of memory; null otherwise.</param>
/// <param name="NoLongerStopped">Whether it ended a stop of the agent, whatever became of the launch.</param>
public sealed record StartAnswer(bool Asked, SetupProblem? Setup = null, MemoryWait? Memory = null, bool NoLongerStopped = false);
