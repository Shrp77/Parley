using System.Globalization;
using Parley.Core;
using Wire = Parley.Transport;

namespace Parley.Client;

/// <summary>
/// Broker V1 over gRPC: one project's broker, as <see cref="IParleyBrokerClient"/> describes it.
/// </summary>
/// <remarks>
/// <para>
/// A surface holds one of these per project and no other route to a broker. What it may do is what the
/// interface says, which is what makes SPEC.md §10.2 a contract rather than a description.
/// </para>
/// <para>
/// Mapping the wire to the domain is done here rather than shared with the server. The server's
/// conversions run in the process that owns the store; this runs in a process that must never see one.
/// </para>
/// </remarks>
/// <param name="operators">The operator client for one project's broker.</param>
public sealed class BrokerClient(Wire.Operators.OperatorsClient operators) : IParleyBrokerClient
{
    private readonly Wire.Operators.OperatorsClient _operators = operators
        ?? throw new ArgumentNullException(nameof(operators));

    /// <summary>Gets which run of the broker last answered <see cref="RegistryAsync"/> here, or empty before it has been asked.</summary>
    public string RegistryRun { get; private set; } = string.Empty;

    /// <inheritdoc/>
    public async Task<BrokerIdentity> ImplementsAsync(CancellationToken cancellationToken = default)
    {
        var said = await _operators.ImplementsAsync(new Wire.Empty(), cancellationToken: cancellationToken);

        return new BrokerIdentity(
            said.ProtocolVersion,
            said.BrokerVersion,
            [.. said.StoreProblems],
            [.. said.Hosted.Select(agent => new HostedAgent(Named(agent.Name), agent.Working, agent.BackgroundTasks))]);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<AgentRecord>> RegistryAsync(CancellationToken cancellationToken = default)
    {
        var reply = await _operators.DescribeRegistryAsync(new Wire.Empty(), cancellationToken: cancellationToken);

        RegistryRun = reply.BrokerRun;

        return [.. reply.Rows.Select(row => new AgentRecord(
            Named(row.Name),
            row.Adapter,
            Tier(row.Tier),
            string.IsNullOrEmpty(row.Workspace) ? null : row.Workspace,
            string.IsNullOrEmpty(row.SessionRef) ? null : row.SessionRef,
            null,
            row.Connected,
            Status(row.Status),
            string.IsNullOrEmpty(row.Owns) ? null : row.Owns,
            Presence(row.Presence),
            string.IsNullOrEmpty(row.OwnsAccepted) ? null : row.OwnsAccepted,
            AcceptedBy(row.OwnsSource),
            new TurnStanding(
                row.TurnsReported,
                Read(row.TurnRunningSinceUtc),
                Read(row.LastTurnEndedUtc),
                row.LastTurnClean,
                row.LastTurnPermissionDenials,
                Math.Clamp(row.BackgroundTasks, 0, MostBackgroundTasks),
                [.. row.RunningTasks.Select(Task)],
                Problem(row.RunnerProblem),
                Setup(row.SetupProblem),
                row.SetupRight,
                Memory(row.MemoryWait),
                [.. row.LinkedWork.Take(LinkedWork.MostUnread + LinkedWork.MostStopped).Select(Ended).OfType<LinkedWork>()]),
            row.OpenOutside,
            AgentIdentity.TryRead(row.Identity, out var identity) ? identity : default,
            row.Unsupervised,
            Read(row.HeldUtc),
            row.HeldFor switch
            {
                Wire.HoldReason.Person => HoldReason.Person,
                Wire.HoldReason.Restart => HoldReason.Restart,
                Wire.HoldReason.Move => HoldReason.Move,
                _ => null,
            },
            Move(row.Move))
        {
            NotStartedHere = row.NotStartedHere,
            MessagesWaiting = Math.Max(0, row.MessagesWaiting),
        })];
    }

    /// <summary>Reads a move off a registry row.</summary>
    /// <param name="move">The wire value.</param>
    /// <returns>The move, or null when none stands. A step this build does not know is read as waiting, never as safe.</returns>
    private static AgentMove? Move(Wire.AgentMove? move) => move is null || Read(move.StartedUtc) is not { } started ? null : new(
        started,
        SetupProblem.Create(SetupProblemKind.FolderMissing, move.From).Path,
        move.Step switch
        {
            Wire.MoveStep.OpenOutside => MoveStep.OpenOutside,
            Wire.MoveStep.LeftRunning => MoveStep.LeftRunning,
            Wire.MoveStep.NoNode => MoveStep.NoNode,
            Wire.MoveStep.Safe => MoveStep.Safe,
            _ => MoveStep.Stopping,
        },
        Read(move.StoppedUtc))
    {
        StaysStopped = move.StaysStopped,
    };

    /// <summary>Reads how an accepted line was arrived at, off a registry row.</summary>
    /// <param name="source">The wire value.</param>
    /// <returns>The source, or <see langword="null"/> when nobody has accepted a line.</returns>
    /// <remarks>
    /// Unset is an answer here rather than a fault, unlike on a call that records one: most agents have no accepted
    /// line, and a row with none is the ordinary case.
    /// </remarks>
    private static OwnershipSource? AcceptedBy(Wire.OwnershipSource source) => source switch
    {
        Wire.OwnershipSource.Proposed => OwnershipSource.Proposed,
        Wire.OwnershipSource.Edited => OwnershipSource.Edited,
        Wire.OwnershipSource.Composed => OwnershipSource.Composed,
        Wire.OwnershipSource.Automatic => OwnershipSource.Automatic,
        _ => null
    };

    /// <inheritdoc/>
    public async Task<ConversationPage> ConversationsAsync(
        AgentName? participant = null,
        DateTimeOffset? sinceUtc = null,
        DateTimeOffset? untilUtc = null,
        string? pageToken = null,
        bool includeArchived = false,
        bool omitAgentOnly = false,
        bool onlyWorkedOn = false,
        IReadOnlyCollection<AgentName>? workingElsewhere = null,
        CancellationToken cancellationToken = default)
    {
        var request = new Wire.ListConversationsRequest
        {
            Participant = participant?.Value ?? string.Empty,
            SinceUtc = Render(sinceUtc),
            UntilUtc = Render(untilUtc),
            PageToken = pageToken ?? string.Empty,
            IncludeArchived = includeArchived,
            OmitAgentOnly = omitAgentOnly,
            OnlyWorkedOn = onlyWorkedOn,
            WorkingElsewhere = { (workingElsewhere ?? []).Select(agent => agent.Value) }
        };

        var reply = await _operators.ListConversationsAsync(request, cancellationToken: cancellationToken);

        var conversations = reply.Conversations.Select(row => new ConversationSummary(
            row.ConversationId,
            [.. row.Participants.Select(Named)],
            row.Messages,
            Read(row.FirstActivityUtc) ?? DateTimeOffset.MinValue,
            Read(row.LastActivityUtc) ?? DateTimeOffset.MinValue,
            row.HasOpenExchange,
            row.Archived,
            ItemOf(row.Item),
            string.IsNullOrEmpty(row.Parent) ? null : row.Parent,
            row.Closed,
            Read(row.LastClosedUtc),
            [.. row.Working.Select(Named)],
            row.WaitsOnPerson));

        return new ConversationPage(
            [.. conversations],
            string.IsNullOrEmpty(reply.NextPageToken) ? null : reply.NextPageToken,
            new ConversationsOmitted(reply.ArchivedOmitted, reply.AgentOnlyOmitted, reply.OpenOmitted));
    }

    /// <inheritdoc/>
    public async Task<ArchiveOutcome> ArchiveAsync(ArchiveChoice choice, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(choice);

        var reply = await _operators.ArchiveAsync(
            new Wire.ArchiveRequest
            {
                ConversationIds = { choice.Ids },
                AllClosed = choice.AllClosed,
                WorkingElsewhere = { (choice.WorkingElsewhere ?? []).Select(agent => agent.Value) },
            },
            cancellationToken: cancellationToken);

        return new ArchiveOutcome(
            reply.Archived,
            reply.AgentOnly,
            reply.Unchanged,
            [.. reply.Left.Select(left => new ConversationLeft(left.ConversationId, [.. left.Agents.Select(Named)]))]);
    }

    /// <inheritdoc/>
    public async Task<bool> UnarchiveAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.UnarchiveAsync(
            new Wire.ConversationRequest { ConversationId = conversationId }, cancellationToken: cancellationToken);

        return reply.Changed;
    }

    /// <inheritdoc/>
    public async Task<DestroyOutcome> DestroyAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.DestroyAsync(
            new Wire.ConversationRequest { ConversationId = conversationId }, cancellationToken: cancellationToken);

        return new DestroyOutcome(
            reply.Verdict == Wire.DestroyVerdict.Gone ? DestroyVerdict.Gone : DestroyVerdict.NoSuchConversation,
            [.. reply.Destroyed.Select(d => new PurgeToll(d.Table, d.Rows))]);
    }

    /// <inheritdoc/>
    public Task<StartAnswer> StartAsync(AgentName agent, string because, CancellationToken cancellationToken = default) =>
        StartAsync(agent, because, string.Empty, cancellationToken);

    /// <summary>Starts an agent, only if the broker is still the run whose registry said it was not running.</summary>
    /// <param name="agent">Whom.</param>
    /// <param name="because">Why, for whoever reads the node's log.</param>
    /// <param name="readFrom">The <see cref="RegistryRun"/> acted on, or empty to ask whichever run answers.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether a node was asked, or why its setup stopped it.</returns>
    /// <remarks>
    /// A call can wait out a broker's restart and reach the next one, where an agent that outlived the last has not attached yet
    /// and would be started a second time (SPEC.md §11.7).
    /// </remarks>
    public async Task<StartAnswer> StartAsync(
        AgentName agent, string because, string readFrom, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.StartAsync(
            new Wire.StartRequest { Agent = agent.Value, Because = because ?? string.Empty, BrokerRun = readFrom ?? string.Empty },
            cancellationToken: cancellationToken);

        return new StartAnswer(reply.Changed, Setup(reply.SetupProblem), Memory(reply.MemoryWait), reply.NoLongerStopped);
    }

    /// <summary>Lets an agent's start or turn go on now, though its machine is short of memory.</summary>
    /// <param name="agent">Whom.</param>
    /// <param name="because">Why, for whoever reads the node's log.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether anything waited; false also when it went on by itself meanwhile.</returns>
    public async Task<bool> StartAnywayAsync(AgentName agent, string because, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.StartAsync(
            new Wire.StartRequest { Agent = agent.Value, Because = because ?? string.Empty, Anyway = true },
            cancellationToken: cancellationToken);

        return reply.Changed;
    }

    /// <summary>Has a machine forget what it learnt of a kind of command, as a person asked (SPEC.md §11.6).</summary>
    /// <param name="machine">The machine.</param>
    /// <param name="kind">The kind, and the repository it was learnt in.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether it was known, or null when no node is joined from there or it did not answer in time.</returns>
    public async Task<bool?> ForgetMemoryAsync(string machine, MemoryKind kind, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(kind);

        var reply = await _operators.ForgetMemoryAsync(
            new Wire.ForgetMemoryRequest { Machine = machine, Kind = kind.Kind, Repository = kind.Repository }, cancellationToken: cancellationToken);

        return reply.Answered ? reply.Forgot : null;
    }

    /// <summary>How a machine's memory stands, asked of its node now (SPEC.md §11.6).</summary>
    /// <param name="machine">The machine.</param>
    /// <param name="over">How far back its readings go, up to a day.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>What its node said, or null when none is joined from there, it did not answer in time, or what it said has no time.</returns>
    public async Task<MemoryReport?> DescribeMemoryAsync(string machine, TimeSpan over, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.DescribeMemoryAsync(
            new Wire.DescribeMemoryRequest { Machine = machine, Minutes = (int)over.TotalMinutes }, cancellationToken: cancellationToken);

        if (reply.Report is not { } said || Read(said.AtUtc) is not { } at)
        {
            return null;
        }

        return new MemoryReport(
            at,
            said.Count switch
            {
                Wire.MemoryCount.Promised => MemoryCount.Promised,
                Wire.MemoryCount.AvailableAndSwap => MemoryCount.AvailableAndSwap,
                _ => MemoryCount.NotRead,
            },
            said.LimitBytes,
            said.LeftBytes,
            said.SetAsideBytes,
            said.RamBytes,
            said.AvailableBytes,
            said.HoldBelowBytes,
            said.ReleaseAtBytes,
            said.GuessBytes,
            said.RunsNeeded)
        {
            Waiting =
            [
                .. said.Waiting.Where(one => Read(one.SinceUtc) is not null).Select(one => new MemoryWaiter(
                    one.Agent, Read(one.SinceUtc)!.Value, one.NeedsBytes, one.Kind, one.ExpectsBytes, one.Learnt, one.Command)),
            ],
            Holders = [.. said.Holders.Select(one => new MemoryHolder(one.Program, one.Processes, one.Bytes, one.OfAnAgent))],
            Points =
            [
                .. said.Points.Where(one => Read(one.AtUtc) is not null)
                    .Select(one => new MemoryPoint(Read(one.AtUtc)!.Value, one.LeftBytes, one.AvailableBytes, one.Held)),
            ],
            Kinds = [.. said.Kinds.Select(one => new MemoryKind(one.Kind, one.Repository, one.SetsAsideBytes, one.Runs, one.Known))],
        };
    }

    /// <summary>Reads a wait for memory.</summary>
    /// <param name="wait">The wire value.</param>
    /// <returns>The wait, or null when there is none, or none with a time.</returns>
    private static MemoryWait? Memory(Wire.MemoryWait? wait) =>
        wait is not null && Read(wait.SinceUtc) is { } since ? new MemoryWait(since, wait.FreeBytes, wait.NeedsBytes, wait.Opened) : null;

    /// <inheritdoc/>
    public async Task<StopResult> StopAsync(
        AgentName agent, string because, bool now = false, CancellationToken cancellationToken = default) =>
        Stopped(await _operators.StopAsync(
            new Wire.StopRequest { Agent = agent.Value, Because = because ?? string.Empty, Now = now },
            cancellationToken: cancellationToken));

    private static StopResult Stopped(Wire.StopReply reply) => new(reply.Changed, reply.Process switch
    {
        "stopping" => StopProcess.Stopping,
        "open_outside" => StopProcess.OpenOutside,
        "left_running" => StopProcess.LeftRunning,
        "no_node" => StopProcess.NoNode,
        _ => StopProcess.NotRunning
    });

    /// <inheritdoc/>
    public async Task<StartAnswer> RestartAsync(
        AgentName agent, string because, bool now = false, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.RestartAsync(
            new Wire.StopRequest { Agent = agent.Value, Because = because ?? string.Empty, Now = now },
            cancellationToken: cancellationToken);

        return new StartAnswer(reply.Changed, Setup(reply.SetupProblem));
    }

    /// <inheritdoc/>
    public async Task<bool> CarryOnAsync(AgentName agent, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.CarryOnAsync(
            new Wire.AgentRequest { Agent = agent.Value }, cancellationToken: cancellationToken);

        return reply.Changed;
    }

    /// <summary>Ends a person's stop here and starts nothing for it: the surface starts the agent in another of its projects next.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether it was stopped. Work or mail that waits here is asked for, as when any hold ends.</returns>
    public async Task<bool> EndStopAsync(AgentName agent, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.StartAsync(
            new Wire.StartRequest { Agent = agent.Value, EndStopOnly = true }, cancellationToken: cancellationToken);

        return reply.NoLongerStopped;
    }

    /// <inheritdoc/>
    public async Task<StopResult> HoldAsync(AgentName agent, CancellationToken cancellationToken = default) =>
        Stopped(await _operators.HoldAsync(new Wire.AgentRequest { Agent = agent.Value }, cancellationToken: cancellationToken));

    /// <inheritdoc/>
    public async Task<bool> ReleaseAsync(AgentName agent, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.ReleaseAsync(
            new Wire.AgentRequest { Agent = agent.Value }, cancellationToken: cancellationToken);

        return reply.Changed;
    }

    /// <inheritdoc/>
    public async Task<bool> StartMoveAsync(AgentName agent, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.StartMoveAsync(
            new Wire.AgentRequest { Agent = agent.Value }, cancellationToken: cancellationToken);

        return reply.Changed;
    }

    /// <inheritdoc/>
    public async Task<bool> CancelMoveAsync(AgentName agent, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.CancelMoveAsync(
            new Wire.AgentRequest { Agent = agent.Value }, cancellationToken: cancellationToken);

        return reply.Changed;
    }

    /// <inheritdoc/>
    public async Task<bool> KillAsync(AgentName agent, string because, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.KillAsync(
            new Wire.StopRequest { Agent = agent.Value, Because = because ?? string.Empty },
            cancellationToken: cancellationToken);

        return reply.Changed;
    }

    /// <inheritdoc/>
    public async Task<ConversationExport> ExportAsync(
        string conversationId, CancellationToken cancellationToken = default, bool latestOnly = false)
    {
        var reply = await _operators.ExportAsync(
            new Wire.ExportRequest { ConversationId = conversationId, LatestOnly = latestOnly }, cancellationToken: cancellationToken);

        var destroyed = reply.Destroyed is { } gone
            ? new DestroyedConversation(
                gone.ConversationId,
                Read(gone.DestroyedUtc) ?? DateTimeOffset.MinValue,
                gone.Messages,
                [.. gone.Participants.Select(Named)])
            : null;

        var messages = reply.Messages.Select(m => new Message(
            m.Id,
            m.ExchangeId,
            Type(m.Type),
            Named(m.From),
            Named(m.To),
            m.ResponderModel,
            m.PayloadJson,
            m.ConversationId,
            Read(m.CreatedUtc) ?? DateTimeOffset.MinValue,
            Read(m.DeliveredUtc)));

        var exchanges = reply.Exchanges.Select(e => new ExchangeSnapshot(
            e.ExchangeId,
            e.State == Wire.ExchangeState.Open ? ExchangeState.Open : ExchangeState.Closed,
            Read(e.OpenedUtc) ?? DateTimeOffset.MinValue,
            Read(e.ClosedUtc),
            e.Outcome switch
            {
                Wire.ExchangeOutcome.Complete => ExchangeOutcome.Complete,
                Wire.ExchangeOutcome.Blocked => ExchangeOutcome.Blocked,
                Wire.ExchangeOutcome.Closed => ExchangeOutcome.Closed,
                Wire.ExchangeOutcome.Settled => ExchangeOutcome.Settled,
                Wire.ExchangeOutcome.Accepted => ExchangeOutcome.Accepted,
                Wire.ExchangeOutcome.Withdrawn => ExchangeOutcome.Withdrawn,
                _ => null
            },
            e.SettledBy == 0 ? null : e.SettledBy,
            string.IsNullOrEmpty(e.RequestGroup) ? null : e.RequestGroup,
            string.IsNullOrEmpty(e.Requester) ? null : Named(e.Requester))
        {
            HeldSteps = e.HeldSteps.ToArray()
        });

        var links = new ConversationLinks(
            string.IsNullOrEmpty(reply.Parent) ? null : reply.Parent,
            string.IsNullOrEmpty(reply.Parent) ? null : reply.ParentByMove ? ConversationLinkKind.Move : ConversationLinkKind.SpinOff,
            [.. reply.Children]);

        var moves = reply.Moves.Select(m => new MoveRecord(
            m.Id,
            m.Source,
            m.Destination,
            m.MovedBy,
            Read(m.MovedUtc) ?? DateTimeOffset.MinValue,
            m.FirstMessage == 0 ? null : m.FirstMessage,
            m.Messages,
            [.. m.Exchanges]));

        var settled = reply.SettledElsewhere.Select(s => new SettledElsewhere(s.ExchangeId, s.SettledBy, s.ConversationId));

        var wrote = reply.WroteElsewhere.Select(w => new WroteElsewhere(
            w.Message, w.AfterMessage, Named(w.From), Named(w.To), w.ConversationId));

        return new ConversationExport(
            [.. messages], [.. exchanges], destroyed, ItemOf(reply.Item), links, [.. moves], [.. settled], [.. wrote],
            [.. reply.Reads.Select(r => new HistoryRead(
                Named(r.Reader),
                r.ExchangeId == 0 ? null : r.ExchangeId,
                r.Words.Length == 0 ? null : r.Words,
                r.ExchangeId == 0 ? r.Matches : null,
                When(r.CreatedUtc, DateTimeStyles.RoundtripKind),
                Math.Max(1, r.Count)))]);
    }

    /// <inheritdoc/>
    public async Task<string?> LocateExchangeAsync(long exchangeId, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.LocateExchangeAsync(
            new Wire.LocateExchangeRequest { ExchangeId = exchangeId }, cancellationToken: cancellationToken);

        return reply.ConversationId is { Length: > 0 } conversation ? conversation : null;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<WaitingEdge>> WaitingAsync(CancellationToken cancellationToken = default)
    {
        var reply = await _operators.DescribeWaitingAsync(new Wire.Empty(), cancellationToken: cancellationToken);

        return [.. reply.Edges.Select(e => new WaitingEdge(
            Named(e.Waiter), Named(e.WaitedOn), e.ExchangeId))];
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<SizeRefusal>> RefusalsAsync(CancellationToken cancellationToken = default)
    {
        var reply = await _operators.DescribeRefusalsAsync(new Wire.Empty(), cancellationToken: cancellationToken);

        return [.. reply.Refusals.Select(r => new SizeRefusal(
            Named(r.Agent),
            Type(r.Type),
            r.Refusals,
            r.Worst,
            r.Total,
            r.Cap,
            Read(r.LastUtc) ?? DateTimeOffset.MinValue))];
    }

    /// <inheritdoc/>
    public async Task<MessageLengthReport> MessageLengthsAsync(CancellationToken cancellationToken = default)
    {
        var reply = await _operators.DescribeMessageLengthsAsync(new Wire.Empty(), cancellationToken: cancellationToken);

        static MessageLengthGroup Group(Wire.MessageLengthGroup group) =>
            new(group.Name, group.Messages, group.Median, group.Longest, group.OverSoftLimit);

        return new MessageLengthReport(
            Group(reply.Overall),
            [.. reply.ByType.Select(Group)],
            [.. reply.ByPosition.Select(Group)],
            [.. reply.ByAgent.Select(a => new AgentMessageLengths(
                Named(a.Agent), a.Sent, a.Received, a.Longest, a.OverSoftLimit))]);
    }

    /// <inheritdoc/>
    public async Task<ClarifyReport> ClarificationsAsync(CancellationToken cancellationToken = default)
    {
        var reply = await _operators.DescribeClarificationsAsync(new Wire.Empty(), cancellationToken: cancellationToken);

        return new ClarifyReport(
            [.. reply.Distribution.Select(b => new ClarifyDepthBucket(b.Depth, b.Exchanges))],
            reply.ExchangesAtCap,
            reply.LowestCapInForce,
            reply.HighestCapInForce,
            reply.Results,
            reply.ResultsWithMixedOutcomes);
    }

    /// <inheritdoc/>
    public async Task<ResultsReport> ResultsAsync(CancellationToken cancellationToken = default)
    {
        var reply = await _operators.DescribeResultsAsync(new Wire.Empty(), cancellationToken: cancellationToken);

        return new ResultsReport(
            [.. reply.Outcomes
                .Where(o => o.Outcome != Wire.Outcome.Unspecified)
                .Select(o => new OutcomeCount(o.Agent, o.ResponderModel, Outcome(o.Outcome), o.Items))],
            [.. reply.Blockers
                .Where(b => b.Kind != Wire.BlockerKind.Unspecified)
                .Select(b => new BlockerCount(b.Agent, Blocker(b.Kind), b.Items))],
            [.. reply.Sources.Select(s => new SourceCount(s.Agent, s.Source, s.Items))],
            [.. reply.Closures.Select(c => new ClosureCount(c.Agent, c.ByConsensus, c.ByPerson))]);
    }

    /// <inheritdoc/>
    public async Task<FlagReport> FlagsAsync(CancellationToken cancellationToken = default)
    {
        var reply = await _operators.DescribeFlagsAsync(new Wire.Empty(), cancellationToken: cancellationToken);

        return new FlagReport(
            [.. reply.Flags.Select(f => new Flag(
                f.Kind switch
                {
                    Wire.FlagKind.NoProgress => FlagKind.NoProgress,
                    Wire.FlagKind.Retired => FlagKind.Retired,
                    Wire.FlagKind.NotVoted => FlagKind.NotVoted,
                    Wire.FlagKind.PermissionRefused => FlagKind.PermissionRefused,
                    _ => FlagKind.NotCollected
                },
                f.ExchangeId,
                f.ConversationId,
                Named(f.WaitingOn),
                Named(f.Waiting),
                Read(f.SinceUtc) ?? DateTimeOffset.MinValue))],
            [.. reply.Cycles.Select(c => new RecordedCycle(
                c.ExchangeId,
                c.ConversationId,
                [.. c.Path.Where(name => AgentName.TryCreate(name, out _)).Select(Named)],
                Read(c.RecordedUtc) ?? DateTimeOffset.MinValue))])
        {
            BrokerCrashedUtc = Read(reply.BrokerCrashedUtc),
        };
    }

    /// <inheritdoc/>
    public async Task<bool> RetireAsync(AgentName agent, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.RetireAsync(new Wire.AgentRequest { Agent = agent.Value }, cancellationToken: cancellationToken);
        return reply.Changed;
    }

    /// <inheritdoc/>
    public async Task<OwnershipRecord> RecordOwnershipAsync(
        AgentName agent, OwnershipAcceptance acceptance, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(acceptance);

        var reply = await _operators.RecordOwnershipAsync(
            new Wire.RecordOwnershipRequest
            {
                Agent = agent.Value,
                Statement = acceptance.Statement,
                Source = Source(acceptance.Source),
                ProposedLength = acceptance.ProposedLength ?? 0,
                ConversationId = acceptance.Conversation ?? string.Empty
            },
            cancellationToken: cancellationToken);

        return new OwnershipRecord(
            reply.Recorded,
            string.IsNullOrEmpty(reply.Problem) ? null : reply.Problem,
            string.IsNullOrEmpty(reply.LiveStatement) ? null : reply.LiveStatement)
        {
            Pending = reply.Pending
        };
    }

    /// <inheritdoc/>
    public async Task<FacilitationReport> FacilitationAsync(CancellationToken cancellationToken = default)
    {
        var reply = await _operators.FacilitationAsync(new Wire.Empty(), cancellationToken: cancellationToken);

        return new FacilitationReport(reply.AutoAccept, [.. reply.Questions.Select(Question)]);
    }

    /// <inheritdoc/>
    public async Task<bool> SetAutoAcceptAsync(bool on, CancellationToken cancellationToken = default) =>
        (await _operators.SetAutoAcceptAsync(new Wire.SetAutoAcceptRequest { On = on }, cancellationToken: cancellationToken)).On;

    /// <inheritdoc/>
    public async Task<FacilitationAction> AskAgainAsync(AgentName agent, CancellationToken cancellationToken = default) =>
        Action(await _operators.AskAgainAsync(new Wire.AgentRequest { Agent = agent.Value }, cancellationToken: cancellationToken));

    /// <inheritdoc/>
    public async Task<FacilitationAction> ReplyToAskedBackAsync(
        AgentName agent, string text, CancellationToken cancellationToken = default) =>
        Action(await _operators.ReplyToAskedBackAsync(
            new Wire.ReplyToAskedBackRequest { Agent = agent.Value, Text = text ?? string.Empty },
            cancellationToken: cancellationToken));

    /// <inheritdoc/>
    public async Task<FacilitationAction> DiscardAnswerAsync(AgentName agent, CancellationToken cancellationToken = default) =>
        Action(await _operators.DiscardAnswerAsync(new Wire.AgentRequest { Agent = agent.Value }, cancellationToken: cancellationToken));

    private static FacilitationAction Action(Wire.FacilitationActionReply reply) =>
        reply.Done ? FacilitationAction.Did : FacilitationAction.Not(
            string.IsNullOrEmpty(reply.Problem) ? "the broker did not say why." : reply.Problem);

    /// <summary>Reads one of Parley's questions off the wire.</summary>
    /// <remarks>
    /// A state this client does not know is read as asked rather than refused: the review should still list the agent,
    /// and asked is the one state that promises nothing about an answer.
    /// </remarks>
    private static OwnershipQuestion Question(Wire.OwnershipQuestion question) => new(
        Named(question.Agent),
        question.ConversationId,
        question.ExchangeId,
        question.State switch
        {
            Wire.QuestionState.AskedBack => QuestionState.AskedBack,
            Wire.QuestionState.Answered => QuestionState.Answered,
            Wire.QuestionState.Waiting => QuestionState.Waiting,
            Wire.QuestionState.Accepted => QuestionState.Accepted,
            Wire.QuestionState.Discarded => QuestionState.Discarded,
            _ => QuestionState.Asked
        },
        string.IsNullOrEmpty(question.Answer) ? null : question.Answer,
        string.IsNullOrEmpty(question.Flattened) ? null : question.Flattened,
        string.IsNullOrEmpty(question.WaitingBecause) ? null : question.WaitingBecause,
        When(question.AskedUtc),
        string.IsNullOrEmpty(question.SettledUtc)
            ? null
            : When(question.SettledUtc));

    /// <inheritdoc/>
    public async Task<bool> ReinstateAsync(AgentName agent, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.ReinstateAsync(new Wire.AgentRequest { Agent = agent.Value }, cancellationToken: cancellationToken);
        return reply.Changed;
    }

    /// <inheritdoc/>
    public async Task<PurgeOutcome> PurgeAsync(AgentName agent, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.PurgeAsync(new Wire.AgentRequest { Agent = agent.Value }, cancellationToken: cancellationToken);

        return new PurgeOutcome(
            reply.Verdict == Wire.PurgeVerdict.Gone ? PurgeVerdict.Gone : PurgeVerdict.NotRegistered,
            [.. reply.Destroyed.Select(d => new PurgeToll(d.Table, d.Rows))]);
    }

    /// <inheritdoc/>
    public async Task<bool> ForceConcludeAsync(
        string conversationId, string? reason = null, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.ForceConcludeAsync(
            new Wire.ForceConcludeRequest { ConversationId = conversationId, Reason = reason ?? string.Empty },
            cancellationToken: cancellationToken);

        return reply.Changed;
    }

    /// <inheritdoc/>
    public async Task<string?> SpinOffAsync(string parent, string child, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.SpinOffAsync(
            new Wire.SpinOffRequest { Parent = parent, Child = child }, cancellationToken: cancellationToken);

        return string.IsNullOrEmpty(reply.Refused) ? null : reply.Refused;
    }

    /// <inheritdoc/>
    public async Task<bool> AbandonSpinOffAsync(string parent, string child, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.AbandonSpinOffAsync(
            new Wire.SpinOffRequest { Parent = parent, Child = child }, cancellationToken: cancellationToken);

        return reply.Changed;
    }

    /// <inheritdoc/>
    public async Task<MovePreview> PreviewMoveAsync(
        string source, IReadOnlyCollection<long> exchanges, CancellationToken cancellationToken = default)
    {
        var request = new Wire.PreviewMoveRequest { Source = source };
        request.Exchanges.AddRange(exchanges);

        var reply = await _operators.PreviewMoveAsync(request, cancellationToken: cancellationToken);

        return new MovePreview(
            [
                .. reply.Exchanges.Select(e => new MovePreviewExchange(
                    e.ExchangeId,
                    e.Open,
                    Named(e.Requester),
                    Named(e.Receiver),
                    e.Messages,
                    e.FirstWords,
                    string.IsNullOrEmpty(e.AddedBecause) ? null : e.AddedBecause)),
            ],
            [.. reply.FilesStaying],
            string.IsNullOrEmpty(reply.Refused) ? null : reply.Refused);
    }

    /// <inheritdoc/>
    public async Task<MoveOutcome> MoveExchangesAsync(
        string source, string destination, bool isNew, IReadOnlyCollection<long> exchanges, CancellationToken cancellationToken = default)
    {
        var request = new Wire.MoveExchangesRequest { Source = source, Destination = destination, NewConversation = isNew };
        request.Exchanges.AddRange(exchanges);

        var reply = await _operators.MoveExchangesAsync(request, cancellationToken: cancellationToken);

        return new MoveOutcome(string.IsNullOrEmpty(reply.Refused) ? null : reply.Refused, reply.Exchanges, reply.Messages);
    }

    /// <inheritdoc/>
    public async Task<bool> CloseRequestAsync(long exchangeId, string? reason = null, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.CloseRequestAsync(
            new Wire.CloseRequestRequest { ExchangeId = exchangeId, Reason = reason ?? string.Empty },
            cancellationToken: cancellationToken);

        return reply.Changed;
    }

    /// <inheritdoc/>
    public async Task<PruneResult> PruneAsync(CancellationToken cancellationToken = default)
    {
        var reply = await _operators.PruneAsync(new Wire.Empty(), cancellationToken: cancellationToken);

        return new PruneResult(
            reply.Removed,
            reply.HeldByFloor,
            reply.Contended,
            reply.Capped,
            reply.IdleSeconds > 0 && reply.MaxAgeSeconds > 0
                ? new RetentionPolicy(TimeSpan.FromSeconds(reply.IdleSeconds), TimeSpan.FromSeconds(reply.MaxAgeSeconds))
                : null);
    }

    /// <inheritdoc/>
    public async Task<PersonPlacement> PlacePersonsFileAsync(
        string conversationId, string name, Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(content);

        using var call = _operators.PlacePersonsFile(cancellationToken: cancellationToken);

        Wire.PlaceFileReply reply;

        try
        {
            reply = await call.PlaceAsync(
                new Wire.PlaceFileHeader { ConversationId = conversationId, Name = name },
                content,
                cancellationToken).ConfigureAwait(false);
        }
        catch (FilePlacement.DroppedException dropped)
        {
            // Never an IOException, which every surface says as the person's file being unreadable.
            throw new Grpc.Core.RpcException(
                new Grpc.Core.Status(Grpc.Core.StatusCode.Unavailable, Files.PlacementSaid.Dropped(dropped.SentWhole)),
                dropped.Message);
        }

        return new PersonPlacement(
            reply.Outcome switch
            {
                Wire.PlaceOutcome.Placed => PlaceOutcome.Placed,
                Wire.PlaceOutcome.AlreadyCurrent => PlaceOutcome.AlreadyCurrent,
                Wire.PlaceOutcome.PlacedByAnother => PlaceOutcome.PlacedByAnother,
                Wire.PlaceOutcome.DoesNotFit => PlaceOutcome.DoesNotFit,
                Wire.PlaceOutcome.HoldsOtherContent => PlaceOutcome.HoldsOtherContent,
                _ => null,
            },
            RejectionOf(reply.Rejection),
            reply.ConversationId,
            reply.Name,
            reply.SizeBytes,
            ContentHash.TryParse(reply.Sha256, out var hash) ? hash : null,
            Blank(reply.Detail));
    }

    /// <inheritdoc/>
    public async Task<SharedFileListing> ListSharedFilesAsync(
        string? conversationId = null,
        int pageSize = 0,
        string? pageToken = null,
        CancellationToken cancellationToken = default)
    {
        var reply = await _operators.ListSharedFilesAsync(
            new Wire.ListFilesRequest
            {
                ConversationId = conversationId ?? string.Empty,
                PageSize = pageSize,
                PageToken = pageToken ?? string.Empty
            },
            cancellationToken: cancellationToken);

        return new SharedFileListing(
            new SharedFilePage(
                [.. reply.Files.Select(SharedFileOf)],
                [.. reply.Totals.Select(t => new ConversationFilesTotal(t.ConversationId, t.Files, t.Bytes))],
                reply.TotalFiles,
                reply.TotalBytes,
                string.IsNullOrEmpty(reply.NextPageToken) ? null : reply.NextPageToken),
            [.. reply.Placements.Select(p => new FilePlacementCount(
                p.Agent, p.Placements, p.Bytes, Read(p.LastUtc) ?? DateTimeOffset.MinValue))],
            Math.Max(0, reply.FilesNotListed));
    }

    /// <inheritdoc/>
    public async Task<RemoveFilesOutcome> RemoveFilesAsync(
        IReadOnlyList<FileRef> files, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(files);

        var request = new Wire.RemoveFilesRequest();
        request.Files.AddRange(files.Select(f => new Wire.FileRef { ConversationId = f.ConversationId ?? string.Empty, Name = f.Name }));

        var reply = await _operators.RemoveFilesAsync(request, cancellationToken: cancellationToken);

        return new RemoveFilesOutcome(
            [.. reply.Removed.Select(r => new FileRef(Blank(r.ConversationId), r.Name))],
            [.. reply.Refused.Select(RefusalOf)],
            reply.BytesFreed,
            RejectionOf(reply.Rejection));
    }

    /// <inheritdoc/>
    public async Task<PruneFilesOutcome> PruneFilesAsync(CancellationToken cancellationToken = default)
    {
        var reply = await _operators.PruneFilesAsync(new Wire.Empty(), cancellationToken: cancellationToken);

        return new PruneFilesOutcome(reply.FilesRemoved, reply.BytesFreed);
    }

    /// <inheritdoc/>
    public async Task<FileLocationAnswer> DescribeFileLocationAsync(
        string? conversationId = null,
        string? name = null,
        CancellationToken cancellationToken = default)
    {
        var reply = await _operators.DescribeFileLocationAsync(
            new Wire.FileLocationRequest { ConversationId = conversationId ?? string.Empty, Name = name ?? string.Empty },
            cancellationToken: cancellationToken);

        return reply.Ok
            ? new FileLocationAnswer(new FileLocation(reply.Machine, reply.Path), null)
            : new FileLocationAnswer(null, RefusalOf(reply.Refusal ?? new Wire.FileRefusal()));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Buffered whole, because the only reader is a surface showing an image to the person and the limit bounds it. The
    /// call is ended at a header that says more than the limit, so a large file costs one frame. The bytes are hashed as
    /// they arrive and must be what the header named, or they are refused as tampered, as an agent's fetch would be.
    /// </remarks>
    public async Task<SharedFileRead> ReadSharedFileAsync(
        string conversationId,
        string name,
        ContentHash? expected,
        long limitBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);
        ArgumentNullException.ThrowIfNull(name);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var call = _operators.ReadSharedFile(
            new Wire.ReadSharedFileRequest
            {
                ConversationId = conversationId,
                Name = name,
                ExpectSha256 = expected?.Value ?? string.Empty,
            },
            cancellationToken: stop.Token);

        SharedFile? file = null;
        using var bytes = new MemoryStream();
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);

        while (await call.ResponseStream.MoveNext(stop.Token).ConfigureAwait(false))
        {
            var frame = call.ResponseStream.Current;

            switch (frame.FrameCase)
            {
                case Wire.FetchFileFrame.FrameOneofCase.Refusal:
                    return new SharedFileRead(file, null, false, RefusalOf(frame.Refusal));

                case Wire.FetchFileFrame.FrameOneofCase.Header:
                    file = SharedFileOf(frame.Header);

                    if (file.SizeBytes > limitBytes)
                    {
                        await stop.CancelAsync().ConfigureAwait(false);

                        return new SharedFileRead(file, null, true, null);
                    }

                    break;

                case Wire.FetchFileFrame.FrameOneofCase.Chunk:
                    if (file is null || bytes.Length + frame.Chunk.Length > file.SizeBytes)
                    {
                        // More than the header said: whatever this is, it is not the file that was named.
                        return new SharedFileRead(file, null, false, FileRefusal.Of(new FileRef(conversationId, name), FileRejection.Changed));
                    }

                    hash.AppendData(frame.Chunk.Span);
                    bytes.Write(frame.Chunk.Span);

                    break;
            }
        }

        if (file is null)
        {
            return new SharedFileRead(null, null, false, FileRefusal.Of(new FileRef(conversationId, name), FileRejection.NoSuchFile));
        }

        if (ContentHash.FromDigest(hash.GetHashAndReset()) != file.Sha256)
        {
            return new SharedFileRead(file, null, false, FileRefusal.Of(new FileRef(conversationId, name), FileRejection.Changed));
        }

        return new SharedFileRead(file, bytes.ToArray(), false, null);
    }

    /// <inheritdoc/>
    public async Task<FileProblemsReport> ListFileProblemsAsync(bool includeDismissed = false, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.ListFileProblemsAsync(
            new Wire.ListFileProblemsRequest { IncludeDismissed = includeDismissed },
            cancellationToken: cancellationToken);

        return new FileProblemsReport(
            [.. reply.Problems.Select(ProblemOf)],
            new FileLocation(reply.Machine, reply.QuarantinePath));
    }

    /// <inheritdoc/>
    public async Task<bool> DismissFileProblemAsync(long id, CancellationToken cancellationToken = default) =>
        (await _operators.DismissFileProblemAsync(new Wire.DismissFileProblemRequest { Id = id }, cancellationToken: cancellationToken))
            .Changed;

    private static FileProblem ProblemOf(Wire.FileProblemView view) => new(
        view.Id,
        view.Kind switch
        {
            Wire.FileProblemKind.Quarantined => FileProblemKind.Quarantined,
            Wire.FileProblemKind.Locked => FileProblemKind.Locked,
            _ => throw new InvalidOperationException(
                $"The broker reported a file problem of a kind this build does not know ({view.Kind}). It speaks a different protocol."),
        },
        Blank(view.ConversationId),
        view.Path,
        HashOrNone(view.Sha256Placed),
        HashOrNone(view.Sha256Found),
        Blank(view.MovedTo),
        view.Detail,
        When(view.RaisedUtc),
        string.IsNullOrEmpty(view.DismissedUtc) ? null : When(view.DismissedUtc));

    private static ContentHash? HashOrNone(string text) => string.IsNullOrEmpty(text) ? null : ContentHash.Parse(text);

    /// <summary>Reads a shared file from the wire.</summary>
    /// <param name="view">The wire view.</param>
    /// <returns>The file.</returns>
    /// <exception cref="InvalidOperationException">The broker sent a name or hash no file can have.</exception>
    /// <remarks>
    /// Refused rather than shown, because a name the rules refuse is text this surface did not validate, reaching a
    /// screen through the one field meant to carry a checked name.
    /// </remarks>
    private static SharedFile SharedFileOf(Wire.SharedFileView view) =>
        new(
            view.ConversationId,
            view.Folder,
            SharedFileName.TryCreate(view.Name, out var name)
                ? name
                : throw new InvalidOperationException("The broker listed a file under a name no file can have."),
            view.SizeBytes,
            ContentHash.TryParse(view.Sha256, out var hash)
                ? hash
                : throw new InvalidOperationException("The broker listed a file with a hash that is not one."),
            string.IsNullOrEmpty(view.PlacedBy) ? null : Named(view.PlacedBy),
            Read(view.PlacedUtc) ?? DateTimeOffset.MinValue);

    private static FileRefusal RefusalOf(Wire.FileRefusal refusal) =>
        new(
            new FileRef(Blank(refusal.File?.ConversationId), refusal.File?.Name ?? string.Empty),
            RejectionOf(refusal.Rejection),
            Blank(refusal.PlacedBy),
            [.. refusal.Conversations],
            refusal.ConversationsMore,
            Blank(refusal.Detail));

    private static FileRejection RejectionOf(Wire.FileRejection rejection) => rejection switch
    {
        Wire.FileRejection.None => FileRejection.None,
        Wire.FileRejection.BadName => FileRejection.BadName,
        Wire.FileRejection.NamePlacedByAnother => FileRejection.NamePlacedByAnother,
        Wire.FileRejection.NoSuchFile => FileRejection.NoSuchFile,
        Wire.FileRejection.AmbiguousName => FileRejection.AmbiguousName,
        Wire.FileRejection.ConversationNotAssignable => FileRejection.ConversationNotAssignable,
        Wire.FileRejection.ConversationClosed => FileRejection.ConversationClosed,
        Wire.FileRejection.Changed => FileRejection.Changed,
        Wire.FileRejection.NoSpace => FileRejection.NoSpace,
        Wire.FileRejection.ExtensionNotAllowed => FileRejection.ExtensionNotAllowed,
        Wire.FileRejection.NotFetched => FileRejection.NotFetched,
        Wire.FileRejection.TooManyNames => FileRejection.TooManyNames,
        Wire.FileRejection.SafeNameTaken => FileRejection.SafeNameTaken,
        Wire.FileRejection.NameHoldsOtherContent => FileRejection.NameHoldsOtherContent,
        Wire.FileRejection.Tampered => FileRejection.Tampered,
        _ => throw new InvalidOperationException(
            $"The broker refused a file operation for a reason this build does not know ({rejection}). It speaks a different protocol.")
    };

    // The broker's own bound on a count; held here too, so a broker that is not this one cannot make a surface list any number.
    private const int MostBackgroundTasks = 10_000;

    private static string? Blank(string? value) => string.IsNullOrEmpty(value) ? null : value;

    // Held to the same rules the broker held it to: a surface draws only what they let through, whichever broker sent it.
    private static BackgroundTask Task(Wire.BackgroundTaskRow row) => new(
        BackgroundTaskText.IsTaskId(row.Id) ? row.Id : string.Empty,
        row.Kind switch
        {
            Wire.TaskKind.Agent => TaskKind.Agent,
            Wire.TaskKind.Command => TaskKind.Command,
            _ => TaskKind.Other,
        },
        BackgroundTaskText.Name(row.Name).Text,
        BackgroundTaskText.Description(row.Description).Text,
        BackgroundTaskText.Link(row.Link),
        row.Said);

    // A link this build cannot read, or a time, is no claim it can draw. Never a stop time read as none, which would say it still works.
    private static LinkedWork? Ended(Wire.LinkedWork row) =>
        BackgroundTaskText.Link(row.Link) is { } link && LinkedWork.Places(link)
            && Read(row.BeganUtc) is { } began
            && (row.StoppedUtc.Length == 0 || Read(row.StoppedUtc) is not null)
                ? new LinkedWork(link, began, Read(row.StoppedUtc))
                : null;

    // Held to the rules again, as a task is. A reason this build does not know is none it can draw.
    private static RunnerProblem? Problem(Wire.RunnerProblem? row)
    {
        RunnerProblemKind? kind = row?.Kind switch
        {
            Wire.RunnerProblemKind.SignedOut => RunnerProblemKind.SignedOut,
            Wire.RunnerProblemKind.OutOfCredit => RunnerProblemKind.OutOfCredit,
            Wire.RunnerProblemKind.UsageLimit => RunnerProblemKind.UsageLimit,
            _ => null,
        };

        return kind is { } known
            ? RunnerProblem.Create(known, row!.Message, Read(row.ResetsUtc), DateTimeOffset.UtcNow, Read(row.SinceUtc))
            : null;
    }

    // Held to the rules again, and a reason this build does not know is none it can draw, as for a runner.
    private static SetupProblem? Setup(Wire.SetupProblem? row)
    {
        SetupProblemKind? kind = row?.Kind switch
        {
            Wire.SetupProblemKind.OldFormat => SetupProblemKind.OldFormat,
            Wire.SetupProblemKind.FileMissing => SetupProblemKind.FileMissing,
            Wire.SetupProblemKind.FileUnreadable => SetupProblemKind.FileUnreadable,
            Wire.SetupProblemKind.RefusedSetting => SetupProblemKind.RefusedSetting,
            Wire.SetupProblemKind.SettingTwice => SetupProblemKind.SettingTwice,
            Wire.SetupProblemKind.NoIdentity => SetupProblemKind.NoIdentity,
            Wire.SetupProblemKind.RegistryUnreadable => SetupProblemKind.RegistryUnreadable,
            Wire.SetupProblemKind.NotEnrolled => SetupProblemKind.NotEnrolled,
            Wire.SetupProblemKind.OtherFolder => SetupProblemKind.OtherFolder,
            Wire.SetupProblemKind.FolderMissing => SetupProblemKind.FolderMissing,
            Wire.SetupProblemKind.FileHeld => SetupProblemKind.FileHeld,
            Wire.SetupProblemKind.FolderUnreadable => SetupProblemKind.FolderUnreadable,
            Wire.SetupProblemKind.RunnerSettingsUnreadable => SetupProblemKind.RunnerSettingsUnreadable,
            _ => null,
        };

        return kind is { } known ? SetupProblem.Create(known, row!.Path, row.Detail, Read(row.SinceUtc), row.CalledThere) : null;
    }

    private static string Render(DateTimeOffset? instant) =>
        instant?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? string.Empty;

    /// <summary>An agent's name as a broker's reply gives it.</summary>
    /// <remarks>A name outside the grammar is the broker's, never Parley's, so it fails as
    /// <see cref="BrokerAnswerUnreadable"/>, which a reader shows as that project's problem.</remarks>
    private static AgentName Named(string value)
    {
        try
        {
            return AgentName.Create(value);
        }
        catch (ArgumentException failure)
        {
            throw BrokerAnswerUnreadable.From(failure);
        }
    }

    /// <summary>A time as a broker's reply gives it.</summary>
    /// <remarks>A time that does not parse is the broker's, never Parley's (<see cref="Named"/>).</remarks>
    private static DateTimeOffset When(string value, DateTimeStyles styles = DateTimeStyles.None)
    {
        try
        {
            return DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, styles);
        }
        catch (FormatException failure)
        {
            throw BrokerAnswerUnreadable.From(failure);
        }
    }

    private static DateTimeOffset? Read(string value) =>
        string.IsNullOrEmpty(value)
            ? null
            : DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
                ? parsed
                : null;

    private static AgentTier Tier(Wire.AgentTier tier) => tier switch
    {
        Wire.AgentTier.Full => AgentTier.Full,
        Wire.AgentTier.Pull => AgentTier.Pull,
        Wire.AgentTier.Headless => AgentTier.Headless,
        _ => AgentTier.Pull
    };

    private static AgentStatus Status(Wire.AgentStatus status) =>
        status == Wire.AgentStatus.Retired ? AgentStatus.Retired : AgentStatus.Active;

    private static AgentPresence Presence(Wire.AgentPresence presence) => presence switch
    {
        Wire.AgentPresence.Running => AgentPresence.Running,
        Wire.AgentPresence.Startable => AgentPresence.Startable,
        Wire.AgentPresence.Here => AgentPresence.Here,
        Wire.AgentPresence.Away => AgentPresence.Away,
        _ => AgentPresence.Stranded
    };

    /// <summary>Reads a message type from the wire.</summary>
    /// <param name="type">The wire value.</param>
    /// <returns>The type.</returns>
    /// <exception cref="InvalidOperationException">The broker sent a type this build does not know.</exception>
    /// <remarks>
    /// Refused rather than defaulted: a surface that rendered an unknown message as some known kind would
    /// be putting words into the transcript that nobody wrote.
    /// </remarks>
    internal static MessageType Type(Wire.MessageType type) => type switch
    {
        Wire.MessageType.Request => MessageType.Request,
        Wire.MessageType.Clarify => MessageType.Clarify,
        Wire.MessageType.Result => MessageType.Result,
        _ => throw new InvalidOperationException(
            $"The broker sent a message type this build does not know ({type}). It speaks a different protocol.")
    };

    /// <summary>Puts how a person arrived at an ownership line onto the wire.</summary>
    /// <param name="source">Which of the three routes produced it.</param>
    /// <returns>The wire value.</returns>
    /// <remarks>
    /// Never <c>Unspecified</c>, which is what an unset field arrives as. Sending it would let the
    /// broker refuse the call for a value this client chose rather than one a person did.
    /// </remarks>
    private static Wire.OwnershipSource Source(OwnershipSource source) => source switch
    {
        OwnershipSource.Proposed => Wire.OwnershipSource.Proposed,
        OwnershipSource.Edited => Wire.OwnershipSource.Edited,
        OwnershipSource.Composed => Wire.OwnershipSource.Composed,
        OwnershipSource.Automatic => Wire.OwnershipSource.Automatic,
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, "Not a defined source.")
    };

    // ---- roadmaps (SPEC.md section 5.7)

    /// <inheritdoc/>
    public async Task<IReadOnlyList<RoadmapSummary>> RoadmapsAsync(CancellationToken cancellationToken = default)
    {
        var reply = await _operators.RoadmapsAsync(new Wire.Empty(), cancellationToken: cancellationToken);

        return [.. reply.Roadmaps.Select(SummaryIn)];
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<RoadmapSummary>> ArchivedRoadmapsAsync(CancellationToken cancellationToken = default)
    {
        var reply = await _operators.ArchivedRoadmapsAsync(new Wire.Empty(), cancellationToken: cancellationToken);

        return [.. reply.Roadmaps.Select(SummaryIn)];
    }

    /// <inheritdoc/>
    public async Task<RoadmapChange> ArchiveRoadmapAsync(long id, int revision, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.ArchiveRoadmapAsync(
            new Wire.RoadmapRevisionRequest { Id = id, Revision = revision }, cancellationToken: cancellationToken);

        return ChangeIn(reply);
    }

    /// <inheritdoc/>
    public async Task<RoadmapChange> RestoreRoadmapAsync(long id, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.RestoreRoadmapAsync(
            new Wire.RoadmapRequest { Id = id }, cancellationToken: cancellationToken);

        return ChangeIn(reply);
    }

    /// <inheritdoc/>
    public async Task<RoadmapChange> DeleteRoadmapAsync(
        long id, int revision, string confirmTitle, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(confirmTitle);

        var reply = await _operators.DeleteRoadmapAsync(
            new Wire.DeleteRoadmapRequest { Id = id, Revision = revision, ConfirmTitle = confirmTitle },
            cancellationToken: cancellationToken);

        return ChangeIn(reply);
    }

    /// <summary>A roadmap in a list, as the broker gives it.</summary>
    /// <remarks>
    /// An archived time that does not parse is the broker's fault and says so (<see cref="When"/>), rather than reading as
    /// a roadmap in the list that a surface would then offer to edit.
    /// </remarks>
    private static RoadmapSummary SummaryIn(Wire.RoadmapSummary r) =>
        new(r.Id, r.Number, r.Title, r.Revision, r.LiveItems, r.StartedItems, ArchivedIn(r.ArchivedUtc));

    private static DateTimeOffset? ArchivedIn(string value) =>
        string.IsNullOrEmpty(value) ? null : When(value, DateTimeStyles.RoundtripKind);

    /// <inheritdoc/>
    public async Task<AgentName?> CoordinatorAsync(CancellationToken cancellationToken = default)
    {
        var reply = await _operators.CoordinatorAsync(new Wire.CoordinatorRequest(), cancellationToken: cancellationToken);

        return AgentName.TryCreate(reply.Agent, out var agent) ? agent : null;
    }

    /// <inheritdoc/>
    public async Task<string?> SetCoordinatorAsync(AgentName? agent, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.SetCoordinatorAsync(
            new Wire.SetCoordinatorRequest { Agent = agent?.Value ?? string.Empty }, cancellationToken: cancellationToken);

        return reply.Refused switch
        {
            "" => null,
            "not_registered" => $"Nothing is registered under '{agent?.Value}' in this project.",
            "retired" => $"'{agent?.Value}' is retired, so it cannot be sent anything.",
            "person" => "You cannot be the coordinator: the merge is sent in your name.",
            "facilitator" => "Parley cannot be the coordinator: it receives nobody's work.",
            _ => "The broker refused it.",
        };
    }

    /// <inheritdoc/>
    public async Task<RoadmapCheckOutcome> BeginRoadmapCheckAsync(
        long roadmapId, string conversationId, bool merge, string? opening, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.BeginRoadmapCheckAsync(
            new Wire.BeginRoadmapCheckRequest
            {
                RoadmapId = roadmapId,
                ConversationId = conversationId ?? string.Empty,
                Merge = merge,
                Opening = opening ?? string.Empty,
            },
            cancellationToken: cancellationToken);

        return Outcome(conversationId ?? string.Empty, reply);
    }

    /// <inheritdoc/>
    public async Task<RoadmapCheckOutcome> MergeCheckNowAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.MergeCheckNowAsync(
            new Wire.RoadmapCheckRequest { ConversationId = conversationId ?? string.Empty }, cancellationToken: cancellationToken);

        return Outcome(conversationId ?? string.Empty, reply);
    }

    /// <inheritdoc/>
    public async Task<RoadmapCheck?> RoadmapCheckAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.RoadmapCheckAsync(
            new Wire.RoadmapCheckRequest { ConversationId = conversationId ?? string.Empty }, cancellationToken: cancellationToken);

        return Check(conversationId ?? string.Empty, reply);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<RoadmapCheck>> RoadmapChecksAsync(long roadmapId, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.RoadmapChecksAsync(
            new Wire.RoadmapChecksRequest { RoadmapId = roadmapId }, cancellationToken: cancellationToken);

        return [.. reply.Checks.Select(check => Check(check.ConversationId, check)).OfType<RoadmapCheck>()];
    }

    private static RoadmapCheckOutcome Outcome(string conversationId, Wire.RoadmapCheckReply reply) =>
        new(Check(conversationId, reply), reply.Refused is { Length: > 0 } refused ? refused : null,
            reply.SentExchange > 0 ? reply.SentExchange : null);

    private static RoadmapCheck? Check(string conversationId, Wire.RoadmapCheckReply reply) =>
        !reply.Found
            ? null
            : new RoadmapCheck(
                conversationId,
                reply.RoadmapId,
                reply.Merge,
                reply.MergedExchange > 0 ? reply.MergedExchange : null,
                RoadmapCheck.FromWord(reply.Problem),
                [.. reply.Asked.Select(AgentName.Create)],
                [.. reply.WaitingOn.Select(AgentName.Create)]);

    /// <inheritdoc/>
    public async Task<Roadmap?> RoadmapAsync(long id, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.RoadmapAsync(
            new Wire.RoadmapRequest { Id = id }, cancellationToken: cancellationToken);

        if (reply.Roadmap is not { } roadmap)
        {
            return null;
        }

        return new Roadmap(
            roadmap.Id,
            roadmap.Number,
            roadmap.Title,
            roadmap.Origin == Wire.RoadmapOrigin.Proposed ? RoadmapOrigin.Proposed : RoadmapOrigin.Edited,
            string.IsNullOrEmpty(roadmap.Proposer) ? null : roadmap.Proposer,
            roadmap.Revision,
            [.. roadmap.Items.Select(i => new RoadmapItem(
                i.Id,
                i.Number,
                i.Position,
                i.Text,
                string.IsNullOrEmpty(i.IntendedAgent) ? null : Named(i.IntendedAgent),
                [.. i.Needs],
                i.ConversationName,
                i.RemovedRevision == 0 ? null : i.RemovedRevision,
                i.Facts is { } facts
                    ? new ItemFacts(
                        facts.ConversationExists,
                        facts.OpenExchanges,
                        facts.Collected,
                        facts.CompleteExchanges,
                        facts.BlockedExchanges,
                        facts.ClosedExchanges,
                        string.IsNullOrEmpty(facts.Blocker) ? null : facts.Blocker,
                        string.IsNullOrEmpty(facts.ClosedBy) ? null : facts.ClosedBy,
                        facts.Destroyed,
                        facts.TextEditedSinceStarted,
                        [.. facts.OpenExchangeIds])
                    : null))],
            ArchivedIn(roadmap.ArchivedUtc));
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<RoadmapProposal>> ProposalsAsync(
        ProposalState? state = ProposalState.Waiting, bool headings = false, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.ProposalsAsync(
            new Wire.ProposalsRequest
            {
                State = state is { } s ? ProposalStateOut(s) : Wire.ProposalState.Unspecified,
                Headings = headings,
            },
            cancellationToken: cancellationToken);

        return [.. reply.Proposals.Select(p => ProposalIn(p, headings))];
    }

    /// <inheritdoc/>
    public async Task<int> ProposalCountAsync(
        ProposalState? state = ProposalState.Waiting, CancellationToken cancellationToken = default) =>
        (await _operators.ProposalCountAsync(
            new Wire.ProposalsRequest { State = state is { } s ? ProposalStateOut(s) : Wire.ProposalState.Unspecified },
            cancellationToken: cancellationToken)).Count;

    /// <inheritdoc/>
    public async Task<RoadmapProposal?> ProposalAsync(long id, CancellationToken cancellationToken = default)
    {
        // No identifier names no proposal: a page reached without one must not read, and then decide, any proposal.
        if (id <= 0)
        {
            return null;
        }

        var reply = await _operators.ProposalAsync(new Wire.ProposalRequest { Id = id }, cancellationToken: cancellationToken);

        return reply.Proposals.Count == 0 ? null : ProposalIn(reply.Proposals[0], headings: false);
    }

    private static RoadmapProposal ProposalIn(Wire.ProposalDetail p, bool headings) =>
        new(
            p.Id,
            Named(p.Proposer),
            string.IsNullOrEmpty(p.SourceConversation) ? null : p.SourceConversation,
            string.IsNullOrEmpty(p.TargetTitle) ? null : p.TargetTitle,
            ContentIn(p.Content),
            p.Size,
            ProposalStateIn(p.State),
            Read(p.CreatedUtc) ?? DateTimeOffset.MinValue,
            Read(p.DecidedUtc))
        {
            ItemCount = headings ? p.ItemCount : null,
        };

    /// <inheritdoc/>
    public async Task<RoadmapChange> ConfirmProposalAsync(
        long id,
        RoadmapContent content,
        long? targetRoadmap,
        int? targetRevision,
        CancellationToken cancellationToken = default)
    {
        var reply = await _operators.ConfirmProposalAsync(
            new Wire.ConfirmProposalRequest
            {
                Id = id,
                Content = ContentOut(content),
                TargetRoadmap = targetRoadmap ?? 0,
                TargetRevision = targetRevision ?? 0,
            },
            cancellationToken: cancellationToken);

        return ChangeIn(reply);
    }

    /// <inheritdoc/>
    public async Task<RoadmapChange> DeclineProposalAsync(long id, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.DeclineProposalAsync(
            new Wire.ProposalRequest { Id = id }, cancellationToken: cancellationToken);

        return ChangeIn(reply);
    }

    /// <inheritdoc/>
    public async Task<RoadmapChange> EditRoadmapAsync(
        long id, int revision, RoadmapContent content, CancellationToken cancellationToken = default)
    {
        var reply = await _operators.EditRoadmapAsync(
            new Wire.EditRoadmapRequest { Id = id, Revision = revision, Content = ContentOut(content) },
            cancellationToken: cancellationToken);

        return ChangeIn(reply);
    }

    private static RoadmapItemRef? ItemOf(Wire.RoadmapItemRef? item) =>
        item is null
            ? null
            : new RoadmapItemRef(item.RoadmapId, item.RoadmapNumber, item.Title, item.ItemNumber, item.Removed);

    private static RoadmapChange ChangeIn(Wire.RoadmapChangeReply reply) => new(
        reply.Done,
        string.IsNullOrEmpty(reply.Problem) ? null : reply.Problem,
        reply.RoadmapId == 0 ? null : reply.RoadmapId,
        reply.Revision == 0 ? null : reply.Revision,
        reply.Origin switch
        {
            Wire.RoadmapOrigin.Proposed => RoadmapOrigin.Proposed,
            Wire.RoadmapOrigin.Edited => RoadmapOrigin.Edited,
            _ => null,
        });

    private static Wire.RoadmapContent ContentOut(RoadmapContent content)
    {
        ArgumentNullException.ThrowIfNull(content);

        var wire = new Wire.RoadmapContent { Title = content.Title };

        foreach (var item in content.Items)
        {
            var draft = new Wire.RoadmapItemDraft
            {
                Number = item.Number ?? 0,
                Text = item.Text,
                IntendedAgent = item.IntendedAgent?.Value ?? string.Empty,
            };

            draft.Needs.AddRange(item.Needs);
            wire.Items.Add(draft);
        }

        return wire;
    }

    private static RoadmapContent ContentIn(Wire.RoadmapContent content) => new(
        content.Title,
        [.. content.Items.Select(i => new RoadmapItemDraft(
            i.Number == 0 ? null : i.Number,
            i.Text,
            string.IsNullOrEmpty(i.IntendedAgent) ? null : Named(i.IntendedAgent),
            [.. i.Needs]))]);

    private static Wire.ProposalState ProposalStateOut(ProposalState state) => state switch
    {
        ProposalState.Waiting => Wire.ProposalState.Waiting,
        ProposalState.Confirmed => Wire.ProposalState.Confirmed,
        ProposalState.Declined => Wire.ProposalState.Declined,
        ProposalState.Superseded => Wire.ProposalState.Superseded,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Not a proposal state."),
    };

    /// <summary>Reads a proposal's state from the wire, refusing one this build does not know.</summary>
    /// <param name="state">The wire value.</param>
    /// <returns>The state.</returns>
    /// <exception cref="InvalidOperationException">The broker sent a state this build does not know.</exception>
    /// <remarks>
    /// Refused rather than defaulted, as a message type is: a surface that showed an unknown state as a known one would
    /// be telling a person a proposal was waiting that had been decided, or the reverse.
    /// </remarks>
    private static ProposalState ProposalStateIn(Wire.ProposalState state) => state switch
    {
        Wire.ProposalState.Waiting => ProposalState.Waiting,
        Wire.ProposalState.Confirmed => ProposalState.Confirmed,
        Wire.ProposalState.Declined => ProposalState.Declined,
        Wire.ProposalState.Superseded => ProposalState.Superseded,
        _ => throw new InvalidOperationException(
            $"The broker sent a proposal state this build does not know ({state}). It speaks a different protocol."),
    };

    private static Outcome Outcome(Wire.Outcome outcome) => outcome switch
    {
        Wire.Outcome.Done => Core.Outcome.Done,
        Wire.Outcome.Answered => Core.Outcome.Answered,
        Wire.Outcome.Acknowledged => Core.Outcome.Acknowledged,
        Wire.Outcome.Blocked => Core.Outcome.Blocked,
        _ => Core.Outcome.Closed
    };

    private static BlockerKind Blocker(Wire.BlockerKind kind) => kind switch
    {
        Wire.BlockerKind.Conflict => BlockerKind.Conflict,
        Wire.BlockerKind.Permission => BlockerKind.Permission,
        _ => BlockerKind.MissingInformation
    };
}
