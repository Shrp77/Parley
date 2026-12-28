using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using Parley.Core;

namespace Parley.Store;

/// <summary>
/// Reads and writes exchanges, and owns admission control for new ones.
/// </summary>
/// <remarks>
/// <para>
/// Admission lives here rather than on the aggregate because every rule in it needs to see more than
/// one exchange: which conversations a sender holds, whether the same Request is already open, how many
/// the sender has open with the receiver, and whether this one closes a cycle.
/// </para>
/// <para>
/// Instances are cheap and hold no state beyond the connection. They are not thread-safe, because a
/// <see cref="SqliteConnection"/> is not.
/// </para>
/// </remarks>
/// <param name="connection">An open connection to the Parley database, already migrated.</param>
public sealed class ExchangeRepository(SqliteConnection connection)
{
    /// <summary>How many of the conversations a sender last wrote or read in a refusal lists (§5.0).</summary>
    private const int LatestConversationsOffered = 5;

    private const string SelectColumns =
        """
        SELECT id                  AS Id,
               pair_key            AS PairKey,
               requester           AS Requester,
               receiver            AS Receiver,
               owed_by             AS OwedBy,
               state               AS State,
               clarify_depth       AS ClarifyDepth,
               clarify_depth_cap   AS ClarifyDepthCap,
               uncollected_flag_ms AS UncollectedFlagMs,
               stalled_flag_ms     AS StalledFlagMs,
               opened_utc          AS OpenedUtc,
               delivered_utc       AS DeliveredUtc,
               closed_utc          AS ClosedUtc,
               outcome             AS Outcome,
               version             AS Version,
               settled_by          AS SettledBy
        FROM exchanges
        """;

    private readonly SqliteConnection _connection =
        connection ?? throw new ArgumentNullException(nameof(connection));

    /// <summary>Loads a single exchange.</summary>
    /// <param name="id">The exchange's primary key.</param>
    /// <param name="transaction">The transaction to read within, when the result will inform a write.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The exchange, or <see langword="null"/> if none has that identity.</returns>
    public async Task<Exchange?> GetAsync(
        long id,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        var row = await _connection.QuerySingleOrDefaultAsync<ExchangeRow>(
            new CommandDefinition(
                $"{SelectColumns} WHERE id = @Id;",
                new { Id = id },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row?.ToDomain();
    }

    /// <summary>The conversation an exchange is in now.</summary>
    /// <param name="id">The exchange's primary key.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The conversation, or <see langword="null"/> when no exchange has that identity or it is in none.</returns>
    /// <remarks>
    /// Read from the exchange's own row, which a move rewrites (§5.0), so a reference to an exchange that moved finds where it
    /// is rather than where it was.
    /// </remarks>
    public async Task<string?> GetConversationOfAsync(long id, CancellationToken cancellationToken = default) =>
        await _connection.QuerySingleOrDefaultAsync<string?>(
            new CommandDefinition(
                "SELECT conversation_id FROM exchanges WHERE id = @Id;",
                new { Id = id },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

    /// <summary>The conversations several exchanges are in now, as <see cref="GetConversationOfAsync"/> finds one.</summary>
    /// <param name="ids">The exchanges.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The conversation of each that exists.</returns>
    public async Task<IReadOnlyDictionary<long, string>> GetConversationsOfAsync(
        IReadOnlyCollection<long> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);

        if (ids.Count == 0)
        {
            return new Dictionary<long, string>();
        }

        var rows = await _connection.QueryAsync<(long Id, string Conversation)>(
            new CommandDefinition(
                "SELECT id, conversation_id FROM exchanges WHERE id IN (SELECT value FROM json_each(@Ids));",
                new { Ids = JsonSerializer.Serialize(ids) },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.ToDictionary(row => row.Id, row => row.Conversation);
    }

    /// <summary>Loads every open exchange with what decides who holds it (SPEC.md §11.6).</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>All open exchanges, by number.</returns>
    /// <remarks>Bounded by work in flight, as <see cref="GetOpenAsync"/> is; each message is found by an index.</remarks>
    public async Task<IReadOnlyList<OpenWork>> GetOpenWorkAsync(CancellationToken cancellationToken = default)
    {
        var rows = await _connection.QueryAsync<OpenWorkRow>(
            new CommandDefinition(
                """
                SELECT e.id              AS Exchange,
                       e.conversation_id AS Conversation,
                       e.requester       AS Requester,
                       e.receiver        AS Receiver,
                       e.owed_by         AS OwedBy,
                       coalesce((SELECT m.type = 'request' AND m.delivered_utc IS NOT NULL
                                   FROM messages m
                                  WHERE m.exchange_id = e.id
                                  ORDER BY m.id
                                  LIMIT 1), 0) AS Collected,
                       coalesce((SELECT m.delivered_utc IS NOT NULL
                                   FROM messages m
                                  WHERE m.exchange_id = e.id AND m.to_agent = e.requester
                                  ORDER BY m.id DESC
                                  LIMIT 1), 0) AS ReplyRead
                  FROM exchanges e
                 WHERE e.state = 'OPEN'
                 ORDER BY e.id;
                """,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return
        [
            .. rows.Select(row => new OpenWork(
                row.Exchange,
                row.Conversation,
                AgentName.Create(row.Requester),
                AgentName.Create(row.Receiver),
                AgentName.Create(row.OwedBy),
                row.Collected,
                row.ReplyRead)),
        ];
    }

    private sealed class OpenWorkRow
    {
        public long Exchange { get; init; }

        public string Conversation { get; init; } = string.Empty;

        public string Requester { get; init; } = string.Empty;

        public string Receiver { get; init; } = string.Empty;

        public string OwedBy { get; init; } = string.Empty;

        public bool Collected { get; init; }

        public bool ReplyRead { get; init; }
    }

    /// <summary>Loads every open exchange.</summary>
    /// <param name="transaction">The transaction to read within, when the result will inform a write.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>All open exchanges.</returns>
    /// <remarks>
    /// The input to cycle detection. The open set is bounded by work in flight rather than by history,
    /// so loading it whole stays cheap.
    /// </remarks>
    public async Task<IReadOnlyList<Exchange>> GetOpenAsync(
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        var rows = await _connection.QueryAsync<ExchangeRow>(
            new CommandDefinition(
                $"{SelectColumns} WHERE state = 'OPEN';",
                transaction: transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. rows.Select(r => r.ToDomain())];
    }

    /// <summary>Loads the open exchanges in one conversation.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="transaction">The transaction to read within.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Its open exchanges, oldest first.</returns>
    public async Task<IReadOnlyList<Exchange>> GetOpenInConversationAsync(
        string conversationId,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        var rows = await _connection.QueryAsync<ExchangeRow>(
            new CommandDefinition(
                $"{SelectColumns} WHERE state = 'OPEN' AND conversation_id = @Conversation ORDER BY id;",
                new { Conversation = conversationId },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. rows.Select(r => r.ToDomain())];
    }

    /// <summary>
    /// The conversation a to-do closed in, when it was the last thing the person owed or was owed there (SPEC.md §5.0, §5.3);
    /// null otherwise.
    /// </summary>
    /// <param name="exchangeId">The exchange a Result has just closed.</param>
    /// <param name="person">The person, who closed it.</param>
    /// <param name="transaction">The Result's transaction, so the read sees its own close.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>
    /// The conversation, or null when the exchange is no to-do or the person is still party to another open exchange there.
    /// </returns>
    /// <remarks>
    /// <para>
    /// Known as a to-do from the group the broker writes, never from a payload (§13).
    /// </para>
    /// <para>
    /// <b>Any open exchange the person is party to, in either direction, holds the vote back</b> (owner, 2026-12-01, after lens
    /// 2 found it): a Request of theirs still unanswered, a question an agent asked them, another to-do. Agreement closes
    /// every exchange still open, so a yes cast while one of those stood would end it with no answer. Every other to-do is
    /// one of these, since the person receives each.
    /// </para>
    /// </remarks>
    public async Task<string?> ConversationOfLastTodoAsync(
        long exchangeId,
        AgentName person,
        SqliteTransaction transaction,
        CancellationToken cancellationToken = default) =>
        await _connection.ExecuteScalarAsync<string?>(
            new CommandDefinition(
                """
                SELECT this.conversation_id
                  FROM exchanges AS this
                 WHERE this.id = @Exchange
                   AND substr(this.request_group, 1, length(@Todo)) = @Todo
                   AND NOT EXISTS (SELECT 1 FROM exchanges AS other
                                    WHERE other.conversation_id = this.conversation_id
                                      AND other.state = 'OPEN'
                                      AND (other.requester = @Person OR other.receiver = @Person));
                """,
                new { Exchange = exchangeId, Todo = ResultTodos.GroupPrefix, Person = person.Value },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

    /// <summary>Loads the open exchanges a participant owes the next move on.</summary>
    /// <param name="agent">The participant.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Every open exchange whose <c>owed_by</c> it is.</returns>
    /// <remarks>What a restart under <see cref="ResumePolicy.Always"/> wakes agents for (§14).</remarks>
    public async Task<IReadOnlyList<Exchange>> GetOwedByAsync(
        AgentName agent,
        CancellationToken cancellationToken = default)
    {
        var rows = await _connection.QueryAsync<ExchangeRow>(
            new CommandDefinition(
                $"{SelectColumns} WHERE state = 'OPEN' AND owed_by = @Agent ORDER BY id;",
                new { Agent = agent.Value },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. rows.Select(r => r.ToDomain())];
    }

    /// <summary>
    /// Loads the open exchanges an agent owes and has already collected everything on.
    /// </summary>
    /// <param name="agent">The agent attaching.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Exchanges whose messages to this agent were all delivered, and at least one was.</returns>
    /// <remarks>
    /// <para>
    /// What an agent coming back is given again (§6): work collected by a session that ended before
    /// sending its Result. Nothing about the exchange changes — it was open throughout — but the latest
    /// message the agent owes a move on is marked undelivered, so the next collection hands it over ahead
    /// of anything new.
    /// </para>
    /// <para>
    /// <b>Only what it had already collected.</b> A Request still sitting undelivered was never carried
    /// by anybody, so there is nothing to give again: the agent arriving is the worker, arriving, and the
    /// ordinary collection delivers it.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<Exchange>> GetAbandonedOwedByAsync(
        AgentName agent,
        CancellationToken cancellationToken = default)
    {
        var rows = await _connection.QueryAsync<ExchangeRow>(
            new CommandDefinition(
                $"""
                {SelectColumns}
                WHERE state = 'OPEN'
                  AND owed_by = @Agent
                  AND NOT EXISTS (SELECT 1 FROM messages m
                                   WHERE m.exchange_id = exchanges.id
                                     AND +m.to_agent = @Agent
                                     AND m.delivered_utc IS NULL)
                  AND EXISTS (SELECT 1 FROM messages m
                               WHERE m.exchange_id = exchanges.id
                                 AND +m.to_agent = @Agent);
                """,
                new { Agent = agent.Value },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. rows.Select(r => r.ToDomain())];
    }

    /// <summary>The conversations a participant holds a Request in: collected and not yet answered with a Result.</summary>
    /// <param name="agent">The participant.</param>
    /// <param name="transaction">The transaction to read within.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The conversation identifiers, in order.</returns>
    /// <remarks>
    /// <para>
    /// The fact §5.0 assigns a conversation from. Held means received: an exchange the participant is
    /// waiting on as requester is a line of work somebody else is carrying, and what the participant does
    /// meanwhile is not part of it.
    /// </para>
    /// <para>
    /// <b>A Request still waiting to be collected is not held.</b> The participant has not read it, so nothing it writes can be
    /// about it, and counting it would file its words in a conversation it does not know of.
    /// </para>
    /// <para>
    /// <b>The facilitator's question is not held</b> (SPEC.md principle 2.10). Counted, an open question — and one
    /// asked back can stay open indefinitely — would pull the agent's own work into its <c>owns-</c> conversation,
    /// or make it name a conversation it would otherwise not have to: the facilitator deciding where work goes, which
    /// principle 2.11 forbids.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<string>> GetHeldConversationsAsync(
        AgentName agent,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        var rows = await _connection.QueryAsync<string>(
            new CommandDefinition(
                """
                SELECT DISTINCT conversation_id
                  FROM exchanges
                 WHERE state = 'OPEN' AND receiver = @Agent AND delivered_utc IS NOT NULL
                   AND requester NOT IN (SELECT name FROM agents WHERE adapter = @Facilitator)
                 ORDER BY conversation_id;
                """,
                new { Agent = agent.Value, Facilitator = Facilitation.Adapter },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.AsList();
    }

    /// <summary>How many open exchanges wait on this participant's next word (SPEC.md §6).</summary>
    /// <param name="agent">The participant.</param>
    /// <param name="held">The agents nothing may start now, as the broker honours it.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>The count of work it owes, for a session about to stop.</returns>
    /// <remarks>
    /// <para>
    /// <b>Every exchange it owes, with no excuse for waiting.</b> This is for a session about to stop
    /// (<c>parley waiting --with-owed</c>): nothing gives an agent another turn until something new arrives, and a person
    /// may not notice it stopped, so the session is told first. An agent rightly waiting on somebody else's answer is
    /// told too, and says so in one line and finishes: which owed exchange a request of its own is for is recorded
    /// nowhere, and every rule that tried to tell waiting from stranded went quiet on real work in some case (the owner
    /// chose this, 2026-12-01). The cost is one held turn per stop while it waits.
    /// </para>
    /// <para>
    /// <b>One excuse: waiting on a held agent.</b> An exchange in a conversation where the agent has a request of its
    /// own open to an agent nothing may start is left out, because nothing can answer it until that person starts
    /// it (§14), and the person who stopped it knows. Who is held is the broker's own set as it honours it now, passed in,
    /// not the agent's row: a hold that is over stays on the row until the start it owes is asked, which may
    /// be days, and is no hold meanwhile.
    /// </para>
    /// <para>
    /// <b>Also left out:</b> an exchange whose message the agent has not collected (that is mail, told first), the
    /// facilitator's question (principle 2.11: it is not work), and closed exchanges.
    /// </para>
    /// </remarks>
    public async Task<int> CountWorkToCarryOnAsync(
        AgentName agent, IReadOnlyCollection<string> held, CancellationToken cancellationToken = default) =>
        await _connection.ExecuteScalarAsync<int>(
            new CommandDefinition(
                $"SELECT count(*) {WorkToCarryOn};",
                new { Agent = agent.Value, Facilitator = Facilitation.Adapter, Held = held },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

    /// <summary>What <see cref="CountWorkToCarryOnAsync"/> counts, by name (SPEC.md §10.1).</summary>
    /// <param name="agent">The participant.</param>
    /// <param name="held">The agents nothing may start now, as the broker honours it.</param>
    /// <param name="most">The most to list.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>The exchanges, oldest first.</returns>
    /// <remarks>
    /// Read by a collection, so an agent whose mail is all collected is still told what it owes. The count and the list
    /// are one rule (<see cref="WorkToCarryOn"/>), so the hook at a session's end never counts work the inbox does not name.
    /// </remarks>
    public async Task<IReadOnlyList<OwedExchange>> ListWorkToCarryOnAsync(
        AgentName agent, IReadOnlyCollection<string> held, int most, CancellationToken cancellationToken = default)
    {
        var rows = await _connection.QueryAsync<(long Id, string Conversation, string Requester, string Receiver)>(
            new CommandDefinition(
                $"SELECT owed.id, owed.conversation_id, owed.requester, owed.receiver {WorkToCarryOn} ORDER BY owed.id LIMIT @Most;",
                new { Agent = agent.Value, Facilitator = Facilitation.Adapter, Held = held, Most = most },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return
        [
            .. rows.Select(row => new OwedExchange(
                row.Id,
                row.Conversation,
                AgentName.Create(row.Requester == agent.Value ? row.Receiver : row.Requester),
                row.Requester == agent.Value)),
        ];
    }

    /// <summary>The one rule for the work an agent has collected and still owes a word on.</summary>
    private const string WorkToCarryOn =
        """
          FROM exchanges owed
         WHERE owed.state = 'OPEN' AND owed.owed_by = @Agent
           AND owed.requester NOT IN (SELECT name FROM agents WHERE adapter = @Facilitator)
           AND NOT EXISTS (
               SELECT 1 FROM messages waiting
                WHERE waiting.exchange_id = owed.id
                  AND waiting.to_agent = @Agent
                  AND waiting.delivered_utc IS NULL)
           AND NOT EXISTS (
               SELECT 1 FROM exchanges asked
                WHERE asked.state = 'OPEN'
                  AND asked.conversation_id = owed.conversation_id
                  AND asked.requester = @Agent
                  AND asked.owed_by IN @Held)
        """;

    /// <summary>Decides which conversation a Request, or a placed file, goes into (§5.0).</summary>
    /// <param name="sender">The participant sending the Request or placing the file.</param>
    /// <param name="named">The conversation the sender named, or <see langword="null"/>.</param>
    /// <param name="senderIsPerson">Whether the sender is a person taking part from a seat.</param>
    /// <param name="transaction">The transaction to read within.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The conversation, or the refusal with where the sender has work open.</returns>
    /// <remarks>
    /// <para>
    /// <b>The sender cannot split a line of work by naming something new.</b> Naming nothing, a sender holding a Request
    /// is kept in its conversation only when that is the one open conversation it takes part in; otherwise it is told to
    /// name one. Holding none, it starts a new conversation. A person may always start one (principle 2.10), because a
    /// person is where lines of work begin.
    /// </para>
    /// <para>
    /// <b>Which conversation is meant is never guessed.</b> The Request a sender holds says nothing about what it is
    /// writing now: one that read an answer in another conversation and followed it up without a name had its words filed
    /// under the Request it held, in a conversation they had nothing to do with (the person's report, exchange #387).
    /// </para>
    /// <para>
    /// <b>Any sender may name a conversation it already takes part in, whatever it holds.</b> Refused, an agent whose one
    /// held Request had waited days for the person's answer could write about other work only in that Request's conversation,
    /// so the words landed where they did not belong (the person's report, exchange #345).
    /// </para>
    /// <para>
    /// A destroyed conversation's identifier is never assignable. §14 keeps it taken so a new line of
    /// work cannot appear under the name of one somebody already holds an export of.
    /// </para>
    /// <para>
    /// A name reserved for a roadmap item is never assignable to an agent while no conversation holds it (§5.0, §5.7):
    /// the person opens an item's conversation. Placing a file comes through here too and writes no message, so the
    /// storage rule that refuses an agent's message there until the person has opened an exchange would never see it.
    /// </para>
    /// </remarks>
    public async Task<ConversationAssignment> AssignConversationAsync(
        AgentName sender,
        string? named,
        bool senderIsPerson,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        var held = senderIsPerson
            ? []
            : await GetHeldConversationsAsync(sender, transaction, cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrEmpty(named))
        {
            return held.Count switch
            {
                0 => new ConversationAssignment(NewConversationId(), Starts: true, Refusal: null),
                1 when !await TakesPartElsewhereAsync(sender, held[0], transaction, cancellationToken).ConfigureAwait(false) =>
                    new ConversationAssignment(held[0], Starts: false, Refusal: null),
                _ => await NotAssignableAsync(sender, holds: true, transaction, cancellationToken).ConfigureAwait(false)
            };
        }

        var conversations = new ConversationRepository(_connection);
        var existing = await conversations.GetAsync(named, transaction, cancellationToken)
            .ConfigureAwait(false);

        if (existing?.State == ConversationState.Closed)
        {
            return new ConversationAssignment(null, false, OpenOutcome.ConversationClosed(existing.ClosedBy));
        }

        if (existing is null)
        {
            var destroyed = await _connection.ExecuteScalarAsync<long>(
                new CommandDefinition(
                    "SELECT count(*) FROM destroyed_conversations WHERE id = @Id;",
                    new { Id = named },
                    transaction,
                    cancellationToken: cancellationToken)).ConfigureAwait(false) > 0;

            if (destroyed || held.Count > 0)
            {
                return await NotAssignableAsync(sender, held.Count > 0, transaction, cancellationToken).ConfigureAwait(false);
            }

            if (!senderIsPerson && await _connection.ExecuteScalarAsync<long>(
                    new CommandDefinition(
                        "SELECT count(*) FROM roadmap_item_conversations WHERE conversation_id = @Id;",
                        new { Id = named },
                        transaction,
                        cancellationToken: cancellationToken)).ConfigureAwait(false) > 0)
            {
                return await NotAssignableAsync(sender, held.Count > 0, transaction, cancellationToken).ConfigureAwait(false);
            }

            return new ConversationAssignment(named, Starts: true, Refusal: null);
        }

        if (senderIsPerson
            || await conversations.IsParticipantAsync(named, sender, transaction, cancellationToken).ConfigureAwait(false))
        {
            return new ConversationAssignment(named, Starts: false, Refusal: null);
        }

        return await NotAssignableAsync(sender, held.Count > 0, transaction, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Whether a participant takes part in an open conversation other than one.</summary>
    /// <param name="agent">The participant.</param>
    /// <param name="conversationId">The one not counted.</param>
    /// <param name="transaction">The transaction to read within.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    /// <remarks>
    /// The facilitator's conversation with an agent is not counted (principle 2.11): Parley's own question must not decide
    /// what the agent has to say about its work. One where the agent also works with somebody else is counted, and so is one
    /// being polled to close: it can still be written in, and a peer's vote must not decide where another's words land.
    /// </remarks>
    private async Task<bool> TakesPartElsewhereAsync(
        AgentName agent, string conversationId, SqliteTransaction? transaction, CancellationToken cancellationToken) =>
        await _connection.ExecuteScalarAsync<bool>(
            new CommandDefinition(
                """
                SELECT EXISTS (
                    SELECT 1
                      FROM conversation_participants AS p
                      JOIN conversations AS c ON c.id = p.conversation_id
                     WHERE p.agent = @Agent AND p.conversation_id <> @Conversation AND c.state <> 'CLOSED'
                       AND NOT EXISTS (
                           SELECT 1 FROM conversation_participants AS f
                             JOIN agents AS a ON a.name = f.agent
                            WHERE f.conversation_id = p.conversation_id AND a.adapter = @Facilitator
                              AND NOT EXISTS (
                                  SELECT 1 FROM exchanges AS e
                                   WHERE e.conversation_id = p.conversation_id
                                     AND (e.requester = @Agent OR e.receiver = @Agent)
                                     AND f.agent NOT IN (e.requester, e.receiver))));
                """,
                new { Agent = agent.Value, Conversation = conversationId, Facilitator = Facilitation.Adapter },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

    /// <summary>The refusal, with where a sender holding Requests has work open.</summary>
    /// <param name="sender">The participant refused.</param>
    /// <param name="holds">Whether it holds any Request.</param>
    /// <param name="transaction">The transaction to read within.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The refusal. To a sender holding nothing it names no conversation: it may leave the name out and start one.</returns>
    /// <remarks>
    /// It lists the conversations with an exchange of the sender's still open, whichever side asked, and the open ones it last
    /// sent or collected a message in, whose exchange may have closed with the answer it is following up. One is not enough: a
    /// message collected after that answer would hide it, and the agent would pick the wrong conversation from the list. Not
    /// every one it takes part in: an agent takes part in every conversation it ever wrote in. The facilitator's question is
    /// left out (principle 2.11). The latest message is looked up in each conversation, newest first, so an agent's whole history
    /// is not read inside the write this refuses.
    /// </remarks>
    private async Task<ConversationAssignment> NotAssignableAsync(
        AgentName sender, bool holds, SqliteTransaction? transaction, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> open = holds
            ? (await _connection.QueryAsync<string>(
                new CommandDefinition(
                    """
                    SELECT conversation_id
                      FROM exchanges
                     WHERE state = 'OPEN' AND (requester = @Sender OR receiver = @Sender)
                       AND requester NOT IN (SELECT name FROM agents WHERE adapter = @Facilitator)
                    UNION
                    SELECT latest.conversation_id
                      FROM (SELECT p.conversation_id,
                                   (SELECT m.id
                                      FROM messages AS m
                                      JOIN exchanges AS e ON e.id = m.exchange_id
                                     WHERE m.conversation_id = p.conversation_id
                                       AND (m.from_agent = @Sender OR (m.to_agent = @Sender AND m.delivered_utc IS NOT NULL))
                                       AND e.requester NOT IN (SELECT name FROM agents WHERE adapter = @Facilitator)
                                     ORDER BY m.id DESC LIMIT 1) AS message_id
                              FROM conversation_participants AS p
                              JOIN conversations AS c ON c.id = p.conversation_id
                             WHERE p.agent = @Sender AND c.state <> 'CLOSED'
                             ORDER BY message_id DESC LIMIT @Latest) AS latest
                     WHERE latest.message_id IS NOT NULL
                     ORDER BY conversation_id;
                    """,
                    new { Sender = sender.Value, Facilitator = Facilitation.Adapter, Latest = LatestConversationsOffered },
                    transaction,
                    cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList()
            : [];

        return new ConversationAssignment(null, false, OpenOutcome.NotAssignable(open));
    }

    /// <summary>An identifier for a conversation its starter did not name (§5.0).</summary>
    /// <returns>A fresh identifier inside the character rules of §9.2.</returns>
    private static string NewConversationId() => "c-" + Guid.NewGuid().ToString("n")[..12];

    /// <summary>Tries to open an exchange in an assigned conversation.</summary>
    /// <param name="requester">The participant sending the Request.</param>
    /// <param name="receiver">The participant asked to do the work.</param>
    /// <param name="nowUtc">The current instant.</param>
    /// <param name="requestHash">The Request's content identity (§7.1).</param>
    /// <param name="conversationId">The conversation <see cref="AssignConversationAsync"/> assigned.</param>
    /// <param name="policy">The terms to admit under, or <see langword="null"/> for the default. Resolved, never named.</param>
    /// <param name="requestGroup">The group binding the exchanges of one Request to a role (§5.5), or <see langword="null"/>.</param>
    /// <param name="transaction">A transaction to enlist in, or <see langword="null"/> to own one.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <param name="voidsPoll">
    /// Whether it discards a poll in progress, as a Request does (§5.0). False only for a step that was held and is opened now:
    /// it was handed over with the first, so opening it reopens no subject.
    /// </param>
    /// <returns>The opened exchange, with any cycle it closed; or the refusal.</returns>
    /// <exception cref="ArgumentException">The requester and receiver are the same participant.</exception>
    /// <remarks>
    /// <para>
    /// <b>The transaction is IMMEDIATE.</b> Every check here reads other rows before writing one, and
    /// every one is wrong if another writer commits in between (§9.3).
    /// </para>
    /// <para>
    /// <b>A cycle is admitted and recorded</b> (§7.2). Refusing one refused the communication that
    /// resolves blockers; recording it puts the loop in front of the person, where a loop that stalls is
    /// visible for what it is.
    /// </para>
    /// <para>
    /// Retirement is the only statement about a receiver that refuses a Request (§14). A receiver nobody
    /// is running is started by the Request, and one on a switched-off machine is flagged — refusing
    /// either at the door would refuse the traffic that fixes it.
    /// </para>
    /// </remarks>
    public async Task<OpenOutcome> TryOpenAsync(
        AgentName requester,
        AgentName receiver,
        DateTimeOffset nowUtc,
        string requestHash,
        string conversationId,
        ExchangePolicy? policy = null,
        string? requestGroup = null,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default,
        bool voidsPoll = true)
    {
        if (requester == receiver)
        {
            throw new ArgumentException(
                $"A participant cannot send a request to itself ('{requester}').", nameof(receiver));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(requestHash);
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);

        var terms = policy ?? ExchangePolicy.Default;
        terms.Validate();

        using var scope = WriteScope.Begin(_connection, transaction);

        var agents = new AgentRepository(_connection);

        if (!await agents.IsRegisteredAsync(receiver, scope.Transaction, cancellationToken).ConfigureAwait(false))
        {
            return OpenOutcome.Refused(RequestRejection.ReceiverNotRegistered);
        }

        // Here rather than in the broker's admission alone, because every exchange is opened through this method —
        // including the facilitator's own, where it is the requester and never the receiver.
        if (string.Equals(
                await agents.AdapterOfAsync(receiver, scope.Transaction, cancellationToken).ConfigureAwait(false),
                Facilitation.Adapter,
                StringComparison.Ordinal))
        {
            return OpenOutcome.Refused(RequestRejection.ReceiverIsTheFacilitator);
        }

        if (await agents.IsRetiredAsync(receiver, scope.Transaction, cancellationToken).ConfigureAwait(false))
        {
            return OpenOutcome.Refused(RequestRejection.ReceiverRetired);
        }

        if (await agents.IsRetiredAsync(requester, scope.Transaction, cancellationToken).ConfigureAwait(false))
        {
            return OpenOutcome.Refused(RequestRejection.SenderRetired);
        }

        var conversations = new ConversationRepository(_connection);
        var conversation = await conversations.GetAsync(conversationId, scope.Transaction, cancellationToken)
            .ConfigureAwait(false);

        if (conversation?.State == ConversationState.Closed)
        {
            return OpenOutcome.ConversationClosed(conversation.ClosedBy);
        }

        var open = await GetOpenAsync(scope.Transaction, cancellationToken).ConfigureAwait(false);

        var outstanding = open
            .Where(e => e.Requester == requester && e.Receiver == receiver)
            .ToList();

        // Read from storage rather than the loaded exchanges, so request_hash stays out of the domain
        // model: it identifies a Request for admission and has no part in the state machine.
        var duplicateId = await _connection.ExecuteScalarAsync<long?>(
            new CommandDefinition(
                """
                SELECT id FROM exchanges
                 WHERE state = 'OPEN' AND requester = @Requester AND receiver = @Receiver
                   AND request_hash = @Hash
                 LIMIT 1;
                """,
                new { Requester = requester.Value, Receiver = receiver.Value, Hash = requestHash },
                scope.Transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        if (duplicateId is { } existingId)
        {
            return OpenOutcome.Duplicate(outstanding.First(e => e.Id == existingId));
        }

        if (terms.BoundsRequests && outstanding.Count >= terms.OpenPairCap)
        {
            return OpenOutcome.Saturated(outstanding);
        }

        var closesCycle = WaitForGraph.FromOpenExchanges(open)
            .ClosesCycle(requester, receiver, out var cyclePath);

        // Created here, inside the transaction admitting the Request that starts it, and idempotently:
        // two senders may start the same named conversation at once and neither should fail.
        await conversations.EnsureOpenAsync(conversationId, nowUtc, scope.Transaction, cancellationToken)
            .ConfigureAwait(false);

        // Membership and the void of any poll in progress, both consequences of this one act (§5.0).
        await conversations
            .JoinAsync(conversationId, requester, receiver, nowUtc, scope.Transaction, cancellationToken, voidsPoll)
            .ConfigureAwait(false);

        var id = await _connection.ExecuteScalarAsync<long>(
            new CommandDefinition(
                """
                INSERT INTO exchanges
                    (pair_key, requester, receiver, owed_by, state, request_group, clarify_depth,
                     clarify_depth_cap, open_pair_cap, uncollected_flag_ms, stalled_flag_ms,
                     opened_utc, request_hash, conversation_id, version)
                VALUES
                    (@PairKey, @Requester, @Receiver, @Receiver, 'OPEN', @Group, 0,
                     @ClarifyCap, @PairCap, @UncollectedMs, @StalledMs,
                     @Opened, @Hash, @Conversation, 0)
                RETURNING id;
                """,
                new
                {
                    PairKey = PairKey.For(requester, receiver).Value,
                    Requester = requester.Value,
                    Receiver = receiver.Value,
                    Group = requestGroup,
                    ClarifyCap = terms.ClarifyDepthCap,
                    PairCap = terms.OpenPairCap,
                    UncollectedMs = (long)terms.UncollectedAfter.TotalMilliseconds,
                    StalledMs = (long)terms.StalledAfter.TotalMilliseconds,
                    Opened = ExchangeRow.FormatTimestamp(nowUtc),
                    Hash = requestHash,
                    Conversation = conversationId
                },
                scope.Transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        if (closesCycle)
        {
            await _connection.ExecuteAsync(
                new CommandDefinition(
                    """
                    INSERT INTO conversation_cycles (exchange_id, conversation_id, path, recorded_utc)
                    VALUES (@Exchange, @Conversation, @Path, @When);
                    """,
                    new
                    {
                        Exchange = id,
                        Conversation = conversationId,
                        Path = string.Join(CyclePathSeparator, cyclePath.Select(a => a.Value)),
                        When = ExchangeRow.FormatTimestamp(nowUtc)
                    },
                    scope.Transaction,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        scope.Complete();

        return OpenOutcome.Opened(
            Exchange.Rehydrate(
                id, requester, receiver, receiver, ExchangeState.Open, 0, terms.ClarifyDepthCap,
                terms.UncollectedAfter, terms.StalledAfter, nowUtc, null, null, null),
            closesCycle ? cyclePath : []);
    }

    /// <summary>How a recorded cycle's participants are joined in <c>conversation_cycles.path</c>.</summary>
    /// <remarks>An arrow, because the path is read by a person, and no agent name can contain one.</remarks>
    public const string CyclePathSeparator = " -> ";

    /// <summary>
    /// Persists an exchange's mutable state after a transition, refusing the write if the row changed
    /// since it was loaded.
    /// </summary>
    /// <param name="exchange">The exchange to save.</param>
    /// <param name="transaction">A transaction to enlist in, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>
    /// <see langword="true"/> if the row was updated; <see langword="false"/> if another writer changed it
    /// first, in which case the caller must reload and decide again.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="exchange"/> is null.</exception>
    public async Task<bool> SaveAsync(
        Exchange exchange,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exchange);

        var nextVersion = exchange.Version + 1;

        var affected = await _connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE exchanges
                   SET owed_by       = @OwedBy,
                       state         = @State,
                       clarify_depth = @ClarifyDepth,
                       delivered_utc = @DeliveredUtc,
                       closed_utc    = @ClosedUtc,
                       outcome       = @Outcome,
                       settled_by    = @SettledBy,
                       version       = @NextVersion
                 WHERE id = @Id AND version = @ExpectedVersion;
                """,
                new
                {
                    exchange.Id,
                    OwedBy = exchange.OwedBy.Value,
                    State = ExchangeRow.FormatState(exchange.State),
                    exchange.ClarifyDepth,
                    DeliveredUtc = exchange.DeliveredUtc is { } d ? ExchangeRow.FormatTimestamp(d) : null,
                    ClosedUtc = exchange.ClosedUtc is { } c ? ExchangeRow.FormatTimestamp(c) : null,
                    Outcome = OutcomeTokens.Format(exchange.Outcome),
                    exchange.SettledBy,
                    ExpectedVersion = exchange.Version,
                    NextVersion = nextVersion
                },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        if (affected == 0)
        {
            return false;
        }

        exchange.MarkSaved(nextVersion);
        return true;
    }

    /// <summary>The state of every exchange in one conversation, for the export of §10.2.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>One snapshot per exchange, oldest first.</returns>
    public async Task<IReadOnlyList<ExchangeSnapshot>> GetSnapshotsAsync(
        string conversationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        // One statement, so an exchange and the steps held under it are read at one moment: one row for each held step, or one
        // row for an exchange that holds none.
        var rows = await _connection.QueryAsync<SnapshotRow>(
            new CommandDefinition(
                """
                SELECT e.id AS Id, e.state AS State, e.opened_utc AS OpenedUtc, e.closed_utc AS ClosedUtc,
                       e.outcome AS Outcome, e.settled_by AS SettledBy, e.request_group AS RequestGroup,
                       e.requester AS Requester, h.line AS Held
                  FROM exchanges AS e
                  LEFT JOIN held_steps AS h ON h.exchange_id = e.id
                 WHERE e.conversation_id = @Conversation
                 ORDER BY e.id, h.position;
                """,
                new { Conversation = conversationId },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. rows.GroupBy(r => r.Id).Select(steps =>
        {
            var r = steps.First();

            return new ExchangeSnapshot(
                r.Id,
                ExchangeRow.ParseState(r.State),
                ExchangeRow.ParseTimestamp(r.OpenedUtc),
                r.ClosedUtc is null ? null : ExchangeRow.ParseTimestamp(r.ClosedUtc),
                OutcomeTokens.ParseExchange(r.Outcome),
                r.SettledBy,
                r.RequestGroup,
                AgentName.Create(r.Requester))
            {
                // An array, so none is the one empty list and two snapshots that hold none are equal.
                HeldSteps = steps.Select(step => step.Held).OfType<string>().ToArray()
            };
        })];
    }

    /// <summary>Where the Request to a role an exchange belongs to stands (SPEC.md §5.5).</summary>
    /// <param name="exchangeId">One member's exchange.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>How many members it has and how many a Result closed, or null when the exchange is no role's member.</returns>
    /// <remarks>
    /// Answered is read from how each member closed, so retention pruning a Result's words keeps it counted. One the
    /// requester withdrew had no answer, so it is not counted as one. The to-dos one
    /// Result handed the person share a group too (<see cref="ResultTodos"/>), and are no role's members: counted, the
    /// person marking one done would tell the agent "1 of 2 answered" about a Request it never sent to a role.
    /// </remarks>
    public async Task<RoleRequestProgress?> GetRoleProgressAsync(long exchangeId, CancellationToken cancellationToken = default)
    {
        var row = await _connection.QuerySingleOrDefaultAsync<ProgressRow>(
            new CommandDefinition(
                """
                SELECT COUNT(*) AS Asked,
                       COUNT(CASE WHEN member.outcome IN ('complete', 'blocked', 'accepted') THEN 1 END) AS Answered
                  FROM exchanges AS this
                  JOIN exchanges AS member ON member.request_group = this.request_group
                 WHERE this.id = @Exchange AND this.request_group IS NOT NULL
                   AND substr(this.request_group, 1, length(@Todo)) <> @Todo
                HAVING COUNT(*) > 0;
                """,
                new { Exchange = exchangeId, Todo = ResultTodos.GroupPrefix },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row is null ? null : new RoleRequestProgress((int)row.Asked, (int)row.Answered);
    }

    /// <summary>
    /// An agent's open questions to the person in one conversation, for delivery beside the person's Request (SPEC.md §5.6).
    /// </summary>
    /// <param name="agent">The agent the person's Request is for.</param>
    /// <param name="person">The person.</param>
    /// <param name="conversationId">The conversation the Request is in.</param>
    /// <param name="limit">The most to return.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Up to <paramref name="limit"/> questions, oldest first, and how many there are in all.</returns>
    /// <remarks>
    /// Every exchange the agent could name in <c>settles</c>: open, between the two, in that conversation, with the
    /// person owing the next move. That includes the person's own Request the agent asked back about, which the agent
    /// would hand back to itself. What each carries is the last thing the agent said in it, because that is what the
    /// person owes a reply to; it is the agent's own words, returned to it.
    /// </remarks>
    public Task<(IReadOnlyList<SettleableQuestion> Questions, int Total)> GetSettleableAsync(
        AgentName agent,
        AgentName person,
        string conversationId,
        int limit,
        CancellationToken cancellationToken = default) =>
        GetWaitingOnPersonAsync(
            agent, person, conversationId, limit, ownOnly: false, except: [], transaction: null, cancellationToken);

    /// <summary>An agent's own Requests that wait on the person in one conversation: what it may withdraw (SPEC.md §5.6).</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="person">The person.</param>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="limit">The most to return.</param>
    /// <param name="except">Exchanges to leave out, and out of the count.</param>
    /// <param name="transaction">The transaction to read within, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Up to <paramref name="limit"/> of them, oldest first, and how many there are in all.</returns>
    /// <remarks>
    /// <see cref="GetSettleableAsync"/> without the person's own Requests the agent asked back about, which are not the
    /// agent's to take back.
    /// </remarks>
    public Task<(IReadOnlyList<SettleableQuestion> Questions, int Total)> GetOwnWaitingAsync(
        AgentName agent,
        AgentName person,
        string conversationId,
        int limit,
        IReadOnlyCollection<long> except,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default) =>
        GetWaitingOnPersonAsync(
            agent, person, conversationId, limit, ownOnly: true, except, transaction, cancellationToken);

    private async Task<(IReadOnlyList<SettleableQuestion> Questions, int Total)> GetWaitingOnPersonAsync(
        AgentName agent,
        AgentName person,
        string conversationId,
        int limit,
        bool ownOnly,
        IReadOnlyCollection<long> except,
        SqliteTransaction? transaction,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        // Counted and cut before any text is read: a payload may be large, any number may wait, and a new Request reads this
        // while it holds the write lock. MATERIALIZED, so the text is looked up for the rows the limit kept and no others.
        var rows = (await _connection.QueryAsync<SettleableRow>(
            new CommandDefinition(
                """
                WITH waiting AS MATERIALIZED (
                    SELECT e.id, e.opened_utc, count(*) OVER () AS total
                      FROM exchanges AS e
                     WHERE e.state = 'OPEN'
                       AND e.conversation_id = @Conversation
                       AND e.owed_by = @Person
                       AND ((e.requester = @Agent AND e.receiver = @Person)
                            OR (NOT @OwnOnly AND e.requester = @Person AND e.receiver = @Agent))
                       AND e.id NOT IN @Except
                     ORDER BY e.id
                     LIMIT @Limit)
                SELECT w.id AS Id, w.opened_utc AS OpenedUtc, w.total AS Total,
                       (SELECT m.payload_json FROM messages AS m
                         WHERE m.exchange_id = w.id AND m.from_agent = @Agent
                         ORDER BY m.id DESC LIMIT 1) AS Said
                  FROM waiting AS w
                 ORDER BY w.id;
                """,
                new
                {
                    Agent = agent.Value,
                    Person = person.Value,
                    Conversation = conversationId,
                    OwnOnly = ownOnly,
                    Except = except,
                    Limit = limit
                },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        // The steps held under those kept, so the agent does not hand one over twice (SPEC.md §5.6). Bounded for each exchange.
        var held = await new HeldStepRepository(_connection)
            .LinesAsync([.. rows.Select(r => r.Id)], transaction, cancellationToken).ConfigureAwait(false);

        return ([.. rows.Select(r => new SettleableQuestion(
            r.Id, ExchangeRow.ParseTimestamp(r.OpenedUtc), PayloadShape.Spoken(r.Said))
        {
            HeldSteps = held[r.Id].Take(Settling.MostHeldListed).ToArray(),
            HeldLeftOut = Math.Max(0, held[r.Id].Count() - Settling.MostHeldListed)
        })], rows.Count == 0 ? 0 : (int)rows[0].Total);
    }

    private sealed class SettleableRow
    {
        public long Id { get; init; }

        public string OpenedUtc { get; init; } = string.Empty;

        public long Total { get; init; }

        public string? Said { get; init; }
    }

    private sealed class SnapshotRow
    {
        public long Id { get; init; }

        public string State { get; init; } = string.Empty;

        public string OpenedUtc { get; init; } = string.Empty;

        public string? ClosedUtc { get; init; }

        public string? Outcome { get; init; }

        public long? SettledBy { get; init; }

        public string? RequestGroup { get; init; }

        public string Requester { get; init; } = string.Empty;

        public string? Held { get; init; }
    }

    private sealed class ProgressRow
    {
        public long Asked { get; init; }

        public long Answered { get; init; }
    }
}
