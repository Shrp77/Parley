using System.Threading.Channels;
using Grpc.Core;
using Parley.Core;
using Parley.Store;
using Wire = Parley.Transport;

namespace Parley.Server;

/// <summary>
/// The machine surface of SPEC.md §4: one node per machine, holding one connection.
/// </summary>
/// <remarks>
/// <para>
/// <b>A node is not a relay.</b> §4 says so and it shapes everything here: no message passes
/// through this service, and an agent's words never touch it. Its agents speak to the broker
/// through their own adapters under their own identities, and what a node contributes is the two
/// things only it can — whether the machine is up, and the ability to start a process on it.
/// </para>
/// <para>
/// <b>The connection is the machine being up.</b> Same argument as <c>Attach</c>, one level out.
/// The stream opening marks the node connected and the stream ending marks it gone, so a machine
/// that was switched off, lost its network, or had its supervisor killed all arrive as the same
/// event — and an agent registered there stops being startable at the moment there is genuinely
/// nothing left to start it.
/// </para>
/// <para>
/// <b>One node per machine, and a second is refused.</b> Two supervisors on one box would both
/// receive the same start command and race to launch the same agent, and the loser's process
/// would attach as a second session for an agent that only needed one. That is a
/// misconfiguration a person has to fix, so it is reported rather than tolerated — unlike an
/// agent, which legitimately has several sessions and counts them.
/// </para>
/// </remarks>
public sealed class NodesService : Wire.Nodes.NodesBase
{
    private readonly BrokerRuntime _runtime;

    /// <summary>Creates the service over a runtime.</summary>
    /// <param name="runtime">The broker process's state.</param>
    /// <exception cref="ArgumentNullException"><paramref name="runtime"/> is null.</exception>
    public NodesService(BrokerRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        _runtime = runtime;
    }

    /// <inheritdoc/>
    public override async Task<Wire.Empty> ReportLaunch(Wire.LaunchReport request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        // Ignored rather than refused when it does not check out, as a turn report is: a node never stops a launch over a
        // report, so a refusal would tell it nothing it could act on (SPEC.md §11.7).
        if (AgentName.TryCreate(request.Agent, out var agent))
        {
            var machine = Machine(request.Machine);

            // **Filed under the name the repository is registered as now** (lens 1 run 105): an agent renamed since its
            // node launched it is still known to the node by the old name, and a token filed there after a broker
            // restart left the renamed process open outside Parley.
            //
            // **And never under a name another checkout holds** (lens 2 run 111): one claiming another's name in this
            // project, by an edited or copied launch configuration, would otherwise leave the agent the name belongs to open
            // outside Parley.
            var named = AgentIdentity.TryRead(request.Identity, out var identity)
                ? await _runtime.NameOfAsync(identity, machine, agent, request.Workspace, context.CancellationToken)
                    .ConfigureAwait(false)
                : agent;

            if (named is { } filed)
            {
                _ = _runtime.LaunchReported(machine, filed, request.Token, request.Sequence, request.FreshStart);
            }
        }

        return new Wire.Empty();
    }

    /// <inheritdoc/>
    /// <remarks>Ignored rather than refused when it does not check out, as every report of a node's is.</remarks>
    public override async Task<Wire.Empty> ReportPlaces(Wire.PlacesReport request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var machine = Machine(request.Machine);
        var places = new List<AgentPlace>();

        foreach (var place in request.Places)
        {
            if (!AgentName.TryCreate(place.Agent, out var agent))
            {
                continue;
            }

            // Under the name held here, as a setup is: one renamed on its machine is renamed here when it next attaches.
            // And never under a name another checkout holds: its folder would end that one's move with nothing moved.
            var named = AgentIdentity.TryRead(place.Identity, out var checkout)
                ? await _runtime.NameOfCheckoutAsync(checkout, machine, agent, place.Folder, request.AnyCase, context.CancellationToken).ConfigureAwait(false)
                : agent;

            if (named is { } held)
            {
                places.Add(new AgentPlace(held, place.Folder, place.Running, place.Found));
            }
        }

        _ = await _runtime.PlacesReportedAsync(machine, request.Sequence, request.Answers, places, request.AnyCase).ConfigureAwait(false);

        return new Wire.Empty();
    }

    /// <inheritdoc/>
    public override Task<Wire.Empty> AnswerRoom(Wire.RoomAnswer request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);

        _runtime.RoomAnswered(request.Token, new(Waits(request.Answer?.Wait), request.Answer?.Woken ?? false));

        return Task.FromResult(new Wire.Empty());
    }

    /// <inheritdoc/>
    public override Task<Wire.Empty> AnswerMemory(Wire.MemoryAnswer request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);

        _runtime.MemoryAnswered(request);

        return Task.FromResult(new Wire.Empty());
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <b>Ignored rather than refused when it does not check out</b> (SPEC.md §11.6): an agent on another machine, a node
    /// not joined, an agent this broker does not know, a time that does not parse. A node never fails a turn over a
    /// report, so a refusal would tell it nothing it could act on — and nothing is stored either way.
    /// </remarks>
    public override async Task<Wire.Empty> ReportTurn(Wire.TurnReport request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        if (!AgentName.TryCreate(request.Agent, out var agent))
        {
            return new Wire.Empty();
        }

        var machine = Machine(request.Machine);

        switch (request.PhaseCase)
        {
            case Wire.TurnReport.PhaseOneofCase.Started
                when Timestamp(request.Started.StartedUtc) is { } started:
                _ = await _runtime.TurnStartedAsync(machine, agent, started, context.CancellationToken)
                    .ConfigureAwait(false);
                break;

            case Wire.TurnReport.PhaseOneofCase.Ended
                when Timestamp(request.Ended.StartedUtc) is { } began
                    && request.Ended.ElapsedMs >= 0:
                var ended = request.Ended;

                _ = await _runtime.TurnEndedAsync(
                    machine,
                    agent,
                    new EndedTurn(
                        began,
                        TimeSpan.FromMilliseconds(Math.Min(ended.ElapsedMs, MostMs)),
                        ended.Clean,
                        ended.TimedOut,
                        ended.ProcessDied,
                        Math.Max(0, ended.PermissionDenials),
                        double.IsFinite(ended.CostUsd) ? Math.Max(0, ended.CostUsd) : 0,
                        Math.Max(0, ended.ModelTurns)),
                    context.CancellationToken).ConfigureAwait(false);
                break;

            case Wire.TurnReport.PhaseOneofCase.Background:
                _ = await _runtime.BackgroundReportedAsync(
                    machine,
                    agent,
                    request.Background.Tasks,
                    request.Background.Running.Select(task => new BackgroundTask(task.Id, Conversions.In(task.Kind), task.Label)),
                    request.Background.Sequence,
                    request.Background.TurnOver,
                    context.CancellationToken).ConfigureAwait(false);
                break;

            // A reason this broker does not know is not taken as the runner working: it is ignored, like any report that
            // does not check out.
            case Wire.TurnReport.PhaseOneofCase.Runner
                when request.Runner.RunnerProblem is not { } said || Conversions.In(said.Kind) is not null:
                var problem = request.Runner.RunnerProblem;

                _ = await _runtime.RunnerReportedAsync(
                    machine,
                    agent,
                    problem is null
                        ? null
                        : RunnerProblem.Create(
                            Conversions.In(problem.Kind)!.Value,
                            problem.Message,
                            Timestamp(problem.ResetsUtc),
                            _runtime.Clock.GetUtcNow()),
                    request.Runner.Sequence,
                    context.CancellationToken).ConfigureAwait(false);
                break;

            // One with no time is not a wait: it is ignored, like any report that does not check out.
            case Wire.TurnReport.PhaseOneofCase.Memory
                when request.Memory.Wait is not { } waits || Timestamp(waits.SinceUtc) is not null:
                _ = await _runtime.MemoryReportedAsync(
                    machine,
                    agent,
                    Waits(request.Memory.Wait),
                    request.Memory.Sequence,
                    context.CancellationToken).ConfigureAwait(false);
                break;

            // As for a runner: a reason this broker does not know is not taken as the setup being right.
            case Wire.TurnReport.PhaseOneofCase.Setup
                when request.Setup.SetupProblem is not { } wrong || Conversions.In(wrong.Kind) is not null:
                var setup = request.Setup.SetupProblem;

                // Under the name held here, as a launch is: one renamed on its machine is renamed here when it next attaches,
                // and an agent whose setup is wrong does not attach. A setup does not say whether its machine tells case apart, so the
                // folder is compared as the stricter of the two would.
                var named = AgentIdentity.TryRead(request.Setup.Identity, out var checkout)
                    ? await _runtime.NameOfCheckoutAsync(checkout, machine, agent, request.Setup.Folder, anyCase: false, context.CancellationToken)
                        .ConfigureAwait(false)
                    : agent;

                if (named is not { } held)
                {
                    break;
                }

                _ = await _runtime.SetupReportedAsync(
                    machine,
                    held,
                    setup is null ? null : SetupProblem.Create(Conversions.In(setup.Kind)!.Value, setup.Path, setup.Detail, calledThere: setup.CalledThere),
                    request.Setup.Starting,
                    request.Setup.Sequence,
                    context.CancellationToken).ConfigureAwait(false);

                if (request.Setup.Kept)
                {
                    await _runtime.StartKeptAsync(machine, held).ConfigureAwait(false);
                }

                break;
        }

        return new Wire.Empty();
    }

    /// <summary>The longest length read off a report: ten years.</summary>
    /// <remarks>
    /// Only so that every number a node can send is a length of time: what is believed is the runtime's to say
    /// (<see cref="BrokerRuntime.TurnEndedAsync"/>). A length that put a turn's end past the calendar once made every later registry and flags
    /// read throw, so one report broke both for the whole broker.
    /// </remarks>
    private const long MostMs = 10L * 365 * 24 * 60 * 60 * 1000;

    /// <summary>Reads a wait for memory: null when there is none, or none with a time.</summary>
    private static MemoryWait? Waits(Wire.MemoryWait? said) => said is not null && Timestamp(said.SinceUtc) is { } since
        ? new MemoryWait(since, Math.Max(0, said.FreeBytes), Math.Max(0, said.NeedsBytes), said.Opened)
        : null;

    /// <summary>Reads a time from the wire, or null when it is not one.</summary>
    /// <param name="value">RFC 3339, in UTC.</param>
    /// <returns>The instant.</returns>
    private static DateTimeOffset? Timestamp(string value) =>
        DateTimeOffset.TryParse(
            value,
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;

    /// <inheritdoc/>
    public override async Task Join(
        Wire.JoinRequest request,
        IServerStreamWriter<Wire.NodeCommand> responseStream,
        ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(responseStream);
        ArgumentNullException.ThrowIfNull(context);

        // Held as an adapter is (SPEC.md §4.0): machines are not one build, and a node half-understanding a broker starts
        // agents that are then refused.
        if (!string.Equals(request.ProtocolVersion, ProtocolVersion.Current, StringComparison.Ordinal))
        {
            throw new RpcException(new Status(
                StatusCode.FailedPrecondition,
                $"This broker speaks Parley protocol {ProtocolVersion.Current} and that node speaks " +
                $"{(request.ProtocolVersion is { Length: > 0 } said && PrintableLine.IsReportable("protocol", said, out _) ? said : "an older version that did not say")}. " +
                "Install on both machines from the same build."));
        }

        var machine = Machine(request.Machine);

        var facts = request.Facts ?? new Wire.NodeFacts();

        var record = new NodeRecord(
            machine,
            Blank(facts.Os),
            Blank(facts.OsVersion),
            Blank(facts.IpAddress),
            Blank(facts.Domain),
            Connected: true,
            _runtime.Clock.GetUtcNow());

        JoinedNode joined;

        try
        {
            joined = await _runtime.JoinNodeAsync(
                record,
                request.StartableRoles,
                context.CancellationToken,
                request.ReportsTurns,
                request.StartableIdentities).ConfigureAwait(false);
        }
        catch (InvalidOperationException exception)
        {
            throw new RpcException(
                new Status(StatusCode.AlreadyExists, exception.Message, exception));
        }

        await using (joined.ConfigureAwait(false))
        {
            var here = await _runtime.UseConnectionAsync(
                (connection, _, ct) => new NodeRepository(connection).AgentsOnAsync(machine, ct),
                context.CancellationToken).ConfigureAwait(false);

            var acknowledgement = new Wire.Joined { Machine = machine };
            acknowledgement.Agents.AddRange(here.Select(a => a.Value));

            var known = await _runtime.UseConnectionAsync(
                (connection, _, ct) => new AgentRepository(connection).GetAllAsync(ct),
                context.CancellationToken).ConfigureAwait(false);

            foreach (var agent in known.Where(a => a.Identity.Known && here.Contains(a.Name)))
            {
                acknowledgement.Identities[agent.Name.Value] = agent.Identity.ToString();
            }

            acknowledgement.Stopped = _runtime.StoppedOn(machine);

            await responseStream.WriteAsync(
                new Wire.NodeCommand { Joined = acknowledgement }, context.CancellationToken)
                .ConfigureAwait(false);

            try
            {
                await foreach (var command in joined.Commands
                    .ReadAllAsync(context.CancellationToken).ConfigureAwait(false))
                {
                    await responseStream.WriteAsync(command, context.CancellationToken)
                        .ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // The node went away, which is the ordinary end of a machine's participation.
            }
        }
    }

    /// <inheritdoc/>
    public override async Task<Wire.DescribeNodeReply> Describe(
        Wire.DescribeNodeRequest request,
        ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var machine = Machine(request.Machine);

        var (node, agents) = await _runtime.UseConnectionAsync(
            async (connection, _, ct) =>
            {
                var nodes = new NodeRepository(connection);

                return (
                    await nodes.GetAsync(machine, ct).ConfigureAwait(false),
                    await nodes.AgentsOnAsync(machine, ct).ConfigureAwait(false));
            },
            context.CancellationToken).ConfigureAwait(false);

        if (node is null)
        {
            throw new RpcException(new Status(
                StatusCode.NotFound,
                $"No machine called '{machine}' has ever been heard from. A machine appears here " +
                "when a node joins from it, or when an agent registers a name ending in it."));
        }

        var reply = new Wire.DescribeNodeReply
        {
            Machine = node.Machine,
            Connected = node.Connected,
            Facts = new Wire.NodeFacts
            {
                Os = node.Os ?? string.Empty,
                OsVersion = node.OsVersion ?? string.Empty,
                IpAddress = node.Address ?? string.Empty,
                Domain = node.Domain ?? string.Empty
            }
        };

        foreach (var agent in agents)
        {
            reply.Agents.Add(agent.Value);
        }

        return reply;
    }

    /// <summary>Reads a machine name, refusing anything that is not one.</summary>
    /// <param name="value">The name as it arrived.</param>
    /// <returns>The name.</returns>
    /// <remarks>
    /// Checked against the same grammar the machine half of an agent name uses, because they are
    /// the same thing: an agent on this machine is named <c>role@machine</c>, and a node whose
    /// name would not fit there could join and then be unable to host anybody.
    /// </remarks>
    private static string Machine(string value) =>
        AgentName.TryJoin("probe", value, out _)
            ? value
            : throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                $"'{value}' is not a machine name. It must be lower case, start with a letter " +
                "or digit, and contain only letters, digits, dots and hyphens (SPEC.md §4.1.1)."));

    /// <summary>Reads an optional string, treating the empty one as absent.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The value, or <see langword="null"/>.</returns>
    private static string? Blank(string value) =>
        string.IsNullOrEmpty(value) ? null : value;
}

/// <summary>
/// One machine's open <c>Join</c> stream, which is the whole of what a node being up means.
/// </summary>
/// <remarks>
/// <b>The command queue is unbounded, unlike an agent's notice queue.</b> A notice is a count
/// that supersedes its predecessor, so keeping only the newest loses nothing. A start command
/// names a particular agent, so dropping one means an agent that a Request is waiting on is
/// never launched — and nothing would say why, because the Request sits there looking ordinary,
/// flagged only as not collected. The queue is instead bounded by the registry: a node can only
/// ever be told to start an agent registered to it.
/// </remarks>
public sealed class JoinedNode : IAsyncDisposable
{
    private readonly BrokerRuntime _runtime;
    private readonly Channel<Wire.NodeCommand> _commands =
        Channel.CreateUnbounded<Wire.NodeCommand>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

    private readonly Lock _stoppedTold = new();

    private int _closed;

    internal JoinedNode(
        BrokerRuntime runtime,
        string machine,
        IReadOnlySet<string> startable,
        bool reportsTurns = false,
        IReadOnlySet<string>? startableIdentities = null)
    {
        _runtime = runtime;
        Machine = machine;
        Joined = runtime.Clock.GetTimestamp();
        Startable = startable;
        ReportsTurns = reportsTurns;
        StartableIdentities = startableIdentities ?? new HashSet<string>(StringComparer.Ordinal);
    }

    /// <summary>Whether this node said it reports the turns it gives (SPEC.md §11.6).</summary>
    /// <remarks>
    /// An agent on a node that did not say so is unknown rather than stopped: an older node reports nothing, and nothing
    /// must not read as stopped.
    /// </remarks>
    public bool ReportsTurns { get; }

    /// <summary>Gets when it joined, as a timestamp of the broker's clock.</summary>
    internal long Joined { get; }

    /// <summary>Gets the machine this stream belongs to.</summary>
    public string Machine { get; }

    /// <summary>Gets the roles this node said it can launch.</summary>
    /// <remarks>
    /// The node's own configuration, reported rather than stored. SPEC.md §4 keeps how to start
    /// a repository on the machine it lives on and never in the broker, so this is the broker
    /// knowing <em>whether</em> to send a command and never what the command would run.
    /// </remarks>
    public IReadOnlySet<string> Startable { get; }

    /// <summary>Gets the identifiers of the checkouts this node said it can launch for the project.</summary>
    /// <remarks>
    /// What lets a node be asked for an agent by what it is rather than by what it is called (SPEC.md §4.1.1), so an
    /// agent whose repository has been renamed is still startable under the name the broker holds until it attaches.
    /// </remarks>
    public IReadOnlySet<string> StartableIdentities { get; }

    /// <summary>Whether this node can launch an agent, by the role it announced or by the identity behind it.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="identity">Its identity, or the default when the broker knows none.</param>
    /// <returns><see langword="true"/> when the node named either.</returns>
    internal bool Can(AgentName agent, AgentIdentity identity) =>
        Startable.Contains(agent.Role) || (identity.Known && StartableIdentities.Contains(identity.ToString()));

    /// <summary>Gets the commands waiting to go down the stream.</summary>
    internal ChannelReader<Wire.NodeCommand> Commands => _commands.Reader;

    /// <summary>Asks the node to start an agent, if it said it could.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="identity">Its identity when the broker knows one, so the node can find the checkout by it.</param>
    /// <param name="because">Why, for the operator's benefit.</param>
    /// <param name="person">Whether a person asked, which puts it first where work waits for memory.</param>
    /// <returns><see langword="true"/> if the command was queued.</returns>
    internal bool RequestStart(AgentName agent, AgentIdentity identity, string because, bool person = false)
    {
        if (!Can(agent, identity))
        {
            return false;
        }

        return _commands.Writer.TryWrite(new Wire.NodeCommand
        {
            Start = new Wire.StartAgent { Agent = agent.Value, Because = because, Identity = IdentityText(identity), Person = person }
        });
    }

    /// <summary>Asks the node where its agents are and which run, once it has done every command sent before this.</summary>
    /// <param name="token">What its answer gives back.</param>
    /// <returns><see langword="true"/> if the command was queued.</returns>
    internal bool AskPlaces(string token) =>
        _commands.Writer.TryWrite(new Wire.NodeCommand { Places = new Wire.TellPlaces { Token = token } });

    /// <summary>Asks the node to give an agent it already holds a turn.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="identity">Its identity when the broker knows one, so the node can find the checkout by it.</param>
    /// <param name="because">Why, for the operator's benefit.</param>
    /// <param name="person">Whether a person asked, which puts it first where work waits for memory.</param>
    /// <returns><see langword="true"/> if the command was queued.</returns>
    /// <remarks>
    /// Sent when an agent is attached, which is exactly when a start is not asked for. The node
    /// gives the turn only if the session is one of its own residents, because an agent attached
    /// through somebody's editor window is not something this machine can drive.
    /// </remarks>
    internal bool RequestTurn(AgentName agent, AgentIdentity identity, string because, bool person = false)
    {
        if (!Can(agent, identity))
        {
            return false;
        }

        return _commands.Writer.TryWrite(new Wire.NodeCommand
        {
            Turn = new Wire.GiveTurn { Agent = agent.Value, Because = because, Identity = IdentityText(identity), Person = person }
        });
    }

    /// <summary>Tells the node to take back what waits for memory for an agent.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="startOnly">Whether a command it waits to run stays.</param>
    internal void ForgetWaiting(AgentName agent, bool startOnly) =>
        _ = _commands.Writer.TryWrite(new Wire.NodeCommand { ForgetWaiting = new Wire.ForgetWaiting { Agent = agent.Value, StartOnly = startOnly } });

    /// <summary>Tells the node to take back the command that a session somebody opened waited to run, and nothing else of the agent.</summary>
    /// <param name="agent">The agent.</param>
    internal void ForgetOpened(AgentName agent) =>
        _ = _commands.Writer.TryWrite(new Wire.NodeCommand { ForgetWaiting = new Wire.ForgetWaiting { Agent = agent.Value, OpenedOnly = true } });

    /// <summary>Asks the node whether an agent may start a heavy command.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="identity">Its identity when the broker knows one.</param>
    /// <param name="token">What its answer gives back.</param>
    /// <param name="launchToken">The launch token of the session that asks, or empty.</param>
    /// <param name="subAgent">Whether a sub-agent of that session asks.</param>
    /// <param name="kind">The kind of command, or empty.</param>
    /// <returns><see langword="true"/> if the command was queued.</returns>
    internal bool AskRoom(AgentName agent, AgentIdentity identity, string token, string launchToken, bool subAgent, string kind) =>
        _commands.Writer.TryWrite(new Wire.NodeCommand
        {
            AskRoom = new Wire.AskRoom { Token = token, Agent = agent.Value, Identity = IdentityText(identity), LaunchToken = launchToken, SubAgent = subAgent, Kind = kind },
        });

    /// <summary>Asks the node how its machine's memory stands.</summary>
    /// <param name="token">What its answer gives back.</param>
    /// <param name="over">How far back its readings go.</param>
    /// <returns><see langword="true"/> if the command was queued.</returns>
    internal bool TellMemory(string token, TimeSpan over) =>
        _commands.Writer.TryWrite(new Wire.NodeCommand { TellMemory = new Wire.TellMemory { Token = token, Minutes = (int)over.TotalMinutes } });

    /// <summary>Has the node forget what it learnt of a kind of command.</summary>
    /// <param name="token">What its answer gives back.</param>
    /// <param name="kind">The kind.</param>
    /// <param name="repository">The repository it was learnt in.</param>
    /// <returns><see langword="true"/> if the command was queued.</returns>
    internal bool ForgetMemory(string token, string kind, string repository) =>
        _commands.Writer.TryWrite(new Wire.NodeCommand { ForgetMemory = new Wire.ForgetMemory { Token = token, Kind = kind, Repository = repository } });

    /// <summary>Tells the node to do now what waits for memory for an agent, because the person asked for it anyway.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns><see langword="true"/> if the command was queued.</returns>
    internal bool LetThrough(AgentName agent) =>
        _commands.Writer.TryWrite(new Wire.NodeCommand { LetThrough = new Wire.LetThrough { Agent = agent.Value } });

    /// <summary>Asks the node to stop an agent it started, or restart it, once its turn is over (SPEC.md §11.1).</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="identity">Its identity when the broker knows one, so the node can find the checkout by it.</param>
    /// <param name="restart">Whether to start it again once it has stopped.</param>
    /// <param name="because">Why, for the operator's benefit.</param>
    /// <param name="now">Whether to end it without waiting for its turn.</param>
    /// <returns><see langword="true"/> if the command was queued.</returns>
    /// <remarks>
    /// <b>The node decides when, because only the node knows whether a turn is in progress.</b> The broker has no turn
    /// state and must not grow one; the node waits for the turn to end, however long it runs, unless it is told not to. Only for a role the node said it can launch: a node cannot stop what it did not start.
    /// </remarks>
    internal bool RequestStop(AgentName agent, AgentIdentity identity, bool restart, string because, bool now)
    {
        if (!Can(agent, identity))
        {
            return false;
        }

        return _commands.Writer.TryWrite(new Wire.NodeCommand
        {
            Stop = new Wire.StopAgent
            {
                Agent = agent.Value, Because = because, Identity = IdentityText(identity), Restart = restart, Now = now,
            }
        });
    }

    /// <summary>Tells the node to let an agent go on that it was to end once its turn is over (SPEC.md §14).</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="identity">Its identity when the broker knows one, so the node can find the checkout by it.</param>
    internal void CarryOn(AgentName agent, AgentIdentity identity) =>
        _ = _commands.Writer.TryWrite(new Wire.NodeCommand { CarryOn = new Wire.CarryOn { Agent = agent.Value, Identity = IdentityText(identity) } });

    /// <summary>Tells the node whom the person has stopped in this project (SPEC.md §11.1).</summary>
    /// <param name="stopped">Reads the whole list, which replaces what the node had.</param>
    /// <remarks>Read and queued as one step: of two changes at once, the list sent last must be the one that has both.</remarks>
    internal void TellStopped(Func<Wire.StoppedAgents> stopped)
    {
        lock (_stoppedTold)
        {
            _ = _commands.Writer.TryWrite(new Wire.NodeCommand { Stopped = stopped() });
        }
    }

    /// <summary>Tells the node to end a process a node that is gone left running (SPEC.md §11.1).</summary>
    /// <param name="agent">The agent it belongs to.</param>
    /// <param name="processId">What the agent's adapter said hosts it.</param>
    /// <param name="because">Why, for the node's log.</param>
    /// <returns>Whether the command was queued.</returns>
    /// <remarks>
    /// Not through <c>Can</c>: this node did not start the process and cannot start the agent from it, which is why it is
    /// being ended. Only for a machine this node is joined for.
    /// </remarks>
    internal bool RequestKill(AgentName agent, long processId, string because) =>
        _commands.Writer.TryWrite(new Wire.NodeCommand
        {
            Kill = new Wire.KillProcess { Agent = agent.Value, ProcessId = processId, Because = because },
        });

    private static string IdentityText(AgentIdentity identity) => identity.Known ? identity.ToString() : string.Empty;

    /// <summary>Ends the stream without touching the registry.</summary>
    internal void Close() => _ = _commands.Writer.TryComplete();

    /// <summary>Ends the stream and records that the machine has gone.</summary>
    /// <returns>A task that completes when the registry has been told.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1)
        {
            return;
        }

        Close();

        await _runtime.ReleaseNodeAsync(this, CancellationToken.None).ConfigureAwait(false);
    }
}
