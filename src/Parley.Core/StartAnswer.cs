namespace Parley.Core;

/// <summary>What came of a person's start of an agent (SPEC.md §10.2).</summary>
/// <param name="Asked">Whether a node was asked to start it, and did not answer that it cannot.</param>
/// <param name="Setup">Why its checkout stopped it, as its node read it just now; null when nothing did, or it did not say.</param>
public sealed record StartAnswer(bool Asked, SetupProblem? Setup = null);
