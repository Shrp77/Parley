using System.Diagnostics;
using Dapper;
using Microsoft.Data.Sqlite;
using Parley.Core;
using SQLitePCL;

namespace Parley.Store;

/// <summary>Finds an exchange by its number, or conversations and messages by words, for the person (SPEC.md §10.2 <c>find()</c>).</summary>
/// <remarks>
/// <para>
/// <b>Reads only.</b> Nothing is marked delivered and nothing is recorded: the record of §5.8 is of what agents read. An
/// agent's search is <see cref="HistoryRepository"/>'s, and the two share one condition for what a word matches.
/// </para>
/// <para>
/// <b>Messages are read backwards in runs</b>, and the time is looked at between two of them. So an answer always says how far
/// back it looked, and one always looks at least a run further than the last, however little time it has.
/// </para>
/// </remarks>
/// <param name="connection">An open connection to the Parley database, already migrated.</param>
public sealed class FindRepository(SqliteConnection connection)
{
    // The state is joined on, never read off a message.
    private const string Standing =
        """
        e.state AS State, e.outcome AS Outcome, e.settled_by AS SettledBy,
        (e.state = 'OPEN' AND substr(e.owed_by, 1, length(@Person)) = @Person) AS Waits,
        (c.archived_utc IS NOT NULL) AS Archived
        """;

    /// <summary>What the person's name in every store starts with.</summary>
    private const string PersonPrefix = PersonSeat.Role + "@";

    private readonly SqliteConnection _connection = connection ?? throw new ArgumentNullException(nameof(connection));

    /// <summary>Finds one exchange by its number.</summary>
    /// <param name="exchangeId">The number.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Its line, or <see langword="null"/> when this store has no such exchange.</returns>
    public async Task<FoundLine?> ExchangeAsync(long exchangeId, CancellationToken cancellationToken = default)
    {
        var row = await _connection.QueryFirstOrDefaultAsync<LineRow>(
            new CommandDefinition(
                $"""
                SELECT e.id AS ExchangeId, coalesce(m.id, 0) AS MessageId, e.conversation_id AS ConversationId,
                       coalesce(m.from_agent, e.requester) AS FromAgent, coalesce(m.to_agent, e.receiver) AS ToAgent,
                       coalesce((SELECT max(created_utc) FROM messages WHERE exchange_id = e.id), e.closed_utc, e.opened_utc) AS AtUtc,
                       m.payload_json AS PayloadJson,
                       {Standing}
                  FROM exchanges AS e
                  JOIN conversations AS c ON c.id = e.conversation_id
                  LEFT JOIN messages AS m ON m.id = (SELECT min(id) FROM messages WHERE exchange_id = e.id)
                 WHERE e.id = @Exchange;
                """,
                new { Exchange = exchangeId, Person = PersonPrefix },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        if (row is null)
        {
            return null;
        }

        var said = PayloadShape.Spoken(row.PayloadJson);

        return row.ToDomain(Within(HistoryText.Neutralised(HistoryText.Cut(said, HistoryLimits.SnippetCharacters)), said));
    }

    /// <summary>A snippet with dots where the text goes on, still within its bound.</summary>
    /// <param name="snippet">A neutralised part of the text.</param>
    /// <param name="whole">The text it was cut from.</param>
    /// <returns>For example <c>… the rounding of the discount …</c>.</returns>
    private static string Within(string snippet, string? whole)
    {
        var all = HistoryText.Neutralised(whole ?? string.Empty);
        var before = all.StartsWith(snippet, StringComparison.Ordinal) ? string.Empty : "… ";
        var after = all.EndsWith(snippet, StringComparison.Ordinal) ? string.Empty : " …";

        // What was looked for is in the middle, so the few characters the dots need come off the end.
        return before + HistoryText.Cut(snippet, HistoryLimits.SnippetCharacters - before.Length - after.Length) + after;
    }

    /// <summary>Finds conversations whose name has every word.</summary>
    /// <param name="words">The words, lower-cased as <see cref="HistoryText.AsciiLower"/> does.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The newest, at most <see cref="FindLimits.PageConversations"/>, and how many more there are.</returns>
    public async Task<(IReadOnlyList<FoundConversation> Found, int NotShown)> ConversationsAsync(
        IReadOnlyList<string> words, CancellationToken cancellationToken = default)
    {
        RequireWords(words);

        var names = (await _connection.QueryAsync<string>(
                new CommandDefinition("SELECT id FROM conversations;", cancellationToken: cancellationToken)).ConfigureAwait(false))
            .Where(name => words.All(word => HistoryText.AsciiLower(name).Contains(word, StringComparison.Ordinal)))
            .ToList();

        if (names.Count == 0)
        {
            return ([], 0);
        }

        var rows = (await _connection.QueryAsync<ConversationRow>(
            new CommandDefinition(
                """
                SELECT c.id AS Id,
                       coalesce((SELECT max(created_utc) FROM messages WHERE conversation_id = c.id), c.opened_utc) AS AtUtc,
                       EXISTS (SELECT 1 FROM exchanges WHERE conversation_id = c.id AND state = 'OPEN' AND substr(owed_by, 1, length(@Person)) = @Person) AS Waits,
                       EXISTS (SELECT 1 FROM exchanges WHERE conversation_id = c.id AND state = 'OPEN') AS HasOpen,
                       (c.archived_utc IS NOT NULL) AS Archived,
                       (SELECT group_concat(agent, ' ') FROM conversation_participants WHERE conversation_id = c.id) AS Participants
                  FROM conversations AS c
                 WHERE c.id IN (SELECT value FROM json_each(@Names))
                 ORDER BY AtUtc DESC, c.id
                 LIMIT @Limit;
                """,
                new { Names = System.Text.Json.JsonSerializer.Serialize(names), Person = PersonPrefix, Limit = FindLimits.PageConversations },
                cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        return ([.. rows.Select(row => row.ToDomain())], names.Count - rows.Count);
    }

    /// <summary>Finds messages that have every word, reading backwards until a page is full or the time is up.</summary>
    /// <param name="words">The words, lower-cased as <see cref="HistoryText.AsciiLower"/> does.</param>
    /// <param name="before">Only messages with a smaller identity; nought from the newest.</param>
    /// <param name="time">How long to read. One run is read whatever it is.</param>
    /// <param name="cancellationToken">Cancels the read, and stops the scan itself.</param>
    /// <returns>What was found, where to go on, and how far back was read.</returns>
    public async Task<(IReadOnlyList<FoundLine> Found, long NextBefore, DateTimeOffset? ReadBackToUtc)> MessagesAsync(
        IReadOnlyList<string> words, long before, TimeSpan time, CancellationToken cancellationToken = default)
    {
        RequireWords(words);

        using var interrupt = cancellationToken.Register(Interrupt);

        var clock = Stopwatch.StartNew();
        var found = new List<FoundLine>();
        var from = before > 0 ? before : long.MaxValue;

        while (true)
        {
            // Where this run ends: the hundredth message back, or none when fewer are left and this is the last.
            var end = await _connection.QueryFirstOrDefaultAsync<(long Id, string AtUtc)?>(
                new CommandDefinition(
                    "SELECT id, created_utc FROM messages WHERE id < @From ORDER BY id DESC LIMIT 1 OFFSET @Skip;",
                    new { From = from, Skip = FindLimits.Run - 1 },
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

            var room = FindLimits.PageLines - found.Count;
            var rows = await RunAsync(words, end?.Id ?? 0, from, room, cancellationToken).ConfigureAwait(false);

            found.AddRange(rows.Select(row => row.ToDomain(Within(HistoryRepository.Snippet(row.MatchedText, words[0]), row.MatchedText))));

            if (rows.Count == room)
            {
                // Full, perhaps in the middle of a run: nothing older than the last match is known to have been looked at.
                return (found, rows[^1].MessageId, found[^1].AtUtc);
            }

            if (end is not { } reached)
            {
                return (found, 0, null);
            }

            if (clock.Elapsed >= time)
            {
                return (found, reached.Id, ExchangeRow.ParseTimestamp(reached.AtUtc));
            }

            from = reached.Id;
        }
    }

    private async Task<IReadOnlyList<LineRow>> RunAsync(
        IReadOnlyList<string> words, long down, long from, int room, CancellationToken cancellationToken)
    {
        string? Slot(int i) => i < words.Count ? words[i] : null;

        return [.. await _connection.QueryAsync<LineRow>(
            new CommandDefinition(
                $"""
                SELECT m.exchange_id AS ExchangeId, m.id AS MessageId, m.conversation_id AS ConversationId,
                       m.from_agent AS FromAgent, m.to_agent AS ToAgent, m.created_utc AS AtUtc,
                       (SELECT t.atom FROM json_tree(m.payload_json) AS t
                         WHERE t.type = 'text' AND instr(lower(t.atom), @W1) > 0 LIMIT 1) AS MatchedText,
                       {Standing}
                  FROM (SELECT * FROM messages
                         WHERE id >= @Down AND id < @From AND {HistoryRepository.HasEveryWord}
                         ORDER BY id DESC
                         LIMIT @Room) AS m
                  JOIN exchanges AS e ON e.id = m.exchange_id
                  JOIN conversations AS c ON c.id = m.conversation_id
                 ORDER BY m.id DESC;
                """,
                new
                {
                    W1 = Slot(0), W2 = Slot(1), W3 = Slot(2), W4 = Slot(3), W5 = Slot(4), W6 = Slot(5), W7 = Slot(6), W8 = Slot(7),
                    Down = down,
                    From = from,
                    Room = room,
                    Person = PersonPrefix,
                },
                cancellationToken: cancellationToken)).ConfigureAwait(false)];
    }

    private static void RequireWords(IReadOnlyList<string> words)
    {
        ArgumentNullException.ThrowIfNull(words);

        if (words.Count is 0 or > HistoryRepository.MaxWords)
        {
            throw new ArgumentException($"A search takes between one and {HistoryRepository.MaxWords} words.", nameof(words));
        }
    }

    private void Interrupt()
    {
        try
        {
            raw.sqlite3_interrupt(_connection.Handle);
        }
        catch (Exception exception) when (exception is ObjectDisposedException or InvalidOperationException)
        {
            // The connection is closed: there is nothing running to stop.
        }
    }

    private sealed class LineRow
    {
        public long ExchangeId { get; init; }

        public long MessageId { get; init; }

        public string ConversationId { get; init; } = "";

        public string FromAgent { get; init; } = "";

        public string ToAgent { get; init; } = "";

        public string AtUtc { get; init; } = "";

        public string? PayloadJson { get; init; }

        public string? MatchedText { get; init; }

        public string State { get; init; } = "";

        public string? Outcome { get; init; }

        public long? SettledBy { get; init; }

        public bool Waits { get; init; }

        public bool Archived { get; init; }

        public FoundLine ToDomain(string snippet) => new(
            ExchangeId,
            MessageId,
            ConversationId,
            AgentName.Create(FromAgent),
            AgentName.Create(ToAgent),
            ExchangeRow.ParseTimestamp(AtUtc),
            snippet,
            ExchangeRow.ParseState(State),
            OutcomeTokens.ParseExchange(Outcome),
            SettledBy,
            Waits,
            Archived);
    }

    private sealed class ConversationRow
    {
        public string Id { get; init; } = "";

        public string AtUtc { get; init; } = "";

        public bool Waits { get; init; }

        public bool HasOpen { get; init; }

        public bool Archived { get; init; }

        public string? Participants { get; init; }

        public FoundConversation ToDomain() => new(
            Id,
            [.. (Participants ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal).Select(AgentName.Create)],
            ExchangeRow.ParseTimestamp(AtUtc),
            Waits,
            HasOpen,
            Archived);
    }
}
