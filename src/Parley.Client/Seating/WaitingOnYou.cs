using Parley.Client.Rendering;
using Parley.Core;

namespace Parley.Client.Seating;

/// <summary>One question waiting on the person, and where it was said.</summary>
/// <param name="Exchange">The exchange it is on.</param>
/// <param name="AskedUtc">When the latest thing the agent said in it was written.</param>
/// <param name="At">That message, which is what a surface shows when the question is chosen; null when none is held.</param>
/// <param name="Asked">What it says, in the agent's words, whole; a surface cuts it to the room it has.</param>
/// <param name="TodoFrom">
/// For a to-do (SPEC.md §5.3), the exchange whose Result handed it over, from the broker's record; null for a question.
/// </param>
/// <param name="ResultOwed">
/// Whether the agent opened the exchange with its Request to the person, so the person's Result is what closes it; false
/// for the person's own Request that the agent asked back about, which only the agent closes.
/// </param>
/// <remarks>
/// <paramref name="ResultOwed"/> is read from who opened the exchange, as the broker recorded it, never from the type of
/// the agent's latest message: after the person and the agent have each asked back once, that message is a Clarify and
/// the Request is still the agent's (owner, exchange #178).
/// </remarks>
public sealed record WaitingQuestion(
    long Exchange, DateTimeOffset AskedUtc, long? At, string Asked, long? TodoFrom = null, bool ResultOwed = false)
{
    /// <summary>Gets the steps held under it, whole and in their order (SPEC.md §5.3).</summary>
    /// <value>Empty for most. Drawn by <see cref="HeldStepWords"/>, and counted by nothing: none of them is asked for yet.</value>
    public IReadOnlyList<string> HeldSteps { get; init; } = [];

    /// <summary>Gets the agents that wait on the agent asking, in this conversation.</summary>
    /// <value>
    /// Only on the agent's oldest question, by when it last wrote there, and empty when nobody waits on it. They wait on the agent; that they wait for
    /// this question is not known.
    /// </value>
    public IReadOnlyList<AgentName> HeldUp { get; init; } = [];
}

/// <summary>One agent and every question of its waiting on the person in a conversation.</summary>
/// <param name="Peer">The agent.</param>
/// <param name="Questions">Its questions, oldest first.</param>
public sealed record WaitingOn(AgentName Peer, IReadOnlyList<WaitingQuestion> Questions);

/// <summary>
/// What is waiting on the person in one conversation, one entry per agent (SPEC.md §5.6).
/// </summary>
/// <remarks>
/// <para>
/// <b>Every question, not one per agent.</b> <see cref="Pairing"/> keeps one exchange per peer, picked by the order the
/// wait-for graph lists its edges. This keeps all of them, so the person sees how many there are and can reach each one.
/// </para>
/// <para>
/// <b>One derivation for both surfaces</b>, so the terminal's room and the web page cannot disagree about who is waiting
/// on the person or how many questions each has.
/// </para>
/// <para>
/// A question is an exchange in this conversation, still open, on which the person owes the next move — the agent's own
/// request, or the person's request that the agent asked back about. What it shows is the latest thing the agent said in
/// it, because that is what the person owes a reply to.
/// </para>
/// </remarks>
public static class WaitingOnYou
{
    /// <summary>Reads what is waiting on the person.</summary>
    /// <param name="export">The conversation.</param>
    /// <param name="waiting">The wait-for graph, as the broker reports it across the deployment.</param>
    /// <param name="me">The person.</param>
    /// <returns>One entry per agent with something waiting, ordered by name so a screen does not reorder under a reader.</returns>
    /// <exception cref="ArgumentNullException">Any argument is <see langword="null"/>.</exception>
    public static IReadOnlyList<WaitingOn> From(
        ConversationExport export,
        IReadOnlyList<WaitingEdge> waiting,
        AgentName me)
    {
        ArgumentNullException.ThrowIfNull(export);
        ArgumentNullException.ThrowIfNull(waiting);

        var open = export.Exchanges
            .Where(e => e.State == ExchangeState.Open)
            .ToDictionary(e => e.ExchangeId);
        var heldUp = HeldUp(export, waiting, me);

        return [.. waiting
            .Where(edge => edge.WaitedOn == me && edge.Waiter != me && open.ContainsKey(edge.ExchangeId))
            .DistinctBy(edge => edge.ExchangeId)
            .GroupBy(edge => edge.Waiter)
            .OrderBy(group => group.Key.Value, StringComparer.Ordinal)
            .Select(group => new WaitingOn(
                group.Key,
                [.. group
                    .OrderBy(edge => edge.ExchangeId)
                    .Select(edge => Question(export, open[edge.ExchangeId], group.Key, me) with
                    {
                        HeldUp = heldUp.GetValueOrDefault(edge.ExchangeId, [])
                    })]))];
    }

    /// <summary>Who waits on each agent that waits on the person, in one conversation.</summary>
    /// <param name="export">The conversation.</param>
    /// <param name="waiting">The wait-for graph.</param>
    /// <param name="me">The person.</param>
    /// <returns>For the oldest exchange each such agent waits on the person for, the agents waiting on it, by name.</returns>
    /// <exception cref="ArgumentNullException">Any argument is <see langword="null"/>.</exception>
    /// <remarks>
    /// The oldest is the one whose latest words from the agent are the oldest, which is the first of its entries in a list of
    /// what waits: an exchange the person wrote back on, and was answered on, moves down that list.
    /// Only waits on exchanges in this conversation count, and never the facilitator's, whose question to an agent holds no
    /// work up.
    /// </remarks>
    public static IReadOnlyDictionary<long, IReadOnlyList<AgentName>> HeldUp(
        ConversationExport export, IReadOnlyList<WaitingEdge> waiting, AgentName me)
    {
        ArgumentNullException.ThrowIfNull(export);
        ArgumentNullException.ThrowIfNull(waiting);

        var open = export.Exchanges.Where(e => e.State == ExchangeState.Open).Select(e => e.ExchangeId).ToHashSet();
        var here = waiting.Where(edge => open.Contains(edge.ExchangeId)).ToList();
        var behind = here
            .Where(edge => edge.WaitedOn != me && edge.Waiter != me && !Facilitation.Is(edge.Waiter))
            .ToLookup(edge => edge.WaitedOn, edge => edge.Waiter);

        return here
            .Where(edge => edge.WaitedOn == me && edge.Waiter != me && behind.Contains(edge.Waiter))
            .GroupBy(edge => edge.Waiter)
            .ToDictionary(
                group => group.MinBy(edge => (Said(export, edge.ExchangeId, group.Key)?.Id ?? 0, edge.ExchangeId))!.ExchangeId,
                group => (IReadOnlyList<AgentName>)[.. behind[group.Key].Distinct().OrderBy(agent => agent.Value, StringComparer.Ordinal)]);
    }

    /// <summary>The latest thing an agent said in an exchange, which is where a question of its stands on a page.</summary>
    private static Message? Said(ConversationExport export, long exchange, AgentName peer) =>
        export.Messages.LastOrDefault(message => message.ExchangeId == exchange && message.From == peer);

    /// <summary>One question, as the conversation holds it.</summary>
    /// <param name="export">The conversation.</param>
    /// <param name="exchange">Its exchange.</param>
    /// <param name="peer">The agent waiting on it.</param>
    /// <param name="me">The person.</param>
    /// <returns>The question.</returns>
    private static WaitingQuestion Question(ConversationExport export, ExchangeSnapshot exchange, AgentName peer, AgentName me)
    {
        var said = Said(export, exchange.ExchangeId, peer);

        // The opening Request, when the export holds it, says who opened the exchange as well as the broker's record does;
        // a summary holds only each sender's newest message, so the record is read first.
        var opener = exchange.Requester
            ?? export.Messages.FirstOrDefault(m => m.ExchangeId == exchange.ExchangeId && m.Type == MessageType.Request)?.From;

        return new WaitingQuestion(
            exchange.ExchangeId,
            said?.CreatedUtc ?? exchange.OpenedUtc,
            said?.Id,
            said is null ? string.Empty : PayloadShape.Spoken(said.PayloadJson),
            ResultTodos.RaisedBy(exchange.RequestGroup),
            opener is { } opened && opened != me)
        {
            HeldSteps = exchange.HeldSteps
        };
    }
}
