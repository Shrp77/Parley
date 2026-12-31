namespace Parley.Core;

/// <summary>
/// What a conforming broker exposes to an operator console. Broker V1.
/// </summary>
/// <remarks>
/// <para>
/// This is the declaration of SPEC.md §10.2, and it is the capability list rather than a
/// description of one. A list in prose beside an interface is a second copy that drifts the
/// moment somebody adds a method; anything reading this already knows what a broker must do, and
/// the compiler fails whoever does not implement it.
/// </para>
/// <para>
/// <b>Clients adapt to the broker, not the broker to its clients.</b> What a console may do is
/// what this says and not what it happens to find on the far end. There are many clients and one
/// store, and a broker that bent to each of them would be several contracts wearing one name —
/// with the disagreement surfacing as one console showing something no other client can see.
/// <see cref="ImplementsAsync"/> is asked first for that reason: a contract whose version cannot
/// be discovered is one nobody can rely on, and without it a client cannot tell a broker of the
/// wrong version from one that is switched off.
/// </para>
/// <para>
/// <b>It carries no agent operation, and never will.</b> §10.1's surface is a different type for
/// a different caller; the two are kept apart structurally rather than by naming, because the
/// naming convention is what §10.2 opens by admitting is thin.
/// </para>
/// <para>
/// Declared here, in the domain project, because it is the one place a client and a server can
/// both see and it drags in nothing: no transport, no storage, no I/O. An implementation over
/// gRPC and an implementation over anything else are both implementations of this.
/// </para>
/// </remarks>
public interface IParleyBrokerClient
{
    /// <summary>Which protocol this broker speaks, which build it is, whether its store has the shape that build expects, and which agents its process runs.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>What the broker said about itself; the protocol is rendered as <see cref="ProtocolVersion"/> renders one.</returns>
    Task<BrokerIdentity> ImplementsAsync(CancellationToken cancellationToken = default);

    /// <summary>The whole registry, including the workspace each agent works in.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Every registered agent.</returns>
    /// <remarks>
    /// Returns <see cref="AgentRecord"/> and not <see cref="AgentSummary"/>. The two differ by
    /// exactly what §10.1 withholds from an agent, which is why this operation is named
    /// <c>registry</c> in the document rather than <c>agents</c>.
    /// </remarks>
    Task<IReadOnlyList<AgentRecord>> RegistryAsync(CancellationToken cancellationToken = default);

    /// <summary>Which conversations this broker holds, most recent activity first.</summary>
    /// <param name="participant">Restrict to conversations this agent is party to, or null for all.</param>
    /// <param name="sinceUtc">Only those active at or after this instant, if given.</param>
    /// <param name="untilUtc">Only those active at or before this instant, if given.</param>
    /// <param name="pageToken">Where to resume, or null for the first page.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>One page of summaries, and the token for the next.</returns>
    /// <remarks>
    /// Exists because <see cref="ExportAsync"/> takes an identifier nothing else produces. The
    /// identifier is opaque and chosen by an agent (§5.0), so a person does not know one and
    /// cannot guess it.
    /// </remarks>
    /// <param name="includeArchived">
    /// Whether to list archived conversations as well. False omits them and reports how many were
    /// omitted, because an archived conversation goes on receiving messages.
    /// </param>
    /// <param name="omitAgentOnly">
    /// Whether to leave out, and count, the conversations the person is not in (<see cref="ConversationSummary.AgentOnly"/>).
    /// </param>
    /// <param name="onlyWorkedOn">Whether to list only the conversations an agent is at work on (SPEC.md §11.6), across every page.</param>
    /// <param name="workingElsewhere">As <see cref="ArchiveChoice.WorkingElsewhere"/>.</param>
    Task<ConversationPage> ConversationsAsync(
        AgentName? participant = null,
        DateTimeOffset? sinceUtc = null,
        DateTimeOffset? untilUtc = null,
        string? pageToken = null,
        bool includeArchived = false,
        bool omitAgentOnly = false,
        bool onlyWorkedOn = false,
        IReadOnlyCollection<AgentName>? workingElsewhere = null,
        CancellationToken cancellationToken = default);

    /// <summary>Every message in a conversation, and the state of every exchange they belong to.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <param name="latestOnly">Only the newest message each sender wrote in each exchange and its newest Result, and the exchange states, for a
    /// surface that summarises a conversation and would otherwise hold the broker for every payload in it.</param>
    /// <returns>The messages and the exchange states, read at one instant.</returns>
    Task<ConversationExport> ExportAsync(
        string conversationId, CancellationToken cancellationToken = default, bool latestOnly = false);

    /// <summary>Who is waiting on whom.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>One edge per agent waiting on another.</returns>
    /// <remarks>
    /// So that an operator can see a discussion nobody is going to finish. Reads across pairs,
    /// which is what makes it an operator operation. Edges rather than
    /// <see cref="WaitForGraph"/>: that type answers whether a new question would close a cycle
    /// and is never read back, which is right for its purpose and useless for showing somebody
    /// what is stuck.
    /// </remarks>
    Task<IReadOnlyList<WaitingEdge>> WaitingAsync(CancellationToken cancellationToken = default);

    /// <summary>Says which conversation an exchange is in now (§10.2 <c>locate_exchange()</c>).</summary>
    /// <param name="exchangeId">The exchange, by number.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The conversation, or <see langword="null"/> when the store has no such exchange.</returns>
    /// <remarks>
    /// So a surface can open an exchange a message names (§5.6). Finds any exchange by number, whoever is on it, which is
    /// what makes it an operator operation.
    /// </remarks>
    Task<string?> LocateExchangeAsync(long exchangeId, CancellationToken cancellationToken = default);

    /// <summary>Finds an exchange by its number, or conversations and messages by words (§10.2 <c>find()</c>).</summary>
    /// <param name="ask">What is looked for.</param>
    /// <param name="cancellationToken">Cancels the call, and stops the scan.</param>
    /// <returns>What this project has, and how far back it was read.</returns>
    /// <remarks>
    /// It changes nothing and is recorded nowhere. Finds whoever's exchange it is, which is what makes it an operator
    /// operation; an agent has a search of its own (§10.1), which is recorded.
    /// </remarks>
    Task<FindPage> FindAsync(FindAsk ask, CancellationToken cancellationToken = default);

    /// <summary>What the size cap refused, per agent and message type.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The counts.</returns>
    Task<IReadOnlyList<SizeRefusal>> RefusalsAsync(CancellationToken cancellationToken = default);

    /// <summary>How long messages have been: overall, by agent and by position in a conversation.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The report.</returns>
    Task<MessageLengthReport> MessageLengthsAsync(CancellationToken cancellationToken = default);

    /// <summary>What clarification actually cost.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The report.</returns>
    Task<ClarifyReport> ClarificationsAsync(CancellationToken cancellationToken = default);

    /// <summary>What Results have said: outcomes by responder, blockers by kind, sources, and closures.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The report.</returns>
    Task<ResultsReport> ResultsAsync(CancellationToken cancellationToken = default);

    /// <summary>Work in front of the person: open exchanges gone quiet or owed by a retired agent, and cycles.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The flags, derived at the moment of reading.</returns>
    /// <remarks>
    /// Nothing ends a piece of work but its participants or its person (§6, §14), so an exchange
    /// that stops moving is shown here for the person to act on.
    /// </remarks>
    Task<FlagReport> FlagsAsync(CancellationToken cancellationToken = default);

    /// <summary>Withdraw an agent, so nothing routes to it and it is not listed.</summary>
    /// <param name="agent">Who to retire.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether anything changed.</returns>
    Task<bool> RetireAsync(AgentName agent, CancellationToken cancellationToken = default);

    /// <summary>Withdraw a retirement.</summary>
    /// <param name="agent">Who to reinstate.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether anything changed.</returns>
    Task<bool> ReinstateAsync(AgentName agent, CancellationToken cancellationToken = default);

    /// <summary>Record that a person accepted a statement of what an agent owns.</summary>
    /// <param name="agent">Whose line it is.</param>
    /// <param name="acceptance">What was agreed, and how they arrived at it.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether it was recorded, and what peers read now beside what was accepted.</returns>
    /// <remarks>
    /// <b>It does not write the registry's <c>owns</c>.</b> That is filled from the launch
    /// environment when the agent attaches (§12.3), so an accepted line takes effect on the agent's
    /// next start and this returns both halves so a surface can say the two differ. No operation
    /// accepts an <c>owns</c> line from the agent it describes, and this one records a person's
    /// decision rather than making one.
    /// </remarks>
    Task<OwnershipRecord> RecordOwnershipAsync(
        AgentName agent, OwnershipAcceptance acceptance, CancellationToken cancellationToken = default);

    /// <summary>The Auto Accept switch, and every agent's latest question from Parley (§10.2 <c>facilitation</c>).</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>What a person reviews ownership from.</returns>
    Task<FacilitationReport> FacilitationAsync(CancellationToken cancellationToken = default);

    /// <summary>Turn the project's Auto Accept switch on or off (§10.2 <c>set_auto_accept</c>).</summary>
    /// <param name="on">Whether answers become lines with no person involved.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The switch as now set.</returns>
    Task<bool> SetAutoAcceptAsync(bool on, CancellationToken cancellationToken = default);

    /// <summary>Have Parley ask an agent what it owns, as a new question (§10.2 <c>ask_again</c>).</summary>
    /// <param name="agent">Who to ask.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether it was asked, and why not.</returns>
    /// <remarks>Needs no seat: Parley sends it, not the person.</remarks>
    Task<FacilitationAction> AskAgainAsync(AgentName agent, CancellationToken cancellationToken = default);

    /// <summary>Send a person's reply to an agent that asked Parley something back (§10.2 <c>reply_to_asked_back</c>).</summary>
    /// <param name="agent">The agent that asked back.</param>
    /// <param name="text">The person's words, recorded as theirs.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether it was sent, and why not.</returns>
    Task<FacilitationAction> ReplyToAskedBackAsync(
        AgentName agent, string text, CancellationToken cancellationToken = default);

    /// <summary>Discard an answer waiting for a person (§10.2 <c>discard_answer</c>).</summary>
    /// <param name="agent">Whose answer.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether it was discarded, and why not.</returns>
    Task<FacilitationAction> DiscardAnswerAsync(AgentName agent, CancellationToken cancellationToken = default);

    /// <summary>Delete an agent and every conversation it was party to.</summary>
    /// <param name="agent">Who to purge.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>What was destroyed.</returns>
    /// <remarks>
    /// Destroys its peers' side of those conversations too, and cannot be undone. A client that
    /// offers this without first saying what it will destroy has offered the wrong thing.
    /// </remarks>
    Task<PurgeOutcome> PurgeAsync(AgentName agent, CancellationToken cancellationToken = default);

    /// <summary>Close a conversation regardless of its participants' votes.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="reason">Why, told to every participant holding open work; or null.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether anything changed.</returns>
    /// <remarks>
    /// How the person ends work (§5.0). Every exchange still open ends <c>closed</c>, and every
    /// participant holding one is sent the broker's <c>closed</c> Result in the same write (§14).
    /// </remarks>
    Task<bool> ForceConcludeAsync(
        string conversationId, string? reason = null, CancellationToken cancellationToken = default);

    /// <summary>Close one open Request the person is a party to, without an answer.</summary>
    /// <param name="exchangeId">The exchange.</param>
    /// <param name="reason">Why, if the person said. The other side is told it.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether this call closed it. It may be closed already, or not the person's.</returns>
    /// <remarks>
    /// Both sides are sent the broker's <c>closed</c> Result in the same write. On a to-do that was the last thing the person
    /// owed or was owed in its conversation, with a poll waiting on them, the close is also their yes to that poll, in the
    /// same write; the conversation closes when that completes the vote (SPEC.md §5.0). Otherwise it stays open.
    /// </remarks>
    Task<bool> CloseRequestAsync(long exchangeId, string? reason = null, CancellationToken cancellationToken = default);

    /// <summary>Opens a new conversation with a parent, sending nothing (SPEC.md §5.0, <c>spin_off</c>).</summary>
    /// <param name="parent">The conversation it comes from.</param>
    /// <param name="child">The new conversation's name.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Why it was refused, or <see langword="null"/> when the link is recorded.</returns>
    /// <remarks>Called before the first Request, so a Request never reaches a spin-off with no link behind it.</remarks>
    Task<string?> SpinOffAsync(string parent, string child, CancellationToken cancellationToken = default);

    /// <summary>Takes back a link whose first Request reached nobody (SPEC.md §5.0, <c>abandon_spin_off</c>).</summary>
    /// <param name="parent">The conversation it came from.</param>
    /// <param name="child">The conversation that was to be started.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether anything was taken back. A child with anything in it is left alone.</returns>
    Task<bool> AbandonSpinOffAsync(string parent, string child, CancellationToken cancellationToken = default);

    /// <summary>Says what moving some exchanges would take, changing nothing (SPEC.md §5.0, <c>preview_move</c>).</summary>
    /// <param name="source">The conversation they are in.</param>
    /// <param name="exchanges">The exchanges picked.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Every exchange that would go, and the files that stay.</returns>
    Task<MovePreview> PreviewMoveAsync(string source, IReadOnlyCollection<long> exchanges, CancellationToken cancellationToken = default);

    /// <summary>Moves whole exchanges to another conversation, all or none (SPEC.md §5.0, <c>move_exchanges</c>).</summary>
    /// <param name="source">The conversation they are in.</param>
    /// <param name="destination">Where they go.</param>
    /// <param name="isNew">Whether the destination must not exist yet, and takes the source as its parent.</param>
    /// <param name="exchanges">Every exchange that goes, as the preview listed them.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>How many moved, or why none did.</returns>
    Task<MoveOutcome> MoveExchangesAsync(
        string source, string destination, bool isNew, IReadOnlyCollection<long> exchanges, CancellationToken cancellationToken = default);

    /// <summary>Apply the retention policy now rather than waiting for the sweep.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>What was removed, and what the floor held back.</returns>
    Task<PruneResult> PruneAsync(CancellationToken cancellationToken = default);

    /// <summary>Put conversations out of the way.</summary>
    /// <param name="choice">Which ones.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>What it came to, and which were left.</returns>
    /// <remarks>
    /// <para>
    /// <b>A conversation an agent is at work on is left</b> (SPEC.md §11.6), and the broker decides that as it archives, not from what the
    /// caller last read. An agent of which nobody can say whether it is at work keeps nothing back.
    /// </para>
    /// <para>
    /// <b>Nothing but the listing changes.</b> Messages are still delivered, exchanges still open
    /// and close, and no agent is told. It is an operator's filing decision, made durable so every
    /// operator and every client sees the same one rather than each keeping its own.
    /// </para>
    /// <para>
    /// <b>A message into an archived conversation does not un-archive it.</b> That was decided
    /// rather than left to fall out: the alternative lets any agent reverse an operator's decision
    /// by sending something, which is the one direction of authority this protocol does not have.
    /// What stops a busy conversation hiding is <see cref="ConversationPage.Omitted"/>,
    /// not the state changing underneath somebody.
    /// </para>
    /// </remarks>
    Task<ArchiveOutcome> ArchiveAsync(ArchiveChoice choice, CancellationToken cancellationToken = default);

    /// <summary>Return an archived conversation to the ordinary listing.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether anything changed.</returns>
    Task<bool> UnarchiveAsync(string conversationId, CancellationToken cancellationToken = default);

    /// <summary>Delete a conversation and everything belonging to it.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>What was destroyed, per table.</returns>
    /// <remarks>
    /// <para>
    /// <b>Every participant's half goes</b>, including peers who did nothing but take part. That
    /// is not collateral being tolerated; it is what deleting a conversation means, since one with
    /// a side removed is a record that misleads whoever reads it next — the argument
    /// <see cref="PurgeOutcome"/> makes about an agent, applied to a narrower subject.
    /// </para>
    /// <para>
    /// <b>An open exchange inside it is not closed: it ceases to exist</b>, so
    /// the agent waiting on it is never told anything at all. That is a different outcome from
    /// every other way an exchange can end and the one an operator is least likely to predict, so
    /// a surface offering this without first naming it has warned nobody.
    /// </para>
    /// </remarks>
    Task<DestroyOutcome> DestroyAsync(
        string conversationId, CancellationToken cancellationToken = default);

    /// <summary>Ask the node that can launch an agent to do so now.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="because">Why, for whoever reads the node's log.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether a node accepted the request.</returns>
    /// <remarks>
    /// <para>
    /// <b>This causes a launch and never a registration.</b> The launched adapter registers the one
    /// agent it attaches, by §12.3's ordinary route and under the identity §13 requires its launch
    /// to fix. Writing a registration here instead would be the forgery §12.3 forbids wearing an
    /// operator's clothes: a registration is a claim that an agent exists and has spoken, and only
    /// the agent can make it.
    /// </para>
    /// <para>
    /// It follows that an agent nothing has ever registered can still be started, because what
    /// makes the role reachable is the node's catalogue rather than the registry. That is the whole
    /// of why enrolling a repository need not leave an agent nobody can reach until somebody opens
    /// that directory by hand.
    /// </para>
    /// </remarks>
    Task<StartAnswer> StartAsync(
        AgentName agent, string because, CancellationToken cancellationToken = default);

    /// <summary>Stop an agent in this project, for as long as the person likes: nothing starts it until they do (SPEC.md §14).</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="because">Why, for whoever reads the node's log.</param>
    /// <param name="now">
    /// Whether to end its process without waiting for the turn it is in, which is lost. Left false, the turn is waited for however
    /// long it runs. Asked again with true, a stop that waits stops waiting.
    /// </param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether it was not stopped before, and what became of its process.</returns>
    /// <remarks>
    /// <para>
    /// Recorded first, then the agent's node is asked to end its process, so a turn that ends and a message that arrives in
    /// between both find the stop. It closes, moves and answers nothing: what the agent owes stays owed.
    /// </para>
    /// <para>
    /// This stops it in one project's store. An agent whose repository is enrolled in several projects is stopped in each by a
    /// surface, through <c>AgentActing</c>.
    /// </para>
    /// </remarks>
    Task<StopResult> StopAsync(
        AgentName agent, string because, bool now = false, CancellationToken cancellationToken = default);

    /// <summary>Asks a machine's node how its memory stands now (SPEC.md §10.2 <c>describe_memory</c>, §11.6).</summary>
    /// <param name="machine">The machine.</param>
    /// <param name="over">How far back its readings go, up to a day.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>What its node said, or null when none is joined from there, it did not answer in time, or what it said has no time.</returns>
    Task<MemoryReport?> DescribeMemoryAsync(string machine, TimeSpan over, CancellationToken cancellationToken = default);

    /// <summary>Has a machine forget what it learnt of a kind of command (SPEC.md §10.2 <c>forget_memory</c>, §11.6).</summary>
    /// <param name="machine">The machine.</param>
    /// <param name="kind">The kind, and the repository it was learnt in.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether it was known, or null when no node is joined from there or it did not answer in time.</returns>
    Task<bool?> ForgetMemoryAsync(string machine, MemoryKind kind, CancellationToken cancellationToken = default);

    /// <summary>Ask the node that started an agent to stop it once its turn is over and start it again.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="because">Why, for whoever reads the node's log.</param>
    /// <param name="now">Whether to end its process without waiting for the turn it is in, which is lost.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether its node was asked, which it is not when nothing runs under the name (a start's to fix), and why its
    /// setup stopped it, when that did.</returns>
    /// <remarks>
    /// The new process reads its launch configuration afresh. Refused for a stopped agent, for one open outside Parley, which belongs
    /// to whoever opened it, and for one whose machine has no node joined, since then nothing holds its process.
    /// </remarks>
    Task<StartAnswer> RestartAsync(
        AgentName agent, string because, bool now = false, CancellationToken cancellationToken = default);

    /// <summary>Take a person's stop back for an agent that still works, so that it goes on (SPEC.md §14).</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>False when it is not stopped or has ended already, which only <see cref="StartAsync"/> brings back.</returns>
    /// <remarks>One whose turn ends as this arrives is started again if work or mail waits for it.</remarks>
    Task<bool> CarryOnAsync(AgentName agent, CancellationToken cancellationToken = default);

    /// <summary>Ask the node on an agent's machine to end a process a node that is gone left running (SPEC.md §11.1).</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="because">Why, for whoever reads the node's log.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether the node was asked; false when nothing is running under the name.</returns>
    /// <remarks>
    /// <para>
    /// <b>Only for a process left running by a node that is gone</b>: one that presented a launch token no node now holds.
    /// A process opened in somebody's editor has none and is never ended here, and a supervised one is stopped, which
    /// waits for its turn. This does not wait: the process ends with whatever it was doing, which is the cost a person is
    /// told before doing it.
    /// </para>
    /// <para>
    /// Refused for an agent that is not so left, for one whose adapter did not say which process hosts it, and where no
    /// node is joined for its machine.
    /// </para>
    /// </remarks>
    Task<bool> KillAsync(
        AgentName agent, string because, CancellationToken cancellationToken = default);

    /// <summary>Hold an agent for the safe restart of the broker: as a stop, but it ends when the broker next starts (SPEC.md §14).</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether nothing held it before, and what became of its process. A person's stop is left as it is.</returns>
    Task<StopResult> HoldAsync(AgentName agent, CancellationToken cancellationToken = default);

    /// <summary>End the safe restart's hold on an agent, and no other (SPEC.md §14).</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns><see langword="true"/> if it was held for a restart. It is then asked to start if work or mail waits for it.</returns>
    Task<bool> ReleaseAsync(AgentName agent, CancellationToken cancellationToken = default);

    /// <summary>Starts a person's move of an agent's repository: holds it, has it stopped once its turn ends, and watches for it elsewhere (SPEC.md §14).</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether it was started; false when one stands already.</returns>
    /// <remarks>The registry says what it waits for, and when the folder can be moved. It ends by itself once the agent is enrolled from another folder.</remarks>
    Task<bool> StartMoveAsync(AgentName agent, CancellationToken cancellationToken = default);

    /// <summary>Cancels a move, and ends the hold it made. A person's stop stays.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether one stood.</returns>
    Task<bool> CancelMoveAsync(AgentName agent, CancellationToken cancellationToken = default);

    /// <summary>Place a file as the person, into a conversation that exists (SPEC.md §10.2 <c>place_persons_file</c>).</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="name">The name to place it under; characters outside the set become <c>_</c> (§9.5).</param>
    /// <param name="content">The bytes, read to their end.</param>
    /// <param name="cancellationToken">Cancels the call; nothing is left behind.</param>
    /// <returns>What the placement came to.</returns>
    /// <remarks>
    /// The person's, because no agent places as anybody but itself. A file in the location enters only by placement:
    /// one copied into a folder by hand is never listed, so this is how the person hands an agent a file. A placed
    /// file is never changed, so a new version goes under a new name.
    /// </remarks>
    Task<PersonPlacement> PlacePersonsFileAsync(
        string conversationId, string name, Stream content, CancellationToken cancellationToken = default);

    /// <summary>List a page of the file location (SPEC.md §9.5).</summary>
    /// <param name="conversationId">One conversation's files, or <see langword="null"/> for every one.</param>
    /// <param name="pageSize">Files per page; zero or less for the broker's default. The broker bounds it.</param>
    /// <param name="pageToken">The token a previous page returned, or <see langword="null"/> for the first.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The page, and the placement counts per agent.</returns>
    /// <remarks>
    /// Named apart from §10.1's <c>file_list</c>, because the person is given what an agent is not: how many
    /// placements, and how many bytes, each agent has made — the evidence a size limit would be set from.
    /// </remarks>
    Task<SharedFileListing> ListSharedFilesAsync(
        string? conversationId = null,
        int pageSize = 0,
        string? pageToken = null,
        CancellationToken cancellationToken = default);

    /// <summary>Remove files, whichever agent placed them.</summary>
    /// <param name="files">At most <see cref="FileLimits.NamesPerRemoval"/> files.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>What was removed and what was refused.</returns>
    /// <remarks>
    /// The person's, because it removes files other agents placed and no agent may (§9.5). A surface offering this
    /// says which files and how much space before it calls, and takes a deliberate confirmation.
    /// </remarks>
    Task<RemoveFilesOutcome> RemoveFilesAsync(
        IReadOnlyList<FileRef> files, CancellationToken cancellationToken = default);

    /// <summary>Remove every file in the location.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>How many files went, and how much space.</returns>
    /// <remarks>
    /// Named apart from <see cref="PruneAsync"/>, which applies retention to messages and never touches a file. A
    /// surface offering this says how many files and how much space first, and takes the project's name typed back.
    /// </remarks>
    Task<PruneFilesOutcome> PruneFilesAsync(CancellationToken cancellationToken = default);

    /// <summary>Say where the location, a conversation's folder or a file is, on the broker's machine.</summary>
    /// <param name="conversationId">The conversation, or <see langword="null"/>.</param>
    /// <param name="name">The file, or <see langword="null"/> for a folder.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The machine and path, or why there is none.</returns>
    /// <remarks>
    /// What lets a surface open a file: on the broker's machine it launches the file in place, and anywhere else it reads
    /// the file through <see cref="ReadSharedFileAsync"/> and opens a checked copy, since a placed file never changes
    /// (§10.2).
    /// </remarks>
    Task<FileLocationAnswer> DescribeFileLocationAsync(
        string? conversationId = null,
        string? name = null,
        CancellationToken cancellationToken = default);

    /// <summary>Read one conversation's file as the person, recording nothing.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="name">The file.</param>
    /// <param name="expected">The hash the caller expects, or <see langword="null"/>.</param>
    /// <param name="limitBytes">The most this caller will take; a larger file is answered too large with no bytes.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The file and its bytes, or why not.</returns>
    /// <remarks>
    /// What lets a surface show an image wherever it runs, the broker's machine or the end of a tunnel (§9.5). Unlike an
    /// agent's fetch it records nothing: viewing is not an act on the deployment.
    /// </remarks>
    Task<SharedFileRead> ReadSharedFileAsync(
        string conversationId,
        string name,
        ContentHash? expected,
        long limitBytes,
        CancellationToken cancellationToken = default);

    /// <summary>List what sweeps of the file location found and could not leave as it was.</summary>
    /// <param name="includeDismissed">Whether to include the problems the person dismissed.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The problems, those waiting first, and where the quarantine directory is.</returns>
    /// <remarks>
    /// The person's alone (SPEC.md §9.5): a file moved to quarantine and an entry a sweep could not read, move or delete are nobody's
    /// message. A surface shows how many are waiting wherever the person is, and draws each path as somebody else's text,
    /// because what was put on disk by something other than Parley was never checked.
    /// </remarks>
    Task<FileProblemsReport> ListFileProblemsAsync(bool includeDismissed = false, CancellationToken cancellationToken = default);

    /// <summary>Dismiss a problem the person has seen.</summary>
    /// <param name="id">The problem.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns><see langword="true"/> when a waiting problem was dismissed.</returns>
    /// <remarks>Deletes nothing on disk: a quarantined file stays for the person to look at or delete.</remarks>
    Task<bool> DismissFileProblemAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>List the project's roadmaps.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>One summary per roadmap.</returns>
    /// <remarks>
    /// The list a person reaches roadmaps from (SPEC.md §5.7). Named apart from nothing on the agent side,
    /// because no agent operation reads a roadmap and none may be added (principle 2.12).
    /// </remarks>
    Task<IReadOnlyList<RoadmapSummary>> RoadmapsAsync(CancellationToken cancellationToken = default);

    /// <summary>Read one roadmap whole.</summary>
    /// <param name="id">The roadmap.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The roadmap, or <see langword="null"/> when there is none by that identifier.</returns>
    /// <remarks>
    /// <b>Facts and never states.</b> Each live item carries <see cref="ItemFacts"/>, which a surface turns into
    /// where the item stands, so that a view costs this read, the wait-for edges and the registry however many
    /// items there are, and so that no state is stored for a second reader to disagree with.
    /// </remarks>
    Task<Roadmap?> RoadmapAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Read the project's coordinator (SPEC.md §10.2 <c>coordinator</c>).</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The agent, or <see langword="null"/> when none is named.</returns>
    Task<AgentName?> CoordinatorAsync(CancellationToken cancellationToken = default);

    /// <summary>Name the project's coordinator, or clear it (SPEC.md §10.2 <c>set_coordinator</c>).</summary>
    /// <param name="agent">The agent, or <see langword="null"/> to clear.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Why it was refused, in a sentence, or <see langword="null"/>.</returns>
    /// <remarks>The coordinator gains nothing an agent lacks: only the merge Request reaches it (§5.7).</remarks>
    Task<string?> SetCoordinatorAsync(AgentName? agent, CancellationToken cancellationToken = default);

    /// <summary>Record a roadmap check the person just sent (SPEC.md §10.2 <c>begin_roadmap_check</c>).</summary>
    /// <param name="roadmapId">The roadmap asked about.</param>
    /// <param name="conversationId">The conversation the check's Requests went to.</param>
    /// <param name="merge">Whether the coordinator merges the answers.</param>
    /// <param name="opening">The merge's words the person was shown; <see langword="null"/> when the merge is off.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>How the check stands, and why it was refused if it was.</returns>
    Task<RoadmapCheckOutcome> BeginRoadmapCheckAsync(
        long roadmapId, string conversationId, bool merge, string? opening, CancellationToken cancellationToken = default);

    /// <summary>Send a check's merge now, with the answers that are in (SPEC.md §10.2 <c>merge_check_now</c>).</summary>
    /// <param name="conversationId">The check's conversation.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>How the check stands, and why nothing was sent if it was not.</returns>
    Task<RoadmapCheckOutcome> MergeCheckNowAsync(string conversationId, CancellationToken cancellationToken = default);

    /// <summary>Read how a roadmap check stands (SPEC.md §10.2 <c>roadmap_check</c>).</summary>
    /// <param name="conversationId">The check's conversation.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The check, or <see langword="null"/> when that conversation holds none.</returns>
    Task<RoadmapCheck?> RoadmapCheckAsync(string conversationId, CancellationToken cancellationToken = default);

    /// <summary>Read every check the person sent about a roadmap, newest first (SPEC.md §10.2 <c>roadmap_checks</c>).</summary>
    /// <param name="roadmapId">The roadmap.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The checks, from the broker's record and never found by a conversation's name.</returns>
    Task<IReadOnlyList<RoadmapCheck>> RoadmapChecksAsync(long roadmapId, CancellationToken cancellationToken = default);

    /// <summary>Read the proposals agents have made.</summary>
    /// <param name="state">Which to read; waiting ones by default, and <see langword="null"/> for every state.</param>
    /// <param name="headings">
    /// Whether to read headings only: each title cut to <see cref="RoadmapProposal.HeadingLength"/>, its item count, and
    /// no items.
    /// </param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The proposals, newest first.</returns>
    /// <remarks>
    /// Headings are what a count, a list or a refresh reads: roadmap text has no bound, so whole proposals are as large as
    /// an agent makes them, and a heading is small whatever it wrote. <see cref="ProposalAsync"/> reads one whole.
    /// </remarks>
    Task<IReadOnlyList<RoadmapProposal>> ProposalsAsync(
        ProposalState? state = ProposalState.Waiting, bool headings = false, CancellationToken cancellationToken = default);

    /// <summary>Count the proposals agents have made.</summary>
    /// <param name="state">Which to count; waiting ones by default, and <see langword="null"/> for every state.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>How many there are.</returns>
    /// <remarks>
    /// Reads no proposal, because nothing bounds how many an agent makes and a count is read on every refresh. A list of
    /// headings carries the newest <see cref="RoadmapProposal.HeadingLimit"/>; this says how many there are in all.
    /// </remarks>
    Task<int> ProposalCountAsync(ProposalState? state = ProposalState.Waiting, CancellationToken cancellationToken = default);

    /// <summary>Read one proposal whole, in whatever state it is.</summary>
    /// <param name="id">The proposal.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The proposal, or <see langword="null"/> when there is none by that identifier.</returns>
    Task<RoadmapProposal?> ProposalAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Turn a proposal into a roadmap, or a revision of one.</summary>
    /// <param name="id">The proposal.</param>
    /// <param name="content">The person's final content, which may be the proposal's own.</param>
    /// <param name="targetRoadmap">The roadmap it revises, or <see langword="null"/> for a new one.</param>
    /// <param name="targetRevision">The revision of that roadmap the person was shown; required with a target.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>What it came to, with a sentence when it was refused.</returns>
    /// <remarks>
    /// Validates the whole content (<see cref="RoadmapRules"/>), and records whether it was confirmed as proposed
    /// or edited by comparing it with the stored proposal — never from a flag the caller passes, which would be
    /// right only as often as somebody remembered to set it. A revision is refused when the roadmap has moved past the
    /// revision shown, as an edit is, so a revision never replaces items another surface saved meanwhile.
    /// </remarks>
    Task<RoadmapChange> ConfirmProposalAsync(
        long id,
        RoadmapContent content,
        long? targetRoadmap,
        int? targetRevision,
        CancellationToken cancellationToken = default);

    /// <summary>Decline a waiting proposal.</summary>
    /// <param name="id">The proposal.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>What it came to.</returns>
    Task<RoadmapChange> DeclineProposalAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Change a confirmed roadmap: reword, reorder, add or remove items.</summary>
    /// <param name="id">The roadmap.</param>
    /// <param name="revision">The revision the caller read, so two surfaces editing cannot overwrite each other.</param>
    /// <param name="content">The final content.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>What it came to, with a sentence when it was refused.</returns>
    Task<RoadmapChange> EditRoadmapAsync(
        long id, int revision, RoadmapContent content, CancellationToken cancellationToken = default);

    /// <summary>List the roadmaps the person archived (SPEC.md §10.2 <c>roadmaps(archived)</c>).</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>One summary per archived roadmap, each with when it was archived.</returns>
    /// <remarks><see cref="RoadmapsAsync"/> leaves these out, so a proposal is never shown matching one.</remarks>
    Task<IReadOnlyList<RoadmapSummary>> ArchivedRoadmapsAsync(CancellationToken cancellationToken = default);

    /// <summary>Archive a roadmap: take it out of the project's list, changing nothing else (SPEC.md §5.7).</summary>
    /// <param name="id">The roadmap.</param>
    /// <param name="revision">The revision the person read, so a roadmap changed since is not archived unseen.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>What it came to, with a sentence when it was refused.</returns>
    /// <remarks>One act and no typed name, because <see cref="RestoreRoadmapAsync"/> undoes it.</remarks>
    Task<RoadmapChange> ArchiveRoadmapAsync(long id, int revision, CancellationToken cancellationToken = default);

    /// <summary>Restore an archived roadmap to the project's list, exactly as it was.</summary>
    /// <param name="id">The roadmap.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>What it came to, with a sentence when it was refused.</returns>
    Task<RoadmapChange> RestoreRoadmapAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Delete an archived roadmap for good: it and its items, never a conversation (SPEC.md §5.7).</summary>
    /// <param name="id">The roadmap.</param>
    /// <param name="revision">The revision the person read.</param>
    /// <param name="confirmTitle">The roadmap's title as the person typed it.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>What it came to, with a sentence when it was refused.</returns>
    /// <remarks>
    /// The broker compares the typed title as well as the surface, so a surface that forgot its prompt still cannot
    /// delete. Only an archived roadmap is deleted, so a delete always follows a step that could be undone.
    /// </remarks>
    Task<RoadmapChange> DeleteRoadmapAsync(
        long id, int revision, string confirmTitle, CancellationToken cancellationToken = default);
}
