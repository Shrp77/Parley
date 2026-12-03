using Dapper;
using Microsoft.Data.Sqlite;
using Parley.Core;

namespace Parley.Store;

/// <summary>Why recording a roadmap check was refused (SPEC.md §5.7).</summary>
public enum CheckRecordRefusal
{
    /// <summary>It was recorded.</summary>
    None,

    /// <summary>That conversation already holds a check.</summary>
    AlreadyRecorded,

    /// <summary>No roadmap has that identifier.</summary>
    NoSuchRoadmap,

    /// <summary>The person archived that roadmap; it is checked only once restored (SPEC.md §5.7).</summary>
    RoadmapArchived,

    /// <summary>The conversation holds no Request of the person's to ask with.</summary>
    NothingAsked,

    /// <summary>The merge is on and there are no words to send with it, or the merge is off and there are.</summary>
    Opening,
}

/// <summary>The roadmap checks the person sent and what each still waits on (SPEC.md §5.7).</summary>
/// <remarks>
/// <para>
/// <b>What is asked is the person's Requests in the check's conversation when it is recorded</b>, read from the store and
/// never from a list a surface sends, so a check can only wait on Requests the person really sent there. A Request is
/// waited on while it is open and its receiver is active: an answer, the person's close of it, or retiring its agent each
/// stops the wait, and a move to another conversation does not.
/// </para>
/// <para>
/// <b>Merged once, by storage.</b> <c>tr_a_check_is_merged_once</c> refuses a second merge whoever writes it.
/// </para>
/// </remarks>
/// <param name="connection">An open connection to the Parley database, already migrated.</param>
public sealed class RoadmapCheckRepository(SqliteConnection connection)
{
    private readonly SqliteConnection _connection =
        connection ?? throw new ArgumentNullException(nameof(connection));

    /// <summary>Records a check after its Requests were sent.</summary>
    /// <param name="conversationId">The check's conversation.</param>
    /// <param name="roadmapId">The roadmap asked about.</param>
    /// <param name="merge">Whether the answers are to be merged by the coordinator.</param>
    /// <param name="opening">The merge's words the person was shown; <see langword="null"/> when the merge is off.</param>
    /// <param name="person">The person's seat.</param>
    /// <param name="nowUtc">When it was recorded.</param>
    /// <param name="transaction">The transaction to join.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>Why it was refused, or <see cref="CheckRecordRefusal.None"/>.</returns>
    public async Task<CheckRecordRefusal> RecordAsync(
        string conversationId,
        long roadmapId,
        bool merge,
        string? opening,
        AgentName person,
        DateTimeOffset nowUtc,
        SqliteTransaction transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);
        ArgumentNullException.ThrowIfNull(transaction);

        if (merge != (opening is { Length: > 0 }) || (opening is not null && opening.Length > MessageLimits.MaxPayloadCharacters))
        {
            return CheckRecordRefusal.Opening;
        }

        var facts = await _connection.QuerySingleAsync<(long Recorded, long Roadmap, long Archived, long Asked)>(
            new CommandDefinition(
                """
                SELECT (SELECT count(*) FROM roadmap_checks WHERE conversation_id = @Conversation),
                       (SELECT count(*) FROM roadmaps WHERE id = @Roadmap),
                       (SELECT count(*) FROM roadmaps WHERE id = @Roadmap AND archived_utc IS NOT NULL),
                       (SELECT count(*) FROM exchanges WHERE conversation_id = @Conversation AND requester = @Person);
                """,
                new { Conversation = conversationId, Roadmap = roadmapId, Person = person.Value },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        if (facts.Recorded > 0)
        {
            return CheckRecordRefusal.AlreadyRecorded;
        }

        if (facts.Roadmap == 0)
        {
            return CheckRecordRefusal.NoSuchRoadmap;
        }

        if (facts.Archived > 0)
        {
            return CheckRecordRefusal.RoadmapArchived;
        }

        if (facts.Asked == 0)
        {
            return CheckRecordRefusal.NothingAsked;
        }

        _ = await _connection.ExecuteAsync(
            new CommandDefinition(
                """
                INSERT INTO roadmap_checks (conversation_id, roadmap_id, merge, opening, created_utc)
                VALUES (@Conversation, @Roadmap, @Merge, @Opening, @When);

                INSERT INTO roadmap_check_asked (exchange_id, conversation_id)
                SELECT id, @Conversation FROM exchanges WHERE conversation_id = @Conversation AND requester = @Person;
                """,
                new
                {
                    Conversation = conversationId,
                    Roadmap = roadmapId,
                    Merge = merge ? 1 : 0,
                    Opening = opening,
                    Person = person.Value,
                    When = ExchangeRow.FormatTimestamp(nowUtc),
                },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return CheckRecordRefusal.None;
    }

    /// <summary>A check, or <see langword="null"/> when that conversation holds none.</summary>
    /// <param name="conversationId">The check's conversation.</param>
    /// <param name="transaction">A transaction to join, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The check.</returns>
    public async Task<RoadmapCheck?> GetAsync(
        string conversationId,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        var row = (await _connection.QueryAsync<(long Roadmap, long Merge, long? Merged, string? Problem)>(
            new CommandDefinition(
                "SELECT roadmap_id, merge, merged_exchange, merge_problem FROM roadmap_checks WHERE conversation_id = @Conversation;",
                new { Conversation = conversationId },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        if (row is not [var check])
        {
            return null;
        }

        var asked = (await _connection.QueryAsync<(string Receiver, long Waited)>(
            new CommandDefinition(
                """
                SELECT e.receiver,
                       e.state = 'OPEN' AND EXISTS (SELECT 1 FROM agents AS g WHERE g.name = e.receiver AND g.status = 'active')
                  FROM roadmap_check_asked AS a
                  JOIN exchanges AS e ON e.id = a.exchange_id
                 WHERE a.conversation_id = @Conversation
                 ORDER BY e.receiver;
                """,
                new { Conversation = conversationId },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        return new RoadmapCheck(
            conversationId,
            check.Roadmap,
            check.Merge == 1,
            check.Merged,
            RoadmapCheck.FromWord(check.Problem),
            [.. asked.Select(a => AgentName.Create(a.Receiver)).Distinct()],
            [.. asked.Where(a => a.Waited != 0).Select(a => AgentName.Create(a.Receiver)).Distinct()]);
    }

    /// <summary>Every check the person sent about one roadmap, newest first, from the broker's record and never by a name.</summary>
    /// <param name="roadmapId">The roadmap.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The checks.</returns>
    /// <remarks>
    /// Read from <c>roadmap_checks</c>, so a conversation an agent named like a check is never one of them, and cannot push
    /// a real one out of a list.
    /// </remarks>
    public async Task<IReadOnlyList<RoadmapCheck>> ListAsync(long roadmapId, CancellationToken cancellationToken = default)
    {
        var conversations = await _connection.QueryAsync<string>(
            new CommandDefinition(
                "SELECT conversation_id FROM roadmap_checks WHERE roadmap_id = @Roadmap ORDER BY created_utc DESC, conversation_id DESC;",
                new { Roadmap = roadmapId },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        var checks = new List<RoadmapCheck>();

        foreach (var conversation in conversations)
        {
            if (await GetAsync(conversation, cancellationToken: cancellationToken).ConfigureAwait(false) is { } check)
            {
                checks.Add(check);
            }
        }

        return checks;
    }

    /// <summary>The conversations of checks whose merge is due and has not been tried: merge on, not sent, no problem, nothing waited on.</summary>
    /// <param name="conversationId">Only this check's conversation, or <see langword="null"/> for every check.</param>
    /// <param name="transaction">The transaction to join.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The conversations, oldest check first.</returns>
    public async Task<IReadOnlyList<string>> DueAsync(
        string? conversationId,
        SqliteTransaction transaction,
        CancellationToken cancellationToken = default) =>
        [.. await _connection.QueryAsync<string>(
            new CommandDefinition(
                """
                SELECT c.conversation_id
                  FROM roadmap_checks AS c
                 WHERE c.merge = 1 AND c.merged_exchange IS NULL AND c.merge_problem IS NULL
                   AND (@Conversation IS NULL OR c.conversation_id = @Conversation)
                   AND NOT EXISTS (SELECT 1
                                     FROM roadmap_check_asked AS a
                                     JOIN exchanges AS e ON e.id = a.exchange_id
                                     JOIN agents AS g ON g.name = e.receiver
                                    WHERE a.conversation_id = c.conversation_id
                                      AND e.state = 'OPEN' AND g.status = 'active')
                 ORDER BY c.created_utc, c.conversation_id;
                """,
                new { Conversation = conversationId },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false)];

    /// <summary>The check that sent this exchange as one of its Requests, if any.</summary>
    /// <param name="exchangeId">The exchange.</param>
    /// <param name="transaction">The transaction to join.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The check's conversation, or <see langword="null"/>.</returns>
    public Task<string?> CheckOfAsync(long exchangeId, SqliteTransaction transaction, CancellationToken cancellationToken = default) =>
        _connection.ExecuteScalarAsync<string?>(
            new CommandDefinition(
                "SELECT conversation_id FROM roadmap_check_asked WHERE exchange_id = @Exchange;",
                new { Exchange = exchangeId },
                transaction,
                cancellationToken: cancellationToken));

    /// <summary>Whether a conversation exists and is not closed, so a Request may still be opened in it.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="transaction">The transaction to join.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Whether it takes a Request.</returns>
    public async Task<bool> TakesARequestAsync(string conversationId, SqliteTransaction transaction, CancellationToken cancellationToken = default) =>
        await _connection.ExecuteScalarAsync<long>(
            new CommandDefinition(
                "SELECT count(*) FROM conversations WHERE id = @Conversation AND state <> 'CLOSED';",
                new { Conversation = conversationId },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false) > 0;

    /// <summary>The words the person authorised for a check's merge.</summary>
    /// <param name="conversationId">The check's conversation.</param>
    /// <param name="transaction">The transaction to join.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The words, or <see langword="null"/> when the merge is off or there is no such check.</returns>
    public Task<string?> OpeningAsync(string conversationId, SqliteTransaction transaction, CancellationToken cancellationToken = default) =>
        _connection.ExecuteScalarAsync<string?>(
            new CommandDefinition(
                "SELECT opening FROM roadmap_checks WHERE conversation_id = @Conversation;",
                new { Conversation = conversationId },
                transaction,
                cancellationToken: cancellationToken));

    /// <summary>
    /// The answers: each agent's Result on a Request the check sent, oldest first. Never the person's words, and never a
    /// notice the broker wrote (a close or a destroy), because those are not what the agent said.
    /// </summary>
    /// <param name="conversationId">The check's conversation.</param>
    /// <param name="transaction">The transaction to join.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The answers.</returns>
    public async Task<IReadOnlyList<Message>> AnswersAsync(
        string conversationId,
        SqliteTransaction transaction,
        CancellationToken cancellationToken = default) =>
        [.. (await _connection.QueryAsync<MessageRow>(
            new CommandDefinition(
                """
                SELECT m.id AS Id, m.exchange_id AS ExchangeId, m.type AS Type, m.from_agent AS FromAgent,
                       m.to_agent AS ToAgent, m.responder_model AS ResponderModel, m.payload_json AS PayloadJson,
                       m.conversation_id AS ConversationId, m.created_utc AS CreatedUtc, m.delivered_utc AS DeliveredUtc
                  FROM messages AS m
                  JOIN roadmap_check_asked AS a ON a.exchange_id = m.exchange_id
                  JOIN exchanges AS e ON e.id = m.exchange_id
                 WHERE a.conversation_id = @Conversation
                   AND m.type = 'result' AND m.from_agent = e.receiver AND m.responder_model <> @Broker
                 ORDER BY m.id;
                """,
                new { Conversation = conversationId, Broker = Responder.Broker },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false)).Select(row => row.ToDomain())];

    /// <summary>Records the merge Request, once.</summary>
    /// <param name="conversationId">The check's conversation.</param>
    /// <param name="exchangeId">The merge Request's exchange.</param>
    /// <param name="transaction">The transaction to join.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when it is written.</returns>
    public Task MarkMergedAsync(string conversationId, long exchangeId, SqliteTransaction transaction, CancellationToken cancellationToken = default) =>
        _connection.ExecuteAsync(
            new CommandDefinition(
                "UPDATE roadmap_checks SET merge_problem = NULL, merged_exchange = @Exchange WHERE conversation_id = @Conversation;",
                new { Conversation = conversationId, Exchange = exchangeId },
                transaction,
                cancellationToken: cancellationToken));

    /// <summary>Records why a due merge was not sent, so the broker stops trying and a surface says it.</summary>
    /// <param name="conversationId">The check's conversation.</param>
    /// <param name="problem">Why.</param>
    /// <param name="transaction">The transaction to join.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when it is written.</returns>
    public Task RecordProblemAsync(
        string conversationId,
        CheckMergeProblem problem,
        SqliteTransaction transaction,
        CancellationToken cancellationToken = default) =>
        _connection.ExecuteAsync(
            new CommandDefinition(
                "UPDATE roadmap_checks SET merge_problem = @Problem WHERE conversation_id = @Conversation AND merged_exchange IS NULL;",
                new { Conversation = conversationId, Problem = RoadmapCheck.Word(problem) },
                transaction,
                cancellationToken: cancellationToken));
}
