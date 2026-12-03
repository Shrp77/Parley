using Grpc.Core;
using Grpc.Core.Interceptors;
using Grpc.Net.Client;
using Parley.Core;
using Wire = Parley.Transport;

namespace Parley.Mcp;

/// <summary>
/// This adapter's connection to the broker of SPEC.md §4, held open for as long as it runs.
/// </summary>
/// <remarks>
/// <para>
/// <b>An adapter cannot reach a store, because it references none.</b> SQLite in WAL mode needs
/// coherent shared memory between every process touching the file, so only one process, on the
/// machine that owns the file, may open it.
/// </para>
/// <para>
/// <b>The attach stream is the agent's presence.</b> §4.0: a connection is evidence. Opening it
/// is what registers this agent and releases whatever its last session abandoned; letting it end
/// is what says the agent has gone, and there is nothing to renew in between.
/// </para>
/// <para>
/// <b>No gate, and none needed.</b> gRPC multiplexes concurrent calls over one socket by design;
/// serialising is the broker's job, on the machine that owns the file.
/// </para>
/// <para>
/// <b>It re-attaches when the stream drops.</b> A broker restarts — an upgrade, a reboot, a
/// service manager restarting it — and every adapter's stream ends with it. Without this they
/// would stay running and refuse every operation as not attached until somebody noticed and
/// restarted each editor, which is the worst failure mode available: nothing crashes, nothing
/// logs, and a fleet of agents quietly stops answering.
/// </para>
/// </remarks>
public sealed class BrokerLink : IAsyncDisposable
{
    /// <summary>
    /// What this server records as the adapter attaching its agent.
    /// </summary>
    /// <remarks>
    /// A capability name rather than a vendor one, matching §11.1's classification. Every client
    /// that speaks MCP reaches the broker the same way, so the vendor of the one that launched
    /// this process tells an operator nothing they can act on.
    /// </remarks>
    public const string Adapter = "mcp";

    /// <summary>How long to wait before trying the broker again.</summary>
    /// <remarks>
    /// Fixed rather than backing off, and short. A broker being restarted is back within seconds
    /// and the cost of asking is one refused connection; the case a long backoff protects
    /// against — a thundering herd — does not arise here, because the herd is a handful of
    /// editors on one machine talking to a process on the same machine.
    /// </remarks>
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(2);

    /// <summary>How long an attach waits for the broker's first word, the attach result, after connecting.</summary>
    /// <remarks>
    /// Ten seconds. The connect alone was bounded, so something that took the connection and never answered held the attach,
    /// and with it the adapter's start and every project's changes, until the operating system gave up, about 105 seconds,
    /// again at every look (review, round 11, PR #122). A broker answers an attach in milliseconds; one that has not in ten
    /// seconds is not going to.
    /// </remarks>
    public static readonly TimeSpan AttachWithin = TimeSpan.FromSeconds(10);

    /// <summary>What a call refused before it left this machine, because it was already cancelled, says.</summary>
    /// <remarks>So a tool can say nothing was sent, which only a call that never left can say (review, round 11).</remarks>
    public const string CancelledBeforeSent = "The call was cancelled before it left this machine.";

    private readonly GrpcChannel _channel;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Wire.AttachRequest _request;
    private readonly Task _pump;

    private readonly Lock _using = new();

    private AsyncServerStreamingCall<Wire.Event> _stream;
    private int _disposed;

    // Acts that chose this link and have not finished, and whether it is to close once they have. Under _using.
    private int _acts;
    private bool _retiring;
    private TaskCompletionSource? _idle;

    private BrokerLink(
        GrpcChannel channel,
        Wire.Agents.AgentsClient agents,
        AsyncServerStreamingCall<Wire.Event> stream,
        Wire.AttachRequest request,
        AgentName agent,
        string project,
        Wire.Attached attached)
    {
        _channel = channel;
        _stream = stream;
        _request = request;

        Agents = agents;
        Agent = agent;
        Project = project;
        Attached = attached;

        _pump = Task.Run(PumpAsync);
    }

    /// <summary>Gets the client every operation goes through.</summary>
    public Wire.Agents.AgentsClient Agents { get; }

    /// <summary>Gets the agent this server speaks for.</summary>
    public AgentName Agent { get; }

    /// <summary>Gets the project this link is to, as this machine's registry names it.</summary>
    /// <remarks>
    /// Held here and never sent: the broker sees an ordinary attach by an ordinary agent (SPEC.md §4.1.2). It is what the
    /// adapter tells its agent a message came from, and what a stop is reported under.
    /// </remarks>
    public string Project { get; }

    /// <summary>Gets why this link stopped for good, or null while it is attached or trying to be.</summary>
    /// <value>
    /// Set once, before <see cref="Ended"/> is raised, when the broker refused a re-attach for a reason retrying cannot
    /// fix: this agent retired in the project, or a name another repository holds.
    /// </value>
    public string? Stopped { get; private set; }

    /// <summary>Gets whether <see cref="Stopped"/> was a retirement, which a person clears by reinstating the agent.</summary>
    public bool StoppedRetired { get; private set; }

    /// <summary>Raised on the pump's thread once, after <see cref="Stopped"/> is set.</summary>
    /// <remarks>
    /// So the adapter can stop this project and only this one (SPEC.md §4.1.2). Before, the pump simply ended and the link
    /// stayed in place refusing every act as not attached, with nothing saying why. A handler must not wait for this link
    /// to be disposed, because disposing waits for the thread that raised it.
    /// </remarks>
    public event EventHandler? Ended;

    /// <summary>Gets what the most recent attach sequence of SPEC.md §14 did.</summary>
    /// <value>
    /// Replaced when the link re-attaches after a broker restart, because the newer sequence is
    /// the one that describes what this agent currently owes.
    /// </value>
    public Wire.Attached Attached { get; private set; }

    /// <summary>Gets how much is waiting, as of the last notice the broker sent.</summary>
    /// <value>
    /// Updated whenever the broker speaks, and zero before it has. Read by nothing that decides
    /// protocol behaviour: it is a count for an adapter to surface, and the messages themselves
    /// arrive only through a drain, wrapped in the envelope §13 requires.
    /// </value>
    public Wire.Notice Waiting { get; private set; } = new();

    /// <summary>Raised on the pump's thread each time the broker sends a notice, after <see cref="Waiting"/> is updated.</summary>
    /// <remarks>
    /// A signal and nothing more: a handler reads <see cref="Waiting"/> for the counts. It must return quickly, because
    /// the pump reading the broker's stream is the thread that raises it.
    /// </remarks>
    public event EventHandler? NoticeReceived;

    /// <summary>Raised after this agent collected its inbox, once <see cref="Waiting"/> holds what is left.</summary>
    /// <remarks>
    /// The broker posts a notice when mail arrives and never when a drain takes it, so without this the count an adapter
    /// holds only ever rises — and anything that tells the model once per rise would tell it once for ever.
    /// </remarks>
    public event EventHandler? Collected;

    /// <summary>Records that this agent collected its inbox, and reads what is still waiting.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>A task that completes when <see cref="Collected"/> has been raised.</returns>
    /// <remarks>
    /// <para>
    /// Best effort. The read is one more call to a broker that has just answered the drain; if it fails, the counts are
    /// taken as empty rather than left as they were, because a stale count read as new mail is a turn spent finding
    /// nothing, and the broker's next notice corrects either.
    /// </para>
    /// <para>
    /// <b>Never throws for the count</b>, whatever stops it: a link closed under it, or the call cancelled. The drain before
    /// it has already taken the messages, so a throw here lost them; they reach the agent without the count instead
    /// (review, round 10, PR #122).
    /// </para>
    /// </remarks>
    public async Task CollectedAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            Waiting = await Agents.WaitingAsync(
                new Wire.WaitingRequest { Agent = Agent.Value }, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception uncounted) when (uncounted is RpcException or ObjectDisposedException
                                              or OperationCanceledException or InvalidOperationException)
        {
            Waiting = new Wire.Notice();
        }

        Collected?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Notes one more act going through this link, unless it is closing.</summary>
    /// <returns>True when the act may go through it; false once <see cref="CloseWhenIdleAsync"/> has begun.</returns>
    /// <remarks>Called by <see cref="AdapterLinks.Choose"/> under its own lock, while the link is still its project's.</remarks>
    internal bool Enter()
    {
        lock (_using)
        {
            if (_retiring)
            {
                return false;
            }

            _acts++;

            return true;
        }
    }

    /// <summary>Notes that one act <see cref="Enter"/> let through has finished.</summary>
    internal void Leave()
    {
        TaskCompletionSource? idle = null;

        lock (_using)
        {
            _acts--;

            if (_retiring && _acts == 0)
            {
                idle = _idle;
            }
        }

        _ = idle?.TrySetResult();
    }

    /// <summary>Closes this link once every act that chose it has finished, letting no new one choose it.</summary>
    /// <returns>A task that completes when it is closed.</returns>
    /// <remarks>
    /// <b>A call is never cut off by its own adapter.</b> Closing a link under a call made the broker record a request the
    /// agent was told was not sent, and lost what a collection had just taken (review, round 10, PR #122). What the registry
    /// moved on from waits here, so the act finishes on the link it began on.
    /// </remarks>
    public async Task CloseWhenIdleAsync()
    {
        Task idle;

        lock (_using)
        {
            _retiring = true;

            if (_acts == 0)
            {
                idle = Task.CompletedTask;
            }
            else
            {
                _idle ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                idle = _idle.Task;
            }
        }

        await idle.ConfigureAwait(false);
        await DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Connects to one project's broker and attaches this agent there.
    /// </summary>
    /// <param name="options">Who this server speaks for.</param>
    /// <param name="target">Which project, where its broker is, and the agent's line there.</param>
    /// <param name="cancellationToken">Cancels the attach.</param>
    /// <returns>The link.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> or <paramref name="target"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="target"/> has no broker address.</exception>
    /// <exception cref="AgentRetiredException">This agent's registration has been withdrawn in that project.</exception>
    /// <exception cref="BrokerUnreachableException">Nothing is listening.</exception>
    /// <remarks>
    /// The attach runs before the link exists rather than lazily, because §14 makes it the thing that
    /// invalidates what the previous session believed — and every operation refuses until it
    /// has. A failure here is one project's (<see cref="AdapterLinks"/>), never the process's.
    /// </remarks>
    public static async Task<BrokerLink> StartAsync(
        ServerOptions options,
        LinkTarget target,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(target);

        if (target.Broker is not { Length: > 0 } broker)
        {
            throw new ArgumentException($"Project '{target.Project}' has no broker address to attach to.", nameof(target));
        }

        var channel = GrpcChannel.ForAddress(broker, new GrpcChannelOptions
        {
            // A short connect timeout, because the default is ten seconds and this sits in front
            // of a model's turn. A broker that is down is down: waiting longer does not find it,
            // and every tool call blocking for ten seconds before reporting so turns one stopped
            // process into a session that feels broken.
            //
            // It bounds connecting only. A broker that answers and then takes its time is a
            // different problem, and one nothing here should be second-guessing -- an ask can
            // legitimately do real work.
            HttpHandler = new SocketsHttpHandler
            {
                ConnectTimeout = TimeSpan.FromSeconds(2),

                // Long enough that an idle attach stream is not torn down by a proxy or the
                // operating system, which would present as an agent that stops being told it has
                // mail after a quiet hour.
                KeepAlivePingDelay = TimeSpan.FromSeconds(60),
                KeepAlivePingTimeout = TimeSpan.FromSeconds(30),
                EnableMultipleHttp2Connections = true
            }
        });

        try
        {
            var agents = new Wire.Agents.AgentsClient(channel.Intercept(new NotSentWhenCancelled()));

            var request = new Wire.AttachRequest
            {
                Agent = options.Agent.Value,
                Adapter = Adapter,
                Tier = Wire.AgentTier.Pull,
                Workspace = options.Workspace ?? string.Empty,
                Owns = target.Owns ?? string.Empty,
                ProtocolVersion = ProtocolVersion.Current,
                LaunchToken = options.LaunchToken ?? string.Empty,
                Identity = options.Identity.Known ? options.Identity.ToString() : string.Empty,
                ProcessId = HostProcess.Id() ?? 0
            };

            var stream = agents.Attach(request, cancellationToken: cancellationToken);

            // The first event is always the attach result. Awaited here so that a refusal — a
            // retired agent, a name held by another repository — arrives as a failed launch
            // rather than as a tool call failing later for reasons the model cannot act on.
            // Bounded (AttachWithin): cancelling the wait ends the call, and nothing after the
            // first event depends on this token, which is disposed once it has come.
            if (!await FirstEventAsync(stream, broker, cancellationToken).ConfigureAwait(false)
                || stream.ResponseStream.Current.EventCase != Wire.Event.EventOneofCase.Attached)
            {
                throw new InvalidOperationException(
                    "The broker did not acknowledge the attach. This is a version mismatch " +
                    $"between this adapter and the broker at {broker}.");
            }

            return new BrokerLink(
                channel, agents, stream, request, options.Agent, target.Project,
                stream.ResponseStream.Current.Attached);
        }
        catch (RpcException failure) when (failure.StatusCode == StatusCode.Unavailable)
        {
            channel.Dispose();

            throw new BrokerUnreachableException(broker, failure);
        }
        catch (RpcException failure) when (IsRetired(failure))
        {
            channel.Dispose();

            throw new AgentRetiredException(options.Agent);
        }
        catch
        {
            channel.Dispose();
            throw;
        }
    }

    /// <summary>Waits for an attach's first event, for at most <see cref="AttachWithin"/>.</summary>
    /// <param name="stream">The attach.</param>
    /// <param name="broker">Where it went, for the message.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>Whether an event came.</returns>
    /// <exception cref="BrokerSilentException">Nothing came in time.</exception>
    private static async Task<bool> FirstEventAsync(
        AsyncServerStreamingCall<Wire.Event> stream, string broker, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        deadline.CancelAfter(AttachWithin);

        try
        {
            return await stream.ResponseStream.MoveNext(deadline.Token).ConfigureAwait(false);
        }
        catch (Exception waited) when (waited is RpcException { StatusCode: StatusCode.Cancelled } or OperationCanceledException
                                           && deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            stream.Dispose();

            throw new BrokerSilentException(broker, AttachWithin);
        }
    }

    /// <summary>Refuses a call whose cancellation came before it was made, saying it never left.</summary>
    /// <remarks>
    /// The transport refuses such a call as cancelled too, in words that cannot be told from a call cut off after it went.
    /// Refused here first, a tool can say nothing was sent and mean it (review, round 11, PR #122).
    /// </remarks>
    private sealed class NotSentWhenCancelled : Interceptor
    {
        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
            TRequest request,
            ClientInterceptorContext<TRequest, TResponse> context,
            AsyncUnaryCallContinuation<TRequest, TResponse> continuation)
        {
            ArgumentNullException.ThrowIfNull(continuation);
            Refuse(context.Options);

            return continuation(request, context);
        }

        public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(
            ClientInterceptorContext<TRequest, TResponse> context,
            AsyncClientStreamingCallContinuation<TRequest, TResponse> continuation)
        {
            ArgumentNullException.ThrowIfNull(continuation);
            Refuse(context.Options);

            return continuation(context);
        }

        public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(
            TRequest request,
            ClientInterceptorContext<TRequest, TResponse> context,
            AsyncServerStreamingCallContinuation<TRequest, TResponse> continuation)
        {
            ArgumentNullException.ThrowIfNull(continuation);
            Refuse(context.Options);

            return continuation(request, context);
        }

        public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(
            ClientInterceptorContext<TRequest, TResponse> context,
            AsyncDuplexStreamingCallContinuation<TRequest, TResponse> continuation)
        {
            ArgumentNullException.ThrowIfNull(continuation);
            Refuse(context.Options);

            return continuation(context);
        }

        public override TResponse BlockingUnaryCall<TRequest, TResponse>(
            TRequest request,
            ClientInterceptorContext<TRequest, TResponse> context,
            BlockingUnaryCallContinuation<TRequest, TResponse> continuation)
        {
            ArgumentNullException.ThrowIfNull(continuation);
            Refuse(context.Options);

            return continuation(request, context);
        }

        private static void Refuse(CallOptions options)
        {
            if (options.CancellationToken.IsCancellationRequested)
            {
                throw new RpcException(new Status(StatusCode.Cancelled, CancelledBeforeSent));
            }
        }
    }

    private async Task PumpAsync()
    {
        while (!_cancellation.IsCancellationRequested)
        {
            try
            {
                await foreach (var received in _stream.ResponseStream
                    .ReadAllAsync(_cancellation.Token).ConfigureAwait(false))
                {
                    // A rewrite of the store is read and left: a send's reply says whether it waited on one.
                    if (received.EventCase == Wire.Event.EventOneofCase.Notice)
                    {
                        Waiting = received.Notice;
                        NoticeReceived?.Invoke(this, EventArgs.Empty);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // The ordinary end of an attachment.
                return;
            }
            catch (RpcException)
            {
                // The broker went away, which is what the loop below is for.
            }

            if (!await ReattachAsync().ConfigureAwait(false))
            {
                return;
            }
        }
    }

    /// <summary>Opens a new attach stream after the previous one ended.</summary>
    /// <returns><see langword="false"/> if this link is being disposed.</returns>
    /// <remarks>
    /// <para>
    /// The same request, deliberately. Re-attaching runs the sequence of SPEC.md §14 again —
    /// which releases whatever this agent abandoned when the broker went down, and is exactly
    /// what an agent coming back is supposed to do.
    /// </para>
    /// <para>
    /// A refusal that is not a connection failure ends the loop. A retired agent or a name
    /// another repository has taken will refuse identically for ever, and retrying it every two
    /// seconds would fill a log with the same line rather than surfacing anything. It is said through
    /// <see cref="Ended"/>, so the adapter stops this one project and carries on in the others.
    /// </para>
    /// </remarks>
    private async Task<bool> ReattachAsync()
    {
        while (!_cancellation.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(RetryAfter, _cancellation.Token).ConfigureAwait(false);

                var stream = Agents.Attach(_request, cancellationToken: _cancellation.Token);

                bool answered;

                try
                {
                    answered = await FirstEventAsync(stream, _channel.Target, _cancellation.Token).ConfigureAwait(false);
                }
                catch (BrokerSilentException)
                {
                    // Something took the connection and said nothing: round again, as for a broker still down.
                    stream.Dispose();
                    continue;
                }
                catch (Exception)
                {
                    // A transport failure rounds again and a refusal stops: either way this call is finished with, and is
                    // let go here rather than left open for each round (review, round 21, PR #122).
                    stream.Dispose();
                    throw;
                }

                if (!answered
                    || stream.ResponseStream.Current.EventCase
                        != Wire.Event.EventOneofCase.Attached)
                {
                    stream.Dispose();
                    continue;
                }

                var previous = Interlocked.Exchange(ref _stream, stream);
                previous.Dispose();

                Attached = stream.ResponseStream.Current.Attached;

                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (RpcException failure) when (IsTransport(failure))
            {
                // Still down, or the connection failed on the way: not the broker's word on the agent. Round again
                // (review, round 13).
            }
            catch (RpcException failure)
            {
                // Refused for a reason retrying cannot fix. See the remarks. Said, so this project stops and no other.
                Stop(failure);

                return false;
            }
        }

        return false;
    }

    /// <summary>Whether an attach failed in the transport rather than being refused by the broker.</summary>
    /// <param name="failure">How it failed.</param>
    /// <returns>True when the connection failed: worth trying again soon, and never reported as a refusal.</returns>
    /// <remarks>
    /// The broker refuses an attach with a precondition, a permission or an argument, in its own words. Anything the client
    /// made of a connection breaking (a keep-alive lost, an HTTP error, a stream reset) carries the exception that caused
    /// it, or a code the broker never sends for an attach; reading it as a refusal parked the project for a minute and told
    /// the agent its broker had refused it (review, round 13, PR #122).
    /// </remarks>
    internal static bool IsTransport(RpcException failure)
    {
        ArgumentNullException.ThrowIfNull(failure);

        return failure.StatusCode is StatusCode.Unavailable or StatusCode.Internal or StatusCode.Unknown
                   or StatusCode.Cancelled or StatusCode.DeadlineExceeded or StatusCode.Aborted or StatusCode.DataLoss
               || failure.Status.DebugException is not null;
    }

    /// <summary>Whether a refused attach is this agent's retirement.</summary>
    /// <param name="failure">The refusal.</param>
    /// <returns>True when the broker refused it as retired.</returns>
    /// <remarks>
    /// Read from the broker's words because the wire gives a refused attach no reason code. One place, so the first attach
    /// and a re-attach cannot come to read the same refusal differently.
    /// </remarks>
    private static bool IsRetired(RpcException failure) =>
        failure.StatusCode == StatusCode.FailedPrecondition
        && failure.Status.Detail.Contains("retired", StringComparison.OrdinalIgnoreCase);

    /// <summary>Records why this link stopped for good, and says so.</summary>
    /// <param name="failure">The broker's refusal of a re-attach.</param>
    private void Stop(RpcException failure)
    {
        StoppedRetired = IsRetired(failure);
        Stopped = StoppedRetired
            ? $"this agent is retired in {Project}; a person reinstates it there"
            : $"{Project}'s broker refused this agent: {failure.Status.Detail}";

        Ended?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Gets a value indicating whether this link has been closed, or is closing.</summary>
    internal bool Closed => Volatile.Read(ref _disposed) == 1;

    /// <summary>Ends the attachment, which is what tells the broker this agent has gone.</summary>
    /// <returns>A task that completes when the connection is closed.</returns>
    /// <remarks>Closing it outright also ends a <see cref="CloseWhenIdleAsync"/> still waiting for acts to finish.</remarks>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        TaskCompletionSource? waiting;

        lock (_using)
        {
            _retiring = true;
            waiting = _idle;
        }

        _ = waiting?.TrySetResult();

        await _cancellation.CancelAsync().ConfigureAwait(false);

        try
        {
            await _pump.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected: the pump was cancelled above.
        }

        _stream.Dispose();
        _cancellation.Dispose();

        await _channel.ShutdownAsync().ConfigureAwait(false);
        _channel.Dispose();
    }
}
