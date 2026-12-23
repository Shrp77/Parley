namespace Parley.Core;

/// <summary>Why an agent may not close an exchange with its closing note (SPEC.md §5.6).</summary>
/// <remarks>
/// Each says what to do instead, so the agent can act on the refusal rather than guess which rule it met. A turn that is
/// not the agent's is <see cref="TransitionError.NotYourTurn"/>, as for any other move.
/// </remarks>
public enum AcceptProblem
{
    /// <summary>The exchange is a Request the agent received: it is answered with a Result.</summary>
    NotYourRequest = 1,

    /// <summary>
    /// The receiver is not the person, or the requester is Parley: only an agent's own Request to the person ends this way.
    /// </summary>
    NotToThePerson = 2,

    /// <summary>The reply also named exchanges in <c>settles</c>, which is not given with a closing note.</summary>
    WithSettles = 3
}
