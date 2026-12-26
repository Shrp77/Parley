namespace Parley.Core;

/// <summary>An agent's start or turn that its node holds until the machine has memory for it.</summary>
/// <param name="Since">When it began to wait.</param>
/// <param name="FreeBytes">What the machine could still give out when its node last looked.</param>
/// <param name="NeedsBytes">What must be free before it goes on.</param>
/// <param name="Opened">Whether only a command of a session a person opened waits, so nothing of the agent's own does.</param>
/// <remarks>Never lost and never timed out: it goes on when there is room, or when the person asks for it anyway.</remarks>
public sealed record MemoryWait(DateTimeOffset Since, long FreeBytes, long NeedsBytes, bool Opened = false);
