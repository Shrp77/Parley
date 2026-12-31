namespace Parley.Core;

/// <summary>What the person looks for in one project (SPEC.md §10.2 <c>find()</c>): an exchange by its number, or words.</summary>
/// <param name="ExchangeId">The exchange, or <see langword="null"/> when words are looked for.</param>
/// <param name="Words">The words, each of which must occur; empty when a number is looked for.</param>
/// <param name="Before">Only messages with a smaller identity, to go on where an earlier read stopped; nought from the newest.</param>
/// <param name="Brief">Whether the person is still typing, so that the read may only take a moment.</param>
public sealed record FindAsk(long? ExchangeId, IReadOnlyList<string> Words, long Before = 0, bool Brief = false)
{
    /// <summary>Asks for one exchange.</summary>
    /// <param name="exchangeId">Its number.</param>
    /// <returns>The ask.</returns>
    public static FindAsk Exchange(long exchangeId) => new(exchangeId, []);

    /// <summary>Asks for words.</summary>
    /// <param name="words">The words.</param>
    /// <param name="before">Where to go on.</param>
    /// <param name="brief">Whether the person is still typing.</param>
    /// <returns>The ask.</returns>
    public static FindAsk For(IReadOnlyList<string> words, long before = 0, bool brief = false) => new(null, words, before, brief);
}

/// <summary>One exchange or one message that was found, with what the person needs to know it again.</summary>
/// <param name="ExchangeId">The exchange.</param>
/// <param name="MessageId">The message to open: the one that matched, or the exchange's first. Nought when none is kept.</param>
/// <param name="ConversationId">The conversation it is in now.</param>
/// <param name="From">Who wrote that message; for an exchange with no message left, who asked.</param>
/// <param name="To">Whom it was for.</param>
/// <param name="AtUtc">When that message was written; for an exchange found by its number, when its last one was.</param>
/// <param name="Snippet">A few of its words, on one line and neutralised.</param>
/// <param name="State">Whether the exchange is open.</param>
/// <param name="Outcome">How it ended, or <see langword="null"/>.</param>
/// <param name="SettledBy">The exchange that settled it, or <see langword="null"/>.</param>
/// <param name="WaitsOnPerson">Whether the person has the next word on it.</param>
/// <param name="Archived">Whether its conversation is archived.</param>
/// <remarks>The state is the exchange's record, never what a message says of it.</remarks>
public sealed record FoundLine(
    long ExchangeId,
    long MessageId,
    string ConversationId,
    AgentName From,
    AgentName To,
    DateTimeOffset AtUtc,
    string Snippet,
    ExchangeState State,
    ExchangeOutcome? Outcome,
    long? SettledBy,
    bool WaitsOnPerson,
    bool Archived);

/// <summary>One conversation whose name has the words.</summary>
/// <param name="Id">Its name.</param>
/// <param name="Participants">Who takes part.</param>
/// <param name="AtUtc">When something was last written in it, or when it was opened.</param>
/// <param name="WaitsOnPerson">Whether the person has the next word on an open exchange in it.</param>
/// <param name="HasOpenExchange">Whether anything in it is open.</param>
/// <param name="Archived">Whether it is archived.</param>
public sealed record FoundConversation(
    string Id,
    IReadOnlyList<AgentName> Participants,
    DateTimeOffset AtUtc,
    bool WaitsOnPerson,
    bool HasOpenExchange,
    bool Archived);

/// <summary>What one project's broker found.</summary>
/// <param name="Lines">The exchange, or the messages, the newest first.</param>
/// <param name="Conversations">The conversations, the newest first; none for a number or when going on.</param>
/// <param name="ConversationsNotShown">How many more conversations have the words in their name.</param>
/// <param name="NextBefore">What to pass to go on, or nought when every message was read.</param>
/// <param name="ReadBackToUtc">When the oldest message that was looked at was written, or <see langword="null"/> when every one was.</param>
/// <remarks>
/// <b>Going on is by what was read, not by what was found</b>: a read stops when its time is up, whether or not it found
/// anything, and says so, because "nothing so far" and "nothing" are different answers.
/// </remarks>
public sealed record FindPage(
    IReadOnlyList<FoundLine> Lines,
    IReadOnlyList<FoundConversation> Conversations,
    int ConversationsNotShown,
    long NextBefore,
    DateTimeOffset? ReadBackToUtc)
{
    /// <summary>Gets the answer that holds nothing and left nothing out.</summary>
    public static FindPage Nothing { get; } = new([], [], 0, 0, null);
}

/// <summary>The bounds of a person's search (SPEC.md §10.2, §13).</summary>
public static class FindLimits
{
    /// <summary>The most messages one answer carries.</summary>
    public const int PageLines = 20;

    /// <summary>The most conversations one answer carries.</summary>
    public const int PageConversations = 20;

    /// <summary>The most different words, as an agent's search has it.</summary>
    public const int Words = 8;

    /// <summary>How many messages are read before the time is looked at.</summary>
    public const int Run = 100;

    /// <summary>How long a read may take while the person is typing.</summary>
    /// <remarks>It holds the broker's gate, so an agent may wait for it; nobody should notice that somebody is typing.</remarks>
    public static readonly TimeSpan BriefTime = TimeSpan.FromMilliseconds(300);

    /// <summary>How long a read may take that the person asked for and waits for.</summary>
    public static readonly TimeSpan Time = TimeSpan.FromMilliseconds(HistoryLimits.SearchTimeLimitMilliseconds);
}
