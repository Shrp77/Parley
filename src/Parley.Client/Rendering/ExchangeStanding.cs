using System.Globalization;
using Parley.Core;

namespace Parley.Client.Rendering;

/// <summary>How an exchange stands, in the few kinds a surface colours.</summary>
public enum StandingKind
{
    /// <summary>Something is still owed on it.</summary>
    Open,

    /// <summary>Finished.</summary>
    Done,

    /// <summary>Finished blocked.</summary>
    Blocked,

    /// <summary>Closed before it finished.</summary>
    Closed,

    /// <summary>Settled in another exchange, or taken back by the agent that asked.</summary>
    Settled,
}

/// <summary>How an exchange stands, in a word or two, as every surface says it (specs/071-exchange-chip, feature 084).</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Word">The words, such as <c>Open</c> or <c>Settled in #9</c>. They carry the state without any colour.</param>
/// <remarks>Read from the exchange's record, never from a message's words, so no agent can make its work look finished by saying so.</remarks>
public readonly record struct ExchangeStanding(StandingKind Kind, string Word)
{
    /// <summary>The word for a request the agent that asked took back.</summary>
    public const string Withdrawn = "Withdrawn";

    /// <summary>Says how an exchange stands.</summary>
    /// <param name="state">Whether it is open.</param>
    /// <param name="outcome">How it ended; <see langword="null"/> while it is open, or when the broker did not say.</param>
    /// <param name="settledBy">The exchange that settled it, when one did.</param>
    /// <returns>The standing.</returns>
    /// <remarks>
    /// An agent's own request that it closed with a note after the person's reply came to an end, so it is of the kind Done and
    /// has the person's word for it, Closed (exchange #379).
    /// </remarks>
    public static ExchangeStanding Of(ExchangeState state, ExchangeOutcome? outcome, long? settledBy) =>
        state == ExchangeState.Open ? new(StandingKind.Open, "Open") : outcome switch
        {
            ExchangeOutcome.Complete => new(StandingKind.Done, "Done"),
            ExchangeOutcome.Blocked => new(StandingKind.Blocked, "Blocked"),
            ExchangeOutcome.Closed or null => new(StandingKind.Closed, "Closed"),
            ExchangeOutcome.Settled => new(StandingKind.Settled, settledBy is { } other
                ? string.Create(CultureInfo.InvariantCulture, $"Settled in #{other}")
                : "Settled"),
            ExchangeOutcome.Accepted => new(StandingKind.Done, "Closed"),
            ExchangeOutcome.Withdrawn => new(StandingKind.Settled, Withdrawn),
            _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Not an outcome."),
        };
}
