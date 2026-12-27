using System.Collections.Concurrent;
using Parley.Core;
using Parley.Store;

namespace Parley.Server;

/// <summary>Where an agent is and whether it runs, as its node says it.</summary>
/// <param name="Agent">The agent, by the name held here.</param>
/// <param name="Folder">Its folder in its machine's Agents registry.</param>
/// <param name="Running">Whether the node has a process of it, attached or not.</param>
/// <param name="Found">Whether the node has looked for the folder and found it; false says nothing.</param>
public sealed record AgentPlace(AgentName Agent, string Folder, bool Running, bool Found = false);

/// <content>A repository that moved, or is being moved (SPEC.md §14).</content>
public sealed partial class BrokerRuntime
{
    /// <summary>The longest folder a node's word is taken for. Windows allows 32,767 characters and everything else less.</summary>
    private const int LongestFolder = 32_767;

    /// <summary>Where each agent is, as the node joined for its machine last said.</summary>
    private readonly ConcurrentDictionary<AgentName, HeldPlace> _places = new();

    /// <summary>The moves that stand, as the store has them: loaded when the broker starts, and changed with each write.</summary>
    private readonly ConcurrentDictionary<AgentName, StoredMove> _moves = new();

    /// <summary>The question each move waits to have answered before its folder may be called free.</summary>
    /// <remarks>
    /// A start this broker asked for just before the move may still be on its way to the node, whose last word is then that nothing
    /// runs. The node does its commands in order, so once it has answered one sent after the start, its word counts the start too.
    /// </remarks>
    private readonly ConcurrentDictionary<AgentName, (JoinedNode Node, string Token)> _placesAsked = new();

    /// <summary>The last reading of each agent's folder that reached the store, by the node that made it.</summary>
    /// <remarks>Two readings come in two calls, which may land in the other order: the earlier one changes nothing then.</remarks>
    private readonly ConcurrentDictionary<AgentName, (JoinedNode Node, long Sequence)> _foldersRead = new();

    /// <summary>Records where a node's agents are, and ends each move whose agent is in another folder now.</summary>
    /// <param name="machine">The reporting node's machine.</param>
    /// <param name="sequence">When the node read them, against its other readings.</param>
    /// <param name="answers">The token of the question this answers, or empty.</param>
    /// <param name="places">What it said, under the names held here.</param>
    /// <param name="anyCase">Whether two folders that differ only in case are one on that machine: an agent enrolled again from the same
    /// folder typed another way has not moved.</param>
    /// <returns>Whether the node is joined, so its word was taken.</returns>
    public async Task<bool> PlacesReportedAsync(
        string machine, long sequence, string answers, IReadOnlyCollection<AgentPlace> places, bool anyCase = false)
    {
        ArgumentNullException.ThrowIfNull(places);

        if (!_nodes.TryGetValue(machine, out var reporter))
        {
            return false;
        }

        foreach (var place in places.Where(place =>
                     place.Agent.Machine == machine && place.Folder.Length is > 0 and <= LongestFolder))
        {
            var held = _places.AddOrUpdate(
                place.Agent,
                _ => new HeldPlace(reporter, sequence, place.Folder, place.Running, null),
                (_, was) => ReferenceEquals(was.Node, reporter) && was.Sequence > sequence
                    ? was
                    : new HeldPlace(
                        reporter, sequence, place.Folder, place.Running,
                        place.Running ? null : was.Running ? Clock.GetUtcNow() : was.Stopped));

            // There now, whatever a run of the node before this one found: the next time it goes is the first.
            if (place.Found)
            {
                _ = await FolderReadAsync(place.Agent, null, reporter, sequence, CancellationToken.None).ConfigureAwait(false);
            }

            if (held.Sequence == sequence
                && _moves.TryGetValue(place.Agent, out var move)
                && !WorkspacePath.SameRepository(move.From, place.Folder, anyCase))
            {
                _ = await EndMoveAsync(place.Agent, "its repository was moved, and work or mail is waiting for it").ConfigureAwait(false);
            }
        }

        if (answers.Length > 0)
        {
            foreach (var asked in _placesAsked.Where(asked => asked.Value.Token == answers))
            {
                _ = _placesAsked.TryRemove(asked);
            }
        }

        // It may have left meanwhile, and its release swept the table before this landed.
        if (!_nodes.TryGetValue(machine, out var still) || !ReferenceEquals(still, reporter))
        {
            ForgetPlacesOf(reporter);

            return false;
        }

        return true;
    }

    /// <summary>The folder an agent's node has it in, or null when no node joined now has said.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The folder.</returns>
    public string? PlaceOf(AgentName agent) => _places.TryGetValue(agent, out var place) ? place.Folder : null;

    /// <summary>The move of an agent's repository that stands, and what it waits for.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The move, or null when none stands.</returns>
    public AgentMove? Move(AgentName agent)
    {
        if (!_moves.TryGetValue(agent, out var move))
        {
            return null;
        }

        var place = _places.GetValueOrDefault(agent);

        return new AgentMove(
            move.Started, SetupProblem.Create(SetupProblemKind.FolderMissing, move.From).Path, StepOf(agent, place), place?.Stopped)
        {
            StaysStopped = move.StaysStopped,
        };
    }

    /// <summary>Whether an agent's node is joined and does not start it for this project, with no session of it attached.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>False while that can't be told: no node, or one whose sessions may still be connecting again.</returns>
    /// <remarks>It left the project on its machine (<c>parley enroll --leave</c>), and its row stays until a person retires it.</remarks>
    public bool NotStartedHere(AgentName agent) =>
        !PersonSeat.Is(agent)
        && !Facilitation.Is(agent)
        && SessionsFor(agent) == 0
        && _nodes.TryGetValue(agent.Machine, out var node)
        && !node.Can(agent, IdentityOf(agent))
        && !MayBeReattaching(node);

    /// <summary>Ends each move of an agent that its machine no longer starts for this project.</summary>
    /// <remarks>Its node never says again where such an agent is, so nothing else would end it (review, lens 3 run 10 on 2269f9f0).</remarks>
    private async Task EndMovesLeftBehindAsync(JoinedNode node)
    {
        foreach (var agent in _moves.Keys.Where(agent => agent.Machine == node.Machine && !node.Can(agent, IdentityOf(agent))))
        {
            try
            {
                _ = await EndMoveAsync(agent, "it left this project while its repository was being moved").ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Asked again at the machine's next join. A join never fails for it.
            }
        }
    }

    // What a sender is told: a move and a restart of Parley end by themselves, and a stop is the person's to end.
    private WakeOutcome WhyHeld(AgentName agent) => HeldFor(agent) switch
    {
        HoldReason.Move => WakeOutcome.BeingMoved,
        HoldReason.Restart => WakeOutcome.Restarting,
        _ => WakeOutcome.Stopped,
    };

    /// <summary>Whether the hold an agent is under is to stop this session's process.</summary>
    /// <remarks>
    /// <b>A move's own hold stops only what works in the folder being moved.</b> Another project may have ended its part and started the
    /// agent in the new folder before this one's node says where it is now, which ends the move here too (review, lens 1 run 21 on 58fbf704).
    /// </remarks>
    private bool HoldStops(AttachedAgent session) =>
        session.StartedByParley
        && !(_moves.TryGetValue(session.Name, out var move)
            && !move.StaysStopped
            && session.Folder is { Length: > 0 } folder

            // In any case: a folder typed another way is the same one on most machines, and taken for another it would never be let go of.
            && !WorkspacePath.SameRepository(move.From, folder, anyCase: true));

    private MoveStep StepOf(AgentName agent, HeldPlace? place)
    {
        if (!_nodes.TryGetValue(agent.Machine, out var node))
        {
            return MoveStep.NoNode;
        }

        var attached = _attached.TryGetValue(agent.Value, out var sessions) && !sessions.IsEmpty;

        // The process first: its end is Parley's to bring about, and a session the person opened beside it is asked for after.
        if ((attached && sessions.Any(static session => session.StartedByParley))
            || place is { Running: true }
            || TurnRunningSince(agent) is not null)
        {
            return MoveStep.Stopping;
        }

        if (attached)
        {
            return Unsupervised(agent) ? MoveStep.LeftRunning : MoveStep.OpenOutside;
        }

        // Nobody has said where it is, though a node is joined: that node does not have this agent.
        if (place is null)
        {
            return MoveStep.NoNode;
        }

        // **Not safe while a session may only be on its way back**: one open in the folder reads as none until then.
        return _placesAsked.ContainsKey(agent) || !IsHeld(agent) || MayBeReattaching(node)
            ? MoveStep.Stopping
            : MoveStep.Safe;
    }

    /// <summary>Starts a move: holds the agent, kept through a start of the broker, and has its node stop it once its turn ends.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="from">The folder it is leaving.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>Whether it was started; false when one stands already, or there is no agent to move.</returns>
    internal async Task<bool> StartMoveAsync(AgentName agent, string from, CancellationToken cancellationToken)
    {
        // Marked in the same turn at the store as the write, as a hold is, so the two never tell different stories.
        var started = await UseConnectionAsync(
            async (connection, now, ct) =>
            {
                if (await new MovedFolderRepository(connection).BeginAsync(agent, from, now, ct).ConfigureAwait(false) is not { } begun)
                {
                    return false;
                }

                MarkHeld(agent, begun.StaysStopped ? HoldReason.Person : HoldReason.Move);
                _moves[agent] = begun;

                return true;
            },
            cancellationToken).ConfigureAwait(false);

        // Asked again by a person who presses it again, since a node may have left and come back between.
        if (_moves.ContainsKey(agent))
        {
            _ = RequestStop(agent, restart: false, "a person is moving its repository");

            if (_nodes.TryGetValue(agent.Machine, out var node))
            {
                AskWhereItIs(agent, node);
            }
        }

        return started;
    }

    private void AskWhereItIs(AgentName agent, JoinedNode node)
    {
        var token = Guid.NewGuid().ToString("N");
        _placesAsked[agent] = (node, token);

        if (!node.AskPlaces(token))
        {
            _ = _placesAsked.TryRemove(agent, out _);
        }
    }

    /// <summary>Ends a move, finished or cancelled: lifts the hold it made, and asks the agent to start if anything waits for it.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="because">Why it is started, for the node's log.</param>
    /// <returns>Whether one stood.</returns>
    /// <remarks>
    /// <para>Not cancelled with the caller, as a lift is not (<see cref="LiftedAsync"/>).</para>
    /// <para>
    /// <b>The start waits as a lapsed hold's does</b> (<see cref="WakeOnceReattachedAsync"/>): a node says where its agents are as it joins,
    /// and a session open in the new folder attaches after it, so one asked for at once put two sessions in one checkout (review, lens 1 run 10
    /// on 2269f9f0). It is owed in the store until it is asked for, through a machine that is away and a start of the broker too.
    /// </para>
    /// </remarks>
    internal async Task<bool> EndMoveAsync(AgentName agent, string because)
    {
        var spared = false;
        var (ended, stopped) = await UseConnectionAsync(
            async (connection, _, ct) =>
            {
                var outcome = await new MovedFolderRepository(connection).EndAsync(agent, ct).ConfigureAwait(false);

                // The hold first: without its move it would read as the person's, which stops the agent wherever it works.
                if (outcome is { Ended: true, Stopped: false })
                {
                    MarkHeld(agent, null);
                    _owed[agent.Value] = true;
                }

                spared = ForgetMove(agent);

                return outcome;
            },
            CancellationToken.None).ConfigureAwait(false);

        if (ended && !stopped)
        {
            NoteLiftedWhileUp(agent, spared);

            if ((!_nodes.TryGetValue(agent.Machine, out var node) || !MayBeReattaching(node)) && _owed.TryRemove(agent.Value, out _))
            {
                await PayOwedAsync(agent, because).ConfigureAwait(false);
            }

            // Not asked for yet. With no node the next join asks for it. One that has just joined has had its look already.
            if (_owed.ContainsKey(agent.Value) && _nodes.ContainsKey(agent.Machine))
            {
                ScheduleWake(agent.Machine, restart: false);
            }
        }

        return ended;
    }

    // A broker that has just started, or a connection that dropped, has the node again before the adapters (SPEC.md §11.1).
    private bool MayBeReattaching(JoinedNode node) => Clock.GetElapsedTime(node.Joined) < RestartWakeDelay;

    /// <summary>Forgets a move the store no longer has: the agent was let go, or purged.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>Whether its hold left the agent's process alone, which nobody has asked to stop either (<see cref="HoldStops"/>).</returns>
    internal bool ForgetMove(AgentName agent)
    {
        var spared = _attached.TryGetValue(agent.Value, out var sessions)
            && sessions.Any(static session => session.StartedByParley)
            && !sessions.Any(HoldStops)
            && !(_stopAsked.TryGetValue(agent.Value, out var asked) && IsCurrentLaunch(agent, asked.Launch));

        _ = _moves.TryRemove(agent, out _);
        _ = _placesAsked.TryRemove(agent, out _);

        return spared;
    }

    /// <summary>Records when an agent's folder was first found missing, or that it is there.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="problem">What its node read of its checkout, or null when nothing is wrong.</param>
    /// <param name="reader">The node's connection.</param>
    /// <param name="sequence">When the node read it, against its other readings.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>When that folder was first found missing, or null when it is not missing.</returns>
    private async Task<DateTimeOffset?> FolderReadAsync(
        AgentName agent, SetupProblem? problem, JoinedNode reader, long sequence, CancellationToken cancellationToken)
    {
        // Neither says anything of the folder, which was not looked at.
        if (problem is { Kind: SetupProblemKind.RegistryUnreadable or SetupProblemKind.FileHeld })
        {
            return null;
        }

        return await UseConnectionAsync(
            async (connection, now, ct) =>
            {
                // Asked and noted in the store's turn, which is one call's at a time.
                if (_foldersRead.TryGetValue(agent, out var last) && ReferenceEquals(last.Node, reader) && last.Sequence > sequence)
                {
                    return null;
                }

                _foldersRead[agent] = (reader, sequence);

                var folders = new MovedFolderRepository(connection);

                if (problem is { Kind: SetupProblemKind.FolderMissing })
                {
                    return await folders.MissingAsync(agent, problem.Path, now, ct).ConfigureAwait(false);
                }

                _ = await folders.FoundAsync(agent, ct).ConfigureAwait(false);

                return null;
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Takes a node's launch into account at once: its next word of where its agents are comes after.</summary>
    /// <remarks>
    /// That word is asked for while a move waits for it. The node says where its agents are when that changes, and a process that
    /// ended between two of its looks changed nothing it could see, so the agent would be said to be stopping for good.
    /// </remarks>
    private void PlaceRuns(AgentName agent, JoinedNode reporter, long sequence)
    {
        if (_places.TryGetValue(agent, out var was) && ReferenceEquals(was.Node, reporter) && was.Sequence <= sequence)
        {
            _ = _places.TryUpdate(agent, was with { Sequence = sequence, Running = true, Stopped = null }, was);
        }

        if (_moves.ContainsKey(agent))
        {
            AskWhereItIs(agent, reporter);
        }
    }

    /// <summary>Carries a move and a place to an agent's new name, as its hold is.</summary>
    private void RenameMove(AgentName from, AgentName to)
    {
        if (_places.TryRemove(from, out var place))
        {
            _places[to] = place;
        }

        if (_moves.TryRemove(from, out var move))
        {
            _moves[to] = move with { Agent = to };
        }

        if (_placesAsked.TryRemove(from, out var asked))
        {
            _placesAsked[to] = asked;
        }

        if (_foldersRead.TryRemove(from, out var read))
        {
            _foldersRead[to] = read;
        }
    }

    private void ForgetPlacesOf(JoinedNode node)
    {
        foreach (var place in _places.Where(entry => ReferenceEquals(entry.Value.Node, node)))
        {
            _ = _places.TryRemove(place);
        }

        foreach (var asked in _placesAsked.Where(entry => ReferenceEquals(entry.Value.Node, node)))
        {
            _ = _placesAsked.TryRemove(asked);
        }

        foreach (var read in _foldersRead.Where(entry => ReferenceEquals(entry.Value.Node, node)))
        {
            _ = _foldersRead.TryRemove(read);
        }
    }

    /// <param name="Node">The connection that said so, whose leaving ends the claim.</param>
    /// <param name="Sequence">When the node read it.</param>
    /// <param name="Folder">The agent's folder in its machine's Agents registry.</param>
    /// <param name="Running">Whether the node has a process of it.</param>
    /// <param name="Stopped">When this broker heard that process go, or null when it did not hear it.</param>
    private sealed record HeldPlace(JoinedNode Node, long Sequence, string Folder, bool Running, DateTimeOffset? Stopped);
}
