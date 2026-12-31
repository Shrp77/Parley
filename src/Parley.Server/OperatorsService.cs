using System.Globalization;
using Grpc.Core;
using Parley.Broker;
using Parley.Core;
using Wire = Parley.Transport;

namespace Parley.Server;

/// <summary>
/// The operator surface of SPEC.md §10.2, served over the transport.
/// </summary>
/// <remarks>
/// <para>
/// <b>A separate service from <see cref="AgentsService"/>, and that is the point.</b> An adapter binds
/// <c>Agents</c>, and <c>Agents</c> has no method that retires anybody or closes a conversation over its
/// participants.
/// </para>
/// <para>
/// <b>It is not authenticated, and nothing here pretends otherwise.</b> §16 records a hostile network as a
/// non-goal. The separation is about what an agent's adapter can be tricked into exposing to a model.
/// </para>
/// </remarks>
public sealed class OperatorsService : Wire.Operators.OperatorsBase
{
    private const int DefaultPageSize = 50;

    /// <summary>The most a listing returns however many were asked for.</summary>
    /// <remarks>The broker's number rather than the caller's: a bound the caller chooses is not a bound.</remarks>
    private const int MaximumPageSize = 200;

    private readonly BrokerRuntime _runtime;

    /// <summary>Creates the service over a runtime.</summary>
    /// <param name="runtime">The broker process's state.</param>
    /// <exception cref="ArgumentNullException"><paramref name="runtime"/> is null.</exception>
    public OperatorsService(BrokerRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        _runtime = runtime;
    }

    /// <summary>Refuses a conversation identifier that is blank, before anything opens the store.</summary>
    /// <param name="conversationId">What the caller sent.</param>
    /// <returns>The identifier, when there is one.</returns>
    /// <exception cref="RpcException">It is blank.</exception>
    /// <remarks>
    /// <para>
    /// <b>The guard lives here, not in a client.</b> A blank identifier reaching the repository
    /// throws, and a broker answering `Unknown: Exception was thrown by handler` says nothing an
    /// operator can act on and reads like a fault in the deployment. A rule enforced by whichever
    /// client happens to have it leaves with that client.
    /// </para>
    /// <para>
    /// Blank only, deliberately. The schema constrains the character set and refuses to store an
    /// identifier outside it, so one this rejected but storage would have accepted is a refusal the
    /// operator cannot act on; and one storage would have rejected can only ever match nothing,
    /// which the "no messages in '...'" answer already says clearly.
    /// </para>
    /// </remarks>
    private static string Identified(string conversationId) =>
        string.IsNullOrWhiteSpace(conversationId)
            ? throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                "A conversation identifier is required, and blank is not one."))
            : conversationId;

    /// <inheritdoc/>
    /// <remarks>
    /// Participants still attached are nudged afterwards, so a receiver working in a live session learns the
    /// work was ended without waiting for its next collection. Nobody is started for it: a closed Result is
    /// news about work that no longer needs doing, and buying a turn to deliver it would spend the person's
    /// money on the thing they just stopped.
    /// </remarks>
    public override async Task<Wire.DidItReply> ForceConclude(Wire.ForceConcludeRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason;

        var changed = await Console(
            (console, now, ct) => console.ForceConcludeAsync(Identified(request.ConversationId), reason, now, ct),
            context).ConfigureAwait(false);

        if (changed)
        {
            var exported = await Console(
                (console, _, ct) => console.ExportAsync(Identified(request.ConversationId), ct), context).ConfigureAwait(false);

            foreach (var told in exported.Messages
                         .Where(m => m.ResponderModel == Responder.Broker)
                         .Select(m => m.To)
                         .Distinct())
            {
                await _runtime.NudgeAsync(told, context.CancellationToken).ConfigureAwait(false);
            }
        }

        return new Wire.DidItReply { Changed = changed };
    }

    /// <inheritdoc/>
    public override async Task<Wire.SpinOffReply> SpinOff(Wire.SpinOffRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var refused = await Console(
            (console, now, ct) => console.SpinOffAsync(request.Parent, request.Child, now, ct),
            context).ConfigureAwait(false);

        return new Wire.SpinOffReply { Refused = refused ?? string.Empty };
    }

    /// <inheritdoc/>
    public override async Task<Wire.DidItReply> AbandonSpinOff(Wire.SpinOffRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var changed = await Console(
            (console, _, ct) => console.AbandonSpinOffAsync(request.Parent, request.Child, ct),
            context).ConfigureAwait(false);

        return new Wire.DidItReply { Changed = changed };
    }

    /// <inheritdoc/>
    public override async Task<Wire.PreviewMoveReply> PreviewMove(Wire.PreviewMoveRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var preview = await Console(
            (console, _, ct) => console.PreviewMoveAsync(request.Source, [.. request.Exchanges], ct),
            context).ConfigureAwait(false);

        var reply = new Wire.PreviewMoveReply { Refused = preview.Refused ?? string.Empty };

        reply.FilesStaying.AddRange(preview.FilesStaying);
        reply.Exchanges.AddRange(preview.Exchanges.Select(e => new Wire.MovePreviewExchange
        {
            ExchangeId = e.Id,
            Open = e.Open,
            Requester = e.Requester.Value,
            Receiver = e.Receiver.Value,
            Messages = e.Messages,
            FirstWords = e.FirstWords,
            AddedBecause = e.AddedBecause ?? string.Empty,
        }));

        return reply;
    }

    /// <inheritdoc/>
    /// <remarks>Nudges nobody, unlike every other operation that changes an agent's work: a move wakes no agent (§5.0).</remarks>
    public override async Task<Wire.MoveExchangesReply> MoveExchanges(Wire.MoveExchangesRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var moved = await Console(
            (console, now, ct) => console.MoveExchangesAsync(
                request.Source, request.Destination, request.NewConversation, [.. request.Exchanges], now, ct),
            context).ConfigureAwait(false);

        return new Wire.MoveExchangesReply
        {
            Refused = moved.Refused ?? string.Empty,
            Exchanges = moved.Exchanges,
            Messages = moved.Messages,
        };
    }

    /// <inheritdoc/>
    public override async Task<Wire.DidItReply> CloseRequest(Wire.CloseRequestRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason;

        var closed = await Console(
            (console, now, ct) => console.CloseRequestAsync(request.ExchangeId, reason, now, ct),
            context).ConfigureAwait(false);

        if (closed is not null)
        {
            await _runtime.NudgeAsync(closed.Requester, context.CancellationToken).ConfigureAwait(false);
            await _runtime.NudgeAsync(closed.Receiver, context.CancellationToken).ConfigureAwait(false);

            // Closing the person's last to-do is their yes, as Mark done is, so a poll may now wait only on silent voters.
            await _runtime.WakeSilentVotersOfAsync(closed.Id, context.CancellationToken).ConfigureAwait(false);
        }

        return new Wire.DidItReply { Changed = closed is not null };
    }

    /// <inheritdoc/>
    /// <remarks>Who is at work is read and the conversations are archived in one use of the store, so nothing is decided from an earlier read.</remarks>
    public override async Task<Wire.ArchiveReply> Archive(Wire.ArchiveRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var named = request.ConversationIds.Select(Identified).ToList();

        if (request.AllClosed ? named.Count > 0 : named.Count is 0 or > ArchiveChoice.MostNamed)
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                $"Name 1 to {ArchiveChoice.MostNamed} conversations to archive, or ask for every closed one and name none."));
        }

        var elsewhere = request.WorkingElsewhere.Select(Name).ToHashSet();

        var outcome = await Console(
            async (console, now, ct) => await console.ArchiveConversationsAsync(
                request.AllClosed ? null : named,
                await AgentsNowAsync(console, elsewhere, ct).ConfigureAwait(false),
                now,
                ct).ConfigureAwait(false),
            context).ConfigureAwait(false);

        var reply = new Wire.ArchiveReply
        {
            Archived = outcome.Archived,
            AgentOnly = outcome.AgentOnly,
            Unchanged = outcome.Unchanged,
        };

        reply.Left.AddRange(outcome.Left.Select(left => new Wire.ConversationLeft
        {
            ConversationId = left.Id,
            Agents = { left.Agents.Select(agent => agent.Value) },
        }));

        return reply;
    }

    /// <summary>Whether each agent of the project is at work, and on what, as the broker knows it now (SPEC.md §11.6).</summary>
    /// <param name="console">The console, whose store is held while this runs.</param>
    /// <param name="elsewhere">The agents another project says are in a turn.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Every registered agent.</returns>
    private async Task<IReadOnlyList<AgentAtWork>> AgentsNowAsync(
        OperatorConsole console, HashSet<AgentName> elsewhere, CancellationToken cancellationToken)
    {
        var rows = await console.DescribeRegistryAsync(cancellationToken).ConfigureAwait(false);

        // As a listing of agents that is read while the broker stops: a running agent would be taken for one at rest.
        RefuseWhileClosing();

        return
        [
            .. rows.Select(row => Live(row, null)).Select(row => AgentAtWork.Of(
                elsewhere.Contains(row.Name) ? AgentAtWork.WithTurnElsewhere(row, _runtime.Clock.GetUtcNow()) : row)),
        ];
    }

    /// <inheritdoc/>
    public override async Task<Wire.DidItReply> Unarchive(Wire.ConversationRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var changed = await Console(
            (console, now, ct) => console.SetConversationArchivedAsync(Identified(request.ConversationId), archived: false, now, ct),
            context).ConfigureAwait(false);

        return new Wire.DidItReply { Changed = changed };
    }

    /// <inheritdoc/>
    public override async Task<Wire.DestroyReply> Destroy(Wire.ConversationRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        // **Asked before anything is held**, unlike its siblings, which can ask inside the work
        // because the work is all they do. This one takes a hold over every file in the deployment
        // first, so a blank identifier reaching the guard further down would stop every download in
        // progress on its way to being refused.
        var conversationId = Identified(request.ConversationId);

        // Its files go with it (SPEC.md §14), once every download in progress has finished: the rows first, in the
        // destroy's own transaction, then the folder on disk — and only when the rows really went.
        var files = new FileWork(_runtime);

        using var held = await files.HoldEverythingAsync(context.CancellationToken).ConfigureAwait(false);

        var folder = await _runtime.UseConnectionAsync(
            (connection, _, ct) => new Parley.Store.SharedFileRepository(connection)
                .GetFolderAsync(conversationId, cancellationToken: ct),
            context.CancellationToken).ConfigureAwait(false);

        var outcome = await Console(
            (console, now, ct) => console.DestroyConversationAsync(conversationId, now, ct),
            context).ConfigureAwait(false);

        await DeleteFoldersWhoseRowsWentAsync(files, folder is null ? [] : [folder]).ConfigureAwait(false);

        var reply = new Wire.DestroyReply { Verdict = Conversions.Out(outcome.Verdict) };
        reply.Destroyed.AddRange(outcome.Destroyed.Select(t => new Wire.PurgeToll { Table = t.Table, Rows = t.Rows }));

        return reply;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// <b>This does not touch the registry.</b> It asks the node whose catalogue names the role to launch it;
    /// the launched adapter registers the one agent it attaches, by §12.3's ordinary route.
    /// </para>
    /// <para>
    /// A retired agent is not started: retirement means nothing is routed to it, and
    /// <c>reinstate</c> is the route that undoes it. An agent the registry does not hold is started, because
    /// nothing about it has been retired.
    /// </para>
    /// </remarks>
    public override async Task<Wire.StartReply> Start(Wire.StartRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var agent = Acted(request.Agent);

        var registry = await Console((console, _, ct) => console.DescribeRegistryAsync(ct), context)
            .ConfigureAwait(false);

        if (registry.FirstOrDefault(row => row.Name == agent) is { Status: AgentStatus.Retired })
        {
            return new Wire.StartReply { Changed = false };
        }

        // SPEC.md §14: a move ends by itself or by a cancel, never by a start in the folder being moved.
        if (_runtime.Move(agent) is not null)
        {
            throw new RpcException(new Status(
                StatusCode.FailedPrecondition,
                $"'{agent.Value}' is stopped while its repository is moved, so nothing starts it. Finish the move, or cancel it first."));
        }

        // Asked by whoever read another run's registry: an agent that outlived that broker may not have attached to this one yet,
        // so it reads as not running and a second process would start beside it (SPEC.md §11.7).
        if (!request.Anyway && request.BrokerRun.Length > 0 && !string.Equals(request.BrokerRun, _runtime.RunId, StringComparison.Ordinal))
        {
            throw new RpcException(new Status(
                StatusCode.FailedPrecondition,
                "The broker started again meanwhile, so nothing was asked. Look again in a few seconds, and then start it."));
        }

        RefuseWhileClosing();

        // Before any stop is looked at, because this passes none: only what waits is let through, and a stop took that back. Where
        // nothing waits any more, its work has gone on and needs no second start.
        if (request.Anyway)
        {
            return new Wire.StartReply { Changed = _runtime.LetThrough(agent) };
        }

        // **What the person asked for first, whatever becomes of the launch**: from here on it may be started again (SPEC.md §14).
        var lifted = await LiftAsync(agent, HoldReason.Person, context).ConfigureAwait(false)
            || await LiftAsync(agent, HoldReason.Restart, context).ConfigureAwait(false);

        if (request.EndStopOnly)
        {
            if (lifted)
            {
                await _runtime.LiftedAsync(agent, spared: false).ConfigureAwait(false);
            }

            return new Wire.StartReply { Changed = lifted, NoLongerStopped = lifted };
        }

        // A second process in one checkout is two models editing it (SPEC.md §11.7).
        if (_runtime.OpenOutside(agent))
        {
            if (lifted)
            {
                // The session goes on, and the next work for the agent starts it once that session has closed.
                await _runtime.LiftedAsync(agent, spared: false).ConfigureAwait(false);

                return new Wire.StartReply { Changed = true, NoLongerStopped = true };
            }

            throw new RpcException(new Status(
                StatusCode.FailedPrecondition,
                _runtime.Unsupervised(agent)
                    ? $"'{agent.Value}' is already running, left by a node that is gone, so starting another would put two " +
                      "models in one checkout. End that process with kill first, and the next work for it starts it again."
                    : $"'{agent.Value}' is already open outside Parley — somebody started it in an editor — so starting " +
                      "another would put two models in one checkout. Close that session first, or prompt it there."));
        }

        // Last, because the sessions read above are dropped as the broker stops.
        RefuseWhileClosing();

        var (started, setup) = await _runtime.StartForPersonAsync(
                agent,
                string.IsNullOrWhiteSpace(request.Because) ? "the person asked for it" : request.Because,
                context.CancellationToken)
            .ConfigureAwait(false);

        if (lifted)
        {
            await _runtime.SettleLiftAsync(agent, started).ConfigureAwait(false);
        }

        return new Wire.StartReply
        {
            Changed = started && setup is null,
            NoLongerStopped = lifted,
            SetupProblem = setup is null ? null : Conversions.Out(setup),
            MemoryWait = started && setup is null && _runtime.MemoryWait(agent) is { } wait ? Conversions.Out(wait) : null,
        };
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Recorded before the node is asked, so a turn that ends and a message that arrives in between both find the stop
    /// (SPEC.md §14). Asked again, with <c>now</c> or without, it is sent to the node again: the last way asked is how it ends.
    /// </remarks>
    public override Task<Wire.StopReply> Stop(Wire.StopRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);

        return HoldAsync(
            request.Agent,
            HoldReason.Person,
            (console, agent, now, ct) => console.StopAgentAsync(agent, now, ct),
            string.IsNullOrWhiteSpace(request.Because) ? "a person stopped it" : request.Because,
            request.Now,
            context);
    }

    /// <inheritdoc/>
    public override Task<Wire.StopReply> Hold(Wire.AgentRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);

        return HoldAsync(
            request.Agent,
            HoldReason.Restart,
            (console, agent, now, ct) => console.HoldAgentAsync(agent, now, _runtime.RunId, ct),
            "the broker is about to be restarted",
            now: false,
            context);
    }

    private async Task<Wire.StopReply> HoldAsync(
        string named,
        HoldReason reason,
        Func<OperatorConsole, AgentName, DateTimeOffset, CancellationToken, Task<bool>> record,
        string because,
        bool now,
        ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var agent = Acted(named);
        var registry = await Console((console, _, ct) => console.DescribeRegistryAsync(ct), context).ConfigureAwait(false);

        if (registry.All(row => row.Name != agent))
        {
            throw new RpcException(new Status(
                StatusCode.NotFound, $"Nothing has registered under '{agent.Value}', so there is nothing to stop."));
        }

        // Marked only when a row took the hold: one held already is marked already, and a row that went between the look
        // and the write (a purge) must not leave its name held with nothing stored to lift. Marked inside the same turn at the
        // store as the write, so a stop and a start that cross cannot leave the store saying one thing and the broker another.
        var changed = await Console(
            async (console, at, ct) =>
            {
                var took = await record(console, agent, at, ct).ConfigureAwait(false);

                if (took)
                {
                    _runtime.MarkHeld(agent, reason);
                }

                return took;
            },
            context).ConfigureAwait(false);

        // Lifted meanwhile by a call that crossed this one: the process is left to it.
        if (!_runtime.IsHeld(agent))
        {
            return new Wire.StopReply { Changed = changed, Process = "not_running" };
        }

        // A process a node that is gone left is not somebody's editor: said apart, so the person is told only Kill ends it.
        var process = _runtime.RequestStop(agent, restart: false, because, now) switch
        {
            StopOutcome.Sent => "stopping",
            StopOutcome.OpenOutside when _runtime.Unsupervised(agent) => "left_running",
            StopOutcome.OpenOutside => "open_outside",
            StopOutcome.NoNode => "no_node",
            _ => "not_running"
        };

        return new Wire.StopReply { Changed = changed, Process = process };
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Then the agent is asked to start if it owes open work, as after a restart, or if anything arrived for it while it was
    /// held, whose wake was declined (SPEC.md §14); one with nothing to do stays as it is until work arrives.
    /// </remarks>
    public override async Task<Wire.DidItReply> Release(Wire.AgentRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var agent = Acted(request.Agent);
        var changed = await LiftAsync(agent, HoldReason.Restart, context).ConfigureAwait(false);

        if (changed)
        {
            await _runtime.LiftedAsync(agent, spared: false).ConfigureAwait(false);
        }

        return new Wire.DidItReply { Changed = changed };
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <b>The last word on whether it still works is its node's</b>: the turn may end as this arrives. The node then says that it stopped it,
    /// and the agent is started again if anything waits for it, since it is no longer stopped.
    /// </remarks>
    public override async Task<Wire.DidItReply> CarryOn(Wire.AgentRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var agent = Acted(request.Agent);

        // One that has ended stays stopped: only Start brings it back.
        if (_runtime.SessionsFor(agent) == 0 && _runtime.TurnRunningSince(agent) is null)
        {
            return new Wire.DidItReply { Changed = false };
        }

        var changed = await LiftAsync(agent, HoldReason.Person, context).ConfigureAwait(false);

        // While its repository is moved it is still to be stopped, for that.
        if (changed && !_runtime.IsHeld(agent))
        {
            _runtime.TellCarryOn(agent);
            await _runtime.LiftedAsync(agent, spared: false).ConfigureAwait(false);
        }

        return new Wire.DidItReply { Changed = changed };
    }

    // Lifted in the same turn at the store as the write, for the reason HoldAsync marks there.
    private Task<bool> LiftAsync(AgentName agent, HoldReason reason, ServerCallContext context) =>
        Console(
            async (console, _, ct) =>
            {
                // A hold that is over is no hold, though it stays stored until the start it owes has been asked for (SPEC.md §14).
                // Lifted here, it would spend that start beside a process that has not attached again yet.
                if (_runtime.HeldFor(agent) != reason || !await console.LiftAgentAsync(agent, reason, ct).ConfigureAwait(false))
                {
                    return false;
                }

                _runtime.MarkHeld(agent, _runtime.Move(agent) is null ? null : HoldReason.Move);

                return true;
            },
            context);

    /// <inheritdoc/>
    /// <remarks>An agent that is not running is not started by this: that is <see cref="Start"/>.</remarks>
    public override async Task<Wire.StartReply> Restart(Wire.StopRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var agent = Acted(request.Agent);
        var because = string.IsNullOrWhiteSpace(request.Because) ? "the person asked for it" : request.Because;

        // SPEC.md §14: nothing starts a held agent, and a restart starts it again.
        if (_runtime.HeldFor(agent) is { } held)
        {
            throw new RpcException(new Status(
                StatusCode.FailedPrecondition,
                held is HoldReason.Move || _runtime.Move(agent) is not null
                    ? $"'{agent.Value}' is stopped while its repository is moved, so nothing starts it again. Finish the move, or cancel it first."
                    : held is HoldReason.Person
                        ? $"'{agent.Value}' is stopped, so there is nothing to restart. Start it instead."
                        : $"'{agent.Value}' is held while the broker is about to be restarted. Restart it after that, or start it."));
        }

        var (asked, setup) = await _runtime.RestartForPersonAsync(agent, because, request.Now, context.CancellationToken).ConfigureAwait(false);

        // Said, not silently left undone (SPEC.md §11.6).
        if (setup is not null)
        {
            return new Wire.StartReply { Changed = false, SetupProblem = Conversions.Out(setup) };
        }

        return asked switch
        {
            StopOutcome.Sent => new Wire.StartReply { Changed = true },
            StopOutcome.NotRunning => new Wire.StartReply { Changed = false },
            StopOutcome.OpenOutside => throw new RpcException(new Status(
                StatusCode.FailedPrecondition,
                // SPEC.md §11.7: a process a node started and a node that is gone still owns is not somebody's editor, and
                // blaming one who never opened it was the defect; the way to end it is kill.
                _runtime.Unsupervised(agent)
                    ? $"'{agent.Value}' is running, left by a node that is gone, so no node holds a process of it to stop. End "
                      + "it with kill, which ends only a process a node started."
                    : $"'{agent.Value}' is open outside Parley — somebody started it in an editor — so Parley holds no process "
                      + "of it to stop. Close it where it was opened.")),
            _ => throw new RpcException(new Status(
                StatusCode.FailedPrecondition,
                $"No node on '{agent.Machine}' can stop '{agent.Value}': its node is not connected, or does not list it "
                + "among what it can start. Run `parley up` on that machine, or restart the broker there.")),
        };
    }

    private void RefuseWhileClosing()
    {
        if (_runtime.Closing)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "This broker is stopping."));
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Does not wait for a turn: the process is one no node holds, so nothing can say when one ends (SPEC.md §11.1). What it
    /// was doing is lost, and the next work for the agent starts it again as any agent is started.
    /// </remarks>
    public override Task<Wire.DidItReply> Kill(Wire.StopRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var agent = Acted(request.Agent);
        var because = string.IsNullOrWhiteSpace(request.Because) ? "the person asked for it" : request.Because;

        return _runtime.RequestKill(agent, because) switch
        {
            KillOutcome.Sent => Task.FromResult(new Wire.DidItReply { Changed = true }),
            KillOutcome.NotLeftRunning => throw new RpcException(new Status(
                StatusCode.FailedPrecondition,
                $"'{agent.Value}' is not running as a process a node left behind, so there is nothing to end here. One "
                + "open in somebody's editor is theirs to close, and one a node supervises is stopped, not killed.")),
            KillOutcome.NoProcess => throw new RpcException(new Status(
                StatusCode.FailedPrecondition,
                $"'{agent.Value}' was left running by a node that is gone, but its adapter did not say which process hosts "
                + "it, so none can be named. End its `claude` or `agy` process by hand, or wait for it to finish.")),
            _ => throw new RpcException(new Status(
                StatusCode.FailedPrecondition,
                $"No node is joined for '{agent.Machine}', so nothing there can end the process of '{agent.Value}'. Run "
                + "`parley up` on that machine, or restart the broker there.")),
        };
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Refused where nothing could say that the folder is free (SPEC.md §14), since a person told nothing would move it under a running
    /// agent: the node of the agent's machine has not said where it is, or that folder is not there.
    /// </remarks>
    public override async Task<Wire.DidItReply> StartMove(Wire.AgentRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var agent = Acted(request.Agent);
        var registry = await Console((console, _, ct) => console.DescribeRegistryAsync(ct), context).ConfigureAwait(false);

        if (registry.FirstOrDefault(row => row.Name == agent) is not { } row)
        {
            throw new RpcException(new Status(
                StatusCode.NotFound, $"Nothing has registered under '{agent.Value}', so there is nothing to move."));
        }

        if (row.Status == AgentStatus.Retired)
        {
            throw new RpcException(new Status(
                StatusCode.FailedPrecondition, $"'{agent.Value}' is retired here, so nothing in this project starts it."));
        }

        if (_runtime.PlaceOf(agent) is not { } folder)
        {
            throw new RpcException(new Status(
                StatusCode.FailedPrecondition,
                _runtime.NotStartedHere(agent)
                    ? $"'{agent.Machine}' does not start '{agent.Value}' for this project, so nothing here can say when its folder is safe to move. "
                      + "Start the move in a project it works in. If it has left this one for good, retire it here."
                    : $"'{agent.Machine}' is not connected, or has not said yet where '{agent.Value}' is, so Parley can't say when its folder is safe "
                      + "to move. Run `parley up` there first."));
        }

        if (_runtime.Setup(agent) is { Kind: SetupProblemKind.FolderMissing })
        {
            throw new RpcException(new Status(
                StatusCode.FailedPrecondition,
                $"The folder of '{agent.Value}' is not where it was already. Run `parley enroll .` in the folder where it is now."));
        }

        return new Wire.DidItReply { Changed = await _runtime.StartMoveAsync(agent, folder, context.CancellationToken).ConfigureAwait(false) };
    }

    /// <inheritdoc/>
    public override async Task<Wire.DidItReply> CancelMove(Wire.AgentRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var agent = Acted(request.Agent);

        return new Wire.DidItReply
        {
            Changed = await _runtime.EndMoveAsync(agent, "a person cancelled the move of its repository, and work or mail is waiting for it")
                .ConfigureAwait(false),
        };
    }

    /// <inheritdoc/>
    public override async Task<Wire.DidItReply> Retire(Wire.AgentRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var agent = Acted(request.Agent);
        var changed = await Console((console, _, ct) => console.RetireAsync(agent, ct), context).ConfigureAwait(false);

        // A retired agent is started by nothing, so nothing will clear why its runner could not work.
        if (changed)
        {
            _runtime.MarkRetired(agent, retired: true);
            _runtime.ForgetProblem(agent);
            _runtime.ForgetWaiting(agent);

            // Nothing is left to move: its hold goes too, so that a reinstated agent is not found held by a move nobody sees.
            _ = await _runtime.EndMoveAsync(agent, "it was retired").ConfigureAwait(false);
        }

        return new Wire.DidItReply { Changed = changed };
    }

    /// <inheritdoc/>
    public override async Task<Wire.RecordOwnershipReply> RecordOwnership(
        Wire.RecordOwnershipRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var agent = Subject(request.Agent);

        // Zero and empty are how proto3 spells "not set", and both mean something here: a composed
        // line has no proposal to have a length and no conversation to name. Mapping them to null
        // rather than to 0 and "" is what keeps `proposed_length` a fact about an agent's message
        // rather than a number somebody's serialiser chose.
        var acceptance = new OwnershipAcceptance(
            request.Statement,
            Conversions.In(request.Source),
            request.ProposedLength > 0 ? request.ProposedLength : null,
            string.IsNullOrEmpty(request.ConversationId) ? null : request.ConversationId);

        // A person's line answers whatever Parley was still waiting on for this agent, so the question settles and its
        // conversation closes. Left alone it would stay waiting beside a line that already answers it, and the agent
        // could never be asked again. Both happen in one unit of work, so no automatic accept runs between them.
        var record = await _runtime.UseConsoleWithFacilitatorAsync(
            async (console, facilitator, parley, now, ct) =>
            {
                var recorded = await console.RecordOwnershipAsync(agent, acceptance, now, ct).ConfigureAwait(false);

                if (recorded.Recorded)
                {
                    _ = await facilitator.SettledByPersonAsync(parley, agent, now, cancellationToken: ct).ConfigureAwait(false);
                }

                return recorded;
            },
            context.CancellationToken).ConfigureAwait(false);

        return new Wire.RecordOwnershipReply
        {
            Recorded = record.Recorded,
            Problem = record.Problem ?? string.Empty,
            LiveStatement = record.LiveStatement ?? string.Empty,
            Pending = record.Pending
        };
    }

    /// <inheritdoc/>
    public override async Task<Wire.FacilitationReply> Facilitation(Wire.Empty request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var report = await _runtime.UseFacilitatorAsync(
            (facilitator, _, _, ct) => facilitator.ReportAsync(ct), context.CancellationToken).ConfigureAwait(false);

        var reply = new Wire.FacilitationReply { AutoAccept = report.AutoAccept };
        reply.Questions.AddRange(report.Questions.Select(Conversions.Out));

        return reply;
    }

    /// <inheritdoc/>
    public override async Task<Wire.SetAutoAcceptReply> SetAutoAccept(
        Wire.SetAutoAcceptRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var on = await _runtime.UseFacilitatorAsync(
            (facilitator, _, now, ct) => facilitator.SetAutoAcceptAsync(request.On, now, ct),
            context.CancellationToken).ConfigureAwait(false);

        return new Wire.SetAutoAcceptReply { On = on };
    }

    /// <inheritdoc/>
    public override async Task<Wire.FacilitationActionReply> AskAgain(Wire.AgentRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var agent = Name(request.Agent);

        var outcome = await _runtime.UseFacilitatorAsync(
            (facilitator, parley, now, ct) => facilitator.AskAgainAsync(parley, agent, now, ct),
            context.CancellationToken).ConfigureAwait(false);

        // Woken exactly as any Request's recipient is, through the same bounded path.
        if (outcome.Done)
        {
            await _runtime.NudgeAsync(agent, context.CancellationToken).ConfigureAwait(false);
            _ = _runtime.RequestAttentionForMail(agent, "a person asked Parley to ask it what it owns");
        }

        return Out(outcome);
    }

    /// <inheritdoc/>
    public override async Task<Wire.FacilitationActionReply> ReplyToAskedBack(
        Wire.ReplyToAskedBackRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var agent = Name(request.Agent);

        var outcome = await _runtime.UseFacilitatorAsync(
            (facilitator, parley, now, ct) => facilitator.ReplyAsync(parley, agent, request.Text, now, ct),
            context.CancellationToken).ConfigureAwait(false);

        if (outcome.Done)
        {
            await _runtime.NudgeAsync(agent, context.CancellationToken).ConfigureAwait(false);
            _ = _runtime.RequestAttentionForMail(agent, "a person replied to what it asked Parley");
        }

        return Out(outcome);
    }

    /// <inheritdoc/>
    public override async Task<Wire.FacilitationActionReply> DiscardAnswer(Wire.AgentRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var agent = Name(request.Agent);

        return Out(await _runtime.UseFacilitatorAsync(
            (facilitator, parley, now, ct) => facilitator.DiscardAsync(parley, agent, now, ct),
            context.CancellationToken).ConfigureAwait(false));
    }

    private static Wire.FacilitationActionReply Out(FacilitationAction outcome) =>
        new() { Done = outcome.Done, Problem = outcome.Problem ?? string.Empty };

    /// <inheritdoc/>
    public override async Task<Wire.DidItReply> Reinstate(Wire.AgentRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var agent = Acted(request.Agent);
        var changed = await Console((console, _, ct) => console.ReinstateAsync(agent, ct), context).ConfigureAwait(false);

        if (changed)
        {
            _runtime.MarkRetired(agent, retired: false);
        }

        return new Wire.DidItReply { Changed = changed };
    }

    /// <inheritdoc/>
    public override async Task<Wire.PurgeReply> Purge(Wire.AgentRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var agent = Acted(request.Agent);

        // Every conversation it took part in goes, and placing a file made it a participant, so its files go too
        // (SPEC.md §14). The folders are read before the purge, because afterwards nothing names them.
        var files = new FileWork(_runtime);

        using var held = await files.HoldEverythingAsync(context.CancellationToken).ConfigureAwait(false);

        // **Every recorded folder, before and after**, rather than the ones the purge would delete, read before it: a
        // Request joining the agent to a conversation that has files can land between the read and the purge, and that
        // conversation's folder was then left on disk with no row naming it, until whatever next swept the location.
        var before = await RecordedFoldersAsync(context.CancellationToken).ConfigureAwait(false);

        var outcome = await Console((console, _, ct) => console.PurgeAsync(agent, ct), context).ConfigureAwait(false);

        // A hold is a column of the row. When the row has gone the hold has gone, and an agent registered later under the
        // same name must not find itself held with nothing on any surface to lift.
        // Not cancelled, like the folders below: the rows have gone whatever the caller does since.
        var remains = await _runtime.UseConnectionAsync(
            (connection, _, ct) => new OperatorConsole(connection).DescribeRegistryAsync(ct), CancellationToken.None).ConfigureAwait(false);

        if (remains.All(row => row.Name != agent))
        {
            _runtime.MarkHeld(agent, null);
            _runtime.MarkRetired(agent, retired: false);

            // Nor why it could not work, which would otherwise be shown for a new agent of that name.
            _runtime.ForgetProblem(agent);
            _runtime.ForgetSetup(agent);
            _runtime.ForgetWaiting(agent);
            _runtime.ForgetLinkedWork(agent);
            _ = _runtime.ForgetMove(agent);
        }

        // Not cancelled from here: the rows have gone, so their folders go whatever the caller does.
        var after = await RecordedFoldersAsync(CancellationToken.None).ConfigureAwait(false);
        var folders = before.Except(after, StringComparer.Ordinal).ToList();

        await DeleteFoldersWhoseRowsWentAsync(files, folders).ConfigureAwait(false);

        var reply = new Wire.PurgeReply { Verdict = Conversions.Out(outcome.Verdict) };
        reply.Destroyed.AddRange(outcome.Destroyed.Select(t => new Wire.PurgeToll { Table = t.Table, Rows = t.Rows }));

        return reply;
    }

    /// <summary>The most bytes of background tasks' words one registry reply carries (<see cref="TaskWordBudget"/>).</summary>
    /// <remarks>A quarter of gRPC's default limit, so the rest of every row always fits beside it.</remarks>
    internal const int MostTaskWordBytes = 1024 * 1024;

    /// <inheritdoc/>
    public override async Task<Wire.RegistryReply> DescribeRegistry(Wire.Empty request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var rows = await Console((console, _, ct) => console.DescribeRegistryAsync(ct), context).ConfigureAwait(false);

        // **Each agent's turn standing, from what its node reported** (SPEC.md §10.2, §11.6): whether a turn is
        // running from the broker's memory, how the last one ended from `invocations`. On this read only — the agent
        // roster carries none of it.
        var latest = (await _runtime.UseConnectionAsync(
                (connection, _, ct) => new Parley.Store.InvocationRepository(connection).LatestTurnsAsync(ct),
                context.CancellationToken).ConfigureAwait(false))
            .ToDictionary(turn => turn.Agent);

        var reply = new Wire.RegistryReply { BrokerRun = _runtime.RunId };
        var words = new TaskWordBudget(MostTaskWordBytes);

        reply.Rows.AddRange(rows.Select(row => Live(row, latest.GetValueOrDefault(row.Name))).Select(row => Conversions.Out(
            row with { Turns = row.Turns! with { Tasks = words.Spend(row.Turns.Named) } })));

        // After the rows, whose sessions are dropped as the broker stops: a running agent would be told as at rest.
        RefuseWhileClosing();

        return reply;
    }

    /// <summary>An agent's stored row with what the broker knows of it now.</summary>
    /// <param name="row">The row.</param>
    /// <param name="last">How its last turn ended, or null when that is not asked.</param>
    /// <returns>The row.</returns>
    private AgentRecord Live(AgentRecord row, Parley.Store.LatestTurn? last) => row with
    {
        // **Attached by the sessions open now, not the stored count.** A detach is not counted for a retired agent, nor for
        // one renamed as it left, so the count can stay raised with nothing attached until the broker's next start, and a
        // safe stop waited for that agent for ever (review, round 17 lens 1).
        Connected = _runtime.SessionsFor(row.Name) > 0,
        Presence = AgentLiveness.Read(
            row.Name, _runtime.Nodes.Contains(row.Name.Machine), _runtime.SessionsFor(row.Name) > 0),
        Turns = _runtime.Standing(row.Name, last),
        OpenOutside = _runtime.OpenOutside(row.Name),
        Unsupervised = _runtime.Unsupervised(row.Name),

        // **Held as the broker honours it** (SPEC.md §14): a hold that lapsed at this start stays stored until the
        // start it owes has been asked for, and it is not a hold meanwhile, so it is not shown as one.
        HeldUtc = _runtime.IsHeld(row.Name) ? row.HeldUtc : null,
        HeldFor = _runtime.HeldFor(row.Name),
        Move = _runtime.Move(row.Name),
        NotStartedHere = _runtime.NotStartedHere(row.Name),

        // Where its machine has it now, which is ahead of the store once it was moved and has not attached since. A session
        // that is attached works where it said.
        Workspace = _runtime.SessionsFor(row.Name) > 0
            ? row.Workspace ?? _runtime.PlaceOf(row.Name)
            : _runtime.PlaceOf(row.Name) ?? row.Workspace,
    };

    /// <inheritdoc/>
    public override async Task<Wire.RefusalsReply> DescribeRefusals(Wire.Empty request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var refusals = await Console((console, _, ct) => console.DescribeRefusalsAsync(ct), context)
            .ConfigureAwait(false);

        var reply = new Wire.RefusalsReply();
        reply.Refusals.AddRange(refusals.Select(r => new Wire.SizeRefusal
        {
            Agent = r.Agent.Value,
            Type = Conversions.Out(r.Type),
            Refusals = r.Refusals,
            Worst = r.Worst,
            Total = r.Total,
            Cap = r.Cap,
            LastUtc = Conversions.Stamp(r.LastUtc)
        }));

        return reply;
    }

    /// <inheritdoc/>
    public override async Task<Wire.MessageLengthsReply> DescribeMessageLengths(Wire.Empty request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var report = await Console((console, _, ct) => console.DescribeMessageLengthsAsync(ct), context)
            .ConfigureAwait(false);

        static Wire.MessageLengthGroup Group(MessageLengthGroup group) => new()
        {
            Name = group.Name,
            Messages = group.Messages,
            Median = group.Median,
            Longest = group.Longest,
            OverSoftLimit = group.OverSoftLimit
        };

        var reply = new Wire.MessageLengthsReply { Overall = Group(report.Overall) };
        reply.ByType.AddRange(report.ByType.Select(Group));
        reply.ByPosition.AddRange(report.ByPosition.Select(Group));
        reply.ByAgent.AddRange(report.ByAgent.Select(a => new Wire.AgentMessageLengths
        {
            Agent = a.Agent.Value,
            Sent = a.Sent,
            Received = a.Received,
            Longest = a.Longest,
            OverSoftLimit = a.OverSoftLimit
        }));

        return reply;
    }

    /// <inheritdoc/>
    public override async Task<Wire.ClarificationsReply> DescribeClarifications(Wire.Empty request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var report = await Console((console, _, ct) => console.DescribeClarificationsAsync(ct), context)
            .ConfigureAwait(false);

        var reply = new Wire.ClarificationsReply
        {
            ExchangesAtCap = report.ExchangesAtCap,
            LowestCapInForce = report.LowestCapInForce,
            HighestCapInForce = report.HighestCapInForce,
            Results = report.Results,
            ResultsWithMixedOutcomes = report.ResultsWithMixedOutcomes
        };

        reply.Distribution.AddRange(report.Distribution.Select(b => new Wire.ClarifyDepthBucket
        {
            Depth = b.Depth,
            Exchanges = b.Exchanges
        }));

        return reply;
    }

    /// <inheritdoc/>
    public override async Task<Wire.ResultsReply> DescribeResults(Wire.Empty request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var report = await Console((console, _, ct) => console.DescribeResultsAsync(ct), context).ConfigureAwait(false);

        var reply = new Wire.ResultsReply();

        reply.Outcomes.AddRange(report.Outcomes.Select(o => new Wire.OutcomeCount
        {
            Agent = o.Agent,
            ResponderModel = o.ResponderModel,
            Outcome = Conversions.Out(o.Outcome),
            Items = o.Items
        }));

        reply.Blockers.AddRange(report.Blockers.Select(b => new Wire.BlockerCount
        {
            Agent = b.Agent,
            Kind = Conversions.Out(b.Kind),
            Items = b.Items
        }));

        reply.Sources.AddRange(report.Sources.Select(s => new Wire.SourceCount
        {
            Agent = s.Agent,
            Source = s.Source,
            Items = s.Items
        }));

        reply.Closures.AddRange(report.Closures.Select(c => new Wire.ClosureCount
        {
            Agent = c.Agent,
            ByConsensus = c.ByConsensus,
            ByPerson = c.ByPerson
        }));

        return reply;
    }

    /// <inheritdoc/>
    public override async Task<Wire.DescribeMemoryReply> DescribeMemory(Wire.DescribeMemoryRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        const int Hour = 60, Day = 24 * Hour;

        var report = await _runtime.DescribeMemoryAsync(
            request.Machine,
            TimeSpan.FromMinutes(request.Minutes <= 0 ? Hour : Math.Min(request.Minutes, Day)),
            context.CancellationToken).ConfigureAwait(false);

        return new Wire.DescribeMemoryReply { Answered = report is not null, Report = report };
    }

    /// <inheritdoc/>
    public override async Task<Wire.ForgetMemoryReply> ForgetMemory(Wire.ForgetMemoryRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var forgot = await _runtime.ForgetMemoryAsync(
            request.Machine, request.Kind, request.Repository, context.CancellationToken).ConfigureAwait(false);

        return new Wire.ForgetMemoryReply { Answered = forgot is not null, Forgot = forgot ?? false };
    }

    /// <inheritdoc/>
    public override async Task<Wire.FlagsReply> DescribeFlags(Wire.Empty request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var report = await Console((console, now, ct) => console.DescribeFlagsAsync(now, ct), context)
            .ConfigureAwait(false);

        var reply = new Wire.FlagsReply
        {
            BrokerCrashedUtc = _runtime.CrashedUtc is { } crashed ? Conversions.Stamp(crashed) : string.Empty,
        };

        reply.Flags.AddRange(report.Exchanges.Select(f => new Wire.FlagView
        {
            Kind = Conversions.Out(f.Kind),
            ExchangeId = f.ExchangeId,
            ConversationId = f.ConversationId,
            WaitingOn = f.WaitingOn.Value,
            Waiting = f.Waiting.Value,
            SinceUtc = Conversions.Stamp(f.SinceUtc)
        }));

        foreach (var cycle in report.Cycles)
        {
            var view = new Wire.CycleView
            {
                ExchangeId = cycle.ExchangeId,
                ConversationId = cycle.ConversationId,
                RecordedUtc = Conversions.Stamp(cycle.RecordedUtc)
            };

            view.Path.AddRange(cycle.Path.Select(a => a.Value));
            reply.Cycles.Add(view);
        }

        return reply;
    }

    /// <inheritdoc/>
    public override async Task<Wire.ExportReply> Export(Wire.ExportRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var exported = await Console(
            (console, _, ct) => console.ExportAsync(Identified(request.ConversationId), ct, request.LatestOnly), context)
            .ConfigureAwait(false);

        var reply = new Wire.ExportReply();

        if (exported.Destroyed is { } gone)
        {
            var record = new Wire.DestroyedConversation
            {
                ConversationId = gone.Id,
                DestroyedUtc = gone.DestroyedUtc.ToString("O", CultureInfo.InvariantCulture),
                Messages = gone.Messages
            };

            record.Participants.AddRange(gone.Participants.Select(a => a.Value));
            reply.Destroyed = record;
        }

        if (exported.Item is { } item)
        {
            reply.Item = Conversions.Out(item);
        }

        if (exported.Links is { } links)
        {
            reply.Parent = links.Parent ?? string.Empty;
            reply.ParentByMove = links.How == ConversationLinkKind.Move;
            reply.Children.AddRange(links.Children);
        }

        reply.Moves.AddRange((exported.Moves ?? []).Select(m =>
        {
            var move = new Wire.MoveRecord
            {
                Id = m.Id,
                Source = m.Source,
                Destination = m.Destination,
                MovedBy = m.MovedBy,
                MovedUtc = m.MovedUtc.ToString("O", CultureInfo.InvariantCulture),
                FirstMessage = m.FirstMessage ?? 0,
                Messages = m.Messages,
            };

            move.Exchanges.AddRange(m.Exchanges);

            return move;
        }));

        reply.SettledElsewhere.AddRange((exported.SettledElsewhere ?? []).Select(s => new Wire.SettledElsewhere
        {
            ExchangeId = s.Exchange,
            SettledBy = s.SettledBy,
            ConversationId = s.Conversation,
        }));

        reply.WroteElsewhere.AddRange((exported.WroteElsewhere ?? []).Select(w => new Wire.WroteElsewhere
        {
            Message = w.Message,
            AfterMessage = w.AfterMessage,
            From = w.From.Value,
            To = w.To.Value,
            ConversationId = w.Conversation,
        }));

        reply.Reads.AddRange((exported.Reads ?? []).Select(r => new Wire.HistoryReadRow
        {
            Reader = r.Reader.Value,
            ExchangeId = r.ExchangeId ?? 0,
            Words = r.Words ?? string.Empty,
            Matches = r.Matches ?? 0,
            CreatedUtc = r.CreatedUtc.ToString("O", CultureInfo.InvariantCulture),
            Count = r.Count,
        }));

        reply.Messages.AddRange(exported.Messages.Select(Conversions.Out));

        reply.Exchanges.AddRange(exported.Exchanges.Select(e => new Wire.ExchangeSnapshot
        {
            ExchangeId = e.ExchangeId,
            State = Conversions.Out(e.State),
            OpenedUtc = e.OpenedUtc.ToString("O", CultureInfo.InvariantCulture),
            ClosedUtc = e.ClosedUtc?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty,
            Outcome = Conversions.Out(e.Outcome),
            SettledBy = e.SettledBy ?? 0,
            RequestGroup = e.RequestGroup ?? string.Empty,
            Requester = e.Requester?.Value ?? string.Empty,
            HeldSteps = { e.HeldSteps }
        }));

        return reply;
    }

    /// <inheritdoc/>
    public override async Task<Wire.RoadmapsReply> Roadmaps(Wire.Empty request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var listed = await Console((console, _, ct) => console.ListRoadmapsAsync(ct), context).ConfigureAwait(false);

        var reply = new Wire.RoadmapsReply();
        reply.Roadmaps.AddRange(listed.Select(Conversions.Out));

        return reply;
    }

    /// <inheritdoc/>
    public override async Task<Wire.RoadmapsReply> ArchivedRoadmaps(Wire.Empty request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var listed = await Console((console, _, ct) => console.ListArchivedRoadmapsAsync(ct), context).ConfigureAwait(false);

        var reply = new Wire.RoadmapsReply();
        reply.Roadmaps.AddRange(listed.Select(Conversions.Out));

        return reply;
    }

    /// <inheritdoc/>
    public override async Task<Wire.RoadmapChangeReply> ArchiveRoadmap(
        Wire.RoadmapRevisionRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var change = await Console(
            (console, now, ct) => console.ArchiveRoadmapAsync(request.Id, request.Revision, now, ct), context)
            .ConfigureAwait(false);

        return Conversions.Out(change);
    }

    /// <inheritdoc/>
    public override async Task<Wire.RoadmapChangeReply> RestoreRoadmap(Wire.RoadmapRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var change = await Console((console, _, ct) => console.RestoreRoadmapAsync(request.Id, ct), context)
            .ConfigureAwait(false);

        return Conversions.Out(change);
    }

    /// <inheritdoc/>
    public override async Task<Wire.RoadmapChangeReply> DeleteRoadmap(
        Wire.DeleteRoadmapRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var change = await Console(
            (console, now, ct) => console.DeleteRoadmapAsync(request.Id, request.Revision, request.ConfirmTitle, now, ct),
            context).ConfigureAwait(false);

        return Conversions.Out(change);
    }

    /// <inheritdoc/>
    public override async Task<Wire.RoadmapReply> Roadmap(Wire.RoadmapRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var roadmap = await Console((console, _, ct) => console.GetRoadmapAsync(request.Id, ct), context)
            .ConfigureAwait(false);

        var reply = new Wire.RoadmapReply();

        if (roadmap is not null)
        {
            reply.Roadmap = Conversions.Out(roadmap);
        }

        return reply;
    }

    /// <inheritdoc/>
    public override async Task<Wire.CoordinatorReply> Coordinator(Wire.CoordinatorRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var coordinator = await Console((console, _, ct) => console.CoordinatorAsync(ct), context).ConfigureAwait(false);

        return new Wire.CoordinatorReply { Agent = coordinator?.Value ?? string.Empty };
    }

    /// <inheritdoc/>
    public override async Task<Wire.SetCoordinatorReply> SetCoordinator(Wire.SetCoordinatorRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        AgentName? agent = string.IsNullOrEmpty(request.Agent) ? null : Name(request.Agent);

        var refused = await Console((console, now, ct) => console.SetCoordinatorAsync(agent, now, ct), context)
            .ConfigureAwait(false);

        return new Wire.SetCoordinatorReply
        {
            Refused = refused switch
            {
                Parley.Store.CoordinatorRefusal.NotRegistered => "not_registered",
                Parley.Store.CoordinatorRefusal.Retired => "retired",
                Parley.Store.CoordinatorRefusal.Person => "person",
                Parley.Store.CoordinatorRefusal.Facilitator => "facilitator",
                _ => string.Empty,
            },
        };
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Only the person's own Requests in that conversation are what the check asked: the store reads them, so a surface
    /// cannot make a check wait on, or quote, anything else.
    /// </remarks>
    public override async Task<Wire.RoadmapCheckReply> BeginRoadmapCheck(Wire.BeginRoadmapCheckRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var conversation = CheckConversation(request.ConversationId);
        var opening = string.IsNullOrEmpty(request.Opening) ? null : request.Opening;

        var (refusal, merges) = await Console(
            (console, now, ct) => console.BeginRoadmapCheckAsync(conversation, request.RoadmapId, request.Merge, opening, now, ct),
            context).ConfigureAwait(false);

        await _runtime.WakeForMergesAsync(merges, context.CancellationToken).ConfigureAwait(false);

        var reply = await CheckReplyAsync(conversation, context).ConfigureAwait(false);

        reply.Refused = refusal switch
        {
            Parley.Store.CheckRecordRefusal.AlreadyRecorded => "That conversation already holds a roadmap check.",
            Parley.Store.CheckRecordRefusal.NoSuchRoadmap => "There is no such roadmap in this project.",
            Parley.Store.CheckRecordRefusal.RoadmapArchived => "That roadmap is archived. Restore it first.",
            Parley.Store.CheckRecordRefusal.NothingAsked => "Nobody was asked in that conversation, so there is no check to record.",
            Parley.Store.CheckRecordRefusal.Opening => "A check merged by the coordinator needs the words to send, and one that is not, none.",
            _ => string.Empty,
        };

        if (merges is [var sent, ..])
        {
            reply.SentExchange = sent.ExchangeId;
        }

        return reply;
    }

    /// <inheritdoc/>
    public override async Task<Wire.RoadmapCheckReply> MergeCheckNow(Wire.RoadmapCheckRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var conversation = CheckConversation(request.ConversationId);

        var attempt = await Console(
            (console, now, ct) => console.MergeCheckNowAsync(conversation, now, ct),
            context).ConfigureAwait(false);

        if (attempt.Sent is { } sent)
        {
            await _runtime.WakeForMergesAsync([sent], context.CancellationToken).ConfigureAwait(false);
        }

        var reply = await CheckReplyAsync(conversation, context).ConfigureAwait(false);

        reply.Refused = attempt.Refusal ?? Parley.Core.RoadmapCheck.Sentence(attempt.Problem) ?? string.Empty;
        reply.SentExchange = attempt.Sent?.ExchangeId ?? 0;

        return reply;
    }

    /// <inheritdoc/>
    public override async Task<Wire.RoadmapCheckReply> RoadmapCheck(Wire.RoadmapCheckRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        return await CheckReplyAsync(CheckConversation(request.ConversationId), context).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public override async Task<Wire.RoadmapChecksReply> RoadmapChecks(Wire.RoadmapChecksRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var checks = await Console((console, _, ct) => console.RoadmapChecksAsync(request.RoadmapId, ct), context).ConfigureAwait(false);

        var reply = new Wire.RoadmapChecksReply();
        reply.Checks.AddRange(checks.Select(Reply));

        return reply;
    }

    private async Task<Wire.RoadmapCheckReply> CheckReplyAsync(string conversation, ServerCallContext context)
    {
        var check = await Console((console, _, ct) => console.RoadmapCheckAsync(conversation, ct), context).ConfigureAwait(false);

        return check is null ? new Wire.RoadmapCheckReply { Found = false } : Reply(check);
    }

    private static Wire.RoadmapCheckReply Reply(Parley.Core.RoadmapCheck check)
    {
        var reply = new Wire.RoadmapCheckReply
        {
            Found = true,
            ConversationId = check.ConversationId,
            RoadmapId = check.RoadmapId,
            Merge = check.Merge,
            MergedExchange = check.MergedExchange ?? 0,
            Problem = Parley.Core.RoadmapCheck.Word(check.Problem) ?? string.Empty,
        };

        reply.Asked.AddRange(check.Asked.Select(agent => agent.Value));
        reply.WaitingOn.AddRange(check.WaitingOn.Select(agent => agent.Value));

        return reply;
    }

    private static string CheckConversation(string value) =>
        string.IsNullOrEmpty(value)
            ? throw new RpcException(new Status(StatusCode.InvalidArgument, "A roadmap check is named by its conversation."))
            : value;

    /// <inheritdoc/>
    public override async Task<Wire.ProposalsReply> Proposals(Wire.ProposalsRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var state = Conversions.In(request.State);

        // As headings when asked, since a list is read on every refresh and roadmap text has no bound (SPEC.md §10.2
        // `proposals`).
        var listed = request.Headings
            ? await Console((console, _, ct) => console.ListProposalHeadingsAsync(state, ct), context).ConfigureAwait(false)
            : await Console((console, _, ct) => console.ListProposalsAsync(state, ct), context).ConfigureAwait(false);

        var reply = new Wire.ProposalsReply();
        reply.Proposals.AddRange(listed.Select(Conversions.Out));

        return reply;
    }

    /// <inheritdoc/>
    public override async Task<Wire.ProposalsReply> Proposal(Wire.ProposalRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        // One proposal whole, in whatever state, or none: what a surface reads when the person opens one (§10.2 `proposal`).
        var one = await Console((console, _, ct) => console.GetProposalAsync(request.Id, ct), context).ConfigureAwait(false);

        var reply = new Wire.ProposalsReply();

        if (one is not null)
        {
            reply.Proposals.Add(Conversions.Out(one));
        }

        return reply;
    }

    /// <inheritdoc/>
    public override async Task<Wire.ProposalCountReply> ProposalCount(Wire.ProposalsRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var state = Conversions.In(request.State);
        var count = await Console((console, _, ct) => console.CountProposalsAsync(state, ct), context).ConfigureAwait(false);

        return new Wire.ProposalCountReply { Count = count };
    }

    /// <inheritdoc/>
    public override async Task<Wire.RoadmapChangeReply> ConfirmProposal(
        Wire.ConfirmProposalRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var content = Conversions.In(request.Content ?? new Wire.RoadmapContent());
        long? target = request.TargetRoadmap == 0 ? null : request.TargetRoadmap;

        // Zero on the wire is none named, which the store refuses for a revision (SPEC.md §10.2).
        int? revision = target is null || request.TargetRevision <= 0 ? null : request.TargetRevision;

        var change = await Console(
            (console, now, ct) => console.ConfirmProposalAsync(request.Id, content, target, now, ct, revision), context)
            .ConfigureAwait(false);

        return Conversions.Out(change);
    }

    /// <inheritdoc/>
    public override async Task<Wire.RoadmapChangeReply> DeclineProposal(
        Wire.ProposalRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var change = await Console((console, now, ct) => console.DeclineProposalAsync(request.Id, now, ct), context)
            .ConfigureAwait(false);

        return Conversions.Out(change);
    }

    /// <inheritdoc/>
    public override async Task<Wire.RoadmapChangeReply> EditRoadmap(
        Wire.EditRoadmapRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var content = Conversions.In(request.Content ?? new Wire.RoadmapContent());

        var change = await Console(
            (console, now, ct) => console.EditRoadmapAsync(request.Id, request.Revision, content, now, ct), context)
            .ConfigureAwait(false);

        return Conversions.Out(change);
    }

    /// <inheritdoc/>
    public override async Task<Wire.LocateExchangeReply> LocateExchange(Wire.LocateExchangeRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var conversation = await Console(
            (console, _, ct) => console.LocateExchangeAsync(request.ExchangeId, ct), context).ConfigureAwait(false);

        return new Wire.LocateExchangeReply { ConversationId = conversation ?? string.Empty };
    }

    /// <inheritdoc/>
    public override async Task<Wire.FindReply> Find(Wire.FindRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var ask = new FindAsk(request.ExchangeId == 0 ? null : request.ExchangeId, request.Words, request.Before, request.Brief);
        FindPage page;

        try
        {
            page = await Console((console, _, ct) => console.FindAsync(ask, ct), context).ConfigureAwait(false);
        }
        catch (ArgumentException refused)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, refused.Message, refused));
        }
        catch (Microsoft.Data.Sqlite.SqliteException stopped)
            when (stopped.SqliteErrorCode == 9 && context.CancellationToken.IsCancellationRequested)
        {
            // The scan was interrupted because whoever asked went away: a new word was typed, or the page was left.
            throw new RpcException(new Status(StatusCode.Cancelled, "The search was given up.", stopped));
        }

        return new Wire.FindReply
        {
            Lines = { page.Lines.Select(line => new Wire.FoundLine
            {
                ExchangeId = line.ExchangeId,
                MessageId = line.MessageId,
                ConversationId = line.ConversationId,
                From = line.From.Value,
                To = line.To.Value,
                AtUtc = line.AtUtc.ToString("O", CultureInfo.InvariantCulture),
                Snippet = line.Snippet,
                State = line.State == ExchangeState.Open ? Wire.ExchangeState.Open : Wire.ExchangeState.Closed,
                Outcome = Conversions.Out(line.Outcome),
                SettledBy = line.SettledBy ?? 0,
                WaitsOnPerson = line.WaitsOnPerson,
                Archived = line.Archived,
            }) },
            Conversations = { page.Conversations.Select(found => new Wire.FoundConversation
            {
                ConversationId = found.Id,
                Participants = { found.Participants.Select(agent => agent.Value) },
                AtUtc = found.AtUtc.ToString("O", CultureInfo.InvariantCulture),
                WaitsOnPerson = found.WaitsOnPerson,
                HasOpenExchange = found.HasOpenExchange,
                Archived = found.Archived,
            }) },
            ConversationsNotShown = page.ConversationsNotShown,
            NextBefore = page.NextBefore,
            ReadBackToUtc = page.ReadBackToUtc?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty,
        };
    }

    /// <inheritdoc/>
    public override async Task<Wire.WaitingReply> DescribeWaiting(Wire.Empty request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var edges = await Console((console, _, ct) => console.DescribeWaitingAsync(ct), context).ConfigureAwait(false);

        var reply = new Wire.WaitingReply();
        reply.Edges.AddRange(edges.Select(e => new Wire.WaitingEdge
        {
            Waiter = e.Waiter.Value,
            WaitedOn = e.WaitedOn.Value,
            ExchangeId = e.ExchangeId
        }));

        return reply;
    }

    /// <inheritdoc/>
    public override Task<Wire.ImplementsReply> Implements(Wire.Empty request, ServerCallContext context)
    {
        var reply = new Wire.ImplementsReply
        {
            ProtocolVersion = ProtocolVersion.Current,
            BrokerVersion = Compatibility.VersionOf(typeof(OperatorsService).Assembly),
        };

        reply.StoreProblems.AddRange(_runtime.StoreProblems);
        reply.Hosted.AddRange(_runtime.Hosted().Select(agent => new Wire.HostedAgent
        {
            Name = agent.Name.Value,
            Working = agent.Working,
            BackgroundTasks = agent.BackgroundTasks,
        }));

        return Task.FromResult(reply);
    }

    /// <inheritdoc/>
    public override async Task<Wire.ListConversationsReply> ListConversations(
        Wire.ListConversationsRequest request,
        ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var limit = request.PageSize <= 0 ? DefaultPageSize : Math.Min(request.PageSize, MaximumPageSize);

        AgentName? participant = null;

        if (!string.IsNullOrEmpty(request.Participant))
        {
            if (!AgentName.TryCreate(request.Participant, out var named))
            {
                throw new RpcException(new Status(
                    StatusCode.InvalidArgument,
                    $"'{request.Participant}' is not an agent name, so it cannot narrow this list. Ask again " +
                    "without it to see everything."));
            }

            participant = named;
        }

        // The instant and the identifier at it, because the order breaks ties on the identifier and a resume
        // on the instant alone would skip conversations sharing one.
        var resumeAt = request.PageToken.Split(' ', 2);

        var elsewhere = request.WorkingElsewhere.Select(Name).ToHashSet();

        // Read once for the whole listing, and never once a row (SPEC.md §11.6).
        var work = await Console(
            async (console, _, ct) => await console.DescribeWorkAsync(
                await AgentsNowAsync(console, elsewhere, ct).ConfigureAwait(false), ct).ConfigureAwait(false),
            context).ConfigureAwait(false);

        var among = request.OnlyWorkedOn ? work.Working.Keys.ToList() : null;

        var summaries = await Console(
            (console, _, ct) => console.ListConversationsAsync(
                participant, Parse(request.SinceUtc), Parse(request.UntilUtc), limit, Parse(resumeAt[0]),
                resumeAt.Length > 1 ? resumeAt[1] : null, request.IncludeArchived, request.OmitAgentOnly, among, ct),
            context).ConfigureAwait(false);

        var omitted = request.IncludeArchived && !request.OmitAgentOnly
            ? ConversationsOmitted.None
            : await Console(
                (console, _, ct) => console.CountOmittedConversationsAsync(
                    participant, Parse(request.SinceUtc), Parse(request.UntilUtc), request.IncludeArchived, request.OmitAgentOnly, among, ct),
                context).ConfigureAwait(false);

        var reply = new Wire.ListConversationsReply
        {
            ArchivedOmitted = omitted.Archived,
            AgentOnlyOmitted = omitted.AgentOnly,
            OpenOmitted = omitted.Open
        };

        foreach (var summary in summaries)
        {
            var row = new Wire.ConversationSummary
            {
                ConversationId = summary.Id,
                Messages = summary.Messages,
                FirstActivityUtc = summary.FirstActivityUtc.ToString("O", CultureInfo.InvariantCulture),
                LastActivityUtc = summary.LastActivityUtc.ToString("O", CultureInfo.InvariantCulture),
                HasOpenExchange = summary.HasOpenExchange,
                Archived = summary.Archived,
                Parent = summary.Parent ?? string.Empty,
                Closed = summary.Closed,
                LastClosedUtc = summary.LastClosedUtc?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty,
                Working = { (work.Working.GetValueOrDefault(summary.Id) ?? []).Select(agent => agent.Value) },
                WaitsOnPerson = work.WaitingOnPerson.Contains(summary.Id)
            };

            if (summary.Item is { } item)
            {
                row.Item = Conversions.Out(item);
            }

            row.Participants.AddRange(summary.Participants.Select(a => a.Value));
            reply.Conversations.Add(row);
        }

        reply.NextPageToken = summaries.Count < limit
            ? string.Empty
            : string.Create(CultureInfo.InvariantCulture, $"{summaries[^1].LastActivityUtc:O} {summaries[^1].Id}");

        return reply;
    }

    private static DateTimeOffset? Parse(string value) =>
        string.IsNullOrEmpty(value)
            ? null
            : DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
                ? parsed
                : null;

    /// <inheritdoc/>
    public override async Task<Wire.PruneReply> Prune(Wire.Empty request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var result = await Console((console, now, ct) => console.PruneAsync(_runtime.Retention, now, ct), context)
            .ConfigureAwait(false);

        return new Wire.PruneReply
        {
            Removed = result.Removed,
            HeldByFloor = result.HeldByFloor,
            Contended = result.Contended,
            Capped = result.Capped,
            IdleSeconds = (long)(result.Applied?.IdlePeriod.TotalSeconds ?? 0),
            MaxAgeSeconds = (long)(result.Applied?.MaximumAge.TotalSeconds ?? 0)
        };
    }

    /// <inheritdoc/>
    /// <remarks>
    /// As the person, which is why this is here and not on <c>Agents</c>: an agent places only as itself (SPEC.md §10.2).
    /// </remarks>
    public override Task PlacePersonsFile(
        IAsyncStreamReader<Wire.PlaceFileFrame> requestStream,
        IServerStreamWriter<Wire.PlaceFileAnswer> responseStream,
        ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(requestStream);
        ArgumentNullException.ThrowIfNull(responseStream);
        ArgumentNullException.ThrowIfNull(context);

        return new FileWork(_runtime).PlaceAsPersonAsync(requestStream, responseStream, context.CancellationToken);
    }

    /// <inheritdoc/>
    public override Task<Wire.FilesReply> ListSharedFiles(Wire.ListFilesRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        return new FileWork(_runtime).ListAsync(request, forOperator: true, context.CancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Any placer's, which is why this is here and not on <c>Agents</c>: an agent removes only what it placed.
    /// </remarks>
    public override Task<Wire.RemoveFilesReply> RemoveFiles(Wire.RemoveFilesRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        return new FileWork(_runtime).RemoveAsync(request, forOperator: true, context.CancellationToken);
    }

    /// <inheritdoc/>
    public override Task<Wire.PruneFilesReply> PruneFiles(Wire.Empty request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return new FileWork(_runtime).PruneAsync(context.CancellationToken);
    }

    /// <inheritdoc/>
    public override Task<Wire.FileLocationReply> DescribeFileLocation(Wire.FileLocationRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        return new FileWork(_runtime).DescribeAsync(request, context.CancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// As the person, which is why this is here and not on <c>Agents</c>: an agent's fetch is recorded, and the person
    /// viewing an image records nothing (SPEC.md §9.5).
    /// </remarks>
    public override Task ReadSharedFile(
        Wire.ReadSharedFileRequest request,
        IServerStreamWriter<Wire.FetchFileFrame> responseStream,
        ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(responseStream);
        ArgumentNullException.ThrowIfNull(context);

        return new FileWork(_runtime).ReadAsync(request, responseStream, context.CancellationToken);
    }

    /// <inheritdoc/>
    public override async Task<Wire.FileProblemsReply> ListFileProblems(
        Wire.ListFileProblemsRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var problems = await _runtime.UseConnectionAsync(
            (connection, _, ct) => new Parley.Store.FileProblemRepository(connection).ListAsync(request.IncludeDismissed, ct),
            context.CancellationToken).ConfigureAwait(false);

        var reply = new Wire.FileProblemsReply { Machine = MachineName.Current, QuarantinePath = _runtime.Files.Quarantine };
        reply.Problems.AddRange(problems.Select(Conversions.Out));

        return reply;
    }

    /// <inheritdoc/>
    public override async Task<Wire.DidItReply> DismissFileProblem(
        Wire.DismissFileProblemRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var dismissed = await _runtime.UseConnectionAsync(
            (connection, now, ct) => new Parley.Store.FileProblemRepository(connection).DismissAsync(request.Id, now, ct),
            context.CancellationToken).ConfigureAwait(false);

        return new Wire.DidItReply { Changed = dismissed };
    }

    private Task<List<string>> RecordedFoldersAsync(CancellationToken cancellationToken) =>
        _runtime.UseConnectionAsync(
            async (connection, _, ct) => (await new Parley.Store.SharedFileRepository(connection)
                    .GetFoldersAsync(cancellationToken: ct).ConfigureAwait(false))
                .Select(f => f.Folder)
                .ToList(),
            cancellationToken);

    /// <summary>Deletes the folders on disk of conversations whose rows are gone.</summary>
    /// <param name="files">The file operations.</param>
    /// <param name="folders">The folders as they were recorded before the delete.</param>
    /// <returns>A task that completes when they are deleted.</returns>
    /// <remarks>
    /// <para>
    /// Checked against the store rather than assumed from the outcome, so a destroy or purge that deleted nothing —
    /// no such conversation, no such agent — can never take a folder that still belongs to one.
    /// </para>
    /// <para>
    /// **Never cancelled**, because it runs after the rows have gone: a call given up then would leave the folders on
    /// disk, deleted only by whatever next sweeps the location, though the operator was told their files went.
    /// </para>
    /// </remarks>
    private async Task DeleteFoldersWhoseRowsWentAsync(FileWork files, IReadOnlyList<string> folders)
    {
        if (folders.Count == 0)
        {
            return;
        }

        var gone = await _runtime.UseConnectionAsync(
            async (connection, _, ct) =>
            {
                var repository = new Parley.Store.SharedFileRepository(connection);
                var orphaned = new List<string>();

                foreach (var folder in folders)
                {
                    if (await repository.GetConversationForFolderAsync(folder, cancellationToken: ct).ConfigureAwait(false) is null)
                    {
                        orphaned.Add(folder);
                    }
                }

                return orphaned;
            },
            CancellationToken.None).ConfigureAwait(false);

        files.DeleteFolders(gone);
    }

    private Task<T> Console<T>(
        Func<OperatorConsole, DateTimeOffset, CancellationToken, Task<T>> work,
        ServerCallContext context) =>
        _runtime.UseConsoleAsync(work, context.CancellationToken);

    private static AgentName Name(string value) =>
        AgentName.TryCreate(value, out var name)
            ? name
            : throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                $"'{value}' is not an agent name. Names are role@machine (SPEC.md §4.1.1)."));

    /// <summary>Reads the agent an operator operation acts on, refusing the facilitator.</summary>
    /// <param name="value">The name given.</param>
    /// <returns>The name.</returns>
    /// <remarks>
    /// Retiring, reinstating, purging, starting and accepting a line for the facilitator are each
    /// meaningless or harmful: it is never withdrawn, runs on no node, takes no turn and owns nothing (SPEC.md §14).
    /// Storage refuses the withdrawals too, but as a constraint rather than a sentence a person can read.
    /// </remarks>
    private static AgentName Subject(string value)
    {
        var agent = Name(value);

        return Parley.Core.Facilitation.Is(agent) ? throw NotAnAgent() : agent;
    }

    /// <summary>An agent an operation acts on, refusing Parley and the person with a sentence each.</summary>
    /// <param name="value">The name on the wire.</param>
    /// <returns>The agent.</returns>
    /// <remarks>
    /// <b>The person is refused by name, with a sentence</b> (SPEC.md §10.2), so `retire`, `purge`, `start` and
    /// `reinstate` give one answer to one fact rather than a raw constraint or a silent no-op.
    /// </remarks>
    private static AgentName Acted(string value)
    {
        var agent = Subject(value);

        return PersonSeat.Is(agent)
            ? throw new RpcException(new Status(
                StatusCode.FailedPrecondition,
                $"'{agent.Value}' is the person's seat. A person is asked, never started, retired or purged — " +
                "there is nothing to do to it."))
            : agent;
    }

    /// <summary>What an operator operation on an agent says when it is given the facilitator.</summary>
    /// <returns>The refusal.</returns>
    private static RpcException NotAnAgent() =>
        new(new Status(
            StatusCode.FailedPrecondition,
            "That is Parley, the project's own participant. It is not an agent: it runs nowhere, is never retired or " +
            "purged, and owns nothing, so there is nothing to do to it."));
}
