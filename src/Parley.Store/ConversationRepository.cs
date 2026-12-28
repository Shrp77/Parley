using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using Parley.Core;

namespace Parley.Store;

/// <summary>
/// Conversations, the closure poll of SPEC.md §5.0, and closing a conversation.
/// </summary>
/// <remarks>
/// <para>
/// Membership is derived, never declared: a row appears here because a participant became party to an
/// exchange in the conversation. Nobody joins one by asking to.
/// </para>
/// <para>
/// What this type reports is deliberately narrow. §5.0 makes the poll strictly bilateral, so nothing
/// here returns a roster, a tally or another participant's position to anything an agent can reach.
/// </para>
/// </remarks>
public sealed class ConversationRepository(SqliteConnection connection)
{
    private readonly SqliteConnection _connection =
        connection ?? throw new ArgumentNullException(nameof(connection));

    /// <summary>The longest reason a person's close carries, in characters.</summary>
    /// <remarks>
    /// Shortened rather than refused (§14): a close that cannot be stored is a close nobody is told
    /// about, and the reason is the least important part of it.
    /// </remarks>
    public const int MaxReasonCharacters = 1000;

    /// <summary>Loads a conversation.</summary>
    /// <param name="id">The identifier.</param>
    /// <param name="transaction">A transaction to read within, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The conversation, or <see langword="null"/> if none has that identifier.</returns>
    public async Task<ConversationRecord?> GetAsync(
        string id,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);

        var row = await _connection.QuerySingleOrDefaultAsync<ConversationRow>(
            new CommandDefinition(
                """
                SELECT id AS Id, state AS State, opened_utc AS OpenedUtc,
                       closed_utc AS ClosedUtc, closed_by AS ClosedBy
                  FROM conversations
                 WHERE id = @Id;
                """,
                new { Id = id },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row?.ToDomain();
    }

    /// <summary>Opens a conversation if it does not exist yet.</summary>
    /// <param name="conversationId">The identifier.</param>
    /// <param name="nowUtc">The instant it started.</param>
    /// <param name="transaction">A transaction to write within, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <remarks>
    /// Idempotent, because two senders may start the same named conversation at once and neither should
    /// fail. Called from admission, inside the transaction that admits the Request starting it.
    /// </remarks>
    public async Task EnsureOpenAsync(
        string conversationId,
        DateTimeOffset nowUtc,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        await _connection.ExecuteAsync(
            new CommandDefinition(
                """
                INSERT INTO conversations (id, state, opened_utc)
                VALUES (@Id, 'OPEN', @Opened)
                ON CONFLICT (id) DO NOTHING;
                """,
                new { Id = conversationId, Opened = ExchangeRow.FormatTimestamp(nowUtc) },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <summary>Records that two participants are party to a conversation, and voids any poll in progress.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="first">One participant.</param>
    /// <param name="second">The other.</param>
    /// <param name="nowUtc">The instant of joining.</param>
    /// <param name="transaction">The transaction admitting the exchange.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <param name="voidsPoll">Whether a poll in progress is discarded: false only when a step that was held is opened.</param>
    /// <remarks>
    /// Both facts come from one act. A participant is one because it is party to an exchange in the
    /// conversation, and a Request opened in a conversation discards any poll in progress and every vote
    /// cast in it (§5.0), because a participant that was finished may not be once somebody reopens the
    /// subject. A held step reopens nothing: the agent handed it over before the poll, so the poll goes on and waits for it.
    /// </remarks>
    public async Task JoinAsync(
        string conversationId,
        AgentName first,
        AgentName second,
        DateTimeOffset nowUtc,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default,
        bool voidsPoll = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        var stamp = ExchangeRow.FormatTimestamp(nowUtc);

        await _connection.ExecuteAsync(
            new CommandDefinition(
                """
                INSERT INTO conversation_participants (conversation_id, agent, joined_utc)
                VALUES (@Conversation, @Agent, @When)
                ON CONFLICT (conversation_id, agent) DO NOTHING;
                """,
                new[]
                {
                    new { Conversation = conversationId, Agent = first.Value, When = stamp },
                    new { Conversation = conversationId, Agent = second.Value, When = stamp }
                },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        if (voidsPoll)
        {
            await VoidPollAsync(conversationId, transaction, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Records that an agent that placed a file is party to the file's conversation.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="participant">The agent that placed the file.</param>
    /// <param name="nowUtc">The instant of joining.</param>
    /// <param name="transaction">The transaction recording the placement.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <remarks>
    /// <para>
    /// The one way into a conversation that is not an exchange (SPEC.md §5.0). A conversation started by a file has
    /// no exchange for membership to be derived from, and the agent that started it must be able to add a second
    /// file by naming it and take part in closing it.
    /// </para>
    /// <para>
    /// Unlike joining through a Request, this voids no poll: a file is not new work reopening the subject, and a
    /// participant that placed one has said nothing about whether it is finished.
    /// </para>
    /// </remarks>
    public Task JoinByPlacingAsync(
        string conversationId,
        AgentName participant,
        DateTimeOffset nowUtc,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        return _connection.ExecuteAsync(
            new CommandDefinition(
                """
                INSERT INTO conversation_participants (conversation_id, agent, joined_utc)
                VALUES (@Conversation, @Agent, @When)
                ON CONFLICT (conversation_id, agent) DO NOTHING;
                """,
                new { Conversation = conversationId, Agent = participant.Value, When = ExchangeRow.FormatTimestamp(nowUtc) },
                transaction,
                cancellationToken: cancellationToken));
    }

    /// <summary>Makes the person a participant of a conversation they placed a file in, as an agent's placement does.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="nowUtc">The instant of joining.</param>
    /// <param name="transaction">The transaction recording the placement.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <remarks>
    /// A participant is anyone that placed a file in the conversation (SPEC.md §5.0), the person too. The person's file is
    /// recorded with no placer, so the seat is found by its adapter; a store with no person seat yet joins nobody.
    /// </remarks>
    public Task JoinThePersonByPlacingAsync(
        string conversationId,
        DateTimeOffset nowUtc,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        return _connection.ExecuteAsync(
            new CommandDefinition(
                """
                INSERT INTO conversation_participants (conversation_id, agent, joined_utc)
                SELECT @Conversation, name, @When FROM agents WHERE adapter = @Adapter
                ON CONFLICT (conversation_id, agent) DO NOTHING;
                """,
                new { Conversation = conversationId, When = ExchangeRow.FormatTimestamp(nowUtc), Adapter = PersonSeat.Adapter },
                transaction,
                cancellationToken: cancellationToken));
    }

    /// <summary>Discards a poll in progress and every vote cast in it.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="transaction">A transaction to write within, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns><see langword="true"/> if a poll was in progress and has been discarded.</returns>
    /// <remarks>
    /// A no-op unless the conversation is <see cref="ConversationState.Closing"/>, so it can never be a
    /// back door to reopening a closed one.
    /// </remarks>
    public async Task<bool> VoidPollAsync(
        string conversationId,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        using var scope = WriteScope.Begin(_connection, transaction);

        var affected = await _connection.ExecuteAsync(
            new CommandDefinition(
                "UPDATE conversations SET state = 'OPEN' WHERE id = @Conversation AND state = 'CLOSING';",
                new { Conversation = conversationId },
                scope.Transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        if (affected > 0)
        {
            await _connection.ExecuteAsync(
                new CommandDefinition(
                    """
                    UPDATE conversation_participants
                       SET vote = NULL, voted_utc = NULL, polled_utc = NULL
                     WHERE conversation_id = @Conversation;
                    """,
                    new { Conversation = conversationId },
                    scope.Transaction,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        scope.Complete();
        return affected > 0;
    }

    /// <summary>Reports whether a participant is party to a conversation.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="agent">The participant.</param>
    /// <param name="transaction">A transaction to read within, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns><see langword="true"/> if it has been party to an exchange in it.</returns>
    public async Task<bool> IsParticipantAsync(
        string conversationId,
        AgentName agent,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        return await _connection.ExecuteScalarAsync<long>(
            new CommandDefinition(
                """
                SELECT count(*) FROM conversation_participants
                 WHERE conversation_id = @Conversation AND agent = @Agent;
                """,
                new { Conversation = conversationId, Agent = agent.Value },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false) > 0;
    }

    /// <summary>Opens a poll, putting the closure question to every participant worth asking.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="nowUtc">The instant the poll opened.</param>
    /// <param name="transaction">The transaction to write within.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <remarks>
    /// <para>
    /// Returns nothing, deliberately: the obvious return value is how many were asked, which is exactly
    /// the tally §5.0 forbids disclosing.
    /// </para>
    /// <para>
    /// <b>Only participants holding an open exchange are asked</b> (§5.0). One whose exchanges have all
    /// closed has said what it had to say, and starting it to ask whether it is finished would buy a
    /// turn for nothing. A retired participant is not asked, because its judgement lapsed with it.
    /// </para>
    /// <para>
    /// The proposer gets no exemption. It may propose, and a proposer that holds nothing open has
    /// already said the only thing the poll would ask it.
    /// </para>
    /// </remarks>
    public async Task BeginPollAsync(
        string conversationId,
        DateTimeOffset nowUtc,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        using var scope = WriteScope.Begin(_connection, transaction);

        await _connection.ExecuteAsync(
            new CommandDefinition(
                "UPDATE conversations SET state = 'CLOSING' WHERE id = @Conversation AND state = 'OPEN';",
                new { Conversation = conversationId },
                scope.Transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        await _connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE conversation_participants
                   SET polled_utc = @When
                 WHERE conversation_id = @Conversation
                   AND polled_utc IS NULL
                   AND agent NOT IN (SELECT name FROM agents WHERE status = 'retired')
                   AND agent IN (SELECT requester FROM exchanges
                                  WHERE conversation_id = @Conversation AND state = 'OPEN'
                                 UNION
                                 SELECT receiver FROM exchanges
                                  WHERE conversation_id = @Conversation AND state = 'OPEN');
                """,
                new { Conversation = conversationId, When = ExchangeRow.FormatTimestamp(nowUtc) },
                scope.Transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        scope.Complete();
    }

    /// <summary>Says whether a poll in progress is waiting on one participant's vote.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="agent">The participant.</param>
    /// <param name="transaction">A transaction to read within, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns><see langword="true"/> when the conversation is polling, the participant was asked, and it has not answered.</returns>
    /// <remarks>
    /// The person's last to-do done answers only a poll still waiting on them (SPEC.md §5.0): an answer already given stands,
    /// because <see cref="RecordVoteAsync"/> would overwrite it.
    /// </remarks>
    public async Task<bool> IsWaitingOnAsync(
        string conversationId,
        AgentName agent,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        return await _connection.ExecuteScalarAsync<long>(
            new CommandDefinition(
                """
                SELECT count(*)
                  FROM conversation_participants p
                  JOIN conversations c ON c.id = p.conversation_id
                 WHERE c.id = @Conversation
                   AND c.state = 'CLOSING'
                   AND p.agent = @Agent
                   AND p.polled_utc IS NOT NULL
                   AND p.vote IS NULL;
                """,
                new { Conversation = conversationId, Agent = agent.Value },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false) > 0;
    }

    /// <summary>Records a participant's answer to a poll it was asked.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="agent">The participant answering.</param>
    /// <param name="vote">Its answer.</param>
    /// <param name="nowUtc">The instant it answered.</param>
    /// <param name="transaction">A transaction to write within, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns><see langword="true"/> if the vote was recorded.</returns>
    /// <remarks>
    /// Refuses a participant never polled and a conversation not polling, in the <c>WHERE</c> clause
    /// rather than by trusting the caller. A later vote overwrites an earlier one, so a participant that
    /// declined and has since been satisfied can say so.
    /// </remarks>
    public async Task<bool> RecordVoteAsync(
        string conversationId,
        AgentName agent,
        Vote vote,
        DateTimeOffset nowUtc,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        var affected = await _connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE conversation_participants
                   SET vote = @Vote, voted_utc = @When
                 WHERE conversation_id = @Conversation
                   AND agent = @Agent
                   AND polled_utc IS NOT NULL
                   AND EXISTS (SELECT 1 FROM conversations
                                WHERE id = @Conversation AND state = 'CLOSING');
                """,
                new
                {
                    Conversation = conversationId,
                    Agent = agent.Value,
                    Vote = FormatVote(vote),
                    When = ExchangeRow.FormatTimestamp(nowUtc)
                },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return affected > 0;
    }

    /// <summary>Closes a conversation by consensus if its poll has been satisfied.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="nowUtc">The instant to close at.</param>
    /// <param name="transaction">A transaction to write within, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns><see langword="true"/> if the conversation is now closed.</returns>
    /// <remarks>
    /// <para>
    /// <b>Every participant asked must have agreed.</b> A decline blocks outright, and so does silence:
    /// a participant that has not answered has not agreed (§5.0). A retired participant counts for
    /// nothing either way.
    /// </para>
    /// <para>
    /// Work still open when the participants agree ends <c>closed</c>, with the broker's Result to each
    /// participant holding it, exactly as a person's close does (§14).
    /// </para>
    /// <para>
    /// <b>Agreement never closes a live roadmap item's conversation</b> (§5.7). Only the person closes one, because a
    /// closed conversation never reopens and an item has only the one: agents agreeing to close it while a part was
    /// blocked would leave the item with nowhere to carry on.
    /// </para>
    /// </remarks>
    public async Task<bool> TryConcludeAsync(
        string conversationId,
        DateTimeOffset nowUtc,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        using var scope = WriteScope.Begin(_connection, transaction);

        var polling = await _connection.ExecuteScalarAsync<long>(
            new CommandDefinition(
                "SELECT count(*) FROM conversations WHERE id = @Conversation AND state = 'CLOSING';",
                new { Conversation = conversationId },
                scope.Transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false) > 0;

        var blocking = await _connection.ExecuteScalarAsync<long>(
            new CommandDefinition(
                """
                SELECT count(*)
                  FROM conversation_participants p
                 WHERE p.conversation_id = @Conversation
                   AND p.polled_utc IS NOT NULL
                   AND p.agent NOT IN (SELECT name FROM agents WHERE status = 'retired')
                   AND (p.vote IS NULL OR p.vote = 'not_done');
                """,
                new { Conversation = conversationId },
                scope.Transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        if (!polling || blocking > 0)
        {
            scope.Complete();
            return false;
        }

        // A poll on a live item's conversation can only be one begun before agreement stopped closing them, and it is
        // discarded rather than left to ask its participants a question whose answer can never close anything.
        if (await BelongsToALiveItemAsync(conversationId, scope.Transaction, cancellationToken).ConfigureAwait(false))
        {
            _ = await VoidPollAsync(conversationId, scope.Transaction, cancellationToken).ConfigureAwait(false);
            scope.Complete();
            return false;
        }

        var closed = await CloseAsync(
            conversationId, ConversationCloser.Consensus, reason: null, nowUtc, scope.Transaction,
            cancellationToken).ConfigureAwait(false);

        scope.Complete();
        return closed;
    }

    /// <summary>Says whether a conversation is the one reserved for a roadmap item that has not been removed.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="transaction">A transaction to read within, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns><see langword="true"/> if a live item reserves it.</returns>
    /// <remarks>
    /// Read from the reservation and never from the name, so an agent cannot make a conversation an item's (§5.7). A
    /// removed item's conversation belongs to no item, and its participants may close it as any other.
    /// </remarks>
    public async Task<bool> BelongsToALiveItemAsync(
        string conversationId,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        return await _connection.ExecuteScalarAsync<long>(
            new CommandDefinition(
                """
                SELECT count(*)
                  FROM roadmap_item_conversations c
                  JOIN roadmap_items i ON i.id = c.item_id
                 WHERE c.conversation_id = @Conversation
                   AND i.removed_rev IS NULL;
                """,
                new { Conversation = conversationId },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false) > 0;
    }

    /// <summary>Closes a conversation on the person's word, regardless of its participants' votes.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="reason">Why, told to every participant holding open work; or <see langword="null"/>.</param>
    /// <param name="nowUtc">The instant of closure.</param>
    /// <param name="transaction">A transaction to enlist in, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns><see langword="true"/> if this call closed it.</returns>
    /// <remarks>
    /// §10.2's <c>force_conclude</c>, and an operator operation only. It closes a conversation in any
    /// state short of closed: a person ending work should not have to wait for somebody to propose it.
    /// </remarks>
    public Task<bool> ForceConcludeAsync(
        string conversationId,
        string? reason,
        DateTimeOffset nowUtc,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        return CloseAsync(
            conversationId, ConversationCloser.Person, reason, nowUtc, transaction, cancellationToken);
    }

    /// <summary>
    /// Closes one open Request the person is a party to, without an answer, and leaves its conversation open.
    /// </summary>
    /// <param name="exchangeId">The exchange.</param>
    /// <param name="reason">The person's reason, if one was given.</param>
    /// <param name="nowUtc">The instant of closure.</param>
    /// <param name="transaction">A transaction to enlist in, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>The exchange, if this call closed it, so the caller can tell its two sides.</returns>
    /// <remarks>
    /// §10.2's <c>close_request</c>. A question goes stale: it was answered somewhere else, or stopped mattering. Closing
    /// its conversation would end everything else in it, and answering it would put words in the record the person does
    /// not mean. It is the same <c>closed</c> Result a person's close of a conversation writes, so both sides are told.
    /// <b>Only the person's own.</b> Between two agents a Request is closed by its receiver, or with its conversation:
    /// closing one out from under them from here would also strand what a facilitator's question keeps beside it.
    /// <b>On a to-do it is the person's Close</b>, and on the last thing they owe or are owed in its conversation it is their
    /// yes to a poll waiting on them, as Mark done is (SPEC.md §5.0, exchange #251), in this same write.
    /// </remarks>
    public async Task<Exchange?> CloseRequestAsync(
        long exchangeId,
        string? reason,
        DateTimeOffset nowUtc,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        using var scope = WriteScope.Begin(_connection, transaction);

        var exchanges = new ExchangeRepository(_connection);
        var exchange = await exchanges.GetAsync(exchangeId, scope.Transaction, cancellationToken).ConfigureAwait(false);

        var persons = exchange is null
            ? 0
            : await _connection.ExecuteScalarAsync<long>(
                new CommandDefinition(
                    "SELECT count(*) FROM agents WHERE name IN (@Requester, @Receiver) AND adapter = 'parley-console';",
                    new { Requester = exchange.Requester.Value, Receiver = exchange.Receiver.Value },
                    scope.Transaction,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

        if (exchange is null || persons == 0 || exchange.State != ExchangeState.Open)
        {
            scope.Complete();
            return null;
        }

        var payload = RenderClosed(
            ClosedWords.Request, ConversationCloser.Person, reason);

        await EndByBrokerAsync(exchange, payload, nowUtc, scope.Transaction, cancellationToken).ConfigureAwait(false);

        // A to-do is always the agent's Request to the person, so its receiver is the person; anything else is no to-do, and
        // the step finds no conversation for it.
        await AgreeOnTheLastTodoAsync(exchange.Id, exchange.Receiver, nowUtc, scope.Transaction, cancellationToken)
            .ConfigureAwait(false);

        scope.Complete();
        return exchange;
    }

    /// <summary>
    /// Counts the last to-do in a conversation ending, by the person's Mark done or Close or by its agent's closing note after
    /// their reply (exchange #383), as their yes to a poll waiting on them (SPEC.md §5.0, §5.3, §5.6), inside the write that
    /// ended it.
    /// </summary>
    /// <param name="closed">The exchange that has just closed.</param>
    /// <param name="person">The person: the to-do's receiver, the only participant who can end one.</param>
    /// <param name="nowUtc">The instant it closed, which the vote carries.</param>
    /// <param name="transaction">The write that closed it.</param>
    /// <param name="cancellationToken">Cancels the reads and writes.</param>
    /// <returns>A task that completes when the vote, if any, is recorded.</returns>
    /// <remarks>
    /// <para>
    /// <b>No surface lets a person vote</b>, and a poll begun while a to-do waited on them asks them, so without this the
    /// conversation stayed open after the to-do ended until the person closed it by hand (owner, 2026-12-01, option b; Close
    /// added in exchange #251). Ending the last thing they owe there says they have nothing left there, which is what agreeing
    /// to close says.
    /// </para>
    /// <para>
    /// <b>Only a to-do, only a poll still waiting on them, and only once it was the last thing they owed or were owed
    /// there.</b> With another to-do, a Request of theirs or a question to them still open nothing is voted, because agreement
    /// would close it unanswered; an answer already given stands; a conversation not being polled is not polled. The vote goes
    /// through the one poll-answer path, so it is recorded as theirs, and the conversation closes by consensus exactly when it
    /// would had they voted. In the closing write, so the to-do and the vote are stored together or not at all.
    /// </para>
    /// </remarks>
    public async Task AgreeOnTheLastTodoAsync(
        long closed,
        AgentName person,
        DateTimeOffset nowUtc,
        SqliteTransaction transaction,
        CancellationToken cancellationToken = default)
    {
        if (await new ExchangeRepository(_connection).ConversationOfLastTodoAsync(closed, person, transaction, cancellationToken)
                .ConfigureAwait(false) is not { } conversation
            || !await IsWaitingOnAsync(conversation, person, transaction, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        _ = await RecordVoteAsync(conversation, person, Vote.Done, nowUtc, transaction, cancellationToken).ConfigureAwait(false);
        _ = await TryConcludeAsync(conversation, nowUtc, transaction, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Closes a conversation, and ends every exchange still open in it with the broker's <c>closed</c>
    /// Result to each participant holding it — in one write.
    /// </summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="closer">Who closed it.</param>
    /// <param name="reason">The person's reason, if one was given.</param>
    /// <param name="nowUtc">The instant of closure.</param>
    /// <param name="transaction">A transaction to enlist in, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns><see langword="true"/> if this call closed it.</returns>
    /// <remarks>
    /// <para>
    /// <b>The close and the notices are one write</b> (§14). An exchange is closable exactly once, so a
    /// close that committed without its notices would leave a participant working on something ended,
    /// with nothing ever revisiting it.
    /// </para>
    /// <para>
    /// Both parties are told: the receiver so it stops, the requester so it knows its work was not done.
    /// Each notice is a Result carrying an outcome of <c>closed</c> for every item the Request carried,
    /// attributed to <c>parley:broker</c>, which the schema requires of an exchange first closing as closed and
    /// forbids of anything else (§9.3). It says who closed it and nothing a participant wrote, so it cannot exceed
    /// the message cap by quoting one.
    /// </para>
    /// </remarks>
    private async Task<bool> CloseAsync(
        string conversationId,
        ConversationCloser closer,
        string? reason,
        DateTimeOffset nowUtc,
        SqliteTransaction? transaction,
        CancellationToken cancellationToken)
    {
        using var scope = WriteScope.Begin(_connection, transaction);

        var closed = await _connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE conversations
                   SET state = 'CLOSED', closed_utc = @When, closed_by = @By
                 WHERE id = @Conversation AND state <> 'CLOSED';
                """,
                new
                {
                    Conversation = conversationId,
                    When = ExchangeRow.FormatTimestamp(nowUtc),
                    By = closer == ConversationCloser.Person ? "person" : "consensus"
                },
                scope.Transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false) > 0;

        if (!closed)
        {
            scope.Complete();
            return false;
        }

        var open = await new ExchangeRepository(_connection)
            .GetOpenInConversationAsync(conversationId, scope.Transaction, cancellationToken).ConfigureAwait(false);

        var payload = ClosedResult(conversationId, closer, reason);

        foreach (var exchange in open)
        {
            await EndByBrokerAsync(exchange, payload, nowUtc, scope.Transaction, cancellationToken).ConfigureAwait(false);
        }

        scope.Complete();
        return true;
    }

    /// <summary>Ends an open exchange with the broker's <c>closed</c> Result to each of its two sides.</summary>
    /// <param name="exchange">The exchange, open and read in this transaction.</param>
    /// <param name="payload">What both are told.</param>
    /// <param name="nowUtc">The instant of closure.</param>
    /// <param name="transaction">The write that ends it.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when it is ended.</returns>
    /// <remarks>
    /// Steps held under it end with it: nobody did the one they waited for, so the person is asked for none of them. The
    /// Result to the agent that ordered them says which they were (SPEC.md §5.3).
    /// </remarks>
    private async Task EndByBrokerAsync(
        Exchange exchange, string payload, DateTimeOffset nowUtc, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        var messages = new MessageRepository(_connection);
        var steps = new HeldStepRepository(_connection);

        var told = await messages.AppendAsync(
            exchange.Id, MessageType.Result, exchange.Receiver, exchange.Requester, Responder.Broker,
            payload, nowUtc, transaction, cancellationToken).ConfigureAwait(false);

        await messages.AppendAsync(
            exchange.Id, MessageType.Result, exchange.Requester, exchange.Receiver, Responder.Broker,
            payload, nowUtc, transaction, cancellationToken).ConfigureAwait(false);

        if (await steps.TakeAsync(exchange.Id, transaction, cancellationToken).ConfigureAwait(false) is { Count: > 0 } held)
        {
            await steps.NoteAsync(
                told.Message.Id,
                new StepsAfter(exchange.Id, null, null, [.. held.Select(step => step.Line)]),
                transaction,
                cancellationToken).ConfigureAwait(false);
        }

        if (!exchange.CloseWithConversation(nowUtc).Succeeded
            || !await new ExchangeRepository(_connection).SaveAsync(exchange, transaction, cancellationToken).ConfigureAwait(false))
        {
            // Unreachable under the write lock this transaction holds; thrown so the whole close rolls back rather than
            // committing one around work left open.
            throw new InvalidOperationException($"Exchange {exchange.Id} changed while it was being closed.");
        }
    }

    private static string ClosedResult(
        string conversationId, ConversationCloser closer, string? reason) =>
        RenderClosed(
            closer == ConversationCloser.Person
                ? $"The person running the deployment closed conversation {conversationId} before this was finished."
                : $"The participants agreed conversation {conversationId} was finished before this was.",
            closer,
            reason);

    private static string RenderClosed(string text, ConversationCloser closer, string? reason)
    {
        if (!string.IsNullOrWhiteSpace(reason))
        {
            var trimmed = reason.Trim();
            text += ClosedWords.Reason + (trimmed.Length > MaxReasonCharacters
                ? string.Concat(trimmed.AsSpan(0, MaxReasonCharacters), "...")
                : trimmed);
        }

        var payload = Render(text);

        // A long reason could still pass the cap. The notice matters more than its wording, so the
        // reason goes before the close does.
        return payload.Length <= MessageLimits.MaxPayloadCharacters ? payload : Render("Closed.");

        string Render(string said) => JsonSerializer.Serialize(new
        {
            outcomes = new[] { new { id = PayloadShape.WholeRequest, outcome = "closed", text = said } },
            closed_by = closer == ConversationCloser.Person ? "person" : "consensus"
        });
    }

    /// <summary>Lists every conversation with a poll in progress.</summary>
    /// <param name="transaction">A transaction to read within, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The identifiers of conversations currently polling.</returns>
    public async Task<IReadOnlyList<string>> GetPollingAsync(
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        var rows = await _connection.QueryAsync<string>(
            new CommandDefinition(
                "SELECT id FROM conversations WHERE state = 'CLOSING' ORDER BY id;",
                transaction: transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.AsList();
    }

    /// <summary>
    /// The participants a closure poll is waiting on once nothing else is: shared by the flags and the wake.
    /// </summary>
    /// <remarks>
    /// Polled, silent and not retired, in a conversation still closing that has no open exchange and no live
    /// decline. §5.0 asks such a participant again and shows it to the person, so a participant that
    /// finished its part and never voted does not leave the conversation closing with nobody told.
    /// </remarks>
    internal const string SilentVoters =
        """
          FROM conversation_participants p
          JOIN conversations c ON c.id = p.conversation_id
         WHERE c.state = 'CLOSING'
           AND p.polled_utc IS NOT NULL
           AND p.vote IS NULL
           AND p.agent NOT IN (SELECT name FROM agents WHERE status = 'retired')
           AND NOT EXISTS (SELECT 1 FROM exchanges x
                            WHERE x.conversation_id = c.id AND x.state = 'OPEN')
           AND NOT EXISTS (SELECT 1 FROM conversation_participants d
                            WHERE d.conversation_id = c.id
                              AND d.vote = 'not_done'
                              AND d.agent NOT IN (SELECT name FROM agents WHERE status = 'retired'))
        """;

    /// <summary>The participants one conversation is waiting on for nothing but a vote.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>
    /// Each one and when its poll began, ordered; empty unless the conversation is otherwise ready to close. The
    /// instant identifies the poll, so a caller can ask each participant again once for each poll.
    /// </returns>
    public async Task<IReadOnlyList<(AgentName Agent, DateTimeOffset PolledUtc)>> GetSilentVotersAsync(
        string conversationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        var rows = await _connection.QueryAsync<VoterRow>(
            new CommandDefinition(
                $"""
                SELECT p.agent AS Agent, p.polled_utc AS PolledUtc
                {SilentVoters}
                   AND c.id = @Conversation
                 ORDER BY p.agent;
                """,
                new { Conversation = conversationId },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. rows.Select(r => (AgentName.Create(r.Agent), ExchangeRow.ParseTimestamp(r.PolledUtc)))];
    }

    /// <summary>Which polls a participant still owes a vote on, shared by the read and the count.</summary>
    private const string OutstandingPolls =
        """
          FROM conversation_participants p
          JOIN conversations c ON c.id = p.conversation_id
         WHERE p.agent = @Agent
           AND c.state = 'CLOSING'
           AND p.polled_utc IS NOT NULL
           AND p.vote IS NULL
        """;

    /// <summary>How many closure polls a participant has not voted on.</summary>
    /// <param name="agent">The participant.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The number of polls waiting on it.</returns>
    public async Task<int> CountOutstandingPollsAsync(
        AgentName agent,
        CancellationToken cancellationToken = default) =>
        await _connection.ExecuteScalarAsync<int>(
            new CommandDefinition(
                $"""
                SELECT count(*)
                {OutstandingPolls};
                """,
                new { Agent = agent.Value },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

    /// <summary>Lists the closure polls outstanding against one participant.</summary>
    /// <param name="agent">The participant collecting its inbox.</param>
    /// <param name="most">The most to return, oldest first, or <see langword="null"/> for all.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The polls it has been asked and not yet answered.</returns>
    /// <remarks>
    /// Surfaced through the inbox rather than as a message, because §5 admits three message types and a
    /// fourth carrying the broker's questions would make the broker a participant others address. Shown
    /// on every collection until answered, which is how the silent participant is asked again.
    /// </remarks>
    public async Task<IReadOnlyList<ClosurePoll>> GetOutstandingPollsAsync(
        AgentName agent,
        int? most = null,
        CancellationToken cancellationToken = default)
    {
        var rows = await _connection.QueryAsync<PollRow>(
            new CommandDefinition(
                $"""
                SELECT p.conversation_id AS ConversationId, p.polled_utc AS PolledUtc
                {OutstandingPolls}
                 ORDER BY p.polled_utc, p.conversation_id
                 LIMIT @Most;
                """,
                new { Agent = agent.Value, Most = most ?? -1 },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. rows.Select(r => new ClosurePoll(r.ConversationId, ExchangeRow.ParseTimestamp(r.PolledUtc)))];
    }

    private static string FormatVote(Vote vote) => vote switch
    {
        Vote.Done => "done",
        Vote.NotDone => "not_done",
        _ => throw new ArgumentOutOfRangeException(nameof(vote), vote, null)
    };

    private sealed class PollRow
    {
        public string ConversationId { get; init; } = "";

        public string PolledUtc { get; init; } = "";
    }

    private sealed class VoterRow
    {
        public string Agent { get; init; } = "";

        public string PolledUtc { get; init; } = "";
    }

    /// <summary>Lists conversations for the operator listing of §10.2, most recent activity first.</summary>
    /// <param name="participant">Restrict to conversations this participant is party to, or null for all.</param>
    /// <param name="sinceUtc">Only those last active at or after this instant, if given.</param>
    /// <param name="untilUtc">Only those last active at or before this instant, if given.</param>
    /// <param name="limit">How many to return. The caller is expected to have bounded this.</param>
    /// <param name="beforeLastActivityUtc">Resume point: only those last active strictly before it.</param>
    /// <param name="beforeId">The identifier at that resume point, breaking ties the instant alone cannot.</param>
    /// <param name="includeArchived">Whether to list archived conversations as well.</param>
    /// <param name="omitAgentOnly">Whether to leave out the conversations the person is not in (<see cref="ConversationSummary.AgentOnly"/>).</param>
    /// <param name="among">Restrict to these conversations, or null for all.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>One page of summaries.</returns>
    /// <remarks>
    /// <para>
    /// Activity is read from the messages, because <c>opened_utc</c> says when a conversation started
    /// and nothing else says when anybody last used it.
    /// </para>
    /// <para>
    /// Paged by last activity rather than by offset, and the resume carries the identifier too: the
    /// Windows clock ticks about every 15.6ms, so two participants writing at once share a timestamp, and
    /// a resume on the instant alone would skip one of them with nothing saying so.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<ConversationSummary>> ListAsync(
        AgentName? participant = null,
        DateTimeOffset? sinceUtc = null,
        DateTimeOffset? untilUtc = null,
        int limit = 50,
        DateTimeOffset? beforeLastActivityUtc = null,
        string? beforeId = null,
        bool includeArchived = false,
        bool omitAgentOnly = false,
        IReadOnlyCollection<string>? among = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        var rows = await _connection.QueryAsync<ConversationSummaryRow>(
            new CommandDefinition(
                """
                WITH messaged AS (
                    -- The first and last message of each conversation are two ends of an index (conversation_id,
                    -- created_utc), not a pass over every message: a GROUP BY here read the whole table for every page
                    -- of 50, and the Inbox reads every page. The count is taken for the rows returned, below.
                    SELECT c.id,
                           (SELECT min(created_utc) FROM messages WHERE conversation_id = c.id) AS first_utc,
                           (SELECT max(created_utc) FROM messages WHERE conversation_id = c.id) AS last_utc
                      FROM conversations c
                ),
                -- A conversation started by placing a file has no message (SPEC.md §5.0), and is still a line of work
                -- a person must be able to find: its activity is when it opened, until a message says otherwise. One
                -- that was named and never used — no message, no participant, no file — still does not appear.
                activity AS (
                    SELECT c.id                                   AS id,
                           coalesce(m.first_utc, c.opened_utc)    AS first_utc,
                           coalesce(m.last_utc, c.opened_utc)     AS last_utc
                      FROM conversations c
                      LEFT JOIN messaged m ON m.id = c.id
                     WHERE m.last_utc IS NOT NULL
                        OR EXISTS (SELECT 1 FROM conversation_participants p WHERE p.conversation_id = c.id)
                        OR EXISTS (SELECT 1 FROM shared_files f WHERE f.conversation_id = c.id)
                        -- Everything moved out of it: it stays, and says what left (SPEC.md 5.0).
                        OR EXISTS (SELECT 1 FROM conversation_moves mv WHERE mv.source = c.id)
                ),
                -- Each conversation's newest close, found in one pass rather than once per conversation: nothing indexes
                -- exchanges by conversation, and a lookup per row read the whole table for every conversation on every page
                -- (review, lens 1 round 19). Every closed_utc is written as UTC round-trip text, so the greatest text is the
                -- latest instant.
                closes AS (
                    SELECT conversation_id AS id, max(closed_utc) AS last_closed
                      FROM exchanges
                     WHERE closed_utc IS NOT NULL
                     GROUP BY conversation_id
                )
                SELECT c.id                                       AS Id,
                       0                                          AS Messages,
                       a.first_utc                                AS FirstActivityUtc,
                       a.last_utc                                 AS LastActivityUtc,
                       EXISTS (SELECT 1 FROM exchanges e
                                WHERE e.conversation_id = c.id
                                  AND e.state = 'OPEN')           AS HasOpenExchange,
                       (c.archived_utc IS NOT NULL)               AS Archived,
                       (SELECT l.parent FROM conversation_links l
                         WHERE l.child = c.id)                    AS Parent,
                       (c.state = 'CLOSED')                       AS Closed,
                       cl.last_closed                             AS LastClosedUtc
                  FROM conversations c
                  JOIN activity a ON a.id = c.id
                  LEFT JOIN closes cl ON cl.id = c.id
                 WHERE (@IncludeArchived OR c.archived_utc IS NULL)
                   AND (NOT @OmitAgentOnly
                        OR NOT EXISTS (SELECT 1 FROM conversation_participants p WHERE p.conversation_id = c.id)
                        OR EXISTS (SELECT 1 FROM conversation_participants p
                                    WHERE p.conversation_id = c.id
                                      AND substr(p.agent, 1, length(@Person)) = @Person))
                   AND (@Participant IS NULL
                        OR EXISTS (SELECT 1 FROM conversation_participants p
                                    WHERE p.conversation_id = c.id
                                      AND p.agent = @Participant))
                   AND (@Since IS NULL OR a.last_utc >= @Since)
                   AND (@Until IS NULL OR a.last_utc <= @Until)
                   AND (@Among IS NULL OR c.id IN (SELECT value FROM json_each(@Among)))
                   AND (@Before IS NULL
                        OR a.last_utc < @Before
                        OR (a.last_utc = @Before AND c.id < @BeforeId))
                 ORDER BY a.last_utc DESC, c.id DESC
                 LIMIT @Limit;
                """,
                new
                {
                    Participant = participant?.Value,
                    Since = Format(sinceUtc),
                    Until = Format(untilUtc),
                    Before = Format(beforeLastActivityUtc),
                    BeforeId = beforeId ?? string.Empty,
                    Limit = limit,
                    Among = among is null ? null : JsonSerializer.Serialize(among),
                    IncludeArchived = includeArchived,
                    OmitAgentOnly = omitAgentOnly,
                    Person = PersonPrefix
                },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        var summaries = new List<ConversationSummary>();

        foreach (var row in rows)
        {
            var participants = await _connection.QueryAsync<string>(
                new CommandDefinition(
                    """
                    SELECT agent
                      FROM conversation_participants
                     WHERE conversation_id = @Id
                     ORDER BY agent;
                    """,
                    new { row.Id },
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

            // Counted for the page's rows only: counting for every conversation to find the page read every message.
            var messageCount = await _connection.ExecuteScalarAsync<int>(
                new CommandDefinition(
                    "SELECT count(*) FROM messages WHERE conversation_id = @Id;",
                    new { row.Id },
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

            // By the reservation and by nothing else: a payload or a name that merely looks like an item's marks no
            // conversation as one (SPEC.md §5.7).
            var reserved = await new RoadmapRepository(_connection)
                .ReservationOfAsync(row.Id, cancellationToken).ConfigureAwait(false);

            summaries.Add(new ConversationSummary(
                row.Id,
                [.. participants.Select(AgentName.Create)],
                messageCount,
                ExchangeRow.ParseTimestamp(row.FirstActivityUtc),
                ExchangeRow.ParseTimestamp(row.LastActivityUtc),
                row.HasOpenExchange,
                row.Archived,
                reserved is { } r ? new RoadmapItemRef(r.RoadmapId, r.RoadmapNumber, r.Title, r.ItemNumber, r.Removed) : null,
                row.Parent,
                row.Closed,
                row.LastClosedUtc is { Length: > 0 } closed ? ExchangeRow.ParseTimestamp(closed) : null));
        }

        return summaries;
    }

    /// <summary>How the person's name begins in every project, so SQL asks what <see cref="PersonSeat.Is"/> asks.</summary>
    private const string PersonPrefix = PersonSeat.Role + "@";

    private sealed class OmittedRow
    {
        public int Archived { get; init; }

        public int AgentOnly { get; init; }

        public int Open { get; init; }
    }

    /// <summary>Counts what a listing with the same filters leaves out, over every page of it.</summary>
    /// <param name="participant">Restrict to conversations this participant is party to, or null for all.</param>
    /// <param name="sinceUtc">Only those last active at or after this instant, if given.</param>
    /// <param name="untilUtc">Only those last active at or before this instant, if given.</param>
    /// <param name="includeArchived">Whether to list archived conversations as well.</param>
    /// <param name="omitAgentOnly">Whether to leave out the conversations the person is not in (<see cref="ConversationSummary.AgentOnly"/>).</param>
    /// <param name="among">Restrict to these conversations, or null for all.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>How many were left out, of which kind, and how many of them hold an open exchange.</returns>
    /// <remarks>
    /// Across the whole filtered set rather than per page, and part of the listing contract: a conversation that is
    /// left out goes on receiving messages, so a surface that could not tell it existed would be hiding traffic. One
    /// that is both archived and the agents' own is counted once, as archived, while archived ones are left out.
    /// </remarks>
    public async Task<ConversationsOmitted> CountOmittedAsync(
        AgentName? participant = null,
        DateTimeOffset? sinceUtc = null,
        DateTimeOffset? untilUtc = null,
        bool includeArchived = false,
        bool omitAgentOnly = false,
        IReadOnlyCollection<string>? among = null,
        CancellationToken cancellationToken = default)
    {
        var row = await _connection.QuerySingleAsync<OmittedRow>(
            new CommandDefinition(
                """
                WITH messaged AS (
                    SELECT c.id,
                           (SELECT max(created_utc) FROM messages WHERE conversation_id = c.id) AS last_utc
                      FROM conversations c
                ),
                activity AS (
                    SELECT c.id AS id, coalesce(m.last_utc, c.opened_utc) AS last_utc
                      FROM conversations c
                      LEFT JOIN messaged m ON m.id = c.id
                     WHERE m.last_utc IS NOT NULL
                        OR EXISTS (SELECT 1 FROM conversation_participants p WHERE p.conversation_id = c.id)
                        OR EXISTS (SELECT 1 FROM shared_files f WHERE f.conversation_id = c.id)
                        OR EXISTS (SELECT 1 FROM conversation_moves mv WHERE mv.source = c.id)
                ),
                matched AS (
                    SELECT (NOT @IncludeArchived AND c.archived_utc IS NOT NULL) AS archived,
                           (@OmitAgentOnly
                            AND EXISTS (SELECT 1 FROM conversation_participants p WHERE p.conversation_id = c.id)
                            AND NOT EXISTS (SELECT 1 FROM conversation_participants p
                                             WHERE p.conversation_id = c.id
                                               AND substr(p.agent, 1, length(@Person)) = @Person)) AS agent_only,
                           EXISTS (SELECT 1 FROM exchanges e
                                    WHERE e.conversation_id = c.id
                                      AND e.state = 'OPEN') AS is_open
                      FROM conversations c
                      JOIN activity a ON a.id = c.id
                     WHERE (@Participant IS NULL
                            OR EXISTS (SELECT 1 FROM conversation_participants p
                                        WHERE p.conversation_id = c.id
                                          AND p.agent = @Participant))
                       AND (@Since IS NULL OR a.last_utc >= @Since)
                       AND (@Until IS NULL OR a.last_utc <= @Until)
                       AND (@Among IS NULL OR c.id IN (SELECT value FROM json_each(@Among)))
                )
                SELECT coalesce(sum(archived), 0)                                 AS Archived,
                       coalesce(sum(agent_only AND NOT archived), 0)              AS AgentOnly,
                       coalesce(sum((archived OR agent_only) AND is_open), 0)     AS Open
                  FROM matched;
                """,
                new
                {
                    Participant = participant?.Value,
                    Since = Format(sinceUtc),
                    Until = Format(untilUtc),
                    Among = among is null ? null : JsonSerializer.Serialize(among),
                    IncludeArchived = includeArchived,
                    OmitAgentOnly = omitAgentOnly,
                    Person = PersonPrefix
                },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return new ConversationsOmitted(row.Archived, row.AgentOnly, row.Open);
    }

    /// <summary>Puts a conversation out of the ordinary listing, or brings it back.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="archived">Whether it should be archived.</param>
    /// <param name="nowUtc">The current instant, recorded when archiving.</param>
    /// <param name="transaction">A transaction to write within, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>Whether anything changed.</returns>
    /// <remarks>
    /// The state column is not touched: archiving is orthogonal to closure. The <c>IS NULL</c> guards make
    /// it idempotent, so archiving twice does not move the timestamp to an event that did not happen.
    /// </remarks>
    public async Task<bool> SetArchivedAsync(
        string conversationId,
        bool archived,
        DateTimeOffset nowUtc,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        var changed = await _connection.ExecuteAsync(
            new CommandDefinition(
                archived
                    ? """
                      UPDATE conversations
                         SET archived_utc = @When
                       WHERE id = @Conversation AND archived_utc IS NULL;
                      """
                    : """
                      UPDATE conversations
                         SET archived_utc = NULL
                       WHERE id = @Conversation AND archived_utc IS NOT NULL;
                      """,
                new { Conversation = conversationId, When = ExchangeRow.FormatTimestamp(nowUtc) },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return changed > 0;
    }

    /// <summary>The conversations an act may archive, and whether each is between agents only.</summary>
    /// <param name="named">The conversations asked for, or null for every listed one that holds no open exchange.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Those that exist and are not archived, by identifier.</returns>
    /// <remarks>One nobody ever used is in no listing (<see cref="ListAsync"/>), so an act on every closed one leaves it.</remarks>
    public async Task<IReadOnlyList<(string Id, bool AgentOnly)>> GetToArchiveAsync(
        IReadOnlyCollection<string>? named, CancellationToken cancellationToken = default)
    {
        var rows = await _connection.QueryAsync<(string Id, bool AgentOnly)>(
            new CommandDefinition(
                """
                SELECT c.id,
                       EXISTS (SELECT 1 FROM conversation_participants p WHERE p.conversation_id = c.id)
                       AND NOT EXISTS (SELECT 1 FROM conversation_participants p
                                        WHERE p.conversation_id = c.id
                                          AND substr(p.agent, 1, length(@Person)) = @Person)
                  FROM conversations c
                 WHERE c.archived_utc IS NULL
                   AND CASE
                         WHEN @Named IS NOT NULL THEN c.id IN (SELECT value FROM json_each(@Named))
                         ELSE NOT EXISTS (SELECT 1 FROM exchanges e WHERE e.conversation_id = c.id AND e.state = 'OPEN')
                              AND (EXISTS (SELECT 1 FROM messages m WHERE m.conversation_id = c.id)
                                   OR EXISTS (SELECT 1 FROM conversation_participants p WHERE p.conversation_id = c.id)
                                   OR EXISTS (SELECT 1 FROM shared_files f WHERE f.conversation_id = c.id)
                                   OR EXISTS (SELECT 1 FROM conversation_moves mv WHERE mv.source = c.id))
                       END
                 ORDER BY c.id;
                """,
                new { Named = named is null ? null : JsonSerializer.Serialize(named), Person = PersonPrefix },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. rows];
    }

    /// <summary>Which conversations each of some participants is party to.</summary>
    /// <param name="agents">The participants.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>One pair for each conversation and participant.</returns>
    public async Task<IReadOnlyList<(string Id, AgentName Agent)>> GetPartiesAsync(
        IEnumerable<AgentName> agents, CancellationToken cancellationToken = default)
    {
        var names = agents.Select(agent => agent.Value).ToList();

        if (names.Count == 0)
        {
            return [];
        }

        var rows = await _connection.QueryAsync<(string Id, string Agent)>(
            new CommandDefinition(
                """
                SELECT conversation_id, agent
                  FROM conversation_participants
                 WHERE agent IN (SELECT value FROM json_each(@Agents));
                """,
                new { Agents = JsonSerializer.Serialize(names) },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. rows.Select(row => (row.Id, AgentName.Create(row.Agent)))];
    }

    /// <summary>Puts several conversations out of the ordinary listing, all or none.</summary>
    /// <param name="ids">The conversations.</param>
    /// <param name="nowUtc">The current instant, recorded on each.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>How many changed: one archived already does not.</returns>
    public async Task<int> ArchiveAsync(
        IReadOnlyCollection<string> ids, DateTimeOffset nowUtc, CancellationToken cancellationToken = default) =>
        await _connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE conversations
                   SET archived_utc = @When
                 WHERE archived_utc IS NULL AND id IN (SELECT value FROM json_each(@Ids));
                """,
                new { Ids = JsonSerializer.Serialize(ids), When = ExchangeRow.FormatTimestamp(nowUtc) },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

    /// <summary>Reads what is left of a conversation that was destroyed.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The record, or <see langword="null"/> when no conversation of that name was destroyed.</returns>
    public async Task<DestroyedConversation?> GetDestroyedAsync(
        string conversationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        var row = await _connection.QuerySingleOrDefaultAsync<DestroyedRow>(
            new CommandDefinition(
                """
                SELECT id AS Id, destroyed_utc AS DestroyedUtc, messages AS Messages,
                       participants AS Participants
                  FROM destroyed_conversations
                 WHERE id = @Conversation;
                """,
                new { Conversation = conversationId },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        if (row is null)
        {
            return null;
        }

        return new DestroyedConversation(
            row.Id,
            ExchangeRow.ParseTimestamp(row.DestroyedUtc),
            row.Messages,
            [
                .. row.Participants
                    .Split(", ", StringSplitOptions.RemoveEmptyEntries)
                    .Where(name => AgentName.TryCreate(name, out _))
                    .Select(AgentName.Create)
            ]);
    }

    /// <summary>Deletes a conversation and everything belonging to it.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="nowUtc">The current instant, recorded on what is left.</param>
    /// <param name="transaction">A transaction to write within, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>What was destroyed, per table.</returns>
    /// <remarks>
    /// <para>
    /// <b>Foreign keys deferred to commit, and deliberately not cascading</b> — the shape of
    /// <c>AgentRepository.PurgeAsync</c>. A cascade deletes whatever it reaches and reports nothing, so a
    /// reference added later is swept silently; a deferred check refuses at commit and rolls everything
    /// back (§14).
    /// </para>
    /// <para>
    /// The record is written before the deletes, because the participants and the message count are read
    /// from rows about to go. It holds facts and no content, and keeps the identifier taken.
    /// </para>
    /// </remarks>
    public async Task<DestroyOutcome> DestroyAsync(
        string conversationId,
        DateTimeOffset nowUtc,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        var outcome = await RazeAsync(conversationId, nowUtc, transaction, cancellationToken).ConfigureAwait(false);

        // Once committed: within a caller's transaction there is nothing in the file yet to flush.
        if (transaction is null)
        {
            ParleyDatabase.Flush(_connection);
        }

        return outcome;
    }

    private async Task<DestroyOutcome> RazeAsync(
        string conversationId,
        DateTimeOffset nowUtc,
        SqliteTransaction? transaction,
        CancellationToken cancellationToken)
    {

        using var scope = WriteScope.Begin(_connection, transaction);

        var exists = await _connection.ExecuteScalarAsync<long>(
            new CommandDefinition(
                "SELECT count(*) FROM conversations WHERE id = @Conversation;",
                new { Conversation = conversationId },
                scope.Transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false) > 0;

        if (!exists)
        {
            scope.Complete();
            return DestroyOutcome.NoSuchConversation;
        }

        var participants = await _connection.QueryAsync<string>(
            new CommandDefinition(
                """
                SELECT agent
                  FROM conversation_participants
                 WHERE conversation_id = @Conversation
                 ORDER BY agent;
                """,
                new { Conversation = conversationId },
                scope.Transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        var messages = await _connection.ExecuteScalarAsync<int>(
            new CommandDefinition(
                "SELECT count(*) FROM messages WHERE conversation_id = @Conversation;",
                new { Conversation = conversationId },
                scope.Transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        await ExecuteAsync("PRAGMA defer_foreign_keys = ON;").ConfigureAwait(false);

        var toll = new Dictionary<string, int>(StringComparer.Ordinal);

        // A step the person was never asked for is named too, so the operator is told it went (SPEC.md §5.3).
        await RazeAsync(
            "step_notes",
            "DELETE FROM step_notes WHERE message_id IN (SELECT id FROM messages WHERE conversation_id = @Conversation);")
            .ConfigureAwait(false);

        foreach (var table in new[] { "result_sources", "result_items", "conversation_cycles", "held_steps" })
        {
            await RazeAsync(
                table,
                // Interpolated because a table name cannot be a parameter; the name comes from the
                // array above and nowhere else.
                $"""
                DELETE FROM {table}
                 WHERE exchange_id IN (SELECT id FROM exchanges WHERE conversation_id = @Conversation);
                """).ConfigureAwait(false);
        }

        await RazeAsync("messages", "DELETE FROM messages WHERE conversation_id = @Conversation;")
            .ConfigureAwait(false);

        // Named rather than left to the cascade, so the operator is told (SPEC.md §14): one may be an agent's answer
        // waiting for the person's review.
        await RazeAsync(
            "ownership_questions",
            "DELETE FROM ownership_questions WHERE conversation_id = @Conversation;")
            .ConfigureAwait(false);

        // An exchange that ceases to exist is not news about where it went (SPEC.md §14).
        await ExecuteAsync(
            """
            DELETE FROM move_notices
             WHERE exchange_id IN (SELECT id FROM exchanges WHERE conversation_id = @Conversation);
            """).ConfigureAwait(false);

        // A move can leave what was settled elsewhere and what settled it here (SPEC.md 5.0). Nothing can name what is gone,
        // so the question stays closed and says only that: destroying is the person's erase control and has no exception.
        await ExecuteAsync(
            """
            UPDATE exchanges
               SET settled_by = NULL, outcome = 'closed'
             WHERE conversation_id <> @Conversation
               AND settled_by IN (SELECT id FROM exchanges WHERE conversation_id = @Conversation);
            """).ConfigureAwait(false);

        // What agents read of these exchanges (SPEC.md §5.8) goes with them: destroying is the person's erase control, and a tally of
        // who read an exchange that is gone is a trace of it. It holds no text, so it is not reported as removed text.
        await ExecuteAsync(
            """
            DELETE FROM history_reads
             WHERE kind = 'exchange'
               AND exchange_id IN (SELECT id FROM exchanges WHERE conversation_id = @Conversation);
            """).ConfigureAwait(false);

        await RazeAsync("exchanges", "DELETE FROM exchanges WHERE conversation_id = @Conversation;")
            .ConfigureAwait(false);

        // Its files (SPEC.md §14): every agent that fetched one is told it is gone before the records that say who
        // fetched what are deleted, and the rows are reported like every other. The folder on disk is the server's
        // to delete; the notices stay, having no key to the conversation, so the agents are still told.
        await new FileNoticeRepository(_connection).RaiseGoneForConversationsAsync(
            ConversationScope.One,
            new { Conversation = conversationId, When = ExchangeRow.FormatTimestamp(nowUtc) },
            scope.Transaction,
            cancellationToken).ConfigureAwait(false);

        await RazeAsync("file_fetches", "DELETE FROM file_fetches WHERE conversation_id = @Conversation;")
            .ConfigureAwait(false);

        await RazeAsync("shared_files", "DELETE FROM shared_files WHERE conversation_id = @Conversation;")
            .ConfigureAwait(false);

        await RazeAsync(
            "conversation_folders",
            "DELETE FROM conversation_folders WHERE conversation_id = @Conversation;")
            .ConfigureAwait(false);

        await RazeAsync(
            "conversation_participants",
            "DELETE FROM conversation_participants WHERE conversation_id = @Conversation;")
            .ConfigureAwait(false);

        await ExecuteAsync(
            """
            INSERT INTO destroyed_conversations (id, destroyed_utc, messages, participants)
            VALUES (@Conversation, @When, @Messages, @Participants);
            """).ConfigureAwait(false);

        // Not tolled: the toll is an account of collateral, and the conversation is what was asked for.
        await ExecuteAsync("DELETE FROM conversations WHERE id = @Conversation;").ConfigureAwait(false);

        scope.Complete();

        return DestroyOutcome.Razed(
            [.. toll.Where(t => t.Value > 0)
                    .OrderByDescending(t => t.Value)
                    .ThenBy(t => t.Key, StringComparer.Ordinal)
                    .Select(t => new PurgeToll(t.Key, t.Value))]);

        Task<int> ExecuteAsync(string sql) =>
            _connection.ExecuteAsync(
                new CommandDefinition(
                    sql,
                    new
                    {
                        Conversation = conversationId,
                        When = ExchangeRow.FormatTimestamp(nowUtc),
                        Messages = messages,
                        Participants = string.Join(", ", participants)
                    },
                    scope.Transaction,
                    cancellationToken: cancellationToken));

        async Task RazeAsync(string table, string sql)
        {
            var rows = await ExecuteAsync(sql).ConfigureAwait(false);
            toll[table] = toll.GetValueOrDefault(table) + rows;
        }
    }

    /// <summary>Renders an instant the way the store holds one, or null.</summary>
    /// <param name="instant">The instant.</param>
    /// <returns>The stored form, or <see langword="null"/>.</returns>
    /// <remarks>
    /// Exactly <see cref="ExchangeRow.FormatTimestamp(DateTimeOffset)"/>'s rendering, because these values
    /// are compared as text: a <see cref="DateTime"/> rendered with "O" ends in <c>Z</c> and sorts after
    /// the same instant ending in <c>+00:00</c>.
    /// </remarks>
    private static string? Format(DateTimeOffset? instant) =>
        instant is null ? null : ExchangeRow.FormatTimestamp(instant.Value);

    private sealed class DestroyedRow
    {
        public string Id { get; init; } = string.Empty;

        public string DestroyedUtc { get; init; } = string.Empty;

        public int Messages { get; init; }

        public string Participants { get; init; } = string.Empty;
    }

    private sealed class ConversationSummaryRow
    {
        public string Id { get; init; } = string.Empty;

        public string? Parent { get; init; }

        public bool Closed { get; init; }

        public int Messages { get; init; }

        public string FirstActivityUtc { get; init; } = string.Empty;

        public string LastActivityUtc { get; init; } = string.Empty;

        public bool HasOpenExchange { get; init; }

        public bool Archived { get; init; }

        public string? LastClosedUtc { get; init; }
    }

    private sealed class ConversationRow
    {
        public string Id { get; init; } = "";

        public string State { get; init; } = "";

        public string OpenedUtc { get; init; } = "";

        public string? ClosedUtc { get; init; }

        public string? ClosedBy { get; init; }

        public ConversationRecord ToDomain() => new(
            Id,
            State switch
            {
                "OPEN" => ConversationState.Open,
                "CLOSING" => ConversationState.Closing,
                "CLOSED" => ConversationState.Closed,
                _ => throw new InvalidOperationException($"Unrecognised conversation state '{State}'.")
            },
            ExchangeRow.ParseTimestamp(OpenedUtc),
            ClosedUtc is null ? null : ExchangeRow.ParseTimestamp(ClosedUtc),
            ClosedBy switch
            {
                null => null,
                "consensus" => ConversationCloser.Consensus,
                "person" => ConversationCloser.Person,
                _ => throw new InvalidOperationException($"Unrecognised closer '{ClosedBy}'.")
            });
    }
}
