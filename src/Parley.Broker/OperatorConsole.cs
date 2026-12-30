using Microsoft.Data.Sqlite;
using Parley.Core;
using Parley.Store;

namespace Parley.Broker;

/// <summary>
/// The operations of SPEC.md §10.2, available to the person running the deployment and never to an agent.
/// </summary>
/// <remarks>
/// <para>
/// A separate type because §10.2 opens by warning that an adapter surfacing any of these into an agent's
/// tool set would breach §10.1, and the protection the document offers is a naming convention —
/// <c>force_conclude</c> is deliberately not <c>conclude</c>. Keeping these off <see cref="Broker"/> makes
/// that structural: an adapter is handed a broker, and a broker has no operator operation to bind.
/// </para>
/// <para>
/// It is a guard against the easy mistake, not a sandbox. The trust boundary is §13, at the message; what
/// this removes is the wrong method bound because it was on the object already in hand.
/// </para>
/// <para>
/// Not lifecycle-guarded, unlike <see cref="Broker"/>: closing a conversation or reading the flags decides
/// against nothing an attach invalidates, and requiring a started broker would make these depend on the
/// lifecycle a person is most likely reaching for them because of.
/// </para>
/// </remarks>
public sealed class OperatorConsole
{
    private readonly ConversationRepository _conversations;
    private readonly AgentRepository _agents;
    private readonly MessageRepository _messages;
    private readonly ExchangeRepository _exchanges;
    private readonly Pruner _pruner;
    private readonly SizeRefusalRepository _refusals;
    private readonly MessageLengthRepository _lengths;
    private readonly ClarifyReportRepository _clarify;
    private readonly ResultsReportRepository _results;
    private readonly FlagRepository _flags;
    private readonly RoadmapRepository _roadmaps;
    private readonly HistoryRepository _history;
    private readonly FindRepository _find;
    private readonly ConversationMoveRepository _moves;
    private readonly CoordinatorRepository _coordinators;
    private readonly RoadmapCheckRepository _checks;
    private readonly CheckMerger _merger;

    /// <summary>Creates a console over an open connection.</summary>
    /// <param name="connection">An open, already-migrated connection. Borrowed, never closed.</param>
    /// <param name="options">
    /// The broker's options, whose exchange policy admits a roadmap check's merge as any Request is admitted; or
    /// <see langword="null"/> for the defaults.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is null.</exception>
    public OperatorConsole(SqliteConnection connection, BrokerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _merger = new CheckMerger(connection, options ?? BrokerOptions.Default);
        _conversations = new ConversationRepository(connection);
        _agents = new AgentRepository(connection);
        _messages = new MessageRepository(connection);
        _exchanges = new ExchangeRepository(connection);
        _moves = new ConversationMoveRepository(connection);
        _pruner = new Pruner(connection);
        _refusals = new SizeRefusalRepository(connection);
        _lengths = new MessageLengthRepository(connection);
        _clarify = new ClarifyReportRepository(connection);
        _results = new ResultsReportRepository(connection);
        _flags = new FlagRepository(connection);
        _roadmaps = new RoadmapRepository(connection);
        _history = new HistoryRepository(connection);
        _find = new FindRepository(connection);
        _coordinators = new CoordinatorRepository(connection);
        _checks = new RoadmapCheckRepository(connection);
    }

    /// <summary>Closes a conversation on the person's word, regardless of its participants' votes (§5.0).</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="reason">Why, told to every participant holding open work; or <see langword="null"/>.</param>
    /// <param name="nowUtc">The instant of closure.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns><see langword="true"/> if this call closed it; <see langword="false"/> if it was already closed.</returns>
    /// <exception cref="ArgumentException"><paramref name="conversationId"/> is empty.</exception>
    /// <remarks>
    /// <para>
    /// How the person ends work. Every exchange still open ends <c>closed</c>, and every participant holding
    /// one is sent the broker's <c>closed</c> Result in the same write (§14), so nobody goes on working on
    /// something the person ended and nobody waits for a Result that is not coming.
    /// </para>
    /// <para>
    /// Closes a conversation in any state short of closed: a person ending work should not have to wait for
    /// a participant to propose it, and a decline that blocks a poll indefinitely is exactly when this is
    /// reached for.
    /// </para>
    /// </remarks>
    public async Task<bool> ForceConcludeAsync(
        string conversationId,
        string? reason,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        return await _conversations.ForceConcludeAsync(
            conversationId, reason, nowUtc, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Closes one open Request the person is a party to, without an answer (§10.2).</summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="reason">Why, if the person said. The other side is told it.</param>
    /// <param name="nowUtc">The instant of closure.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>The exchange, if this call closed it.</returns>
    public async Task<Exchange?> CloseRequestAsync(
        long exchange,
        string? reason,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default) =>
        await _conversations.CloseRequestAsync(exchange, reason, nowUtc, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    /// <summary>Opens a new conversation with a parent, sending nothing (§10.2's <c>spin_off</c>).</summary>
    /// <param name="parent">The conversation it comes from.</param>
    /// <param name="child">The new conversation's name.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>Why it was refused, or <see langword="null"/>.</returns>
    public Task<string?> SpinOffAsync(string parent, string child, DateTimeOffset nowUtc, CancellationToken cancellationToken = default) =>
        _moves.SpinOffAsync(parent, child, nowUtc, cancellationToken);

    /// <summary>Takes back a link whose first Request reached nobody (§10.2's <c>abandon_spin_off</c>).</summary>
    /// <param name="parent">The conversation it came from.</param>
    /// <param name="child">The conversation that was to be started.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>Whether anything was taken back.</returns>
    public Task<bool> AbandonSpinOffAsync(string parent, string child, CancellationToken cancellationToken = default) =>
        _moves.AbandonSpinOffAsync(parent, child, cancellationToken);

    /// <summary>Says what moving some exchanges would take (§10.2's <c>preview_move</c>).</summary>
    /// <param name="source">The conversation they are in.</param>
    /// <param name="exchanges">The exchanges picked.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Every exchange that would go, and the files that stay.</returns>
    public Task<MovePreview> PreviewMoveAsync(string source, IReadOnlyCollection<long> exchanges, CancellationToken cancellationToken = default) =>
        _moves.PreviewAsync(source, exchanges, cancellationToken);

    /// <summary>Moves whole exchanges to another conversation, all or none (§10.2's <c>move_exchanges</c>).</summary>
    /// <param name="source">The conversation they are in.</param>
    /// <param name="destination">Where they go.</param>
    /// <param name="isNew">Whether the destination must not exist yet.</param>
    /// <param name="exchanges">Every exchange that goes.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>How many moved, or why none did.</returns>
    public Task<MoveOutcome> MoveExchangesAsync(
        string source,
        string destination,
        bool isNew,
        IReadOnlyCollection<long> exchanges,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default) =>
        _moves.MoveAsync(source, destination, isNew, exchanges, nowUtc, cancellationToken);

    /// <summary>Withdraws an agent's registration (§10.2).</summary>
    /// <param name="agent">The agent to retire.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns><see langword="true"/> if the registry changed.</returns>
    /// <remarks>
    /// The one status the broker never sets on its own evidence. It does not close what the agent owes:
    /// that work stays open and is flagged to the person (§14), because somebody asked for it and the
    /// requester has to find another way to get it done.
    /// </remarks>
    public async Task<bool> RetireAsync(AgentName agent, CancellationToken cancellationToken = default) =>
        await _agents.RetireAsync(agent, cancellationToken).ConfigureAwait(false) > 0;

    /// <summary>The project's coordinator, or <see langword="null"/> when none is named (§5.7, §10.2).</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The agent.</returns>
    public Task<AgentName?> CoordinatorAsync(CancellationToken cancellationToken = default) =>
        _coordinators.GetAsync(cancellationToken: cancellationToken);

    /// <summary>Names the project's coordinator, replacing any other, or clears it (§5.7, §10.2).</summary>
    /// <param name="agent">The agent, or <see langword="null"/> to clear.</param>
    /// <param name="nowUtc">When it was named.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>Why it was refused, or <see cref="CoordinatorRefusal.None"/>.</returns>
    /// <remarks>
    /// The coordinator gains no operation and no permission: the merge Request is all that reaches it. Storage refuses the
    /// person, Parley and a retired agent whoever writes; this says why first.
    /// </remarks>
    public async Task<CoordinatorRefusal> SetCoordinatorAsync(AgentName? agent, DateTimeOffset nowUtc, CancellationToken cancellationToken = default)
    {
        if (agent is not { } named)
        {
            _ = await _coordinators.ClearAsync(cancellationToken: cancellationToken).ConfigureAwait(false);

            return CoordinatorRefusal.None;
        }

        return await _coordinators.SetAsync(named, nowUtc, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A roadmap check the person sent, and what it waits on (§5.7, §10.2).</summary>
    /// <param name="conversationId">The check's conversation.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The check, or <see langword="null"/> when that conversation holds none.</returns>
    public Task<RoadmapCheck?> RoadmapCheckAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        return _checks.GetAsync(conversationId, cancellationToken: cancellationToken);
    }

    /// <summary>Every check the person sent about a roadmap, newest first, from the broker's record (§5.7, §10.2).</summary>
    /// <param name="roadmapId">The roadmap.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The checks.</returns>
    public Task<IReadOnlyList<RoadmapCheck>> RoadmapChecksAsync(long roadmapId, CancellationToken cancellationToken = default) =>
        _checks.ListAsync(roadmapId, cancellationToken);

    /// <summary>Records a roadmap check the person just sent, and sends its merge at once if nothing it asked is waited on (§5.7, §10.2).</summary>
    /// <param name="conversationId">The check's conversation, where its Requests went.</param>
    /// <param name="roadmapId">The roadmap asked about.</param>
    /// <param name="merge">Whether the coordinator merges the answers.</param>
    /// <param name="opening">The merge's words the person was shown; <see langword="null"/> when the merge is off.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>Why it was refused, and any merge sent, whose coordinator the caller wakes.</returns>
    /// <remarks>
    /// The one operator operation that sends a Request, and only in the person's name, in words they authorised: the merge
    /// (<c>parley:merge</c>). What the check asked is read from the store, never named by the caller.
    /// </remarks>
    public Task<(CheckRecordRefusal Refusal, IReadOnlyList<MergeSent> Merges)> BeginRoadmapCheckAsync(
        string conversationId, long roadmapId, bool merge, string? opening, DateTimeOffset nowUtc, CancellationToken cancellationToken = default) =>
        _merger.BeginAsync(conversationId, roadmapId, merge, opening, nowUtc, cancellationToken);

    /// <summary>The person's Merge now: sends a check's merge with the answers that are in, naming who has not answered (§5.7, §10.2).</summary>
    /// <param name="conversationId">The check's conversation.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>What became of it, whose coordinator the caller wakes when it went.</returns>
    public Task<MergeAttempt> MergeCheckNowAsync(string conversationId, DateTimeOffset nowUtc, CancellationToken cancellationToken = default) =>
        _merger.MergeNowAsync(conversationId, nowUtc, cancellationToken);

    /// <summary>Records that a person stopped an agent: nothing starts it until they do (§10.2, §14).</summary>
    /// <param name="agent">The agent to stop.</param>
    /// <param name="nowUtc">When it was stopped.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns><see langword="true"/> if the person had not stopped it before.</returns>
    /// <remarks>
    /// Closes, moves and answers nothing: what the agent owes stays open. Refused for the person's seat and the
    /// facilitator by storage, so the count is zero for them. It ends no process here; the runtime asks the node.
    /// </remarks>
    public async Task<bool> StopAgentAsync(AgentName agent, DateTimeOffset nowUtc, CancellationToken cancellationToken = default) =>
        await _agents.StopAsync(agent, nowUtc, cancellationToken).ConfigureAwait(false) > 0;

    /// <summary>Records that the safe restart holds an agent, until the broker next starts (§14).</summary>
    /// <param name="agent">The agent to hold.</param>
    /// <param name="nowUtc">When it was held.</param>
    /// <param name="run">The run of the broker holding it.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns><see langword="true"/> if nothing held it before.</returns>
    public async Task<bool> HoldAgentAsync(AgentName agent, DateTimeOffset nowUtc, string run, CancellationToken cancellationToken = default) =>
        await _agents.HoldForRestartAsync(agent, nowUtc, run, cancellationToken).ConfigureAwait(false) > 0;

    /// <summary>Ends a person's stop, or a safe restart's hold (§14).</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="reason">Which of the two.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns><see langword="true"/> if that is what held it.</returns>
    public async Task<bool> LiftAgentAsync(AgentName agent, HoldReason reason, CancellationToken cancellationToken = default) =>
        await _agents.LiftAsync(agent, reason, cancellationToken).ConfigureAwait(false) > 0;

    /// <summary>Records that a person accepted a statement of what an agent owns (§10.2).</summary>
    /// <param name="agent">Whose line it is.</param>
    /// <param name="acceptance">What was agreed, and how they arrived at it.</param>
    /// <param name="nowUtc">When it was accepted.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>Whether it was recorded, and what peers read now beside it.</returns>
    /// <remarks>
    /// <para>
    /// <b>It does not write <c>owns</c>.</b> The registry is filled from the attach (§12.3), which carries
    /// the line in the agent's machine's Agents registry; a line accepted there reaches peers when the agent's
    /// adapter attaches again with it, within a minute while it runs (§4.1.2). The record carries what peers
    /// read now, so a surface can say the two differ without keeping a flag.
    /// </para>
    /// <para>
    /// The statement is checked here as well as in storage, because the two answer different
    /// questions: storage refuses what must never be held, and this returns the reason in the words
    /// an operator reads rather than a constraint's name. §9.3's rule is that the invariant lives in
    /// storage; it does not say the only message a person gets should be SQLite's.
    /// </para>
    /// </remarks>
    public async Task<OwnershipRecord> RecordOwnershipAsync(
        AgentName agent,
        OwnershipAcceptance acceptance,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(acceptance);

        // A person's call never records the machine's decision (SPEC.md §10.2): the facilitator records
        // `automatic` itself, below this surface, and a surface that could send it would let a person's edit
        // read as the agent's untouched words.
        if (acceptance.Source == OwnershipSource.Automatic)
        {
            return new OwnershipRecord(
                Recorded: false,
                "a line is recorded as accepted automatically only by the broker itself. A person accepting " +
                "the agent's words records them as proposed.",
                LiveStatement: null);
        }

        // The person's seat owns no repository, and storage refuses it an `owns` line — so a line accepted for it would read
        // as pending for ever, a promise nothing can keep. The sentence is `ask_again`'s.
        if (PersonSeat.Is(agent))
        {
            return new OwnershipRecord(
                Recorded: false,
                $"'{agent.Value}' is a person's seat, and a person owns no repository to describe.",
                LiveStatement: null);
        }

        if (acceptance.Problem() is { } wrong)
        {
            return new OwnershipRecord(Recorded: false, wrong, LiveStatement: null);
        }

        var (recorded, live) = await _agents
            .RecordOwnershipAsync(agent, acceptance, nowUtc, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (!recorded)
        {
            return new OwnershipRecord(
                Recorded: false,
                $"nothing has registered under '{agent.Value}', so nothing can be addressed to it " +
                "and there is no line to accept. Start it and it registers as it attaches.",
                LiveStatement: null);
        }

        return new OwnershipRecord(Recorded: true, Problem: null, live)
        {
            Pending = !string.Equals(live, acceptance.Statement, StringComparison.Ordinal)
        };
    }

    /// <summary>Withdraws a retirement (§10.2).</summary>
    /// <param name="agent">The agent to reinstate.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns><see langword="true"/> if the registry changed.</returns>
    /// <remarks>The only thing that clears a retirement; registration must not (§14).</remarks>
    public async Task<bool> ReinstateAsync(AgentName agent, CancellationToken cancellationToken = default) =>
        await _agents.ReinstateAsync(agent, cancellationToken).ConfigureAwait(false) > 0;

    /// <summary>Deletes an agent and every conversation it was party to (§10.2).</summary>
    /// <param name="agent">The agent to purge.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>What was destroyed.</returns>
    /// <remarks>
    /// The opposite decision to <see cref="RetireAsync"/> rather than a stronger version of it: retirement
    /// keeps the record and frees nothing, and this frees the name and keeps nothing, including the other
    /// participants' parts of those conversations.
    /// </remarks>
    public async Task<PurgeOutcome> PurgeAsync(AgentName agent, CancellationToken cancellationToken = default) =>
        await _agents.PurgeAsync(agent, cancellationToken: cancellationToken).ConfigureAwait(false);

    /// <summary>Describes every registered agent, whole (§10.2's <c>registry()</c>).</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The stored record of each agent.</returns>
    /// <remarks>
    /// Named apart from <see cref="Broker.ListAgentsAsync"/> because the two differ by exactly what §10.1
    /// withholds from an agent — the workspace, the session handle, the adapter configuration.
    /// </remarks>
    public async Task<IReadOnlyList<AgentRecord>> DescribeRegistryAsync(CancellationToken cancellationToken = default) =>
        await _agents.GetAllAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>Reports what the size cap of rule 8.4 refused (§10.2).</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>One entry per agent and message type that has ever been refused.</returns>
    /// <remarks>No refused text is stored anywhere, so none can be returned.</remarks>
    public async Task<IReadOnlyList<SizeRefusal>> DescribeRefusalsAsync(CancellationToken cancellationToken = default) =>
        await _refusals.GetAllAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>Reports how long messages have been (§10.2).</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The report. Lengths only: the record it reads holds no words.</returns>
    public async Task<MessageLengthReport> DescribeMessageLengthsAsync(CancellationToken cancellationToken = default) =>
        await _lengths.ReadAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>Reports what clarification cost (§10.2).</summary>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The depth distribution and the caps in force.</returns>
    public async Task<ClarifyReport> DescribeClarificationsAsync(CancellationToken cancellationToken = default) =>
        await _clarify.ReadAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>Reports what Results have said (§10.2's <c>results()</c>).</summary>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>Outcomes by responder, blockers by kind, sources, and how conversations closed.</returns>
    /// <remarks>
    /// Names and counts, never text, read from records kept past retention (§9.3). An operator operation
    /// because it reads across every participant at once.
    /// </remarks>
    public async Task<ResultsReport> DescribeResultsAsync(CancellationToken cancellationToken = default) =>
        await _results.ReadAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>Reports the work in front of the person (§10.2's <c>flags()</c>).</summary>
    /// <param name="nowUtc">The instant to measure silence against.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Open exchanges gone quiet or owed by a retired agent, and cycles in conversations still open.</returns>
    /// <remarks>
    /// Nothing ends a piece of work but its participants or its person (§6, §14), so work that stops moving
    /// is shown here, and the person — who can see why — starts the agent, asks it, or closes the conversation.
    /// </remarks>
    public async Task<FlagReport> DescribeFlagsAsync(
        DateTimeOffset nowUtc, CancellationToken cancellationToken = default) =>
        await _flags.ReadAsync(nowUtc, cancellationToken).ConfigureAwait(false);

    /// <summary>Says who is waiting on whom (§10.2's <c>waiting()</c>).</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>One edge per open exchange, waiter first.</returns>
    /// <remarks>
    /// An operator operation because it reads across every exchange at once, which §10.1 withholds from a
    /// participant. Derived from the open set rather than stored, so it cannot go stale.
    /// </remarks>
    public async Task<IReadOnlyList<WaitingEdge>> DescribeWaitingAsync(CancellationToken cancellationToken = default)
    {
        var open = await _exchanges.GetOpenAsync(cancellationToken: cancellationToken).ConfigureAwait(false);

        return [.. open.Select(e => new WaitingEdge(e.Waiting, e.OwedBy, e.Id))];
    }

    /// <summary>Says which conversation an exchange is in now (§10.2's <c>locate_exchange()</c>).</summary>
    /// <param name="exchangeId">The exchange.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The conversation, or <see langword="null"/> when there is no such exchange.</returns>
    /// <remarks>
    /// So a surface can open an exchange a message names (§5.6, a reference). An operator operation because it finds any
    /// exchange in the store by number, across pairs, which §10.1 withholds from a participant.
    /// </remarks>
    public async Task<string?> LocateExchangeAsync(long exchangeId, CancellationToken cancellationToken = default) =>
        await _exchanges.GetConversationOfAsync(exchangeId, cancellationToken).ConfigureAwait(false);

    /// <summary>Finds an exchange by its number, or conversations and messages by words (§10.2's <c>find()</c>).</summary>
    /// <param name="ask">What is looked for.</param>
    /// <param name="cancellationToken">Cancels the read, and stops the scan.</param>
    /// <returns>What there is, where to go on, and how far back was read.</returns>
    /// <exception cref="ArgumentException">Neither a number nor one to eight ordinary words.</exception>
    /// <remarks>
    /// Changes nothing and is recorded nowhere: the record in §5.8 is of what agents read. The time it takes is bounded
    /// (<see cref="FindLimits"/>), because it holds the broker while it reads.
    /// </remarks>
    public async Task<FindPage> FindAsync(FindAsk ask, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ask);

        if (ask.ExchangeId is { } number)
        {
            return await _find.ExchangeAsync(number, cancellationToken).ConfigureAwait(false) is { } line
                ? FindPage.Nothing with { Lines = [line] }
                : FindPage.Nothing;
        }

        var words = ask.Words.Select(HistoryText.AsciiLower).Distinct(StringComparer.Ordinal).ToList();

        if (words.Count is 0 or > FindLimits.Words
            || words.Sum(word => word.Length) > HistoryLimits.WordsCharacters
            || words.Any(word => word.Length == 0 || HistoryText.Unprintable(word)))
        {
            throw new ArgumentException("Ask for an exchange, or for one to eight words of ordinary text.", nameof(ask));
        }

        // The names are read with the first page alone: going on is about older messages.
        var (conversations, more) = ask.Before > 0
            ? ([], 0)
            : await _find.ConversationsAsync(words, cancellationToken).ConfigureAwait(false);

        var (lines, next, back) = await _find.MessagesAsync(
            words, Math.Max(0, ask.Before), ask.Brief ? FindLimits.BriefTime : FindLimits.Time, cancellationToken).ConfigureAwait(false);

        return new FindPage(lines, conversations, more, next, back);
    }

    /// <summary>Emits every message in a conversation and the state of its exchanges (§10.2's <c>export()</c>).</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <param name="latestOnly">Only the newest message each sender wrote in each exchange, its newest Result, and the exchange states.</param>
    /// <returns>The messages, the exchange states, or the record of a destroyed conversation.</returns>
    /// <exception cref="ArgumentException"><paramref name="conversationId"/> is null or empty.</exception>
    /// <remarks>
    /// <para>
    /// The one query that reads across participants, which is exactly why it is here: an adapter that
    /// surfaced it would hand one agent everything two others said to each other.
    /// </para>
    /// <para>
    /// It returns messages rather than envelopes. An envelope marks a participant's words as data inside
    /// another agent's context, and a person reading their own deployment's log is not being asked to obey it.
    /// </para>
    /// </remarks>
    public async Task<ConversationExport> ExportAsync(
        string conversationId, CancellationToken cancellationToken = default, bool latestOnly = false)
    {
        if (latestOnly)
        {
            // A summary: what the Inbox reads of a conversation, and nothing it does not (SPEC.md 10.2).
            var snapshots = await _exchanges.GetSnapshotsAsync(conversationId, cancellationToken).ConfigureAwait(false);
            var latest = await _messages
                .GetLatestOfExchangesAsync(conversationId, snapshots.Select(e => e.ExchangeId), cancellationToken)
                .ConfigureAwait(false);

            return new ConversationExport(latest, snapshots);
        }

        var messages = await _messages.GetConversationAsync(conversationId, cancellationToken).ConfigureAwait(false);
        var exchanges = await _exchanges.GetSnapshotsAsync(conversationId, cancellationToken).ConfigureAwait(false);

        // Asked only when there is nothing else to say: an empty export cannot be told from a store that
        // lost something, and telling those apart is why the record is kept (§14).
        var destroyed = messages.Count == 0
            ? await _conversations.GetDestroyedAsync(conversationId, cancellationToken).ConfigureAwait(false)
            : null;

        // By the reservation and by nothing in any message (§5.7).
        var reserved = await _roadmaps.ReservationOfAsync(conversationId, cancellationToken).ConfigureAwait(false);

        return new ConversationExport(
            messages,
            exchanges,
            destroyed,
            reserved is { } r ? new RoadmapItemRef(r.RoadmapId, r.RoadmapNumber, r.Title, r.ItemNumber, r.Removed) : null,
            await _moves.GetLinksAsync(conversationId, cancellationToken).ConfigureAwait(false),
            await _moves.GetMovesAsync(conversationId, cancellationToken).ConfigureAwait(false),
            await _moves.GetSettledElsewhereAsync(conversationId, cancellationToken).ConfigureAwait(false),
            await _moves.GetWroteElsewhereAsync(conversationId, cancellationToken).ConfigureAwait(false),
            await _history.ReadsInConversationAsync(conversationId, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Lists the project's roadmaps (§10.2's <c>roadmaps()</c>).</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>One summary per roadmap.</returns>
    /// <remarks>
    /// On this side of §10.2 and never on the agent's: no agent reads a roadmap (principle 2.12), and a method here
    /// named like one on <see cref="Broker"/> would be the near-miss the boundary tests exist to refuse.
    /// </remarks>
    public Task<IReadOnlyList<RoadmapSummary>> ListRoadmapsAsync(CancellationToken cancellationToken = default) =>
        _roadmaps.ListAsync(cancellationToken);

    /// <summary>Reads one roadmap whole, with facts about each live item's conversation (§10.2's <c>roadmap(id)</c>).</summary>
    /// <param name="id">The roadmap.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The roadmap, or <see langword="null"/>.</returns>
    /// <remarks>Facts and never a state: the surface derives where an item stands (§5.7).</remarks>
    public Task<Roadmap?> GetRoadmapAsync(long id, CancellationToken cancellationToken = default) =>
        _roadmaps.GetAsync(id, cancellationToken);

    /// <summary>Reads the proposals agents have made (§10.2's <c>proposals(state?)</c>).</summary>
    /// <param name="state">Which to read, or <see langword="null"/> for every state.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The proposals, newest first.</returns>
    public Task<IReadOnlyList<RoadmapProposal>> ListProposalsAsync(
        ProposalState? state, CancellationToken cancellationToken = default) =>
        _roadmaps.ListProposalsAsync(state, cancellationToken);

    /// <summary>Reads the headings of the proposals agents have made, and none of their items (§10.2's <c>proposals</c>).</summary>
    /// <param name="state">Which to read, or <see langword="null"/> for every state.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The proposals, newest first, as headings.</returns>
    public Task<IReadOnlyList<RoadmapProposal>> ListProposalHeadingsAsync(
        ProposalState? state, CancellationToken cancellationToken = default) =>
        _roadmaps.ListProposalHeadingsAsync(state, cancellationToken);

    /// <summary>Counts the proposals agents have made (§10.2's <c>proposal_count</c>).</summary>
    /// <param name="state">Which to count, or <see langword="null"/> for every state.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>How many there are.</returns>
    public Task<int> CountProposalsAsync(ProposalState? state, CancellationToken cancellationToken = default) =>
        _roadmaps.CountProposalsAsync(state, cancellationToken);

    /// <summary>Reads one proposal whole (§10.2's <c>proposal</c>).</summary>
    /// <param name="id">The proposal.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The proposal, or <see langword="null"/>.</returns>
    public Task<RoadmapProposal?> GetProposalAsync(long id, CancellationToken cancellationToken = default) =>
        _roadmaps.GetProposalAsync(id, cancellationToken);

    /// <summary>Turns a proposal into a roadmap, or a revision of one (§10.2's <c>confirm_proposal</c>).</summary>
    /// <param name="id">The proposal.</param>
    /// <param name="content">The person's final content.</param>
    /// <param name="targetRoadmap">The roadmap it revises, or <see langword="null"/> for a new one.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <param name="targetRevision">
    /// The revision of that roadmap the person was shown: required with a target, and refused when it has moved.
    /// </param>
    /// <returns>What it came to.</returns>
    /// <remarks>
    /// Where a roadmap comes to exist. Only this and <see cref="EditRoadmapAsync"/> write one, and both are a
    /// person's act: there is no agent route to either (principle 2.12).
    /// </remarks>
    public Task<RoadmapChange> ConfirmProposalAsync(
        long id,
        RoadmapContent content,
        long? targetRoadmap,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default,
        int? targetRevision = null) =>
        _roadmaps.ConfirmAsync(
            id, content, targetRoadmap, nowUtc, cancellationToken: cancellationToken, expectedRevision: targetRevision);

    /// <summary>Declines a waiting proposal (§10.2's <c>decline_proposal</c>).</summary>
    /// <param name="id">The proposal.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>What it came to.</returns>
    public Task<RoadmapChange> DeclineProposalAsync(
        long id, DateTimeOffset nowUtc, CancellationToken cancellationToken = default) =>
        _roadmaps.DeclineAsync(id, nowUtc, cancellationToken: cancellationToken);

    /// <summary>Changes a confirmed roadmap (§10.2's <c>edit_roadmap</c>).</summary>
    /// <param name="id">The roadmap.</param>
    /// <param name="revision">The revision the caller read.</param>
    /// <param name="content">The final content.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>What it came to.</returns>
    public Task<RoadmapChange> EditRoadmapAsync(
        long id,
        int revision,
        RoadmapContent content,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default) =>
        _roadmaps.EditAsync(id, revision, content, nowUtc, cancellationToken: cancellationToken);

    /// <summary>Lists the roadmaps the person archived (§10.2's <c>roadmaps(archived)</c>).</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>One summary per archived roadmap.</returns>
    public Task<IReadOnlyList<RoadmapSummary>> ListArchivedRoadmapsAsync(CancellationToken cancellationToken = default) =>
        _roadmaps.ListArchivedAsync(cancellationToken);

    /// <summary>Archives a roadmap (§10.2's <c>archive_roadmap</c>).</summary>
    /// <param name="id">The roadmap.</param>
    /// <param name="revision">The revision the caller read.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>What it came to.</returns>
    /// <remarks>A person's act, as every change to a roadmap is: no agent route reaches it (principle 2.12).</remarks>
    public Task<RoadmapChange> ArchiveRoadmapAsync(
        long id, int revision, DateTimeOffset nowUtc, CancellationToken cancellationToken = default) =>
        _roadmaps.ArchiveAsync(id, revision, nowUtc, cancellationToken: cancellationToken);

    /// <summary>Restores an archived roadmap (§10.2's <c>restore_roadmap</c>).</summary>
    /// <param name="id">The roadmap.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>What it came to.</returns>
    public Task<RoadmapChange> RestoreRoadmapAsync(long id, CancellationToken cancellationToken = default) =>
        _roadmaps.RestoreAsync(id, cancellationToken: cancellationToken);

    /// <summary>Deletes an archived roadmap for good (§10.2's <c>delete_roadmap</c>).</summary>
    /// <param name="id">The roadmap.</param>
    /// <param name="revision">The revision the caller read.</param>
    /// <param name="confirmTitle">The roadmap's title as the person typed it.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>What it came to.</returns>
    /// <remarks>Keeps every conversation its items began; only the roadmap, its items and its check records go.</remarks>
    public Task<RoadmapChange> DeleteRoadmapAsync(
        long id,
        int revision,
        string confirmTitle,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default) =>
        _roadmaps.DeleteAsync(id, revision, confirmTitle, nowUtc, cancellationToken: cancellationToken);

    /// <summary>Lists conversations, most recent activity first (§10.2's <c>conversations()</c>).</summary>
    /// <param name="participant">Restrict to conversations this participant is party to, or null for all.</param>
    /// <param name="sinceUtc">Only those last active at or after this instant, if given.</param>
    /// <param name="untilUtc">Only those last active at or before this instant, if given.</param>
    /// <param name="limit">How many to return.</param>
    /// <param name="beforeLastActivityUtc">Resume point: only those last active strictly before it.</param>
    /// <param name="beforeId">The identifier at that resume point, breaking ties on the instant.</param>
    /// <param name="includeArchived">Whether to list archived conversations as well.</param>
    /// <param name="omitAgentOnly">Whether to leave out the conversations the person is not in (<see cref="ConversationSummary.AgentOnly"/>).</param>
    /// <param name="among">Restrict to these conversations, or null for all.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>One page of summaries.</returns>
    public async Task<IReadOnlyList<ConversationSummary>> ListConversationsAsync(
        AgentName? participant = null,
        DateTimeOffset? sinceUtc = null,
        DateTimeOffset? untilUtc = null,
        int limit = 50,
        DateTimeOffset? beforeLastActivityUtc = null,
        string? beforeId = null,
        bool includeArchived = false,
        bool omitAgentOnly = false,
        IReadOnlyCollection<string>? among = null,
        CancellationToken cancellationToken = default) =>
        await _conversations.ListAsync(
            participant, sinceUtc, untilUtc, limit, beforeLastActivityUtc, beforeId, includeArchived,
            omitAgentOnly, among, cancellationToken).ConfigureAwait(false);

    /// <summary>Counts what a listing with the same filters left out, over every page of it.</summary>
    /// <param name="participant">Restrict to conversations this participant is party to, or null for all.</param>
    /// <param name="sinceUtc">Only those last active at or after this instant, if given.</param>
    /// <param name="untilUtc">Only those last active at or before this instant, if given.</param>
    /// <param name="includeArchived">Whether the listing showed archived conversations.</param>
    /// <param name="omitAgentOnly">Whether the listing left out the conversations the person is not in (<see cref="ConversationSummary.AgentOnly"/>).</param>
    /// <param name="among">Restrict to these conversations, or null for all.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>How many were left out, of which kind, and how many of them hold an open exchange.</returns>
    public async Task<ConversationsOmitted> CountOmittedConversationsAsync(
        AgentName? participant = null,
        DateTimeOffset? sinceUtc = null,
        DateTimeOffset? untilUtc = null,
        bool includeArchived = false,
        bool omitAgentOnly = false,
        IReadOnlyCollection<string>? among = null,
        CancellationToken cancellationToken = default) =>
        await _conversations.CountOmittedAsync(
            participant, sinceUtc, untilUtc, includeArchived, omitAgentOnly, among, cancellationToken).ConfigureAwait(false);

    /// <summary>Says which conversations agents are at work on, and which wait on the person (SPEC.md §11.6).</summary>
    /// <param name="agents">Every agent of the project, as the broker knows it now.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Both, over every conversation, archived ones too.</returns>
    /// <remarks>Two reads, however many conversations there are: the open exchanges, and where the exchanges that links name are.</remarks>
    public async Task<ConversationsAtWork> DescribeWorkAsync(
        IReadOnlyList<AgentAtWork> agents, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(agents);

        var open = await _exchanges.GetOpenWorkAsync(cancellationToken).ConfigureAwait(false);
        var named = agents.SelectMany(agent => agent.Links).Select(ConversationWork.ExchangeOf).OfType<long>().Distinct().ToList();
        var where = await _exchanges.GetConversationsOfAsync(named, cancellationToken).ConfigureAwait(false);

        return new ConversationsAtWork(
            ConversationWork.Of(agents, HeldRequest.Of(open), number => where.GetValueOrDefault(number))
                .GroupBy(place => place.Conversation, StringComparer.Ordinal)
                .ToDictionary(
                    places => places.Key,
                    IReadOnlyList<AgentName> (places) =>
                        [.. places.Select(place => place.Agent).Distinct().OrderBy(agent => agent.Value, StringComparer.Ordinal)],
                    StringComparer.Ordinal),
            open.Where(work => PersonSeat.Is(work.OwedBy)).Select(work => work.Conversation).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>Archives conversations, leaving those an agent is at work on (§10.2's <c>archive</c>).</summary>
    /// <param name="named">The conversations, or null for every listed one that holds no open exchange.</param>
    /// <param name="agents">Every agent of the project, as the broker knows it now.</param>
    /// <param name="nowUtc">The current instant.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>What it came to.</returns>
    /// <remarks>
    /// Decided here, as it archives, and never from what a surface last showed. An agent whose turns nobody reports, such as one opened
    /// outside Parley, is no evidence of work and holds nothing back.
    /// </remarks>
    public async Task<ArchiveOutcome> ArchiveConversationsAsync(
        IReadOnlyCollection<string>? named,
        IReadOnlyList<AgentAtWork> agents,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        var asked = named?.ToHashSet(StringComparer.Ordinal);
        var work = await DescribeWorkAsync(agents, cancellationToken).ConfigureAwait(false);
        var found = await _conversations.GetToArchiveAsync(asked, cancellationToken).ConfigureAwait(false);

        var left = new List<ConversationLeft>();
        var go = new List<(string Id, bool AgentOnly)>();

        foreach (var conversation in found)
        {
            if (work.Working.TryGetValue(conversation.Id, out var working))
            {
                left.Add(new ConversationLeft(conversation.Id, working));
            }
            else
            {
                go.Add(conversation);
            }
        }

        var archived = await _conversations.ArchiveAsync([.. go.Select(c => c.Id)], nowUtc, cancellationToken).ConfigureAwait(false);

        return new ArchiveOutcome(archived, go.Count(c => c.AgentOnly), (asked?.Count ?? found.Count) - found.Count, left);
    }

    /// <summary>Puts a conversation out of the ordinary listing, or brings it back (§10.2).</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="archived">Whether it should be archived.</param>
    /// <param name="nowUtc">The current instant.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>Whether anything changed.</returns>
    /// <exception cref="ArgumentException"><paramref name="conversationId"/> is null or empty.</exception>
    /// <remarks>
    /// Filing, not muting: delivery is unchanged and no participant is told. A message arriving into an
    /// archived conversation does not un-archive it, because that would let any participant reverse a
    /// person's decision by sending something.
    /// </remarks>
    public async Task<bool> SetConversationArchivedAsync(
        string conversationId,
        bool archived,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        return await _conversations.SetArchivedAsync(
            conversationId, archived, nowUtc, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Destroys a conversation and everything belonging to it (§10.2, §14).</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="nowUtc">The current instant, recorded on what is left.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>What was destroyed, per table.</returns>
    /// <exception cref="ArgumentException"><paramref name="conversationId"/> is null or empty.</exception>
    /// <remarks>
    /// <b>An open exchange inside it is not closed: it ceases to exist</b>, so a participant waiting on it
    /// is never told anything at all — not a Result, not the <c>closed</c> Result a person's close would
    /// send. Closing first and destroying afterwards is how a person ends work and removes its record
    /// without leaving anybody waiting (§14).
    /// </remarks>
    public async Task<DestroyOutcome> DestroyConversationAsync(
        string conversationId,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        return await _conversations.DestroyAsync(conversationId, nowUtc, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Applies the retention policy of §9.4 now (§10.2's <c>prune()</c>).</summary>
    /// <param name="policy">The policy to apply.</param>
    /// <param name="nowUtc">The instant to measure ages against.</param>
    /// <param name="cancellationToken">Cancels the pass.</param>
    /// <returns>What was removed, and what the floor held back.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="policy"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="policy"/> is unusable.</exception>
    /// <remarks>
    /// Takes the policy rather than holding one, so the caller has decided which numbers are in force and
    /// can report them.
    /// </remarks>
    public async Task<PruneResult> PruneAsync(
        RetentionPolicy policy,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default) =>
        await _pruner.PruneAsync(policy, nowUtc, cancellationToken).ConfigureAwait(false);
}
