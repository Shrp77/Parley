namespace Parley.Core;

/// <summary>
/// One of an agent's open questions to the person, as listed beside a message for the agent or in a reply to it
/// (SPEC.md §5.6).
/// </summary>
/// <param name="ExchangeId">The question's exchange, which the agent names in <c>settles</c> or withdraws.</param>
/// <param name="OpenedUtc">When the agent asked it.</param>
/// <param name="Asked">The start of the last thing the agent said in it, cut to <see cref="Settling.LongestAsked"/>.</param>
public sealed record SettleableQuestion(long ExchangeId, DateTimeOffset OpenedUtc, string Asked)
{
    /// <summary>Gets the steps held under it, in order, each cut as <see cref="Asked"/> is (SPEC.md §5.3).</summary>
    /// <value>At most <see cref="Settling.MostHeldListed"/>; empty when it holds none.</value>
    /// <remarks>So an agent does not hand over the same step twice.</remarks>
    public IReadOnlyList<string> HeldSteps { get; init; } = [];

    /// <summary>Gets how many more steps it holds than <see cref="HeldSteps"/> lists.</summary>
    /// <value>Nought or more.</value>
    public int HeldLeftOut { get; init; }
}

/// <summary>An agent's own Requests that still wait on the person in one conversation (SPEC.md §5.6).</summary>
/// <param name="Requests">The oldest of them, at most <see cref="Settling.MostListed"/>.</param>
/// <param name="LeftOut">How many more there are than are listed.</param>
/// <remarks>
/// Given to the agent in the reply when it hands the person something new, so it sees what that may replace. Never the
/// new ones themselves.
/// </remarks>
public sealed record StillWaiting(IReadOnlyList<SettleableQuestion> Requests, int LeftOut)
{
    /// <summary>Gets the answer when there are none.</summary>
    /// <value>No Requests, none left out.</value>
    public static StillWaiting None { get; } = new([], 0);
}

/// <summary>
/// What the person said to an agent since the agent last spoke on a Request it asked back about (SPEC.md §5.6).
/// </summary>
/// <param name="ExchangeId">The exchange the person's words opened.</param>
/// <param name="SentUtc">When the person sent them.</param>
/// <param name="Envelope">
/// The words inside their own envelope (§13), with a token of their own. They are a participant's text, so they
/// reach the agent wrapped like any other and never as bare fields.
/// </param>
public sealed record AnswerSince(long ExchangeId, DateTimeOffset SentUtc, string Envelope);

/// <summary>The bounds on settling, stated once (SPEC.md §5.6, §13).</summary>
/// <remarks>
/// <b>Bounded because it crosses into a model's context</b> (principle IV). The list is the agent's own words returned to
/// it, so it needs no envelope, but twenty entries of a hundred and sixty characters is already half a message's cap. It
/// is charged once for each conversation in a collection, and only to an agent with something waiting on the person there.
/// </remarks>
public static class Settling
{
    /// <summary>The most questions one list carries; the rest are counted.</summary>
    public const int MostListed = 20;

    /// <summary>The most characters of each question listed.</summary>
    public const int LongestAsked = 160;

    /// <summary>The most held steps listed under one question: as many as one Result can hold. The rest are counted.</summary>
    public const int MostHeldListed = ResultTodos.Most - 1;

    /// <summary>The most of the person's later Requests delivered beside a Request handed back; the latest are kept.</summary>
    public const int MostSince = 5;

    /// <summary>The most exchanges one reply may name in <c>settles</c>.</summary>
    public const int MostNamed = 50;

    /// <summary>Cuts what a question said to <see cref="LongestAsked"/>, marking the cut.</summary>
    /// <param name="said">The words.</param>
    /// <returns>The words, or their start and an ellipsis.</returns>
    /// <remarks>Cut at a character boundary, never inside a surrogate pair, so the result is always valid text.</remarks>
    public static string Cut(string said)
    {
        ArgumentNullException.ThrowIfNull(said);

        var flat = string.Join(' ', said.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        if (flat.Length <= LongestAsked)
        {
            return flat;
        }

        var at = LongestAsked - 1;

        if (char.IsHighSurrogate(flat[at - 1]))
        {
            at--;
        }

        return string.Concat(flat.AsSpan(0, at), "…");
    }
}
