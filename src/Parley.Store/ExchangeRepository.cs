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

    /// <summary>How many open exchanges hold their next move with an agent.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The count.</returns>
    /// <remarks>
    /// Whether an agent owes anything right now, which is the broker's half of "idle" before the facilitator asks its
    /// node to refresh it (SPEC.md §11.1). The node's half — no turn in progress — only the node can see.
    /// </remarks>
    public async Task<int> CountOwedByAsync(AgentName agent, CancellationToken cancellationToken = default) =>
        await _connection.ExecuteScalarAsync<int>(
            new CommandDefinition(
                "SELECT count(*) FROM exchanges WHERE state = 'OPEN' AND owed_by = @Agent;",
                new { Agent = agent.Value },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

    /// <summary>The conversations a participant holds a Request in: received and not yet answered with a Result.</summary>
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
                 WHERE state = 'OPEN' AND receiver = @Agent
                   AND requester NOT IN (SELECT name FROM agents WHERE adapter = @Facilitator)
                 ORDER BY conversation_id;
                """,
                new { Agent = agent.Value, Facilitator = Facilitation.Adapter },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.AsList();
    }

    /// <summary>How many open exchanges wait on this participant's next word and on nothing else (SPEC.md §6).</summary>
    /// <param name="agent">The participant.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>The count, which is work only this participant can carry on now.</returns>
    /// <remarks>
    /// <para>
    /// <b>Not <see cref="CountOwedByAsync"/>, which counts every exchange owed.</b> This is for a session about to stop
    /// (<c>parley waiting --with-owed</c>): nothing gives an agent another turn until something new arrives, and a person
    /// may not notice it stopped (one opened outside Parley reports no turns at all), so the session is told first.
    /// Telling it about work it cannot do would only pull it back on every stop, so three kinds of owed exchange are left
    /// out, and some are excused.
    /// </para>
    /// <para>
    /// <b>Waiting on its own request excuses one, opened before it.</b> An agent that asked another for what its work
    /// needs is doing what it should (waiting for an answer is correct). Which owed exchange a request is for is recorded
    /// nowhere, so each of the agent's own open requests in a conversation excuses at most one owed exchange there, and
    /// only one opened before it: nobody asks for work they have not yet been given. Without that, two agents that asked
    /// each other in one conversation (or three in a cycle) each looked excused, and all stopped for good with nothing to
    /// wake them; with it, whoever asked first is told, and can answer. An agent that owes two and asked about one is
    /// still told of the other. That errs toward telling, which costs a turn, rather than toward silence, which strands
    /// the work. Matched by conversation, because the broker files what a request leads to in the request's conversation
    /// (SPEC.md §5.0). A Request to a role opens an exchange per member under one <c>request_group</c> (§5.5), and is
    /// still one request, opened when its first exchange was.
    /// </para>
    /// <para>
    /// <b>Paired in code, oldest first, by message.</b> Work is given when the agent receives the message it must answer,
    /// which for a question asked back on its own request is the question, not the request. So owed work is placed at
    /// the last message the agent received on it and an own request at the message that sent it; message ids rise with
    /// time, and each own request, taken in order, excuses an owed exchange before it that is not yet excused. Taken in
    /// order like that, the count excuses as many as any pairing could, so it never tells of an exchange some pairing would
    /// have excused.
    /// </para>
    /// <para>
    /// <b>Not collected yet.</b> A message waiting on the exchange is told as mail, and collecting it comes first.
    /// </para>
    /// <para>
    /// <b>The facilitator's question</b>, which is not work (principle 2.10), as <see cref="GetHeldConversationsAsync"/>
    /// leaves it out.
    /// </para>
    /// <para>
    /// Closed exchanges, which owe nothing.
    /// </para>
    /// </remarks>
    public async Task<int> CountWorkToCarryOnAsync(AgentName agent, CancellationToken cancellationToken = default)
    {
        // Both kinds in one read, so a collection between two reads cannot pair one snapshot with another. `Owed` is 1 for
        // work the agent owes and 0 for a request of its own still waiting. `At` is a message id, which rises with time:
        // for owed work, the last message the agent was given on it (a question asked back on its own request is given
        // when it is asked, not when the request was sent); for its own request, the message that sent it, a role
        // Request by its first.
        var rows = await _connection.QueryAsync<(string Conversation, long At, long Owed)>(
            new CommandDefinition(
                """
                SELECT owed.conversation_id,
                       (SELECT coalesce(max(given.id), 0) FROM messages given
                         WHERE given.exchange_id = owed.id AND given.to_agent = @Agent),
                       1
                  FROM exchanges owed
                 WHERE owed.state = 'OPEN' AND owed.owed_by = @Agent
                   AND owed.requester NOT IN (SELECT name FROM agents WHERE adapter = @Facilitator)
                   AND NOT EXISTS (
                       SELECT 1 FROM messages waiting
                        WHERE waiting.exchange_id = owed.id
                          AND waiting.to_agent = @Agent
                          AND waiting.delivered_utc IS NULL)
                UNION ALL
                SELECT asked.conversation_id,
                       min((SELECT coalesce(min(sent.id), 0) FROM messages sent WHERE sent.exchange_id = asked.id)),
                       0
                  FROM exchanges asked
                 WHERE asked.state = 'OPEN' AND asked.requester = @Agent AND asked.owed_by <> @Agent
                 GROUP BY asked.conversation_id, coalesce(asked.request_group, 'exchange:' || asked.id);
                """,
                new { Agent = agent.Value, Facilitator = Facilitation.Adapter },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        var told = 0;

        foreach (var conversation in rows.GroupBy(row => row.Conversation, StringComparer.Ordinal))
        {
            // Owed exchanges not yet excused, oldest first; each own request excuses the oldest one before it.
            var unexcused = new Queue<long>();

            foreach (var row in conversation.OrderBy(row => row.At).ThenByDescending(row => row.Owed))
            {
                if (row.Owed == 1)
                {
                    unexcused.Enqueue(row.At);
                }
                else if (unexcused.Count > 0)
                {
                    _ = unexcused.Dequeue();
                }
            }

            told += unexcused.Count;
        }

        return told;
    }

    /// <summary>Decides which conversation a Request goes into (§5.0).</summary>
    /// <param name="sender">The participant sending the Request.</param>
    /// <param name="named">The conversation the sender named, or <see langword="null"/>.</param>
    /// <param name="senderIsPerson">Whether the sender is a person taking part from a seat.</param>
    /// <param name="transaction">The transaction to read within.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The conversation, or the refusal with what the sender may name instead.</returns>
    /// <remarks>
    /// <para>
    /// <b>The broker decides, and the sender cannot split a line of work by naming something new.</b>
    /// Holding Requests from one conversation, a sender's Requests go into it and it names nothing.
    /// Holding them from several, it names one of those. Holding none, it may continue a conversation it
    /// is already in, or start one. A person may always start one (principle 2.10), because a person is
    /// where lines of work begin.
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
                1 => new ConversationAssignment(held[0], Starts: false, Refusal: null),
                _ => new ConversationAssignment(null, false, OpenOutcome.NotAssignable(held))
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
                return new ConversationAssignment(null, false, OpenOutcome.NotAssignable(held));
            }

            if (!senderIsPerson && await _connection.ExecuteScalarAsync<long>(
                    new CommandDefinition(
                        "SELECT count(*) FROM roadmap_item_conversations WHERE conversation_id = @Id;",
                        new { Id = named },
                        transaction,
                        cancellationToken: cancellationToken)).ConfigureAwait(false) > 0)
            {
                return new ConversationAssignment(null, false, OpenOutcome.NotAssignable(held));
            }

            return new ConversationAssignment(named, Starts: true, Refusal: null);
        }

        if (senderIsPerson || held.Contains(named, StringComparer.Ordinal))
        {
            return new ConversationAssignment(named, Starts: false, Refusal: null);
        }

        if (held.Count == 0
            && await conversations.IsParticipantAsync(named, sender, transaction, cancellationToken)
                .ConfigureAwait(false))
        {
            return new ConversationAssignment(named, Starts: false, Refusal: null);
        }

        return new ConversationAssignment(null, false, OpenOutcome.NotAssignable(held));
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
        CancellationToken cancellationToken = default)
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
            .JoinAsync(conversationId, requester, receiver, nowUtc, scope.Transaction, cancellationToken)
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

        var rows = await _connection.QueryAsync<SnapshotRow>(
            new CommandDefinition(
                """
                SELECT id AS Id, state AS State, opened_utc AS OpenedUtc, closed_utc AS ClosedUtc,
                       outcome AS Outcome, settled_by AS SettledBy, request_group AS RequestGroup
                  FROM exchanges
                 WHERE conversation_id = @Conversation
                 ORDER BY id;
                """,
                new { Conversation = conversationId },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. rows.Select(r => new ExchangeSnapshot(
            r.Id,
            ExchangeRow.ParseState(r.State),
            ExchangeRow.ParseTimestamp(r.OpenedUtc),
            r.ClosedUtc is null ? null : ExchangeRow.ParseTimestamp(r.ClosedUtc),
            OutcomeTokens.ParseExchange(r.Outcome),
            r.SettledBy,
            r.RequestGroup))];
    }

    /// <summary>Where the Request to a role an exchange belongs to stands (SPEC.md §5.5).</summary>
    /// <param name="exchangeId">One member's exchange.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>How many members it has and how many a Result closed, or null when the exchange is no role's member.</returns>
    /// <remarks>Answered is read from how each member closed, so retention pruning a Result's words keeps it counted.</remarks>
    public async Task<RoleRequestProgress?> GetRoleProgressAsync(long exchangeId, CancellationToken cancellationToken = default)
    {
        var row = await _connection.QuerySingleOrDefaultAsync<ProgressRow>(
            new CommandDefinition(
                """
                SELECT COUNT(*) AS Asked,
                       COUNT(CASE WHEN member.outcome IN ('complete', 'blocked') THEN 1 END) AS Answered
                  FROM exchanges AS this
                  JOIN exchanges AS member ON member.request_group = this.request_group
                 WHERE this.id = @Exchange AND this.request_group IS NOT NULL
                HAVING COUNT(*) > 0;
                """,
                new { Exchange = exchangeId },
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
    public async Task<(IReadOnlyList<SettleableQuestion> Questions, int Total)> GetSettleableAsync(
        AgentName agent,
        AgentName person,
        string conversationId,
        int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        var rows = (await _connection.QueryAsync<SettleableRow>(
            new CommandDefinition(
                """
                SELECT e.id AS Id, e.opened_utc AS OpenedUtc,
                       (SELECT m.payload_json FROM messages AS m
                         WHERE m.exchange_id = e.id AND m.from_agent = @Agent
                         ORDER BY m.id DESC LIMIT 1) AS Said
                  FROM exchanges AS e
                 WHERE e.state = 'OPEN'
                   AND e.conversation_id = @Conversation
                   AND e.owed_by = @Person
                   AND ((e.requester = @Agent AND e.receiver = @Person)
                        OR (e.requester = @Person AND e.receiver = @Agent))
                 ORDER BY e.id;
                """,
                new { Agent = agent.Value, Person = person.Value, Conversation = conversationId },
                cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        return ([.. rows.Take(limit).Select(r => new SettleableQuestion(
            r.Id, ExchangeRow.ParseTimestamp(r.OpenedUtc), PayloadShape.Spoken(r.Said)))], rows.Count);
    }

    private sealed class SettleableRow
    {
        public long Id { get; init; }

        public string OpenedUtc { get; init; } = string.Empty;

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
    }

    private sealed class ProgressRow
    {
        public long Asked { get; init; }

        public long Answered { get; init; }
    }
}
