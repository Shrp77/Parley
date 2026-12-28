using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Parley.Core;
using Parley.Store;
using Wire = Parley.Transport;

namespace Parley.Server;

/// <summary>
/// The broker process of SPEC.md §4: one database, one gate, and every attached agent.
/// </summary>
/// <remarks>
/// <para>
/// <b>It owns the only connection.</b> That is the point of the whole architecture rather than
/// a detail of this class. SQLite in WAL mode needs coherent shared memory between every process
/// touching the file, which no network filesystem provides, so a store on a share is corrupt
/// rather than slow — and confining the file to one process is what makes agents on other
/// machines possible at all.
/// </para>
/// <para>
/// <b>One broker per attached agent, sharing that connection.</b>
/// <see cref="Parley.Broker.Broker"/> is bound to the agent it attached for: it holds that name,
/// and its <see cref="Parley.Broker.Broker.StartedUtc"/> is when that agent came up. So the
/// runtime keeps one per attachment and looks it up by name. They all queue behind one gate,
/// because the connection is not thread-safe and the brokers say so in their own remarks.
/// </para>
/// <para>
/// <b>The gate is a real bound on throughput and is the right trade here.</b> Every operation is
/// a handful of indexed queries against a local file, and the alternative — a connection per
/// operation — would mean the in-memory databases the tests use were no longer shared between
/// the units of work that make up one test. The place this stops being right is a deployment
/// whose broker is busy enough to queue, and the shape that fits then is a connection factory,
/// which is a larger change than it looks and not worth making against load nobody has measured.
/// </para>
/// <para>
/// <b>Attachment is a fact about a stream, not a row somebody remembered to write.</b> An agent
/// is here because its <c>Attach</c> stream is open, and it leaves when the stream ends — however
/// it ends. Nothing renews anything, so there is no lease to lapse and no timestamp for a reader
/// to interpret.
/// </para>
/// </remarks>
public sealed partial class BrokerRuntime : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    // Whether the store is being rewritten now, and how many rewrites have started, so a send can tell it waited on one.
    private int _rewriting;
    private long _rewritesStarted;
    private int _agentWorkWaiting;
    private int _gateWaiting;

    // Every attachment for a name, not the latest. SPEC.md §14 treats two windows open on one
    // repository as two sessions for one agent -- `connected` counts them rather than flagging
    // one -- so a map holding only the newest would leave the older window connected, counted,
    // and silent: it holds its own stream and would simply never be written to again.
    //
    // Immutable arrays under AddOrUpdate rather than a lock around a list. Nudging reads this on
    // every write to any inbox, and a reader that had to take a lock would be contending with
    // attach and detach for the privilege of sending a notice that is disposable anyway.
    /// <summary>The token each node said it gave the agent it is starting, and the node connection that said so (SPEC.md §11.7).</summary>
    /// <remarks>
    /// <b>A token goes with the connection that reported it</b> (SPEC.md §11.1; review, lens 1 run C on 5de89187). Kept after
    /// its node left, every process that node started still read as one a node supervises: a sender was told a turn was coming
    /// that no node would give, and a person's kill was refused. The connection, not the machine, is compared, so a node that
    /// rejoined and announced the process again before the old connection's release keeps the token.
    /// </remarks>
    private readonly ConcurrentDictionary<AgentName, (string Token, JoinedNode Node)> _launches = new();

    /// <summary>The last stop (not a restart) asked of each agent: the launch it was asked of and the node connection that took it.</summary>
    /// <remarks>
    /// Read when a node reports a launch of a held agent, so a stop that connection already holds for that process is not asked
    /// twice. A stop given to an earlier connection may have gone with it, so only the current one counts.
    /// </remarks>
    private readonly ConcurrentDictionary<string, (string? Launch, JoinedNode Node)> _stopAsked = new(StringComparer.Ordinal);

    /// <summary>The launch whose going takes its runner's reason with it: the process a person's stop or hold was sent to.</summary>
    /// <remarks>
    /// Taken by that process's release, and only while it is still the agent's current launch; dropped by a restart asked
    /// after it, which keeps the reason until the new process says (SPEC.md §11.6).
    /// </remarks>
    private readonly ConcurrentDictionary<string, string> _forgetWhenGone = new(StringComparer.Ordinal);

    /// <summary>The identity each agent was last registered with, so a command for a node can name the checkout.</summary>
    /// <remarks>
    /// A copy, filled when an agent attaches, is renamed or is read for a node that joins, because a wake is not
    /// asynchronous and must not wait on a read. It is only ever a hint to the node, which falls back to the name.
    /// </remarks>
    private readonly ConcurrentDictionary<AgentName, AgentIdentity> _identities = new();

    private readonly ConcurrentDictionary<string, ImmutableArray<AttachedAgent>> _attached =
        new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, JoinedNode> _nodes =
        new(StringComparer.Ordinal);

    // Set once the host begins stopping (CloseStreams). A session that arrives after that is closed as it is held, so a
    // reattach during the stop cannot hold the host for its whole shutdown timeout. 1 when set; read with Volatile.
    private int _closing;

    // The turns nodes have said are running and not yet said are over (SPEC.md §11.6). In memory on purpose: it is a
    // fact about live connections, like a node being joined, and a broker that has just started holds none — so a
    // restart forgetting them is right by construction, where a column would be false after every crash.
    private readonly ConcurrentDictionary<AgentName, RunningTurn> _turns = new();

    // What each agent's node last said it has running in the background (SPEC.md §11.6), in memory like a running turn.
    private readonly ConcurrentDictionary<AgentName, BackgroundWork> _background = new();

    // Whether each agent's runner can take turns, and why not, as its node said (SPEC.md §11.6), in memory like a running turn.
    private readonly ConcurrentDictionary<AgentName, HeldProblem> _problems = new();
    private readonly ConcurrentDictionary<AgentName, HeldSetup> _setups = new();
    private readonly ConcurrentDictionary<AgentName, HeldWait> _memoryWaits = new();

    // Whose waiting work a person's act took back, until something is asked of the agent again: a node that was away keeps its
    // queue, and says when it is back that the work still waits.
    private readonly ConcurrentDictionary<AgentName, bool> _unwanted = new();

    // Agents that a session somebody opened asked for room for: its command may wait, though no node has said so yet.
    private readonly ConcurrentDictionary<AgentName, bool> _openedAsked = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<RoomReply>> _roomAsked = new(StringComparer.Ordinal);

    // The same for how a machine's memory stands.
    private readonly ConcurrentDictionary<string, TaskCompletionSource<Wire.MemoryAnswer>> _memoryAsked = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<AgentName, TaskCompletionSource> _setupHeard = new();

    // Agents whose setup was wrong when their node left: asked to start at its next join, since it may have been put right, or the
    // node have started again, with nobody here to hear it.
    private readonly ConcurrentDictionary<AgentName, bool> _setupLeft = new();

    // What each agent has said about its own background tasks (feature 043), in memory, keyed by the caller.
    private readonly ConcurrentDictionary<AgentName, DescribedTasks> _described = new();

    /// <summary>What each agent's ended background work was for (SPEC.md §11.6).</summary>
    /// <remarks>Read and changed only under <see cref="_workGate"/>.</remarks>
    private readonly LinkedWorkMemory _linked = new();

    /// <summary>Held to change running turns, background work or its words together with <see cref="_linked"/>, and to read them all.</summary>
    /// <remarks>
    /// So a reader never sees a moment in which a helper is neither running nor ended, or a turn neither running nor over: in that
    /// moment a conversation would read as finished, and could be archived. Nothing is awaited under it.
    /// </remarks>
    private readonly Lock _workGate = new();

    // When the last few turns each agent was heard to end began. A start report slower than its own end (the node's call
    // gave up after its deadline and the broker handled it anyway) carries that same time, and must not leave the agent
    // reading as working until its next report. The same time, never an earlier one: a node's clock may step back, or
    // the agent move to a node whose clock is behind, and an earlier start is then a real turn (review, run 63).
    private readonly ConcurrentDictionary<AgentName, DateTimeOffset[]> _lastEnded = new();

    /// <summary>The silent participants each closure poll has already asked again, keyed by poll.</summary>
    /// <remarks>
    /// In memory, for the reason the pending mark is: a restart forgets, and the worst that costs is one more ask.
    /// Never pruned, because an entry is three short strings and one exists only for a participant that went silent
    /// on a poll it was asked — a count bounded by the conversations that ever stalled on a vote.
    /// </remarks>
    private readonly ConcurrentDictionary<string, byte> _askedAgain = new(StringComparer.Ordinal);

    /// <summary>Asks again, once a poll, each participant a conversation now waits on for nothing but a vote (§5.0).</summary>
    /// <param name="conversationId">The conversation that just moved, or <see langword="null"/> for none.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <param name="agentsOnly">
    /// Whether to leave the person out: after a withdrawal, which tells them nothing (SPEC.md §5.6). Their one ask in the
    /// poll is left unspent, for whatever moves the conversation next.
    /// </param>
    /// <returns>A task that completes when each has been woken.</returns>
    /// <remarks>
    /// Shared by every operation that can close the last work a poll waited behind: an agent's Result, its closing note or
    /// withdrawal, a vote, and the person's Close on their last to-do, which is their yes as Mark done is (exchange #251).
    /// The bound and its reasons are <see cref="TryAskAgain"/>'s.
    /// </remarks>
    public async Task WakeSilentVotersAsync(
        string? conversationId, CancellationToken cancellationToken = default, bool agentsOnly = false)
    {
        if (string.IsNullOrEmpty(conversationId))
        {
            return;
        }

        var silent = await UseConnectionAsync(
            async (connection, _, ct) => await new ConversationRepository(connection)
                .GetSilentVotersAsync(conversationId, ct).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);

        foreach (var (voter, polled) in silent)
        {
            if (agentsOnly && PersonSeat.Is(voter))
            {
                continue;
            }

            if (TryAskAgain(conversationId, voter, polled))
            {
                await NudgeAsync(voter, cancellationToken).ConfigureAwait(false);
                _ = RequestAttentionForMail(voter, "a conversation it is in is waiting only on its vote");
            }
        }
    }

    /// <summary>As <see cref="WakeSilentVotersAsync"/>, for the conversation an exchange is in.</summary>
    /// <param name="exchangeId">The exchange that just closed.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>A task that completes when each has been woken.</returns>
    public async Task WakeSilentVotersOfAsync(long exchangeId, CancellationToken cancellationToken = default)
    {
        var conversation = await UseConnectionAsync(
            async (connection, _, ct) => await new ExchangeRepository(connection)
                .GetConversationOfAsync(exchangeId, ct).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);

        await WakeSilentVotersAsync(conversation, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Claims the one time a silent participant may be asked again in a poll (§5.0).</summary>
    /// <param name="conversationId">The conversation being polled.</param>
    /// <param name="agent">The participant that has not voted.</param>
    /// <param name="polledUtc">When its poll began, which identifies the poll.</param>
    /// <returns><see langword="true"/> the first time for that poll, and never again.</returns>
    /// <remarks>
    /// The bound is on the turns being spent rather than on which vote came before, because each turn is a
    /// collection and a collection frees the next wake: any rule about when to ask was one a participant could
    /// replay by repeating or alternating its own vote. Claimed atomically, so two votes landing at once ask once.
    /// </remarks>
    internal bool TryAskAgain(string conversationId, AgentName agent, DateTimeOffset polledUtc) =>
        _askedAgain.TryAdd(
            string.Join(
                PairKey.Separator,
                conversationId,
                agent.Value,
                polledUtc.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            0);

    /// <summary>
    /// When attention was last asked for on an agent's behalf, until that agent begins collecting.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The bound that makes waking every message's recipient affordable.</b> A wake
    /// might be thought unbounded, and the answer is
    /// in SPEC.md §17 question 1's own evidence: one turn collects until nothing is waiting, so it drains sixty
    /// messages and asking a second time buys nothing.
    /// </para>
    /// <para>
    /// <b>When it clears</b> (SPEC.md §5.4). It is removed as a collection begins rather than after it
    /// returns (<see cref="CollectAsync{T}"/>), so a message stored during one asks for its own turn. A
    /// collection that left messages waiting, by its caller's limit or by what one collection carries (SPEC.md §10.1),
    /// is followed by a wake for the rest (<c>AgentsService.DrainInbox</c>), because the messages left behind are owed one.
    /// </para>
    /// <para>
    /// <b>Keyed on the drain, not on the attach, and that distinction is the whole of it.</b>
    /// <c>NodeCommand.StartAsync</c> dispatches a turn when the resident is already alive — so the
    /// node already refuses a duplicate <em>process</em> and cannot refuse a duplicate
    /// <em>turn</em>. A marker cleared by the attach would clear a second after the first
    /// message, leaving the other fifty-nine to buy a turn apiece. §4.2 already draws this
    /// line: waking an adapter is not the model taking a turn, and only a drain proves the mail
    /// was read.
    /// </para>
    /// <para>
    /// Per recipient across all senders, because the recipient is the party that pays. A per-pair
    /// key would leave one agent wakeable once per peer, so a deployment of twenty could hand it
    /// twenty turns for what a single turn collects together.
    /// </para>
    /// <para>
    /// In memory rather than stored, deliberately. A broker that has just started holds no
    /// residents, so a remembered wake would be a claim about a process that no longer exists —
    /// the same reasoning that clears <c>connected</c> on startup.
    /// </para>
    /// </remarks>
    private readonly ConcurrentDictionary<string, DateTimeOffset> _pending =
        new(StringComparer.Ordinal);

    /// <summary>When something last wanted an agent's attention, whether or not a turn was already coming for it.</summary>
    /// <remarks>
    /// For work that crosses a stop asked through another project (SPEC.md §11.1): it is told a turn is coming, and the node's word
    /// that the stop undid that start arrives a moment later. Written before the claim is tried and read after the claim is let go,
    /// so one of the two always sees the other.
    /// </remarks>
    private readonly ConcurrentDictionary<string, DateTimeOffset> _attentionWanted = new(StringComparer.Ordinal);

    /// <summary>How long before a node's word that a start was undone work still counts as having come after the stop.</summary>
    /// <remarks>
    /// This broker never hears when the stop was asked. Longer than the word takes to come, and short, because work that came before
    /// the stop and is taken for later starts an agent a person has just stopped.
    /// </remarks>
    internal static readonly TimeSpan StopCrossing = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Machines this broker has already woken agents on for work that was outstanding when it started.
    /// </summary>
    /// <remarks>
    /// Once per machine per broker lifetime, because what SPEC.md §14's resume policy governs is a restart.
    /// A node rejoining after a network blip has not restarted anything, and waking its agents again would
    /// buy turns for work they are already doing.
    /// </remarks>
    private readonly ConcurrentDictionary<string, bool> _resumedMachines = new(StringComparer.Ordinal);

    /// <summary>The restart wake each machine's first join scheduled, until the broker stops (SPEC.md §14, §11.1).</summary>
    /// <remarks>Kept so stopping the broker can wait for one in progress before it closes the store.</remarks>
    private readonly ConcurrentDictionary<string, Task> _restartWakes = new(StringComparer.Ordinal);

    /// <summary>Cancelled when the broker stops, which ends a restart wake still waiting.</summary>
    private readonly CancellationTokenSource _stopping = new();

    /// <summary>The agents whose hold ended with their start still owed: it lapsed when this broker started, or a move that made it ended (SPEC.md §14).</summary>
    /// <remarks>
    /// <para>
    /// A lapse is a lift nobody was there to act on: no node had joined, so nothing could be started. The first join of the
    /// agent's machine pays what a lift pays, a turn for anything that arrived while it was held, whatever the resume policy.
    /// </para>
    /// <para>
    /// <b>The store keeps the lapse until it is paid.</b> The row stays held under the earlier run until that turn has been
    /// asked for, and only then is it cleared (<see cref="AgentRepository.ClearOwedAsync"/>), so a broker that starts again
    /// before the join reads the same lapse and owes the same turn. Nothing here reads it as held meanwhile: it is never in
    /// <see cref="_held"/>, so a lift leaves it alone. A person's hold of the agent takes it out, and so does its purge.
    /// </para>
    /// </remarks>
    private readonly ConcurrentDictionary<string, bool> _owed = new(StringComparer.Ordinal);

    /// <summary>The agents let go while the process the hold was stopping was still up, until that process has gone (SPEC.md §14).</summary>
    /// <remarks>
    /// The hold's stop waits for the turn. A lift before the turn ends finds the agent attached, so its wake is a turn, and
    /// the node gives that turn to a process the stop then ends: the mail it was for is left with nothing coming. What the lift
    /// owes is asked for again when the last session of that process detaches, the first moment a start can be asked for.
    /// </remarks>
    private readonly ConcurrentDictionary<string, bool> _liftedWhileUp = new(StringComparer.Ordinal);

    /// <summary>
    /// The agents a turn was asked of while they were attached, each with the wake claim that turn left, until their process
    /// has gone or a stop is asked of them (SPEC.md §11.1).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A turn asked of a process is not a turn taken.</b> The process may end first: a person's stop, asked through this
    /// broker or through another project's that the same checkout serves, takes the turns queued behind it, and a process can
    /// simply die. The turn's sender was told the agent was running, the claim the turn left held every later wake for two
    /// minutes, and nothing started the agent, though "the next work for it starts it again" (SPEC.md §10.2 <c>stop</c>). So
    /// every turn is noted, and when the last session of that process detaches the work is asked for again, as a start, if it is
    /// still uncollected.
    /// </para>
    /// <para>
    /// <b>Every turn, and not only one asked while a stop was known to be waiting.</b> This broker cannot know that: the stop may
    /// be another broker's, and telling a turn asked just before a stop from one asked just after took a note of the stop, a
    /// second look at it and a rule for each kind of wake, each of which a race then found a way past. A turn that was taken
    /// collected its mail, so at the detach there is nothing uncollected and nothing is asked.
    /// </para>
    /// <para>
    /// <b>The claim is kept with the note, and whoever takes the note acts on it.</b> The asking and the detach run on different
    /// threads, so the claim a lost turn left is told from a start already asked for by being this exact claim, never by when it
    /// was made. The note is taken once, by the detach or by the asking that finds the session already gone, so the start is
    /// asked for once. A stop clears the notes of turns asked before it, before its node is asked: what the agent had not
    /// collected by then does not undo the stop, and a turn asked after it is noted after the clearing.
    /// </para>
    /// </remarks>
    private readonly ConcurrentDictionary<string, DateTimeOffset> _turnAsked = new(StringComparer.Ordinal);

    /// <summary>The agents a person asked to start while they were attached, so that the asking went out as a turn, until that turn begins or their process has gone.</summary>
    /// <remarks>
    /// A person's start of an agent that is still attached is asked as a turn. If the process ends before the turn begins, the
    /// start the person asked for is still owed, whether or not anything is waiting for the agent: a turn asked of a process
    /// that ends before taking it is not lost, whatever it was for (SPEC.md §11.1). Cleared when the node reports a turn begun,
    /// which is the asking answered, and by a stop, which is the person's later word. A node never reports a turn begun for a
    /// process that had already gone (<c>ResidentAgent.TakeTurnAsync</c>), or a turn the stop took would clear this.
    /// </remarks>
    private readonly ConcurrentDictionary<string, bool> _startWanted = new(StringComparer.Ordinal);

    /// <summary>
    /// The agents a wake passed over because they were running only as processes a node that is gone left running, until the
    /// last of those processes has gone or a person kills it (SPEC.md §11.1).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A left process is not started beside itself, and it does not stay.</b> A broker that died hard under a turn finds the
    /// process attached again with a token no node holds, so the restart wake, and every message's wake after it, leaves it
    /// alone. The process finishes the turn it was on, finds its input ended because its node has gone, and exits. Nothing
    /// asked for the agent afterwards, so the exchange it had collected stayed open and the mail sent to it meanwhile was
    /// stranded (review, lens 1 run C, Linux, real processes). What was passed over is asked for when the last session
    /// detaches, as <see cref="WakeIfOwingAsync"/> asks, so a held or retired agent is still not started.
    /// </para>
    /// <para>
    /// <b>Not for a session open in an editor</b>, which presents no token: that one is somebody's, and it reads its mail
    /// when they prompt it (§11.7). <b>A person's kill clears the note</b>, because a kill does not start the agent (§10.2).
    /// </para>
    /// </remarks>
    private readonly ConcurrentDictionary<string, bool> _leftPassedOver = new(StringComparer.Ordinal);

    /// <summary>
    /// The agents whose asked start was taken back because somebody opened a session of their own, until the last such session
    /// has gone (SPEC.md §11.6).
    /// </summary>
    /// <remarks>
    /// The session may close without collecting what the start was asked for. Its detach then asks again, as
    /// <see cref="WakeIfOwingAsync"/> asks. A person's stop or kill clears the note, as each undoes the start itself, and a process
    /// Parley started that attaches meanwhile makes it moot.
    /// </remarks>
    private readonly ConcurrentDictionary<string, bool> _startTakenBack = new(StringComparer.Ordinal);

    /// <summary>The agents whose node keeps a start this broker asked for, because another project says that they are stopped (SPEC.md §11.1).</summary>
    /// <remarks>The node makes it with no further word from here, so it is taken back when somebody opens the agent, as one that waits for memory.</remarks>
    private readonly ConcurrentDictionary<string, bool> _startKept = new(StringComparer.Ordinal);

    /// <summary>The retired agents, whose stop is no word to their node: no surface can end it while they are (SPEC.md §14).</summary>
    private readonly ConcurrentDictionary<string, bool> _retired = new(StringComparer.Ordinal);

    /// <summary>
    /// The agents whose lapse's start was passed over because they ran only as a left process, until that process has gone
    /// (SPEC.md §14, §11.1).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A lapse passed over is not paid.</b> Nothing was started: the debt only moved into <see cref="_leftPassedOver"/>,
    /// which is memory. Cleared from the store then, a broker that started again before the left process ended lost the
    /// start the lapse owed, a Result or a closure poll left waiting for the agent (review, lens 2 run C on 5de89187). So the
    /// stored lapse stays until the detach of the last left process asks for the start, and is cleared then.
    /// </para>
    /// <para>
    /// <b>Not cleared when nobody could be asked</b> (the node left, or the broker is stopping and its node's stream is
    /// closed): the lapse goes back to <see cref="_owed"/> for the machine's next join, and the store keeps it for a
    /// broker that starts before. <b>Cleared when a person killed the process</b>, which took the note: a kill does not
    /// start the agent (§10.2), and keeping the stored lapse would have a restart start what this run would not. Likewise
    /// when a session somebody opened, or one a node started, took the note over.
    /// </para>
    /// </remarks>
    private readonly ConcurrentDictionary<string, bool> _owedOnLeft = new(StringComparer.Ordinal);

    /// <summary>Makes asking a node for a wake, its claim and its notes one step, among wakes and stops.</summary>
    /// <remarks>
    /// A claim written after a stop had let go of the claims, for a start that reached the node before that stop, was one nobody
    /// would let go: the node undoes the start, and new work found one coming.
    /// Two wakes for one agent, a person's Start crossing a message's, could each write its claim and then its note, in an order
    /// that left the note holding one wake's claim and the claim table the other's. The detach then removed nothing and found a
    /// live claim, so it asked for nothing. Nothing inside the lock waits on anything.
    /// </remarks>
    private readonly Lock _claimAndNote = new();

    /// <summary>The agents nothing may start (SPEC.md §14), by name, and why: what <see cref="Ask"/> reads, because it cannot wait on the store.</summary>
    /// <remarks>
    /// Loaded when the broker starts and changed only by <see cref="MarkHeld"/>, which is called once the store has been
    /// written, so it is a copy of the column and never a second fact.
    /// </remarks>
    private readonly ConcurrentDictionary<string, HoldReason> _held = new(StringComparer.Ordinal);

    /// <summary>A number this broker gave itself when it started, new every time (SPEC.md §14).</summary>
    /// <remarks>
    /// Kept with every hold a safe restart makes, so the next start can tell that the restart has happened and the hold is over.
    /// </remarks>
    public string RunId { get; } = Guid.NewGuid().ToString("D");

    /// <summary>When the broker before this one crashed, or null when this one was not started after a crash.</summary>
    public DateTimeOffset? CrashedUtc { get; set; }

    /// <summary>Gets whether the host has begun stopping, from when its streams close and nothing here says who is running any more.</summary>
    public bool Closing => Volatile.Read(ref _closing) == 1;

    private readonly SqliteConnection _connection;
    private readonly Parley.Broker.Broker _house;
    private readonly Parley.Broker.BrokerOptions _options;

    private readonly bool _ownsConnection;

    // The claim on the store, for a runtime opened from a path. Null for one given a connection or
    // an in-memory database, neither of which is a file another broker could also be serving.
    private readonly StoreLock? _storeLock;

    private BrokerRuntime(
        ProjectName project,
        SqliteConnection connection,
        Parley.Broker.BrokerOptions options,
        TimeProvider clock,
        RetentionPolicy retention,
        FileLocationStore files,
        bool ownsConnection = true,
        StoreLock? storeLock = null)
    {
        Files = files;
        _connection = connection;
        _ownsConnection = ownsConnection;
        _storeLock = storeLock;

        // One policy for both prunes: the hourly pass reads the options' and a person's prune reads Retention, and
        // the two once differed, so a configured policy reached only the prune a person started.
        options = options with { Retention = retention };
        _options = options;
        Clock = clock;
        Retention = retention;

        _house = new Parley.Broker.Broker(connection, options);
        _house.ServeFrom(clock.GetUtcNow());

        // Told when a destroy, a purge or a retention pass rewrites the store, which holds every operation behind the
        // gate for as long as it runs (SPEC.md §9.1).
        ParleyDatabase.ObserveTidying(connection, TellTidying);

        // A connection is evidence (SPEC.md §4.0), and a broker that has just started holds
        // none -- so every `connected` in the database is a claim left over from the process
        // that died. Cleared here rather than on the way out, because the shutdown this most
        // needs to survive is the one where nothing got to run.
        var now = clock.GetUtcNow();
        _ = new NodeRepository(connection).DisconnectAllAsync(now).GetAwaiter().GetResult();
        _ = new AgentRepository(connection).DisconnectAllAsync(now).GetAwaiter().GetResult();

        // The hold of a safe restart is over now that the broker has started, as is one lifted whose start nobody could be asked for
        // (SPEC.md §14). Kept out of the set below, so `Ask` and every surface never see either as held. Each is remembered until the
        // first join of its machine's node, because what arrived for it meanwhile had its wake declined and is owed a turn.
        // **Left stored until that turn has been asked for** (WakeOnceReattachedAsync): cleared here, a second start before
        // the join found nothing owed and the debt was gone.
        var owedAtStart = new AgentRepository(connection).OwedAsync(RunId).GetAwaiter().GetResult();

        foreach (var owed in owedAtStart)
        {
            _owed[owed.Value] = true;
        }

        foreach (var held in new AgentRepository(connection).GetAllAsync().GetAwaiter().GetResult())
        {
            if (held.Status is AgentStatus.Retired)
            {
                _retired[held.Name.Value] = true;
            }

            if (held.HeldFor is { } reason && !owedAtStart.Contains(held.Name))
            {
                _held[held.Name.Value] = reason;
            }
        }

        foreach (var move in new MovedFolderRepository(connection).AllAsync().GetAwaiter().GetResult())
        {
            _moves[move.Agent] = move;
        }

        // The two rows the broker writes itself (SPEC.md §12.3), before anything could want to send as, or to, either:
        // the facilitator, and the person seat an agent asks when no agent can help (principle 2.6). Nothing launches
        // either, which makes them the two identities no launch fixes (constitution, Principle III). Both are named for
        // the project, not a machine, because neither is hosted on one (§4.1.1).
        Project = project;
        Facilitator = new AgentRepository(connection).EnsureFacilitatorAsync(project).GetAwaiter().GetResult();
        Person = new AgentRepository(connection).EnsurePersonAsync(project).GetAwaiter().GetResult();

        // **The file location is checked against the store before anybody lists or fetches** (SPEC.md §9.5): a file
        // gone from disk while no broker ran is gone, one whose bytes changed is quarantined, and anything no row names,
        // a folder a destroy could not delete included, is deleted. Before serving, so nothing waits on it but the start.
        Sweeper = new FileSweeper(this);
        Sweeper.SweepAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>Gets what checks the file location against the store and puts right what was done to it (SPEC.md §9.5).</summary>
    public FileSweeper Sweeper { get; }

    /// <summary>Gets the facilitator's name in this store (SPEC.md principle 2.11).</summary>
    public AgentName Facilitator { get; }

    /// <summary>Gets the person seat's name in this store (SPEC.md §12.3).</summary>
    public AgentName Person { get; }

    /// <summary>Gets the project this store serves, which both broker-provided participants are named for.</summary>
    public ProjectName Project { get; }

    /// <summary>
    /// How long a wake stays pending before another may be asked for.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A failure valve, not the mechanism.</b> What ordinarily clears a pending wake is the
    /// recipient draining. This exists only for the wake that never produces one — a machine whose
    /// node has gone, a launch that fails, a process that attaches and dies before reading
    /// anything — so that the first failed start does not silence waking permanently.
    /// </para>
    /// <para>
    /// <b>Two minutes, because the error is asymmetric and this errs long.</b> It has to
    /// comfortably exceed cold-start-to-drain on a slow machine: a process launching, a server
    /// connecting, an adapter attaching, a model taking its first turn. Too long only delays a
    /// retry of something that has already failed once. Too short reintroduces exactly the
    /// duplicate turns this exists to prevent, on the machines slowest to start — the ones least
    /// able to afford them.
    /// </para>
    /// <para>
    /// <b>Provisional, and on a record rather than on judgement alone.</b> Rule 8.5's cap was set
    /// from <c>refusals</c> rather than argued in advance, and the same route exists here:
    /// <c>invocations</c> records when starts happened and how long turns took, so
    /// start-to-first-drain is measurable on a real deployment. It moves on that, not because a
    /// case felt slow.
    /// </para>
    /// <para>
    /// A constant rather than a schema fact, and the contrast is the argument. §13.1's
    /// deduplication window is in the schema because it decides the meaning of buckets already
    /// stored, so changing it changes what stored rows mean. This governs no stored row; changing
    /// it invalidates nothing that exists, and a migration would be ceremony.
    /// </para>
    /// </remarks>
    internal static readonly TimeSpan WakeCeiling = TimeSpan.FromMinutes(2);

    /// <summary>How long a machine's first join waits before the restart wake decides whom to start (SPEC.md §14, §11.1).</summary>
    /// <remarks>
    /// <para>
    /// <b>Long enough for a process that outlived the broker to attach again.</b> A broker that was killed leaves the agents'
    /// processes running, and their adapters try again every two seconds (<c>BrokerLink.RetryAfter</c> in Parley.Mcp). A node
    /// rejoins faster than that, so a wake at the join found the agent detached and asked for a start: a second process in the
    /// same checkout, collecting the same owed work. Once the old one is back it reads as left running, which the wake skips
    /// until it has gone (<see cref="_leftPassedOver"/>).
    /// </para>
    /// <para>
    /// A constant, not a setting: nothing a deployment knows makes another number right, and the adapter's interval is
    /// fixed in code beside it. An adapter slower than this is not waited for, and its agent is started again as before.
    /// </para>
    /// </remarks>
    internal static readonly TimeSpan RestartWakeDelayDefault = TimeSpan.FromSeconds(5);

    /// <summary>Gets or sets how long the restart wake waits after a machine's first join; a seam for tests.</summary>
    /// <remarks>Set before a node joins. Nothing outside the tests sets it, so a broker always waits <see cref="RestartWakeDelayDefault"/>.</remarks>
    internal TimeSpan RestartWakeDelay { get; set; } = RestartWakeDelayDefault;

    /// <summary>Gets the restart wake a machine's first join scheduled, or a completed task when none was.</summary>
    /// <param name="machine">The machine.</param>
    /// <returns>A task that completes when the wake has asked for every start it will, or has given up.</returns>
    /// <remarks>For tests, which wait on it rather than on a fixed time. It never faults: a failed wake is forgotten.</remarks>
    internal Task RestartWakeOf(string machine) =>
        _restartWakes.TryGetValue(machine, out var wake) ? wake : Task.CompletedTask;

    /// <summary>Gets the clock every operation is stamped from.</summary>
    public TimeProvider Clock { get; }

    /// <summary>Gets how the store this runtime serves differs from the shape this build expects.</summary>
    /// <value>Empty when it matches, and for an in-memory store, which is made by this build.</value>
    public IReadOnlyList<string> StoreProblems { get; init; } = [];

    /// <summary>Gets or sets what reads the agents this broker's process runs, for every project and broker they work for.</summary>
    /// <value>Nobody, unless the process hosts a node.</value>
    /// <remarks>Given by the process, because a runtime serves one project and a node is the process's.</remarks>
    public Func<IReadOnlyList<HostedAgent>> Hosted { get; set; } = () => [];

    /// <summary>Gets where the store was copied before this runtime upgraded it.</summary>
    /// <value><see langword="null"/> when no migration was applied, and for a new or in-memory store.</value>
    /// <remarks>
    /// Kept so <c>serve</c> can say the store was upgraded once it serves, when every copy of the store is removed, and
    /// name this one when the broker then cannot listen.
    /// </remarks>
    public string? MigrationBackup { get; init; }

    /// <summary>
    /// Gets the retention policy this deployment prunes to.
    /// </summary>
    /// <remarks>
    /// The broker's, read from the broker's own environment, so an operator on another machine cannot
    /// prune to a different floor than the sweep uses.
    /// </remarks>
    public RetentionPolicy Retention { get; }

    /// <summary>Gets the file location this broker's store keeps its placed files in (SPEC.md §9.5).</summary>
    /// <remarks>
    /// Owned by the runtime because it is the store's: the same process that alone opens the database alone writes
    /// the files, and the holds a download takes live in memory here, so a restart ends every download and every
    /// hold together.
    /// </remarks>
    public FileLocationStore Files { get; }

    /// <summary>Gets what each collection in flight has handed over and not yet had acknowledged (SPEC.md §6).</summary>
    /// <remarks>
    /// Here for the reason <see cref="Files"/> is: shared by every session of every agent this broker serves, and in
    /// memory, so a restart releases every hold and the store still holds everything as waiting.
    /// </remarks>
    public Parley.Broker.InboxHolds InboxHolds { get; } = new();

    /// <summary>Gets the fetches streamed to completion and not yet reported as written.</summary>
    public ServedFetches Fetches { get; } = new();

    /// <summary>Gets the agents currently attached, by name.</summary>
    public IReadOnlyCollection<string> Attached => (IReadOnlyCollection<string>)_attached.Keys;

    /// <summary>Tells every open session that a rewrite started or finished.</summary>
    /// <param name="underway">Whether it started.</param>
    /// <remarks>
    /// <b>Nothing is refused while it runs</b> (owner's decision, lens 1 run 115): what an agent or a person sends waits on
    /// the gate and goes through when the rewrite finishes. Telling them is what keeps a wait of seconds on a large store
    /// from reading as a broker that stopped answering. Called on the thread running the rewrite, under the gate, so it
    /// only queues.
    /// </remarks>
    private void TellTidying(bool underway)
    {
        // **The flag before the count**, and a send reads them the other way round: a send whose two reads fall either
        // side of a start then sees the flag set or the count moved, never neither (6 in 20,000 missed it the other way).
        Volatile.Write(ref _rewriting, underway ? 1 : 0);

        if (underway)
        {
            _ = Interlocked.Increment(ref _rewritesStarted);
        }

        foreach (var sessions in _attached.Values)
        {
            foreach (var session in sessions)
            {
                session.Tidy(underway);
            }
        }
    }

    /// <summary>Gets how many calls on an agent's behalf are waiting for the gate now.</summary>
    /// <remarks>
    /// A test's seam: one that holds the gate has to know a send reached it before letting a rewrite run ahead of it,
    /// and a delay only guesses at that on a loaded machine.
    /// </remarks>
    internal int AgentWorkWaiting => Volatile.Read(ref _agentWorkWaiting);

    /// <summary>Gets how many callers of any kind are waiting for the gate now.</summary>
    /// <remarks>
    /// A test's seam, and only that: nothing in the broker reads it, so it changes no behaviour. A test that queues
    /// calls behind holds on the gate has to know each call reached the gate before queueing the next hold, and a
    /// delay only guesses at that: on a stalled runner a request arrived late, queued behind the wrong hold, and the
    /// test cancelled it at the wrong step. <see cref="AgentWorkWaiting"/> is the part of this count that speaks for
    /// an agent.
    /// </remarks>
    internal int GateWaiting => Volatile.Read(ref _gateWaiting);

    // Every wait for the gate goes through here, so GateWaiting counts all of them.
    private async Task EnterGateAsync(CancellationToken cancellationToken)
    {
        _ = Interlocked.Increment(ref _gateWaiting);

        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ = Interlocked.Decrement(ref _gateWaiting);
        }
    }

    /// <summary>Gets how many sessions are open for an agent.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The count, which is zero when nothing is attached.</returns>
    public int SessionsFor(AgentName agent) =>
        _attached.TryGetValue(agent.Value, out var sessions) ? sessions.Length : 0;

    /// <summary>Gets the machines currently joined, by name.</summary>
    public IReadOnlyCollection<string> Nodes => (IReadOnlyCollection<string>)_nodes.Keys;

    /// <summary>
    /// Opens a database and prepares it to be served.
    /// </summary>
    /// <param name="project">
    /// The project this store serves, which the broker names its two own participants for (SPEC.md §4.1.1, §12.3).
    /// </param>
    /// <param name="databasePath">The store, on this machine.</param>
    /// <param name="options">Lifecycle configuration.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="retention">
    /// What to prune to, or <see langword="null"/> to read it from this process's environment.
    /// </param>
    /// <returns>The runtime, holding the store until it is disposed.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    /// <exception cref="StoreHeldException">Another broker is serving this store.</exception>
    /// <exception cref="InvalidOperationException">
    /// The start failed after a copy of the store was taken before upgrading it. The message names the copy and says
    /// whether the store was upgraded; the original failure is the inner exception.
    /// </exception>
    /// <remarks>
    /// <para>
    /// Migration happens here, once, rather than in every client, so a deployment's schema version
    /// never depends on which adapter was updated last.
    /// </para>
    /// <para>
    /// <b>The store is locked before anything else touches it.</b> The constructor clears every
    /// <c>connected</c> it finds, which is right for a broker that is about to serve and ruinous for
    /// one that is not: a second launcher that then failed to bind its port would already have marked
    /// the first one's live node disconnected, and nothing would put the flag back because that
    /// node's stream never ends. Taken here, a second broker is refused before it has opened a
    /// connection, run a migration or written a row.
    /// </para>
    /// </remarks>
    public static BrokerRuntime Open(
        ProjectName project,
        string databasePath,
        Parley.Broker.BrokerOptions options,
        TimeProvider clock,
        RetentionPolicy? retention = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(databasePath);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);

        var directory = Path.GetDirectoryName(Path.GetFullPath(databasePath));

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var held = StoreLock.Acquire(databasePath);
        SqliteConnection? connection = null;
        string? backup = null;
        var migrated = false;

        try
        {
            connection = ParleyDatabase.Open(databasePath);

            RefuseAForeignDatabase(connection, databasePath);

            // Copied first, under the lock, so the copy is the store exactly as the previous build left it (SPEC.md §9.2).
            backup = ParleyDatabase.BackUpBeforeMigrating(connection, databasePath, clock.GetUtcNow());
            SchemaMigrator.Migrate(connection);
            migrated = true;

            // After the lock, like everything else that touches what belongs to the store: emptying the staging
            // directory while another broker was mid-placement would destroy an upload it was about to commit.
            var files = new FileLocationStore(
                databasePath + StoreFiles.Files,
                databasePath + StoreFiles.FilesIncoming,
                quarantine: databasePath + StoreFiles.FilesQuarantine);
            files.Prepare();

            // Looked at after the migration, and only reported. The schema number is a witness only to the
            // migrations a store was given, not to its shape, so the shape is compared directly; `StoreShape` says why a
            // difference is never repaired here.
            var shape = StoreShape.Problems(connection);

            return new BrokerRuntime(
                project, connection, options, clock,
                retention ?? RetentionPolicyEnvironment.Read(Environment.GetEnvironmentVariable),
                files,
                storeLock: held)
            {
                StoreProblems = shape,
                MigrationBackup = backup,
            };
        }
        catch (Exception failed)
        {
            connection?.Dispose();
            held.Dispose();

            // **A start that fails after taking a copy names it, and says whether the store was upgraded**: what a person
            // does next differs (docs/operating.md), and the failure's own message rarely says which step failed. It goes
            // once a start serves the upgraded store.
            if (backup is not null && failed is not OperationCanceledException)
            {
                throw new InvalidOperationException(
                    migrated
                        ? string.Create(
                            CultureInfo.InvariantCulture,
                            $"{failed.Message} The store was upgraded to schema {SchemaMigrator.LatestVersion} before this failed; a copy of it as it was before this start is at {backup}.")
                        : $"{failed.Message} The store was not upgraded and is as it was; a copy of it as it was before this start is at {backup}.",
                    failed);
            }

            throw;
        }
    }

    /// <summary>
    /// Opens an in-memory database and prepares it to be served.
    /// </summary>
    /// <param name="options">Lifecycle configuration.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="retention">What to prune to, or <see langword="null"/> for the policy in <paramref name="options"/>.</param>
    /// <param name="filesRoot">
    /// Where placed files go, or <see langword="null"/> for a temporary directory deleted when the runtime is.
    /// </param>
    /// <param name="project">The project it serves, or <see langword="null"/> for <c>test</c>.</param>
    /// <returns>The runtime.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    /// <remarks>
    /// For tests, and honest about it. An in-memory database lives inside its connection, so
    /// this arrangement is only coherent because the runtime holds exactly one — which is the
    /// same property the real deployment relies on, reached from the other direction.
    /// </remarks>
    public static BrokerRuntime OpenInMemory(
        Parley.Broker.BrokerOptions options,
        TimeProvider clock,
        RetentionPolicy? retention = null,
        string? filesRoot = null,
        ProjectName? project = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);

        var connection = ParleyDatabase.OpenInMemory();

        try
        {
            return new BrokerRuntime(
                project ?? TestProject, connection, options, clock, retention ?? options.Retention,
                FilesAt(filesRoot));
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Refuses to write a schema into a database Parley did not create.
    /// </summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="databasePath">The path, for the message.</param>
    /// <exception cref="InvalidOperationException">The file holds somebody else's database.</exception>
    /// <remarks>
    /// <para>
    /// A typo should not install a schema. Pointed at an application's database by a mistyped
    /// path, migration writes Parley's tables and triggers into it, moves <c>user_version</c>
    /// from zero to one, and reports a healthy start — and the person who typed it has no reason
    /// to look.
    /// </para>
    /// <para>
    /// The check lives with the migration because one process creates every store, so it is the
    /// only thing that can create one in the wrong place.
    /// </para>
    /// <para>
    /// Both reads under one transaction, which is not tidiness. They are two statements, so
    /// outside one they can straddle a migration commit — version read before it, tables read
    /// after — and the pair then reads exactly like somebody else's database.
    /// </para>
    /// </remarks>
    private static void RefuseAForeignDatabase(SqliteConnection connection, string databasePath)
    {
        using var snapshot = connection.BeginTransaction();

        using var version = connection.CreateCommand();
        version.Transaction = snapshot;
        version.CommandText = "PRAGMA user_version;";

        if (Convert.ToInt64(version.ExecuteScalar(), CultureInfo.InvariantCulture) != 0)
        {
            return;
        }

        using var tables = connection.CreateCommand();
        tables.Transaction = snapshot;
        tables.CommandText =
            "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";

        if (Convert.ToInt64(tables.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
        {
            return;
        }

        throw new InvalidOperationException(
            $"'{databasePath}' already holds a database that Parley did not create. Refusing to " +
            "write a schema into it. Check the path.");
    }

    /// <summary>
    /// Serves a connection somebody else opened.
    /// </summary>
    /// <param name="connection">An open, already-migrated connection. Not disposed by this.</param>
    /// <param name="options">Lifecycle configuration.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="retention">What to prune to, or <see langword="null"/> for the policy in <paramref name="options"/>.</param>
    /// <param name="filesRoot">
    /// Where placed files go, or <see langword="null"/> for a temporary directory deleted when the runtime is.
    /// </param>
    /// <param name="project">The project it serves, or <see langword="null"/> for <c>test</c>.</param>
    /// <returns>The runtime.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    /// <remarks>
    /// <para>
    /// For a host that has to hold the connection itself, which in practice means a test over an
    /// in-memory database: such a database lives inside its connection, so seeding one and
    /// serving it are only the same database if they are the same connection.
    /// </para>
    /// <para>
    /// It does not take ownership. <see cref="DisposeAsync"/> leaves the connection open, because
    /// a type that closed something it was handed makes the two lifetimes hard to reason about —
    /// the same argument <see cref="Parley.Broker.Broker"/> makes about the connection it borrows.
    /// </para>
    /// </remarks>
    public static BrokerRuntime Over(
        SqliteConnection connection,
        Parley.Broker.BrokerOptions options,
        TimeProvider clock,
        RetentionPolicy? retention = null,
        string? filesRoot = null,
        ProjectName? project = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);

        return new BrokerRuntime(
            project ?? TestProject, connection, options, clock, retention ?? options.Retention,
            FilesAt(filesRoot), ownsConnection: false);
    }

    /// <summary>The project a runtime opened for a test serves, when the test does not name one.</summary>
    /// <remarks>
    /// Only <see cref="OpenInMemory"/> and <see cref="Over"/> default it, and nothing but tests calls either. A runtime
    /// over a real store must be told its project (<see cref="Open"/>), because the name is written into the two rows
    /// the broker provides and cannot be corrected later.
    /// </remarks>
    private static readonly ProjectName TestProject = ProjectName.Create("test");

    /// <summary>A file location for a runtime that has no store path to put one beside.</summary>
    /// <param name="root">The directory asked for, or <see langword="null"/> for a temporary one.</param>
    /// <returns>The location, prepared.</returns>
    /// <remarks>
    /// Temporary by default and deleted with the runtime, so a test never writes beside a real store and never
    /// leaves a location behind. The staging directory is beside the root, as it is for a real store.
    /// </remarks>
    private static FileLocationStore FilesAt(string? root)
    {
        var temporary = root is null;
        var location = root ?? Path.Combine(Path.GetTempPath(), "parley-files-" + Guid.NewGuid().ToString("N"));

        var files = new FileLocationStore(location, location + "-incoming", deleteOnDispose: temporary);
        files.Prepare();

        return files;
    }

    /// <summary>
    /// Registers an agent if it is unknown, attaches it, and holds it until its stream ends.
    /// </summary>
    /// <param name="registration">What the adapter said about itself.</param>
    /// <param name="cancellationToken">Cancels the attach.</param>
    /// <param name="launchToken">What the node that started this process put in its environment, or null (SPEC.md §11.7).</param>
    /// <param name="processId">The process its adapter said hosts it, or null (SPEC.md §11.1).</param>
    /// <returns>The attachment, which the caller disposes when the stream ends.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="registration"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The name is held by a different repository (SPEC.md §4.1.1), a moved one is still attached from its old folder, or
    /// the agent is retired.
    /// </exception>
    public async Task<AttachedAgent> AttachAsync(
        AgentRecord registration,
        CancellationToken cancellationToken = default,
        string? launchToken = null,
        long? processId = null)
    {
        ArgumentNullException.ThrowIfNull(registration);

        await EnterGateAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var agents = new AgentRepository(_connection);

            // §4.1.1: a name is held by one repository. Two checkouts on one machine agree about
            // the role and the machine and therefore about the whole name, so without this they
            // share a registry row and an identity -- and nothing anywhere looks wrong. Messages
            // for one arrive at whichever happens to be running, and the symptom is a peer
            // receiving replies about a repository it never asked about.
            //
            // The workspace is what distinguishes them, so a registration that
            // supplies none cannot be checked. That is the honest limit rather than a reason to
            // guess.
            // Compared through WorkspacePath rather than as text, so two spellings of one directory
            // (`C:/repo`, `C:\repo`) are one repository, and two directories differing only in case on a
            // case-sensitive filesystem are not.
            //
            // The identifier settles it when the row holds the same one: that is the repository itself, in a folder it was
            // moved to. The machine's Agents registry names one folder per identifier, and an adapter in any other attaches
            // nothing, or lets go within a look when the registry changes under it, so a copy does not come this far. One a node
            // started stays until the node replaces it (§4.1.2).
            if (registration.Workspace is { Length: > 0 } here
                && await agents.WorkspaceOfAsync(registration.Name, cancellationToken)
                    .ConfigureAwait(false) is { Length: > 0 } held
                && !WorkspacePath.SameRepository(here, held)
                && !await HoldsIdentityAsync(agents, registration, cancellationToken).ConfigureAwait(false))
            {
                // The registered path is not said: the roster withholds every agent's workspace, and a refusal an
                // agent can provoke with its own .mcp.json must not hand it another's.
                throw new InvalidOperationException(
                    $"'{registration.Name.Value}' is already registered to another repository, and this " +
                    $"one is attaching from '{here}'. An agent name belongs to one repository: " +
                    "give this one a different role, or have the person purge the other, which deletes its conversations " +
                    "(the registry on this machine says where it is).");
            }

            await ReconcileIdentityAsync(agents, registration, cancellationToken).ConfigureAwait(false);
            await FollowMoveAsync(agents, registration, cancellationToken).ConfigureAwait(false);

            if (registration.Identity.Known)
            {
                _identities[registration.Name] = registration.Identity;
            }

            await agents.RegisterIfAbsentAsync(registration, cancellationToken)
                .ConfigureAwait(false);

            // Then the one column the attach owns, which the insert will not have written if the
            // agent was already known. Without this an agent could say what it owns exactly once
            // -- on its first attach ever -- and never correct it, and every peer routes by that
            // statement.
            await agents.RefreshOwnershipAsync(
                registration.Name, registration.Owns, cancellationToken).ConfigureAwait(false);

            var broker = new Parley.Broker.Broker(_connection, _options);

            var started = await broker
                .StartAsync(registration.Name, Clock.GetUtcNow(), cancellationToken)
                .ConfigureAwait(false);

            // Zero rows marked live means the registry refused, and there is exactly one reason
            // it can: §14 has MarkLiveAsync decline a retired agent, because retirement is a
            // person's judgement and a process starting is not evidence against it.
            if (started.AgentMarkedLive == 0)
            {
                throw new InvalidOperationException(
                    $"'{registration.Name.Value}' is retired and cannot attach. An operator " +
                    "reinstates it from the agents pane in `parley`, or from its page in the web UI.");
            }

            // **Started by Parley only by the token its node reported for its latest launch** (SPEC.md §11.7), checked
            // whenever it matters (AttachedAgent.StartedByParley) rather than spent here.
            var attached = new AttachedAgent(
                this, registration.Name, broker, started, launchToken is { Length: > 0 } ? launchToken : null, processId)
            {
                Folder = registration.Workspace,
            };

            // Last, so that a failure above leaves nothing to find. Appended rather than
            // assigned: the name may already be here, and both sessions are real.
            _ = _attached.AddOrUpdate(
                registration.Name.Value,
                [attached],
                (_, existing) => existing.Add(attached));

            // A start that waits for memory would put a second process beside one somebody opened (SPEC.md §11.7). What it would
            // have been started for, this session collects, or it is asked for again once the session has gone. Not beside one
            // Parley runs, whose turn is what waits.
            if (_attached.TryGetValue(registration.Name.Value, out var all) && all.All(session => !session.StartedByParley))
            {
                // Nobody else had it open, so what waits is a start, unless it is the command of a session that has just closed.
                TakeStartBack(registration.Name, waits: _startKept.ContainsKey(registration.Name.Value)
                    || (all.Length == 1 && MemoryWait(registration.Name) is { Opened: false }));
            }
            else
            {
                _ = _startTakenBack.TryRemove(registration.Name.Value, out _);
                _ = _startKept.TryRemove(registration.Name.Value, out _);
            }

            // **Closed at once when the broker has begun stopping.** CloseStreams runs once, when the host begins to
            // stop; an adapter that reattaches after it (during the web UI's grace, say) would otherwise hold its
            // handler, and the host, for Kestrel's whole shutdown timeout (review, lens 1 run B on 4b802112).
            if (Volatile.Read(ref _closing) == 1)
            {
                attached.Close();
            }

            // **Held while it was starting** (SPEC.md §14): the hold found no process to stop, because the start a node
            // had already been asked for had not attached yet. It is stopped now, as the hold would have stopped it, once
            // the turn it came up for is over. Without this it came up and went on working while every surface said held.
            if (_held.ContainsKey(registration.Name.Value) && HoldStops(attached))
            {
                _ = RequestStop(registration.Name, restart: false, "it was stopped while it was starting");
            }

            return attached;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Whether the row of the name an attach gives already holds the identity it presents.</summary>
    /// <param name="agents">The registry, inside the attach's gate.</param>
    /// <param name="registration">What the adapter said about itself.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>True when this is the agent the row is about, wherever it attaches from.</returns>
    private static async Task<bool> HoldsIdentityAsync(
        AgentRepository agents,
        AgentRecord registration,
        CancellationToken cancellationToken) =>
        registration.Identity.Known
        && await agents.HolderOfIdentityAsync(registration.Identity, registration.Machine, cancellationToken)
            .ConfigureAwait(false) is { } holder
        && holder.Name == registration.Name;

    /// <summary>Records the folder an agent attaches from when its repository was moved (SPEC.md §4.1.1).</summary>
    /// <param name="agents">The registry, inside the attach's gate.</param>
    /// <param name="registration">What the adapter said about itself, after every check on whose name it is.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <exception cref="InvalidOperationException">A session is still attached from the recorded folder.</exception>
    /// <remarks>
    /// Refused while any session is attached: that one is at work in the old folder, and two folders would be answering as
    /// one agent.
    /// </remarks>
    private async Task FollowMoveAsync(
        AgentRepository agents,
        AgentRecord registration,
        CancellationToken cancellationToken)
    {
        if (registration.Workspace is not { Length: > 0 } here
            || await agents.WorkspaceOfAsync(registration.Name, cancellationToken)
                .ConfigureAwait(false) is not { Length: > 0 } held
            || WorkspacePath.SameRepository(here, held))
        {
            return;
        }

        if (_attached.TryGetValue(registration.Name.Value, out var running) && !running.IsEmpty)
        {
            throw new InvalidOperationException(
                $"'{registration.Name.Value}' is still attached from another folder, so it cannot attach from '{here}' yet. " +
                "If you opened that session, close it. If Parley started it, it is replaced by itself once its work is done; if it keeps something running for good, restart it");
        }

        _ = await agents.MoveAsync(registration.Name, here, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Applies the identity an attach presented: records it, or renames the agent that already holds it (SPEC.md §4.1.1).
    /// </summary>
    /// <param name="agents">The registry, inside the attach's gate.</param>
    /// <param name="registration">What the adapter said about itself.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <exception cref="InvalidOperationException">
    /// The old name is attached, the new name belongs to another agent, or either folder is unknown.
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>A label, never authority.</b> The identity can move a row to a new name and, in <see cref="FollowMoveAsync"/>, to
    /// a new folder, on the same machine only. What keeps a copy of a repository out is the machine's Agents registry,
    /// which names one folder per identifier; the broker has no way to tell a forged one (SPEC.md §16).
    /// </para>
    /// <para>
    /// A rename refuses while a session is attached under the old name, because that session would go on reading and
    /// writing a name that no longer exists. A start the node had been told for the old name is carried to the new one.
    /// </para>
    /// </remarks>
    private async Task ReconcileIdentityAsync(
        AgentRepository agents,
        AgentRecord registration,
        CancellationToken cancellationToken)
    {
        if (!registration.Identity.Known || PersonSeat.Is(registration.Name) || Facilitation.Is(registration.Name))
        {
            return;
        }

        var holder = await agents.HolderOfIdentityAsync(
            registration.Identity, registration.Machine, cancellationToken).ConfigureAwait(false);

        if (holder is null)
        {
            _ = await agents.RecordIdentityAsync(registration.Name, registration.Identity, cancellationToken)
                .ConfigureAwait(false);

            return;
        }

        if (holder.Name == registration.Name)
        {
            return;
        }

        if (registration.Workspace is not { Length: > 0 } || holder.Workspace is not { Length: > 0 })
        {
            throw new InvalidOperationException(
                $"This repository's identity is already registered here as '{holder.Name.Value}', and " +
                $"'{registration.Name.Value}' cannot take it over, because one of the two did not say which folder it is in. " +
                "An adapter that reports its folder can.");
        }

        if (_attached.TryGetValue(holder.Name.Value, out var running) && !running.IsEmpty)
        {
            throw new InvalidOperationException(
                $"'{holder.Name.Value}' is still attached, so it cannot be renamed to '{registration.Name.Value}' " +
                "yet. Close its session and open this one again.");
        }

        _ = await agents.RenameAsync(holder.Name, registration.Name, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (_launches.TryRemove(holder.Name, out var launched))
        {
            _launches[registration.Name] = launched;
        }

        lock (_workGate)
        {
            _linked.Renamed(holder.Name, registration.Name);
        }

        if (_retired.TryRemove(holder.Name.Value, out _))
        {
            _retired[registration.Name.Value] = true;
        }

        // First, since the node is told below who is stopped, and finds the agent by it when it knows only the older name.
        _identities[registration.Name] = registration.Identity;

        if (_startKept.TryRemove(holder.Name.Value, out _))
        {
            _startKept[registration.Name.Value] = true;
        }

        // The stored hold went with the row to the new name, so the hold the broker honours goes with it. Left under the old
        // name, the registry would say held while new work and a person's start still started the agent.
        if (_held.TryRemove(holder.Name.Value, out var reason))
        {
            _held[registration.Name.Value] = reason;
            TellStopped(registration.Name.Machine);
        }

        // A lapse still owed goes with it too: the stored hold it clears once paid is the new name's now.
        if (_owed.TryRemove(holder.Name.Value, out _))
        {
            _owed[registration.Name.Value] = true;
        }

        if (_owedOnLeft.TryRemove(holder.Name.Value, out _))
        {
            _owedOnLeft[registration.Name.Value] = true;
        }

        // And what its node read of its checkout, with a start still owed for it.
        if (_setups.TryRemove(holder.Name, out var read))
        {
            _setups[registration.Name] = read;
        }

        if (_setupLeft.TryRemove(holder.Name, out _))
        {
            _setupLeft[registration.Name] = true;
        }

        RenameMove(holder.Name, registration.Name);

        _ = _identities.TryRemove(holder.Name, out _);
    }

    /// <summary>The identity an agent was registered with, or the default when none is known.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The identity.</returns>
    private AgentIdentity IdentityOf(AgentName agent) =>
        _identities.TryGetValue(agent, out var identity) ? identity : default;

    /// <summary>
    /// Records that a machine's node is connected and holds it until its stream ends.
    /// </summary>
    /// <param name="node">What the node observed about its machine.</param>
    /// <param name="startableRoles">The roles it says it can launch.</param>
    /// <param name="cancellationToken">Cancels the join.</param>
    /// <param name="reportsTurns">Whether the node said it reports the turns it gives (SPEC.md §11.6).</param>
    /// <param name="startableIdentities">The identifiers of the checkouts it can launch for the project (SPEC.md §4.1.1).</param>
    /// <returns>The join, which the caller disposes when the stream ends.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is null.</exception>
    /// <exception cref="InvalidOperationException">A node is already joined for that machine.</exception>
    /// <remarks>
    /// A second node for one machine is refused rather than counted, unlike a second session for
    /// one agent. SPEC.md §4 gives a machine one node; two supervisors on one box would each
    /// receive the same start command and race to launch the same agent, and nothing downstream
    /// would show it — the loser simply attaches a second session for an agent that needed one.
    /// </remarks>
    public async Task<JoinedNode> JoinNodeAsync(
        NodeRecord node,
        IEnumerable<string> startableRoles,
        CancellationToken cancellationToken = default,
        bool reportsTurns = false,
        IEnumerable<string>? startableIdentities = null)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(startableRoles);

        var joined = new JoinedNode(
            this,
            node.Machine,
            startableRoles.ToHashSet(StringComparer.Ordinal),
            reportsTurns,
            startableIdentities?.ToHashSet(StringComparer.Ordinal));

        if (!_nodes.TryAdd(node.Machine, joined))
        {
            throw new InvalidOperationException(
                $"A node is already connected for '{node.Machine}'. SPEC.md §4 gives a machine " +
                "one node: two would each be told to start the same agents.");
        }

        // A node joining after the broker began stopping is closed as it is held, as a late attach is.
        if (Volatile.Read(ref _closing) == 1)
        {
            joined.Close();
        }

        try
        {
            _ = await UseConnectionAsync(
                async (connection, now, ct) =>
                {
                    await new NodeRepository(connection).JoinAsync(node, now, ct)
                        .ConfigureAwait(false);

                    foreach (var known in await new AgentRepository(connection).GetAllAsync(ct).ConfigureAwait(false))
                    {
                        if (known.Identity.Known)
                        {
                            _identities[known.Name] = known.Identity;
                        }
                    }

                    return true;
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _ = _nodes.TryRemove(new KeyValuePair<string, JoinedNode>(node.Machine, joined));

            // Whether this join's own write ran or not, and whether a release before it skipped its leave because this
            // join held the machine. Not cancellable: the cancellation is usually what failed the join.
            try
            {
                await LeaveIfUnheldAsync(node.Machine, CancellationToken.None).ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // The broker is stopping, and a starting broker clears every connected flag.
            }

            throw;
        }

        await EndMovesLeftBehindAsync(joined).ConfigureAwait(false);

        // **Scheduled, not awaited**: both wakes wait for processes that outlived the broker to attach again, and the join's
        // reply must not wait with them. The agents whose hold lapsed at this start are taken here, so a second join does
        // not take them twice. Recorded before the join returns, so a test can wait on it.
        var restart = _options.ResumePolicy == ResumePolicy.Always && _resumedMachines.TryAdd(node.Machine, true);

        // The lapses are only looked at here and taken after the wait: a rename inside it carries the entry to the new name,
        // which is then the one paid (review, lens 1 run A on fc26cb8a).
        if (restart || OwedOn(node.Machine).Count > 0 || SetupLeftOn(node.Machine).Count > 0)
        {
            ScheduleWake(node.Machine, restart);
        }

        return joined;
    }

    /// <summary>
    /// Asks an agent to start if it owes open work or has anything waiting for it; used when a hold is cleared (SPEC.md §14).
    /// </summary>
    /// <param name="agent">The agent.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <param name="because">Why it is asked, as the node's log says it.</param>
    /// <param name="noted">Whether it counts as new work, for a stop that crosses it.</param>
    /// <returns>What came of asking, or null when it had nothing to do.</returns>
    /// <remarks>
    /// Wider than the restart wake, which asks only about open work owed. Every wake for a held agent was declined, so a
    /// Result to its own question, or a closure poll waiting on its vote, arrived with no turn coming and its sender was told
    /// nothing is lost. The lift is the one moment that debt can be paid, so mail and polls count here too.
    /// </remarks>
    internal async Task<WakeOutcome?> WakeIfOwingAsync(
        AgentName agent, CancellationToken cancellationToken, string because = "it is no longer stopped, and work or mail is waiting for it", bool noted = true)
    {
        var owes = await UseConnectionAsync(
            async (connection, _, ct) =>
                // Only an agent that is still registered and not retired, as the restart wake asks: retirement is a person's
                // judgement, and a hold ending is not evidence against it.
                (await new AgentRepository(connection).GetAllAsync(ct).ConfigureAwait(false))
                    .Any(row => row.Name == agent && row.Status == AgentStatus.Active)
                && ((await _house.OutstandingToWakeForAsync(agent, ct).ConfigureAwait(false)).Count > 0
                || await new MessageRepository(connection).CountPendingAsync(agent, cancellationToken: ct).ConfigureAwait(false)
                + await new ConversationRepository(connection).CountOutstandingPollsAsync(agent, ct).ConfigureAwait(false) > 0),
            cancellationToken).ConfigureAwait(false);

        return owes ? RequestAttention(agent, because, noted) : null;
    }

    /// <summary>Pays what a hold put off, once a person has cleared it (SPEC.md §14).</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="spared">Whether the hold was a move's that had left the agent's process alone (<see cref="ForgetMove"/>).</param>
    /// <returns>A task that completes when it has been asked, or found to have nothing to do.</returns>
    /// <remarks>
    /// Not cancelled with the caller: the hold is already cleared in the store, and a person who closes the page in between must
    /// not leave the agent let go with its mail unasked for.
    /// </remarks>
    internal async Task LiftedAsync(AgentName agent, bool spared)
    {
        NoteLiftedWhileUp(agent, spared);

        await PayOwedAsync(agent, "it is no longer stopped, and work or mail is waiting for it").ConfigureAwait(false);
    }

    /// <summary>Tells an agent's node to let it go on, because the person took back their stop of it (SPEC.md §14).</summary>
    /// <param name="agent">The agent.</param>
    internal void TellCarryOn(AgentName agent)
    {
        // No stop is with the node any more, so the next one is sent though this process is the one it was for.
        _ = _stopAsked.TryRemove(agent.Value, out _);
        _ = _forgetWhenGone.TryRemove(agent.Value, out _);

        if (_nodes.TryGetValue(agent.Machine, out var node))
        {
            node.CarryOn(agent, IdentityOf(agent));
        }
    }

    /// <summary>Settles what a lifted hold owes once a person's start of the agent has been asked for (SPEC.md §14).</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="asked">Whether a node was asked.</param>
    /// <returns>A task that completes when the store has it.</returns>
    /// <remarks>
    /// With no node to ask the start stays owed, in the store too: the agent's machine pays it as it joins, if work or mail
    /// waits. Not cancelled with the caller, since the hold is lifted already.
    /// </remarks>
    internal async Task SettleLiftAsync(AgentName agent, bool asked)
    {
        if (asked)
        {
            _ = await UseConnectionAsync(
                (connection, _, ct) => new AgentRepository(connection).ClearOwedAsync(agent, RunId, ct),
                CancellationToken.None).ConfigureAwait(false);
        }
        else if (!IsHeld(agent))
        {
            _owed[agent.Value] = true;
        }
    }

    // Still up as a process Parley started, so the hold's stop has not taken it yet: remembered, and asked again when it goes.
    // Not one the hold spared: no stop waits for it, and the note would undo the person's next one (review, lens 1 run 22 on ef3ad74f).
    private void NoteLiftedWhileUp(AgentName agent, bool spared)
    {
        if (!spared && _attached.TryGetValue(agent.Value, out var sessions) && sessions.Any(session => session.StartedByParley))
        {
            _liftedWhileUp[agent.Value] = true;
        }
    }


    private void ScheduleWake(string machine, bool restart)
    {
        var wake = Task.Run(() => WakeOnceReattachedAsync(machine, restart), CancellationToken.None);

        _ = _restartWakes.AddOrUpdate(machine, wake, (_, earlier) => Task.WhenAll(earlier, wake));
    }

    /// <summary>
    /// Waits for processes that outlived the broker to attach again, then wakes the machine's agents that owe work (§14).
    /// </summary>
    /// <param name="machine">The machine whose node first joined.</param>
    /// <param name="restart">Whether to wake every agent that owes work (the resume policy's restart wake).</param>
    /// <returns>A task that completes when the wake is done or given up; it never faults.</returns>
    /// <remarks>
    /// <para>
    /// <b>Why it waits</b> (SPEC.md §11.1: a process left running is not started again while it runs): a broker restarted
    /// under its agents finds them detached until their adapters retry, and its node rejoins first. Woken at once, each agent
    /// owing work was started a second time beside its old process, both collected the same work in one checkout, and the
    /// old one could not be killed. After <see cref="RestartWakeDelay"/> the old process is attached again with a token no
    /// node holds, and <see cref="Ask"/> leaves it alone until it has gone (<see cref="_leftPassedOver"/>).
    /// </para>
    /// <para>
    /// <b>The wake is an extra</b>, so a failure, or the broker stopping, is forgotten and asked for again at the machine's
    /// next join. The work stays open and is flagged on the ordinary schedule meanwhile.
    /// </para>
    /// <para>
    /// <b>A lapsed hold waits too</b>, whatever the resume policy: the broker lifted it at its start, and woken at the join
    /// it started an agent whose editor session or left process had not attached again yet, two sessions in one checkout
    /// (review, lens 3 run B on d99806d9). So does the start that the end of a move owes (<see cref="EndMoveAsync"/>).
    /// </para>
    /// </remarks>
    private async Task WakeOnceReattachedAsync(string machine, bool restart)
    {
        try
        {
            var delay = RestartWakeDelay;

            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, Clock, _stopping.Token).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            Forget(machine, restart);

            return;
        }

        // Taken now, under the names they hold now, and only with a node to ask; a node that left keeps them for its next join.
        var lapsed = new List<AgentName>();

        if (_nodes.ContainsKey(machine))
        {
            foreach (var agent in OwedOn(machine))
            {
                if (_owed.TryRemove(agent.Value, out _))
                {
                    lapsed.Add(agent);
                }
            }
        }

        foreach (var agent in _nodes.ContainsKey(machine) ? SetupLeftOn(machine) : [])
        {
            if (!_setupLeft.TryRemove(agent, out _))
            {
                continue;
            }

            try
            {
                // The node reads the checkout again and starts it, or says once more why not.
                if (await WakeIfOwingAsync(agent, _stopping.Token, "its setup was wrong when its node left, and work or mail is waiting for it")
                        .ConfigureAwait(false) == WakeOutcome.Unreachable)
                {
                    _setupLeft[agent] = true;
                }
            }
            catch (Exception)
            {
                // As a lapse: asked again at the machine's next join.
                _setupLeft[agent] = true;
            }
        }

        if (restart)
        {
            try
            {
                // The node left while this waited, so there is nobody to ask: forgotten, for its next join to ask again.
                var asking = true;

                while (asking && !_nodes.ContainsKey(machine))
                {
                    _ = _resumedMachines.TryRemove(machine, out _);

                    // A join between the look and the forgetting found the machine still claimed and scheduled no restart
                    // wake, so it is claimed again and woken for here. A join after the forgetting claims it itself.
                    asking = _nodes.ContainsKey(machine) && _resumedMachines.TryAdd(machine, true);
                }

                if (asking)
                {
                    await WakeForOutstandingWorkAsync(machine, _stopping.Token).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                _ = _resumedMachines.TryRemove(machine, out _);
            }
        }

        foreach (var agent in lapsed)
        {
            await PayOwedAsync(agent, "it stopped being held while nothing could start it, and work or mail is waiting for it").ConfigureAwait(false);
        }
    }

    /// <summary>Asks for the start that a hold which ended owes, and clears it from the store once it has been asked for (SPEC.md §14).</summary>
    /// <param name="agent">The agent, already taken out of <see cref="_owed"/>.</param>
    /// <param name="because">Why it is asked, as the node's log says it.</param>
    /// <returns>A task that completes when it is paid, or put back to be paid later; it never faults.</returns>
    private async Task PayOwedAsync(AgentName agent, string because)
    {
        try
        {
            // Nobody to ask after all (the node left as this asked): kept for the next join, never lost (review, lens 1
            // run 2 on 6fde4ef3).
            var outcome = await WakeIfOwingAsync(agent, _stopping.Token, because).ConfigureAwait(false);

            if (outcome == WakeOutcome.Unreachable)
            {
                _owed[agent.Value] = true;

                return;
            }

            // **Passed over is not paid** (review, lens 2 run C on 5de89187): nothing was started, and the note the
            // start now waits on is memory. The store keeps the lapse until the left process's detach asks for it.
            if (outcome == WakeOutcome.LeftRunning)
            {
                _owedOnLeft[agent.Value] = true;

                return;
            }

            // **Paid, so the stored hold goes now and not before** (review, lens 1 run A on 6257cf80): until here a
            // broker that started again read the same lapse and owed the same turn. Guarded on the lapse itself, so a
            // person who held the agent again meanwhile keeps that hold. Not cancelled: the turn has been asked for.
            _ = await UseConnectionAsync(
                (connection, _, ct) => new AgentRepository(connection).ClearOwedAsync(agent, RunId, ct),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // As the restart wake: asked for again at the machine's next join, and the store still holds the lapse for a
            // broker that starts before it. A turn already asked may be asked again then, which is a turn, never a loss.
            _owed[agent.Value] = true;
        }
    }

    private List<AgentName> SetupLeftOn(string machine) =>
        [.. _setupLeft.Keys.Where(agent => string.Equals(agent.Machine, machine, StringComparison.Ordinal))];

    /// <summary>The agents on a machine whose hold lapsed and whose start is still owed.</summary>
    /// <param name="machine">The machine.</param>
    /// <returns>Their names as they stand now.</returns>
    private List<AgentName> OwedOn(string machine)
    {
        var names = new List<AgentName>();

        foreach (var name in _owed.Keys)
        {
            if (AgentName.TryCreate(name, out var agent) && string.Equals(agent.Machine, machine, StringComparison.Ordinal))
            {
                names.Add(agent);
            }
        }

        return names;
    }

    /// <summary>Clears from the store a lapse whose start a left process held up, once it is settled (SPEC.md §14).</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>A task that completes when the store has been written, or the writing given up.</returns>
    /// <remarks>
    /// Guarded on the lapse itself (<see cref="AgentRepository.ClearOwedAsync"/>), so a person who held the agent again
    /// meanwhile keeps that hold. A failure leaves the lapse stored, and the next start of the broker asks for the start
    /// again: a turn, never a loss.
    /// </remarks>
    private async Task ClearPaidAsync(AgentName agent)
    {
        try
        {
            _ = await UseConnectionAsync(
                (connection, _, ct) => new AgentRepository(connection).ClearOwedAsync(agent, RunId, ct),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Kept in the store, as the summary says.
        }
    }

    /// <summary>Gives a scheduled wake back, so the machine's next join asks for it again.</summary>
    /// <param name="machine">The machine.</param>
    /// <param name="restart">Whether the restart wake was part of it.</param>
    private void Forget(string machine, bool restart)
    {
        if (restart)
        {
            _ = _resumedMachines.TryRemove(machine, out _);
        }
    }

    /// <summary>
    /// Wakes the agents on a machine that owe work outstanding from before the broker started (§14).
    /// </summary>
    /// <param name="machine">The machine whose node has just joined.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>A task that completes when every waking has been asked for.</returns>
    /// <remarks>
    /// <para>
    /// <b>The resume policy decides only whether agents are woken, never whether the work survives.</b> The
    /// work is open under every policy. Under <c>always</c> this asks the machine to start or give a turn to
    /// each agent that owes some of it and that the resume gate permits; under <c>never</c> and <c>ask</c>
    /// it is not called, and the work is flagged on the ordinary schedule for the person to act on.
    /// </para>
    /// <para>
    /// Here rather than when the broker opens its store, because a node joining is the first moment an
    /// agent on its machine can be started at all.
    /// </para>
    /// </remarks>
    private async Task WakeForOutstandingWorkAsync(string machine, CancellationToken cancellationToken)
    {
        var owing = await UseConnectionAsync(
            async (connection, _, ct) =>
            {
                var agents = (await new AgentRepository(connection).GetAllAsync(ct).ConfigureAwait(false))
                    .Where(a => a.Status == AgentStatus.Active && a.Name.Machine == machine)
                    // The two broker-provided participants are hosted on no machine; their second half is the project,
                    // so a node that happens to share a project's name must not be taken to host them.
                    .Where(a => !PersonSeat.Is(a.Name) && !Facilitation.Is(a.Name))
                    .Select(a => a.Name)
                    .ToList();

                var due = new List<AgentName>();

                foreach (var agent in agents)
                {
                    if ((await _house.OutstandingToWakeForAsync(agent, ct).ConfigureAwait(false)).Count > 0)
                    {
                        due.Add(agent);
                    }
                }

                return due;
            },
            cancellationToken).ConfigureAwait(false);

        foreach (var agent in owing)
        {
            _ = RequestAttentionForMail(agent, "work was outstanding when the broker started");
        }
    }

    /// <summary>Records that a node began a turn for one of its agents (SPEC.md §11.6).</summary>
    /// <param name="machine">The reporting node's machine.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="startedUtc">When the turn began, as the node says.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Whether the report was accepted.</returns>
    public async Task<bool> TurnStartedAsync(
        string machine, AgentName agent, DateTimeOffset startedUtc, CancellationToken cancellationToken = default)
    {
        if (!Plausible(startedUtc) || !_nodes.TryGetValue(machine, out var reporter))
        {
            return false;
        }

        var before = await AcceptedTurnAsync(machine, agent, cancellationToken).ConfigureAwait(false);

        if (before is not { } waiting)
        {
            return false;
        }

        if (EndedSince(agent, startedUtc))
        {
            return true;
        }

        var running = new RunningTurn(startedUtc, machine, waiting);

        // A turn has begun, which is a person's start of an attached agent answered: it is no longer owed when the process goes.
        _ = _startWanted.TryRemove(agent.Value, out _);

        lock (_workGate)
        {
            // Its end may have landed since the look above.
            if (EndedSince(agent, startedUtc))
            {
                return true;
            }

            if (ReferenceEquals(
                _turns.AddOrUpdate(agent, running, (_, was) => was.Started > startedUtc ? was : running), running))
            {
                _linked.TurnStarted(agent, startedUtc);
            }
        }

        // The node may have left while the count was read, and its release swept the table before this landed. Taken
        // back, or the agent would read as working until its next report.
        if (!_nodes.TryGetValue(machine, out var still) || !ReferenceEquals(still, reporter))
        {
            _ = _turns.TryRemove(new KeyValuePair<AgentName, RunningTurn>(agent, running));
            return false;
        }

        return true;
    }

    // Whether the turn that began then has already been heard to end.
    private bool EndedSince(AgentName agent, DateTimeOffset startedUtc) =>
        _lastEnded.TryGetValue(agent, out var ends) && ends.Contains(startedUtc);

    /// <summary>Whether a node's word about when a turn began is within a day of this broker's clock.</summary>
    /// <param name="startedUtc">The node's time.</param>
    /// <returns>Whether to believe it.</returns>
    /// <remarks>
    /// Machines' clocks differ, so this is loose on purpose; what it stops is a start a year ahead, which would hold an
    /// agent "working" until then, or put a turn's end past the calendar.
    /// </remarks>
    private bool Plausible(DateTimeOffset startedUtc) =>
        (startedUtc - Clock.GetUtcNow()).Duration() <= LongestUnheard;

    /// <summary>The longest turn believed of a node when this broker did not hear it begin, and how far its clock may be from this one's.</summary>
    private static readonly TimeSpan LongestUnheard = TimeSpan.FromDays(1);

    /// <summary>Records that a node's turn for one of its agents ended (SPEC.md §11.6).</summary>
    /// <param name="machine">The reporting node's machine.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="ended">What the node said about the turn.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>Whether the report was accepted.</returns>
    /// <remarks>
    /// <para>
    /// <b>Recorded in <c>invocations</c> with waiting counts the broker took itself</b> — before from when it heard the turn
    /// begin, after from now — because they are its inbox, which the node cannot see. An end whose beginning this broker
    /// never heard (it restarted mid-turn) is still recorded, counting before as after: nothing better is known.
    /// </para>
    /// <para>
    /// <b>An end clears a running turn only if that turn is not newer than it.</b> A slow report of one turn's end arriving
    /// after the next turn's start must not make the agent read as idle while it works.
    /// </para>
    /// <para>
    /// <b>The end of a turn held as running here is taken however long it ran.</b> Its start was believed when it was reported, so it is not
    /// judged again: an agent whose machine slept over a weekend mid-turn read as working until something else ended that. Its length is held to
    /// a day past this broker's clock, as a start is. Any other end must have begun within a day and have run for no more than one.
    /// </para>
    /// </remarks>
    public async Task<bool> TurnEndedAsync(
        string machine, AgentName agent, EndedTurn ended, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ended);

        if (_turns.TryGetValue(agent, out var held) && held.Started == ended.StartedUtc)
        {
            var most = Clock.GetUtcNow() - held.Started + LongestUnheard;

            ended = ended.Elapsed > most ? ended with { Elapsed = most } : ended;
        }
        else if (!Plausible(ended.StartedUtc) || ended.Elapsed > LongestUnheard)
        {
            return false;
        }

        var after = await AcceptedTurnAsync(machine, agent, cancellationToken).ConfigureAwait(false);

        if (after is not { } waitingAfter)
        {
            return false;
        }

        long before;

        lock (_workGate)
        {
            var latest = !_lastEnded.TryGetValue(agent, out var ends) || ends.All(end => end < ended.StartedUtc);

            _ = _lastEnded.AddOrUpdate(agent, [ended.StartedUtc], (_, was) => [.. was.TakeLast(7), ended.StartedUtc]);

            before = _turns.TryGetValue(agent, out var running) && running.Started == ended.StartedUtc
                ? running.WaitingBefore
                : waitingAfter;

            if (running is not null && running.Started <= ended.StartedUtc)
            {
                _ = _turns.TryRemove(new KeyValuePair<AgentName, RunningTurn>(agent, running));
            }

            // When it stopped is when its last turn ended, as `invocations` has it below.
            _linked.TurnEnded(agent, ended.StartedUtc, ended.StartedUtc + ended.Elapsed, latest);
        }

        _ = await UseConnectionAsync(
            (connection, _, ct) => new InvocationRepository(connection).RecordAsync(
                agent,
                before,
                waitingAfter,
                ended.StartedUtc,
                ended.Elapsed,
                ended.Clean ? 0 : 1,
                ended.TimedOut,
                ended.CostUsd,
                ended.ModelTurns,
                ended.PermissionDenials,
                ct),
            cancellationToken).ConfigureAwait(false);

        // **A turn that ran out of time with mail still uncollected asks again** (lens 1 run 103). The node says nothing
        // while a reply is still owed to a turn that gave up, so such a turn spends the wake for the mail that arrived
        // meanwhile; once the agent finished, it sat idle with that mail and nothing coming. Mail only: work it already
        // collected is its own to finish, and a wedged agent costs one more turn per timeout, each shown timed out.
        // A closure poll waiting only on its vote is asked once (SPEC.md §6) and is not a message, so it counts too
        // (lens 1 run 104).
        if (ended.TimedOut
            && await UseConnectionAsync(
                async (connection, _, ct) =>
                    await new MessageRepository(connection).CountPendingAsync(agent, cancellationToken: ct).ConfigureAwait(false)
                    + await new ConversationRepository(connection).CountOutstandingPollsAsync(agent, ct).ConfigureAwait(false),
                cancellationToken).ConfigureAwait(false) > 0)
        {
            _ = RequestAttentionForMail(agent, "a turn ran out of time with mail still waiting");
        }

        return true;
    }

    /// <summary>Records what a node says about whether an agent's runner can take turns (SPEC.md §11.6).</summary>
    /// <param name="machine">The reporting node's machine.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="problem">Why it cannot, or null when it answered.</param>
    /// <param name="sequence">When the node read it, against its other readings.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Whether the report was accepted.</returns>
    /// <remarks>
    /// The same checks background work meets, for the same reasons (<see cref="BackgroundReportedAsync"/>). That it answered
    /// is held too, as no problem, so a slower report of an earlier failure finds something newer to lose to and does not
    /// bring the problem back.
    /// </remarks>
    public async Task<bool> RunnerReportedAsync(
        string machine, AgentName agent, RunnerProblem? problem, long sequence, CancellationToken cancellationToken = default)
    {
        if (!_nodes.TryGetValue(machine, out var reporter)
            || await AcceptedTurnAsync(machine, agent, cancellationToken).ConfigureAwait(false) is null)
        {
            return false;
        }

        // As for background work: a report from a connection that has left never overwrites what the one that joined since said.
        if (!_nodes.TryGetValue(machine, out var current) || !ReferenceEquals(current, reporter))
        {
            return false;
        }

        var said = new HeldProblem(machine, sequence, problem is null ? null : problem with { Since = Clock.GetUtcNow() });

        var held = _problems.AddOrUpdate(
            agent,
            said,
            (_, was) => was.Sequence > sequence
                ? was
                : said.Problem is { } now && was.Problem is { } before && before.Kind == now.Kind
                    ? said with { Problem = now with { Since = before.Since } }
                    : said);

        // The node may have left meanwhile, and its release swept the table before this landed (TurnStartedAsync).
        if (!_nodes.TryGetValue(machine, out var still) || !ReferenceEquals(still, reporter))
        {
            _ = _problems.TryRemove(new KeyValuePair<AgentName, HeldProblem>(agent, held));

            return false;
        }

        return held.Sequence == sequence;
    }

    /// <summary>Why an agent's runner cannot take turns, or null when nothing is known to stop it (SPEC.md §11.6).</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The problem, only while somebody reports the agent's turns: one opened outside Parley has none that Parley
    /// knows of.</returns>
    public RunnerProblem? Problem(AgentName agent) =>
        _problems.TryGetValue(agent, out var held) && TurnsReported(agent) ? held.Problem : null;

    /// <summary>Forgets why an agent's runner could not take turns, once a person has ended, held, retired or purged it.</summary>
    /// <param name="agent">The agent.</param>
    /// <remarks>
    /// Called once a stopped or held process has gone, and at once for a retirement or purge: nothing tries its runner again
    /// until something starts it, and its next turn says afresh. Kept, it would hold a banner after the cause had gone, and a
    /// purged name would hand it to a new agent of that name.
    /// </remarks>
    public void ForgetProblem(AgentName agent) => _ = _problems.TryRemove(agent, out _);

    /// <summary>How long a person's start waits for the node to say whether the agent's checkout is set up.</summary>
    /// <remarks>
    /// The node reads one small file and answers before it launches anything. Past this the start is answered as it was
    /// asked; a node that is slow still reports, and every surface then shows the reason.
    /// </remarks>
    public static readonly TimeSpan SetupPatience = TimeSpan.FromSeconds(5);

    /// <summary>Records what a node read of an agent's checkout (SPEC.md §11.6).</summary>
    /// <param name="machine">The reporting node's machine.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="problem">Why its tools would have no name, or null when they would.</param>
    /// <param name="starting">Whether the node is starting it now.</param>
    /// <param name="sequence">When the node read it, against its other readings.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>Whether the report was accepted.</returns>
    /// <remarks>
    /// <b>While it is wrong, no turn is coming to an agent that is not running, so no claim is kept that one is</b>; and once it is right, the work that waited
    /// is asked for, with nobody pressing anything. A hold is honoured there as it is for every wake (<see cref="Ask"/>).
    /// </remarks>
    public async Task<bool> SetupReportedAsync(
        string machine,
        AgentName agent,
        SetupProblem? problem,
        bool starting,
        long sequence,
        CancellationToken cancellationToken = default)
    {
        // An agent nothing has registered yet can still be started (§10.2), so one its node says it can start counts too.
        if (!_nodes.TryGetValue(machine, out var reporter)
            || (await AcceptedTurnAsync(machine, agent, cancellationToken).ConfigureAwait(false) is null
                && !(string.Equals(agent.Machine, machine, StringComparison.Ordinal) && TurnsReported(agent)))
            || !_nodes.TryGetValue(machine, out var current)
            || !ReferenceEquals(current, reporter))
        {
            return false;
        }

        // Read before one already held: it changes nothing here or in the store.
        if (_setups.TryGetValue(agent, out var later) && later.Sequence > sequence)
        {
            return false;
        }

        // A missing folder's time is the store's, which outlives the node and this broker; any other reason's is when it was heard.
        var missing = await FolderReadAsync(agent, problem, reporter, sequence, cancellationToken).ConfigureAwait(false);

        SetupProblem? before = null;
        var said = new HeldSetup(reporter, sequence, problem is null ? null : problem with { Since = missing ?? Clock.GetUtcNow() });
        var held = _setups.AddOrUpdate(
            agent,
            _ =>
            {
                before = null;

                return said;
            },
            (_, was) =>
            {
                before = was.Problem;

                return was.Sequence > sequence
                    ? was
                    : missing is null && said.Problem is { } now && was.Problem is { } then && then.Kind == now.Kind
                        ? said with { Problem = now with { Since = then.Since } }
                        : said;
            });

        // The node may have left meanwhile, and its release swept the table before this landed (TurnStartedAsync).
        if (!_nodes.TryGetValue(machine, out var still) || !ReferenceEquals(still, reporter))
        {
            _ = _setups.TryRemove(new KeyValuePair<AgentName, HeldSetup>(agent, held));

            return false;
        }

        if (held.Sequence != sequence)
        {
            return false;
        }

        // One its node started and has attached is given its turns whatever its setup says, so the turn asked of it is still coming.
        // Let go here, the claim was made again by every message, and each bought a turn of its own.
        var attached = _attached.TryGetValue(agent.Value, out var sessions) && sessions.Any(static session => session.StartedByParley);

        if (problem is not null && !attached)
        {
            _ = _pending.TryRemove(agent.Value, out _);
        }

        if (_setupHeard.TryRemove(agent, out var waiting))
        {
            _ = waiting.TrySetResult();
        }

        // Nothing is wrong and the node is not starting it: a start asked for here was undone by a stop asked through another
        // project, so none is coming and the next work asks again. One its node has attached was asked for a turn, not a start.
        if (problem is null && before is null && !starting && !attached)
        {
            _ = _pending.TryRemove(agent.Value, out _);

            // Work that came as the stop was asked may have been told that start was coming, so it asks for its own. Taken, and not
            // noted again by that, so a second stop with nothing new does not ask once more.
            if (_attentionWanted.TryRemove(agent.Value, out var wanted) && (Clock.GetUtcNow() - wanted).Duration() < StopCrossing)
            {
                _ = await WakeIfOwingAsync(
                    agent, CancellationToken.None, "work arrived as it was being stopped through another project", noted: false).ConfigureAwait(false);
            }
        }

        if (problem is null && before is not null && !starting)
        {
            _ = _pending.TryRemove(agent.Value, out _);

            // Not cancelled with the report: it is recorded, so one sent again would find nothing changed and wake nobody.
            _ = await WakeIfOwingAsync(agent, CancellationToken.None, "its setup was put right, and work or mail is waiting for it")
                .ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>Why an agent's checkout gives its tools no name, or null when nothing is known to stop it (SPEC.md §11.6).</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The problem, never while a session of the agent is attached: that one took its name before the file changed.</returns>
    public SetupProblem? Setup(AgentName agent) =>
        _setups.TryGetValue(agent, out var held) && TurnsReported(agent) && SessionsFor(agent) == 0 ? held.Problem : null;

    /// <summary>Forgets what a node read of an agent's checkout, once a person has purged the agent.</summary>
    /// <param name="agent">The agent.</param>
    public void ForgetSetup(AgentName agent)
    {
        _ = _setups.TryRemove(agent, out _);
        _ = _setupLeft.TryRemove(agent, out _);
    }

    /// <summary>Records that an agent's start or turn waits for memory on its machine, or that it no longer does (SPEC.md §11.6).</summary>
    /// <param name="machine">The node's machine.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="wait">The wait, or null when nothing of it waits.</param>
    /// <param name="sequence">When the node read it: an older reading than the one held changes nothing.</param>
    /// <param name="cancellationToken">Cancels the read of the registry.</param>
    /// <returns>Whether it was taken.</returns>
    public async Task<bool> MemoryReportedAsync(
        string machine, AgentName agent, MemoryWait? wait, long sequence, CancellationToken cancellationToken = default)
    {
        // As for a setup: an agent nothing has registered yet can still be started, and so can wait.
        if (!_nodes.TryGetValue(machine, out var reporter)
            || (await AcceptedTurnAsync(machine, agent, cancellationToken).ConfigureAwait(false) is null
                && !(string.Equals(agent.Machine, machine, StringComparison.Ordinal) && TurnsReported(agent)))
            || !_nodes.TryGetValue(machine, out var current)
            || !ReferenceEquals(current, reporter))
        {
            return false;
        }

        var said = new HeldWait(reporter, sequence, wait);
        var held = _memoryWaits.AddOrUpdate(agent, said, (_, was) => ReferenceEquals(was.Node, reporter) && was.Sequence > sequence ? was : said);

        // The node may have left meanwhile, and its release swept the table before this landed (TurnStartedAsync).
        if (!_nodes.TryGetValue(machine, out var still) || !ReferenceEquals(still, reporter))
        {
            _ = _memoryWaits.TryRemove(new KeyValuePair<AgentName, HeldWait>(agent, held));

            return false;
        }

        // The session that asked closed while its node was away.
        if (wait is { Opened: true } && ReferenceEquals(held, said) && _openedAsked.ContainsKey(agent))
        {
            TakeOpenedBack(agent);
        }

        if (wait is not null && ReferenceEquals(held, said))
        {
            // Said by a node that was away, or that began to hold it as the act reached this broker. Retirement and a hold are
            // looked up, since they outlast this broker and the note does not.
            if (_unwanted.ContainsKey(agent)
                || _held.ContainsKey(agent.Value)
                || await UseConnectionAsync(
                    (connection, _, ct) => new AgentRepository(connection).IsRetiredAsync(agent, cancellationToken: ct), cancellationToken).ConfigureAwait(false))
            {
                // Only what waits. A start taken back before a hold is still owed once it is lifted, and the act that made any
                // other unwanted has dealt with the note itself.
                TellForget(agent, startOnly: false);
            }
            else if (OpenOutside(agent))
            {
                TakeStartBack(agent, waits: false);

                // The session went between the look and the note, and its detach found nothing to take.
                if (!_attached.ContainsKey(agent.Value) && _startTakenBack.TryRemove(agent.Value, out _))
                {
                    _ = await WakeIfOwingAsync(agent, CancellationToken.None, StartOwedAgain).ConfigureAwait(false);
                }
            }
        }

        // A person who just asked for this start is told that it waits, rather than kept waiting for its setup to be read.
        if (wait is not null && ReferenceEquals(held, said) && _setupHeard.TryRemove(agent, out var waiting))
        {
            _ = waiting.TrySetResult();
        }

        return ReferenceEquals(held, said);
    }

    /// <summary>The start or turn an agent's node holds until its machine has memory for it, or null when none waits.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The wait.</returns>
    public MemoryWait? MemoryWait(AgentName agent) =>
        _memoryWaits.TryGetValue(agent, out var held) ? held.Wait : null;

    /// <summary>How long a node has to say whether a command may start. The command waits for it, so it is short.</summary>
    internal static readonly TimeSpan RoomPatience = TimeSpan.FromSeconds(2);

    /// <summary>Asks an agent's node whether it may start a heavy command (SPEC.md §11.6).</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="launchToken">The launch token of the session that asks, or empty for one a person opened.</param>
    /// <param name="subAgent">Whether a sub-agent of that session asks.</param>
    /// <param name="kind">The kind of command, or empty when the hook did not say.</param>
    /// <param name="cancellationToken">Ends with the call.</param>
    /// <returns>The node's answer, or that it may where no node answers in time.</returns>
    public async Task<RoomReply> AskRoomAsync(AgentName agent, string launchToken, bool subAgent, string kind, CancellationToken cancellationToken)
    {
        _ = _unwanted.TryRemove(agent, out _);

        // Only for one that is attached, whose going is what takes the note away.
        if (!IsCurrentLaunch(agent, launchToken) && OpenedHere(agent))
        {
            _openedAsked[agent] = true;
        }

        var token = Guid.NewGuid().ToString("N");
        var answer = new TaskCompletionSource<RoomReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        _roomAsked[token] = answer;

        try
        {
            return _nodes.TryGetValue(agent.Machine, out var node) && node.AskRoom(agent, IdentityOf(agent), token, launchToken, subAgent, kind)
                ? await answer.Task.WaitAsync(RoomPatience, cancellationToken).ConfigureAwait(false)
                : default;
        }
        catch (TimeoutException)
        {
            return default;
        }
        finally
        {
            _ = _roomAsked.TryRemove(token, out _);
        }
    }

    /// <summary>Takes a node's answer to <see cref="AskRoomAsync"/>.</summary>
    /// <param name="token">The question's. One nobody waits for any more is ignored.</param>
    /// <param name="answer">The answer.</param>
    public void RoomAnswered(string token, RoomReply answer)
    {
        if (_roomAsked.TryRemove(token, out var asked))
        {
            _ = asked.TrySetResult(answer);
        }
    }

    /// <summary>Has an agent's node take back what waits for memory for it, so that nothing starts it later (SPEC.md §11.6).</summary>
    /// <param name="agent">The agent.</param>
    /// <remarks>
    /// <b>A start asked for and not come up counts as one that may wait</b>: the node's word that it does may still be on its way.
    /// </remarks>
    public void ForgetWaiting(AgentName agent)
    {
        _ = _startTakenBack.TryRemove(agent.Value, out _);
        _unwanted[agent] = true;
        TellForget(agent, startOnly: false);
    }

    private const string StartOwedAgain = "a session somebody opened has closed, and work or mail is waiting for it";

    /// <summary>Takes back a start asked for an agent somebody has opened, and notes that it is owed again once they close it.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="waits">Whether its node is known to hold a start of it.</param>
    /// <remarks>
    /// <b>The claim goes with the start.</b> Left behind, it told every sender for the next two minutes that a start was coming when
    /// none was, and kept the next wake from asking.
    /// </remarks>
    private void TakeStartBack(AgentName agent, bool waits)
    {
        TellForget(agent, startOnly: true);

        lock (_claimAndNote)
        {
            if (_pending.TryRemove(agent.Value, out _) || waits)
            {
                _startTakenBack[agent.Value] = true;
            }
        }
    }

    private bool OpenedHere(AgentName agent) =>
        _attached.TryGetValue(agent.Value, out var sessions) && sessions.Any(static session => !session.StartedByParley);

    /// <summary>Takes back the command that a session somebody opened waited to run, once no such session is left to run it.</summary>
    /// <param name="agent">The agent. Its own process may still be attached: that one's turn and command stay.</param>
    /// <remarks>With no node joined the note is kept, and what its node says when it is back brings this again.</remarks>
    private void TakeOpenedBack(AgentName agent)
    {
        if (!OpenedHere(agent)
            && _nodes.TryGetValue(agent.Machine, out var node)
            && (_openedAsked.TryRemove(agent, out _) || MemoryWait(agent) is { Opened: true }))
        {
            node.ForgetOpened(agent);
        }
    }

    /// <summary>Records that an agent's node keeps a start asked for here until no project says that the agent is stopped.</summary>
    /// <param name="machine">The node's machine.</param>
    /// <param name="agent">The agent.</param>
    /// <returns>A task that completes when a start nobody wants any more has been taken back.</returns>
    internal async Task StartKeptAsync(string machine, AgentName agent)
    {
        if (agent.Machine != machine || !_nodes.ContainsKey(machine))
        {
            return;
        }

        _startKept[agent.Value] = true;

        // It was retired or purged as the node said so, or somebody has opened the agent since it was asked for.
        if (_unwanted.ContainsKey(agent))
        {
            TellForget(agent, startOnly: false);
        }
        else if (OpenOutside(agent))
        {
            TakeStartBack(agent, waits: true);

            // The session went between the look and the note, and its detach found nothing to take.
            if (!_attached.ContainsKey(agent.Value) && _startTakenBack.TryRemove(agent.Value, out _))
            {
                _ = await WakeIfOwingAsync(agent, CancellationToken.None, StartOwedAgain).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Records that an agent was retired or reinstated, and tells its machine's node whom the person has stopped now.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="retired">Whether it is retired.</param>
    internal void MarkRetired(AgentName agent, bool retired)
    {
        if (retired)
        {
            _retired[agent.Value] = true;
        }
        else
        {
            _ = _retired.TryRemove(agent.Value, out _);
        }

        TellStopped(agent.Machine);
    }

    private void TellForget(AgentName agent, bool startOnly)
    {
        if (_nodes.TryGetValue(agent.Machine, out var node)
            && (_startKept.TryRemove(agent.Value, out _) | (_pending.ContainsKey(agent.Value) || MemoryWait(agent) is not null)))
        {
            node.ForgetWaiting(agent, startOnly);
        }
    }

    /// <summary>Lets through what waits for memory for an agent, because the person asked for it anyway.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>Whether anything waited and its node was told.</returns>
    public bool LetThrough(AgentName agent) =>
        _memoryWaits.TryGetValue(agent, out var held) && held.Wait is not null && held.Node.LetThrough(agent);

    /// <summary>Whether an agent's node, joined now, has read its checkout and found it set up (SPEC.md §11.6).</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>False while nothing has been read, which is not the same as nothing being wrong.</returns>
    public bool SetupRight(AgentName agent) =>
        _setups.TryGetValue(agent, out var held) && held.Problem is null && TurnsReported(agent);

    /// <summary>A person's start: asks the agent's node, and waits a moment for it to say whether the checkout is set up.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="because">Why, for whoever reads the node's log.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>Whether a node was asked, and why the agent was not started when its setup is wrong.</returns>
    public async Task<(bool Asked, SetupProblem? Setup)> StartForPersonAsync(
        AgentName agent, string because, CancellationToken cancellationToken)
    {
        // Listened for before the node is asked, so an answer that comes at once is not missed.
        var heard = _setupHeard.GetOrAdd(agent, static _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var asked = Ask(agent, because, person: true);

        // Only a start is read for: a turn goes to a process that is attached, which has its name.
        if (asked is not WakeOutcome.Started)
        {
            return (asked is WakeOutcome.AlreadyRunning, null);
        }

        try
        {
            await heard.Task.WaitAsync(SetupPatience, Clock, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return (true, null);
        }

        return (true, Setup(agent));
    }

    /// <summary>A person's restart: asks the agent's node, and waits a moment for it to say whether the checkout is set up.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="because">Why, for whoever reads the node's log.</param>
    /// <param name="now">Whether to end it without waiting for its turn.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>What came of asking, and why the node left it running instead, when its setup is wrong.</returns>
    public async Task<(StopOutcome Asked, SetupProblem? Setup)> RestartForPersonAsync(
        AgentName agent, string because, bool now, CancellationToken cancellationToken)
    {
        var heard = _setupHeard.GetOrAdd(agent, static _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var asked = RequestStop(agent, restart: true, because, now);

        if (asked is not StopOutcome.Sent)
        {
            return (asked, null);
        }

        try
        {
            await heard.Task.WaitAsync(SetupPatience, Clock, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return (asked, null);
        }

        // As the node just said it, and not Setup(agent), which says nothing of an agent that is attached.
        return (asked, _setups.TryGetValue(agent, out var held) ? held.Problem : null);
    }

    /// <summary>When the turn running now for an agent began, or null when none is.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The start.</returns>
    public DateTimeOffset? TurnRunningSince(AgentName agent) =>
        _turns.TryGetValue(agent, out var running) ? running.Started : null;

    /// <summary>Records that a node is about to start an agent with a token in its environment (SPEC.md §11.7).</summary>
    /// <param name="machine">The reporting node's machine.</param>
    /// <param name="agent">The agent it is starting.</param>
    /// <param name="token">The token it chose for this launch.</param>
    /// <param name="sequence">The node's reading number when it launched, so the last process's readings, lower, change
    /// nothing once this lands; 0 when it gave none.</param>
    /// <param name="freshStart">Whether the agent was not running and was started, rather than restarted or announced again.</param>
    /// <returns>Whether the report was accepted.</returns>
    /// <remarks>
    /// Only from the node joined for the agent's machine, and never for the person or Parley, whom no node starts — the
    /// same checks a turn report meets. A newer launch's token replaces an older one's, which is what a restart is.
    /// </remarks>
    public bool LaunchReported(string machine, AgentName agent, string token, long sequence = 0, bool freshStart = false)
    {
        if (PersonSeat.Is(agent)
            || Facilitation.Is(agent)
            || string.IsNullOrWhiteSpace(token)
            || token.Length > 128
            || !_nodes.TryGetValue(machine, out var reporter)
            || !string.Equals(agent.Machine, machine, StringComparison.Ordinal))
        {
            return false;
        }

        // A new process has no background work yet: what the last one had running went with it. The same token again is a
        // node telling a broker about a process it already runs, whose count stands.
        var fresh = !_launches.TryGetValue(agent, out var was) || !string.Equals(was.Token, token, StringComparison.Ordinal);

        // Held with the connection that holds the machine now, so that connection's release takes the token with it
        // (ReleaseNodeAsync), and a node that rejoins and announces the process again puts it back. Recorded before the
        // old words are forgotten, so a describe landing in between is said under this launch, not the last.
        _launches[agent] = (token, reporter);
        PlaceRuns(agent, reporter, sequence);

        if (fresh)
        {
            lock (_workGate)
            {
                _linked.Launched(
                    agent, token, _attached.ContainsKey(agent.Value), ForgetBackground(machine, agent, token, sequence), Clock.GetUtcNow());
            }

            // **A start lets go of what the last process's runner said; a restart keeps it until the new process says**
            // (SPEC.md §11.6). Held as nothing known at this launch's reading, as background work is, so a late report of
            // the last process, numbered lower, cannot bring the reason back to a process that has said nothing yet (review,
            // lens 2 on 2a1648a0). Told by the node to every project it is in, so none holds it on past the person's start.
            if (freshStart)
            {
                var unknown = new HeldProblem(machine, sequence, null);
                _ = _problems.AddOrUpdate(
                    agent,
                    unknown,
                    (_, was) => sequence > 0 && was.Sequence > sequence
                        ? was
                        : unknown with { Sequence = Math.Max(was.Sequence, sequence) });
            }
        }

        // A hold made while its node was away asked nobody, and the node's return announces the process again: it is asked
        // to stop now, as the hold would have (SPEC.md §14). Otherwise it ran on, held and given no turns, read on every
        // surface as stopping once its turn ends (review, lens 1 run 3 on 6fde4ef3). Not when this connection already holds a stop
        // for this very process, and said plainly, because the hold may have been made while the node was here.
        // The hold is looked at after its move, which is forgotten after the hold is lifted: one ending now stops nothing.
        if (_attached.TryGetValue(agent.Value, out var sessions)
            && sessions.Any(HoldStops)
            && _held.ContainsKey(agent.Value)
            && !(_stopAsked.TryGetValue(agent.Value, out var asked)
                 && string.Equals(asked.Launch, token, StringComparison.Ordinal)
                 && _nodes.TryGetValue(machine, out var current)
                 && ReferenceEquals(asked.Node, current)))
        {
            _ = RequestStop(agent, restart: false, "it is stopped");
        }

        TakenBack(agent);

        return true;
    }

    /// <summary>Asks a turn for what a wake passed over while a process read as left running, once its node has taken it back.</summary>
    /// <param name="agent">The agent whose launch was just reported.</param>
    /// <remarks>
    /// <para>
    /// <b>The note does not outlive the node taking the process back</b> (SPEC.md §11.1; review, lens 1 run A on 5de89187).
    /// After a broker restart a resident's adapter can attach before its node announces it again, so it reads as left
    /// running and a message's wake is passed over. Once it is the node's own, nothing would ask for that mail until the
    /// process went, and a person's stop meanwhile was followed by a start. The note is taken now and the turn asked of the
    /// supervised process, as a wake that finds such a session attached asks it (<see cref="PassedOver"/>).
    /// </para>
    /// <para>
    /// <b>A lapse whose start waited on the note is paid by that turn</b>, and cleared from the store once it is asked;
    /// when nobody could be asked it goes back to <see cref="_owed"/> for the machine's next join.
    /// </para>
    /// </remarks>
    private void TakenBack(AgentName agent)
    {
        if (!_attached.TryGetValue(agent.Value, out var sessions)
            || sessions.IsEmpty
            || sessions.Any(Left)
            || !(_leftPassedOver.TryRemove(agent.Value, out _) | (!OpenOutside(agent) && _startTakenBack.TryRemove(agent.Value, out _))))
        {
            return;
        }

        var outcome = RequestAttentionForMail(agent, "its node took back a process a wake had passed over as left running");

        if (!_owedOnLeft.TryRemove(agent.Value, out _))
        {
            return;
        }

        if (outcome == WakeOutcome.Unreachable)
        {
            _owed[agent.Value] = true;
        }
        else
        {
            // Not awaited: a report from the node is answered at once, and the clearing gives up quietly (a turn, never a loss).
            _ = ClearPaidAsync(agent);
        }
    }

    /// <summary>Records what a node says an agent has running in the background (SPEC.md §11.6).</summary>
    /// <param name="machine">The reporting node's machine.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="tasks">How many.</param>
    /// <param name="running">Each task the node named: the runner's id, kind and label (feature 043).</param>
    /// <param name="sequence">When the node read it, against its other readings: a report older than the one held from the
    /// same node changes nothing.</param>
    /// <param name="turnOver">Whether the node says that no turn is still to read what ended before: the one that did has just ended, or none
    /// began.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Whether the report was accepted.</returns>
    /// <remarks>
    /// <para>
    /// The same checks a turn report meets. Held in memory with the node that said it, as a running turn is, so a node that
    /// leaves takes its word with it.
    /// </para>
    /// <para>
    /// <b>Every entry is held to the rules again here</b>, not taken on the node's word: an id the runner could not have
    /// given drops its entry, a label is cut and neutralised, the list is bounded, and an id named twice is named once. The
    /// count stands whatever the list holds.
    /// </para>
    /// </remarks>
    public async Task<bool> BackgroundReportedAsync(
        string machine,
        AgentName agent,
        int tasks,
        IEnumerable<BackgroundTask> running,
        long sequence,
        bool turnOver = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(running);

        if (tasks is < 0 or > MostBackgroundTasks
            || !_nodes.TryGetValue(machine, out var reporter)
            || await AcceptedTurnAsync(machine, agent, cancellationToken).ConfigureAwait(false) is null)
        {
            return false;
        }

        // Looking the agent up waits on the store, and the node may have left and another joined meanwhile: a report from the
        // connection that left changes nothing, so it never overwrites or clears what the one that joined since has said.
        if (!_nodes.TryGetValue(machine, out var current) || !ReferenceEquals(current, reporter))
        {
            return false;
        }

        var named = new List<BackgroundTask>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var task in running)
        {
            if (named.Count == Math.Min(tasks, BackgroundTaskText.MostTasks))
            {
                break;
            }

            if (BackgroundTaskText.IsTaskId(task.Id) && seen.Add(task.Id))
            {
                named.Add(new BackgroundTask(task.Id, task.Kind, BackgroundTaskText.Name(task.Name).Text));
            }
        }

        // A report of none is held too, as nothing running, so a reading the node sent earlier and that lands later still
        // finds something newer to lose to.
        var written = new BackgroundWork(tasks, machine, named, sequence);

        lock (_workGate)
        {
            BackgroundWork? before;

            while (true)
            {
                if (_background.TryGetValue(agent, out var held))
                {
                    // **Older than what is held: it changes nothing.** The node sends from its runner's notices and from a
                    // rejoin's reading, and nothing orders the two; taking the older last would show work that has ended, or end
                    // work still running and forget the agent's words for it (lens 1 run 1 on #115). Only one node is heard for
                    // an agent, the one joined for the machine its name carries, and its leaving clears what it said, so every
                    // number held was that node's.
                    if (held.Sequence > sequence)
                    {
                        return false;
                    }

                    if (_background.TryUpdate(agent, written, held))
                    {
                        before = held;
                        break;
                    }
                }
                else if (_background.TryAdd(agent, written))
                {
                    before = null;
                    break;
                }
            }

            var words = _described.TryGetValue(agent, out var said) ? said : DescribedTasks.None;

            _linked.Listed(
                agent,
                named.Select(task => (task.Id, words.Find(task.Id)?.Link)),
                sequence,
                TurnRunningSince(agent),
                turnOver,
                Clock.GetUtcNow());

            // A task the last report listed and this one does not has ended: its words go now, so words for work that is over
            // never push out words for work still running when the oldest are dropped past the bound. Only the list this
            // report replaced: a task begun since keeps its words.
            if (before is not null)
            {
                var listed = named.Select(task => task.Id).ToHashSet(StringComparer.Ordinal);
                ForgetWords(agent, before.Named.Select(task => task.Id).Where(id => !listed.Contains(id)));
            }
        }

        // The node may have left while the agent was looked up, and its release swept the table before this landed. Only
        // what this report wrote is taken back: a node that has rejoined since may have said something newer.
        if (!_nodes.TryGetValue(machine, out var still) || !ReferenceEquals(still, reporter))
        {
            _ = _background.TryRemove(new KeyValuePair<AgentName, BackgroundWork>(agent, written));

            return false;
        }

        return true;
    }

    /// <summary>The most background tasks a report may claim.</summary>
    /// <remarks>Far past anything a session runs; what it stops is a number nobody could read.</remarks>
    internal const int MostBackgroundTasks = 10_000;

    /// <summary>How many background tasks an agent has running, as its node last said; zero when none or nobody says.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The count.</returns>
    /// <remarks>
    /// Only while its turns are reported and it runs: a process that ended, or one opened outside Parley, has none that
    /// Parley knows of.
    /// </remarks>
    public int BackgroundTasks(AgentName agent) => Running(agent)?.Tasks ?? 0;

    /// <summary>Each background task an agent has running, by name, as far as its node named them (feature 043).</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The tasks in the runner's order, each named by the agent's own words where it gave them, else by the
    /// runner's; empty whenever <see cref="BackgroundTasks"/> is zero.</returns>
    /// <remarks>
    /// The person's view only: an agent operation never reads this (SPEC.md §10.1). What the agent said about a task shows
    /// only while the node lists that task, so words about a task that has ended, or one never started, are never shown.
    /// </remarks>
    public IReadOnlyList<BackgroundTask> RunningTasks(AgentName agent)
    {
        if (Running(agent) is not { } work)
        {
            return [];
        }

        var said = _described.TryGetValue(agent, out var described) ? described : DescribedTasks.None;

        return [.. work.Named.Select(task => said.Find(task.Id) is { } words
            ? task with { Name = words.Name, Description = words.Description, Link = words.Link, Said = true }
            : task)];
    }

    /// <summary>Records an agent's own words for one of its background tasks (SPEC.md §10.1).</summary>
    /// <param name="agent">The agent, as attached: the caller, never a name it gave.</param>
    /// <param name="taskId">The runner's id for the task.</param>
    /// <param name="name">What it is doing.</param>
    /// <param name="description">One or two sentences about it, or empty.</param>
    /// <param name="link">Where the person can read more, or empty.</param>
    /// <returns>What was kept.</returns>
    /// <remarks>
    /// <para>
    /// <b>Kept whether or not the task is running yet</b>: the agent's call and its node's report race, and either can land
    /// first. It is shown once the node lists the id (<see cref="RunningTasks"/>), and goes when the agent's background work
    /// ends or a new process is launched under its name. So the answer says nothing about the task, which is turn
    /// information an agent does not read.
    /// </para>
    /// <para>
    /// At most <see cref="BackgroundTaskText.MostTasks"/> per agent, the oldest dropped first, so an agent describing ids
    /// without end holds a bounded amount. Describing an id again replaces what was said.
    /// </para>
    /// <para>
    /// Refused for the person seat and Parley, which run no background work, and for a caller that is not attached, so no
    /// words are held for an agent before it runs. Kept with the launch the words were said under, so a new process clears
    /// them and the same process announced again keeps them.
    /// </para>
    /// </remarks>
    public TaskDescribed DescribeBackgroundTask(AgentName agent, string? taskId, string? name, string? description, string? link)
    {
        if (PersonSeat.Is(agent) || Facilitation.Is(agent))
        {
            return TaskDescribed.Refusal("Only an agent describes background work; the person and Parley run none.");
        }

        if (!_attached.TryGetValue(agent.Value, out var sessions) || sessions.IsEmpty)
        {
            return TaskDescribed.Refusal("Only an attached agent describes its background work.");
        }

        if (!BackgroundTaskText.IsTaskId(taskId))
        {
            return TaskDescribed.Refusal("The task id is not one the runner gives: 1 to 64 letters, digits, hyphens and underscores, as the tool's result says it.");
        }

        var named = BackgroundTaskText.Name(name);

        if (named.Text.Length == 0)
        {
            return TaskDescribed.Refusal("A name is needed: what the task is doing, in a few words.");
        }

        var told = BackgroundTaskText.Description(description);
        var linked = string.IsNullOrWhiteSpace(link) ? null : BackgroundTaskText.Link(link);
        var dropped = !string.IsNullOrWhiteSpace(link) && linked is null
            ? "Only exchange #N, conversation:<id>, file:<name> for a file placed in Parley, or an https address of a named host (not an address in numbers, not localhost) of at most 500 characters is kept."
            : string.Empty;

        var words = new SaidWords(taskId!, named.Text, told.Text, linked);
        var launch = _launches.TryGetValue(agent, out var launched) ? launched.Token : null;

        lock (_workGate)
        {
            _ = _described.AddOrUpdate(
                agent,
                _ => DescribedTasks.None.With(words, launch),
                (_, held) => held.With(words, launch));

            _linked.Described(agent, words.Id, linked);
        }

        return new TaskDescribed(true, string.Empty, named.Cut, told.Cut, dropped);
    }

    /// <summary>What is known of an agent's turns and of its background work, read at one moment (SPEC.md §11.6).</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="last">How its last turn ended, or null when none is recorded.</param>
    /// <returns>The standing.</returns>
    public TurnStanding Standing(AgentName agent, LatestTurn? last)
    {
        lock (_workGate)
        {
            var running = TurnRunningSince(agent);

            return new TurnStanding(
                TurnsReported(agent),
                running,
                last?.EndedUtc,
                last?.Clean ?? false,
                last?.PermissionDenials ?? 0,
                BackgroundTasks(agent),
                RunningTasks(agent),
                Problem(agent),
                Setup(agent),
                SetupRight(agent),
                MemoryWait(agent),
                _linked.Ended(agent, alive: running is not null || _attached.ContainsKey(agent.Value)));
        }
    }

    /// <summary>Forgets what an agent's ended work was for, once it has been purged: a new agent of that name did none of it.</summary>
    /// <param name="agent">The agent.</param>
    public void ForgetLinkedWork(AgentName agent)
    {
        lock (_workGate)
        {
            _linked.Forget(agent);
        }
    }

    /// <summary>What the node said is running, while it says so and the agent runs; null otherwise.</summary>
    /// <remarks>
    /// Only while its turns are reported and it runs: a process that ended, or one opened outside Parley, has none that
    /// Parley knows of.
    /// </remarks>
    private BackgroundWork? Running(AgentName agent) =>
        _background.TryGetValue(agent, out var work)
        && TurnsReported(agent)
        && _attached.TryGetValue(agent.Value, out var sessions)
        && !sessions.IsEmpty
            ? work
            : null;

    /// <summary>Forgets an agent's words for tasks that have ended.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="ids">The tasks that ended.</param>
    private void ForgetWords(AgentName agent, IEnumerable<string> ids)
    {
        var ended = ids.ToHashSet(StringComparer.Ordinal);

        while (_described.TryGetValue(agent, out var held))
        {
            var left = held.Without(ended);

            if (left.Words.IsEmpty
                ? _described.TryRemove(new KeyValuePair<AgentName, DescribedTasks>(agent, held))
                : _described.TryUpdate(agent, left, held))
            {
                return;
            }
        }
    }

    /// <summary>Forgets what an agent had running in the background, and its words about it when they were said under
    /// another launch.</summary>
    /// <param name="machine">The node that launched it.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="token">The launch now running under the name.</param>
    /// <param name="sequence">The node's reading number at the launch.</param>
    /// <remarks>
    /// A new process has started nothing yet, and what the agent said was about work of the last one. The same launch
    /// announced again (a node that left and came back) keeps the words: its next report names the same tasks, and the
    /// agent will not describe them again. Words said while no launch was known take this one; were it a new process's,
    /// they show only for an id its node lists, which a runner's random ids do not repeat.
    /// </remarks>
    /// <returns>Whether what runs was reported after the launch, and so is the new process's own and stays.</returns>
    private bool ForgetBackground(string machine, AgentName agent, string token, long sequence)
    {
        // Held as nothing running at the launch's number rather than removed, so a reading the last process's node made
        // before the launch, and that lands after it, is older and does not bring that work back (lens 3 run 2 on #115).
        var none = new BackgroundWork(0, machine, [], sequence);
        bool stays;

        while (true)
        {
            // Read after the launch, so the new process's own: a launch report handled late leaves it.
            stays = _background.TryGetValue(agent, out var work) && sequence > 0 && work.Sequence > sequence;

            if (work is not null
                ? stays
                    || _background.TryUpdate(agent, none with { Sequence = Math.Max(work.Sequence, sequence) }, work)
                : _background.TryAdd(agent, none))
            {
                break;
            }
        }

        // Tried again when a word lands between the read and the change, so a describe racing the launch neither survives
        // into the new process nor is lost from the old one's view of it.
        while (_described.TryGetValue(agent, out var held))
        {
            var done = held.Token switch
            {
                // Said while no launch was known (a broker that restarted before its node rejoined): it takes this launch,
                // which is almost always the same process announcing itself again.
                null => _described.TryUpdate(agent, held with { Token = token }, held),
                var said when string.Equals(said, token, StringComparison.Ordinal) => true,
                _ => _described.TryRemove(new KeyValuePair<AgentName, DescribedTasks>(agent, held)),
            };

            if (done)
            {
                break;
            }
        }

        return stays;
    }

    /// <summary>What a node said an agent has running in the background.</summary>
    /// <param name="Tasks">How many tasks.</param>
    /// <param name="Machine">The node that said so, whose leaving ends the claim.</param>
    /// <param name="Named">Each task it named, held to the rules.</param>
    /// <param name="Sequence">When the node read it; a later reading from the same node is higher.</param>
    private sealed record BackgroundWork(int Tasks, string Machine, IReadOnlyList<BackgroundTask> Named, long Sequence);

    /// <summary>An agent's own words for one task.</summary>
    private sealed record SaidWords(string Id, string Name, string Description, TaskLink? Link);

    /// <summary>The words an agent has said about its tasks, oldest first, replaced whole on each change.</summary>
    /// <param name="Token">The launch they were said under, or null when none was known.</param>
    /// <param name="Words">The words, at most <see cref="BackgroundTaskText.MostTasks"/>.</param>
    private sealed record DescribedTasks(string? Token, System.Collections.Immutable.ImmutableList<SaidWords> Words)
    {
        public static DescribedTasks None { get; } = new(null, System.Collections.Immutable.ImmutableList<SaidWords>.Empty);

        /// <summary>The words said for a task, or null.</summary>
        public SaidWords? Find(string id) => Words.FirstOrDefault(w => string.Equals(w.Id, id, StringComparison.Ordinal));

        /// <summary>These words with one task's replaced or added, the oldest dropped past the bound.</summary>
        /// <remarks>Words said under another launch are of a process that has gone, and go with it.</remarks>
        public DescribedTasks With(SaidWords words, string? token)
        {
            var start = Token is { } was && token is { } now && !string.Equals(was, now, StringComparison.Ordinal)
                ? None.Words
                : Words;
            var kept = start.RemoveAll(w => string.Equals(w.Id, words.Id, StringComparison.Ordinal)).Add(words);
            var most = BackgroundTaskText.MostTasks;

            return new(token ?? Token, kept.Count > most ? kept.RemoveRange(0, kept.Count - most) : kept);
        }

        /// <summary>These words without those for some tasks.</summary>
        public DescribedTasks Without(HashSet<string> ids) => this with { Words = Words.RemoveAll(w => ids.Contains(w.Id)) };
    }

    /// <summary>
    /// The name a repository is registered as on a machine now; or, when none is, <paramref name="fallback"/>, unless
    /// that name is registered from another folder.
    /// </summary>
    /// <param name="identity">The repository's identifier.</param>
    /// <param name="machine">The machine.</param>
    /// <param name="fallback">The name the node knows it by.</param>
    /// <param name="workspace">The repository's folder, or empty when the node did not say.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>
    /// The registered name, which a rename may have changed since the node launched it; or <see langword="null"/> when
    /// no name holds the identity and <paramref name="fallback"/> is registered from another folder.
    /// </returns>
    /// <remarks>
    /// <para>
    /// <b>A name the identity holds is trusted wherever the report comes from.</b> The folder an agent attaches from and
    /// the one its node reports can differ for a checkout that moved, and comparing them left it open outside Parley in
    /// every project but one (lens 2 run 114). The identity is the better witness: it is what the machine's Agents
    /// registry is keyed by.
    /// </para>
    /// <para>
    /// <b>A name it does not hold is compared by folder</b>, the comparison an attach makes (§4.1.1): a second checkout
    /// that claims another agent's name would otherwise take its token (lens 2 run 111).
    /// </para>
    /// </remarks>
    internal async Task<AgentName?> NameOfAsync(
        AgentIdentity identity,
        string machine,
        AgentName fallback,
        string workspace,
        CancellationToken cancellationToken) =>
        await UseConnectionAsync<AgentName?>(
            async (connection, _, ct) =>
            {
                var agents = new AgentRepository(connection);

                if (await agents.HolderOfIdentityAsync(identity, machine, ct).ConfigureAwait(false) is { } holder)
                {
                    return holder.Name;
                }

                return workspace is { Length: > 0 }
                    && await agents.WorkspaceOfAsync(fallback, ct).ConfigureAwait(false) is { Length: > 0 } held
                    && !WorkspacePath.SameRepository(workspace, held)
                        ? null
                        : fallback;
            },
            cancellationToken).ConfigureAwait(false);

    /// <summary>The name a checkout is registered as, for what a node read of its folder (SPEC.md §14).</summary>
    /// <param name="identity">The repository's identifier.</param>
    /// <param name="machine">The machine the node runs on.</param>
    /// <param name="fallback">The name the node gave it, used when no name holds the identity.</param>
    /// <param name="folder">The checkout's folder, or empty when the node did not say.</param>
    /// <param name="anyCase">Whether two folders that differ only in the case of their letters are one on that machine.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The name, or <see langword="null"/> when <paramref name="fallback"/> is another checkout's here: one that was renamed on its
    /// machine keeps its old name in this store until it attaches, and another may have taken that name there since.</returns>
    /// <remarks>
    /// Unlike <see cref="NameOfAsync"/>, a name whose row holds no identity is taken whatever its folder: that checkout may be the one that
    /// moved, which is what the report is for. One with another identity in the very same folder was enrolled afresh there.
    /// </remarks>
    internal async Task<AgentName?> NameOfCheckoutAsync(
        AgentIdentity identity, string machine, AgentName fallback, string folder, bool anyCase, CancellationToken cancellationToken) =>
        await UseConnectionAsync<AgentName?>(
            async (connection, _, ct) =>
            {
                var agents = new AgentRepository(connection);

                if (await agents.HolderOfIdentityAsync(identity, machine, ct).ConfigureAwait(false) is { } holder)
                {
                    return holder.Name;
                }

                return folder is { Length: > 0 }
                    && await agents.HoldsAnIdentityAsync(fallback, ct).ConfigureAwait(false)
                    && await agents.WorkspaceOfAsync(fallback, ct).ConfigureAwait(false) is { Length: > 0 } held
                    && !WorkspacePath.SameRepository(folder, held, anyCase)
                        ? null
                        : fallback;
            },
            cancellationToken).ConfigureAwait(false);

    /// <summary>Whether a token is the one an agent's node reported for its latest launch (SPEC.md §11.7).</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="token">The token an attachment presented, or <see langword="null"/>.</param>
    /// <returns>Whether that attachment is a process Parley started.</returns>
    internal bool IsCurrentLaunch(AgentName agent, string? token) =>
        token is { Length: > 0 }
        && _launches.TryGetValue(agent, out var launched)
        && string.Equals(launched.Token, token, StringComparison.Ordinal);

    /// <summary>Whether an agent is running only as processes Parley did not start (SPEC.md §11.7).</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>True when it is attached and no attachment presented its node's token.</returns>
    /// <remarks>
    /// <b>Never the person or Parley</b>. Open outside Parley means a process Parley could have started and did
    /// not, and no node ever starts either of them: the person's attachment is a surface, which is always "not started by
    /// Parley", so a surface reading the flag for every row would mark the person with the agents' warning.
    /// </remarks>
    public bool OpenOutside(AgentName agent) =>
        !PersonSeat.Is(agent)
        && !Facilitation.Is(agent)
        && _attached.TryGetValue(agent.Value, out var sessions)
        && !sessions.IsEmpty
        && sessions.All(session => !session.StartedByParley);

    /// <summary>Whether an agent runs as a process a node started and a node that is gone still owns (SPEC.md §11.1).</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>
    /// True when one of its attachments presented a token that no node now holds, whatever else is attached beside it.
    /// </returns>
    /// <remarks>
    /// <para>
    /// <b>A token is what tells it from a process somebody opened in an editor.</b> A node puts one in the environment of
    /// every agent it starts and an editor has none. A broker forgets the tokens it was told when it restarts, and a new
    /// node knows only what it started, so a process a node started before an install is still holding a token nobody
    /// holds: read as "open outside Parley" it was blamed on somebody who never opened it.
    /// </para>
    /// <para>
    /// <see cref="OpenOutside"/> is also true for it, because no node can give it a turn, unless a process the current node
    /// started is attached beside it. A person's session that happens to run beside it is not mistaken for it: that one has
    /// no token.
    /// </para>
    /// <para>
    /// <b>Read per attachment, not from the agent as a whole</b> (SPEC.md §11.1: an attachment that presents a token no node
    /// holds is left running). A process left running beside one the current node started, which a broker restarted under
    /// an agent that owed work could cause when the old adapter was slow to attach again, is still one nobody holds: read as
    /// plain Running it was shown nowhere and could not be killed.
    /// </para>
    /// </remarks>
    public bool Unsupervised(AgentName agent) =>
        !PersonSeat.Is(agent)
        && !Facilitation.Is(agent)
        && _attached.TryGetValue(agent.Value, out var sessions)
        && sessions.Any(Left);

    /// <summary>Whether an attachment presented a launch token that no node now holds (SPEC.md §11.1, §11.7).</summary>
    private static bool Left(AttachedAgent session) =>
        !session.StartedByParley && session.LaunchToken is { Length: > 0 };

    /// <summary>Lets go of every wake asked for an agent so far, which a stop undoes (SPEC.md §11.1).</summary>
    /// <param name="agent">The agent, whose node holds its process.</param>
    private void ForgetWakes(AgentName agent)
    {
        lock (_claimAndNote)
        {
            _ = _turnAsked.TryRemove(agent.Value, out _);
            _ = _startWanted.TryRemove(agent.Value, out _);
            _ = _pending.TryRemove(agent.Value, out _);
            _ = _attentionWanted.TryRemove(agent.Value, out _);

            // A wake passed over while the process read as left running, before its node took it back, is a turn asked before
            // the stop too (review, lens 1 run A on 5de89187). Only a process a node holds gets here, so a note still owed to an
            // agent running only as a left process is not dropped by this.
            _ = _leftPassedOver.TryRemove(agent.Value, out _);
            _ = _startTakenBack.TryRemove(agent.Value, out _);
        }
    }

    /// <summary>Asks the node on an agent's machine to end a process a node that is gone left running (SPEC.md §11.1).</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="because">Why, for the operator's benefit.</param>
    /// <returns>What became of the asking.</returns>
    /// <remarks>
    /// <para>
    /// <b>Only one that presented a token and was not started by the current node</b>, so a process somebody opened in an
    /// editor is never ended from here, and a supervised one is stopped the ordinary way, which waits for its turn.
    /// </para>
    /// <para>
    /// <b>The process is the one its adapter named, and only a label.</b> The node checks what it is asked to end before
    /// it does (§11.1). Of the sessions that qualify, the first to name a process is used: an agent has one process, and a
    /// second is an editor's, which has no token.
    /// </para>
    /// </remarks>
    public KillOutcome RequestKill(AgentName agent, string because)
    {
        if (!Unsupervised(agent) || !_attached.TryGetValue(agent.Value, out var sessions))
        {
            return KillOutcome.NotLeftRunning;
        }

        // Only the left ones, so a process the current node started beside them is never named.
        var left = sessions.Where(Left).ToList();

        if (left.Select(session => session.ProcessId).FirstOrDefault(id => id is > 0) is not { } process)
        {
            return KillOutcome.NoProcess;
        }

        // **A kill does not start the agent** (SPEC.md §10.2): what a wake passed over while it ran is not asked for when it goes.
        // Cleared before the node is asked, so the detach the kill causes cannot take the note first, and put back when no node
        // was asked, because the process then ends on its own and is owed what it was owed before.
        var noted = _leftPassedOver.TryRemove(agent.Value, out _) | _startTakenBack.TryRemove(agent.Value, out _);

        if (!_nodes.TryGetValue(agent.Machine, out var node) || !node.RequestKill(agent, process, because))
        {
            if (noted)
            {
                _leftPassedOver[agent.Value] = true;
            }

            return KillOutcome.NoNode;
        }

        return KillOutcome.Sent;
    }

    /// <summary>Whether this agent's turns are reported (SPEC.md §11.6).</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>
    /// True only while a node that said so is joined for the agent's machine and can start it — never for the person or
    /// Parley, whom no node gives a turn.
    /// </returns>
    /// <remarks>
    /// <b>Per agent, not per machine.</b> Decided by machine alone, an agent nobody's node runs — one opened in an
    /// editor on a machine whose node reports turns — would read as reported and could be shown stopped on a turn some
    /// earlier run left behind; and a node joined under a project's name would make the person and Parley read as
    /// reported. <b>The limit is recorded rather than hidden</b>: an agent the node could start but somebody opened in an
    /// editor instead still reads as reported, because the broker sees two attachments of one name alike.
    /// </remarks>
    public bool TurnsReported(AgentName agent) =>
        !PersonSeat.Is(agent)
        && !Facilitation.Is(agent)
        && _nodes.TryGetValue(agent.Machine, out var node)
        && node.ReportsTurns
        && (_attached.TryGetValue(agent.Value, out var sessions) && !sessions.IsEmpty
            // Running: only as a process the node started, by its token (§11.7) — one opened outside is unknown.
            ? sessions.Any(session => session.StartedByParley)
            // Not running: what the node last said about a process it could start again, under this name or a newer one.
            : node.Can(agent, IdentityOf(agent)));

    /// <summary>Checks a turn report and counts the agent's waiting work, or says no.</summary>
    /// <param name="machine">The reporting machine.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>What the agent has waiting, or null when the report is not accepted.</returns>
    /// <remarks>
    /// <b>Only for an agent on the reporting node's own machine, from a node that is joined, about an agent this broker
    /// knows</b> (§11.6). §16 concedes anything that reaches a broker can claim to be anything; a node's claim about another
    /// machine's agent is the cheap forgery, and refusing it costs one comparison.
    /// </remarks>
    private async Task<long?> AcceptedTurnAsync(string machine, AgentName agent, CancellationToken cancellationToken)
    {
        // The person and Parley are hosted nowhere: the half of their names after '@' is the project, so the machine
        // comparison would admit any node joined under the project's name (WakeForOutstandingWorkAsync has the same
        // exclusion). No node gives either of them a turn.
        if (PersonSeat.Is(agent)
            || Facilitation.Is(agent)
            || !_nodes.ContainsKey(machine)
            || !string.Equals(agent.Machine, machine, StringComparison.Ordinal))
        {
            return null;
        }

        return await UseConnectionAsync(
            async (connection, _, ct) =>
                await new AgentRepository(connection).IsRegisteredAsync(agent, cancellationToken: ct).ConfigureAwait(false)
                    ? await new InvocationRepository(connection).CountWaitingAsync(agent, ct).ConfigureAwait(false)
                    : (long?)null,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A turn a node has said began and not yet said ended.</summary>
    /// <param name="Started">When it began.</param>
    /// <param name="Machine">The node that said so, whose leaving ends the claim.</param>
    /// <param name="WaitingBefore">What the agent had waiting when it began.</param>
    private sealed record RunningTurn(DateTimeOffset Started, string Machine, long WaitingBefore);

    /// <summary>What a node said about whether an agent's runner can take turns.</summary>
    /// <param name="Machine">The node that said so, whose leaving ends the claim.</param>
    /// <param name="Sequence">When the node read it; a later reading from the same node is higher.</param>
    /// <param name="Problem">Why it cannot, or null when it answered.</param>
    private sealed record HeldProblem(string Machine, long Sequence, RunnerProblem? Problem);

    /// <summary>What a node read of an agent's checkout.</summary>
    /// <param name="Node">The connection that said so, whose leaving ends the claim, and not one's that joined meanwhile.</param>
    /// <param name="Sequence">When the node read it; a later reading from the same node is higher.</param>
    /// <param name="Problem">Why its tools would have no name, or null when they would.</param>
    private sealed record HeldSetup(JoinedNode Node, long Sequence, SetupProblem? Problem);

    /// <summary>How long a node has to say how its memory stands. A person waits for the page.</summary>
    internal static readonly TimeSpan MemoryPatience = TimeSpan.FromSeconds(5);

    /// <summary>Asks a machine's node how its memory stands, for the person (SPEC.md §11.6).</summary>
    /// <param name="machine">The machine.</param>
    /// <param name="over">How far back its readings go.</param>
    /// <param name="cancellationToken">Ends with the call.</param>
    /// <returns>What it said, or null when no node is joined from there or it did not answer in time.</returns>
    /// <remarks>Handed on and kept nowhere: it names the programs a person runs, and it is old as soon as it is read.</remarks>
    public async Task<Wire.MemoryReport?> DescribeMemoryAsync(string machine, TimeSpan over, CancellationToken cancellationToken) =>
        (await AskMemoryAsync(machine, (node, token) => node.TellMemory(token, over), cancellationToken).ConfigureAwait(false))?.Report;

    /// <summary>Has a machine's node forget what it learnt of a kind of command, for the person (SPEC.md §11.6).</summary>
    /// <param name="machine">The machine.</param>
    /// <param name="kind">The kind.</param>
    /// <param name="repository">The repository it was learnt in.</param>
    /// <param name="cancellationToken">Ends with the call.</param>
    /// <returns>Whether it was known, or null when no node is joined from there or it did not answer in time.</returns>
    public async Task<bool?> ForgetMemoryAsync(string machine, string kind, string repository, CancellationToken cancellationToken) =>
        (await AskMemoryAsync(machine, (node, token) => node.ForgetMemory(token, kind, repository), cancellationToken).ConfigureAwait(false))?.Forgot;

    private async Task<Wire.MemoryAnswer?> AskMemoryAsync(string machine, Func<JoinedNode, string, bool> ask, CancellationToken cancellationToken)
    {
        var token = Guid.NewGuid().ToString("N");
        var answer = new TaskCompletionSource<Wire.MemoryAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        _memoryAsked[token] = answer;

        try
        {
            return _nodes.TryGetValue(machine, out var node) && ask(node, token)
                ? await answer.Task.WaitAsync(MemoryPatience, cancellationToken).ConfigureAwait(false)
                : null;
        }
        catch (TimeoutException)
        {
            return null;
        }
        finally
        {
            _ = _memoryAsked.TryRemove(token, out _);
        }
    }

    /// <summary>Takes a node's answer to <see cref="DescribeMemoryAsync"/> or <see cref="ForgetMemoryAsync"/>.</summary>
    /// <param name="answer">The answer, with the question's token. One nobody waits for any more is ignored.</param>
    public void MemoryAnswered(Wire.MemoryAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);

        if (_memoryAsked.TryRemove(answer.Token, out var asked))
        {
            _ = asked.TrySetResult(answer);
        }
    }

    /// <summary>A node's answer to whether an agent may start a heavy command.</summary>
    /// <param name="Wait">What it waits for, or null when it may start now.</param>
    /// <param name="Woken">Whether the node gives the agent a turn once there is room.</param>
    public readonly record struct RoomReply(MemoryWait? Wait, bool Woken);

    /// <summary>What a node said about an agent's work waiting for memory.</summary>
    /// <param name="Node">The connection that said so, whose leaving ends the claim.</param>
    /// <param name="Sequence">When the node read it; a later reading from the same node is higher.</param>
    /// <param name="Wait">The wait, or null when nothing waits.</param>
    private sealed record HeldWait(JoinedNode Node, long Sequence, MemoryWait? Wait);

    /// <summary>Releases a node when its stream has ended.</summary>
    /// <param name="joined">The join.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the registry has been told.</returns>
    internal async Task ReleaseNodeAsync(
        JoinedNode joined,
        CancellationToken cancellationToken = default)
    {
        // Its tokens go before it leaves the list as well as after, so nobody who sees the machine without it still reads a
        // process it started as one it supervises; the pass after catches a launch it reported in between.
        ForgetLaunchesOf(joined);

        // Before it leaves the list: a node that joins the moment the machine is free looks here for whom to start.
        foreach (var setup in _setups.Where(entry => ReferenceEquals(entry.Value.Node, joined) && entry.Value.Problem is not null))
        {
            _setupLeft[setup.Key] = true;
        }

        _ = _nodes.TryRemove(new KeyValuePair<string, JoinedNode>(joined.Machine, joined));

        // **Nothing a departed node said is running is claimed to be running any more** (§11.6). A turn
        // reported as begun and never as ended would otherwise read as working for ever.
        lock (_workGate)
        {
            foreach (var turn in _turns.Where(entry => entry.Value.Machine == joined.Machine).ToList())
            {
                _ = _turns.TryRemove(turn);
            }

            foreach (var work in _background.Where(entry => entry.Value.Machine == joined.Machine).ToList())
            {
                _ = _background.TryRemove(work);
            }

            _linked.NodeLeft(joined.Machine);
        }

        foreach (var problem in _problems.Where(entry => entry.Value.Machine == joined.Machine).ToList())
        {
            _ = _problems.TryRemove(problem);
        }

        foreach (var setup in _setups.Where(entry => ReferenceEquals(entry.Value.Node, joined)).ToList())
        {
            _ = _setups.TryRemove(setup);
        }

        foreach (var wait in _memoryWaits.Where(entry => ReferenceEquals(entry.Value.Node, joined)).ToList())
        {
            _ = _memoryWaits.TryRemove(wait);
        }

        ForgetPlacesOf(joined);

        ForgetLaunchesOf(joined);

        await LeaveIfUnheldAsync(joined.Machine, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Forgets the launch tokens a node connection reported, as it leaves (SPEC.md §11.1).</summary>
    /// <param name="joined">The connection that is going.</param>
    /// <remarks>
    /// <para>
    /// <b>A process a departed node started is not claimed to be supervised</b> (review, lens 1 run C on 5de89187). Kept, its
    /// token still read as held: a sender was told a turn was coming that no node would give, a person's kill was refused,
    /// and the stop it was pointed to reached a node that was not running it. Gone, each such process still attached reads
    /// as left running, a wake passes it over to its detach, and a person may kill it.
    /// </para>
    /// <para>
    /// <b>Only the tokens this connection reported, by key and value</b>, so a node that has already rejoined and announced
    /// a process again keeps it. One that rejoins later announces it then (<see cref="LaunchReported"/>), which takes back
    /// what a wake passed over meanwhile (<see cref="TakenBack"/>) as a turn rather than a second process.
    /// </para>
    /// </remarks>
    private void ForgetLaunchesOf(JoinedNode joined)
    {
        foreach (var launch in _launches.Where(entry => ReferenceEquals(entry.Value.Node, joined)).ToList())
        {
            _ = _launches.TryRemove(launch);
        }
    }

    /// <summary>Records a machine's node as gone, unless a node holds the machine now.</summary>
    /// <param name="machine">The machine.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when it is decided and, if so, written.</returns>
    /// <remarks>
    /// <para>
    /// <b>Not if a newer node holds the machine.</b> A node that rejoins at once (its catalogue changed) can be added and
    /// write its join between a release's removal and its leave, and a leave landing after it would read the live node as
    /// gone until it next rejoined. Decided under the gate the join's write takes, so whichever write runs second sees the
    /// other.
    /// </para>
    /// <para>
    /// <b>And written again by a join that fails</b>, because a release that found the failing join holding the machine
    /// left the leave to it: without this, the machine would read as connected with no node behind it.
    /// </para>
    /// </remarks>
    private async Task LeaveIfUnheldAsync(string machine, CancellationToken cancellationToken) =>
        _ = await UseConnectionAsync(
            async (connection, now, ct) =>
            {
                if (!_nodes.ContainsKey(machine))
                {
                    await new NodeRepository(connection).LeaveAsync(machine, now, ct)
                        .ConfigureAwait(false);
                }

                return true;
            },
            cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Asks an agent's machine to see to it: a start if it is not running, a turn if it is.
    /// </summary>
    /// <param name="agent">The agent a question is waiting for.</param>
    /// <param name="because">Why, for the operator's benefit.</param>
    /// <returns><see langword="true"/> if the machine was asked for either.</returns>
    /// <remarks>
    /// <para>
    /// This is what makes SPEC.md §5.5 more than a promise. A question may be addressed to an
    /// agent that is registered and not running, and the answer to "what happens then" is that
    /// its machine is told to start it — over the connection that machine already holds, so
    /// nothing here dials anything and no address in the registry is ever used as a route.
    /// </para>
    /// <para>
    /// <b>Not named for the start, because the start is only half of it.</b> An agent that is
    /// already attached needs a turn rather than a process; falling silent there would mean every
    /// message after the first reached nobody.
    /// </para>
    /// <para>
    /// Silent and false when the machine has no node, or when that node did not list the role
    /// among what it can launch. Neither is an error: §5.5 sends work to a machine that is switched
    /// off deliberately, so that the work it owes waits and is flagged to the person rather than
    /// being silently absent (§6).
    /// </para>
    /// <para>
    /// Consults no pending mark, because its caller is a person's deliberate start rather than
    /// traffic; every message's wake goes through <see cref="RequestAttentionForMail"/>.
    /// </para>
    /// </remarks>
    public bool RequestAttention(AgentName agent, string because) =>
        Ask(agent, because, person: true) is WakeOutcome.Started or WakeOutcome.AlreadyRunning;

    /// <summary>Whether nothing may start the agent (SPEC.md §14).</summary>
    /// <param name="agent">The agent.</param>
    /// <returns><see langword="true"/> while it is held.</returns>
    public bool IsHeld(AgentName agent) => _held.ContainsKey(agent.Value);

    /// <summary>Why nothing may start the agent (SPEC.md §14).</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The reason, or null when anything may.</returns>
    public HoldReason? HeldFor(AgentName agent) => _held.TryGetValue(agent.Value, out var reason) ? reason : null;

    /// <summary>Every agent nothing may start, as the broker honours it now (SPEC.md §14).</summary>
    /// <returns>Their names.</returns>
    /// <remarks>
    /// A hold that is over stays stored on the agent's row until the start it owes has been asked, and is no hold meanwhile, so a
    /// reader that needs to know who is held asks here rather than the row.
    /// </remarks>
    public IReadOnlyCollection<string> HeldNames() => [.. _held.Keys];

    /// <summary>The agents of a machine that the person has stopped, for its node, which starts none of them for any project (SPEC.md §11.1).</summary>
    /// <param name="machine">The machine.</param>
    /// <returns>Each with its identity.</returns>
    /// <remarks>
    /// Only the person's stop: a move and a safe restart each hold the agent in every project it is in themselves. None of a retired agent,
    /// whose stop here nobody could end, though it may work in another project; it is stopped again once it is reinstated.
    /// </remarks>
    internal Wire.StoppedAgents StoppedOn(string machine)
    {
        var stopped = new Wire.StoppedAgents();

        foreach (var held in _held.Where(held => held.Value is HoldReason.Person && !_retired.ContainsKey(held.Key)))
        {
            var agent = AgentName.Create(held.Key);

            if (agent.Machine == machine)
            {
                stopped.Agents.Add(new Wire.StoppedAgent
                {
                    Agent = agent.Value, Identity = IdentityOf(agent) is { Known: true } identity ? identity.ToString() : string.Empty,
                });
            }
        }

        return stopped;
    }

    private void TellStopped(string machine)
    {
        if (_nodes.TryGetValue(machine, out var node))
        {
            // Read under the node's own lock, so the last list sent is the last one there was.
            node.TellStopped(() => StoppedOn(machine));
        }
    }

    /// <summary>Records in memory why the store now holds an agent, or that it no longer does.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="reason">Why nothing may start it, or null when anything may.</param>
    /// <remarks>
    /// <para>
    /// Either way a start still owed is settled: a new hold puts the debt off again, to be paid when it ends, and a purge leaves
    /// nobody to pay.
    /// </para>
    /// <para><b>The machine's node is told here</b>, so it hears of a stop before it is asked to end the process, and of its end before a start.</para>
    /// </remarks>
    internal void MarkHeld(AgentName agent, HoldReason? reason)
    {
        _ = _owed.TryRemove(agent.Value, out _);
        _ = _owedOnLeft.TryRemove(agent.Value, out _);

        if (reason is { } why)
        {
            _held[agent.Value] = why;

            // Held again: nothing is owed a start now, whatever an earlier lift was waiting to ask for.
            _ = _liftedWhileUp.TryRemove(agent.Value, out _);
        }
        else
        {
            _ = _held.TryRemove(agent.Value, out _);
        }

        // Whether the agent works again when a move that stands ends goes by the person's stop alone.
        if (_moves.TryGetValue(agent, out var move))
        {
            _ = _moves.TryUpdate(agent, move with { StaysStopped = reason is HoldReason.Person }, move);
        }

        TellStopped(agent.Machine);
    }

    /// <summary>Asks an agent's node to stop it, or restart it, once its turn is over (SPEC.md §11.1).</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="restart">Whether to start it again once it has stopped.</param>
    /// <param name="because">Why, for the operator's benefit.</param>
    /// <param name="now">Whether to end it without waiting for its turn.</param>
    /// <returns>What became of the asking.</returns>
    /// <remarks>
    /// <para>
    /// <b>Only a process Parley started.</b> One opened in somebody's editor is theirs (§11.7), and no node holds it.
    /// </para>
    /// <para>
    /// <b>The pending wake is let go before the command is sent</b>, with the notes of what was asked of the agent so far,
    /// so the next work for the agent is asked for afresh rather than being suppressed by a turn the stop is about to end.
    /// </para>
    /// </remarks>
    public StopOutcome RequestStop(AgentName agent, bool restart, string because, bool now = false)
    {
        if (PersonSeat.Is(agent) || Facilitation.Is(agent))
        {
            return StopOutcome.NotRunning;
        }

        // Only an agent its node holds for its runner is retried by the node, so only such an agent can be between two processes.
        var retried = !restart && _problems.TryGetValue(agent, out var held) && held.Problem is not null;

        // Or one launched with no session attached: started without Parley's tools, refused, or not attached yet.
        var launched = !restart && _launches.ContainsKey(agent);

        if (!_attached.TryGetValue(agent.Value, out var sessions) || sessions.IsEmpty)
        {
            // Nothing runs it, so nothing is left to try: the reason goes now.
            if (!restart)
            {
                ForgetProblem(agent);
            }

            // Between the two processes of its node's own retry nothing is attached, and the node would start the second
            // after the person said stop. Told anyway, the node's retry gives way to it (security pass on 3b742d64). Answered
            // not running, unless a turn is under way: what was running has gone, and the node says in its log what it did.
            //
            // So is a process launched with no session attached: its node holds it still, and may be waiting for its turn to
            // end to replace it (§11.1), after the person said stop or held it.
            if (TellWhatIsNotAttached())
            {
                return launched && TurnRunningSince(agent) is not null ? StopOutcome.Sent : StopOutcome.NotRunning;
            }

            // A start asked for and not come up may be waiting for memory at its node, which would make it later, after the
            // person said stop or held it.
            if (!restart)
            {
                // Asked first: what it goes by is among what the next line forgets.
                ForgetWaiting(agent);

                if (_pending.ContainsKey(agent.Value))
                {
                    ForgetWakes(agent);
                }
            }

            return StopOutcome.NotRunning;
        }

        if (sessions.All(session => !session.StartedByParley))
        {
            // Its node may hold a process of its own beside the one somebody opened, with no session attached.
            _ = TellWhatIsNotAttached();

            // Nor may one it was asked for earlier come up beside it, now or once this session has closed. A hold only puts
            // off what was owed, so it leaves the note: a held agent is not started, and one let go by then is.
            if (!restart)
            {
                var owed = _startTakenBack.ContainsKey(agent.Value);

                ForgetWaiting(agent);

                if (owed)
                {
                    _startTakenBack[agent.Value] = true;
                }
            }

            return StopOutcome.OpenOutside;
        }

        // **Cleared before the node is asked, never after.** What was asked of the agent before this stop does not undo it: the
        // turns noted so far, a person's earlier start, and the claim that suppresses the next wake all go. A wake that asks
        // its turn after the node has the stop writes its note after this clearing, so that note is still there when the
        // process goes; cleared afterwards, the note of a turn the stop was about to take went with the rest, and the message
        // sat unread while its sender was told the agent was running.
        JoinedNode? node;

        lock (_claimAndNote)
        {
            ForgetWakes(agent);

            if (!_nodes.TryGetValue(agent.Machine, out node)
                || !node.RequestStop(agent, IdentityOf(agent), restart, because, now))
            {
                return StopOutcome.NoNode;
            }
        }

        if (!restart)
        {
            var stopped = _launches.TryGetValue(agent, out var launch) ? launch.Token : null;
            _stopAsked[agent.Value] = (stopped, node);

            if (stopped is not null)
            {
                _forgetWhenGone[agent.Value] = stopped;
            }
        }
        else
        {
            // The node does the latest ending asked, so a stop waiting for the turn is now a restart.
            _ = _forgetWhenGone.TryRemove(agent.Value, out _);
        }

        return StopOutcome.Sent;

        bool TellWhatIsNotAttached()
        {
            if (!(retried || launched) || !_nodes.TryGetValue(agent.Machine, out var holder) || !holder.ReportsTurns)
            {
                return false;
            }

            lock (_claimAndNote)
            {
                ForgetWakes(agent);

                return holder.RequestStop(agent, IdentityOf(agent), restart: false, because, now);
            }
        }
    }

    /// <summary>
    /// Asks an agent's machine to see to its mail, unless something already has.
    /// </summary>
    /// <param name="agent">The agent a message is waiting for.</param>
    /// <param name="because">Why, for the operator's benefit.</param>
    /// <returns>What became of the asking.</returns>
    /// <remarks>
    /// <para>
    /// <b>The path every message's wake takes.</b> A Request, a Clarify and a Result all wake their
    /// recipient through here, so a burst from any number of senders costs one turn until the
    /// recipient collects, and a message will not stack a turn on top of one already coming: that
    /// turn collects it.
    /// </para>
    /// <para>
    /// Returns an outcome rather than a flag because a sender told only that its message was
    /// stored cannot tell delivery from silence. None of the outcomes is a refusal — see
    /// <see cref="WakeOutcome"/>.
    /// </para>
    /// </remarks>
    public WakeOutcome RequestAttentionForMail(AgentName agent, string because) => RequestAttention(agent, because, noted: true);

    private WakeOutcome RequestAttention(AgentName agent, string because, bool noted)
    {
        // Mail for the facilitator is an agent answering it or asking it something back, and the facilitation sweep is
        // what reads it (FacilitateAsync). No node runs the facilitator, so asking one would come back unreachable and
        // tell the sender nothing can see its message, which is untrue: the next sweep will.
        if (Facilitation.Is(agent))
        {
            return WakeOutcome.AlreadyComing;
        }

        // Mail for the person waits for the person (SPEC.md §5, §12.3), here or away. Nothing starts a person, so no node is
        // asked; asking one would come back unreachable and tell the sender its message would never be read. A surface
        // the person has open has already been told something arrived: the nudge runs before this, for every
        // recipient. Not claimed either, because a claim bounds turns and a person takes none.
        if (PersonSeat.Is(agent))
        {
            return WakeOutcome.WithThePerson;
        }

        // **Claimed before asking, not checked before asking.** Reading the mark and then acting on
        // it is two operations, and the flood this bound exists for is precisely the case where
        // sixty of them interleave: every one would read "nothing pending" and every one would ask.
        // The claim is the atomic step, so exactly one caller proceeds.
        var claimed = Clock.GetUtcNow();

        if (noted)
        {
            _attentionWanted[agent.Value] = claimed;
        }

        if (!TryClaimAttention(agent, claimed))
        {
            return WakeOutcome.AlreadyComing;
        }

        var outcome = Ask(agent, because);

        // Open outside Parley is among them: nobody was asked, so a claim left behind told every wake for the next two minutes
        // that a turn was coming when none was, the lift's own wake included.
        if (outcome is WakeOutcome.Unreachable or WakeOutcome.Stopped or WakeOutcome.BeingMoved or WakeOutcome.Restarting
            or WakeOutcome.OpenOutside or WakeOutcome.LeftRunning)
        {
            // Nothing is coming after all, so the claim is given back rather than left to expire.
            // Holding it would suppress every wake for the next two minutes on the strength
            // of a turn that was never asked for.
            //
            // **Given back by key and value, not by key.** Another wake can land between the
            // claim above and this line -- a node joining in the gap is all it takes -- and a bare
            // removal would then throw away a mark for a turn that really is coming, buying a
            // duplicate. Narrow, and the sort of narrow this bound exists to be exact about.
            _ = ((ICollection<KeyValuePair<string, DateTimeOffset>>)_pending)
                .Remove(new KeyValuePair<string, DateTimeOffset>(agent.Value, claimed));
        }

        return outcome is WakeOutcome.LeftRunning ? PassedOver(agent, because) : outcome;
    }

    /// <summary>Notes a wake passed over because the agent runs only as processes a node that is gone left running.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="because">Why it was asked, for the start the note may become.</param>
    /// <returns>What became of the asking, now that it is noted.</returns>
    /// <remarks>
    /// <b>Noted after the claim is given back, never before</b> (SPEC.md §11.1). The note is taken once, by the detach of the
    /// last such process or here when that detach came first, and whoever takes it asks for the start. Noted while this wake
    /// still held its claim, a detach taking the note found that claim live, was told a turn was coming, and nothing came.
    /// </remarks>
    private WakeOutcome PassedOver(AgentName agent, string because)
    {
        _leftPassedOver[agent.Value] = true;

        if (_attached.TryGetValue(agent.Value, out var still) && !still.IsEmpty)
        {
            if (still.All(Left))
            {
                return WakeOutcome.LeftRunning;
            }

            // Somebody opened it in an editor, or a node started it, meanwhile: nothing is owed when the left one goes, and
            // the wake is asked again of what is attached now.
            return _leftPassedOver.TryRemove(agent.Value, out _)
                ? RequestAttentionForMail(agent, because)
                : WakeOutcome.LeftRunning;
        }

        // **The process went between the look and the note.** Its detach found nothing to take, or has taken this already and
        // asks for the start itself; whichever takes the note acts on it, so it is asked for once.
        return _leftPassedOver.TryRemove(agent.Value, out _)
            ? RequestAttentionForMail(agent, because)
            : WakeOutcome.LeftRunning;
    }

    /// <summary>Whether a mark claimed that long ago still counts.</summary>
    /// <param name="elapsed">How long since it was claimed, by this broker's clock.</param>
    /// <returns><see langword="true"/> while it is inside the ceiling.</returns>
    /// <remarks>
    /// <para>
    /// <b>A window either side of now, and the negative half is not symmetry for its own sake.</b> A
    /// clock does not only move forwards: an NTP correction steps it back and a resumed snapshot
    /// steps it back a long way, so a mark can be stamped in what is now the future. Comparing only
    /// against the ceiling answers <em>yes</em> for such a mark, which would suspend waking for that
    /// agent for the length of the step.
    /// </para>
    /// <para>
    /// <b>But treating every negative elapsed as expired is worse.</b> Each caller reads the clock
    /// once and compares its own instant against another caller's stamp, so under a flood the
    /// callers whose read landed a fraction before the winner's write see a negative elapsed — and
    /// would each replace the mark and claim, which defeats the bound.
    /// </para>
    /// <para>
    /// So the two cases are told apart by <em>how far</em> into the future the stamp is. Slightly
    /// ahead is a concurrent claim and counts as live; a whole ceiling ahead is a clock that moved
    /// and does not.
    /// </para>
    /// </remarks>
    private static bool Live(TimeSpan elapsed) =>
        elapsed < WakeCeiling && elapsed > -WakeCeiling;

    /// <summary>Takes the pending mark for an agent, if nothing live already holds it.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="now">The instant to stamp the claim with.</param>
    /// <returns><see langword="true"/> if this caller took it.</returns>
    /// <remarks>
    /// A compare-and-set loop rather than <c>AddOrUpdate</c>, because that method's update delegate
    /// may be invoked more than once under contention and only one of those invocations wins — so a
    /// flag set inside it would report a claim to a caller that did not get one, which is the exact
    /// failure this method exists to prevent.
    /// </remarks>
    private bool TryClaimAttention(AgentName agent, DateTimeOffset now)
    {
        while (true)
        {
            if (_pending.TryAdd(agent.Value, now))
            {
                return true;
            }

            if (!_pending.TryGetValue(agent.Value, out var since))
            {
                // Removed between the two calls -- a drain landing right here. Try again.
                continue;
            }

            if (Live(now - since))
            {
                return false;
            }

            if (_pending.TryUpdate(agent.Value, now, since))
            {
                return true;
            }
        }
    }

    /// <summary>
    /// Records that an agent is collecting what was waiting for it.
    /// </summary>
    /// <param name="agent">The agent that drained.</param>
    /// <remarks>
    /// Reached in production only through <see cref="CollectAsync{T}"/>, which calls it before the drain reads, because
    /// the drain is the single place a collection is observable. Everything asked for before it is about to be seen,
    /// so the next message is free to ask again.
    /// </remarks>
    public void Collected(AgentName agent) => _ = _pending.TryRemove(agent.Value, out _);

    /// <summary>
    /// Collects an attached agent's mail, freeing its wake bound first.
    /// </summary>
    /// <typeparam name="T">What the drain returns.</typeparam>
    /// <param name="agent">The agent collecting.</param>
    /// <param name="drain">The drain, given the broker and the instant to stamp it with.</param>
    /// <param name="cancellationToken">Cancels the wait for the gate and the drain.</param>
    /// <returns>Whatever the drain returned.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="drain"/> is null.</exception>
    /// <exception cref="NotAttachedException">The agent has no open stream.</exception>
    /// <remarks>
    /// <para>
    /// <b>The mark is cleared before the drain reads, not after it returns.</b> Cleared after, a message stored in
    /// between would find the mark still held, ask for nothing, and then lose the mark to a collection that had
    /// never seen it: the message would sit with no turn coming, and nothing times out.
    /// </para>
    /// <para>
    /// Cleared before, a message stored after the clear claims a turn of its own. If the drain then reads it anyway,
    /// that turn finds nothing — at most one, because the claim it made holds until the next collection. A spare turn
    /// is the cost the bound can afford; a lost one is not.
    /// </para>
    /// </remarks>
    public async Task<T> CollectAsync<T>(
        AgentName agent,
        Func<Parley.Broker.Broker, DateTimeOffset, CancellationToken, Task<T>> drain,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(drain);

        Collected(agent);

        return await RunAsync(agent, drain, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether a turn has been asked for on an agent's behalf that it has not yet answered by
    /// draining.
    /// </summary>
    /// <param name="agent">The agent.</param>
    /// <returns><see langword="true"/> while one is outstanding and inside the ceiling.</returns>
    /// <remarks>
    /// The ceiling is what keeps a wake that never produced a drain from silencing this for ever —
    /// a machine with no node, a launch that fails, a process that attaches and dies before
    /// reading anything. Without it the first failed start would be the last one ever attempted.
    /// </remarks>
    internal bool AttentionPending(AgentName agent)
    {
        if (!_pending.TryGetValue(agent.Value, out var since))
        {
            return false;
        }

        if (Live(Clock.GetUtcNow() - since))
        {
            return true;
        }

        // Dropped on the way past rather than left to be re-read on every later wake.
        // Removed by key and value together, so a wake that landed between the read above and
        // here is not thrown away by this one.
        _ = ((ICollection<KeyValuePair<string, DateTimeOffset>>)_pending)
            .Remove(new KeyValuePair<string, DateTimeOffset>(agent.Value, since));

        return false;
    }

    /// <summary>Asks the agent's machine for whatever it needs, and marks attention pending.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="because">Why, for the operator's benefit.</param>
    /// <param name="person">Whether a person asked for the agent to be started, so the start is owed even with nothing waiting.</param>
    /// <returns>What became of the asking.</returns>
    /// <remarks>
    /// <b>Every wake marks, whatever asked for it.</b> A message arriving while a turn is already
    /// coming — for an earlier message, or a person's start — must find the mark set, or two in
    /// quick succession cost two turns for one reading.
    /// </remarks>
    private WakeOutcome Ask(AgentName agent, string because, bool person = false)
    {
        // **The one place a start or a turn is asked for, so the one place a hold is honoured** (SPEC.md §14): the
        // restart wake, new work and a person's Start all come through here. Before any node is asked and before anything is
        // marked as coming.
        if (_held.ContainsKey(agent.Value))
        {
            return WhyHeld(agent);
        }

        if (!_nodes.TryGetValue(agent.Machine, out var node))
        {
            return WakeOutcome.Unreachable;
        }

        // Attached already, so a start would duplicate a process. What the traffic needs is a turn. The node
        // gives the turn only to a resident of its own, so an agent attached through somebody's editor window
        // is left alone rather than duplicated.
        var running = _attached.TryGetValue(agent.Value, out var sessions) && !sessions.IsEmpty;

        // **Open only outside Parley** (§11.7): no node can give it a turn and starting a second process would put two
        // models in one checkout, so nobody is asked — and nothing is marked as coming, or every wake after the first
        // would be suppressed.
        if (running && sessions.All(session => !session.StartedByParley))
        {
            // **Left running by a node that is gone** (§11.1): not somebody's editor, and nobody will prompt it. Told apart so
            // the sender is not told an editor will, and so what is passed over is asked for once it has gone
            // (RequestAttentionForMail, ReleaseAsync).
            return sessions.All(Left) ? WakeOutcome.LeftRunning : WakeOutcome.OpenOutside;
        }

        DateTimeOffset claimed;

        // A turn asked of a process is one the process may not live to take: noted with the claim it left, and asked for
        // again as a start once the process has gone (ReleaseAsync). The asking, the claim and the notes are one step, so the
        // note always holds the claim that is in the table, and a stop that reaches the node after the asking lets both go.
        lock (_claimAndNote)
        {
            // Held since the look above: the hold's own stop may be with the node already, which would make a start asked
            // after it.
            if (_held.ContainsKey(agent.Value))
            {
                return WhyHeld(agent);
            }

            if (!(running ? node.RequestTurn(agent, IdentityOf(agent), because, person) : node.RequestStart(agent, IdentityOf(agent), because, person)))
            {
                // The node holds this machine but does not name the role among what it can launch, so
                // nothing here will run it. Not marked pending: nothing is coming, and marking would
                // suppress the next wake on the strength of a turn that was never asked for.
                return WakeOutcome.Unreachable;
            }

            claimed = Clock.GetUtcNow();
            _pending[agent.Value] = claimed;
            _ = _unwanted.TryRemove(agent, out _);

            if (running)
            {
                _turnAsked[agent.Value] = claimed;

                if (person)
                {
                    _startWanted[agent.Value] = true;
                }
            }
        }

        // **The process went between the look and the asking.** Its detach has taken its notes already, or is about to:
        // whichever of the two takes this one acts on it. Taken here, the turn just asked for went to nobody, so its claim is
        // let go and the work is asked for as the start it should have been.
        if (running
            && !(_attached.TryGetValue(agent.Value, out var still) && !still.IsEmpty)
            && ((ICollection<KeyValuePair<string, DateTimeOffset>>)_turnAsked)
                .Remove(new KeyValuePair<string, DateTimeOffset>(agent.Value, claimed)))
        {
            _ = ((ICollection<KeyValuePair<string, DateTimeOffset>>)_pending)
                .Remove(new KeyValuePair<string, DateTimeOffset>(agent.Value, claimed));
            _ = _startWanted.TryRemove(agent.Value, out _);

            lock (_claimAndNote)
            {
                if (_held.ContainsKey(agent.Value))
                {
                    return WhyHeld(agent);
                }

                if (!node.RequestStart(agent, IdentityOf(agent), because, person))
                {
                    return WakeOutcome.Unreachable;
                }

                _pending[agent.Value] = Clock.GetUtcNow();
                _ = _unwanted.TryRemove(agent, out _);
            }

            return WakeOutcome.Started;
        }

        return running ? WakeOutcome.AlreadyRunning : WakeOutcome.Started;
    }

    /// <summary>
    /// Runs one unit of work against an attached agent's broker, alone.
    /// </summary>
    /// <typeparam name="T">What the work returns.</typeparam>
    /// <param name="agent">The agent the work is on behalf of.</param>
    /// <param name="work">The work, given the broker and the instant to stamp it with.</param>
    /// <param name="cancellationToken">Cancels the wait for the gate and the work.</param>
    /// <returns>Whatever the work returned.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="work"/> is null.</exception>
    /// <exception cref="NotAttachedException">The agent has no open stream.</exception>
    /// <remarks>
    /// The instant is supplied rather than read inside the work, so that every write in one
    /// operation carries the same one. A broker method that read the clock twice could stamp a
    /// message and its exchange a millisecond apart, which is harmless until somebody orders by
    /// it and finds an answer preceding its own question.
    /// </remarks>
    public async Task<T> RunAsync<T>(
        AgentName agent,
        Func<Parley.Broker.Broker, DateTimeOffset, CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default) =>
        (await RunNotingRewriteAsync(agent, work, cancellationToken).ConfigureAwait(false)).Value;

    /// <summary>
    /// Runs one unit of work against an attached agent's broker, alone, and says whether it waited on a rewrite of the
    /// store first.
    /// </summary>
    /// <typeparam name="T">What the work returns.</typeparam>
    /// <param name="agent">The agent the work is on behalf of.</param>
    /// <param name="work">The work, given the broker and the instant to stamp it with.</param>
    /// <param name="cancellationToken">Cancels the wait for the gate and the work.</param>
    /// <returns>Whatever the work returned, and whether a rewrite held it up (SPEC.md §4.0, §9.1).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="work"/> is null.</exception>
    /// <exception cref="NotAttachedException">The agent has no open stream.</exception>
    /// <remarks>
    /// <b>Decided here, at the gate, and not by the adapter watching its stream</b>: the stream's one slot let a finish
    /// overwrite a start the adapter had not yet read, and the reply could arrive before either, so a send that waited
    /// seconds said nothing. A rewrite runs under the gate, so one that was running when this began to wait, or that
    /// started while it waited, is one this work waited on.
    /// </remarks>
    public async Task<(T Value, bool Waited)> RunNotingRewriteAsync<T>(
        AgentName agent,
        Func<Parley.Broker.Broker, DateTimeOffset, CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);

        if (!_attached.TryGetValue(agent.Value, out var sessions) || sessions.IsEmpty)
        {
            throw new NotAttachedException(agent);
        }

        // Any of them. They are brokers for the same agent over the same connection, and differ
        // only in when each attached. The newest is taken because it needs no comparison.
        var attached = sessions[^1];

        // The count before the flag, the reverse of the order `TellTidying` writes them in; it says why.
        var started = Interlocked.Read(ref _rewritesStarted);
        var rewriting = Volatile.Read(ref _rewriting) == 1;

        _ = Interlocked.Increment(ref _agentWorkWaiting);

        try
        {
            await EnterGateAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ = Interlocked.Decrement(ref _agentWorkWaiting);
        }

        try
        {
            var waited = rewriting || Interlocked.Read(ref _rewritesStarted) != started;

            return (await work(attached.Broker, Clock.GetUtcNow(), cancellationToken).ConfigureAwait(false), waited);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Runs one unit of work against the connection, alone.
    /// </summary>
    /// <typeparam name="T">What the work returns.</typeparam>
    /// <param name="work">The work, given the connection and the current instant.</param>
    /// <param name="cancellationToken">Cancels the wait for the gate and the work.</param>
    /// <returns>Whatever the work returned.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="work"/> is null.</exception>
    /// <remarks>
    /// For the operator surface and for the node registry, neither of which speaks for an agent
    /// and neither of which therefore has a broker. It goes through the gate, and that is the
    /// whole reason it exists rather than a connection property: a caller holding the connection
    /// directly would be one <c>await</c> away from two writers.
    /// </remarks>
    public async Task<T> UseConnectionAsync<T>(
        Func<SqliteConnection, DateTimeOffset, CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);

        await EnterGateAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            return await work(_connection, Clock.GetUtcNow(), cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Runs the broker's maintenance pass — polls and retention — on the
    /// broker the host owns.
    /// </summary>
    /// <param name="cancellationToken">Cancels the pass.</param>
    /// <returns>What it did.</returns>
    /// <remarks>
    /// The pass belongs to the process that owns the store, so a deployment runs one pass over one file
    /// rather than one per repository.
    /// </remarks>
    public async Task<Parley.Broker.TickResult> TickAsync(CancellationToken cancellationToken = default)
    {
        var ticked = await UseConnectionAsync(
            (_, now, ct) => _house.TickAsync(now, ct),
            cancellationToken).ConfigureAwait(false);

        // A merge the pass sent is a Request to the coordinator, and it is woken as any receiver is (SPEC.md §5.7).
        await WakeForMergesAsync(ticked.Merges, cancellationToken).ConfigureAwait(false);

        return ticked;
    }

    /// <summary>Runs one operator operation, alone, under the store's gate, on a console carrying this broker's options.</summary>
    /// <typeparam name="T">What the work returns.</typeparam>
    /// <param name="work">The work, given the console and the instant.</param>
    /// <param name="cancellationToken">Cancels the wait for the gate and the work.</param>
    /// <returns>Whatever the work returned.</returns>
    /// <remarks>
    /// The options are the broker's own, so a roadmap check's merge, the one Request an operator operation sends (in the
    /// person's name, SPEC.md §5.7), is admitted under the same exchange policy as every other Request.
    /// </remarks>
    public Task<T> UseConsoleAsync<T>(
        Func<Parley.Broker.OperatorConsole, DateTimeOffset, CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);

        return UseConnectionAsync(
            (connection, now, ct) => work(new Parley.Broker.OperatorConsole(connection, _options), now, ct),
            cancellationToken);
    }

    /// <summary>Wakes the coordinator of each merge sent, as any receiver of a Request is woken.</summary>
    /// <param name="merges">The merges.</param>
    /// <param name="cancellationToken">Cancels the nudges.</param>
    /// <returns>A task that completes when each is asked.</returns>
    public async Task WakeForMergesAsync(IReadOnlyList<Parley.Broker.MergeSent> merges, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(merges);

        foreach (var coordinator in merges.Select(merge => merge.Coordinator).Distinct())
        {
            await NudgeAsync(coordinator, cancellationToken).ConfigureAwait(false);
            _ = RequestAttentionForMail(coordinator, "the person's roadmap check was ready to merge");
        }
    }

    /// <summary>
    /// The facilitator's pass (SPEC.md principle 2.11, §10.2): asks every attached agent that is due, wakes each, and
    /// reads back what agents have answered since the last pass.
    /// </summary>
    /// <param name="cancellationToken">Cancels the pass.</param>
    /// <returns>The answers that arrived, each recorded and waiting on a decision.</returns>
    /// <remarks>
    /// <para>
    /// <b>On the sweep rather than on an event.</b> There is no attach event to hook, and a pass over the
    /// store is also what makes a broker restart harmless: nothing is remembered in memory that the store does not say,
    /// so an agent that was running before the broker started is asked on the first pass after it.
    /// </para>
    /// <para>
    /// <b>The decision about each answer is not made here.</b> Accepting one writes the agent's launch configuration,
    /// which this project cannot reach; the host that can, decides and calls back into
    /// <see cref="AcceptAutomaticallyAsync"/> or <see cref="HoldAsync"/>.
    /// </para>
    /// <para>
    /// Each agent asked is woken exactly as a Request from an agent wakes it, through the same bounded path, so the
    /// facilitator buys no turn an ordinary message would not have.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<Parley.Broker.FacilitatorAnswer>> FacilitateAsync(
        CancellationToken cancellationToken = default)
    {
        var attached = _attached.Keys.ToArray();

        var (asked, answers) = await UseConnectionAsync(
            async (connection, now, ct) =>
            {
                var facilitator = new Parley.Broker.Facilitator(connection, _options);

                var asked = await facilitator.AskDueAsync(Facilitator, attached, now, ct).ConfigureAwait(false);
                var answers = await facilitator.ReadBackAsync(Facilitator, now, ct).ConfigureAwait(false);

                return (asked, answers);
            },
            cancellationToken).ConfigureAwait(false);

        foreach (var agent in asked)
        {
            await NudgeAsync(agent, cancellationToken).ConfigureAwait(false);
            _ = RequestAttentionForMail(agent, "Parley asked what it owns");
        }

        return answers;
    }

    /// <summary>Runs one unit of the facilitator's work, alone, under the store's gate.</summary>
    /// <typeparam name="T">What the work returns.</typeparam>
    /// <param name="work">The work, given the facilitator, its name in this store and the instant to stamp it with.</param>
    /// <param name="cancellationToken">Cancels the wait for the gate and the work.</param>
    /// <returns>Whatever the work returned.</returns>
    /// <remarks>
    /// For the operator's operations on Parley's questions (§10.2), which act through the facilitator rather than
    /// through <see cref="Parley.Broker.OperatorConsole"/>: that type may not send a Request, and asking again is one.
    /// </remarks>
    public Task<T> UseFacilitatorAsync<T>(
        Func<Parley.Broker.Facilitator, AgentName, DateTimeOffset, CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);

        return UseConnectionAsync(
            (connection, now, ct) => work(new Parley.Broker.Facilitator(connection, _options), Facilitator, now, ct),
            cancellationToken);
    }

    /// <summary>Runs an operator operation and the facilitator's part in it as one unit of work, alone.</summary>
    /// <typeparam name="T">What the work returns.</typeparam>
    /// <param name="work">The work, given the console, the facilitator, its name in this store and the instant.</param>
    /// <param name="cancellationToken">Cancels the wait for the gate and the work.</param>
    /// <returns>Whatever the work returned.</returns>
    /// <remarks>
    /// A person's ownership line and the settling of Parley's question it answers were two units, and the serve pass's
    /// automatic accept could run between them: the question still read as answered, so the agent's words were written
    /// over the person's line as automatic while the person was told theirs was recorded (review, lens 1 run 78).
    /// </remarks>
    public Task<T> UseConsoleWithFacilitatorAsync<T>(
        Func<Parley.Broker.OperatorConsole, Parley.Broker.Facilitator, AgentName, DateTimeOffset, CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);

        return UseConnectionAsync(
            (connection, now, ct) => work(
                new Parley.Broker.OperatorConsole(connection, _options),
                new Parley.Broker.Facilitator(connection, _options),
                Facilitator,
                now,
                ct),
            cancellationToken);
    }

    /// <summary>Makes an answer the agent's line, once its launch configuration has been written.</summary>
    /// <param name="answer">The answer.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>Whether it was recorded.</returns>
    public Task<bool> AcceptAutomaticallyAsync(
        Parley.Broker.FacilitatorAnswer answer,
        CancellationToken cancellationToken = default) =>
        UseConnectionAsync(
            (connection, now, ct) => new Parley.Broker.Facilitator(connection, _options)
                .AcceptAutomaticallyAsync(Facilitator, answer, now, ct),
            cancellationToken);

    /// <summary>Holds an answer for a person, saying why.</summary>
    /// <param name="answer">The answer.</param>
    /// <param name="because">Why it was not accepted automatically.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>Whether it is now waiting.</returns>
    public Task<bool> HoldAsync(
        Parley.Broker.FacilitatorAnswer answer,
        string because,
        CancellationToken cancellationToken = default) =>
        UseConnectionAsync(
            (connection, _, ct) => new Parley.Broker.Facilitator(connection, _options).HoldAsync(answer, because, ct),
            cancellationToken);

    /// <summary>The project's Auto Accept switch.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Whether it is on.</returns>
    public Task<bool> AutoAcceptAsync(CancellationToken cancellationToken = default) =>
        UseConnectionAsync(
            (connection, _, ct) => new Parley.Broker.Facilitator(connection, _options).AutoAcceptAsync(ct),
            cancellationToken);

    /// <summary>
    /// Tells an agent that something is waiting, if it is attached.
    /// </summary>
    /// <param name="agent">The agent whose inbox grew.</param>
    /// <param name="cancellationToken">Cancels the count.</param>
    /// <returns>A task that completes when the notice has been queued, or found unnecessary.</returns>
    /// <remarks>
    /// <para>
    /// Counts only, per SPEC.md §13 and the note on <c>Notice</c> in the contract: a peer's words
    /// reach a model wrapped as data, the envelope is applied by the drain, and a notice carrying
    /// the words would be a second path for the same text with no envelope on it.
    /// </para>
    /// <para>
    /// Silent when the agent is not attached, which is the ordinary case rather than a failure.
    /// SPEC.md §5.5 sends to a role whether or not its machines are awake, precisely so that
    /// work sent to something switched off waits and is flagged rather than silently omitted.
    /// </para>
    /// <para>
    /// Best effort. A notice is an optimisation over the drain the adapter would have done
    /// anyway, so failing to deliver one costs latency and never correctness — and a broker that
    /// failed a Result because it could not nudge the requester would be trading the durable
    /// half of the operation for the disposable one.
    /// </para>
    /// </remarks>
    public async Task NudgeAsync(AgentName agent, CancellationToken cancellationToken = default)
    {
        if (!_attached.TryGetValue(agent.Value, out var sessions) || sessions.IsEmpty)
        {
            return;
        }

        try
        {
            var counts = await UseConnectionAsync(
                async (connection, _, ct) =>
                {
                    var waiting = await new MessageRepository(connection)
                        .CountPendingAsync(agent, cancellationToken: ct).ConfigureAwait(false);

                    var polls = await new ConversationRepository(connection)
                        .CountOutstandingPollsAsync(agent, ct).ConfigureAwait(false);

                    return (waiting, polls);
                },
                cancellationToken).ConfigureAwait(false);

            // Every session, because every one of them is a window somebody has open. The
            // counts are the same for all of them -- an inbox belongs to an agent, not to a
            // session -- so this is one query and N cheap writes.
            foreach (var session in sessions)
            {
                session.Post(counts.waiting, counts.polls);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Deliberately swallowed. See the remarks: the notice is disposable and the
            // operation that produced it is not.
        }
    }

    /// <summary>Releases an attachment when its stream has ended.</summary>
    /// <param name="attached">The attachment.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the registry has been told.</returns>
    /// <remarks>
    /// Called by <see cref="AttachedAgent.DisposeAsync"/> rather than by a client, because the
    /// end of a stream is the only thing that means this and a client cannot be relied upon to
    /// still be there to say so.
    /// </remarks>
    internal async Task ReleaseAsync(
        AttachedAgent attached,
        CancellationToken cancellationToken = default)
    {
        // This attachment only. Two sessions for one agent are legitimate (§14), so one ending
        // must remove itself and leave the other where it is -- and the name goes only when the
        // last of them has gone.
        var last = false;

        while (_attached.TryGetValue(attached.Name.Value, out var sessions))
        {
            var remaining = sessions.Remove(attached);

            if (remaining.IsEmpty)
            {
                bool removed;

                // With when it went, so nobody reads the agent as gone and no time for it.
                lock (_workGate)
                {
                    removed = _attached.TryRemove(
                        new KeyValuePair<string, ImmutableArray<AttachedAgent>>(attached.Name.Value, sessions));

                    if (removed)
                    {
                        _linked.Detached(attached.Name, Clock.GetUtcNow());
                    }
                }

                if (removed)
                {
                    // Its last session: nothing left can report a fetch it was streamed (SPEC.md §9.5).
                    Fetches.Forget(attached.Name);
                    last = true;
                    break;
                }
            }
            else if (_attached.TryUpdate(attached.Name.Value, remaining, sessions))
            {
                break;
            }

            // Somebody attached or detached between the read and the write. Read again rather
            // than assuming: the alternative is dropping a session that arrived in the gap, and
            // it would be dropped silently.
        }

        if (!attached.StartedByParley)
        {
            TakeOpenedBack(attached.Name);
        }

        await EnterGateAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            _ = await attached.Broker.DetachAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        if (!last)
        {
            // The last left process has gone and a session somebody opened, or one a node started, is still attached: what
            // a wake passed over is that session's to read now, as it would have been had it been there at the wake.
            if (Left(attached)
                && _attached.TryGetValue(attached.Name.Value, out var others)
                && !others.Any(Left))
            {
                _ = _leftPassedOver.TryRemove(attached.Name.Value, out _);
            }

            return;
        }

        // **A process a person stopped takes its runner's reason with it**, once it has gone and not before: while it is still
        // going its row reads running, and a reason gone then would read as Claude working again (review, lens 1 on
        // d0672fcb). A restart keeps it until the new process says (SPEC.md §11.6).
        // Not when a launch has been reported since: the reason held now is the new process's, or nothing known at its start.
        if (attached.LaunchToken is { } gone
            && _forgetWhenGone.TryRemove(new KeyValuePair<string, string>(attached.Name.Value, gone))
            && _launches.TryGetValue(attached.Name, out var current)
            && string.Equals(current.Token, gone, StringComparison.Ordinal))
        {
            ForgetProblem(attached.Name);
        }

        // The process has gone. Each note is taken whatever the others say, so none is left behind for a later process.
        var asked = _turnAsked.TryRemove(attached.Name.Value, out var lost);
        var wanted = _startWanted.TryRemove(attached.Name.Value, out _);
        var lifted = _liftedWhileUp.TryRemove(attached.Name.Value, out _);
        var passedOver = _leftPassedOver.TryRemove(attached.Name.Value, out _);
        var takenBack = _startTakenBack.TryRemove(attached.Name.Value, out _);
        var owedOnLeft = _owedOnLeft.TryRemove(attached.Name.Value, out _);

        // **The note a lapse's start waited on was taken already**: a person's kill or stop took it, neither of which starts
        // the agent, or a session that took over did. Either settles the lapse in this run, so the store does not keep it for the next.
        if (owedOnLeft && !passedOver)
        {
            await ClearPaidAsync(attached.Name).ConfigureAwait(false);
        }

        if (!(asked || wanted || lifted || passedOver || takenBack))
        {
            return;
        }

        // **Only the claim the noted turn left**, by key and value. Any other claim is a start a newer message has already
        // asked for, and dropping it bought a second start for one message; telling them apart by time left a turn asked a
        // moment after the session began to leave looking like such a start, with its message unread and nothing coming.
        if (asked)
        {
            _ = ((ICollection<KeyValuePair<string, DateTimeOffset>>)_pending)
                .Remove(new KeyValuePair<string, DateTimeOffset>(attached.Name.Value, lost));
        }

        // **A turn was asked of the process that has just ended, it was let go while a stop was waiting for it, or a wake
        // passed it over as left running** (SPEC.md §11.1, §14). What was asked is asked for again, as a start. A held agent
        // is declined where every wake is, so a hold made meanwhile still holds.
        try
        {
            if (lifted || passedOver || takenBack)
            {
                // A lift pays what the hold put off, whatever else was asked: open work the agent owes as well as
                // anything uncollected. Gated on the turn's mail alone, an agent let go before its turn had ended was
                // left stopped with the work it had already collected. A left process that has gone is paid the same way:
                // the restart wake passed over the work it had collected and left open, and every message's wake its mail.
                var outcome = await WakeIfOwingAsync(
                    attached.Name,
                    CancellationToken.None,
                    lifted
                        ? "it is no longer stopped, and work or mail is waiting for it"
                        : passedOver
                            ? "a process a node that is gone left running has ended, and work or mail is waiting for it"
                            : StartOwedAgain)
                    .ConfigureAwait(false);

                // Somebody opened it again before the start was asked for, so it is owed when that session closes, or now if it has.
                if (takenBack && outcome == WakeOutcome.OpenOutside)
                {
                    _startTakenBack[attached.Name.Value] = true;

                    if (!_attached.ContainsKey(attached.Name.Value) && _startTakenBack.TryRemove(attached.Name.Value, out _))
                    {
                        outcome = await WakeIfOwingAsync(attached.Name, CancellationToken.None, StartOwedAgain).ConfigureAwait(false);
                    }
                }

                // **A lapse's start passed over while this process ran is paid now, and only now cleared from the store.**
                // Not when nobody could be asked: a broker stopping closes its node's stream before this runs, so the asking
                // finds no node, and the lapse is the next join's to pay, or the next start's.
                if (owedOnLeft)
                {
                    if (outcome == WakeOutcome.Unreachable)
                    {
                        _owed[attached.Name.Value] = true;
                    }
                    else
                    {
                        await ClearPaidAsync(attached.Name).ConfigureAwait(false);
                    }
                }

                // A person's start asked meanwhile is still owed when the lift found nothing to pay. If the lift did
                // ask, its claim answers the asking below as already coming, so nothing is started twice.
                if (!wanted)
                {
                    return;
                }
            }

            // Only an agent still registered and not retired, as every wake the broker makes on its own account asks
            // (WakeIfOwingAsync): the person may have retired or purged it since the turn was asked, and a start then would
            // run a process the person's own Start is refused, in a repository they had withdrawn. And, unless a person
            // asked for the start themselves, only when something is still waiting: a turn that was taken collected its
            // mail, and work the agent had already collected does not start it again.
            var (active, waiting) = await UseConnectionAsync(
                async (connection, _, ct) =>
                    ((await new AgentRepository(connection).GetAllAsync(ct).ConfigureAwait(false))
                        .Any(row => row.Name == attached.Name && row.Status == AgentStatus.Active),
                     await new MessageRepository(connection).CountPendingAsync(attached.Name, cancellationToken: ct).ConfigureAwait(false)
                     + await new ConversationRepository(connection).CountOutstandingPollsAsync(attached.Name, ct).ConfigureAwait(false) > 0),
                CancellationToken.None).ConfigureAwait(false);

            if (active && (waiting || wanted))
            {
                _ = RequestAttentionForMail(
                    attached.Name,
                    wanted ? "a person asked to start it while its process was still going" : "a turn asked of it was not taken before its process went");
            }
        }
        catch (Exception)
        {
            // The session has gone and its row says so. The wake is an extra: the work stays open and is flagged on the
            // ordinary schedule, and the next message for the agent starts it.
        }
    }

    /// <summary>
    /// Ends every held stream, without touching the registry.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Called when the host begins stopping, before it waits for its handlers. An <c>Attach</c>
    /// handler blocks on a read that completes only when its channel does, so without this a
    /// graceful shutdown waits the full shutdown timeout for every attached agent — thirty
    /// seconds by default, and the same thirty whether one agent is attached or twenty.
    /// </para>
    /// <para>
    /// The registry is left alone deliberately. A broker that is stopping has <c>connected</c>
    /// counts that mean nothing until it comes back, and it clears them at startup rather than
    /// racing every handler on the way out — which is also the only arrangement that survives
    /// the shutdown it most needs to, the one where it did not get to run anything.
    /// </para>
    /// <para>
    /// <b>And every stream held after it.</b> It runs once, when the host begins stopping, but an adapter can attach
    /// again (or a node join) while the host is still stopping. Each of those is closed as it is held, or it would hold
    /// the host for the same thirty seconds this exists to save.
    /// </para>
    /// </remarks>
    public void CloseStreams()
    {
        // First, and a full fence, so a session held after this is either seen below or sees the flag itself.
        _ = Interlocked.Exchange(ref _closing, 1);

        foreach (var sessions in _attached.Values)
        {
            foreach (var attached in sessions)
            {
                attached.Close();
            }
        }

        foreach (var node in _nodes.Values)
        {
            node.Close();
        }
    }

    /// <summary>Closes the database.</summary>
    /// <returns>A task that completes when it is closed.</returns>
    public async ValueTask DisposeAsync()
    {
        // A restart wake still waiting for processes to attach again is ended, and one already reading is waited for while
        // the store is open. Neither faults: a wake that cannot finish is forgotten.
        try
        {
            await _stopping.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // Disposed before: there is nothing left to end.
        }

        await Task.WhenAll(_restartWakes.Values).ConfigureAwait(false);

        // First, while the store is still open: a sweep in progress finishes the entry it is on and stops.
        await Sweeper.DisposeAsync().ConfigureAwait(false);

        CloseStreams();

        _attached.Clear();
        _nodes.Clear();
        _gate.Dispose();
        _stopping.Dispose();

        if (_ownsConnection)
        {
            await _connection.DisposeAsync().ConfigureAwait(false);

            // Disposing returns the connection to Microsoft.Data.Sqlite's pool, which keeps the
            // file open. For a broker stopped because its project was removed, that is the
            // difference between `remove --destroy` deleting the store and being told something
            // still has it open -- by this process, which has just said it stopped. This pool
            // only: the other projects' connections are theirs.
            SqliteConnection.ClearPool(_connection);
        }

        Files.Dispose();

        // Last, after the connection and its pool have let go of the file. Released any earlier, a
        // broker started the moment this one stopped could open a database this process still had
        // open -- two processes on one store, which is the thing the claim exists to stop.
        _storeLock?.Dispose();
    }
}
