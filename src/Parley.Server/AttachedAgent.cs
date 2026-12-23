using System.Threading.Channels;
using Parley.Core;
using Wire = Parley.Transport;

namespace Parley.Server;

/// <summary>
/// One agent's open <c>Attach</c> stream, which is the whole of what "connected" means.
/// </summary>
/// <remarks>
/// <para>
/// SPEC.md §4.0: a connection is evidence. This object exists for exactly as long as the stream
/// does, and its disposal is what tells the registry the agent has gone — so a clean shutdown, a
/// killed process and a severed network are one event rather than three cases, because from this
/// side of the socket they are one event.
/// </para>
/// <para>
/// <b>The queue drops rather than blocks.</b> A notice says how much is waiting, so the newest
/// one makes every older one redundant: an adapter that receives "4 waiting" has no use for the
/// "2 waiting" it never read. Keeping a single slot and overwriting it means a slow reader
/// falls behind by latency rather than by memory, and cannot make the broker wait — which
/// matters because the broker writes these while holding nothing, but the alternative is an
/// unbounded queue per agent and an agent that never reads is exactly the agent that has stopped
/// working.
/// </para>
/// </remarks>
public sealed class AttachedAgent : IAsyncDisposable
{
    private readonly BrokerRuntime _runtime;
    private readonly Channel<Wire.Notice> _notices;

    private readonly Channel<bool> _tidying = TidyingQueue();

    private int _closed;

    internal AttachedAgent(
        BrokerRuntime runtime,
        AgentName name,
        Parley.Broker.Broker broker,
        Parley.Broker.StartResult started,
        string? launchToken = null,
        long? processId = null)
    {
        _runtime = runtime;
        Name = name;
        Broker = broker;
        Started = started;
        LaunchToken = launchToken;
        ProcessId = processId;

        // One slot, newest wins. See the remarks: a notice supersedes its predecessor entirely,
        // so a backlog of them carries no information a single current one does not.
        _notices = Channel.CreateBounded<Wire.Notice>(
            new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false
            });
    }

    /// <summary>Gets the agent this stream belongs to.</summary>
    public AgentName Name { get; }

    /// <summary>The launch token this attachment presented, or <see langword="null"/> for none.</summary>
    public string? LaunchToken { get; }

    /// <summary>The process its adapter said hosts it, or <see langword="null"/> when the adapter did not say.</summary>
    /// <remarks>A label the adapter gave and never authority: what a node ends by it is checked on the node (SPEC.md §11.1).</remarks>
    public long? ProcessId { get; }

    /// <summary>The folder its adapter said it works in, or <see langword="null"/> when the adapter did not say.</summary>
    internal string? Folder { get; init; }

    /// <summary>Whether this is a process a node started, by the token it presented (SPEC.md §11.7).</summary>
    /// <remarks>
    /// <para>False is "open outside Parley": no node can give it a turn.</para>
    /// <para>
    /// <b>Read against the token the node last reported, not settled at attach</b> (lens 1 run 104). A token spent on its
    /// first attach left the same process, reconnecting after a dropped stream or a broker restart, open outside Parley
    /// for good: never woken, and refused a person's start. A token is good until the node starts the agent again with a
    /// new one, so a process that outlived that launch still reads as outside.
    /// </para>
    /// </remarks>
    public bool StartedByParley => _runtime.IsCurrentLaunch(Name, LaunchToken);

    /// <summary>Gets what the attach sequence of SPEC.md §14 did.</summary>
    public Parley.Broker.StartResult Started { get; }

    /// <summary>Gets the broker bound to this agent.</summary>
    internal Parley.Broker.Broker Broker { get; }

    /// <summary>Gets the notices waiting to go down the stream.</summary>
    /// <value>Completes when the attachment closes, which ends the stream.</value>
    internal ChannelReader<Wire.Notice> Notices => _notices.Reader;

    /// <summary>Queues a notice, discarding any the reader has not taken.</summary>
    /// <param name="messagesWaiting">How many messages are waiting.</param>
    /// <param name="pollsWaiting">How many closure polls are waiting.</param>
    internal void Post(int messagesWaiting, int pollsWaiting) =>
        _ = _notices.Writer.TryWrite(new Wire.Notice
        {
            MessagesWaiting = messagesWaiting,
            ClosurePollsWaiting = pollsWaiting
        });

    /// <summary>Ends the stream without touching the registry.</summary>
    /// <remarks>
    /// For a runtime shutting down, where the connection is about to close and a detach written
    /// against it would either fail or be lost. The registry is left as it is on purpose: a
    /// broker that stopped is a broker whose <c>connected</c> counts are meaningless until it
    /// comes back, and it reconciles them at startup rather than racing to tidy up on the way
    /// out.
    /// </remarks>
    internal void Close()
    {
        _ = _notices.Writer.TryComplete();
        _ = _tidying.Writer.TryComplete();
    }

    /// <summary>Gets whether the store is being rewritten, each time that changes.</summary>
    /// <value>Completes when the attachment closes.</value>
    internal ChannelReader<bool> Tidying => _tidying.Reader;

    /// <summary>Queues whether the store is being rewritten, discarding a change the reader has not taken.</summary>
    /// <param name="underway">Whether a rewrite has started or finished.</param>
    internal void Tidy(bool underway) => _ = _tidying.Writer.TryWrite(underway);

    /// <summary>Makes the queue of rewrites starting and finishing that one session's stream reads.</summary>
    /// <returns>The queue.</returns>
    /// <remarks>
    /// <b>Two slots, newest wins.</b> A rewrite says it started and then that it finished, one rewrite at a time under
    /// the gate, so the two newest always hold the latest start, and its finish once there is one. One slot let the
    /// finish overwrite a start the stream had not yet written, and a surface told only that a rewrite finished never
    /// said one was running.
    /// </remarks>
    internal static Channel<bool> TidyingQueue() => Channel.CreateBounded<bool>(
        new BoundedChannelOptions(2) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    /// <summary>Ends the stream and tells the registry the agent has gone.</summary>
    /// <returns>A task that completes when the registry has been told.</returns>
    public async ValueTask DisposeAsync()
    {
        // Once. A stream can end and be disposed by both the handler's finally and the host's
        // shutdown, and a second detach would decrement `connected` for a session that had
        // already been accounted for -- which is how an agent with one window open comes to look
        // like an agent with none.
        if (Interlocked.Exchange(ref _closed, 1) == 1)
        {
            return;
        }

        Close();

        await _runtime.ReleaseAsync(this, CancellationToken.None).ConfigureAwait(false);
    }
}
