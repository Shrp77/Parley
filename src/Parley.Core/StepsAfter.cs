namespace Parley.Core;

/// <summary>
/// What became of the steps held under an exchange when it ended (SPEC.md §5.3): the one opened next, and those that were
/// not handed over.
/// </summary>
/// <param name="ExchangeId">The exchange that ended.</param>
/// <param name="NextExchange">The exchange the next step waits on the person as, or <see langword="null"/> when none was opened.</param>
/// <param name="NextLine">That step, or <see langword="null"/> likewise.</param>
/// <param name="NotHandedOver">
/// The steps that ended with it, in their order. The person was never asked for them, and only the agent can hand them over
/// again.
/// </param>
/// <remarks>
/// For the agent that ordered the steps, whose own words they are: beside the message that says how the exchange ended, or in
/// the reply when the agent ended it itself, which <c>read_exchange</c> repeats. Steps still held under the next one are named by
/// neither, because nothing happened to them.
/// </remarks>
public sealed record StepsAfter(
    long ExchangeId,
    long? NextExchange,
    string? NextLine,
    IReadOnlyList<string> NotHandedOver)
{
    /// <summary>Gets how many more were not handed over than <see cref="NotHandedOver"/> lists.</summary>
    /// <value>
    /// Above zero only in the reply to a message that ended several exchanges, and beside a message so long, with the list of the agent's own Requests beside it, that they do not
    /// fit one collection (<see cref="StepLines"/>).
    /// </value>
    public int LeftOut { get; init; }
}
