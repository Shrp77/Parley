namespace Parley.Core;

/// <summary>An open exchange whose latest message an agent has collected, and whose next word is that agent's (SPEC.md §10.1).</summary>
/// <param name="Id">The exchange.</param>
/// <param name="Conversation">The conversation it is in.</param>
/// <param name="Waiting">The participant waiting for that word.</param>
/// <param name="OwnRequest">Whether the exchange is the agent's own Request, which <paramref name="Waiting"/> replied on.</param>
/// <remarks>
/// Names and numbers only, never what the exchange says: those are another participant's words, which reach an agent inside
/// the envelope of §13 or as a record it asked to read (§5.8).
/// </remarks>
public sealed record OwedExchange(long Id, string Conversation, AgentName Waiting, bool OwnRequest);
