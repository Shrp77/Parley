namespace Parley.Core;

/// <summary>
/// Why an agent may not end its own Request to the person: with a closing note after their reply, or by withdrawing it
/// while it waits on them (SPEC.md §5.6).
/// </summary>
/// <remarks>
/// Each says what to do instead, so the agent can act on the refusal rather than guess which rule it met. A closing note
/// sent before the person replied is <see cref="TransitionError.NotYourTurn"/>, as for any other move.
/// </remarks>
public enum AcceptProblem
{
    /// <summary>The exchange is a Request the agent received: it is answered with a Result.</summary>
    NotYourRequest = 1,

    /// <summary>
    /// The receiver is not the person, or the requester is Parley: only an agent's own Request to the person ends this way.
    /// </summary>
    NotToThePerson = 2,

    /// <summary>The reply also named exchanges in <c>settles</c>, which is given with neither.</summary>
    WithSettles = 3,

    /// <summary>
    /// The agent is withdrawing a Request while the person's reply on it is unanswered: their words are read before
    /// anything ends, and once the agent has answered it may withdraw.
    /// </summary>
    Replied = 4,

    /// <summary>The reply asked for both endings. An exchange allows one or the other.</summary>
    Both = 5
}
