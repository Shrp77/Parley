namespace Parley.Core;

/// <summary>
/// Enough of a conversation to choose between conversations, without reading any of them.
/// </summary>
/// <param name="Id">The identifier an agent chose for it.</param>
/// <param name="Participants">Everyone party to an exchange carrying that identifier.</param>
/// <param name="Messages">How many messages it holds.</param>
/// <param name="FirstActivityUtc">When the earliest of them was written.</param>
/// <param name="LastActivityUtc">When the latest was.</param>
/// <param name="HasOpenExchange">Whether anything in it is still awaiting a resolution.</param>
/// <param name="Archived">
/// Whether an operator has put it out of the way. Defaulted to not archived.
/// </param>
/// <param name="Item">
/// The roadmap item it belongs to, or <see langword="null"/> for an ordinary conversation (SPEC.md §5.7). Defaulted
/// for the same reason as <paramref name="Archived"/>.
/// </param>
/// <param name="Parent">The conversation it was spun off from or made out of (SPEC.md §5.0), or <see langword="null"/>.</param>
/// <param name="Closed">Whether it has closed, and so can take nothing more.</param>
/// <param name="LastClosedUtc">When an exchange in it last closed, or null when none has. An exchange can close with no
/// message in its own conversation (a question settled by a Request elsewhere), so this is apart from
/// <paramref name="LastActivityUtc"/>; a move carries an exchange's close with it.</param>
/// <param name="Working">The agents at work on it (SPEC.md §11.6), as the broker decided when it was read.</param>
/// <param name="WaitsOnPerson">Whether the person has the next word on an open exchange in it, a to-do included.</param>
/// <remarks>
/// <para>
/// <b>Participation is derived and is not evidence of agreement.</b> SPEC.md §5.0 makes an
/// identifier a claim by the sender: an agent may name a discussion it was not part of and
/// thereby join it. So this reports who is party to what, and asserts nothing about anyone having
/// consented to be there.
/// </para>
/// <para>
/// It carries no message text on purpose. This is the list somebody scans to find the discussion
/// they mean, and a summary that quoted the traffic would be the export in a worse form —
/// unbounded, and read by whoever opened the page rather than by whoever asked for it.
/// </para>
/// </remarks>
public sealed record ConversationSummary(
    string Id,
    IReadOnlyList<AgentName> Participants,
    int Messages,
    DateTimeOffset FirstActivityUtc,
    DateTimeOffset LastActivityUtc,
    bool HasOpenExchange,
    bool Archived = false,
    RoadmapItemRef? Item = null,
    string? Parent = null,
    bool Closed = false,
    DateTimeOffset? LastClosedUtc = null,
    IReadOnlyList<AgentName>? Working = null,
    bool WaitsOnPerson = false)
{
    /// <summary>The agents at work on it; empty when none is known to be.</summary>
    public IReadOnlyList<AgentName> AtWork => Working ?? [];

    /// <summary>Whether it is between agents only: somebody is in it, and the person is not.</summary>
    /// <remarks>
    /// Who is in it and never its name: a name like <c>c-ff339a783a70</c> is given to any conversation nobody named, the
    /// person's included. One with nobody in it holds only a placed file, and is not the agents' own. The store asks the
    /// same in SQL, to leave these out of a listing.
    /// </remarks>
    public bool AgentOnly => Participants.Count > 0 && !Participants.Any(PersonSeat.Is);
}

/// <summary>What a listing of conversations left out, over every page of it.</summary>
/// <param name="Archived">How many archived ones.</param>
/// <param name="AgentOnly">How many between agents only, not counting any already in <paramref name="Archived"/>.</param>
/// <param name="Open">How many of both hold an open exchange.</param>
public sealed record ConversationsOmitted(int Archived, int AgentOnly, int Open)
{
    /// <summary>A listing that left nothing out.</summary>
    public static readonly ConversationsOmitted None = new(0, 0, 0);

    /// <summary>How many were left out in all.</summary>
    public int Total => Archived + AgentOnly;
}

/// <summary>
/// One page of conversations, and what was left out of the listing.
/// </summary>
/// <param name="Items">This page.</param>
/// <param name="NextPageToken">
/// What to pass to get the following page, or <see langword="null"/> at the end.
/// </param>
/// <param name="Omitted">
/// What this listing did not show. A kind that was asked for counts zero, because then none of it was left out.
/// </param>
/// <remarks>
/// <para>
/// A type of its own rather than <see cref="Page{T}"/> of a summary, because of the third value.
/// <b>Archiving does not stop a conversation receiving messages</b> — SPEC.md §10.2 is explicit
/// that nothing else about it changes and no agent is told — and neither does leaving out a conversation between
/// agents, so a caller that could not tell they existed would be hiding traffic, and would have
/// no way to know it was doing so.
/// </para>
/// <para>
/// That is what makes the count part of the contract rather than a nicety a surface may add. Both
/// surfaces must show it, and a broker that did not return it would leave them unable to.
/// </para>
/// </remarks>
public sealed record ConversationPage(
    IReadOnlyList<ConversationSummary> Items,
    string? NextPageToken,
    ConversationsOmitted Omitted);

/// <summary>
/// One page of a listing, and the token for the next.
/// </summary>
/// <typeparam name="T">What is being listed.</typeparam>
/// <param name="Items">This page.</param>
/// <param name="NextPageToken">
/// What to pass to get the following page, or <see langword="null"/> at the end.
/// </param>
/// <remarks>
/// Paged from the first version rather than bounded later. The message log grows for as long as a
/// deployment runs, and SPEC.md §10.2 makes the same argument rule 8.4 makes about message size,
/// one level up: an unbounded operator query is the mistake the cap exists to prevent, and a bound
/// retrofitted is a bound nobody applies. The broker enforces its own ceiling rather than trusting
/// the caller's number.
/// </remarks>
public sealed record Page<T>(IReadOnlyList<T> Items, string? NextPageToken);
