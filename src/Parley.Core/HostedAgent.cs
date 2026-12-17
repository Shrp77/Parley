namespace Parley.Core;

/// <summary>An agent a broker's own process runs, which ends when that process does (SPEC.md §14).</summary>
/// <param name="Name">The agent.</param>
/// <param name="Working">Whether it is in a turn, one that ran past its time included.</param>
/// <param name="BackgroundTasks">How many background tasks it has running.</param>
public sealed record HostedAgent(AgentName Name, bool Working, int BackgroundTasks);
