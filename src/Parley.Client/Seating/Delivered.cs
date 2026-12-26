using Parley.Core;

namespace Parley.Client.Seating;

/// <summary>
/// One message that has been handed to a person.
/// </summary>
/// <param name="Message">The message as the broker recorded it.</param>
/// <remarks>
/// <para>
/// Held rather than re-read, because there is nothing to re-read it from: a collection takes what is
/// waiting at least once, as every collection does (SPEC.md §6). This is the surface keeping what a running adapter would keep in a model's context.
/// </para>
/// <para>
/// <b>The §13 envelope is deliberately not kept.</b> The broker builds it so an adapter delivering another
/// participant's words into a <em>model's</em> context cannot forget the framing. There is no model here:
/// the surfaces render the same facts structurally, and a string nothing reads is how a guard lapses.
/// </para>
/// </remarks>
public sealed record Delivered(Message Message)
{
    /// <summary>For a to-do (SPEC.md §5.3), the exchange whose Result handed it to the person; null otherwise.</summary>
    /// <value>Read from the broker's record of the exchange, never from the message's words.</value>
    /// <remarks>Set only where what is owed is read from the conversation; mail just collected does not say.</remarks>
    public long? TodoFrom { get; init; }

    /// <summary>Gets a value indicating whether Mark done is offered: a to-do the person still owes.</summary>
    /// <value><see langword="true"/> for an open to-do.</value>
    /// <remarks>
    /// Whether the agent's latest word on it is the to-do or a reply to the person asking back, the person is its receiver
    /// and owes the move, so a Result from them is always theirs to send.
    /// </remarks>
    public bool CanMarkDone => TodoFrom is not null;

    /// <summary>
    /// Whether the exchange was opened by the agent's Request to the person, read from the conversation; null where what
    /// is owed was not read from one.
    /// </summary>
    /// <value>
    /// <see langword="true"/> for an agent's Request, however many times each side has asked back; <see langword="false"/>
    /// for the person's own Request that the agent asked back about.
    /// </value>
    /// <remarks>
    /// Set where what is owed is read from the conversation (<see cref="WaitingOnThePerson"/>). Mail just collected does
    /// not say, and there the message's own type decides, which is right for a Request and wrong only for a Clarify on an
    /// agent's Request.
    /// </remarks>
    public bool? ResultOwedHere { get; init; }

    /// <summary>Gets the steps held under it, whole and in their order (SPEC.md §5.3).</summary>
    /// <value>Empty for most, and for mail just collected, which does not say.</value>
    public IReadOnlyList<string> HeldSteps { get; init; } = [];

    /// <summary>Gets the agents that wait, in this conversation, on the agent that sent it.</summary>
    /// <value>As <see cref="WaitingQuestion.HeldUp"/>: only on that agent's oldest question there, and empty otherwise.</value>
    public IReadOnlyList<AgentName> HeldUp { get; init; } = [];

    /// <summary>Gets a value indicating whether the person now owes a Result on this exchange.</summary>
    /// <value>
    /// <see langword="true"/> on an agent's Request to the person: the Request itself, or, where <see cref="ResultOwedHere"/>
    /// was read, the agent's reply to the person asking back.
    /// </value>
    /// <remarks>
    /// <para>
    /// It decides whether a Result form is offered, and offering one for anything else invites a refusal.
    /// </para>
    /// <para>
    /// <b>Who opened the exchange decides, not the latest message's type</b> (owner, exchange #178). After a reply each
    /// way, the agent's latest is a Clarify, and the Request is still the agent's to the person, whose Result closes it.
    /// </para>
    /// </remarks>
    public bool OwesResult => ResultOwedHere ?? Message.Type == MessageType.Request;

    /// <summary>Gets a value indicating whether this is a clarification the person owes only a reply to.</summary>
    /// <value><see langword="true"/> for a Clarify on the person's own Request.</value>
    /// <remarks>A Clarify on an agent's Request is <see cref="OwesResult"/>: the person may ask back or answer and close.</remarks>
    public bool OwesReply => !OwesResult && Message.Type == MessageType.Clarify;

    /// <summary>Gets a value indicating whether anything is owed on this message at all.</summary>
    /// <value><see langword="true"/> when a Result or a reply is owed.</value>
    public bool Owes => OwesResult || OwesReply;

    /// <summary>The items a Result for this Request must give one outcome each.</summary>
    /// <returns>The one item, <see cref="PayloadShape.WholeRequest"/>; empty when this is not a Request.</returns>
    /// <remarks>
    /// A Request is answered as a whole, as the broker's own close answers one (SPEC.md §5.1), so a person
    /// holding it always has a form to answer it by.
    /// </remarks>
    public IReadOnlyList<string> Items() => OwesResult ? [PayloadShape.WholeRequest] : [];
}
