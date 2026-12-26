using Microsoft.Data.Sqlite;
using Parley.Core;
using Parley.Store;

namespace Parley.Broker;

/// <summary>
/// The agent operations of SPEC.md §10.1, and what happens when an agent attaches and on every tick.
/// </summary>
/// <remarks>
/// <para>
/// Thin on purpose. The repositories hold the rules that need storage and <see cref="Exchange"/> holds the
/// state machine; this decides when each runs and makes every operation that moves an exchange and writes
/// a message commit both or neither (§10.1). A broker that grew its own persistence or state machine
/// would be a third place for the rules to live.
/// </para>
/// <para>
/// It owns no timer. Scheduling belongs to the host, and a broker that owned its own clock could not be
/// tested without one.
/// </para>
/// <para>
/// <b>Not thread-safe, and the host must serialise access.</b> A broker holds one connection for its
/// lifetime, and a <see cref="SqliteConnection"/> is not thread-safe. A host runs its brokers behind one
/// gate, which at this scale costs nothing — the work is a handful of indexed queries against a local file.
/// </para>
/// </remarks>
public sealed class Broker
{
    private readonly SqliteConnection _connection;
    private readonly AgentRepository _agents;
    private readonly ExchangeRepository _exchanges;
    private readonly MessageRepository _messages;
    private readonly ConversationRepository _conversations;
    private readonly HeldStepRepository _heldSteps;
    private readonly Pruner _pruner;
    private readonly HistoryRate _historyRate;
    private readonly BrokerOptions _options;

    /// <summary>When this broker last applied the retention policy, or <see langword="null"/> since starting.</summary>
    /// <remarks>
    /// Per process rather than stored. Losing it means a restarted broker prunes once on its first tick,
    /// which it should do anyway.
    /// </remarks>
    private DateTimeOffset? _prunedUtc;

    /// <summary>Creates a broker over an open connection.</summary>
    /// <param name="connection">
    /// An open, already-migrated connection. Borrowed and never closed: the caller opens it, keeps it,
    /// and closes it.
    /// </param>
    /// <param name="options">Lifecycle configuration, or <see langword="null"/> for defaults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is null.</exception>
    public Broker(SqliteConnection connection, BrokerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(connection);

        _options = options ?? BrokerOptions.Default;
        _options.Validate();

        _connection = connection;
        _agents = new AgentRepository(connection);
        _exchanges = new ExchangeRepository(connection);
        _messages = new MessageRepository(connection);
        _conversations = new ConversationRepository(connection);
        _heldSteps = new HeldStepRepository(connection);
        _pruner = new Pruner(connection);
        _historyRate = HistoryRate.For(connection);
    }

    /// <summary>Gets when this broker started, or <see langword="null"/> before it has.</summary>
    /// <remarks>Set by <see cref="StartAsync"/> for an agent's broker and by <see cref="ServeFrom"/> for the host's.</remarks>
    public DateTimeOffset? StartedUtc { get; private set; }

    /// <summary>Gets the agent this broker attached for, or <see langword="null"/> before it has.</summary>
    /// <remarks>
    /// Read by <see cref="DetachAsync"/>, so a process cannot mark somebody else's agent offline. It
    /// authorises nothing: every operation still takes the acting participant explicitly, because the
    /// identity boundary is the process and it lives in the adapter.
    /// </remarks>
    public AgentName? Attached { get; private set; }

    /// <summary>The namespace §11.3 reserves for the broker's own attributions.</summary>
    public const string ReservedResponderPrefix = Responder.ReservedPrefix;

    /// <summary>The most roadmap notices one collection hands over; the rest wait for the next.</summary>
    private const int RoadmapNoticesPerCollection = 50;

    /// <summary>The most move notices one collection carries (SPEC.md §5.0); the rest are counted and wait.</summary>
    private const int MoveNoticesPerCollection = 50;

    /// <summary>
    /// About how many characters of messages one collection hands over; what would pass it waits for the next.
    /// </summary>
    /// <remarks>
    /// A collection too large to arrive is never delivered: the reply is refused at the adapter's message size, so it is
    /// never acknowledged, and the next collection is the same size again. One agent sending another a few hundred long
    /// Requests made that happen to everybody else's messages. Kept well under what an adapter's own output carries to a
    /// model, and never fewer than one message, so a collection always moves.
    /// </remarks>
    private const int MessageCharactersPerCollection = 64_000;

    /// <summary>The most closure polls one collection lists; the rest are listed by later ones.</summary>
    /// <remarks>
    /// One agent can open any number of conversations with another and propose each is finished. Unbounded, the polls
    /// alone made a collection too large to arrive, and so never delivered.
    /// </remarks>
    private const int ClosurePollsPerCollection = 200;

    /// <summary>The longest responder identity storage accepts, per §11.3.</summary>
    private const int MaxResponderLength = 64;

    /// <summary>Marks a broker the host owns as started, for the sweep.</summary>
    /// <param name="nowUtc">The instant the host began serving.</param>
    /// <exception cref="InvalidOperationException">This broker has already started.</exception>
    /// <remarks>
    /// The sweep is the broker process's own work rather than any agent's, so it runs on a broker that
    /// never attaches. This marks it started without marking anything live. Refuses a second call,
    /// because it is called once from a constructor path and a second call is a defect.
    /// </remarks>
    public void ServeFrom(DateTimeOffset nowUtc)
    {
        if (StartedUtc is not null)
        {
            throw new InvalidOperationException("This broker has already started.");
        }

        StartedUtc = nowUtc;
    }

    private static bool IsResponderCharacter(char candidate) =>
        char.IsAsciiLetterOrDigit(candidate) || candidate is '.' or '_' or ':' or '/' or '-';

    /// <summary>Throws if an adapter supplied a responder identity it may not.</summary>
    /// <param name="responderModel">The identity the adapter supplied.</param>
    /// <exception cref="ArgumentException">It is empty, malformed, or claims the <c>parley:</c> namespace.</exception>
    /// <remarks>
    /// <para>
    /// §11.3 makes refusing the reserved namespace a MUST and names this boundary as the place, because
    /// nowhere else can: every row is written by the broker, including the rows that legitimately say
    /// <c>parley:broker</c>, so no <c>CHECK</c> can tell the broker's own name from one an adapter handed
    /// it. A forged attribution would make work abandoned by an agent read as ended by a person.
    /// </para>
    /// <para>
    /// The character set is checked here as well as in the schema, so an agent cannot choose the SQL
    /// error its adapter is shown.
    /// </para>
    /// </remarks>
    private static void RequireAdapterResponder(string responderModel)
    {
        ArgumentException.ThrowIfNullOrEmpty(responderModel);

        if (responderModel.Length > MaxResponderLength || responderModel.Any(c => !IsResponderCharacter(c)))
        {
            throw new ArgumentException(
                "A responder identity is at most 64 characters of letters, digits, and the punctuation " +
                $"'.', '_', ':', '/' and '-'. See SPEC.md §11.3. Got '{responderModel}'.",
                nameof(responderModel));
        }

        if (Responder.IsReserved(responderModel))
        {
            throw new ArgumentException(
                $"The '{ReservedResponderPrefix}' responder namespace is reserved for the broker's own " +
                "attributions and an adapter may not claim it. See SPEC.md §11.3.",
                nameof(responderModel));
        }
    }

    /// <summary>Throws unless the acting participant is registered.</summary>
    /// <param name="agent">The participant the adapter claims to be.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="InvalidOperationException">No such participant is registered.</exception>
    /// <remarks>
    /// A host error rather than a refusal: the adapter was configured with a name the registry does not
    /// hold, and nothing the agent does will change that.
    /// </remarks>
    private async Task RequireRegisteredAsync(AgentName agent, CancellationToken cancellationToken)
    {
        if (!await _agents.IsRegisteredAsync(agent, cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                $"No agent named '{agent}' is registered. An adapter must be configured with a name the " +
                "registry holds.");
        }
    }

    /// <summary>Throws unless this broker has started.</summary>
    /// <param name="operation">The operation being refused, named in the message.</param>
    /// <exception cref="InvalidOperationException"><see cref="StartAsync"/> has not been called.</exception>
    /// <remarks>
    /// Thrown rather than returned as a refusal: it describes the host's own sequencing error, which no
    /// agent can act on.
    /// </remarks>
    private void RequireStarted(string operation)
    {
        if (StartedUtc is null)
        {
            throw new InvalidOperationException(
                $"The broker has not started. Call StartAsync before {operation}.");
        }
    }

    /// <summary>Sends a Request to one participant (§5.1).</summary>
    /// <param name="from">The requester.</param>
    /// <param name="to">The receiver.</param>
    /// <param name="responderModel">What produced the Request (§11.3).</param>
    /// <param name="payloadJson">
    /// The Request document: the ask (§5.1). Storage refuses one that carries none (§9.3).
    /// </param>
    /// <param name="nowUtc">The instant of the Request.</param>
    /// <param name="conversationId">
    /// The conversation the sender names, or <see langword="null"/>. It may name any open one it
    /// takes part in, and holding no Request it may name a new one (§5.0).
    /// </param>
    /// <param name="cancellationToken">Cancels the Request.</param>
    /// <returns>The exchange opened and the Request as stored, or the refusal.</returns>
    /// <exception cref="InvalidOperationException">The broker has not started, or the sender is not registered.</exception>
    /// <exception cref="ArgumentException">The responder identity or payload is unusable.</exception>
    /// <exception cref="SqliteException">The payload violates a storage constraint. Nothing is written.</exception>
    /// <remarks>
    /// <para>
    /// <b>The broker assigns the conversation</b>, inside the same transaction that admits the exchange
    /// and writes the Request, so the three cannot disagree and a refused Request writes nothing.
    /// </para>
    /// <para>
    /// The policy comes from <see cref="BrokerOptions.ExchangePolicy"/> and there is no parameter for it:
    /// a control the controlled party selects is not a control.
    /// </para>
    /// </remarks>
    public async Task<RequestOutcome> RequestAsync(
        AgentName from,
        AgentName to,
        string responderModel,
        string payloadJson,
        DateTimeOffset nowUtc,
        string? conversationId = null,
        CancellationToken cancellationToken = default)
    {
        RequireStarted("sending a request");
        RequireAdapterResponder(responderModel);
        ArgumentException.ThrowIfNullOrEmpty(payloadJson);
        RequireUnambiguousNames(payloadJson);
        RequireAValidConversation(conversationId);
        await RequireRegisteredAsync(from, cancellationToken).ConfigureAwait(false);

        using var scope = WriteScope.Begin(_connection, ambient: null);

        var assignment = await AssignAsync(from, conversationId, scope.Transaction, cancellationToken)
            .ConfigureAwait(false);

        if (assignment.Refusal is { } refused)
        {
            scope.Complete();
            return RequestOutcome.Refused(refused);
        }

        var outcome = await OpenAsync(
            from, to, responderModel, payloadJson, nowUtc, assignment.ConversationId!, requestGroup: null,
            scope.Transaction, cancellationToken).ConfigureAwait(false);

        outcome = await WithStillWaitingAsync(outcome, assignment.ConversationId!, scope.Transaction, cancellationToken)
            .ConfigureAwait(false);

        scope.Complete();
        return outcome;
    }

    /// <summary>Sends a Request to every participant registered under a role (§5.5).</summary>
    /// <param name="from">The requester.</param>
    /// <param name="role">The role, with no machine part.</param>
    /// <param name="responderModel">What produced the Request.</param>
    /// <param name="payloadJson">The Request document.</param>
    /// <param name="nowUtc">The instant of the Request.</param>
    /// <param name="conversationId">The conversation the sender names, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the Request.</param>
    /// <returns>One outcome per participant under the role, in name order; or a single refusal.</returns>
    /// <remarks>
    /// <para>
    /// <b>One ordinary exchange per participant</b>, sharing a group identifier so the requester can tell
    /// which Results belong together. Not a plural exchange: each is admitted, clarified and resulted
    /// exactly as it would have been on its own.
    /// </para>
    /// <para>
    /// <b>The conversation is assigned once</b>, before any exchange opens, so every one lands in the same
    /// conversation — including one the broker names for a sender that named none.
    /// </para>
    /// <para>
    /// A refusal for one member does not stop the others, and a member on a machine that is off is
    /// included, so the missing part of the work is flagged rather than silently absent. There is no cap on
    /// the group's size: §17 question 12 says to measure before setting one.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<RequestOutcome>> RequestRoleAsync(
        AgentName from,
        string role,
        string responderModel,
        string payloadJson,
        DateTimeOffset nowUtc,
        string? conversationId = null,
        CancellationToken cancellationToken = default)
    {
        RequireStarted("sending a request");
        RequireAdapterResponder(responderModel);
        ArgumentException.ThrowIfNullOrEmpty(role);
        ArgumentException.ThrowIfNullOrEmpty(payloadJson);
        RequireUnambiguousNames(payloadJson);
        RequireAValidConversation(conversationId);
        await RequireRegisteredAsync(from, cancellationToken).ConfigureAwait(false);

        var members = (await _agents.ListRoleAsync(role, cancellationToken).ConfigureAwait(false))
            .Where(a => a != from)
            .ToArray();

        if (members.Length == 0)
        {
            // A refusal rather than an empty group: "asked nobody, all done" reads as success.
            return [RequestOutcome.Refused(OpenOutcome.Refused(RequestRejection.NoSuchRole))];
        }

        ConversationAssignment assignment;

        using (var scope = WriteScope.Begin(_connection, ambient: null))
        {
            assignment = await AssignAsync(from, conversationId, scope.Transaction, cancellationToken)
                .ConfigureAwait(false);

            scope.Complete();
        }

        if (assignment.Refusal is { } refused)
        {
            return [RequestOutcome.Refused(refused)];
        }

        // Opaque and generated here, so a requester cannot bind together exchanges that were never one Request.
        var group = Guid.NewGuid().ToString("n")[..16];
        var outcomes = new List<RequestOutcome>(members.Length);

        foreach (var member in members)
        {
            using var scope = WriteScope.Begin(_connection, ambient: null);

            var outcome = await OpenAsync(
                from, member, responderModel, payloadJson, nowUtc, assignment.ConversationId!, group,
                scope.Transaction, cancellationToken).ConfigureAwait(false);

            // The person is usually asked by role, human-user, so this is the way most Requests to them come.
            outcomes.Add(await WithStillWaitingAsync(outcome, assignment.ConversationId!, scope.Transaction, cancellationToken)
                .ConfigureAwait(false));

            scope.Complete();
        }

        return outcomes;
    }

    private async Task<ConversationAssignment> AssignAsync(
        AgentName from, string? conversationId, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        var adapter = await _agents.AdapterOfAsync(from, transaction, cancellationToken).ConfigureAwait(false);

        return await _exchanges.AssignConversationAsync(
            from,
            conversationId,
            senderIsPerson: string.Equals(adapter, PersonSeat.Adapter, StringComparison.Ordinal),
            transaction,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<RequestOutcome> OpenAsync(
        AgentName from,
        AgentName to,
        string responderModel,
        string payloadJson,
        DateTimeOffset nowUtc,
        string conversationId,
        string? requestGroup,
        SqliteTransaction transaction,
        CancellationToken cancellationToken,
        bool voidsPoll = true)
    {
        var admission = await _exchanges.TryOpenAsync(
            from, to, nowUtc, MessageIdentity.ComputeRequest(from, to, payloadJson), conversationId,
            _options.ExchangePolicy, requestGroup, transaction, cancellationToken, voidsPoll).ConfigureAwait(false);

        if (!admission.Succeeded)
        {
            return RequestOutcome.Refused(admission);
        }

        // A Request cannot be suppressed as a duplicate here: its identity includes the exchange just
        // created. A repeated Request is refused a step earlier, by distinctness.
        var appended = await _messages.AppendAsync(
            admission.Exchange!.Id, MessageType.Request, from, to, responderModel, payloadJson, nowUtc,
            transaction, cancellationToken).ConfigureAwait(false);

        return RequestOutcome.Opened(admission, appended.Message, requestGroup);
    }

    /// <summary>Asks for or supplies something within an open exchange (§5.2).</summary>
    /// <param name="exchangeId">The exchange.</param>
    /// <param name="from">The participant speaking. Must hold the turn.</param>
    /// <param name="responderModel">What produced it (§11.3).</param>
    /// <param name="payloadJson">The clarification document.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="cancellationToken">Cancels the clarification.</param>
    /// <param name="settles">Exchanges the person's Request settled, on a reply to one (SPEC.md §5.6); empty otherwise.</param>
    /// <param name="acceptReply">
    /// Whether this is the requester's closing note on its own Request to the person, after their reply: it closes the
    /// exchange as <see cref="ExchangeOutcome.Accepted"/> and hands nothing back (SPEC.md §5.6).
    /// </param>
    /// <param name="withdraw">
    /// Whether the requester takes back its own Request to the person while it waits on them, with the words saying why: it
    /// closes the exchange as <see cref="ExchangeOutcome.Withdrawn"/> (SPEC.md §5.6). Not with <paramref name="acceptReply"/>.
    /// </param>
    /// <returns>The message as stored, or why the exchange refused it.</returns>
    /// <exception cref="ArgumentException">
    /// The reason for a withdrawal is missing, or is not one line within <see cref="WithdrawalReason.Longest"/>.
    /// </exception>
    /// <remarks>
    /// <para>
    /// One operation for both directions, because which it is depends only on who is speaking. A
    /// clarification from the receiver counts against any cap set; the requester's reply does not.
    /// </para>
    /// <para>
    /// <b>A closing note is a Clarify that closes, and so is the reason for a withdrawal.</b> The words are stored as the
    /// requester's Clarify and the exchange closes in the same write, at their instant, so storage can check the one
    /// against the other. The broker never reads what the words mean (§13). Anywhere it may not close, it is refused whole and
    /// nothing is stored.
    /// </para>
    /// </remarks>
    public Task<SayOutcome> ClarifyAsync(
        long exchangeId,
        AgentName from,
        string responderModel,
        string payloadJson,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default,
        IReadOnlyList<long>? settles = null,
        bool acceptReply = false,
        bool withdraw = false)
    {
        if (acceptReply && withdraw)
        {
            // An exchange allows one or the other, by whose move it is, so which was meant is the agent's to say.
            return Task.FromResult(SayOutcome.RefusedToAccept(AcceptProblem.Both));
        }

        if (!acceptReply && !withdraw)
        {
            return SayAsync(
                exchangeId, from, MessageType.Clarify, responderModel, payloadJson, nowUtc,
                (exchange, speaker) => exchange.Clarify(speaker, nowUtc),
                settles ?? [], cancellationToken);
        }

        // Held here for every caller, as a to-do's line is: the person reads the reason where they read the request. The size and
        // the names come first, so a payload past the message limit or with two texts is refused before a reason is read from it.
        if (withdraw)
        {
            ArgumentException.ThrowIfNullOrEmpty(payloadJson);
            RequireUnambiguousNames(payloadJson);

            if (!WithdrawalReason.IsValidPayload(payloadJson, out var problem))
            {
                throw new ArgumentException($"{problem} Nothing was sent. See SPEC.md §5.6.", nameof(payloadJson));
            }
        }

        // settles given with either is refused only after the ending's own rules: settles belongs to a reply on the person's
        // Request, so a note on one of those is told it is not the agent's request, not to drop settles and send it again.
        return SayAsync(
            exchangeId, from, MessageType.Clarify, responderModel, payloadJson, nowUtc,
            withdraw
                ? (exchange, speaker) => exchange.Withdraw(speaker, nowUtc)
                : (exchange, speaker) => exchange.Accept(speaker, nowUtc),
            settles ?? [], cancellationToken,
            ending: withdraw ? ExchangeOutcome.Withdrawn : ExchangeOutcome.Accepted);
    }

    /// <summary>Sends the Result of a Request, closing its exchange (§5.3).</summary>
    /// <param name="exchangeId">The exchange.</param>
    /// <param name="from">The receiver, holding the turn.</param>
    /// <param name="responderModel">What produced it (§11.3).</param>
    /// <param name="payloadJson">The Result document: one outcome for the ask as a whole.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="cancellationToken">Cancels the Result.</param>
    /// <param name="settles">Exchanges the person's Request settled, on a reply to one (SPEC.md §5.6); empty otherwise.</param>
    /// <param name="todos">Things the person must do, one line each (SPEC.md §5.3); null or empty for none.</param>
    /// <param name="todosInOrder">
    /// Whether each to-do waits for the one before it: the first is opened, and the rest are held under it (SPEC.md §5.3).
    /// </param>
    /// <returns>The Result as stored, or why the exchange refused it.</returns>
    /// <exception cref="ArgumentException">
    /// The payload has no readable outcomes, or the to-dos break a bound, or fewer than two of them are said to come in order,
    /// or the person is the one handing them over.
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>The rolled-up outcome is derived here, not supplied.</b> A sender reporting every item blocked
    /// under an exchange recorded complete would make §15 describe a deployment that does not exist.
    /// </para>
    /// <para>
    /// A Request is answered whole: the Result carries one outcome for the ask, recorded under
    /// <see cref="PayloadShape.WholeRequest"/> (SPEC.md §5.1, §5.3).
    /// </para>
    /// <para>
    /// <b>What the person must do is not left in the words.</b> A Result closes its exchange, so a task written only in its
    /// text was filed as finished while the person still had it (owner, 2026-12-01). Each to-do opens its own exchange from
    /// this agent to the person, in this exchange's conversation and this transaction (<see cref="ResultTodos"/>).
    /// </para>
    /// </remarks>
    public async Task<SayOutcome> ResultAsync(
        long exchangeId,
        AgentName from,
        string responderModel,
        string payloadJson,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default,
        IReadOnlyList<long>? settles = null,
        IReadOnlyList<string>? todos = null,
        bool todosInOrder = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(payloadJson);
        RequireUnambiguousNames(payloadJson);

        if (!ResultTodos.TryRead(todos, out var lines, out var todoProblem, todosInOrder))
        {
            throw new ArgumentException($"{todoProblem} Nothing was sent. See SPEC.md §5.3.", nameof(todos));
        }

        if (todosInOrder && lines.Count < 2)
        {
            throw new ArgumentException($"{ResultTodos.OrderNeedsTwo} Nothing was sent. See SPEC.md §5.3.", nameof(todosInOrder));
        }

        if (lines.Count > 0 && PersonSeat.Is(from))
        {
            // Nobody hands themselves work, and a to-do from the person would be the person waiting on the person.
            throw new ArgumentException(
                "Only an agent's Result hands the person things to do; the person's own carries none.", nameof(todos));
        }

        if (!PayloadShape.TryReadOutcomes(payloadJson, out var outcomes))
        {
            throw new ArgumentException(
                "A Result carries an 'outcomes' array, and every entry names an item id and one of done, " +
                "answered, acknowledged or blocked. See SPEC.md §5.3.",
                nameof(payloadJson));
        }

        if (outcomes.Any(o => o.Id.Length > MessageLimits.LongestItemId || o.Id.Any(char.IsControl)))
        {
            throw new ArgumentException(
                $"An item id is at most {MessageLimits.LongestItemId} characters and holds no control character. See SPEC.md §5.3.",
                nameof(payloadJson));
        }

        var rollup = OutcomeTokens.RollUp([.. outcomes.Select(o => o.Outcome)]);

        return await SayAsync(
            exchangeId, from, MessageType.Result, responderModel, payloadJson, nowUtc,
            (exchange, speaker) => exchange.Close(speaker, nowUtc, rollup),
            settles ?? [],
            cancellationToken,
            lines,
            marksDone: outcomes.All(o => o.Outcome == Outcome.Done),
            todosInOrder: todosInOrder).ConfigureAwait(false);
    }

    /// <summary>Refuses a payload the store and the broker could read two ways (SPEC.md §13).</summary>
    /// <param name="payloadJson">The payload.</param>
    /// <exception cref="ArgumentException">The payload repeats a member name, holds a NUL, or has text that cannot be decoded.</exception>
    private static void RequireUnambiguousNames(string payloadJson)
    {
        // The size in UTF-16 units, which is what every surface counts and the owner chose as 'a character' (2026-11-19). The
        // schema holds a looser bound, in code points, as a second wall: SQLite cannot count UTF-16 units in a CHECK.
        if (payloadJson.Length > MessageLimits.MaxPayloadCharacters)
        {
            throw new ArgumentException(
                $"A message is at most {MessageLimits.MaxPayloadCharacters:N0} characters (UTF-16 units, as a JavaScript or .NET " +
                "string counts them); this one is longer, so it is refused whole. Send what the other side needs, or place a file. " +
                "See SPEC.md §9.3.",
                nameof(payloadJson));
        }

        if (PayloadShape.HasAmbiguousName(payloadJson))
        {
            throw new ArgumentException(PayloadShape.AmbiguousNameRefusal, nameof(payloadJson));
        }
    }

    /// <summary>Refuses a conversation identifier the grammar does not allow, before the store is asked (SPEC.md §9.3).</summary>
    /// <param name="conversationId">The identifier an agent named, or null or empty for none.</param>
    /// <exception cref="ArgumentException">The identifier is not one a conversation may have.</exception>
    private static void RequireAValidConversation(string? conversationId)
    {
        if (!string.IsNullOrEmpty(conversationId) && !ConversationId.IsValid(conversationId))
        {
            throw new ArgumentException(
                $"A conversation is named with 1 to {ConversationId.Longest} letters, digits, dots, underscores or hyphens, " +
                "with no two dots together. Name it so, or leave it out and Parley names it.",
                nameof(conversationId));
        }
    }

    /// <summary>Applies a transition and writes the message announcing it, as one act.</summary>
    /// <param name="exchangeId">The exchange.</param>
    /// <param name="from">The participant speaking.</param>
    /// <param name="type">The message kind.</param>
    /// <param name="responderModel">What produced it.</param>
    /// <param name="payloadJson">The document.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="transition">The domain transition to attempt.</param>
    /// <param name="settles">Exchanges the person's Request settled (SPEC.md §5.6).</param>
    /// <param name="cancellationToken">Cancels the move.</param>
    /// <param name="todos">What a Result hands the person to do, already checked (SPEC.md §5.3); null for none.</param>
    /// <param name="marksDone">Whether this is a Result whose every outcome is <c>done</c>, which on a to-do marks it done.</param>
    /// <param name="ending">
    /// <see cref="ExchangeOutcome.Accepted"/> for a closing note, <see cref="ExchangeOutcome.Withdrawn"/> for a withdrawal's
    /// reason (SPEC.md §5.6); null for a message that is neither.
    /// </param>
    /// <param name="todosInOrder">Whether each of <paramref name="todos"/> waits for the one before it (SPEC.md §5.3).</param>
    /// <returns>The message as stored, or why the move was refused.</returns>
    /// <remarks>
    /// <para>
    /// The read is inside the transaction, so the decision and the write see the same row. The recipient
    /// is derived rather than passed, so a message cannot be addressed to somebody outside the exchange,
    /// and the conversation is the exchange's own (§5.0).
    /// </para>
    /// <para>
    /// A duplicate inside the deduplication window is a transport retry of a move already applied, so it
    /// is reported as sent and the transition is not applied twice.
    /// </para>
    /// <para>
    /// <b>What the reply settles is applied after the message is written, inside the same transaction.</b> A retry is
    /// recognised at the write, before anything is settled, so it is reported as sent rather than refused for naming
    /// questions its first copy already closed. And a name that cannot be settled refuses the whole reply by leaving the
    /// transaction uncommitted: the message, the transition and every settle go together or not at all.
    /// </para>
    /// </remarks>
    private async Task<SayOutcome> SayAsync(
        long exchangeId,
        AgentName from,
        MessageType type,
        string responderModel,
        string payloadJson,
        DateTimeOffset nowUtc,
        Func<Exchange, AgentName, TransitionResult> transition,
        IReadOnlyList<long> settles,
        CancellationToken cancellationToken,
        IReadOnlyList<string>? todos = null,
        bool marksDone = false,
        ExchangeOutcome? ending = null,
        bool todosInOrder = false)
    {
        RequireStarted(type == MessageType.Result ? "sending a result" : "clarifying");
        RequireAdapterResponder(responderModel);
        ArgumentException.ThrowIfNullOrEmpty(payloadJson);
        RequireUnambiguousNames(payloadJson);

        using var scope = WriteScope.Begin(_connection, ambient: null);

        var exchange = await _exchanges.GetAsync(exchangeId, scope.Transaction, cancellationToken)
            .ConfigureAwait(false);

        if (exchange is null)
        {
            // "Not open" rather than "no such exchange", so identifiers cannot be probed for.
            return SayOutcome.Refused(TransitionError.ExchangeNotOpen);
        }

        var moved = transition(exchange, from);

        if (!moved.Succeeded)
        {
            var why = ending == ExchangeOutcome.Withdrawn ? exchange.WhyNotWithdrawn(from) : exchange.WhyNotTheirsToEnd(from);

            return moved.Error == TransitionError.CannotAccept && why is { } problem
                ? SayOutcome.RefusedToAccept(problem)
                : SayOutcome.Refused(moved.Error);
        }

        if (ending is not null && settles.Count > 0)
        {
            // Neither ending settles anything: settles works only on a reply to a request the person sent. Nothing is
            // written, and the scope is left uncompleted.
            return SayOutcome.RefusedToAccept(AcceptProblem.WithSettles);
        }

        // After the transition, so only the exchange's own receiver learns it was Parley's question: anybody else is told
        // NotAParticipant, as everywhere (lens 2, round 2). Nothing is written yet, and the scope is left uncompleted.
        if (todos is { Count: > 0 } && Facilitation.Is(exchange.Requester))
        {
            // Parley's ownership question is answered and done with; a to-do on it would keep that conversation waiting on
            // the person for a step that belongs in the conversation of the work.
            throw new ArgumentException(
                "A Result to Parley's own question hands the person nothing. Send what the person must do as a " +
                "parley_request to them, in the conversation of the work. Nothing was sent. See SPEC.md §5.3.",
                nameof(todos));
        }

        var to = from == exchange.Requester ? exchange.Receiver : exchange.Requester;

        var appended = await _messages.AppendAsync(
            exchangeId, type, from, to, responderModel, payloadJson, nowUtc, scope.Transaction,
            cancellationToken).ConfigureAwait(false);

        if (!appended.Stored)
        {
            return SayOutcome.Said(appended.Message, stored: false);
        }

        // Taken before the exchange is saved closed, which storage refuses while it holds a step (SPEC.md §5.3).
        var held = exchange.State == ExchangeState.Closed
            ? await _heldSteps.TakeAsync(exchange.Id, scope.Transaction, cancellationToken).ConfigureAwait(false)
            : [];

        if (!await _exchanges.SaveAsync(exchange, scope.Transaction, cancellationToken).ConfigureAwait(false))
        {
            // Unreachable: the read happened inside this transaction, which holds the write lock.
            throw new InvalidOperationException(
                $"Exchange {exchangeId} changed under a write lock held for this operation. This indicates " +
                "the connection is not honouring IMMEDIATE transactions.");
        }

        var said = SayOutcome.Said(appended.Message, appended.Stored);

        if (ending is { } ended)
        {
            said = said.Ending(ended);
        }

        if (settles.Count > 0)
        {
            var settled = await SettleAsync(exchange, from, settles, nowUtc, scope.Transaction, cancellationToken)
                .ConfigureAwait(false);

            if (settled.Problems.Count > 0)
            {
                // Not completed, so the message and the transition go with it: the whole reply is refused (§5.6).
                return SayOutcome.RefusedToSettle(settled.Problems);
            }

            said = SayOutcome.Said(appended.Message, settled.Settled, settled.HandedBack).WithSteps(settled.Steps);

            if (settled.Steps.Count > 0)
            {
                // As one list on the reply that ended them all. Which exchange each stood under is in the reply alone.
                await _heldSteps.NoteAsync(
                    appended.Message.Id,
                    NotHandedOver(exchange.Id, [.. settled.Steps.SelectMany(step => step.NotHandedOver)]),
                    scope.Transaction,
                    cancellationToken).ConfigureAwait(false);
            }
        }

        if (todos is { Count: > 0 })
        {
            var (opened, waiting) = await OpenTodosAsync(
                exchange, from, responderModel, todos, todosInOrder, nowUtc, scope.Transaction, cancellationToken).ConfigureAwait(false);

            said = said.WithTodos(opened, waiting);
        }

        // Before the vote below, so a poll sees the next step waiting on the person and takes no yes from them.
        if (held.Count > 0)
        {
            var after = await GoOnAsync(exchange, held, nowUtc, scope.Transaction, cancellationToken).ConfigureAwait(false);

            said = said.WithSteps([after]);

            // The agent that ordered the steps is told beside this message; when it ended the exchange itself, in the reply. That
            // reply can be lost with the connection and the act cannot be repeated, so the note is kept then too, for read_exchange.
            await _heldSteps.NoteAsync(appended.Message.Id, after, scope.Transaction, cancellationToken).ConfigureAwait(false);
        }

        if (marksDone)
        {
            await _conversations.AgreeOnTheLastTodoAsync(exchange.Id, from, nowUtc, scope.Transaction, cancellationToken)
                .ConfigureAwait(false);
        }
        else if (ending == ExchangeOutcome.Accepted)
        {
            // A to-do its agent closed with a closing note after the person's reply is their yes when it was the last thing
            // they owed or were owed there, as Mark done is (owner, exchange #383). The receiver is the person: only a
            // Request to them is accepted. Anything not a to-do finds no conversation and votes nothing. A withdrawal is
            // left out: the person said nothing on it, so it is no yes of theirs (SPEC.md §5.0).
            await _conversations.AgreeOnTheLastTodoAsync(
                exchange.Id, exchange.Receiver, nowUtc, scope.Transaction, cancellationToken).ConfigureAwait(false);
        }

        // The last answer a roadmap check waited on sends its merge, in this transaction, so the merge needs no console open
        // and never costs this Result (SPEC.md §5.7).
        if (type == MessageType.Result)
        {
            said = said.WithMerges(await new CheckMerger(_connection, _options)
                .MergeAfterAsync(exchange.Id, nowUtc, scope.Transaction, cancellationToken).ConfigureAwait(false));
        }

        scope.Complete();
        return said.WithinOneReply();
    }

    /// <summary>Opens what a Result handed the person to do, inside the Result's own transaction (SPEC.md §5.3).</summary>
    /// <param name="closed">The exchange the Result closed.</param>
    /// <param name="from">The agent that sent it.</param>
    /// <param name="responderModel">What produced it.</param>
    /// <param name="lines">The lines, already checked.</param>
    /// <param name="inOrder">Whether each waits for the one before it, so that only the first is opened and the rest are held.</param>
    /// <param name="nowUtc">The Result's instant.</param>
    /// <param name="transaction">The Result's transaction.</param>
    /// <param name="cancellationToken">Cancels the writes.</param>
    /// <returns>
    /// One entry for each line, each opened, already open, or named as not opened with why; and, when at least one was
    /// opened, the agent's other Requests still waiting on the person there (SPEC.md §5.6).
    /// </returns>
    /// <exception cref="InvalidOperationException">The project has no person seat, which the broker creates in every project.</exception>
    /// <remarks>
    /// <para>
    /// <b>In the conversation of the exchange the Result closed</b>, not one assigned from what the agent holds: the to-dos
    /// are part of this Result, as its words are, and the agent may hold nothing once it has sent it.
    /// </para>
    /// <para>
    /// <b>A line already open between the two is named, not refused.</b> Distinctness (§7.1) would refuse a second copy,
    /// and refusing the Result for it would make an agent that repeats a reminder lose its answer.
    /// </para>
    /// <para>
    /// <b>A to-do that cannot be opened never costs the Result</b> (owner, 2026-12-01, after lens 1): an agent retired while
    /// its session still runs, or a deployment's cap on open exchanges between two (§7.1), refuses the line, not the answer.
    /// The Result is kept and the line comes back named with a plain word saying why, as <c>already_open</c> does. Losing
    /// the agent's answer is worse than losing a to-do, and a retry could never help a retired sender.
    /// </para>
    /// </remarks>
    private async Task<(IReadOnlyList<TodoOpened> Todos, StillWaiting Waiting)> OpenTodosAsync(
        Exchange closed,
        AgentName from,
        string responderModel,
        IReadOnlyList<string> lines,
        bool inOrder,
        DateTimeOffset nowUtc,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        var person = await _agents.PersonAsync(transaction, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("This project has no person seat, so nothing can be handed to the person.");

        var conversation = (await _messages.GetRequestAsync(closed.Id, transaction, cancellationToken).ConfigureAwait(false))
            ?.ConversationId
            ?? throw new InvalidOperationException($"Exchange {closed.Id} has no Request, so its conversation is unknown.");

        var group = ResultTodos.GroupFor(closed.Id);
        var opened = new List<TodoOpened>(lines.Count);

        foreach (var line in inOrder ? lines.Take(1) : lines)
        {
            opened.Add(await OpenTodoAsync(
                from, person, responderModel, line, nowUtc, conversation, group, voidsPoll: true, transaction, cancellationToken)
                .ConfigureAwait(false));
        }

        if (inOrder)
        {
            opened.AddRange(await HoldBehindAsync(opened[0], [.. lines.Skip(1)], closed.Id, transaction, cancellationToken)
                .ConfigureAwait(false));
        }

        // Nothing new waits on the person when no line was opened, so there is nothing to set beside the rest.
        var waiting = opened.Any(todo => todo is { AlreadyOpen: false, NotOpened: null, Held: false })
            ? await StillWaitingAsync(
                from, person, conversation, [.. opened.Select(todo => todo.ExchangeId)], transaction, cancellationToken)
                .ConfigureAwait(false)
            : StillWaiting.None;

        return (opened, waiting);
    }

    /// <summary>Opens one to-do, or names the identical Request already open, or says why it cannot be opened (SPEC.md §5.3).</summary>
    /// <param name="from">The agent whose to-do it is.</param>
    /// <param name="person">The person.</param>
    /// <param name="responderModel">What wrote the line.</param>
    /// <param name="line">The line.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="conversationId">The conversation it goes to.</param>
    /// <param name="group">The group that marks it a to-do and names the Result it came from.</param>
    /// <param name="voidsPoll">Whether it discards a poll in progress: false for a step that was held.</param>
    /// <param name="transaction">The write it belongs to.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>What became of it.</returns>
    private async Task<TodoOpened> OpenTodoAsync(
        AgentName from,
        AgentName person,
        string responderModel,
        string line,
        DateTimeOffset nowUtc,
        string conversationId,
        string group,
        bool voidsPoll,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        var ask = new System.Text.Json.Nodes.JsonObject { ["ask"] = line }.ToJsonString();
        var outcome = await OpenAsync(
            from, person, responderModel, ask, nowUtc, conversationId, group, transaction, cancellationToken, voidsPoll)
            .ConfigureAwait(false);

        return outcome switch
        {
            { Exchange: { } exchange } => new TodoOpened(exchange.Id, line, AlreadyOpen: false),
            { Rejection: RequestRejection.Duplicate, Admission.Outstanding: [var existing] } =>
                new TodoOpened(existing.Id, line, AlreadyOpen: true),
            _ => new TodoOpened(0, line, AlreadyOpen: false, NotOpened(outcome.Rejection))
        };
    }

    /// <summary>Holds the steps that come after a to-do a Result has just handed over (SPEC.md §5.3).</summary>
    /// <param name="first">What became of the first.</param>
    /// <param name="lines">The steps after it, in order.</param>
    /// <param name="resultExchange">The exchange the Result closed.</param>
    /// <param name="transaction">The Result's transaction.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>One entry for each step: held under the first, or not handed over and why.</returns>
    /// <remarks>Behind a first step that could not be opened nothing is held: nothing would ever hand it over.</remarks>
    private async Task<IReadOnlyList<TodoOpened>> HoldBehindAsync(
        TodoOpened first,
        IReadOnlyList<string> lines,
        long resultExchange,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        if (first.NotOpened is { } why)
        {
            return [.. lines.Select(line => new TodoOpened(0, line, AlreadyOpen: false, why))];
        }

        var over = (await _heldSteps.HoldAsync(
                first.ExchangeId,
                [.. lines.Select(line => new HeldStep(line, resultExchange))],
                transaction,
                cancellationToken).ConfigureAwait(false))
            .Select(step => step.Line)
            .ToHashSet(StringComparer.Ordinal);

        return
        [
            .. lines.Select(line => over.Contains(line)
                ? new TodoOpened(0, line, AlreadyOpen: false, ResultTodos.TooManyHeld)
                : new TodoOpened(first.ExchangeId, line, AlreadyOpen: false, Held: true))
        ];
    }

    /// <summary>
    /// Opens the next of the steps an exchange held, when it ended with the step before done, or hands none over (SPEC.md §5.3).
    /// </summary>
    /// <param name="ended">The exchange, closed and saved in this transaction.</param>
    /// <param name="held">The steps taken from it, in order; at least one.</param>
    /// <param name="nowUtc">The instant it ended.</param>
    /// <param name="transaction">The write that ended it.</param>
    /// <param name="cancellationToken">Cancels the writes.</param>
    /// <returns>What became of them.</returns>
    /// <remarks>
    /// <para>
    /// <b>Two endings mean the step is done:</b> the person's Result that says so, and the agent's closing note after their
    /// reply. After any other, the steps behind it may make no sense any more, and only the agent can tell.
    /// </para>
    /// <para>
    /// A next step the person is already asked for is not asked for twice: the steps after it wait behind that Request. One
    /// that cannot be opened never undoes the ending: Mark done counts, and the agent is told what was not handed over.
    /// </para>
    /// </remarks>
    private async Task<StepsAfter> GoOnAsync(
        Exchange ended,
        IReadOnlyList<HeldStep> held,
        DateTimeOffset nowUtc,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        if (ended.Outcome is not (ExchangeOutcome.Complete or ExchangeOutcome.Accepted))
        {
            return NotHandedOver(ended.Id, [.. held.Select(step => step.Line)]);
        }

        var request = await _messages.GetRequestAsync(ended.Id, transaction, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Exchange {ended.Id} has no Request, so its conversation is unknown.");

        // Its own agent wrote the step beside the Request it followed, so what wrote the one wrote the other.
        var next = await OpenTodoAsync(
            ended.Requester, ended.Receiver, request.ResponderModel, held[0].Line, nowUtc, request.ConversationId,
            ResultTodos.GroupFor(held[0].ResultExchange), voidsPoll: false, transaction, cancellationToken).ConfigureAwait(false);

        if (next.NotOpened is not null)
        {
            return NotHandedOver(ended.Id, [.. held.Select(step => step.Line)]);
        }

        var over = await _heldSteps.HoldAsync(next.ExchangeId, [.. held.Skip(1)], transaction, cancellationToken)
            .ConfigureAwait(false);

        return new StepsAfter(ended.Id, next.ExchangeId, next.Line, [.. over.Select(step => step.Line)]);
    }

    private static StepsAfter NotHandedOver(long exchange, IReadOnlyList<string> lines) => new(exchange, null, null, lines);

    /// <summary>An agent's own Requests that wait on the person in one conversation (SPEC.md §5.6).</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="person">The person.</param>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="except">Exchanges to leave out: the ones the agent is being told about anyway.</param>
    /// <param name="transaction">The transaction to read within, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The oldest <see cref="Settling.MostListed"/>, each cut, and how many more there are.</returns>
    /// <remarks>
    /// Nothing for the person, who has no Request to themselves, nor for Parley, whose questions are not an agent's to
    /// take back. The broker never judges whether one still matters: the words are the agent's own, handed back to it.
    /// </remarks>
    private async Task<StillWaiting> StillWaitingAsync(
        AgentName agent,
        AgentName person,
        string conversationId,
        IReadOnlyCollection<long> except,
        SqliteTransaction? transaction,
        CancellationToken cancellationToken)
    {
        if (PersonSeat.Is(agent) || Facilitation.Is(agent))
        {
            return StillWaiting.None;
        }

        var (requests, total) = await _exchanges.GetOwnWaitingAsync(
            agent, person, conversationId, Settling.MostListed, except, transaction, cancellationToken).ConfigureAwait(false);

        return new StillWaiting([.. requests.Select(CutShort)], total - requests.Count);
    }

    private static SettleableQuestion CutShort(SettleableQuestion question) =>
        question with
        {
            Asked = Settling.Cut(question.Asked),
            HeldSteps = question.HeldSteps.Count == 0 ? question.HeldSteps : [.. question.HeldSteps.Select(Settling.Cut)]
        };

    /// <summary>Adds to a Request that went to the person what else its sender has waiting on them (SPEC.md §5.6).</summary>
    /// <param name="outcome">What became of the Request.</param>
    /// <param name="conversationId">The conversation it went to.</param>
    /// <param name="transaction">The transaction that opened it.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The outcome, unchanged when the Request was refused or went to an agent.</returns>
    private async Task<RequestOutcome> WithStillWaitingAsync(
        RequestOutcome outcome, string conversationId, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        if (outcome.Exchange is not { } opened || !PersonSeat.Is(opened.Receiver))
        {
            return outcome;
        }

        return outcome.With(await StillWaitingAsync(
            opened.Requester, opened.Receiver, conversationId, [opened.Id], transaction, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Why a to-do could not be opened, in the plain word the agent is told (SPEC.md §5.3).</summary>
    /// <param name="rejection">What admission said.</param>
    /// <returns>The word.</returns>
    /// <remarks>Words rather than the store's names, as <c>already_open</c> is: the agent reads them, never a parser.</remarks>
    private static string NotOpened(RequestRejection rejection) => rejection switch
    {
        RequestRejection.Saturated => "too_many_open",
        RequestRejection.SenderRetired => "you_are_retired",
        RequestRejection.ConversationClosed => "conversation_closed",
        _ => "refused",
    };

    /// <summary>Settles what a reply on the person's Request names (SPEC.md §5.6), or says why it cannot.</summary>
    /// <param name="reply">The exchange the reply is on, as it stood before the reply moved it.</param>
    /// <param name="from">The agent replying.</param>
    /// <param name="settles">What it named.</param>
    /// <param name="nowUtc">The reply's instant, which every settle carries so a surface can show them beside it.</param>
    /// <param name="transaction">The reply's own transaction.</param>
    /// <param name="cancellationToken">Cancels the reads and writes.</param>
    /// <returns>
    /// What was settled and handed back, with the steps held under what was settled, which end with it; or every problem
    /// found, and then nothing is kept.
    /// </returns>
    /// <remarks>
    /// <para>
    /// <b>Every name is checked before any is refused</b>, so the refusal lists them all and the agent can send again
    /// without them in one move rather than discovering them one at a time.
    /// </para>
    /// <para>
    /// The order of the checks is the order of the problems' meaning: an exchange that does not exist has no conversation
    /// to compare, and one in another conversation is reported as that whether or not it is open. Storage checks the
    /// conversation, the pairing and the person again when the outcome is written.
    /// </para>
    /// </remarks>
    private async Task<(IReadOnlyList<long> Settled, IReadOnlyList<long> HandedBack,
        IReadOnlyList<(long Exchange, SettleProblem Problem)> Problems, IReadOnlyList<StepsAfter> Steps)> SettleAsync(
        Exchange reply,
        AgentName from,
        IReadOnlyList<long> settles,
        DateTimeOffset nowUtc,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        var named = settles.Distinct().ToList();

        if (named.Count > Settling.MostNamed)
        {
            throw new ArgumentException(
                $"A reply may settle at most {Settling.MostNamed} exchanges; this one named {named.Count}.",
                nameof(settles));
        }

        var person = reply.Requester;
        var problems = new List<(long Exchange, SettleProblem Problem)>();

        // Only a reply on a Request the person opened with this agent can settle anything.
        if (!PersonSeat.Is(person) || reply.Receiver != from)
        {
            return ([], [], [.. named.Select(id => (id, SettleProblem.NotFromThePerson))], []);
        }

        var conversation = (await _messages.GetRequestAsync(reply.Id, transaction, cancellationToken)
            .ConfigureAwait(false))?.ConversationId;

        var settled = new List<long>();
        var handedBack = new List<long>();
        var steps = new List<StepsAfter>();

        foreach (var id in named)
        {
            // The reply's own exchange: the person did not owe the move on it when the agent replied.
            if (id == reply.Id)
            {
                problems.Add((id, SettleProblem.NotTheirMove));
                continue;
            }

            var target = await _exchanges.GetAsync(id, transaction, cancellationToken).ConfigureAwait(false);
            var targetConversation = target is null
                ? null
                : (await _messages.GetRequestAsync(id, transaction, cancellationToken).ConfigureAwait(false))
                    ?.ConversationId;

            if (target is null)
            {
                problems.Add((id, SettleProblem.NotOpen));
            }
            else if (!string.Equals(targetConversation, conversation, StringComparison.Ordinal))
            {
                problems.Add((id, SettleProblem.OtherConversation));
            }
            else if (target.State != ExchangeState.Open)
            {
                problems.Add((id, SettleProblem.NotOpen));
            }
            else if (!target.Involves(from) || !target.Involves(person))
            {
                problems.Add((id, SettleProblem.NotBetweenYou));
            }
            else if (target.OwedBy != person)
            {
                problems.Add((id, SettleProblem.NotTheirMove));
            }
            else
            {
                var moved = target.Requester == from ? target.Settle(from, reply.Id, nowUtc) : target.TurnBack(from);

                if (!moved.Succeeded)
                {
                    // Unreachable after the checks above, which are the transitions' own conditions.
                    problems.Add((id, SettleProblem.NotTheirMove));
                    continue;
                }

                if (target.State == ExchangeState.Closed
                    && await _heldSteps.TakeAsync(id, transaction, cancellationToken).ConfigureAwait(false) is { Count: > 0 } held)
                {
                    steps.Add(NotHandedOver(id, [.. held.Select(step => step.Line)]));
                }

                if (!await _exchanges.SaveAsync(target, transaction, cancellationToken).ConfigureAwait(false))
                {
                    throw new InvalidOperationException(
                        $"Exchange {id} changed under a write lock held for this operation.");
                }

                (target.Requester == from ? settled : handedBack).Add(id);
            }
        }

        return problems.Count > 0 ? ([], [], problems, []) : (settled, handedBack, [], steps);
    }

    /// <summary>Lists the participants this one may address (§10.1's <c>agents()</c>).</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Every registered participant a person has not retired.</returns>
    /// <remarks>
    /// A projection rather than the stored record: the workspace, session handle and adapter configuration
    /// may not cross to another participant.
    /// </remarks>
    public async Task<IReadOnlyList<AgentSummary>> ListAgentsAsync(CancellationToken cancellationToken = default)
    {
        RequireStarted("listing agents");
        return await _agents.ListRoutableAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads one exchange of the project, by number, as a record of the past (§10.1).</summary>
    /// <param name="reader">The attached caller.</param>
    /// <param name="exchangeId">The exchange.</param>
    /// <param name="after">Only messages after this identity; zero for the start.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The exchange as a record, that there is none, or that the caller must wait.</returns>
    /// <exception cref="ArgumentException">The caller is the person seat or Parley, neither of which is an agent.</exception>
    /// <remarks>
    /// <para>
    /// <b>This changes nothing a participant can observe.</b> It marks nothing delivered, appends nothing, moves no exchange,
    /// makes the reader no participant and gives nobody a turn. The one write is the record the person sees, made by
    /// <see cref="HistoryRepository"/> in the transaction of the read. A store is one project, so a number that belongs to
    /// another project is a number that names nothing here.
    /// </para>
    /// <para>
    /// Each message comes in its own history envelope (§13) with a token chosen for it, so a payload written years ago
    /// cannot have predicted where the real delimiter falls.
    /// </para>
    /// </remarks>
    public async Task<ExchangeHistory> ReadExchangeAsync(
        AgentName reader,
        long exchangeId,
        long after,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        RequireStarted("reading an exchange");
        await RequireReaderAsync(reader, cancellationToken).ConfigureAwait(false);

        if (_historyRate.WaitFor(reader, nowUtc) is > 0 and var wait)
        {
            return new ExchangeHistory(false, exchangeId, string.Empty, string.Empty, [], 0, 0, wait, RateLimited: true);
        }

        var slice = await new HistoryRepository(_connection)
            .ReadExchangeAsync(reader, exchangeId, Math.Max(0, after), nowUtc, cancellationToken).ConfigureAwait(false);

        if (slice is null)
        {
            _historyRate.Took(reader, nowUtc, 0);
            return new ExchangeHistory(false, exchangeId, string.Empty, string.Empty, [], 0, 0);
        }

        var messages = slice.Messages
            .Select(m => new HistoryMessage(
                m.Id,
                m.ExchangeId,
                m.Type,
                m.From,
                m.To,
                m.ConversationId,
                m.CreatedUtc,
                TrustEnvelope.WrapHistory(
                    m.From, m.To, m.ResponderModel, m.PayloadJson, TrustEnvelope.NewToken(), m.ConversationId, m.ExchangeId, m.CreatedUtc)))
            .ToList();

        // One envelope for them all: they are the words of whoever ordered them, and the reader may be anybody (§13). An exchange
        // never has both, since it takes its held steps with it when it closes and the person's own holds none.
        var steps = slice.StepsAfter is null && slice.HeldSteps.Count == 0
            ? string.Empty
            : TrustEnvelope.WrapHeldSteps(
                slice.OrderedBy,
                exchangeId,
                Steps(slice).ToJsonString(),
                TrustEnvelope.NewToken(),
                slice.StepsAfter is not null,
                slice.StepsAfter?.NextExchange,
                slice.StepsLeftOut);

        _historyRate.Took(reader, nowUtc, messages.Sum(m => m.Envelope.Length) + steps.Length);

        return new ExchangeHistory(
            true,
            exchangeId,
            slice.ConversationId,
            slice.State,
            messages,
            slice.NextAfter,
            slice.Remaining)
        {
            HeldStepsEnvelope = steps
        };
    }

    /// <summary>The steps of an exchange, or what became of them, as the document an envelope carries.</summary>
    private static System.Text.Json.Nodes.JsonObject Steps(ExchangeSlice slice)
    {
        static System.Text.Json.Nodes.JsonArray Listed(IReadOnlyList<string> lines) =>
            new([.. lines.Select(line => (System.Text.Json.Nodes.JsonNode)line)]);

        if (slice.StepsAfter is not { } after)
        {
            return new() { ["held_steps"] = Listed(slice.HeldSteps) };
        }

        var document = new System.Text.Json.Nodes.JsonObject();

        if (after.NextExchange is { } next)
        {
            document["next_opened"] = new System.Text.Json.Nodes.JsonObject { ["exchange_id"] = next, ["todo"] = after.NextLine };
        }

        document["not_handed_over"] = Listed(after.NotHandedOver);

        return document;
    }

    /// <summary>Finds messages of the project by words, returning snippets (§10.1).</summary>
    /// <param name="reader">The attached caller.</param>
    /// <param name="words">What was said to look for: plain text, whitespace between words.</param>
    /// <param name="filter">What narrows the search.</param>
    /// <param name="continueAfter">Only messages older than this identity; zero for the first page.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>A page, or a sentence saying why it was refused.</returns>
    /// <exception cref="ArgumentException">The caller is the person seat or Parley.</exception>
    /// <remarks>
    /// Words are never read as operators. They are split on whitespace, each lower-cased as <c>A</c> to <c>Z</c> are, and
    /// every one must occur. A word with a control, invisible or line-separating character is refused (<see cref="HistoryText.Unprintable"/>), as such a
    /// character is in a conversation's name, because the words are kept for the person to read.
    /// </remarks>
    public async Task<HistorySearchPage> SearchHistoryAsync(
        AgentName reader,
        string words,
        HistoryFilter filter,
        long continueAfter,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        RequireStarted("searching the history");
        ArgumentNullException.ThrowIfNull(filter);
        await RequireReaderAsync(reader, cancellationToken).ConfigureAwait(false);

        var said = (words ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if ((words ?? string.Empty).Length > HistoryLimits.WordsCharacters)
        {
            return Refused($"Search for at most {HistoryLimits.WordsCharacters} characters.");
        }

        if (said.Length == 0)
        {
            return Refused("Say what to search for: one or more words.");
        }

        var distinct = said.Select(HistoryText.AsciiLower).Distinct(StringComparer.Ordinal).ToList();

        if (distinct.Count > HistoryRepository.MaxWords)
        {
            return Refused($"Search for at most {HistoryRepository.MaxWords} different words, then read the exchanges it finds.");
        }

        if (said.Any(HistoryText.Unprintable))
        {
            return Refused("A word has a character that is not ordinary text, such as a control, an invisible one (an emoji's variation selector or a zero-width joiner are among them) or a malformed one. Use ordinary words, or search a part of the word.");
        }

        if (_historyRate.WaitFor(reader, nowUtc) is > 0 and var wait)
        {
            return new HistorySearchPage($"Too many reads for now. Try again in {wait} seconds.", [], 0, 0, wait);
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        SearchSlice slice;

        // No search runs without end: it holds the gate while it scans, and how long that takes depends on what the store holds. One
        // that overruns is stopped, charged for the time it took, and refused with what to do about it.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var allowed = _options.SearchTimeLimit ?? TimeSpan.FromMilliseconds(HistoryLimits.SearchTimeLimitMilliseconds);

        if (allowed <= TimeSpan.Zero)
        {
            // No time at all is out now, on this thread. CancelAfter would hand even a delay of nothing to a timer, and a short search
            // on a busy machine finishes before the timer's thread runs.
            await limit.CancelAsync().ConfigureAwait(false);
        }
        else
        {
            limit.CancelAfter(allowed);
        }

        try
        {
            slice = await new HistoryRepository(_connection)
                .SearchAsync(reader, distinct, string.Join(' ', said), filter, Math.Max(0, continueAfter), nowUtc, limit.Token)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OperationCanceledException || exception is SqliteException { SqliteErrorCode: 9 })
        {
            // Charged for the time it held the gate whoever stopped it: a caller that sets a deadline of its own, shorter than the limit,
            // would otherwise search again and again for nothing.
            _historyRate.Took(reader, nowUtc, HistoryLimits.SearchCost(clock.ElapsedMilliseconds, 0));

            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            return Refused("That search took too long and was stopped. Narrow it to one conversation, one participant or a span of time, or use fewer words, and try again.");
        }

        // A search scans the store while it holds the gate, and what that costs depends on what the store holds, so it is charged by
        // the time it took, never less than a fixed amount, besides what it returns.
        _historyRate.Took(reader, nowUtc, HistoryLimits.SearchCost(clock.ElapsedMilliseconds, slice.Matches.Sum(m => m.Snippet.Length + 120)));

        return new HistorySearchPage(
            null,
            slice.Matches,
            slice.NotShown,
            slice.NotShown > 0 && slice.Matches.Count > 0 ? slice.Matches[^1].MessageId : 0);

        static HistorySearchPage Refused(string sentence) => new(sentence, [], 0, 0);
    }

    private async Task RequireReaderAsync(AgentName reader, CancellationToken cancellationToken)
    {
        if (PersonSeat.Is(reader) || Facilitation.Is(reader))
        {
            throw new ArgumentException(
                "Only an agent reads the history through this call. A person reads every conversation whole in the console.",
                nameof(reader));
        }

        await RequireRegisteredAsync(reader, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Puts a roadmap forward for a person to confirm (§5.7).</summary>
    /// <param name="proposer">The attached caller, which is the only way a proposer is ever named.</param>
    /// <param name="content">The title and the items.</param>
    /// <param name="conversationId">Where it came from, or <see langword="null"/>.</param>
    /// <param name="revises">The title of a roadmap it would change, a hint, or <see langword="null"/>.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The proposal's identifier, or a sentence saying why it was refused.</returns>
    /// <exception cref="InvalidOperationException">The broker has not started, or the proposer is not registered.</exception>
    /// <remarks>
    /// <para>
    /// <b>This is the whole of what an agent can do with a roadmap</b> (principle 2.12). It stores a proposal and
    /// nothing else: no exchange, no message, no roadmap. There is no operation here, or reachable from here, by
    /// which an agent reads, changes, reorders, removes from or marks done a roadmap, and none may be added.
    /// </para>
    /// <para>
    /// The person seat and Parley are refused with a sentence here, before storage's trigger would refuse them
    /// with a constraint's text: neither is an agent, and a roadmap a person confirms is not written for the person
    /// by the person (§12.3).
    /// </para>
    /// </remarks>
    public async Task<ProposalOutcome> ProposeRoadmapAsync(
        AgentName proposer,
        RoadmapContent content,
        string? conversationId,
        string? revises,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        RequireStarted("proposing a roadmap");
        ArgumentNullException.ThrowIfNull(content);
        await RequireRegisteredAsync(proposer, cancellationToken).ConfigureAwait(false);

        if (PersonSeat.Is(proposer) || Facilitation.Is(proposer))
        {
            return new ProposalOutcome(null, "Only an agent proposes a roadmap. The person confirms one; Parley proposes none.");
        }

        var (id, problem) = await new RoadmapRepository(_connection).ProposeAsync(
            proposer, conversationId, revises, content, nowUtc, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        return new ProposalOutcome(id, problem);
    }

    /// <summary>Says whether the caller is finished with a conversation (§5.0).</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="agent">The participant speaking.</param>
    /// <param name="finished"><see langword="true"/> to agree it is finished; <see langword="false"/> to decline.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether the conversation is now closed, or a refusal.</returns>
    /// <remarks>
    /// <para>
    /// One operation for proposing and answering, because they are the same statement from the caller's
    /// side and it cannot know which situation it is in.
    /// </para>
    /// <para>
    /// Declining when nothing is being decided starts nothing: a conversation that is open already means
    /// somebody is not finished. And nothing closes a conversation for a participant's silence.
    /// </para>
    /// <para>
    /// <b>A live roadmap item's conversation is the person's to close</b> (§5.7), so agreeing to close one is refused
    /// and starts no poll. A closed conversation never reopens and an item has only the one, so participants closing
    /// it while a part was blocked would leave the item nowhere to carry on; the person instead answers the blocker
    /// with a new request in it, or closes it.
    /// </para>
    /// </remarks>
    public async Task<ClosureOutcome> ConcludeAsync(
        string conversationId,
        AgentName agent,
        bool finished,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        RequireStarted("concluding");
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        using var scope = WriteScope.Begin(_connection, ambient: null);

        // Checked before anything else is read, so a non-participant learns nothing — not even whether the
        // conversation exists.
        if (!await _conversations.IsParticipantAsync(conversationId, agent, scope.Transaction, cancellationToken)
                .ConfigureAwait(false))
        {
            return ClosureOutcome.NotAParticipant();
        }

        var conversation = await _conversations.GetAsync(conversationId, scope.Transaction, cancellationToken)
            .ConfigureAwait(false);

        if (conversation is null)
        {
            return ClosureOutcome.NotAParticipant();
        }

        if (conversation.State == ConversationState.Closed)
        {
            return ClosureOutcome.Recorded(concluded: true);
        }

        if (conversation.State == ConversationState.Open && !finished)
        {
            return ClosureOutcome.Recorded(concluded: false);
        }

        if (finished && await _conversations.BelongsToALiveItemAsync(conversationId, scope.Transaction, cancellationToken)
                .ConfigureAwait(false))
        {
            return ClosureOutcome.PersonCloses();
        }

        await _conversations.BeginPollAsync(conversationId, nowUtc, scope.Transaction, cancellationToken)
            .ConfigureAwait(false);

        await _conversations.RecordVoteAsync(
            conversationId, agent, finished ? Vote.Done : Vote.NotDone, nowUtc, scope.Transaction,
            cancellationToken).ConfigureAwait(false);

        var concluded = await _conversations.TryConcludeAsync(
            conversationId, nowUtc, scope.Transaction, cancellationToken).ConfigureAwait(false);

        scope.Complete();
        return ClosureOutcome.Recorded(concluded);
    }

    /// <summary>Closes every polling conversation whose participants have all agreed.</summary>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="cancellationToken">Cancels the pass.</param>
    /// <returns>How many closed.</returns>
    /// <remarks>
    /// A poll everybody answered closes on the last vote without waiting for a tick. What closes here is a
    /// poll whose last decline lapsed because its holder was retired — nothing else would notice the
    /// registry moved.
    /// </remarks>
    private async Task<int> ConcludeSatisfiedPollsAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        var closed = 0;

        foreach (var conversationId in await _conversations.GetPollingAsync(cancellationToken: cancellationToken)
                     .ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (await _conversations.TryConcludeAsync(conversationId, nowUtc, cancellationToken: cancellationToken)
                    .ConfigureAwait(false))
            {
                closed++;
            }
        }

        return closed;
    }

    /// <summary>Attaches an agent (§14).</summary>
    /// <param name="agent">The agent this broker speaks for.</param>
    /// <param name="nowUtc">The instant of the attach.</param>
    /// <param name="cancellationToken">Cancels the sequence.</param>
    /// <returns>Whether it was marked live, and how much of its work it is being given again.</returns>
    /// <exception cref="InvalidOperationException">No agent by that name is registered.</exception>
    /// <remarks>
    /// <para>
    /// <b>Nothing about the work changes.</b> An exchange is open until its receiver sends a Result or its
    /// conversation closes (§6), and an agent attaching is neither. What an agent coming back is owed is
    /// the work it had collected before its last session ended: the latest message it owes a move on is
    /// marked undelivered, so its next collection hands the work over again ahead of anything new.
    /// </para>
    /// <para>
    /// <b>Nothing is given again if a session is already attached.</b> Two windows on one repository are
    /// two sessions for one agent, and the second must not re-deliver what the first is working on.
    /// </para>
    /// <para>
    /// Marking live does not disturb a retirement: a retired agent can start its server and is still
    /// refused every operation.
    /// </para>
    /// </remarks>
    public async Task<StartResult> StartAsync(
        AgentName agent,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        await RequireRegisteredAsync(agent, cancellationToken).ConfigureAwait(false);

        // Read before the mark is written, because writing it destroys the answer.
        var alreadyAttached = await _agents.IsAttachedAsync(agent, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var live = await _agents.MarkLiveAsync(agent, sessionRef: null, nowUtc, cancellationToken)
            .ConfigureAwait(false);

        var redelivered = 0;

        if (!alreadyAttached && live > 0)
        {
            foreach (var exchange in await _exchanges.GetAbandonedOwedByAsync(agent, cancellationToken)
                         .ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (await _messages.GetLatestOwedAsync(exchange.Id, agent, cancellationToken).ConfigureAwait(false)
                        is { } owed
                    && await _messages.RedeliverAsync(owed.Id, cancellationToken).ConfigureAwait(false))
                {
                    redelivered++;
                }
            }
        }

        Attached = agent;

        // Recorded last, so a sequence that throws part-way leaves a broker that refuses to operate.
        StartedUtc = nowUtc;

        return new StartResult(live, redelivered);
    }

    /// <summary>Records that this broker's agent is stopping.</summary>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns><see langword="true"/> if the agent was marked offline.</returns>
    /// <exception cref="InvalidOperationException"><see cref="StartAsync"/> has not been called.</exception>
    /// <remarks>
    /// The counterpart to attaching, and the only thing it does. A disconnect records that the connection
    /// closed (§14); the agent's open exchanges stay open, and the flags of §6 say whether they move.
    /// </remarks>
    public async Task<bool> DetachAsync(CancellationToken cancellationToken = default)
    {
        RequireStarted("detaching");

        return await _agents.MarkOfflineAsync(Attached!.Value, cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <summary>The open work an agent owes that the resume gate permits waking it for (§14).</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The exchanges; empty unless the resume policy is <see cref="ResumePolicy.Always"/>.</returns>
    /// <remarks>
    /// <para>
    /// <b>The policy decides only whether agents are woken, never whether the work survives.</b> Under
    /// <see cref="ResumePolicy.Never"/> and <see cref="ResumePolicy.Ask"/> this returns nothing and the
    /// work stays open and flagged; under <c>ask</c> the person confirms by starting the agent.
    /// </para>
    /// <para>
    /// A gate that throws is not caught: it is the host's own code, and its defect is the host's to see.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<Exchange>> OutstandingToWakeForAsync(
        AgentName agent,
        CancellationToken cancellationToken = default)
    {
        if (_options.ResumePolicy != ResumePolicy.Always)
        {
            return [];
        }

        var permitted = new List<Exchange>();

        foreach (var exchange in await _exchanges.GetOwedByAsync(agent, cancellationToken).ConfigureAwait(false))
        {
            if (await _options.ResumeGate.MayResumeAsync(exchange, cancellationToken).ConfigureAwait(false))
            {
                permitted.Add(exchange);
            }
        }

        return permitted;
    }

    /// <summary>Runs one maintenance pass.</summary>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="cancellationToken">Cancels the pass.</param>
    /// <returns>What the pass did.</returns>
    /// <exception cref="InvalidOperationException">The broker has not started.</exception>
    /// <remarks>
    /// <para>
    /// <b>There is no exchange sweep.</b> Nothing times an exchange out (principle 2.8); silence is flagged
    /// when a person asks for the flags, derived from each exchange's own thresholds, and changes nothing.
    /// </para>
    /// <para>
    /// What is left: polls whose last decline lapsed, and
    /// retention on its own schedule.
    /// </para>
    /// </remarks>
    public async Task<TickResult> TickAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken = default)
    {
        RequireStarted("ticking");

        var concluded = await ConcludeSatisfiedPollsAsync(nowUtc, cancellationToken).ConfigureAwait(false);

        var pruned = PruneResult.Nothing;

        // A clock that moved backwards prunes rather than waiting, or one tick with a fast clock would
        // skip every sweep until real time caught up — silently, since a log that is not shrinking looks
        // like one with nothing due.
        if (_prunedUtc is not { } last || nowUtc < last || nowUtc - last >= _options.RetentionInterval)
        {
            pruned = await _pruner.PruneAsync(_options.Retention, nowUtc, cancellationToken).ConfigureAwait(false);
            _prunedUtc = nowUtc;
        }

        // A check's wait also ends when the person closes a Request or retires an agent, neither of which is the broker's own
        // act, so the pass sends what they left due (SPEC.md §5.7).
        IReadOnlyList<MergeSent> merges;

        using (var scope = WriteScope.Begin(_connection, ambient: null))
        {
            merges = await new CheckMerger(_connection, _options).MergeDueAsync(null, nowUtc, scope.Transaction, cancellationToken)
                .ConfigureAwait(false);
            scope.Complete();
        }

        return new TickResult(concluded, pruned) { Merges = merges };
    }

    /// <summary>Collects what is waiting for a participant, debts first (§4.2, §7.3), and holds it for the caller.</summary>
    /// <param name="agent">The participant collecting.</param>
    /// <param name="holds">What collections in flight hold, which this one leaves out and adds its own hold to.</param>
    /// <param name="limit">
    /// The most messages to return besides the oldest that is not a debt, which comes as well (SPEC.md §7.3), or
    /// <see langword="null"/> for as many as one collection carries.
    /// </param>
    /// <param name="cancellationToken">Cancels the collection.</param>
    /// <returns>
    /// The messages, each already wrapped in its envelope, how many are still waiting, any closure poll outstanding, and
    /// the hold <see cref="AcknowledgeInboxAsync"/> records once the caller has them.
    /// </returns>
    /// <remarks>
    /// <para>
    /// <b>Nothing is recorded delivered here</b> (SPEC.md §6). A collection is delivered when the caller acknowledges
    /// it, so one whose reply never arrives, cancelled by its caller or lost on the way, leaves everything waiting for the
    /// next. The caller releases the hold when the call ends, acknowledged or not.
    /// </para>
    /// <para>
    /// <b>Wrapped here and nowhere else</b> (§13), with a fresh token per message so a sender that saw one
    /// cannot close the next one's payload block.
    /// </para>
    /// <para>
    /// <b>A Result carries its Request back</b> (§4.2), because the requester's context will have moved
    /// on and an identifier alone means nothing to a model that no longer remembers sending it.
    /// </para>
    /// </remarks>
    public async Task<(Inbox Inbox, InboxHold Hold)> CollectInboxAsync(
        AgentName agent,
        InboxHolds holds,
        int? limit = null,
        CancellationToken cancellationToken = default)
    {
        RequireStarted("collecting an inbox");
        ArgumentNullException.ThrowIfNull(holds);

        var (heldMessages, heldFileNotices, heldRoadmapNotices, heldMoveNotices) = holds.HeldFor(agent);
        var pending = await _messages.GetPendingAsync(agent, limit, heldMessages, cancellationToken).ConfigureAwait(false);
        var owed = await _messages.GetOwedExchangeIdsAsync(agent, cancellationToken).ConfigureAwait(false);
        var handed = 0;

        // **The oldest message that is not a debt rides along** (SPEC.md §7.3). Debts come first and a collection is
        // bounded, so a steady stream of Requests held every Result, and every message on an exchange the caller does not
        // owe, behind it for good. Room is kept for that one message, so a flood delays it by one collection at most.
        // A caller's limit counts the others: one that cut the list before its debts ended still carries it.
        var riding = pending.FirstOrDefault(m => !owed.Contains(m.ExchangeId));

        if (riding is null && limit is not null
            && await _messages.GetOldestNotOwedAsync(agent, heldMessages, cancellationToken).ConfigureAwait(false) is { } oldest)
        {
            riding = oldest;
            pending = [.. pending, oldest];
        }

        var delivered = new List<DeliveredMessage>(pending.Count);
        var handedIds = new List<long>(pending.Count);
        var requests = new List<long>();
        (DeliveredMessage One, int Size)? kept = riding is null ? null : await BuildAsync(riding, agent, cancellationToken).ConfigureAwait(false);
        var full = false;

        // Room is kept for the list that may come beside the message riding along, as for the message itself.
        var lists = new WaitingLists(this, agent);
        var ridingList = riding is null ? 0 : WaitingLists.SizeOf(await lists.BesideAsync(riding, cancellationToken).ConfigureAwait(false));

        // **Steps that ended are never cut to make room for other mail.** The first message and the one riding along both come
        // whatever they carry, so where steps would take the two past the bound, the one that tells of them comes alone and the
        // rest wait for the next collection.
        if (kept is { One.Steps: not null } telling && !ReferenceEquals(pending[0], riding))
        {
            var (_, first) = await BuildAsync(pending[0], agent, cancellationToken).ConfigureAwait(false);
            var firstList = WaitingLists.SizeOf(await lists.BesideAsync(pending[0], cancellationToken).ConfigureAwait(false));

            if (first + firstList + telling.Size + ridingList > MessageCharactersPerCollection)
            {
                pending = [riding!];
            }
        }

        foreach (var message in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var rides = ReferenceEquals(message, riding);

            if (full && !rides)
            {
                continue;
            }

            var (one, size) = rides ? kept!.Value : await BuildAsync(message, agent, cancellationToken).ConfigureAwait(false);

            var list = await lists.BesideAsync(message, cancellationToken).ConfigureAwait(false);

            // **Built and measured before it is held**, so a message that would make the collection too large to arrive
            // is left waiting for the next one rather than carried by a reply that cannot be delivered.
            var room = rides || delivered.Count == 0
                       || handed + size + WaitingLists.SizeOf(list) + (kept is { Size: var reserved } ? reserved + ridingList : 0)
                       <= MessageCharactersPerCollection;

            if (!room)
            {
                // Past the bound: nothing more but the message riding along, which the bound kept room for.
                full = true;
                continue;
            }

            // Only one that comes alone can still be too large, by its own length with the list of the agent's own Requests beside
            // it. Its steps give way then, and are counted:
            // `read_exchange` gives them whole, on a page of their own where they need it.
            if (one.Steps is { } ended && size + WaitingLists.SizeOf(list) is var whole && whole > MessageCharactersPerCollection)
            {
                var left = MessageCharactersPerCollection - (whole - ended.NotHandedOver.Sum(StepLines.SizeOf));
                var listed = StepLines.Fit(ended.NotHandedOver, ref left);

                one = one with { Steps = ended with { NotHandedOver = listed, LeftOut = ended.NotHandedOver.Count - listed.Count } };
                size += StepLines.SizeOf(one.Steps) - StepLines.SizeOf(ended);
            }

            if (message.Type == MessageType.Request)
            {
                requests.Add(message.ExchangeId);
            }

            if (rides)
            {
                kept = null;
            }

            handed += size + lists.Place(delivered, one, list);
            handedIds.Add(message.Id);
        }

        // The steps under what still waits on the person come last, in the room the mail left: they are only so that none is
        // handed over twice, and `read_exchange` gives them for each question. What does not fit is counted.
        var forSteps = Math.Min(StepLines.Characters, MessageCharactersPerCollection - handed);

        for (var at = 0; at < delivered.Count; at++)
        {
            if (delivered[at].Settleable is { } questions)
            {
                delivered[at] = delivered[at] with { Settleable = StepLines.Fit(questions, ref forSteps) };
            }
        }

        var waiting = await _messages.CountPendingAsync(agent, [.. heldMessages, .. handedIds], cancellationToken)
            .ConfigureAwait(false);
        // Bounded like file notices, and nothing is lost by it: a poll stays outstanding until it is answered, so the rest
        // are listed by later collections (SPEC.md §10.1).
        var polls = await _conversations.GetOutstandingPollsAsync(agent, ClosurePollsPerCollection, cancellationToken)
            .ConfigureAwait(false);
        var pollsWaiting = polls.Count < ClosurePollsPerCollection
            ? 0
            : await _conversations.CountOutstandingPollsAsync(agent, cancellationToken).ConfigureAwait(false) - polls.Count;

        // Whatever the limit said about messages (SPEC.md §9.5): a limit meant for messages must not hold back the
        // notices, and the notices carry their own bound.
        var (notices, noticeKeys) = await new FileNoticeRepository(_connection)
            .PeekAsync(agent, heldFileNotices, cancellationToken).ConfigureAwait(false);

        // What became of the agent's own proposals. Never a reason to wake anything (SPEC.md §5.7): collected when
        // the agent next looks, like a gone notice for a file.
        var roadmaps = new RoadmapRepository(_connection);
        var (proposals, proposalIds) = await roadmaps
            .PeekNoticesAsync(agent, RoadmapNoticesPerCollection, heldRoadmapNotices, cancellationToken)
            .ConfigureAwait(false);
        var proposalsWaiting = await roadmaps
            .CountNoticesAsync(agent, [.. heldRoadmapNotices, .. proposalIds], cancellationToken).ConfigureAwait(false);

        // That the person moved an open exchange of this agent's (SPEC.md §5.0). Told when it next looks, and never a
        // reason to wake it.
        var moves = new ConversationMoveRepository(_connection);
        var (moved, movedIds) = await moves
            .PeekNoticesAsync(agent, MoveNoticesPerCollection, heldMoveNotices, cancellationToken)
            .ConfigureAwait(false);
        var movedWaiting = await moves
            .CountNoticesAsync(agent, [.. heldMoveNotices, .. movedIds], cancellationToken).ConfigureAwait(false);

        var hold = new InboxHold(agent, handedIds, requests, noticeKeys, proposalIds, movedIds);
        holds.Add(hold);

        return (new Inbox(delivered, polls, notices, proposals, waiting, pollsWaiting, proposalsWaiting, moved, movedWaiting), hold);
    }

    /// <summary>Records a collection delivered once its caller says it has it (SPEC.md §6).</summary>
    /// <param name="hold">The hold <see cref="CollectInboxAsync"/> returned.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="cancellationToken">Cancels the writes.</param>
    /// <returns>A task that completes when everything the hold covers is recorded.</returns>
    /// <remarks>
    /// <para>
    /// Collecting a Request records it on the exchange, which is where §6's second stage begins. The exchange is told
    /// before the message is stamped: a crash in between hands the Request over again, where the other order would
    /// leave it flagged as uncollected while somebody worked on it.
    /// </para>
    /// <para>
    /// Each stamp is guarded on the message still waiting, so an acknowledgement that arrives twice records nothing
    /// twice. Gone notices are deleted and roadmap notices marked only here, for the reason messages are.
    /// </para>
    /// </remarks>
    public async Task AcknowledgeInboxAsync(InboxHold hold, DateTimeOffset nowUtc, CancellationToken cancellationToken = default)
    {
        RequireStarted("acknowledging a collection");
        ArgumentNullException.ThrowIfNull(hold);

        foreach (var exchange in hold.Requests)
        {
            await RecordCollectionAsync(exchange, nowUtc, cancellationToken).ConfigureAwait(false);
        }

        foreach (var message in hold.Messages)
        {
            _ = await _messages.MarkDeliveredAsync(message, nowUtc, cancellationToken).ConfigureAwait(false);
        }

        await new FileNoticeRepository(_connection).DeleteAsync(hold.Agent, hold.FileNotices, cancellationToken)
            .ConfigureAwait(false);
        await new RoadmapRepository(_connection).MarkNoticesDeliveredAsync(hold.RoadmapNotices, nowUtc, cancellationToken)
            .ConfigureAwait(false);
        await new ConversationMoveRepository(_connection).MarkNoticesDeliveredAsync(hold.MoveNotices, nowUtc, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Wraps one waiting message as it is handed over, and measures it.</summary>
    /// <param name="message">The message.</param>
    /// <param name="agent">The participant collecting.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The message as delivered, and how many characters it carries toward a collection's bound.</returns>
    private async Task<(DeliveredMessage One, int Size)> BuildAsync(
        Message message, AgentName agent, CancellationToken cancellationToken)
    {
        // Only to the agent that sent the Request. A person closing a conversation writes a closed Result to the
        // receiver as well, and attaching the Request there would frame a peer's text as the agent's own (§13).
        var request = message.Type == MessageType.Result
                      && await _messages.GetRequestAsync(message.ExchangeId, cancellationToken: cancellationToken)
                          .ConfigureAwait(false) is { } asked
                      && asked.From == agent
            ? asked.PayloadJson
            : null;

        // **What the person has said since the agent asked back** (SPEC.md §5.6). A Request handed back to the
        // agent is only the person's first words; the answer to its question went in another exchange, which a model
        // whose context has moved on no longer sees. Each is wrapped like any participant's words (§13).
        IReadOnlyList<AnswerSince>? since = null;

        if (message.Type == MessageType.Request && PersonSeat.Is(message.From) && message.ConversationId is { Length: > 0 } talk)
        {
            since = await SinceAsync(agent, message, talk, cancellationToken).ConfigureAwait(false);
        }

        // **Beside a Result answering a Request to a role, where that Request stands** (SPEC.md §5.5): how many it reached
        // and how many have answered, so the agent that sent it knows whether to wait for more.
        var roleRequest = request is not null
            ? await _exchanges.GetRoleProgressAsync(message.ExchangeId, cancellationToken).ConfigureAwait(false)
            : null;

        // What became of the steps the agent ordered behind this exchange (SPEC.md §5.3): only to the agent, whose words they
        // are. A reply that settles its own to-dos answers the person's Request, and its note is not for them.
        var steps = request is not null && !PersonSeat.Is(agent)
            ? await _heldSteps.NotedAsync(message, cancellationToken).ConfigureAwait(false)
            : null;

        var one = new DeliveredMessage(
            message,
            TrustEnvelope.Wrap(
                message.From,
                message.ResponderModel,
                message.PayloadJson,
                TrustEnvelope.NewToken(),
                message.ConversationId,
                request),
            Since: since,
            RoleRequest: roleRequest)
        {
            Steps = steps
        };

        return (one, one.Envelope.Length
                     + (one.Since?.Sum(a => a.Envelope.Length) ?? 0)
                     + StepLines.SizeOf(steps));
    }

    /// <summary>
    /// What an agent collecting its messages still has waiting on the person, once for each conversation (SPEC.md §5.6).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>On the first message of the conversation, unless a Request from the person comes with it.</b> There one list
    /// serves both moves, since it holds everything the reply could name in <c>settles</c> as well as what the agent may
    /// withdraw, so it moves to that Request and the earlier message loses its own.
    /// </para>
    /// <para>
    /// Its own words, returned to it, and bounded (§13). Read once for each conversation and kind of message, however many
    /// messages the collection holds.
    /// </para>
    /// </remarks>
    private sealed class WaitingLists(Broker broker, AgentName agent)
    {
        private readonly Dictionary<(string Conversation, bool FromPerson), StillWaiting> _read = [];
        private readonly Dictionary<string, (int Index, bool FromPerson)> _placed = new(StringComparer.Ordinal);
        private readonly bool _hasNone = PersonSeat.Is(agent) || Facilitation.Is(agent);
        private AgentName? _person;

        /// <summary>How many characters a list adds to a collection, before the steps under it, which take what room is left.</summary>
        /// <param name="list">The list, or <see langword="null"/>.</param>
        /// <returns>The characters.</returns>
        public static int SizeOf(StillWaiting? list) => StepLines.SizeOfQuestions(list?.Requests);

        /// <summary>The list that goes beside a message, if it were handed over next.</summary>
        /// <param name="message">The message.</param>
        /// <param name="cancellationToken">Cancels the read.</param>
        /// <returns>The list, or <see langword="null"/> when its conversation has had one, or there is nothing to list.</returns>
        public async Task<StillWaiting?> BesideAsync(Message message, CancellationToken cancellationToken)
        {
            var fromPerson = IsAskedByThePerson(message);

            if (_hasNone || message.ConversationId is not { Length: > 0 } conversation
                || (_placed.TryGetValue(conversation, out var placed) && (placed.FromPerson || !fromPerson)))
            {
                return null;
            }

            if (!_read.TryGetValue((conversation, fromPerson), out var list))
            {
                list = await ReadAsync(message, conversation, fromPerson, cancellationToken).ConfigureAwait(false);
                _read.Add((conversation, fromPerson), list);
            }

            // Beside the person's Request an empty list is said too: the agent then knows its reply settles nothing.
            return fromPerson || list.Requests.Count > 0 ? list : null;
        }

        /// <summary>Adds a message to a collection with its list, taking the list off an earlier message it replaces.</summary>
        /// <param name="delivered">The collection so far.</param>
        /// <param name="one">The message.</param>
        /// <param name="list">What <see cref="BesideAsync"/> gave for it.</param>
        /// <returns>How many characters the lists of the collection grew by.</returns>
        public int Place(List<DeliveredMessage> delivered, DeliveredMessage one, StillWaiting? list)
        {
            if (list is null)
            {
                delivered.Add(one);
                return 0;
            }

            var conversation = one.Message.ConversationId!;
            var grew = SizeOf(list);

            if (_placed.TryGetValue(conversation, out var earlier))
            {
                var before = delivered[earlier.Index];

                grew -= StepLines.SizeOfQuestions(before.Settleable);
                delivered[earlier.Index] = before with { Settleable = null, SettleableLeftOut = 0 };
            }

            _placed[conversation] = (delivered.Count, IsAskedByThePerson(one.Message));
            delivered.Add(one with { Settleable = list.Requests, SettleableLeftOut = list.LeftOut });

            return grew;
        }

        private static bool IsAskedByThePerson(Message message) =>
            message.Type == MessageType.Request && PersonSeat.Is(message.From);

        private async Task<StillWaiting> ReadAsync(
            Message message, string conversation, bool fromPerson, CancellationToken cancellationToken)
        {
            if (!fromPerson)
            {
                _person ??= await broker._agents.PersonAsync(cancellationToken: cancellationToken).ConfigureAwait(false);

                return _person is { } person
                    ? await broker.StillWaitingAsync(agent, person, conversation, [], transaction: null, cancellationToken)
                        .ConfigureAwait(false)
                    : StillWaiting.None;
            }

            var (questions, total) = await broker._exchanges.GetSettleableAsync(
                agent, message.From, conversation, Settling.MostListed, cancellationToken).ConfigureAwait(false);

            return new StillWaiting([.. questions.Select(CutShort)], total - questions.Count);
        }
    }

    /// <summary>What the person said to an agent after it last spoke on the exchange a Request opened.</summary>
    /// <param name="agent">The agent the Request is delivered to.</param>
    /// <param name="request">The person's Request being delivered.</param>
    /// <param name="conversation">Its conversation.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The latest <see cref="Settling.MostSince"/>, oldest first, or null when the agent never asked back on it.</returns>
    private async Task<IReadOnlyList<AnswerSince>?> SinceAsync(
        AgentName agent, Message request, string conversation, CancellationToken cancellationToken)
    {
        var talk = await _messages.GetConversationAsync(conversation, cancellationToken).ConfigureAwait(false);

        var asked = talk.Where(m => m.ExchangeId == request.ExchangeId && m.Type == MessageType.Clarify && m.From == agent)
            .Select(m => m.Id)
            .DefaultIfEmpty(0)
            .Max();

        if (asked == 0)
        {
            return null;
        }

        var later = talk
            .Where(m => m.Id > asked
                        && m.ExchangeId != request.ExchangeId
                        && m.Type == MessageType.Request
                        && m.From == request.From
                        && m.To == agent)
            .TakeLast(Settling.MostSince)
            .Select(m => new AnswerSince(
                m.ExchangeId,
                m.CreatedUtc,
                TrustEnvelope.Wrap(m.From, m.ResponderModel, m.PayloadJson, TrustEnvelope.NewToken(), m.ConversationId)))
            .ToList();

        return later;
    }

    private async Task RecordCollectionAsync(long exchangeId, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        var exchange = await _exchanges.GetAsync(exchangeId, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (exchange is null || exchange.DeliveredUtc is not null || !exchange.Deliver(nowUtc).Succeeded)
        {
            return;
        }

        await _exchanges.SaveAsync(exchange, cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}
