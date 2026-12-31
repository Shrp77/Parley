using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Grpc.Core;
using Grpc.Net.Client;
using Parley.Client.Views;
using Parley.Configuration;
using Parley.Core;
using Parley.Headless;
using Parley.Setup;
using Wire = Parley.Transport;

namespace Parley.Cli;

/// <summary>
/// Runs this machine's node: the process of SPEC.md §4 that says the machine is here and starts
/// the agents on it.
/// </summary>
/// <remarks>
/// <para>
/// <b>It never touches the store.</b> The broker owns the store and knows what is waiting, so it
/// says so — and what this contributes is the two things only a process on this machine can, which
/// are being evidence the machine is up and being able to start something on it.
/// </para>
/// <para>
/// <b>It is not a relay.</b> §4 is explicit, and it shapes what is missing here: no message
/// passes through this process and no agent's words touch it. An agent it starts connects to the
/// broker itself, under its own identity, through its own adapter. This holds the pipes and
/// nothing else.
/// </para>
/// <para>
/// <b>The command line never leaves the machine.</b> What can be started here comes from
/// <see cref="NodeCatalogue"/> — a local file — and the broker is told only which roles, never
/// how. That keeps an executable command line out of a shared store, which is a smaller trusted
/// surface than any arrangement where it is in one, and it stays smaller as a deployment spreads.
/// </para>
/// </remarks>
public static class NodeCommand
{
    private const int Config = 78;         // EX_CONFIG
    private const int Unavailable = 69;    // EX_UNAVAILABLE

    /// <summary>How many times a rejoin the broker refused as a second node is asked again.</summary>
    private const int RejoinAttempts = 8;

    /// <summary>The first wait before asking again, lengthened by each refusal: about seven seconds in all.</summary>
    private static readonly TimeSpan RejoinPause = TimeSpan.FromMilliseconds(200);

    /// <summary>How long to let an agent finish its turn before giving up on it.</summary>
    private static readonly TimeSpan TurnTimeout = InvocationCommand.DefaultTimeout;

    /// <summary>How long to let an agent shut down cleanly.</summary>
    private static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Joins the broker and supervises this machine until stopped.
    /// </summary>
    /// <param name="channel">The connection to the broker.</param>
    /// <param name="endpoint">Where the broker is, for reporting.</param>
    /// <param name="catalogueFile">The file naming what this machine can start.</param>
    /// <param name="output">Where to report what it is doing.</param>
    /// <param name="cancellationToken">Stops the node.</param>
    /// <returns>The exit code.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="catalogueFile"/> is blank.</exception>
    /// <remarks>
    /// <para>
    /// The catalogue is named by the caller rather than found here. Program.cs resolves it once,
    /// through the same precedence every other setting uses, and a node that resolved it a second
    /// time would ignore <c>--node-config</c>.
    /// </para>
    /// <para>
    /// <b>The file is watched, and a change to it rejoins.</b> The roles a node can start are sent
    /// in the join request, and a role added to the file afterwards would otherwise never be
    /// announced — an agent enrolled under a running node would read as <c>startable</c> and could
    /// not be started (SPEC.md §17 question 13). So the roles are compared every
    /// <see cref="ServeCommand.WatchInterval"/> and a difference ends the stream and joins again
    /// with the new set.
    /// </para>
    /// <para>
    /// It lives here rather than in the serve watcher because the node is the thing that knows its
    /// own file, and <c>parley node</c> run on its own must behave the same as one hosted by
    /// <c>serve --with-node</c>. The gap between the two joins reads as <c>stranded</c> for under
    /// a second, which is honest: for that moment the machine is not connected. Resident agents
    /// are kept across it — they belong to the machine, not to the connection.
    /// </para>
    /// </remarks>
    /// <param name="project">
    /// The project this node serves, which decides which names it announces. Null accepts every claim, for a
    /// node with no project of its own.
    /// </param>
    /// <param name="residents">
    /// The agents this machine is running, shared with every other node in this process and keyed by
    /// identity, so one checkout is one process however many projects ask for it. Null makes its own, which
    /// is what a node running alone wants.
    /// </param>
    /// <param name="keepTrying">
    /// Whether a broker that cannot be reached is waited for rather than the end of this node, keeping every agent it is
    /// running. For an entry nobody is watching: a person who typed the command wants to be told. A broker that answers and
    /// refuses still ends it, because retrying cannot fix that, except that a second node may only be this machine's last
    /// connection, which clears.
    /// </param>
    /// <param name="onlyAt">
    /// The broker address this node joins <paramref name="project"/> at, when a person gave both (`up --project`
    /// with `--broker`), or when it is this machine's own project: only agents that are in it at that address are announced,
    /// and the others are named. Null for every other node.
    /// </param>
    /// <param name="ownAddress">
    /// Where this machine's own description of <paramref name="project"/> says its broker is, which an inclusion recording
    /// no address is reached at, when <paramref name="onlyAt"/> is given; null when this machine does not describe it.
    /// </param>
    /// <param name="waitForRegistry">
    /// Whether an unreadable registry at the start is waited for rather than the end of this node: true for a loop run
    /// unattended (each of <c>MachineNode</c>'s, which must never end for this reason); <paramref name="keepTrying"/> means
    /// the same.
    /// </param>
    public static async Task<int> RunAsync(
        GrpcChannel channel,
        string endpoint,
        string catalogueFile,
        TextWriter output,
        string? project = null,
        ConcurrentDictionary<AgentIdentity, ResidentAgent>? residents = null,
        CancellationToken cancellationToken = default,
        bool keepTrying = false,
        string? onlyAt = null,
        string? ownAddress = null,
        bool waitForRegistry = false)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogueFile);
        ArgumentNullException.ThrowIfNull(output);

        // **One rule for an unreadable registry at the start** (SPEC.md §4.1.2; review, rounds 6 and 7, PR #122). A node a
        // person typed without --keep-trying stops, saying which file and why. One that keeps trying, or runs unattended,
        // never ends for it: it says so once, offers nothing, and joins as soon as the file reads. Treated as empty, the node
        // joined saying "Can start: nothing"; stopped unconditionally, a loop restarted while the file was broken never came
        // back.
        if (!NodeCatalogue.TryReadFrom(catalogueFile, out var catalogue, out var unreadable))
        {
            if (!keepTrying && !waitForRegistry)
            {
                await output.WriteLineAsync(
                    $"This machine's Agents registry, {Inert.Line(catalogueFile)}, could not be read, so this node starts "
                    + $"nothing and stops: {Inert.Line(unreadable)} Fix the file and start it again.").ConfigureAwait(false);

                return Config;
            }

            await output.WriteLineAsync(
                $"This machine's Agents registry, {Inert.Line(catalogueFile)}, could not be read: {Inert.Line(unreadable)} "
                + "This node offers nothing until it reads, and joins then.").ConfigureAwait(false);

            do
            {
                await Task.Delay(ServeCommand.WatchInterval, cancellationToken).ConfigureAwait(false);
            }
            while (!NodeCatalogue.TryReadFrom(catalogueFile, out catalogue, out _));

            await output.WriteLineAsync($"{Inert.Line(catalogueFile)} reads again.").ConfigureAwait(false);
        }

        // A project joined at an address given: only the agents the registry reaches there (NodeCatalogue.OnlyAt), and the
        // rest named once, so a person can see why an agent of that project is not offered.
        if (onlyAt is not null && project is not null)
        {
            var elsewhere = catalogue.ElsewhereIn(project, onlyAt, ownAddress);

            if (elsewhere.Count > 0)
            {
                await output.WriteLineAsync(
                    $"Not offered at {Inert.Line(onlyAt)}, because this machine reaches {Inert.Line(project)} for them at "
                    + $"another address, or at none: {Inert.Line(string.Join(", ", elsewhere))}.").ConfigureAwait(false);
            }

            catalogue = catalogue.OnlyAt(project, onlyAt, ownAddress);
        }

        var nodes = new Wire.Nodes.NodesClient(channel);

        // **Handed in rather than made here, and keyed by identity.** One process hosts a node per
        // broker it joins, so a table shared and keyed by what a checkout *is* means two projects asking
        // for one checkout find one process.
        // **Whoever makes this table is whoever stops it.** The table is shared across every project one
        // process hosts, so sweeping it whenever any node loop returns would send away every agent on the
        // machine, including the ones still serving other projects: `serve` stops and restarts a project
        // whose store or endpoint changed, and `project remove` ends one outright. SPEC.md §11.1 says what
        // that costs — the process is what held everything each agent had learned.
        var ours = residents is null;

        residents ??= new ConcurrentDictionary<AgentIdentity, ResidentAgent>();

        // Turns run concurrently and each reports its own outcome, so more than one of them can
        // be writing at once. A TextWriter is not thread-safe, and the callers here supply whatever
        // they have — one passes Console.Out, which is synchronised, and one passes a writer that
        // may not be. Wrapping once at the entry point makes that not a question the callers have
        // to have got right.
        output = TextWriter.Synchronized(output);

        // A rejoin follows the end of this node's own stream at once, and the broker lets go of the old join only when
        // it notices that end. Until it does, the rejoin reads as a second node and is refused: wait and ask again,
        // a bounded number of times, rather than end the node over its own shadow. A first join is never retried,
        // because a refusal then is a real second node.
        var rejoin = false;
        var refusals = 0;
        var outages = 0;
        var secondNodeSaid = false;
        var outageSaid = false;

        // From 2 seconds, doubling to 30, for as long as it takes: nothing times out, and a machine that comes up before its
        // tunnel is an ordinary start. Said once for each spell, because a line every 30 seconds is a line nobody reads.
        async Task WaitOutAsync()
        {
            if (!outageSaid && !secondNodeSaid)
            {
                outageSaid = true;
                await output.WriteLineAsync($"No broker is answering at {endpoint}. Keeping this node's agents and trying again.")
                    .ConfigureAwait(false);
            }

            outages++;
            await Task.Delay(
                TimeSpan.FromSeconds(Math.Min(30, 2 * Math.Pow(2, Math.Min(outages - 1, 5)))),
                cancellationToken).ConfigureAwait(false);
        }

        try
        {
            var gate = MemoryGate.For(residents);
            gate.KeepLearntBeside(catalogueFile);

            if (gate.Learnt.Problem is { } unlearnt)
            {
                await output.WriteLineAsync($"  {unlearnt}").ConfigureAwait(false);
            }

            if (gate.Read() is null)
            {
                await output.WriteLineAsync("  This machine's memory cannot be read here, so nothing waits for it.").ConfigureAwait(false);
            }

            if (gate.Problem is { } problem)
            {
                await output.WriteLineAsync($"  {problem}").ConfigureAwait(false);
            }

            while (true)
            {
                var request = new Wire.JoinRequest
                {
                    Machine = NodeCatalogue.Machine,
                    Facts = Observe(),
                    ProtocolVersion = ProtocolVersion.Current,

                    // This node reports the turns it gives (SPEC.md §11.6), so its agents can be told working from stopped.
                    ReportsTurns = true,
                };

                // **What this node can start for this project, which this machine's Agents registry decides.**
                // Each entry names the agent and the projects it is included in (SPEC.md §4.1.2), and a name two
                // entries claim is announced by neither. A project joined at an address a person gave has already
                // been narrowed to the inclusions that record it (OnlyAt).
                var announceable = catalogue.Announceable(project);

                request.StartableRoles.AddRange(announceable.Names);
                request.StartableIdentities.AddRange(catalogue.StartableIn(project).Select(identity => identity.ToString()));

                // Two sources, and they are not the same question. `watching` stops the poll when
                // this attempt is over for any reason; `rejoining` is cancelled only by the poll,
                // to end a stream whose announced roles have gone stale. Collapsing them would
                // make a broker that hung up look like a catalogue that changed.
                using var watching = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                using var rejoining = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

                // Where this project's agents are and which run, told again only when that changes (SPEC.md §14).
                var places = new PlacesTold(new TurnReporter(nodes, request.Machine, output), project);

                // The repositories this broker has a part in, which are all it is told of (SPEC.md §11.6).
                HashSet<string> Included() => catalogue.NamesIn(project).Values.ToHashSet(StringComparer.Ordinal);

                async Task AskRoomAsync(Wire.AskRoom asked)
                {
                    var reporter = new TurnReporter(nodes, request.Machine, output);
                    var turn = new Wire.GiveTurn { Agent = asked.Agent, Identity = asked.Identity };

                    // A session a person opened is not this node's to give a turn: it asks again when it likes. One may be open beside
                    // the process this node runs, so the token it was started with says which of the two asks.
                    var asker = Holding(catalogue, project, turn, residents);
                    var ours = asker is not null && TurnReporter.Current(asker, asked.LaunchToken);
                    var wait = await MemoryGate.For(residents).AskRoomAsync(
                        asked.Agent, project,
                        () => ours
                            ? TurnAsync(turn, catalogue, project, residents, output, cancellationToken, reporter, catalogueFile, RoomPrompt)
                            : Task.CompletedTask,
                        TellWait(asked.Agent), output, cancellationToken,

                        // This process alone was told to wait: one started after it never asked.
                        ours ? () => asker!.IsAlive : null, opened: !ours, helper: asked.SubAgent,
                        kind: CommandKind.Known(asked.Kind), process: ours ? asker!.ProcessId : 0).ConfigureAwait(false);

                    await reporter.AnswerRoomAsync(asked.Token, wait, ours).ConfigureAwait(false);
                }

                Func<Parley.Core.MemoryWait?, long, Task> TellWait(string agent) =>
                    (wait, sequence) => new TurnReporter(nodes, request.Machine, output).MemoryAsync(agent, wait, sequence);


                // **Read for each telling, never the registry this loop joined with**: that one is kept until the names change, so
                // after an earlier move it still has the folder the agent was in then, which would end a move that stands. For a bounded
                // time, as at a start (SPEC.md §11.6): this loop waits for it, and every agent's starts and stops wait for this loop.
                async Task<NodeCatalogue?> ReadWholeAsync() => await SetupsOf(residents).RegistryAsync(catalogueFile).ConfigureAwait(false);

                async Task<NodeCatalogue?> ReadNowAsync() =>
                    await ReadWholeAsync().ConfigureAwait(false) is not { } read ? null
                    : onlyAt is not null && project is not null ? read.OnlyAt(project, onlyAt, ownAddress)
                    : read;

                var watcher = WatchAsync(
                    catalogueFile, project, announceable.Names, output, rejoining, watching.Token, onlyAt, ownAddress,
                    (now, staying) => Task.WhenAll(
                        ReplaceMovedAsync(
                            now, project, residents, output, cancellationToken,
                            new TurnReporter(nodes, request.Machine, output), catalogueFile),

                        // Told on the next join when this one is about to end: a place can end a move, and the start asked for then would
                        // go down with this stream, which nothing asks again.
                        staying ? TellPlacesAsync(places, now, residents, string.Empty, watching.Token) : Task.CompletedTask,
                        LookForFoldersAsync(now, project, residents, output, catalogueFile, watching.Token)));
                var refused = false;
                var lost = false;

                // This attempt's place on the board every node loop sharing the table can read (TellJoinedAsync).
                var seat = new object();

                try
                {
                    using var stream = nodes.Join(request, cancellationToken: rejoining.Token);

                    await foreach (var command in stream.ResponseStream
                        .ReadAllAsync(rejoining.Token).ConfigureAwait(false))
                    {
                        switch (command.CommandCase)
                        {
                            case Wire.NodeCommand.CommandOneofCase.Joined:
                                refusals = 0;

                                // Before anything it asks for, and before a start another project's loop makes meanwhile.
                                Stops.GetOrCreateValue(residents).Speaks(
                                    project ?? string.Empty, cancellationToken, PlaceOf(onlyAt, ownAddress));
                                TakeStopped(
                                    command.Joined.Stopped, catalogue, project, residents, onlyAt, ownAddress, await ReadWholeAsync().ConfigureAwait(false));
                                await ReportJoinedAsync(
                                    command.Joined, catalogue, project, catalogueFile, endpoint, output,
                                    atAddress: onlyAt is not null && project is not null && !string.Equals(onlyAt, ownAddress, StringComparison.Ordinal))
                                    .ConfigureAwait(false);

                                // Before any command: a broker that restarted must know these are Parley's when they
                                // reattach (SPEC.md §11.7). Only what this project's catalogue starts: the table is the
                                // machine's, shared by every project this process hosts, and another project's agent
                                // under the same name would put its token here in place of this one's (lens 2 run 107).
                                //
                                // **Under the name this project gives it** (lens 2 run 108): one checkout is one process
                                // in every project that enrols it, under a name in each, and the process carries the
                                // name of whichever started it.
                                var named = catalogue.NamesIn(project);
                                var joined = new TurnReporter(nodes, request.Machine, output);

                                secondNodeSaid = false;

                                outages = 0;

                                if (outageSaid)
                                {
                                    outageSaid = false;
                                    await output.WriteLineAsync($"The broker at {endpoint} is answering again. Rejoined.")
                                        .ConfigureAwait(false);
                                }

                                // And from now on told of every launch any loop sharing the table makes of what this
                                // project starts (lens 1 run 107). **Seated before the table is read** (lens 1 run 109):
                                // a launch puts its process in the table and then reads the board, so a launch between
                                // this read and a later seat would reach neither. Both orders at once only report twice.
                                Boards.GetOrCreateValue(residents).Join(seat, joined, named);

                                await joined
                                    .ReannounceAsync(residents
                                        .Where(pair => named.ContainsKey(pair.Key))
                                        .Select(pair => (pair.Key, pair.Value, named[pair.Key]))
                                        .ToList())
                                    .ConfigureAwait(false);

                                await AnnounceSetupsAsync(residents, named, project, request.Machine, joined)
                                    .ConfigureAwait(false);
                                places.Joined = true;
                                await TellPlacesAsync(places, await ReadNowAsync().ConfigureAwait(false), residents, string.Empty, cancellationToken)
                                    .ConfigureAwait(false);
                                break;

                            case Wire.NodeCommand.CommandOneofCase.Places:
                                await TellPlacesAsync(places, await ReadNowAsync().ConfigureAwait(false), residents, command.Places.Token, cancellationToken)
                                    .ConfigureAwait(false);
                                break;

                            case Wire.NodeCommand.CommandOneofCase.AskRoom:
                                await AskRoomAsync(command.AskRoom).ConfigureAwait(false);
                                break;

                            // Beside the commands and not in their way: it lists every process, and a start must not wait for that.
                            case Wire.NodeCommand.CommandOneofCase.TellMemory:
                                var asks = command.TellMemory;
                                _ = Task.Run(
                                    () => new TurnReporter(nodes, request.Machine, output).AnswerMemoryAsync(
                                        asks.Token,
                                        MemoryGate.For(residents).Report(
                                            TimeSpan.FromMinutes(asks.Minutes),
                                            [.. residents.Values.Where(agent => agent.IsAlive).Select(agent => agent.ProcessId)],
                                            project,
                                            Included())),
                                    cancellationToken);
                                break;

                            case Wire.NodeCommand.CommandOneofCase.ForgetMemory:
                                var drops = command.ForgetMemory;
                                var forgot = MemoryGate.For(residents).Forget(drops.Kind, drops.Repository, Included());
                                _ = Task.Run(
                                    () => new TurnReporter(nodes, request.Machine, output).AnswerForgetAsync(drops.Token, forgot),
                                    cancellationToken);
                                break;

                            case Wire.NodeCommand.CommandOneofCase.LetThrough:
                                await MemoryGate.For(residents).GoAnywayAsync(command.LetThrough.Agent, project, output)
                                    .ConfigureAwait(false);
                                break;

                            case Wire.NodeCommand.CommandOneofCase.Start:
                                var toStart = command.Start;

                                // The person's own takes the place of one put off by the stop it ends, though it may wait for memory itself.
                                if (toStart.Person)
                                {
                                    ReplaceDeclined(toStart, catalogue, project, residents);
                                }

                                await MemoryGate.For(residents).PassAsync(
                                    toStart.Agent, project, toStart.Person,
                                    () => StartAsync(toStart, catalogue, project, residents, output,
                                        cancellationToken, new TurnReporter(nodes, request.Machine, output), catalogueFile),
                                    TellWait(toStart.Agent), output, cancellationToken).ConfigureAwait(false);
                                break;

                            case Wire.NodeCommand.CommandOneofCase.Turn:
                                var toGive = command.Turn;

                                Task GiveAsync() => TurnAsync(
                                    toGive, catalogue, project, residents, output, cancellationToken,
                                    new TurnReporter(nodes, request.Machine, output), catalogueFile);

                                // Only for one of ours: a turn for any other agent does nothing, so nothing of it waits.
                                await (Holding(catalogue, project, toGive, residents) is not null
                                    ? MemoryGate.For(residents).PassAsync(
                                        toGive.Agent, project, toGive.Person, GiveAsync, TellWait(toGive.Agent), output, cancellationToken,

                                        // The broker asks again for a turn that a process did not live to take.
                                        () => Holding(catalogue, project, toGive, residents) is not null)
                                    : GiveAsync()).ConfigureAwait(false);
                                break;

                            case Wire.NodeCommand.CommandOneofCase.Stop:
                                await StopAsync(
                                    command.Stop, catalogue, project, residents, output, cancellationToken,
                                    new TurnReporter(nodes, request.Machine, output), catalogueFile)
                                    .ConfigureAwait(false);
                                break;

                            case Wire.NodeCommand.CommandOneofCase.Stopped:
                                TakeStopped(
                                    command.Stopped, catalogue, project, residents, onlyAt, ownAddress, await ReadWholeAsync().ConfigureAwait(false));
                                break;

                            case Wire.NodeCommand.CommandOneofCase.CarryOn:
                                await CarryOnAsync(command.CarryOn, catalogue, project, residents, output, cancellationToken).ConfigureAwait(false);
                                break;

                            case Wire.NodeCommand.CommandOneofCase.ForgetWaiting:
                                var forget = command.ForgetWaiting;

                                if (forget.OpenedOnly)
                                {
                                    if (MemoryGate.For(residents).RemoveOpened(forget.Agent, project))
                                    {
                                        await output.WriteLineAsync($"  {Inert.Line(forget.Agent)}: a command no longer waits for memory, because the session that asked has closed.")
                                            .ConfigureAwait(false);
                                    }

                                    break;
                                }

                                // What waits for one this node runs is a turn, and no second process.
                                if (forget.StartOnly && Holding(catalogue, project, new Wire.GiveTurn { Agent = forget.Agent }, residents) is not null)
                                {
                                    break;
                                }

                                if (ForgetDeclined(forget, catalogue, project, residents))
                                {
                                    await output.WriteLineAsync($"  {Inert.Line(forget.Agent)}: not started once its stop ends, because that start is not wanted now.")
                                        .ConfigureAwait(false);
                                }

                                if (MemoryGate.For(residents).Remove(forget.Agent, project, forget.StartOnly))
                                {
                                    await output.WriteLineAsync($"  {Inert.Line(forget.Agent)}: no longer waits for memory, because its start is not wanted now.")
                                        .ConfigureAwait(false);
                                }

                                break;

                            case Wire.NodeCommand.CommandOneofCase.Kill:
                                await KillAsync(command.Kill, residents, output).ConfigureAwait(false);
                                break;

                            default:
                                // A command this build does not know can only be a bug: the wire
                                // changes in step with the node. Named loudly and failed, but the
                                // loop goes on, so one bad command does not take a machine off the air.
                                await output.WriteLineAsync(
                                    $"ERROR: the broker sent a node command this build does not know "
                                    + $"({command.CommandCase}). That command failed; this is a bug.")
                                    .ConfigureAwait(false);
                                break;
                        }
                    }
                }
                catch (Exception ending) when (
                    Rejoinable(ending)
                    && rejoining.IsCancellationRequested
                    && !cancellationToken.IsCancellationRequested)
                {
                    // The catalogue changed under us. Not an error and not the end of the node.
                    //
                    // Both shapes are caught because cancelling a gRPC call does not reliably
                    // raise the cancellation: the stream reports it as an RpcException carrying
                    // Cancelled.
                }
                catch (RpcException failure) when (
                    failure.StatusCode == StatusCode.AlreadyExists && rejoin && refusals < RejoinAttempts)
                {
                    refused = true;
                }
                catch (RpcException failure) when (keepTrying && IsAnOutage(failure) && !cancellationToken.IsCancellationRequested)
                {
                    lost = true;
                }
                catch (RpcException failure) when (
                    keepTrying && failure.StatusCode == StatusCode.AlreadyExists && !cancellationToken.IsCancellationRequested)
                {
                    // A broker that has not noticed this machine's last connection die, which a reboot or a dead tunnel
                    // leaves behind for as long as it takes, reads exactly like a second node. Stopping for it would leave a
                    // machine nobody is watching with no node at all, so this waits and says so. A real second node keeps
                    // saying so too, in a log.
                    if (!secondNodeSaid)
                    {
                        secondNodeSaid = true;
                        await output.WriteLineAsync(Inert.Line(failure.Status.Detail)).ConfigureAwait(false);
                        await output.WriteLineAsync(
                            "If that is this machine's last connection, the broker lets go of it within a few minutes, so this keeps trying. If another node "
                            + "is running here, stop one of them.").ConfigureAwait(false);
                    }

                    lost = true;
                }
                finally
                {
                    Boards.GetOrCreateValue(residents).Leave(seat);

                    await watching.CancelAsync().ConfigureAwait(false);
                }

                if (refused)
                {
                    _ = await watcher.ConfigureAwait(false);
                    refusals++;
                    await Task.Delay(RejoinPause * refusals, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var changed = await watcher.ConfigureAwait(false);

                // A broker that ended the stream has gone away, to a node that was told to wait for one.
                if (lost || (changed is null && keepTrying && !cancellationToken.IsCancellationRequested))
                {
                    catalogue = changed ?? catalogue;
                    rejoin = true;
                    await WaitOutAsync().ConfigureAwait(false);
                    continue;
                }

                if (changed is null)
                {
                    // Either the person stopped this, or the broker ended the stream. Both mean
                    // the node is done; neither is a reason to reconnect in a loop.
                    break;
                }

                catalogue = changed;
                rejoin = true;

                await output.WriteLineAsync(
                    $"{catalogueFile} changed. Rejoining with: {Listed(catalogue.Announceable(project).Names)}")
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Ctrl+C, which is how this command is meant to end.
        }
        catch (RpcException failure) when (IsAnOutage(failure) && cancellationToken.IsCancellationRequested)
        {
            // **Ctrl+C, SIGTERM or SIGHUP, arriving as the node's stream ending.** The stream is cancelled from this side,
            // which gRPC reports as an RpcException rather than an OperationCanceledException: told as "the broker refused
            // that" and exit 74, a `systemctl stop` of `parley up` read as a failed stop (review, lens 1 run A on 6561e9ea).
            // A broker reached through a connection to another computer goes with it: the same signal ends its SSH.
        }
        catch (RpcException failure) when (failure.StatusCode == StatusCode.Unavailable)
        {
            if (!await Interruption.ArrivesAsync(Interruption.Late, cancellationToken).ConfigureAwait(false))
            {
                await output.WriteLineAsync(
                    Connections.ComputerAt(catalogueFile, endpoint) is { } there
                        ? $"Nothing answers from Parley on {there}. Check that {there} is on and can be reached, and that Parley runs there (`parley broker start`). "
                            + "Or have this node wait for it: `parley up --keep-trying`."
                        : $"No broker is listening at {endpoint}. Start one with `parley serve`.")
                    .ConfigureAwait(false);

                return Unavailable;
            }
        }
        catch (RpcException failure) when (failure.StatusCode is StatusCode.AlreadyExists or StatusCode.FailedPrecondition)
        {
            await output.WriteLineAsync(Inert.Line(failure.Status.Detail)).ConfigureAwait(false);
            return Config;
        }
        finally
        {
            // Only the table this call created. A caller that supplied one owns its lifetime and sweeps it
            // when the process ends, which is the one moment every agent on the machine should be sent away.
            if (ours)
            {
                await StopEveryoneAsync(residents, output).ConfigureAwait(false);
            }
        }

        return 0;
    }

    /// <summary>
    /// Watches the catalogue and asks for a rejoin when the roles in it change.
    /// </summary>
    /// <param name="catalogueFile">The file to watch.</param>
    /// <param name="project">The project this node serves, or null to accept every claim.</param>
    /// <param name="announced">The roles the current join announced.</param>
    /// <param name="output">Where to report a file it could not read.</param>
    /// <param name="rejoining">Cancelled to end the current stream when the roles have changed.</param>
    /// <param name="cancellationToken">Stops the watch.</param>
    /// <param name="onlyAt">The address a project was joined at by a person, whose view of the registry is kept, or null.</param>
    /// <param name="ownAddress">Where this machine's own description of the project says its broker is, or null.</param>
    /// <param name="looked">What else is done with the registry each time it is read, told whether this join goes on with it, or null.</param>
    /// <returns>The catalogue to rejoin with, or null when nothing asked for one.</returns>
    /// <remarks>
    /// <para>
    /// <b>The roles are compared, not the file's timestamp.</b> A catalogue rewritten with the same
    /// agents in it — reformatted, or its commands edited — changes nothing the broker was told,
    /// and rejoining for it would drop every attached agent to announce the same list again.
    /// </para>
    /// <para>
    /// <b>A file it cannot read keeps the previous roles.</b> Somebody half-way through saving
    /// leaves a moment of invalid JSON, and a node that dropped all its roles because it read
    /// during that moment is worse than one that lags a poll. It is said once per spell of
    /// unreadability rather than every two seconds, because a message repeating thirty times a
    /// minute is a message nobody reads.
    /// </para>
    /// </remarks>
    private static async Task<NodeCatalogue?> WatchAsync(
        string catalogueFile,
        string? project,
        IReadOnlyCollection<string> announced,
        TextWriter output,
        CancellationTokenSource rejoining,
        CancellationToken cancellationToken,
        string? onlyAt = null,
        string? ownAddress = null,
        Func<NodeCatalogue, bool, Task>? looked = null)
    {
        var complained = false;

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(ServeCommand.WatchInterval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }

            if (!NodeCatalogue.TryReadFrom(catalogueFile, out var next, out var problem))
            {
                if (!complained)
                {
                    await output.WriteLineAsync(
                        $"{catalogueFile} could not be read: {Inert.Line(problem)} " +
                        "Keeping the roles already announced.").ConfigureAwait(false);

                    complained = true;
                }

                continue;
            }

            complained = false;

            if (onlyAt is not null && project is not null)
            {
                next = next.OnlyAt(project, onlyAt, ownAddress);
            }

            // **Compared on what would be announced, not on what the file holds.** The catalogue is keyed
            // by identity and the names come from the repositories, so an entry repointed at a different
            // checkout changes nothing here and a repository renaming itself changes everything — which is
            // the comparison that actually decides whether the broker's picture is stale.
            var staying = next.Announceable(project).Names.Order(StringComparer.Ordinal)
                .SequenceEqual(announced.Order(StringComparer.Ordinal), StringComparer.Ordinal);

            if (looked is not null)
            {
                // Observed and not awaited: a rejoin never waits for it.
                _ = Observed(looked(next, staying));
            }

            if (staying)
            {
                continue;
            }

            await rejoining.CancelAsync().ConfigureAwait(false);

            return next;
        }

        return null;
    }

    /// <summary>Whether a failure says the broker could not be reached, rather than that it answered and refused.</summary>
    /// <param name="failure">The failure.</param>
    /// <returns><see langword="true"/> when trying again could help.</returns>
    /// <remarks>
    /// Named by the outages rather than by the refusals: a stopping broker has been seen to end a stream in several of
    /// these, and a code this does not name ends a node that nobody is watching, so what is named here is checked by a test
    /// that stops a real broker.
    /// </remarks>
    private static bool IsAnOutage(RpcException failure) =>
        failure.StatusCode is StatusCode.Unavailable
            or StatusCode.Cancelled
            or StatusCode.Internal
            or StatusCode.Unknown
            or StatusCode.DeadlineExceeded
            or StatusCode.Aborted;

    /// <summary>Whether an ended stream ended because this asked it to.</summary>
    /// <param name="ending">What came out of the stream.</param>
    /// <returns>Whether it is a cancellation rather than a failure.</returns>
    /// <remarks>
    /// The caller pairs this with a check that the rejoin was the thing cancelled, so a broker
    /// that itself cancelled a call is not mistaken for a catalogue that changed.
    /// </remarks>
    private static bool Rejoinable(Exception ending) =>
        ending is OperationCanceledException
        || ending is RpcException { StatusCode: StatusCode.Cancelled };

    /// <summary>The names a node offers, in a stable order, for a report.</summary>
    /// <param name="names">What it announced.</param>
    /// <returns>The names, or a phrase saying there are none.</returns>
    /// <remarks>
    /// Inert: a name is taken from a repository's launch configuration, which its agent can edit, and is not held to the name
    /// grammar there, so an escape sequence or a line separator in it forged a line of the node's log (review, lens 2 run C
    /// on fc26cb8a).
    /// </remarks>
    private static string Listed(IReadOnlyList<string> names) =>
        names.Count == 0 ? "nothing" : Inert.Line(string.Join(", ", names));

    /// <summary>Reports what the broker knows about this machine.</summary>
    /// <param name="joined">The acknowledgement.</param>
    /// <param name="catalogue">What this machine can start.</param>
    /// <param name="catalogueFile">The file it was read from, named when it turns out to be empty.</param>
    /// <param name="project">The project this node serves, or null to accept every claim.</param>
    /// <param name="endpoint">Where the broker is.</param>
    /// <param name="output">Where to report.</param>
    /// <param name="atAddress">Whether the project was joined at an address a person gave, so nothing offered means none reached there.</param>
    /// <returns>A task that completes when it has been reported.</returns>
    /// <remarks>
    /// <para>
    /// The reconciliation is the useful part: an agent registered to this machine that the
    /// catalogue cannot launch is a repository that moved, was renamed, or was never listed —
    /// and saying so at startup beats discovering it when a request to it sits uncollected and is
    /// flagged.
    /// </para>
    /// <para>
    /// <b>"nothing" names the file it read.</b> An absent catalogue and an empty one are both
    /// legitimate and produce the same word, so without the path the one failure this cannot
    /// otherwise distinguish — a supervisor started somewhere the file is not — reads exactly
    /// like a machine nobody has listed any agents on yet. A project joined at an address a person gave says instead that
    /// nothing is reached there: the file may hold that project's agents at other addresses (review, round 7, PR #122).
    /// </para>
    /// </remarks>
    internal static async Task ReportJoinedAsync(
        Wire.Joined joined,
        NodeCatalogue catalogue,
        string? project,
        string catalogueFile,
        string endpoint,
        TextWriter output,
        bool atAddress = false)
    {
        var announceable = catalogue.Announceable(project);

        var startable = announceable.Names.Count == 0
            ? atAddress
                ? "nothing reached at this address"
                : string.Create(CultureInfo.InvariantCulture, $"nothing (no agents in {catalogueFile}{(project is null ? string.Empty : " are in this project here")})")
            : Inert.Line(string.Join(", ", announceable.Names));

        await output.WriteLineAsync(string.Create(
            CultureInfo.InvariantCulture,
            $"Node {Inert.Line(joined.Machine)} joined {endpoint}. Can start: {startable}."))
            .ConfigureAwait(false);

        // **A name two catalogued workspaces claim is started by neither, and saying so names both.** It is
        // either a copied repository or an enrolment mistake, and an agent's name is the one thing Parley
        // makes unforgeable — so this is the report a person acts on rather than a silence they cannot.
        foreach (var contested in announceable.Contested)
        {
            await output.WriteLineAsync(
                $"  {Inert.Line(contested)}: claimed by more than one catalogued workspace, so nothing answers to it "
                + "here. Enrol one of them under another name, or re-mint its identity.")
                .ConfigureAwait(false);
        }

        foreach (var unread in announceable.Unread)
        {
            await output.WriteLineAsync(
                $"  {Inert.Line(unread.Workspace ?? unread.Identity.ToString())}: its entry in this machine's Agents "
                + $"registry cannot be used, so it is not offered. {Inert.Line(unread.Problem)}")
                .ConfigureAwait(false);
        }

        foreach (var strange in catalogue.Unreadable)
        {
            await output.WriteLineAsync(
                $"  {Inert.Line(strange)}: not an agent identity, so this catalogue entry is ignored. Re-enrol that "
                + "repository to give it one.")
                .ConfigureAwait(false);
        }

        // By name, or by identity for an agent whose repository was renamed since it registered: the broker holds the old
        // name until it attaches under the new one, and the checkout is startable all the while.
        var unstartable = joined.Agents
            .Where(a => !announceable.Names.Contains(a.Split('@')[0], StringComparer.Ordinal)
                && !(joined.Identities.TryGetValue(a, out var written)
                     && AgentIdentity.TryRead(written, out var held)
                     && catalogue.Identities.Contains(held)))
            .ToArray();

        if (unstartable.Length > 0)
        {
            await output.WriteLineAsync(
                $"  Registered here but not in the catalogue: {Inert.Line(string.Join(", ", unstartable))}. " +
                "A request to one of those waits, flagged, until somebody opens that repository.").ConfigureAwait(false);
        }
    }

    /// <summary>Finds the checkout a command means: by the identity the broker sent, else by the name.</summary>
    /// <param name="catalogue">This machine's catalogue.</param>
    /// <param name="project">The project the node loop serves, or null for any.</param>
    /// <param name="agent">The name the broker holds the agent under.</param>
    /// <param name="presented">The identity the broker sent, or empty when it knew none.</param>
    /// <param name="identity">Which checkout, when this returns true.</param>
    /// <param name="contested">The workspaces that both claim the name, when the name was what decided it.</param>
    /// <returns><see langword="true"/> when exactly one catalogued checkout is meant.</returns>
    /// <remarks>
    /// <b>The identity wins and the name is the fallback</b>, because the identity is what the agent is and the name is
    /// only what this project shows for it (SPEC.md §4.1.1): a repository renamed in its launch configuration is still
    /// the checkout the broker means by its old name. An identity this catalogue does not hold is not an error, since
    /// the broker may have it from another machine's checkout of the repository; the name is tried instead.
    /// </remarks>
    private static bool Resolve(
        NodeCatalogue catalogue,
        string? project,
        AgentName agent,
        string? presented,
        out AgentIdentity identity,
        out IReadOnlyList<string> contested)
    {
        if (AgentIdentity.TryRead(presented, out var named) && catalogue.Identities.Contains(named))
        {
            identity = named;
            contested = [];

            return true;
        }

        return catalogue.TryResolve(agent.Role, project, out identity, out contested);
    }

    /// <summary>Starts an agent and gives it a turn.</summary>
    /// <param name="start">What to start, and why.</param>
    /// <param name="catalogue">What this machine can start.</param>
    /// <param name="project">The project this node serves, or null to accept every claim.</param>
    /// <param name="residents">The agents already running here.</param>
    /// <param name="output">Where to report.</param>
    /// <param name="cancellationToken">Stops the turn.</param>
    /// <param name="reporter">Tells the broker when the turn begins and ends (SPEC.md §11.6), or null to report nothing.</param>
    /// <param name="catalogueFile">The registry this node reads, read again if its runner has to be tried again (<see cref="RunnerWaits"/>), or null.</param>
    /// <param name="asATurn">Whether the broker asked for a turn, so a session of the process is attached and it has its tools.</param>
    /// <returns>A task that completes when the turn has been taken.</returns>
    /// <remarks>
    /// <para>
    /// The turn is what makes starting worth anything. A process that launched and sat there
    /// would have attached, drained nothing, and done nothing — SPEC.md §4.2 is clear that
    /// waking an adapter is not the same as the model taking a turn, and the model is what
    /// does the work.
    /// </para>
    /// <para>
    /// Failures are reported and swallowed. A repository that has moved, a command that is not
    /// installed, an agent that dies on startup: none of them is a reason to take the whole
    /// machine off the air, and the Request that prompted this stays open and is flagged as not
    /// collected, which is how the person finds out.
    /// </para>
    /// </remarks>
    internal static async Task StartAsync(
        Wire.StartAgent start,
        NodeCatalogue catalogue,
        string? project,
        ConcurrentDictionary<AgentIdentity, ResidentAgent> residents,
        TextWriter output,
        CancellationToken cancellationToken,
        TurnReporter? reporter = null,
        string? catalogueFile = null,
        bool asATurn = false)
    {
        if (!AgentName.TryCreate(start.Agent, out var agent))
        {
            return;
        }

        // **A name is what a project calls an agent; the thing that starts is the identity behind it.**
        // Two workspaces claiming one name resolve to neither, because starting either would be
        // guessing at identity — and the name is the one thing Parley makes unforgeable.
        if (!Resolve(catalogue, project, agent, start.Identity, out var identity, out var contested))
        {
            await output.WriteLineAsync(
                contested.Count > 1
                    ? $"  {agent.Value}: two catalogued workspaces claim that name, so neither was "
                      + $"started: {string.Join(", ", contested)}."
                    : $"  {agent.Value}: asked for, but this machine has no way to start it.")
                .ConfigureAwait(false);

            return;
        }

        // **The registry as it is now, for all of this start**, as a restart reads it (EndWhenIdleAsync). The loop's copy is
        // refreshed only when the names it announces change, so an agent whose folder was just put right was still looked for,
        // or started, in the old one.
        var asker = await new Asker(agent, project, catalogue, output, reporter, cancellationToken, catalogueFile)
            .AfreshAsync(SetupsOf(residents)).ConfigureAwait(false);
        catalogue = asker.Catalogue;

        // Asked while it was in this project, and taken out of it since: a start may have waited hours for memory. One that is not
        // in the registry at all goes on, to be told so with what to do.
        if (!asATurn && catalogue.Identities.Contains(identity) && !catalogue.StartableIn(project).Contains(identity))
        {
            await output.WriteLineAsync($"  {agent.Value}: not started, because it is no longer in this project.").ConfigureAwait(false);

            return;
        }

        // **Stopped in any project is stopped in all of them** (SPEC.md §11.1): one process serves them, and the broker that asks
        // cannot see what another was told. Looked at here, where every start comes, so one that waited for memory is held to it too.
        if (await StoppedInAsync(identity, catalogueFile, residents).ConfigureAwait(false) is { } stoppedIn)
        {
            await output.WriteLineAsync($"  {agent.Value}: not started, because the person stopped it{In(stoppedIn)}.").ConfigureAwait(false);
            await DeclineAsync(identity, asker, residents, start.Because, stoppedIn).ConfigureAwait(false);

            return;
        }

        // Asked now, so what was declined before it is not asked again beside it.
        _ = Stops.GetOrCreateValue(residents).TakeDeclined(identity);

        // **Looking and starting are one act.** `TryGetValue` followed later by an assignment is a
        // check-then-act, and this table is shared across every project one process hosts — so two
        // projects' node loops reaching here for one identity at the same moment would both miss and
        // both launch, and `residents[identity] = resident` would overwrite the loser, leaving a process
        // outside the table `StopEveryoneAsync` walks.
        //
        // One semaphore for the whole process rather than one per identity: starting is rare, it is already
        // slower than any lock, and a table shared by every project wants a guard with the same reach.
        await Residency.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            // **A node that has swept starts nothing more.** Reached by a start that was queued on the
            // gate while the sweep held it: launching now would put a process into a table nothing will
            // walk again, and the sweep is the last thing the process does.
            if (Shut.TryGetValue(residents, out _))
            {
                await output.WriteLineAsync(
                    $"  {agent.Value}: not started — this node is stopping.").ConfigureAwait(false);

                return;
            }

            var replacing = false;
            _ = residents.TryGetValue(identity, out var existing);

            // **Read before anything is spent on it** (feature 065). One being stopped is read when it is started again, and one
            // that works took its name before the file changed, so it is given its turn whatever the file says now. One whose
            // repository was moved is replaced, and it is the new folder's setup that counts (SPEC.md §4.1.2).
            var moved = existing is { IsAlive: true }
                && await MovedFromAsync(existing, identity, catalogueFile, residents).ConfigureAwait(false);

            // A file with no `parley` entry starts no adapter, but one configured elsewhere attaches all the same (SPEC.md §11.6).
            var hasTools = existing is not null && (asATurn || !LaunchedWithoutParley.TryGetValue(existing, out _));
            var wrong = existing is { IsAlive: true } && (existing.IsStopping || (!moved && hasTools))
                ? null
                : await WrongAsync(
                    identity, asker, residents, goesOn: moved && hasTools).ConfigureAwait(false);

            // Its new folder is not set up right, so it is not replaced yet and works on where it is: this is a turn for it, as
            // before the move. Dropped, it waited with nothing said, since a running agent shows no such reason.
            var goesOn = wrong is not null && moved && hasTools && existing is { IsAlive: true, IsStopping: false };

            if (goesOn)
            {
                (moved, wrong) = (false, null);
            }

            if (wrong is not null)
            {
                // It ended while the folder was read, and was to go on until then, so no broker was told (WrongAsync).
                if (moved && hasTools)
                {
                    await TellSetupAsync(residents, identity, asker, SetupsOf(residents).Standing(identity)).ConfigureAwait(false);
                }

                return;
            }

            if (existing is not null)
            {
                if (existing.IsAlive && existing.IsStopping)
                {
                    // **Being stopped, and not gone yet.** Its input is closed, so a turn given to it now comes back as a
                    // process that died, and the stop then starts nothing: the broker was told the agent was started and
                    // nothing ran. The stop is told a start is wanted and makes it once the process has gone
                    // (EndWhenIdleAsync), under this same gate, so the two cannot miss each other.
                    existing.StartAskedWhileStopping = true;

                    // Kept with who asked it, whose broker is told if a person's stop then undoes it (TellStartsUndoneAsync).
                    if (EndingsAsked.TryGetValue(existing, out var ended))
                    {
                        ended.Starts.Add(asker);
                    }

                    await output.WriteLineAsync(
                        $"  {agent.Value}: asked for while it is being stopped, so it is started again once it has gone.")
                        .ConfigureAwait(false);

                    return;
                }

                // **Its repository was moved, so it is replaced by one in the new folder once it is idle.** Given the turn, it
                // would work in a folder the agent has left. An ending asked already is left to do it, and keeps who wants the start.
                if (existing.IsAlive && moved)
                {
                    if (EndingsAsked.TryGetValue(existing, out var pending))
                    {
                        // The node's own retry can be given up, and the start would go with it, so it gives way to this. Asked
                        // again, the move is done for this asker, whose loop may outlive the first one's (HandedOnAsync).
                        var replaces = ReferenceEquals(pending.Latest, Ending.Retry) || ReferenceEquals(pending.Latest, Ending.Moved)
                            ? Supersede(pending, Ending.Moved, asker)
                            : string.Empty;

                        if (replaces is not null)
                        {
                            if (!ReferenceEquals(pending.Latest, Ending.Moved))
                            {
                                pending.Starts.Add(asker);
                            }

                            return;
                        }

                        _ = EndingsAsked.Remove(existing);
                    }

                    EndingsAsked.Add(existing, new EndingAsked(Ending.Moved, asker));
                    _ = Observed(EndWhenIdleAsync(identity, existing, Ending.Moved, asker, residents));

                    return;
                }

                // **A start asked after a stop that still waits is made once the process has gone**, and so is one
                // asked while the process waits to be replaced for another start. Given to it as a turn, it would come after the
                // waiter's and find the process ended.
                if (existing.IsAlive
                    && EndingsAsked.TryGetValue(existing, out var stopping)
                    && (!stopping.Latest.Restarts || stopping.Latest.IsForAStart))
                {
                    lock (stopping)
                    {
                        // Given up this moment, for an agent left at work: the start is then a turn for it, below.
                        if (!stopping.GivenUp)
                        {
                            stopping.Starts.Add(asker);

                            return;
                        }
                    }
                }

                if (existing.IsAlive)
                {
                    // Already here, and "here" is machine-wide rather than this node's own. This is also how
                    // one checkout stays one process when a second project asks for it under another name; that
                    // project already knows its token, told at the launch (TellJoinedAsync) or on joining since
                    // (ReannounceAsync).
                    var waits = EndingsAsked.TryGetValue(existing, out var restarting);

                    if (waits
                        || hasTools
                        || !StartsAdapter(catalogue.WorkspaceFor(identity), catalogue.CommandFor(identity)))
                    {
                        // A restart that waits, the person's or the node's own, gives the new process its turn. The turn asked here is
                        // for when that restart is given up, and who asked it is kept to be told if a stop undoes both.
                        restarting?.Starts.Add(asker);
                        DispatchTurn(existing, identity, residents, asker);

                        return;
                    }

                    // **Its client started no adapter, and its setup has been put right since** (feature 065). The client reads
                    // the file once, so a turn would have no Parley tools however often it is given. Replaced once idle, and
                    // the new process is given the turn. Never in place of an ending already asked, which is the person's.
                    EndingsAsked.Add(existing, new EndingAsked(Ending.SetUp, asker));
                    _ = Observed(EndWhenIdleAsync(identity, existing, Ending.SetUp, asker, residents));

                    return;
                }

                // **Ours, and dead — so the corpse is disposed rather than overwritten.** `TurnAsync` takes
                // exactly this care and says why: the object holding a departed process still owns a Process
                // handle and the two pumps draining its output, so letting the reference fall out of the
                // dictionary leaks both, once per agent that ever dies. The assignment below is what would
                // have dropped it.
                if (residents.TryRemove(identity, out var corpse))
                {
                    await corpse.DisposeAsync().ConfigureAwait(false);
                }

                replacing = true;
            }

            // Once more, after the setup was found right: that reading takes the folder from the registry itself, so an agent
            // enrolled in a new one since the copy above was right there, and was then dropped for the old folder in the copy. The
            // broker had been told that it was starting, and nothing asked again.
            asker = await asker.AfreshAsync(SetupsOf(residents)).ConfigureAwait(false);
            catalogue = asker.Catalogue;

            if (catalogue.CommandFor(identity) is not { } command)
            {
                await output.WriteLineAsync(
                    $"  {agent.Value}: asked for, but this machine has no way to start it.")
                    .ConfigureAwait(false);

                return;
            }

            // Held and said above where a registry is read, and here for a node that reads none. Never retired for it: only a person
            // can tell a folder that moved, or a drive that is off, from a repository that is finished with (SPEC.md §14).
            if (catalogue.WorkspaceFor(identity) is { } catalogued
                && !string.IsNullOrWhiteSpace(catalogued)
                && !Directory.Exists(catalogued))
            {
                await output.WriteLineAsync($"  {agent.Value}: not started — its workspace {Inert.Line(catalogued)} is not there.")
                    .ConfigureAwait(false);

                return;
            }

            // **Never started in a folder that leads off this machine.** The agent can make its own folder a link to a share
            // after it was enrolled, and starting a process there makes Windows offer the person's sign-in to that host
            // (review, lens 2 round 15). Asked by opening each part as itself (LocalOpen), so a link is not followed to
            // judge it either.
            if (catalogue.WorkspaceFor(identity) is { Length: > 0 } elsewhere
                && LocalOpen.Folder(elsewhere) != LocalOpenStatus.Opened)
            {
                await output.WriteLineAsync(
                    $"  {agent.Value}: not started — its workspace {Inert.Line(elsewhere)} leads to another machine or could not be checked.")
                    .ConfigureAwait(false);

                return;
            }

            try
            {
                var workspace = catalogue.WorkspaceFor(identity) ?? Directory.GetCurrentDirectory();
                var invocation = InvocationCommand.Parse(command);

                // Named to the broker first, so the process it starts is known as Parley's (SPEC.md §11.7). Numbered before
                // it starts, and every project is told that number, so a reading the process makes before another project
                // hears of it is newer than the launch there and is kept (lens 3 run 4 on #115).
                var launch = BackgroundSnapshot.NextSequence();
                var launched = reporter is null
                    ? null
                    : await reporter.LaunchAsync(agent, launch, freshStart: true).ConfigureAwait(false);
                var adapter = StartsAdapter(workspace, command);
                var resident = Watched(
                    ResidentAgent.Start(agent, invocation, workspace, TimeProvider.System, launched), identity, residents, output);

                NoteLaunch(resident, adapter);
                WaitsOf(residents).ReplacedBy(identity, launch, held => held.Runner != resident.Runner);
                residents[identity] = resident;

                // Every project joined here that starts this checkout knows it as Parley's too (this one again, with
                // the same token).
                await TellJoinedAsync(residents, identity, resident, launch, freshStart: true).ConfigureAwait(false);

                // **A replacement says so, and that is not decoration.** Starting an agent because nothing
                // was running is an ordinary event; starting one because the process behind an attached
                // session had gone is an anomaly worth a line, and `TurnAsync` already names the same state
                // where it meets it. Reading a node's log, the two are completely different pieces of news.
                await output.WriteLineAsync(
                    replacing
                        ? $"  {agent.Value}: restarted ({Inert.Line(start.Because)}) — the previous process had gone."
                        : $"  {agent.Value}: started ({Inert.Line(start.Because)}).").ConfigureAwait(false);

                await GiveFirstTurnAsync(resident, identity, residents, asker, start.Because).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await output.WriteLineAsync($"  {agent.Value}: could not start — {Inert.Line(exception.Message)}")
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            _ = Residency.Release();
        }
    }

    /// <summary>Serialises every change to who lives in the resident table.</summary>
    /// <remarks>
    /// <para>
    /// Two callers take it. A start, so that looking for a resident and creating one are one act, since a check-then-act would let two projects each launch one checkout. And the
    /// sweep, so that a start cannot record a process into a table the sweep has already walked and leave it running
    /// with nothing remaining that would stop it.
    /// </para>
    /// <para>
    /// <b>It is named for the table, not for either act.</b> A lock named for one of the two things it
    /// serialises is how the next reader concludes the other one is unguarded.
    /// </para>
    /// <para>
    /// Process-wide, because the table it protects is: every project shares one resident table so that a
    /// checkout answering in two projects is one process. A guard narrower than the thing it guards would
    /// leave a gap.
    /// </para>
    /// </remarks>
    private static readonly SemaphoreSlim Residency = new(1, 1);

    /// <summary>Gives a turn to an agent this node already holds.</summary>
    /// <param name="turn">Which agent, and why.</param>
    /// <param name="residents">The agents already running here.</param>
    /// <param name="output">Where to report.</param>
    /// <param name="catalogue">What this machine can start, which is what resolves a name.</param>
    /// <param name="project">The project this node serves, or null to accept every claim.</param>
    /// <param name="cancellationToken">Stops the turn.</param>
    /// <param name="reporter">Tells the broker when the turn begins and ends (SPEC.md §11.6), or null to report nothing.</param>
    /// <param name="catalogueFile">The registry this node reads, read again if its runner has to be tried again (<see cref="RunnerWaits"/>), or null.</param>
    /// <param name="prompt">What the turn says, or null for the usual words.</param>
    /// <returns>A task that completes when the turn has been taken.</returns>
    /// <remarks>
    /// <para>
    /// Silent when the agent is not one of this node's residents, and that silence is the point
    /// rather than an omission. An agent can be attached through a session this machine did not
    /// start — somebody's editor window — and there is nothing a node can do to make one take a
    /// turn. Saying so on every question would print a line per message for an agent that is
    /// working perfectly well, driven by the person sitting in front of it.
    /// </para>
    /// <para>
    /// A resident of ours that has died is a different case and is not silent. It means the broker
    /// believes a session is attached while the process behind it has gone, and dropping the
    /// question there would reproduce, in a smaller window, the silence this command exists to
    /// fix.
    /// </para>
    /// <para>
    /// The turn itself is serialised per resident by <see cref="ResidentAgent"/>, so a burst of
    /// questions queues rather than arriving at one agent at once.
    /// </para>
    /// </remarks>
    internal static async Task TurnAsync(
        Wire.GiveTurn turn,
        NodeCatalogue catalogue,
        string? project,
        ConcurrentDictionary<AgentIdentity, ResidentAgent> residents,
        TextWriter output,
        CancellationToken cancellationToken,
        TurnReporter? reporter = null,
        string? catalogueFile = null,
        string? prompt = null)
    {
        if (!AgentName.TryCreate(turn.Agent, out var agent))
        {
            return;
        }

        // The name resolves to the identity the resident is held under, which may be a process another
        // project's node started under a different name. That is the point of sharing the table.
        if (!Resolve(catalogue, project, agent, turn.Identity, out var identity, out _)
            || !residents.TryGetValue(identity, out var resident))
        {
            // Not one of ours. Silent, and common: an agent attached through somebody's editor
            // window is working perfectly well, driven by the person in front of it.
            return;
        }

        if (!resident.IsAlive)
        {
            // Ours, and dead. Rare, and not the same thing at all — the broker believes a session
            // is attached and the process behind it has gone, which is the window between a
            // resident dying and the broker noticing the stream close. Saying nothing would drop
            // this question exactly the way the silence this command exists to fix dropped the
            // last one, so the corpse is cleared and the anomaly is named. The broker's next
            // question arrives as a start, because by then nothing is attached.
            if (residents.TryRemove(identity, out var corpse))
            {
                // Disposed rather than dropped. The process has gone but the object holding it
                // has not: it owns a Process handle and the two pumps draining that process's
                // output, and GoneAsync is careful about exactly this. Letting the reference fall
                // out of the dictionary would leak both, once per agent that ever dies.
                await corpse.DisposeAsync().ConfigureAwait(false);
            }

            await output.WriteLineAsync(
                $"  {agent.Value}: asked for a turn, but its process has gone. Cleared; the next "
                + "question will start it.").ConfigureAwait(false);

            return;
        }

        // A turn that begins now is for the process in the folder its repository was moved to: a start replaces this one.
        var asker = new Asker(agent, project, catalogue, output, reporter, cancellationToken, catalogueFile);

        // As a start (StartAsync): what it is given would be work from one project while the person has stopped it in another.
        if (await StoppedInAsync(identity, catalogueFile, residents).ConfigureAwait(false) is { } stoppedIn)
        {
            await output.WriteLineAsync($"  {agent.Value}: given no turn, because the person stopped it{In(stoppedIn)}.").ConfigureAwait(false);
            await DeclineAsync(identity, asker, residents, turn.Because, stoppedIn).ConfigureAwait(false);

            return;
        }

        _ = Stops.GetOrCreateValue(residents).TakeDeclined(identity);

        if (await MovedFromAsync(resident, identity, catalogueFile, residents).ConfigureAwait(false))
        {
            await StartAsync(
                new Wire.StartAgent { Agent = turn.Agent, Identity = turn.Identity, Because = "its repository was moved" },
                catalogue, project, residents, output, cancellationToken, reporter, catalogueFile, asATurn: true).ConfigureAwait(false);

            return;
        }

        // Reported like any other turn once it is actually given. Only the "not mine" case is
        // silent; a turn that fails is a turn the operator needs to hear about.
        DispatchTurn(resident, identity, residents, asker, prompt);
    }

    /// <summary>What an agent is told when there is memory for the command it was held on.</summary>
    internal const string RoomPrompt =
        "Parley: there is memory now for the command you were held on. Run it now, before anything else; the place is kept for ten "
        + "minutes. If a sub-agent of yours was held, run its command yourself: the place is not kept for a sub-agent. If you have already run it or no longer need it, carry on with what you owe, or finish.";

    // The one this node runs, and never one whose process has gone: the table keeps that until the next start or turn clears it,
    // and taken for a running one it would have a start kept beside a session somebody has opened since.
    private static ResidentAgent? Holding(
        NodeCatalogue catalogue, string? project, Wire.GiveTurn turn, ConcurrentDictionary<AgentIdentity, ResidentAgent> residents) =>
        AgentName.TryCreate(turn.Agent, out var agent)
        && Resolve(catalogue, project, agent, turn.Identity, out var identity, out _)
        && residents.TryGetValue(identity, out var held) && held.IsAlive
            ? held
            : null;

    /// <summary>What one join has told its broker of where its agents are.</summary>
    /// <param name="Reporter">What tells it.</param>
    /// <param name="Project">The project.</param>
    private sealed class PlacesTold(TurnReporter Reporter, string? Project)
    {
        public TurnReporter Reporter { get; } = Reporter;

        public string? Project { get; } = Project;

        /// <summary>One report at a time, so an earlier one never lands after a later one.</summary>
        public SemaphoreSlim Gate { get; } = new(1, 1);

        /// <summary>The registry as last read since the join, or null when it could not be read yet.</summary>
        public NodeCatalogue? Catalogue { get; set; }

        /// <summary>The tokens of the questions not answered yet: one for each agent being moved may wait at once.</summary>
        public List<string> Asked { get; } = [];

        /// <summary>Whether the broker has taken the join: until then it ignores a report.</summary>
        public bool Joined { get; set; }

        /// <summary>What the broker has now, or null when nothing reached it.</summary>
        public IReadOnlyList<AgentIs>? Told { get; set; }
    }

    /// <summary>Tells a project's broker where each agent it starts is and whether it runs, when that is not what it was told last.</summary>
    /// <param name="places">The join.</param>
    /// <param name="now">The registry, read now, or null for the one read last.</param>
    /// <param name="residents">The agents running here.</param>
    /// <param name="answers">The token of the broker's question, which is always answered, or empty.</param>
    /// <param name="cancellationToken">Ends with the join.</param>
    /// <returns>A task that completes when it has been told, or could not be; it is then told at the next look.</returns>
    private static async Task TellPlacesAsync(
        PlacesTold places,
        NodeCatalogue? now,
        ConcurrentDictionary<AgentIdentity, ResidentAgent> residents,
        string answers,
        CancellationToken cancellationToken)
    {
        await places.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            places.Catalogue = now ?? places.Catalogue;

            // Kept until it is answered: the broker says nothing is safe while it waits.
            if (answers.Length > 0)
            {
                places.Asked.Add(answers);
            }

            if (!places.Joined || places.Catalogue is not { } catalogue)
            {
                return;
            }

            long sequence;
            List<AgentIs> found;

            // **With the table held still**: a start has looked for its process and put it in the table as one act, so what is read
            // here is never of an agent half started (Residency).
            await Residency.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                sequence = BackgroundSnapshot.NextSequence();
                found = [.. catalogue.NamesIn(places.Project)
                    .Select(named => (named.Key, named.Value, Folder: catalogue.WorkspaceFor(named.Key) ?? string.Empty))
                    .Select(named => new AgentIs(
                        named.Key,
                        named.Value,
                        named.Folder,
                        residents.TryGetValue(named.Key, out var resident) && resident.IsAlive,
                        SetupsOf(residents).Found(named.Key, named.Folder)))
                    .Where(agent => agent.Folder.Length > 0)
                    .OrderBy(agent => agent.Identity.ToString(), StringComparer.Ordinal)];
            }
            finally
            {
                _ = Residency.Release();
            }

            if (places.Asked.Count == 0 && places.Told is { } told && told.SequenceEqual(found))
            {
                return;
            }

            // One answer to each question, all of what was read once, and no more once one was not heard.
            bool heard;

            do
            {
                heard = await places.Reporter.PlacesAsync(found, sequence, places.Asked.FirstOrDefault() ?? string.Empty).ConfigureAwait(false);

                if (heard && places.Asked.Count > 0)
                {
                    places.Asked.RemoveAt(0);
                }
            }
            while (heard && places.Asked.Count > 0);

            places.Told = heard ? found : null;
        }
        finally
        {
            _ = places.Gate.Release();
        }
    }

    /// <summary>Looks for the folder of each agent that is not running, and holds and tells of one that is missing (SPEC.md §14).</summary>
    /// <param name="catalogue">The registry, read now.</param>
    /// <param name="project">The project whose node loop asks.</param>
    /// <param name="residents">The agents running here, which every loop of this process shares, so each folder is looked for once for all.</param>
    /// <param name="output">Where to report.</param>
    /// <param name="catalogueFile">The registry's file.</param>
    /// <param name="cancellationToken">Ends with the join.</param>
    /// <returns>A task that completes when each has been looked for.</returns>
    /// <remarks>A person who moved a folder may not write to its agent for weeks, and nothing else would look until then.</remarks>
    internal static Task LookForFoldersAsync(
        NodeCatalogue catalogue,
        string? project,
        ConcurrentDictionary<AgentIdentity, ResidentAgent> residents,
        TextWriter output,
        string catalogueFile,
        CancellationToken cancellationToken)
    {
        return Task.WhenAll(catalogue.NamesIn(project).Select(LookAsync));

        async Task LookAsync(KeyValuePair<AgentIdentity, string> named)
        {
            // One that runs is working, in a folder its system let the person move under it. It is looked for once it has ended.
            if ((residents.TryGetValue(named.Key, out var resident) && resident.IsAlive)
                || catalogue.WorkspaceFor(named.Key) is not { Length: > 0 } folder
                || await SetupsOf(residents).LookForAsync(named.Key, catalogueFile, folder, cancellationToken).ConfigureAwait(false)
                    is not { Problem: { } problem } standing)
            {
                return;
            }

            await output.WriteLineAsync(
                $"  {named.Value}: {Inert.Line(SetupHolds.Reason(problem.Kind))} ({Inert.Line(problem.Path)}). It is looked for again every "
                + $"{SetupWatch.LookEvery.TotalSeconds:0} seconds, and nothing it owes is lost.").ConfigureAwait(false);
            await TellSetupAsync(residents, named.Key, null, standing).ConfigureAwait(false);
        }
    }

    /// <summary>Replaces each process whose repository was moved with one in the new folder, once it is idle.</summary>
    /// <param name="catalogue">The registry, read now.</param>
    /// <param name="project">The project whose node loop asks.</param>
    /// <param name="residents">The agents running here.</param>
    /// <param name="output">Where to report.</param>
    /// <param name="cancellationToken">Ends with the node loop.</param>
    /// <param name="reporter">What tells the project's broker.</param>
    /// <param name="catalogueFile">The registry's file.</param>
    /// <returns>A task that completes when each has been asked to end.</returns>
    /// <remarks>
    /// <para>
    /// <b>Nothing else would ever end it.</b> Its session keeps the agent, so that the turn it is on can be finished and
    /// answered (SPEC.md §4.1.2), and while it does the broker refuses a session in the new folder. Waiting for the next
    /// message would shut a person out of their own agent until one came.
    /// </para>
    /// <para>
    /// <b>It gives way to any ending asked already</b>, as the node's own retry does (<see cref="RetryAsync"/>), and is not
    /// made as a start: one kept behind a stop would start what the person had just stopped.
    /// </para>
    /// </remarks>
    internal static async Task ReplaceMovedAsync(
        NodeCatalogue catalogue,
        string? project,
        ConcurrentDictionary<AgentIdentity, ResidentAgent> residents,
        TextWriter output,
        CancellationToken cancellationToken,
        TurnReporter? reporter,
        string catalogueFile)
    {
        foreach (var (identity, role) in catalogue.NamesIn(project))
        {
            // One whose new folder is not set up right is left running until it is: the watch reads that again by itself.
            if (!residents.TryGetValue(identity, out var resident)
                || !Waits(resident)
                || SetupsOf(residents).Standing(identity) is not null
                || !AgentName.TryJoin(role, NodeCatalogue.Machine, out var agent)
                || !await MovedFromAsync(resident, identity, catalogueFile, residents).ConfigureAwait(false))
            {
                continue;
            }

            var asker = new Asker(agent, project, catalogue, output, reporter, cancellationToken, catalogueFile);

            if (await WrongAsync(identity, asker, residents, goesOn: true).ConfigureAwait(false) is not null)
            {
                continue;
            }

            await Residency.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                if (!residents.TryGetValue(identity, out var held) || !ReferenceEquals(held, resident) || !Waits(resident))
                {
                    continue;
                }

                EndingsAsked.Add(resident, new EndingAsked(Ending.Moved, asker) { ByTheNode = true });
            }
            finally
            {
                _ = Residency.Release();
            }

            _ = Observed(EndWhenIdleAsync(identity, resident, Ending.Moved, asker, residents));
        }

        static bool Waits(ResidentAgent resident) =>
            resident.IsAlive && !resident.IsStopping && !EndingsAsked.TryGetValue(resident, out _);
    }

    /// <summary>Whether a process is to be replaced because the registry has its agent in another folder than its own.</summary>
    /// <param name="resident">The process.</param>
    /// <param name="identity">Which agent.</param>
    /// <param name="registry">The registry's file, or null when this node reads none.</param>
    /// <param name="residents">The agents running here.</param>
    /// <returns>True when it was moved, long enough ago, and has no background work; false when the registry names no folder for
    /// it, or cannot be read now.</returns>
    /// <remarks>
    /// <para>
    /// <b>Not at once</b> (<see cref="OthersLetGoWithin"/>). Replaced while a session somebody opened still holds the old folder,
    /// the new process would be refused, and the one turn it is given would find nothing to collect from.
    /// </para>
    /// <para>
    /// One with background work goes on as it was, turns included, until that work is done: ending it would throw away work
    /// nobody asked to end (SPEC.md §11.1).
    /// By the file as it is now and never by the loop's copy, which can still name the folder an agent was moved from and
    /// would end a healthy process in the new one.
    /// </para>
    /// </remarks>
    private static async Task<bool> MovedFromAsync(
        ResidentAgent resident,
        AgentIdentity identity,
        string? registry,
        ConcurrentDictionary<AgentIdentity, ResidentAgent> residents) =>
        registry is not null
        && !resident.HasBackgroundWork
        && await SetupsOf(residents).RegistryAsync(registry).ConfigureAwait(false) is { } now
        && now.WorkspaceFor(identity) is { Length: > 0 } folder
        && !LocalFolder.Same(folder, resident.Workspace)
        && !WrittenLately(registry);

    /// <summary>How long after the registry changed a moved agent goes on as it was: twice what an adapter takes to look again
    /// and let go.</summary>
    internal static readonly TimeSpan OthersLetGoWithin = TimeSpan.FromSeconds(20);

    // By the file's own time, so every loop and every process agrees. Any other write to it only puts the replacement off.
    private static bool WrittenLately(string registry)
    {
        var since = DateTime.UtcNow - File.GetLastWriteTimeUtc(registry);

        return since >= TimeSpan.Zero && since < OthersLetGoWithin;
    }

    /// <summary>Starts a turn without holding up the command stream.</summary>
    /// <param name="resident">The agent to give a turn.</param>
    /// <param name="identity">Its checkout.</param>
    /// <param name="residents">The agents running here.</param>
    /// <param name="asker">
    /// Who asked. Its name for the agent is what the turn is reported under: one checkout is one process however many
    /// projects ask for it, under a name in each (lens 2 run 108). Kept, so that a restart nobody asked for
    /// (<see cref="RunnerWaits"/>) is made in the name of the last who did.
    /// </param>
    /// <param name="prompt">What the turn says, or null for the usual words.</param>
    /// <remarks>
    /// <para>
    /// A turn is a model taking a turn and can run for minutes. Awaiting one inside the command
    /// loop makes the whole machine single-file: while one agent thinks, a question for a
    /// different agent waits behind it, and on a machine hosting nineteen agents that is the
    /// ordinary case rather than the unlucky one. Every question to a running agent asks for a turn,
    /// so this is the common path.
    /// </para>
    /// <para>
    /// Starting a process deliberately stays inside the loop. Two starts racing for one agent
    /// would produce the duplicate process the design refuses everywhere else, and serialising
    /// them is what makes the check-then-add on the resident table safe. Launching is quick; it is
    /// the turn afterwards that is slow, and only that is let go.
    /// </para>
    /// <para>
    /// Left unobserved on purpose: <see cref="GiveTurnAsync"/> reports its own failures and lets
    /// nothing escape but cancellation, which arrives when the node is stopping and has nowhere
    /// useful to be reported to. Turns against one agent are still serialised, by that agent's own
    /// lock rather than by this loop.
    /// </para>
    /// </remarks>
    private static void DispatchTurn(
        ResidentAgent resident,
        AgentIdentity identity,
        ConcurrentDictionary<AgentIdentity, ResidentAgent> residents,
        Asker asker,
        string? prompt = null)
    {
        RevivalFor(residents).Asked(identity, asker);

        _ = Observe(GiveTurnAsync(resident, asker.Agent, asker.Output, asker.Token, asker.Reporter, prompt));

#pragma warning disable CA1031 // Do not catch general exception types
        static async Task Observe(Task turn)
        {
            try
            {
                await turn.ConfigureAwait(false);
            }
            catch
            {
                // Total on purpose, because this is the boundary where nothing is awaiting.
                //
                // GiveTurnAsync handles its own faults and lets cancellation through, which alone
                // would argue for catching only that. But the way it handles a fault is to write a
                // line, and a write can fail too — a closed stream on the way down, an I/O error on
                // a redirected one. An exception escaping here has nowhere to go: it surfaces later
                // as an unobserved task exception, attributed to no agent and no command, on a path
                // where the useful information was already reported by the line that failed.
                //
                // A node must not be taken off the air by the reporting of one agent's turn.
            }
        }
#pragma warning restore CA1031
    }

    /// <summary>Gives a resident agent a turn.</summary>
    /// <param name="resident">The agent.</param>
    /// <param name="asked">The name the asking project gave it, which the turn is reported under.</param>
    /// <param name="output">Where to report.</param>
    /// <param name="cancellationToken">Stops the turn.</param>
    /// <param name="reporter">Tells the broker when the turn begins and ends (SPEC.md §11.6), or null to report nothing.</param>
    /// <param name="prompt">What the turn says, or null for the usual words.</param>
    /// <returns>A task that completes when the turn ends.</returns>
    private static async Task GiveTurnAsync(
        ResidentAgent resident,
        AgentName asked,
        TextWriter output,
        CancellationToken cancellationToken,
        TurnReporter? reporter = null,
        string? prompt = null)
    {
        try
        {
            // Reported to the broker when there is a reporter (SPEC.md §11.6), so a surface can tell this turn running from
            // it having ended — and see what it was refused. A turn that runs out of time is still the agent at work, so its
            // end waits for the agent to answer or go: asked of the agent, whatever turns it had before this one.
            var outcome = await TurnReporter.Run(
                    reporter,
                    asked,
                    began => resident.TakeTurnAsync(prompt ?? InvocationCommand.Prompt, TurnTimeout, began, cancellationToken),
                    late => resident.GivenTurnSettledAsync(late, cancellationToken))
                .ConfigureAwait(false);

            if (!outcome.Succeeded)
            {
                // **How it ended, never what was said.** The record's default text includes Reply — the
                // agent's own words, which TurnOutcome keeps out of every record on purpose — and the broker's log
                // is never pruned and a line break in them would forge a line of it.
                await output.WriteLineAsync(
                        $"  {resident.Name.Value}: turn ended without finishing — {Inert.Line(outcome.Describe())} after " +
                        $"{outcome.Elapsed.TotalSeconds:0}s, {outcome.PermissionDenials} permission(s) refused" +
                        WhatWasRefused(outcome) + WhyItFailed(outcome))
                    .ConfigureAwait(false);
            }
            else if (outcome.PermissionDenials > 0)
            {
                // A runner calls such a turn a success, and it is the one the agent stops at.
                await output.WriteLineAsync(
                        $"  {resident.Name.Value}: turn ended after {outcome.Elapsed.TotalSeconds:0}s, " +
                        $"{outcome.PermissionDenials} permission(s) refused{WhatWasRefused(outcome)}")
                    .ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await output.WriteLineAsync($"  {resident.Name.Value}: turn failed — {Inert.Line(exception.Message)}")
                .ConfigureAwait(false);
        }
    }

    /// <summary>The kinds of tool a turn was refused, so a person knows which rule is missing.</summary>
    /// <param name="outcome">How the turn ended.</param>
    /// <returns>The names in brackets, or nothing when there is none.</returns>
    /// <remarks>Never what a call was to do: a command line may hold a credential, and nothing prunes the broker's log.</remarks>
    internal static string WhatWasRefused(TurnOutcome outcome) =>
        outcome.RefusedKinds.Count > 0 ? $" ({Inert.Line(string.Join(", ", outcome.RefusedKinds))})" : string.Empty;

    /// <summary>The runner's own label for how an error turn ended, when it is a plain identifier.</summary>
    /// <param name="outcome">How the turn ended.</param>
    /// <returns>A comma and the label, or nothing when there is none or it is anything but a short identifier.</returns>
    /// <remarks>
    /// <b>The log names the outcome and, when the runner gave one, its label.</b> The runner's <c>result</c> text stays out,
    /// because a peer can steer what a model says; what is added is the <c>subtype</c> (<c>error_max_turns</c>,
    /// <c>error_during_execution</c>), which is the runner's vocabulary and not words, and is admitted only when it looks
    /// like one.
    /// </remarks>
    internal static string WhyItFailed(TurnOutcome outcome) =>
        outcome.IsError && outcome.StopReason is { Length: > 0 and <= 64 } label && label.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')
            ? ", reason " + label
            : string.Empty;

    /// <summary>Stops an agent this node started once its turn is over, as a person asked, and restarts it if asked to.</summary>
    /// <param name="stop">The command.</param>
    /// <param name="catalogue">What this machine can start, which is what resolves a name.</param>
    /// <param name="project">The project this node serves, or null to accept every claim.</param>
    /// <param name="residents">The agents running here.</param>
    /// <param name="output">Where to report.</param>
    /// <param name="cancellationToken">Stops the node, and with it the wait.</param>
    /// <param name="reporter">Reports a restarted agent's first turn to the broker, when there is a broker to tell.</param>
    /// <param name="catalogueFile">
    /// The registry this node reads, which a restart reads again so it starts the entry as it is now; null to start what
    /// <paramref name="catalogue"/> says.
    /// </param>
    /// <returns>A task that completes once the stop has been handed off.</returns>
    /// <remarks>
    /// <para>
    /// <b>Only an agent this node started</b> (SPEC.md §11.1). One attached from somebody's editor window is not this
    /// machine's to stop, and it is told so in the log rather than stopped.
    /// </para>
    /// <para>
    /// <b>The wait for the turn happens off this loop</b>, as a turn does (<see cref="DispatchTurn"/>). A stop waiting
    /// inline for a long turn would hold every other command to this node behind it, a start or another agent's turn. The
    /// process is ended under <see cref="Residency"/>, as a start is made, so a start racing a restart cannot leave two
    /// processes for one checkout. It waits for as long as the turn runs, unless it was asked not to wait (SPEC.md §11.1).
    /// </para>
    /// <para>
    /// <b>A stop starts nothing of its own.</b> A start that arrives while the process is still going is made once it has gone.
    /// </para>
    /// </remarks>
    internal static async Task StopAsync(
        Wire.StopAgent stop,
        NodeCatalogue catalogue,
        string? project,
        ConcurrentDictionary<AgentIdentity, ResidentAgent> residents,
        TextWriter output,
        CancellationToken cancellationToken,
        TurnReporter? reporter = null,
        string? catalogueFile = null)
    {
        ArgumentNullException.ThrowIfNull(stop);

        // What waits for memory is not wanted after a stop. A restart takes it back only once it is accepted (ReplaceWhenIdleAsync).
        if (!stop.Restart)
        {
            _ = MemoryGate.For(residents).Remove(stop.Agent, project);
        }

        await ReplaceWhenIdleAsync(
            stop.Agent, stop.Identity, stop.Restart ? Ending.Restart : Ending.Stop, stop.Now, catalogue, project, residents, output,
            cancellationToken, reporter, catalogueFile).ConfigureAwait(false);
    }

    /// <summary>Lets an agent go on that was to be stopped once its turn is over: the person took the stop back (SPEC.md §14).</summary>
    /// <param name="asked">Which agent.</param>
    /// <param name="catalogue">What this machine can start, which is what resolves a name.</param>
    /// <param name="project">The project this node serves, or null to accept every claim.</param>
    /// <param name="residents">The agents running here.</param>
    /// <param name="output">Where to say which happened.</param>
    /// <param name="cancellationToken">Stops the node.</param>
    /// <returns>A task that completes once the stop is dropped, or was found to be made already.</returns>
    /// <remarks>
    /// <b>Decided under the ending's own lock</b>, where its waiter decides to make it: the turn may end as this arrives, and then
    /// exactly one of the two is done. The broker, which cannot tell, starts the agent again once the process has gone if anything
    /// waits for it.
    /// </remarks>
    internal static async Task CarryOnAsync(
        Wire.CarryOn asked,
        NodeCatalogue catalogue,
        string? project,
        ConcurrentDictionary<AgentIdentity, ResidentAgent> residents,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(asked);
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(residents);
        ArgumentNullException.ThrowIfNull(output);

        if (!AgentName.TryCreate(asked.Agent, out var agent)
            || !Resolve(catalogue, project, agent, asked.Identity, out var identity, out _))
        {
            return;
        }

        string? said = null;
        Asker? wants = null;
        ResidentAgent? resident;

        await Residency.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (residents.TryGetValue(identity, out resident)
                && EndingsAsked.TryGetValue(resident, out var waiting)
                && ReferenceEquals(waiting.Latest, Ending.Stop))
            {
                if (waiting.TakeBack())
                {
                    _ = EndingsAsked.Remove(resident);
                    wants = waiting.LiveStart;
                    said = "carries on, because the person took their stop back.";
                }
                else
                {
                    said = "its stop was taken back as it was being ended, so it ends all the same.";
                }
            }
        }
        finally
        {
            _ = Residency.Release();
        }

        if (said is not null)
        {
            await output.WriteLineAsync($"  {agent.Value}: {said}").ConfigureAwait(false);
        }

        // Asked while the stop waited, and to be made once the process had gone: it is a turn for the process that stays.
        if (wants is not null && resident is not null)
        {
            DispatchTurn(resident, identity, residents, wants);
        }
    }

    /// <summary>Ends a process a node that is gone left running, which a person asked for (SPEC.md §11.1).</summary>
    /// <param name="kill">What the broker said: the agent, and the process its adapter named.</param>
    /// <param name="residents">The agents running here, none of which this ends.</param>
    /// <param name="output">Where to report.</param>
    /// <returns>A task that completes once the process has ended or been refused.</returns>
    /// <remarks>
    /// <para>
    /// <b>The process is a label an adapter gave and is checked before anything is ended.</b> It must be a running process
    /// named <c>claude</c>, which is what the node starts for an agent; it must not be one this node hosts, which is
    /// stopped, not killed; and it must not be this node. Whatever else is named is refused and said, so an adapter that
    /// named the wrong process, or a number that has since been reused, ends nothing.
    /// </para>
    /// <para>
    /// <b>It does not wait for a turn.</b> No node holds the process, so nothing can say when one ends. The whole tree
    /// ends, which is what the agent's own shells and tests are part of.
    /// </para>
    /// </remarks>
    internal static async Task KillAsync(
        Wire.KillProcess kill,
        ConcurrentDictionary<AgentIdentity, ResidentAgent> residents,
        TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(kill);
        ArgumentNullException.ThrowIfNull(residents);
        ArgumentNullException.ThrowIfNull(output);

        await output.WriteLineAsync($"  {Inert.Line(kill.Agent)}: {EndProcess(kill, residents)}").ConfigureAwait(false);
    }

    private static string EndProcess(Wire.KillProcess asked, ConcurrentDictionary<AgentIdentity, ResidentAgent> residents)
    {
        if (asked.ProcessId is <= 1 or > int.MaxValue)
        {
            return "not ended: the broker named no process that can be one.";
        }

        var id = (int)asked.ProcessId;

        if (id == Environment.ProcessId)
        {
            return "not ended: the process named is this node.";
        }

        if (residents.Values.Any(resident => resident.ProcessId == id))
        {
            return $"not ended: process {id} is one this node hosts. Stop it instead, which waits for its turn.";
        }

        System.Diagnostics.Process process;

        try
        {
            process = System.Diagnostics.Process.GetProcessById(id);
        }
        catch (ArgumentException)
        {
            return $"nothing to end: process {id} is not running.";
        }

        using (process)
        {
            try
            {
                if (!InvocationCommand.IsAgentProcessName(process.ProcessName))
                {
                    return $"not ended: process {id} is '{Inert.Line(process.ProcessName)}', not an agent's own kind of process.";
                }

                process.Kill(entireProcessTree: true);

                return process.WaitForExit(TimeSpan.FromSeconds(5))
                    ? $"ended process {id} ({Inert.Line(asked.Because)})."
                    : $"asked process {id} to end ({Inert.Line(asked.Because)}); it has not yet.";
            }
            catch (AggregateException incomplete)
            {
                // Off Windows, a tree holding a process this account cannot signal (a child sudo runs as another user) throws
                // this after ending what it could. Uncaught, it ended the node's loop: nothing on the machine was started again,
                // or every agent the node ran was stopped (review, lens 2 run 1 on 6fde4ef3, Linux).
                return process.WaitForExit(TimeSpan.FromSeconds(5))
                    ? $"ended process {id} ({Inert.Line(asked.Because)}), but not every process it started: {Inert.Line(incomplete.InnerExceptions[0].Message)}."
                    : $"not ended: process {id}: {Inert.Line(incomplete.Message)}";
            }
            catch (Exception failure) when (failure is InvalidOperationException
                or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                return $"not ended: process {id}: {Inert.Line(failure.Message)}";
            }
        }
    }

    /// <summary>Finds the resident a restart or stop is for, and hands its ending off the loop.</summary>
    /// <param name="named">The agent's name, as the wire carried it.</param>
    /// <param name="identityText">Its identity, as the wire carried it, or empty.</param>
    /// <param name="ending">What the ending is for.</param>
    /// <param name="atOnce">Whether its turn is not waited for, by an ending that waits already either.</param>
    /// <param name="catalogue">What this machine can start, which is what resolves a name.</param>
    /// <param name="project">The project this node serves, or null to accept every claim.</param>
    /// <param name="residents">The agents running here.</param>
    /// <param name="output">Where to report.</param>
    /// <param name="cancellationToken">Stops the node, and with it the wait.</param>
    /// <param name="reporter">Reports a restarted agent's first turn to the broker, when there is a broker to tell.</param>
    /// <param name="catalogueFile">The registry, read again for a restart, or null.</param>
    /// <returns>A task that completes once the ending has been handed off.</returns>
    private static async Task ReplaceWhenIdleAsync(
        string named,
        string identityText,
        Ending ending,
        bool atOnce,
        NodeCatalogue catalogue,
        string? project,
        ConcurrentDictionary<AgentIdentity, ResidentAgent> residents,
        TextWriter output,
        CancellationToken cancellationToken,
        TurnReporter? reporter,
        string? catalogueFile)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(residents);
        ArgumentNullException.ThrowIfNull(output);

        if (!AgentName.TryCreate(named, out var agent)
            || !Resolve(catalogue, project, agent, identityText, out var identity, out _))
        {
            return;
        }

        // **The last ending asked of a resident is the one done** (review, lens 1 run C on Linux: a person's stop then restart,
        // or restart then stop, during one turn, kept the first and dropped the second without a word).
        // One waiter per resident: a later ending only replaces what it will do, read under the same gate the waiter takes,
        // so the two cannot miss each other, and a process that has already exited but not yet been taken still counts.
        string? said = null;
        ResidentAgent? resident = null;
        var asker = new Asker(agent, project, catalogue, output, reporter, cancellationToken, catalogueFile);

        // Stopped in another project, whose broker this one cannot see: it is not to run, so it is not started again.
        if (ending.Restarts && await StoppedInAsync(identity, catalogueFile, residents).ConfigureAwait(false) is { } stoppedIn)
        {
            await output.WriteLineAsync($"  {agent.Value}: not restarted, because the person stopped it{In(stoppedIn)}.").ConfigureAwait(false);

            return;
        }

        // Read before the process is asked to end (SPEC.md §11.6): it works, and the one that would replace it could not. Not
        // where an ending is waiting already: that one ends the process whatever this says, so this takes its place as ever, and
        // the setup is read once the process has gone (EndWhenIdleAsync).
        if (ending.Restarts
            && residents.TryGetValue(identity, out var working)
            && working.IsAlive
            && !EndingsAsked.TryGetValue(working, out _)
            && await WrongAsync(identity, await asker.AfreshAsync(SetupsOf(residents)).ConfigureAwait(false), residents, running: true)
                .ConfigureAwait(false) is { } wrong)
        {
            await output.WriteLineAsync(
                $"  {agent.Value}: not restarted, and left running: {Inert.Line(SetupHolds.Reason(wrong.Kind))}.").ConfigureAwait(false);

            return;
        }

        // A restart starts it again by itself, so what waited for memory is not wanted beside it. Not before the look above: one
        // that is refused leaves the process up, and the turn it waits for is still owed.
        if (ending.Restarts)
        {
            _ = MemoryGate.For(residents).Remove(named, project);
        }

        IReadOnlyList<Asker> undone = [];
        await Residency.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var wanting = residents.TryGetValue(identity, out var held) && EndingsAsked.TryGetValue(held, out var asked)
                ? asked.Wanting()
                : [];

            if (held is not null
                && EndingsAsked.TryGetValue(held, out asked)
                && Supersede(asked, ending, asker) is { } superseded)
            {
                undone = ending.Restarts ? [] : wanting;

                if (atOnce)
                {
                    asked.Hurry();
                }

                // A start asked before this is undone by it, as the broker undoes the wakes it had asked for (SPEC.md §11.1).
                held.StartAskedWhileStopping = false;
                said = superseded;
            }
            else if (held is null || !held.IsAlive)
            {
                said = ending.NotRunning;
            }
            else
            {
                var first = new EndingAsked(ending, asker);

                if (atOnce)
                {
                    first.Hurry();
                }

                EndingsAsked.Add(held, first);
                resident = held;
            }
        }
        finally
        {
            _ = Residency.Release();
        }

        if (resident is null)
        {
            await output.WriteLineAsync($"  {agent.Value}: {said}").ConfigureAwait(false);
            await TellStartsUndoneAsync(identity, undone, asker, residents).ConfigureAwait(false);

            return;
        }

        _ = Observed(EndWhenIdleAsync(identity, resident, ending, asker, residents));
    }

    /// <summary>Tells the other projects whose starts a stop undid that none is being made.</summary>
    /// <param name="identity">The agent.</param>
    /// <param name="undone">Who had asked for one.</param>
    /// <param name="stopper">Who asked for the stop, whose own broker let go of what it had asked for.</param>
    /// <param name="residents">The agents running here.</param>
    /// <remarks>
    /// Each of their brokers takes a start it asked for as coming, and asks for no other meanwhile, so new work there would wait
    /// for minutes after the stop had ended. Told apart by project, since a node
    /// loop makes a reporter for each command. The setup told is the one every project last heard: nothing is read for this.
    /// </remarks>
    private static async Task TellStartsUndoneAsync(
        AgentIdentity identity, IReadOnlyList<Asker> undone, Asker stopper, ConcurrentDictionary<AgentIdentity, ResidentAgent> residents)
    {
        foreach (var start in undone
            .Where(start => start.Reporter is not null && !string.Equals(start.Project, stopper.Project, StringComparison.Ordinal))
            .GroupBy(start => start.Project, StringComparer.Ordinal)
            .Select(static asked => asked.Last()))
        {
            // A reason held goes under the number it was read at, so a later reading that finds it put right still counts.
            var standing = SetupsOf(residents).Standing(identity)
                ?? new SetupStanding(null, BackgroundSnapshot.NextSequence(), Starting: false);

            await start.Reporter!.SetupAsync(start.Agent, identity, standing).ConfigureAwait(false);
        }
    }

    /// <summary>Awaits an ending's waiter that nothing else awaits.</summary>
    /// <param name="ending">The waiter.</param>
    /// <returns>A task that completes when the waiter has, whatever it threw.</returns>
#pragma warning disable CA1031 // Do not catch general exception types
    private static async Task Observed(Task ending)
    {
        try
        {
            await ending.ConfigureAwait(false);
        }
        catch
        {
            // The same boundary DispatchTurn's Observe is, for the same reason: nothing awaits this, and a node must
            // not be taken off the air by the reporting of one agent's stop or restart.
        }
    }
#pragma warning restore CA1031

    /// <summary>Who asked for an ending: the node loop it is done for, and what that loop reports and starts with.</summary>
    /// <param name="Agent">The agent's name, as that node resolved it.</param>
    /// <param name="Project">The project that node serves, or null when it accepts every claim.</param>
    /// <param name="Catalogue">What that node's machine can start.</param>
    /// <param name="Output">Where that node reports.</param>
    /// <param name="Reporter">Reports a restarted agent's first turn to that node's broker, when there is one to tell.</param>
    /// <param name="Token">Stops that node.</param>
    /// <param name="CatalogueFile">The registry that node reads, read again when the ending restarts, or null to use <paramref name="Catalogue"/>.</param>
    /// <remarks>
    /// <b>One residents table serves every project <c>parley serve</c> runs, each with its own node loop</b>, so the asker
    /// of the ending a waiter does need not be the one whose loop started the waiter. The waiter does the ending in its
    /// asker's name, and when the loop it runs on stops, it is handed to the latest asker's (review, lens 1 run B on
    /// 5de89187: a later ending from another project was dropped when the first project's node stopped).
    /// </remarks>
    private sealed record Asker(
        AgentName Agent,
        string? Project,
        NodeCatalogue Catalogue,
        TextWriter Output,
        TurnReporter? Reporter,
        CancellationToken Token,
        string? CatalogueFile)
    {
        /// <summary>The same, with the registry read again where it can be.</summary>
        /// <param name="setups">What reads it, giving up on one another program holds: the loop this is asked in would wait with it.</param>
        /// <returns>The asker.</returns>
        public async Task<Asker> AfreshAsync(SetupWatch setups) =>
            CatalogueFile is not null && await setups.RegistryAsync(CatalogueFile).ConfigureAwait(false) is { } afresh
                ? this with { Catalogue = afresh }
                : this;

        /// <summary>Whether that node may still start a checkout, by the registry as it is now, and never by an older copy.</summary>
        /// <param name="identity">The checkout.</param>
        /// <returns>Null when the registry cannot be read now, so whether the person took the agent out is not known.</returns>
        /// <remarks>For an act nobody asked for, the node's own retry: the copy taken when the agent was last asked may hold
        /// an agent the person has since withdrawn (security pass on 3b742d64).</remarks>
        public bool? MayStartNow(AgentIdentity identity)
        {
            if (CatalogueFile is null)
            {
                return Catalogue.NamesIn(Project).ContainsKey(identity);
            }

            return NodeCatalogue.TryReadFrom(CatalogueFile, out var afresh, out _)
                ? afresh.NamesIn(Project).ContainsKey(identity)
                : null;
        }
    }

    /// <summary>What ending a resident is for, and how each step of it is said.</summary>
    /// <param name="NotRunning">Said when this node holds no live process for it.</param>
    /// <param name="Restarts">Whether it is started again once it has stopped.</param>
    /// <param name="Stopped">Said once it has stopped, when it is not started again.</param>
    /// <param name="Restarted">Said once it is running again.</param>
    /// <param name="For">What it was stopped for, in the lines that say it was not started again.</param>
    private sealed record Ending(string NotRunning, bool Restarts, string Stopped, string Restarted, string For)
    {
        /// <summary>Gets whether an agent at work past its turn's time is waited for, however long it works.</summary>
        /// <remarks>All but the node's own endings, which nobody asked for: whoever would not wait for one that is stuck says so (<see cref="EndingAsked.Hurry"/>).</remarks>
        public bool LetsFinish => ReferenceEquals(this, Stop) || ReferenceEquals(this, Restart) || ReferenceEquals(this, Moved);

        /// <summary>Gets whether this replaces the process because somebody asked for a start: whoever asked it wants that start, and a person's stop undoes it.</summary>
        public bool IsForAStart => ReferenceEquals(this, SetUp) || ReferenceEquals(this, Moved);

        /// <summary>A person's restart.</summary>
        public static readonly Ending Restart = new(
            "not restarted — this node is not running it.",
            Restarts: true,
            string.Empty,
            "restarted, as a person asked.",
            "a restart");

        /// <summary>A stop: the person's, or for the restart of the broker or the move of its repository.</summary>
        public static readonly Ending Stop = new(
            "not stopped — this node is not running it.",
            Restarts: false,
            "stopped, as asked. Nothing starts it until that is lifted.",
            string.Empty,
            "a stop");

        /// <summary>The node's own restart of an agent whose runner could not take turns.</summary>
        public static readonly Ending Retry = new(
            "not restarted — this node is not running it.",
            Restarts: true,
            string.Empty,
            "restarted, to see whether its runner can take turns again.",
            "a retry of its runner");

        /// <summary>The node's replacement of an agent started without Parley, whose setup has been put right since.</summary>
        public static readonly Ending SetUp = new(
            "not restarted — this node is not running it.",
            Restarts: true,
            string.Empty,
            "restarted, because it was started without Parley and its setup has been put right since.",
            "its repaired setup");

        /// <summary>The node's replacement of an agent whose repository was moved, by one in its new folder.</summary>
        public static readonly Ending Moved = new(
            "not restarted — this node is not running it.",
            Restarts: true,
            string.Empty,
            "restarted in the folder its repository was moved to.",
            "its repository's move");
    }

    /// <summary>What gets a node's agents working again once their runner can take turns (SPEC.md §11.1).</summary>
    /// <remarks>One for each table of processes, and it goes when the table does.</remarks>
    private sealed class Revival
    {
        private readonly ConcurrentDictionary<AgentIdentity, IReadOnlyList<Asker>> _askers = new();

        /// <summary>Makes one for a table.</summary>
        /// <param name="residents">The agents running here.</param>
        public Revival(ConcurrentDictionary<AgentIdentity, ResidentAgent> residents) =>
            Waits = new RunnerWaits(
                TimeProvider.System,
                identity => residents.TryGetValue(identity, out var now) && now.IsAlive ? now : null,
                (identity, resident) => RetryAsync(identity, resident, residents, this));

        /// <summary>Gets the agents whose runner cannot take turns.</summary>
        public RunnerWaits Waits { get; }

        /// <summary>Notes who last asked something of a checkout.</summary>
        /// <param name="identity">The checkout.</param>
        /// <param name="asker">Who asked.</param>
        public void Asked(AgentIdentity identity, Asker asker) =>
            _askers.AddOrUpdate(
                identity,
                [asker],
                (_, was) => [.. was.Where(one => one.Token != asker.Token && !one.Token.IsCancellationRequested), asker]);

        /// <summary>The last who asked something of a checkout, whose node loop still runs and may still start it.</summary>
        /// <param name="identity">The checkout.</param>
        /// <returns>Who, or null; and whether that is because the person took it out of every project that asked.</returns>
        /// <remarks>Nobody asks for this restart, so nothing but this stands between it and an agent the person withdrew.</remarks>
        public (Asker? Asker, bool Withdrawn) LastFor(AgentIdentity identity)
        {
            var live = _askers.TryGetValue(identity, out var askers)
                ? askers.Where(one => !one.Token.IsCancellationRequested).ToList()
                : [];
            var may = live.Select(one => (One: one, May: one.MayStartNow(identity))).ToList();

            // A registry that cannot be read now may have had the agent taken out of it: tried later, not by an older copy.
            if (may.Any(one => one.May is null))
            {
                return (null, false);
            }

            var asker = may.LastOrDefault(one => one.May == true).One;

            return (asker, asker is null && live.Count > 0);
        }

        /// <summary>Whether the node loop of anyone who asked something of a checkout still runs.</summary>
        /// <param name="identity">The checkout.</param>
        /// <returns>True when one does.</returns>
        public bool AnyLoopRuns(AgentIdentity identity) =>
            _askers.TryGetValue(identity, out var askers) && askers.Any(one => !one.Token.IsCancellationRequested);
    }

    private static readonly ConditionalWeakTable<
        ConcurrentDictionary<AgentIdentity, ResidentAgent>, Revival> Revivals = new();

    /// <summary>The processes whose client read a setup that starts no adapter, so they have no Parley tools while they run.</summary>
    private static readonly ConditionalWeakTable<ResidentAgent, object> LaunchedWithoutParley = new();

    // Asked of the file its own runner reads: .mcp.json names the agent for every runner, and starts the adapter only for one that reads it.
    private static bool StartsAdapter(string? workspace, string? command) =>
        LaunchConfiguration.TryRead(workspace, out var setup, out _)
        && (RunnerServers.FileOf(command, workspace!) is { } servers ? RunnerServers.Problem(servers) is null : setup.StartsAdapter);

    private static void NoteLaunch(ResidentAgent resident, bool adapter)
    {
        if (!adapter)
        {
            LaunchedWithoutParley.Add(resident, resident.Name);
        }
    }

    private static Revival RevivalFor(ConcurrentDictionary<AgentIdentity, ResidentAgent> residents) =>
        Revivals.GetValue(residents, static table => new Revival(table));

    /// <summary>The agents of a table whose runner cannot take turns.</summary>
    /// <param name="residents">The table.</param>
    /// <returns>Which are held, and when each is tried again.</returns>
    internal static RunnerWaits WaitsOf(ConcurrentDictionary<AgentIdentity, ResidentAgent> residents) => RevivalFor(residents).Waits;

    /// <summary>Whom the person has stopped, as each broker this table's nodes have reached last said (SPEC.md §11.1).</summary>
    /// <remarks>Kept beside the table, as <see cref="Shut"/> is.</remarks>
    private static readonly ConditionalWeakTable<
        ConcurrentDictionary<AgentIdentity, ResidentAgent>, StoppedHere> Stops = new();

    /// <summary>How long a start declined while its agent was stopped waits, once it is not, for the person's own start to come first.</summary>
    /// <remarks>Both would start the agent, and the later of the two buy it a second turn.</remarks>
    private static readonly TimeSpan DeclinedWaits = TimeSpan.FromSeconds(2);

    /// <summary>Takes a broker's word of whom the person has stopped, and asks again for what was declined of those it lets go.</summary>
    /// <param name="stopped">Every one that broker says is stopped, or null for none.</param>
    /// <param name="catalogue">What this machine can start, which is what resolves a name.</param>
    /// <param name="project">The project that broker serves, or null for a node that serves whatever it is asked.</param>
    /// <param name="residents">The agents running here.</param>
    /// <param name="onlyAt">
    /// The address the project is joined at, or null for a node that offers every agent of it. Given, the broker's word does not count for
    /// an agent that is in the project at another place.
    /// </param>
    /// <param name="ownAddress">Where this machine's own project of that name is, or null.</param>
    /// <param name="now">This machine's registry as it is now, or null when it could not be read.</param>
    internal static void TakeStopped(
        Wire.StoppedAgents? stopped,
        NodeCatalogue catalogue,
        string? project,
        ConcurrentDictionary<AgentIdentity, ResidentAgent> residents,
        string? onlyAt = null,
        string? ownAddress = null,
        NodeCatalogue? now = null)
    {
        IReadOnlyList<AgentIdentity>? there = null;
        IReadOnlyList<AgentIdentity> elsewhere = [];

        if (onlyAt is not null && project is not null)
        {
            catalogue = (now ?? catalogue).OnlyAt(project, onlyAt, ownAddress);
            there = catalogue.StartableIn(project);
            elsewhere = [.. (now?.StartableIn(project) ?? []).Except(there)];
        }

        var named = new List<AgentIdentity>();
        var aside = new List<AgentIdentity>();

        foreach (var entry in stopped?.Agents ?? [])
        {
            if (AgentIdentity.TryRead(entry.Identity, out var said)
                || (AgentName.TryCreate(entry.Agent, out var agent) && Resolve(catalogue, project, agent, string.Empty, out said, out _)))
            {
                if (there?.Contains(said) != false)
                {
                    named.Add(said);
                }
                else if (now is not null && !elsewhere.Contains(said))
                {
                    // In the project nowhere: it may be put back before this node looks again.
                    aside.Add(said);
                }
            }
        }

        var here = Stops.GetOrCreateValue(residents);

        foreach (var identity in here.Say(project ?? string.Empty, named, PlaceOf(onlyAt, ownAddress), there, aside))
        {
            _ = Observed(AgainAsync(here, identity));
        }
    }

    /// <summary>Which of a project's places a loop joins, as <see cref="StoppedHere"/> keeps them.</summary>
    /// <param name="onlyAt">The address it is joined at, or null.</param>
    /// <param name="ownAddress">Where this machine's own project is, or null.</param>
    /// <returns>The address, or empty for this machine's own project, which is one place whatever its address becomes.</returns>
    private static string PlaceOf(string? onlyAt, string? ownAddress) =>
        onlyAt is null || string.Equals(onlyAt, ownAddress, StringComparison.Ordinal) ? string.Empty : onlyAt;

    /// <summary>Lets go of what a project said of whom the person has stopped, once it is no longer on this machine (SPEC.md §11.1).</summary>
    /// <param name="project">The project, whose loop has ended.</param>
    /// <param name="residents">The agents running here.</param>
    /// <param name="ownOnly">Whether only this machine's own project of that name has gone.</param>
    /// <remarks>Never for one that is only away: a stop ends by a word, and never by silence.</remarks>
    internal static void ForgetProject(
        string project, ConcurrentDictionary<AgentIdentity, ResidentAgent> residents, bool ownOnly = false)
    {
        if (Stops.TryGetValue(residents, out var here))
        {
            foreach (var identity in here.Forget(project, ownOnly))
            {
                _ = Observed(AgainAsync(here, identity));
            }
        }
    }

    // Not ended with the project whose stop ended: the start may be another's, and ends with that one.
    private static async Task AgainAsync(StoppedHere here, AgentIdentity identity)
    {
        await Task.Delay(DeclinedWaits, CancellationToken.None).ConfigureAwait(false);

        if (here.TakeDeclined(identity) is { } ask)
        {
            await ask().ConfigureAwait(false);
        }
    }

    /// <summary>The project in which the person has stopped a checkout, by the brokers this process has reached.</summary>
    /// <param name="identity">The checkout.</param>
    /// <param name="catalogueFile">This machine's registry, or null where the node reads none.</param>
    /// <param name="residents">The agents running here.</param>
    /// <returns>The project, empty where the node has no name for it, or null when it may be started.</returns>
    /// <remarks>
    /// The word of a project that the person took the checkout out of on this machine counts no more: nothing there could lift it.
    /// </remarks>
    private static async Task<string?> StoppedInAsync(
        AgentIdentity identity, string? catalogueFile, ConcurrentDictionary<AgentIdentity, ResidentAgent> residents)
    {
        if (!Stops.TryGetValue(residents, out var here) || here.In(identity) is not { Count: > 0 } projects)
        {
            return null;
        }

        var registry = catalogueFile is null ? null : await SetupsOf(residents).RegistryAsync(catalogueFile).ConfigureAwait(false);

        return projects.FirstOrDefault(project =>
            project.Length == 0
            || registry is null
            || !registry.Identities.Contains(identity)
            || registry.StartableIn(project).Contains(identity));
    }

    /// <summary>Gives a process just launched its first turn, or ends it where the person stopped the agent while it was being launched.</summary>
    /// <param name="launched">The process, in the table already.</param>
    /// <param name="identity">The checkout.</param>
    /// <param name="residents">The agents running here.</param>
    /// <param name="asker">Who asked for the start.</param>
    /// <param name="because">Why it was asked for.</param>
    /// <returns>A task that completes when the turn has been given, or the ending handed off.</returns>
    /// <remarks>
    /// <b>Called under <see cref="Residency"/>, once every project has been told of the launch.</b> A stop is looked for before the
    /// launch, and one whose word came after that look was missed: its own broker had seen no process to ask an ending of.
    /// </remarks>
    private static async Task GiveFirstTurnAsync(
        ResidentAgent launched, AgentIdentity identity, ConcurrentDictionary<AgentIdentity, ResidentAgent> residents, Asker asker, string because)
    {
        if (await StoppedInAsync(identity, asker.CatalogueFile, residents).ConfigureAwait(false) is not { } stoppedIn)
        {
            DispatchTurn(launched, identity, residents, asker);

            return;
        }

        await asker.Output.WriteLineAsync(
            $"  {asker.Agent.Value}: given no turn and stopped again, because the person stopped it{In(stoppedIn)} meanwhile.").ConfigureAwait(false);
        await DeclineAsync(identity, asker, residents, because, stoppedIn).ConfigureAwait(false);
        EndingsAsked.Add(launched, new EndingAsked(Ending.Stop, asker));
        _ = Observed(EndWhenIdleAsync(identity, launched, Ending.Stop, asker, residents));
    }

    private static string In(string project) => project.Length == 0 ? string.Empty : $" in {project}";

    /// <summary>Keeps a start that is not made because its agent is stopped, and tells the broker that asked that none is coming.</summary>
    /// <param name="identity">The agent.</param>
    /// <param name="asker">Who asked.</param>
    /// <param name="residents">The agents running here.</param>
    /// <param name="because">Why it is started once it is stopped nowhere any more, for the log.</param>
    /// <param name="stoppedIn">The project it is stopped in.</param>
    /// <returns>A task that completes when the broker has been told.</returns>
    private static async Task DeclineAsync(
        AgentIdentity identity, Asker asker, ConcurrentDictionary<AgentIdentity, ResidentAgent> residents, string because, string stoppedIn)
    {
        // Through the queue for memory like any start (SPEC.md §11.6): asked straight, it came up while the person was told that it waits.
        var here = Stops.GetOrCreateValue(residents);
        var letGo = here.Declined(identity, asker.Project, () => MemoryGate.For(residents).PassAsync(
            asker.Agent.Value, asker.Project, person: false,
            () => StartAsync(
                new Wire.StartAgent { Agent = asker.Agent.Value, Identity = identity.ToString(), Because = because },
                asker.Catalogue, asker.Project, residents, asker.Output, asker.Token, asker.Reporter, asker.CatalogueFile),
            (wait, sequence) => asker.Reporter?.MemoryAsync(asker.Agent.Value, wait, sequence) ?? Task.CompletedTask,
            asker.Output, asker.Token), asker.Token, stoppedIn);

        // The last stop ended between the look at it and this, and found nothing kept to ask for again.
        if (letGo)
        {
            _ = Observed(AgainAsync(here, identity));
        }

        if (asker.Reporter is not null)
        {
            var standing = SetupsOf(residents).Standing(identity)
                ?? new SetupStanding(null, BackgroundSnapshot.NextSequence(), Starting: false);

            await asker.Reporter.SetupAsync(asker.Agent, identity, standing, kept: true).ConfigureAwait(false);
        }
    }

    /// <summary>Lets go of a start kept while its agent was stopped, where the person's own start is asked and nothing says stopped any more.</summary>
    /// <param name="start">The person's start.</param>
    /// <param name="catalogue">What this machine can start, which is what resolves a name.</param>
    /// <param name="project">The project that asked, or null for a node that serves whatever it is asked.</param>
    /// <param name="residents">The agents running here.</param>
    internal static void ReplaceDeclined(
        Wire.StartAgent start, NodeCatalogue catalogue, string? project, ConcurrentDictionary<AgentIdentity, ResidentAgent> residents)
    {
        if (Stops.TryGetValue(residents, out var here)
            && AgentName.TryCreate(start.Agent, out var agent)
            && Resolve(catalogue, project, agent, start.Identity, out var identity, out _))
        {
            _ = here.TakeDeclined(identity);
        }
    }

    /// <summary>Lets go of a start kept while its agent was stopped, which a broker no longer wants made.</summary>
    /// <param name="forget">Whose, and whether a session somebody opened is why: that one is open for every project, so whichever asked.</param>
    /// <param name="catalogue">What this machine can start, which is what resolves a name.</param>
    /// <param name="project">The project that broker serves, or null for a node that serves whatever it is asked.</param>
    /// <param name="residents">The agents running here.</param>
    /// <returns>Whether one was kept.</returns>
    internal static bool ForgetDeclined(
        Wire.ForgetWaiting forget, NodeCatalogue catalogue, string? project, ConcurrentDictionary<AgentIdentity, ResidentAgent> residents) =>
        Stops.TryGetValue(residents, out var here)
        && AgentName.TryCreate(forget.Agent, out var agent)
        && Resolve(catalogue, project, agent, string.Empty, out var identity, out _)
        && here.ForgetDeclined(identity, project, whoeverAsked: forget.StartOnly);

    private static readonly ConditionalWeakTable<
        ConcurrentDictionary<AgentIdentity, ResidentAgent>, SetupWatch> Setups = new();

    /// <summary>The one watch over the checkouts a table's nodes start, whichever project asked (feature 065).</summary>
    internal static SetupWatch SetupsOf(ConcurrentDictionary<AgentIdentity, ResidentAgent> residents) =>
        Setups.GetValue(residents, static table => new SetupWatch(
            TimeProvider.System,
            (identity, standing) => TellSetupAsync(table, identity, null, standing),
            () => Shut.TryGetValue(table, out _)));

    /// <summary>Reads a checkout's setup before anything is spent on it, and says what it found.</summary>
    /// <param name="identity">The checkout.</param>
    /// <param name="asker">Who asked for the start.</param>
    /// <param name="residents">The agents running here.</param>
    /// <param name="running">Whether its process is running and stays so, where the caller says what came of the restart.</param>
    /// <param name="goesOn">Whether it was moved, and its process goes on in the old folder until this is put right.</param>
    /// <returns>Why its tools would have no name, or null when it may start.</returns>
    /// <remarks>
    /// <para>Nothing is read where no registry file is: the rule is about what the agent's tools will find in it.</para>
    /// <para>
    /// <b>No broker is told with a turn given to one that goes on.</b> To a broker a wrong setup means that no turn is coming, so
    /// told at each, it would ask for another at every message. A start made once the process has gone tells it, and so does the
    /// watch when the reason changes.
    /// </para>
    /// </remarks>
    private static async Task<SetupProblem?> WrongAsync(
        AgentIdentity identity,
        Asker asker,
        ConcurrentDictionary<AgentIdentity, ResidentAgent> residents,
        bool running = false,
        bool goesOn = false)
    {
        if (asker.CatalogueFile is not { } registry || asker.Catalogue.WorkspaceFor(identity) is not { Length: > 0 } folder)
        {
            return null;
        }

        var (standing, newly) = await SetupsOf(residents).LookAsync(identity, registry, folder, asker.Token).ConfigureAwait(false);

        if (newly && !running)
        {
            // Told once, not at every message: the reason stands on every screen until it is put right, unless a session of it is attached.
            await asker.Output.WriteLineAsync(
                $"  {asker.Agent.Value}: {(goesOn ? "was moved, and goes on as it is, since it cannot be started again yet" : "not started")}: "
                + $"{Inert.Line(SetupHolds.Reason(standing.Problem!.Kind))} ({Inert.Line(standing.Problem.Path)}). It is read again "
                + $"every {SetupWatch.LookEvery.TotalSeconds:0} seconds, and "
                + (goesOn ? "the agent is started there" : "starts by itself for what is waiting")
                + " once that is put right.").ConfigureAwait(false);
        }

        if (standing.MayApproveItself && !running && !goesOn)
        {
            await asker.Output.WriteLineAsync(
                $"  {asker.Agent.Value}: Antigravity's settings do not choose request review, so it may run commands without asking "
                + "(docs/runners.md in Parley's repository).").ConfigureAwait(false);
        }

        if (!goesOn || standing.Problem is null)
        {
            await TellSetupAsync(residents, identity, asker, standing).ConfigureAwait(false);
        }

        return standing.Problem;
    }

    /// <summary>Tells every project that starts a checkout what was read of it, the one that asked first.</summary>
    private static async Task TellSetupAsync(
        ConcurrentDictionary<AgentIdentity, ResidentAgent> residents, AgentIdentity identity, Asker? asker, SetupStanding? standing)
    {
        if (standing is null)
        {
            return;
        }

        if (asker?.Reporter is { } first)
        {
            await first.SetupAsync(asker.Agent, identity, standing).ConfigureAwait(false);
        }

        foreach (var (reporter, role) in Boards.GetOrCreateValue(residents).Starting(identity))
        {
            if (AgentName.TryJoin(role, reporter.Machine, out var named))
            {
                await reporter.SetupAsync(named, identity, standing).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Tells a project that has just joined what is held of the checkouts it starts.</summary>
    private static async Task AnnounceSetupsAsync(
        ConcurrentDictionary<AgentIdentity, ResidentAgent> residents,
        IReadOnlyDictionary<AgentIdentity, string> named,
        string? project,
        string machine,
        TurnReporter joined)
    {
        var setups = SetupsOf(residents);
        var stops = Stops.GetOrCreateValue(residents);

        foreach (var (identity, role) in named)
        {
            // A broker that started again, or that this node was away from, may not know that a start is kept, and somebody may have
            // opened the agent meanwhile.
            var kept = stops.Keeps(identity, project);
            var standing = setups.Standing(identity) ?? (kept ? new SetupStanding(null, BackgroundSnapshot.NextSequence(), Starting: false) : null);

            if (standing is not null && AgentName.TryJoin(role, machine, out var agent))
            {
                await joined.SetupAsync(agent, identity, standing, kept).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Restarts an agent whose runner could not take turns, unless a person has asked something else of it.</summary>
    /// <param name="identity">The agent.</param>
    /// <param name="resident">The process to replace.</param>
    /// <param name="residents">The agents running here.</param>
    /// <param name="revival">Who last asked something of it.</param>
    /// <returns>What came of it.</returns>
    /// <remarks>
    /// <para>
    /// <b>It gives way, where a person's ending replaces</b> (<see cref="Supersede"/>). A stop waiting for the
    /// turn to end is the person's word, and a restart put in its place would start an agent they had stopped. One asked
    /// after this waits behind it in the ordinary way, and replaces it.
    /// </para>
    /// <para>
    /// <b>Why it was wanted is looked at again once the turn is over</b>, which may be many minutes later. An agent whose
    /// runner answered in that very turn needs no restart, and one would end the background work it has started since; and
    /// the person may have withdrawn it meanwhile.
    /// </para>
    /// </remarks>
    private static async Task<TryOutcome> RetryAsync(
        AgentIdentity identity,
        ResidentAgent resident,
        ConcurrentDictionary<AgentIdentity, ResidentAgent> residents,
        Revival revival)
    {
        var (asker, gone) = revival.LastFor(identity);

        if (asker is null)
        {
            return gone ? TryOutcome.Never : TryOutcome.Later;
        }

        // As a person's restart (ReplaceWhenIdleAsync): tried again in its turn, once its setup is right.
        var afresh = await asker.AfreshAsync(SetupsOf(residents)).ConfigureAwait(false);

        if (await WrongAsync(identity, afresh, residents, running: true).ConfigureAwait(false) is not null)
        {
            return TryOutcome.Later;
        }

        var asked = new EndingAsked(Ending.Retry, asker);
        var outcome = TryOutcome.InHand;

        await Residency.WaitAsync(asker.Token).ConfigureAwait(false);

        try
        {
            if (!residents.TryGetValue(identity, out var held)
                || !ReferenceEquals(held, resident)
                || !held.IsAlive
                || held.IsStopping
                || EndingsAsked.TryGetValue(held, out _))
            {
                return TryOutcome.InHand;
            }

            EndingsAsked.Add(held, asked);
        }
        finally
        {
            _ = Residency.Release();
        }

        await EndWhenIdleAsync(identity, resident, Ending.Retry, asker, residents, StillWanted).ConfigureAwait(false);

        return outcome;

        // Asked while the turn is held, so it takes only the ending's own lock and never waits for the gate; again once the
        // process has gone, just before the restart, where only who still starts it counts, since a process that has gone
        // answers nothing; and when the loop it was made in ends (HandedOnAsync, which holds the gate already). The project
        // it finds is the one the restart is made for (EndWhenIdleAsync reads asked.Asker after it).
        bool StillWanted()
        {
            lock (asked)
            {
                // A person's ending took its place, and is done whatever the runner shows.
                if (!ReferenceEquals(asked.Latest, Ending.Retry))
                {
                    return true;
                }

                var (still, withdrawn) = revival.LastFor(identity);

                if (still is not null && (!resident.IsAlive || resident.Standing is not { Problem: null }))
                {
                    asked.Asker = still;

                    return true;
                }

                outcome = withdrawn ? TryOutcome.Never : still is null ? TryOutcome.Later : TryOutcome.InHand;
                asked.GivenUp = true;
                _ = EndingsAsked.Remove(resident);

                return false;
            }
        }
    }

    /// <summary>Says in a node's log why an agent's runner cannot take turns.</summary>
    /// <param name="kind">Why.</param>
    /// <returns>The words, never the runner's own, which stay off a log that is kept for good.</returns>
    private static string Why(RunnerProblemKind kind) => kind switch
    {
        RunnerProblemKind.SignedOut => "nobody is signed in to it on this machine",
        RunnerProblemKind.OutOfCredit => "its account is out of credit",
        _ => "its account has reached a usage limit",
    };

    /// <summary>The ending a resident's one waiter will do once its turn is over: the latest asked.</summary>
    /// <param name="latest">The ending asked first.</param>
    /// <param name="asker">Who asked it.</param>
    /// <remarks>
    /// Read and written under <see cref="Residency"/>. A retry of the node's own is given up with the turn held, where that
    /// gate cannot be waited for, so replacing one and giving one up are also done under a lock on this.
    /// </remarks>
    private sealed class EndingAsked(Ending latest, Asker asker)
    {
        /// <summary>Gets or sets whether its waiter gave it up, so an ending asked now needs a waiter of its own.</summary>
        public bool GivenUp { get; set; }

        /// <summary>Gets whether the node asked the first ending by itself, so that nobody waits for the start it makes.</summary>
        public bool ByTheNode { get; init; }

        /// <summary>Gets or sets the ending the waiter does.</summary>
        public Ending Latest { get; set; } = latest;

        /// <summary>Gets or sets who asked the ending the waiter does, in whose name it is done.</summary>
        public Asker Asker { get; set; } = asker;

        private readonly CancellationTokenSource _disturbed = new();
        private bool _made;

        /// <summary>Gets what ends the wait for the turn: it is not to be waited for any more, or the ending was taken back.</summary>
        public CancellationToken Disturbed => _disturbed.Token;

        /// <summary>Has the process ended without waiting for its turn. An ending that takes this one's place later does not wait either.</summary>
        public void Hurry() => _disturbed.Cancel();

        /// <summary>Says that the ending is being made now, which nothing takes back any more.</summary>
        /// <returns>False when it was given up first, and the process stays.</returns>
        public bool Make()
        {
            lock (this)
            {
                return !GivenUp && (_made = true);
            }
        }

        /// <summary>Takes the ending back, unless it is being made or was not to wait.</summary>
        /// <returns>Whether the process stays.</returns>
        public bool TakeBack()
        {
            lock (this)
            {
                if (_made || GivenUp || _disturbed.IsCancellationRequested)
                {
                    return false;
                }

                GivenUp = true;
            }

            _disturbed.Cancel();

            return true;
        }

        /// <summary>Gets who else has asked for a start that no stop has undone since.</summary>
        /// <remarks>
        /// Kept here and not on the process, so that a later stop, or the waiter being dropped, forgets them with it.
        /// </remarks>
        public List<Asker> Starts { get; } = [];

        /// <summary>Everybody whose start is still to be made.</summary>
        public IReadOnlyList<Asker> Wanting() => Latest.IsForAStart ? [.. Starts, Asker] : [.. Starts];

        /// <summary>Gets the last of <see cref="Starts"/> whose node loop still runs, or null when there is none.</summary>
        public Asker? LiveStart => Starts.LastOrDefault(static start => !start.Token.IsCancellationRequested);
    }

    /// <summary>The resident each waiting ending is for; a resident with none has no waiter.</summary>
    /// <remarks>Weak, so a resident that is gone takes its entry with it.</remarks>
    private static readonly ConditionalWeakTable<ResidentAgent, EndingAsked> EndingsAsked = new();

    /// <summary>Records an ending asked while another waits for the same resident's turn, and says what will be done.</summary>
    /// <param name="asked">What the waiter will do.</param>
    /// <param name="ending">The ending asked now.</param>
    /// <param name="asker">Who asked it.</param>
    /// <returns>The line to report, or null when the waiter gave up and this ending needs one of its own.</returns>
    /// <remarks>
    /// <b>The latest wins.</b> A person's later word replaces their earlier one, and its asker becomes the one it is done
    /// for: that node's catalogue starts a restart, and that node's loop keeps the waiter going if the first asker's stops.
    /// </remarks>
    private static string? Supersede(EndingAsked asked, Ending ending, Asker asker)
    {
        lock (asked)
        {
            if (asked.GivenUp)
            {
                return null;
            }

            var earlier = asked.Latest;

            // A start asked before a stop is undone by it. One asked twice is wanted by both, and a restart
            // makes it too, so it is kept for when the restart's own node loop ends first.
            if (!ending.Restarts)
            {
                asked.Starts.Clear();
            }
            else if (earlier.IsForAStart)
            {
                asked.Starts.Add(asked.Asker);
            }

            asked.Latest = ending;
            asked.Asker = asker;

            return ReferenceEquals(earlier, ending)
                ? $"{ending.For} was asked again; it is still waiting for its turn to end."
                : $"{ending.For} was asked while {earlier.For} waited for its turn to end, so {ending.For} is what is done.";
        }
    }

    /// <summary>Waits for an agent's turn to end, stops it, and starts it again unless it was only stopped.</summary>
    /// <returns>A task that completes when the new process is running, it was stopped and left, or the wait was given up and the
    /// process left running: for a moved agent whose turn left background work.</returns>
    private static async Task EndWhenIdleAsync(
        AgentIdentity identity,
        ResidentAgent resident,
        Ending ending,
        Asker asker,
        ConcurrentDictionary<AgentIdentity, ResidentAgent> residents,
        Func<bool>? stillWanted = null)
    {
        var givenUp = false;
        Asker? owedATurn = null;
        var waits = EndingsAsked.TryGetValue(resident, out var first) ? first : null;

        try
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(asker.Token, waits?.Disturbed ?? CancellationToken.None);

            try
            {
                // Made or taken back, never both: Make is the last look, with the turn held.
                _ = await resident.ShutdownWhenIdleAsync(
                    ShutdownGrace,
                    () => !(givenUp = stillWanted?.Invoke() == false || StillAtWork() || waits?.Make() == false),
                    patience.Token,
                    () => (EndingsAsked.TryGetValue(resident, out var latest) ? latest.Latest : ending).LetsFinish)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (waits is not null && waits.Disturbed.IsCancellationRequested && !asker.Token.IsCancellationRequested)
            {
                givenUp = !waits.Make();

                if (!givenUp)
                {
                    // Not to be waited for: told to quit in the middle of its turn, and killed when it has not gone in time.
                    _ = await resident.ShutdownAsync(ShutdownGrace, CancellationToken.None).ConfigureAwait(false);
                }
            }

            if (givenUp)
            {
                // Whoever asked for it meanwhile is given a turn by the process that stays. The node looks again by itself.
                if (owedATurn is not null)
                {
                    DispatchTurn(resident, identity, residents, owedATurn);
                }

                return;
            }

            await Residency.WaitAsync(asker.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (asker.Token.IsCancellationRequested)
        {
            // The node loop this waiter ran on has stopped. A later asker's may not have, and the waiter goes on in its name.
            if (await HandedOnAsync(identity, resident, residents, stillWanted).ConfigureAwait(false))
            {
                return;
            }

            throw;
        }
        catch
        {
            // No waiter now, so an ending asked later is not handed to one that will never act on it.
            _ = EndingsAsked.Remove(resident);

            throw;
        }

        try
        {
            // **The latest ending asked, and its asker, taken under the gate they were written under** (Supersede), so one
            // asked after this finds the resident gone and says so rather than being handed to a waiter that has already read.
            Asker? start = null;

            if (EndingsAsked.TryGetValue(resident, out var asked))
            {
                ending = asked.Latest;
                asker = asked.Asker;
                start = asked.LiveStart;
                _ = EndingsAsked.Remove(resident);

                // Started for a loop that has ended, the new process would be given no turn.
                if (ending.Restarts && start is not null && asker.Token.IsCancellationRequested)
                {
                    asker = start;
                }
            }

            var (agent, _, catalogue, output, reporter, _, catalogueFile) = asker;

            // A start that got here first found the process gone and replaced it, which already reads the launch
            // configuration afresh — so there is nothing left to do, and the corpse is the start's to dispose.
            if (!residents.TryGetValue(identity, out var current) || !ReferenceEquals(current, resident))
            {
                return;
            }

            _ = residents.TryRemove(identity, out _);
            await resident.DisposeAsync().ConfigureAwait(false);

            // A stop starts nothing, unless a start was asked for while the process was going (StartAsync): that start was
            // not made then, so it is made now, as a restart is.
            var wanted = !ending.Restarts && (resident.StartAskedWhileStopping || start is not null);

            if (!ending.Restarts)
            {
                await output.WriteLineAsync($"  {agent.Value}: {ending.Stopped}").ConfigureAwait(false);

                if (!wanted)
                {
                    return;
                }

                if (start is not null)
                {
                    asker = start;
                    (agent, _, catalogue, output, reporter, _, catalogueFile) = asker;
                }
            }

            // A node that has swept starts nothing more (see StartAsync).
            if (Shut.TryGetValue(residents, out _))
            {
                await output.WriteLineAsync($"  {agent.Value}: stopped, and not restarted — this node is stopping.")
                    .ConfigureAwait(false);

                return;
            }

            // Stopped in another project meanwhile, whose broker the asker's cannot see (SPEC.md §11.1).
            if (await StoppedInAsync(identity, catalogueFile, residents).ConfigureAwait(false) is { } stoppedIn)
            {
                await output.WriteLineAsync(
                    $"  {agent.Value}: stopped, and not started again, because the person stopped it{In(stoppedIn)}.").ConfigureAwait(false);
                await DeclineAsync(identity, asker, residents, "a start was asked for while it was stopped", stoppedIn).ConfigureAwait(false);

                return;
            }

            // **The node's own retry asks again, now, by the same rule as before the stop** (RetryAsync's StillWanted, SPEC.md
            // §11.1 item 4): nobody asked for it, and the stop can take seconds, in which the person can take the agent out of
            // every project, or the registry can stop being readable. Then it is not started, and the try says why.
            if (ReferenceEquals(ending, Ending.Retry))
            {
                if (stillWanted?.Invoke() == false)
                {
                    await output.WriteLineAsync(RetryLetGo(agent)).ConfigureAwait(false);

                    return;
                }

                // The project that asked can be one of those that let it go, and the check names one that still starts
                // it: the restart, its log line, its launch report and its first turn are made in that project's name.
                if (asked is not null && !ReferenceEquals(asked.Asker, asker))
                {
                    asker = asked.Asker;
                    (agent, _, catalogue, output, reporter, _, catalogueFile) = asker;
                }
            }

            // **A restart reads the registry entry afresh** (SPEC.md §10.2 `restart`): the person restarts an agent to pick
            // up a change, and the loop's copy is refreshed only when the names it announces change, so a new command or
            // folder would otherwise be missed. A file that cannot be read now keeps the loop's copy.
            if (catalogueFile is not null && await SetupsOf(residents).RegistryAsync(catalogueFile).ConfigureAwait(false) is { } afresh)
            {
                catalogue = afresh;
            }

            // As at a start (feature 065): the new process would have no name, where the one that has gone had.
            if (await WrongAsync(identity, asker with { Catalogue = catalogue }, residents).ConfigureAwait(false)
                is not null)
            {
                return;
            }

            // Once more, as at a start: the folder just found right is the registry's own, which can be newer than the copy above.
            catalogue = (await (asker with { Catalogue = catalogue }).AfreshAsync(SetupsOf(residents)).ConfigureAwait(false)).Catalogue;

            if (catalogue.CommandFor(identity) is not { } command)
            {
                await output.WriteLineAsync(
                    $"  {agent.Value}: stopped for {ending.For}, and this machine no longer has a way to start it.")
                    .ConfigureAwait(false);

                return;
            }

            // As at a start (StartAsync): never restarted in a folder that leads off this machine. The agent's own answer
            // asks for this restart, and its folder can have been swapped for a link to a share in the meantime (review,
            // lens 2 round 16).
            if (catalogue.WorkspaceFor(identity) is { Length: > 0 } elsewhere
                && LocalOpen.Folder(elsewhere) != LocalOpenStatus.Opened)
            {
                await output.WriteLineAsync(
                    $"  {agent.Value}: stopped for {ending.For}, and not restarted — its workspace {Inert.Line(elsewhere)} "
                    + "leads to another machine or could not be checked.").ConfigureAwait(false);

                return;
            }

            // A restart, the person's or this node's own retry, keeps what the broker heard of the runner until the new
            // process says; a start asked while the process was going is a start (SPEC.md §11.6). So is a restart as
            // another runner, of which that reason says nothing.
            var launch = BackgroundSnapshot.NextSequence();
            var freshStart = !ending.Restarts || resident.Runner != AgentRunner.FromCommand(command);
            var launched = reporter is null
                ? null
                : await reporter.LaunchAsync(agent, launch, freshStart).ConfigureAwait(false);
            ResidentAgent restarted;
            var adapter = StartsAdapter(catalogue.WorkspaceFor(identity), command);
            var workspace = catalogue.WorkspaceFor(identity) ?? Directory.GetCurrentDirectory();

            try
            {
                restarted = Watched(
                    ResidentAgent.Start(
                        agent,
                        InvocationCommand.Parse(command),
                        workspace,
                        TimeProvider.System,
                        launched),
                    identity,
                    residents,
                    output);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // As a start says it (StartAsync): otherwise the old process is gone and the log says nothing of why no new one runs.
                await output.WriteLineAsync(
                    $"  {agent.Value}: stopped for {ending.For}, and could not be started again — {Inert.Line(exception.Message)}")
                    .ConfigureAwait(false);

                return;
            }

            NoteLaunch(restarted, adapter);
            WaitsOf(residents).ReplacedBy(identity, launch, held => held.Runner != restarted.Runner);
            residents[identity] = restarted;

            // As at a start, and after it is in the table, as there (lens 1 run 109): every project joined here that starts
            // this checkout learns its new token, and one joining meanwhile finds it in the table.
            await TellJoinedAsync(residents, identity, restarted, launch, freshStart).ConfigureAwait(false);

            await output.WriteLineAsync(
                $"  {agent.Value}: {(wanted ? "started again, for the start that was asked for while it was stopping." : ending.Restarted)}")
                .ConfigureAwait(false);

            // **And given a turn, as a fresh start is** (StartAsync). A turn asked for while the old process was stopping
            // queued on it and came back died, and the broker's wake stays claimed until a drain — so without this the
            // restarted agent would sit on mail nothing asks it to read.
            await GiveFirstTurnAsync(restarted, identity, residents, asker, "a start was asked for while it was stopped").ConfigureAwait(false);
        }
        finally
        {
            _ = Residency.Release();
        }

        // The turn a moved agent was waited for can leave work in the background, which is waited for too (MovedFromAsync).
        // Asked while the turn is held, so under the ending's own lock only, as a retry's StillWanted is.
        bool StillAtWork()
        {
            if (!resident.IsAlive || !resident.HasBackgroundWork || !EndingsAsked.TryGetValue(resident, out var waiting))
            {
                return false;
            }

            lock (waiting)
            {
                if (!ReferenceEquals(waiting.Latest, Ending.Moved))
                {
                    return false;
                }

                waiting.GivenUp = true;
                _ = EndingsAsked.Remove(resident);

                var nobodyAsked = waiting.ByTheNode && waiting.Starts.Count == 0;
                owedATurn = nobodyAsked || waiting.Asker.Token.IsCancellationRequested ? waiting.LiveStart : waiting.Asker;

                return true;
            }
        }
    }

    /// <summary>Hands a waiter whose node loop has stopped to the latest asker's, or ends it.</summary>
    /// <param name="identity">The agent.</param>
    /// <param name="resident">The process the waiter was waiting to end.</param>
    /// <param name="residents">The agents running here.</param>
    /// <param name="stillWanted">As the waiter was given it.</param>
    /// <returns>
    /// True when a new waiter goes on in the name of the latest asker, of a project that asked for a start since, or for the node's
    /// own retry of one that still starts the agent; false when there is no waiter now.
    /// </returns>
    /// <remarks>
    /// <para>
    /// <b>The last ending asked during one turn is done</b> (SPEC.md §11.1), and the loop that started the waiter is not
    /// always the latest asker's: <c>parley serve</c> keeps one residents table for every project, and a project's node
    /// stops when the project is removed or its broker is restarted. Without this the later ending was dropped after the
    /// node had said it was what is done, and the old process ran on, a stopped one included.
    /// </para>
    /// <para>
    /// <b>Taken with no token</b>, since the one the waiter had is the one that has just been cancelled, and under the gate
    /// <see cref="Supersede"/> writes under, so an ending asked meanwhile is either read here or finds no waiter and starts
    /// its own. A waiter is handed on only while its resident is still the one in the table and a loop still runs that asked
    /// the latest ending, or a start since; anything else ends it, as a stopping node always did.
    /// </para>
    /// <para>
    /// <b>The node's own retry is the exception:</b> nobody asked for it, so it goes on for whichever project still starts
    /// the agent, by the check made just before a restart, and says so in the log when none does.
    /// </para>
    /// </remarks>
    private static async Task<bool> HandedOnAsync(
        AgentIdentity identity,
        ResidentAgent resident,
        ConcurrentDictionary<AgentIdentity, ResidentAgent> residents,
        Func<bool>? stillWanted)
    {
        Ending? ending = null;
        Asker? next = null;
        Asker? letGo = null;
        var loopsEnded = false;

        await Residency.WaitAsync(CancellationToken.None).ConfigureAwait(false);

        try
        {
            // **The node's own retry asks again who still starts it** (RetryAsync's StillWanted): nobody asked for it, so the
            // loop it was made in ending is no reason to leave it stopped while another project's still runs. The check
            // names that project's asker, or gives the retry up, as it would just before the restart.
            if (stillWanted is not null
                && EndingsAsked.TryGetValue(resident, out var retry)
                && retry.Asker.Token.IsCancellationRequested)
            {
                // Read before the check, so one that dies after its runner answered is not said to have been let go.
                var gone = !resident.IsAlive;

                if (!stillWanted() && gone)
                {
                    letGo = retry.Asker;

                    // A stopping node ends every loop before it sweeps: then no project was asked, and the line says so.
                    loopsEnded = !RevivalFor(residents).AnyLoopRuns(identity);
                }
            }

            // What the ended loop asked goes with it, but not a start another project's loop asked for since.
            if (EndingsAsked.TryGetValue(resident, out var waiting)
                && waiting.Asker.Token.IsCancellationRequested
                && waiting.LiveStart is { } start)
            {
                if (resident.IsStopping)
                {
                    // Its process is going or gone, so the ending is done and the start made after it, in the name of who asked it.
                    waiting.Asker = start;
                }
                else if (waiting.Latest.Restarts
                    || await MovedFromAsync(resident, identity, start.CatalogueFile, residents).ConfigureAwait(false))
                {
                    waiting.Latest = waiting.Latest.Restarts ? waiting.Latest : Ending.Moved;
                    waiting.Asker = start;
                }
                else if (LaunchedWithoutParley.TryGetValue(resident, out _)
                    && StartsAdapter(start.Catalogue.WorkspaceFor(identity), start.Catalogue.CommandFor(identity)))
                {
                    // Given the start as a turn, it would have no tools for it (StartAsync).
                    waiting.Latest = Ending.SetUp;
                    waiting.Asker = start;
                }
                else if (residents.TryGetValue(identity, out var kept) && ReferenceEquals(kept, resident) && resident.IsAlive)
                {
                    // Nothing ends it now, so the start is a turn for the process that runs.
                    DispatchTurn(resident, identity, residents, start);
                }
            }

            if (EndingsAsked.TryGetValue(resident, out var asked)
                && !asked.Asker.Token.IsCancellationRequested
                && residents.TryGetValue(identity, out var current)
                && ReferenceEquals(current, resident))
            {
                ending = asked.Latest;
                next = asked.Asker;
            }
            else
            {
                _ = EndingsAsked.Remove(resident);
            }
        }
        finally
        {
            _ = Residency.Release();
        }

        if (letGo is not null)
        {
            await letGo.Output.WriteLineAsync(
                loopsEnded
                    ? $"  {letGo.Agent.Value}: stopped for {Ending.Retry.For}, and not restarted — every project that sent it "
                        + "work here has stopped its node."
                    : RetryLetGo(letGo.Agent)).ConfigureAwait(false);
        }

        if (ending is null || next is null)
        {
            return false;
        }

        _ = Observed(EndWhenIdleAsync(identity, resident, ending, next, residents, stillWanted));

        return true;
    }

    /// <summary>What a node's log says of an agent its own retry stopped and could not start again.</summary>
    /// <param name="agent">The name the project gave it.</param>
    /// <returns>The line.</returns>
    private static string RetryLetGo(AgentName agent) =>
        $"  {agent.Value}: stopped for {Ending.Retry.For}, and not restarted — no project that sent it work here still starts it, or "
        + "this machine's Agents registry could not be read.";

    /// <summary>Ends one resident.</summary>
    /// <param name="resident">The agent.</param>
    /// <returns>When it has gone.</returns>
    private static async Task GoneAsync(ResidentAgent resident)
    {
        _ = await resident.ShutdownAsync(ShutdownGrace).ConfigureAwait(false);
        await resident.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>Says that one resident has stopped.</summary>
    /// <param name="named">What to call it.</param>
    /// <param name="output">Where to report.</param>
    /// <returns>When it is said, or could not be.</returns>
    private static async Task SayStoppedAsync(string named, TextWriter output)
    {
        try
        {
            await output.WriteLineAsync($"  {named}: stopped.").ConfigureAwait(false);
        }
        catch (IOException)
        {
            // **The terminal has gone, which is why this sweep runs.** After a hangup every write to it fails; thrown, the
            // first line aborted the process and every agent after the first was never told to quit (review, lens 1 run A
            // on 6561e9ea). The agent has stopped either way; only the line about it is lost.
        }
    }

    /// <summary>The agents a table of running agents holds, and whether each is at work.</summary>
    /// <param name="residents">The table.</param>
    /// <returns>One for each whose process still runs.</returns>
    internal static IReadOnlyList<HostedAgent> Hosted(ConcurrentDictionary<AgentIdentity, ResidentAgent> residents) =>
        [.. residents.Values.Where(resident => resident.IsAlive)
            .Select(resident => new HostedAgent(resident.Name, resident.IsAtWork, resident.BackgroundTasks))];

    /// <summary>Stops every agent this node started.</summary>
    /// <param name="residents">The agents running here.</param>
    /// <param name="output">Where to report.</param>
    /// <returns>A task that completes when they have all stopped.</returns>
    /// <remarks>
    /// SPEC.md §11.1 gives a resident agent five ways to end, and this is one of them: the
    /// supervisor that started it telling it to stop. Leaving them running would be worse than
    /// untidy — they would hold sessions the broker still counts, and nothing would be left that
    /// could stop them.
    /// </remarks>
    internal static async Task StopEveryoneAsync(
        ConcurrentDictionary<AgentIdentity, ResidentAgent> residents, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(residents);

        // **The sweep takes the same gate a start does, and shuts the table afterwards.** Recording a
        // resident happens inside `Residency`, so without this a start already past that gate lands its
        // process in the table *after* the sweep has walked it — and this is the last thing the process
        // does, so nothing sweeps again. That is an agent still running with nothing left that would stop
        // it, which breaks the promise SPEC.md §11.1 makes: stopping a node tells every agent it started
        // to quit.
        await Residency.WaitAsync().ConfigureAwait(false);

        try
        {
            // Shut before sweeping rather than after, so a start still queued on the gate finds the table
            // closed when it gets in, instead of launching a process into one nobody will walk again.
            Shut.AddOrUpdate(residents, Sentinel);

            // All told at once: one after another, each that is at work would hold the next for the whole of its grace, and
            // whatever ends this process meanwhile would leave those not yet told running with nothing holding them.
            var ending = new List<(string Named, Task Gone)>();

            foreach (var identity in residents.Keys.ToArray())
            {
                if (residents.TryRemove(identity, out var resident))
                {
                    ending.Add((identity.ToString(), GoneAsync(resident)));
                }
            }

            // Said one at a time, because the writer may not take two at once.
            foreach (var (named, gone) in ending)
            {
                await gone.ConfigureAwait(false);
                await SayStoppedAsync(named, output).ConfigureAwait(false);
            }
        }
        finally
        {
            _ = Residency.Release();
        }
    }

    /// <summary>The tables that have been swept, so that nothing starts into one afterwards.</summary>
    /// <remarks>
    /// Keyed by the table rather than held as one flag for the process, because a flag would be a fact
    /// about whichever node stopped last — one process has a table shared by every project it
    /// hosts, while a test host has many tables and no shutdown between them. Weak, so a table that goes
    /// out of scope takes its entry with it.
    /// </remarks>
    private static readonly ConditionalWeakTable<
        ConcurrentDictionary<AgentIdentity, ResidentAgent>, object> Shut = new();

    /// <summary>The projects joined from each shared table, so a launch one makes reaches every one that starts it.</summary>
    /// <remarks>
    /// Kept beside the table, as <see cref="Shut"/> is: <c>serve</c> hosts a node loop per project over one table, and a
    /// checkout enrolled in two is one process for both. Told only to the project that started it, its token left the
    /// other reading it as open outside Parley until that project's node joined again (lens 1 run 107).
    /// </remarks>
    private static readonly ConditionalWeakTable<
        ConcurrentDictionary<AgentIdentity, ResidentAgent>, LaunchBoard> Boards = new();

    /// <summary>
    /// Tells every project joined from this table that starts a checkout that its process is running, the launching
    /// project's own seat included (a second report of the same token).
    /// </summary>
    /// <param name="residents">The table.</param>
    /// <param name="identity">The checkout.</param>
    /// <param name="resident">Its process.</param>
    /// <param name="launch">The node's reading number for the launch, taken before the process started.</param>
    /// <param name="freshStart">Whether the agent was not running and was started, or was restarted as another runner.</param>
    /// <returns>A task that completes when each has been told, or could not be.</returns>
    private static async Task TellJoinedAsync(
        ConcurrentDictionary<AgentIdentity, ResidentAgent> residents,
        AgentIdentity identity,
        ResidentAgent resident,
        long launch,
        bool freshStart)
    {
        if (resident.IssuedToken is not { Length: > 0 } token)
        {
            return;
        }

        foreach (var (reporter, role) in Boards.GetOrCreateValue(residents).Starting(identity))
        {
            await reporter.ReportRunningAsync(
                    identity, role, token, resident.Workspace, () => TurnReporter.Current(resident, token), launch, freshStart)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Tells every project joined from this table that starts a checkout what its process does on its own: its background
    /// work, and the turns it begins itself when that work finishes (SPEC.md §11.6).
    /// </summary>
    /// <param name="resident">The process, just started.</param>
    /// <param name="identity">The checkout.</param>
    /// <param name="residents">The table.</param>
    /// <param name="output">Where to say it.</param>
    /// <returns>The same process.</returns>
    /// <remarks>
    /// <b>Every project that starts it, as a launch is told</b>, not only the one whose wake started it: one checkout is
    /// one process for every project, and its background work is the process's, so each would otherwise read it as idle.
    /// The board is read at each report, so a project that joins later hears the next one.
    /// </remarks>
    internal static ResidentAgent Watched(
        ResidentAgent resident,
        AgentIdentity identity,
        ConcurrentDictionary<AgentIdentity, ResidentAgent> residents,
        TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(resident);
        ArgumentNullException.ThrowIfNull(residents);
        ArgumentNullException.ThrowIfNull(output);

        resident.OwnTurnPatience = TurnTimeout;

        List<(TurnReporter Reporter, AgentName Named)> Projects()
        {
            var projects = new List<(TurnReporter, AgentName)>();

            foreach (var (reporter, role) in Boards.GetOrCreateValue(residents).Starting(identity))
            {
                if (AgentName.TryJoin(role, resident.Name.Machine, out var named))
                {
                    projects.Add((reporter, named));
                }
            }

            return projects;
        }

        resident.Watch(new OwnWork(
            async began =>
            {
                await output.WriteLineAsync(
                    $"  {resident.Name.Value}: began a turn on its own, as background work it started finished.")
                    .ConfigureAwait(false);

                foreach (var (reporter, named) in Projects())
                {
                    await reporter.BeganOnItsOwnAsync(named, began).ConfigureAwait(false);
                }
            },
            async (began, outcome) =>
            {
                if (outcome.PermissionDenials > 0)
                {
                    await output.WriteLineAsync(
                            $"  {resident.Name.Value}: the turn it began on its own ended after {outcome.Elapsed.TotalSeconds:0}s, " +
                            $"{outcome.PermissionDenials} permission(s) refused{WhatWasRefused(outcome)}")
                        .ConfigureAwait(false);
                }

                foreach (var (reporter, named) in Projects())
                {
                    await reporter.EndedOnItsOwnAsync(named, began, outcome).ConfigureAwait(false);
                }
            },
            async work =>
            {
                var tasks = work.Count;

                // Said again as a turn is over, the tasks are the same.
                if (!work.TurnOver)
                {
                    await output.WriteLineAsync(
                        tasks == 0
                            ? $"  {resident.Name.Value}: its background work has finished."
                            : $"  {resident.Name.Value}: {tasks} background task{(tasks == 1 ? string.Empty : "s")} running.")
                        .ConfigureAwait(false);
                }

                foreach (var (reporter, named) in Projects())
                {
                    await reporter.BackgroundAsync(named, work).ConfigureAwait(false);
                }
            },
            async standing =>
            {
                // Before the reports: a broker slow to take one must not hold up getting the work going again.
                if (RevivalFor(residents).Waits.Stood(identity, resident, standing) && standing.Problem is { } problem)
                {
                    await output.WriteLineAsync(
                        $"  {resident.Name.Value}: its runner cannot take turns: {Why(problem.Kind)}. "
                        + "It is tried again until it can.").ConfigureAwait(false);
                }

                foreach (var (reporter, named) in Projects())
                {
                    await reporter.RunnerAsync(named, standing).ConfigureAwait(false);
                }
            },
            async ending => await output.WriteLineAsync(Ended(resident.Name, ending)).ConfigureAwait(false)));

        return resident;
    }

    /// <summary>What the log says of a process that ended on its own (SPEC.md §11.6).</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="ending">How it ended.</param>
    /// <returns>One write, so nothing else's line comes between, each quoted line set apart from the log's own.</returns>
    private static string Ended(AgentName agent, ProcessEnding ending)
    {
        var said = new StringBuilder(
            string.Create(CultureInfo.InvariantCulture, $"  {agent.Value}: its process ended by itself, with exit code {ending.ExitCode}."));

        if (ending.LastErrors.Count == 0)
        {
            return said.Append(" It wrote nothing to standard error.").ToString();
        }

        _ = said.Append(" The end of what it wrote to standard error:");

        foreach (var line in ending.LastErrors)
        {
            _ = said.AppendLine().Append("    | ").Append(Inert.Line(line));
        }

        return said.ToString();
    }

    /// <summary>The node loops joined from one table, each with what its project calls the checkouts it starts.</summary>
    private sealed class LaunchBoard
    {
        private readonly ConcurrentDictionary<object, (TurnReporter Reporter, IReadOnlyDictionary<AgentIdentity, string> Names)>
            _joined = new();

        /// <summary>Takes a seat for a joined loop, or brings its names up to date.</summary>
        public void Join(object seat, TurnReporter reporter, IReadOnlyDictionary<AgentIdentity, string> names) =>
            _joined[seat] = (reporter, names);

        /// <summary>Gives a seat up, when its loop's stream ends.</summary>
        public void Leave(object seat) => _ = _joined.TryRemove(seat, out _);

        /// <summary>Every joined loop whose project starts a checkout, with that project's name for it.</summary>
        public IReadOnlyList<(TurnReporter Reporter, string Role)> Starting(AgentIdentity identity) =>
        [
            .. _joined.Values
                .Where(entry => entry.Names.ContainsKey(identity))
                .Select(entry => (entry.Reporter, entry.Names[identity])),
        ];
    }

    /// <summary>What <see cref="Shut"/> records; its presence is the whole of the meaning.</summary>
    private static readonly object Sentinel = new();

    /// <summary>
    /// What this machine can observe about itself.
    /// </summary>
    /// <returns>The facts, for an operator reading a fleet listing.</returns>
    /// <remarks>
    /// Reported and used for nothing. §4 has a machine reached through the connection its node
    /// already holds and never by an address the broker dials, so none of this is a route in —
    /// it is what somebody reading a listing needs in order to know which box they are looking
    /// at. Recording an address the broker then connected to would invert §13's trust direction,
    /// letting a registration tell the broker where to send traffic.
    /// </remarks>
    private static Wire.NodeFacts Observe()
    {
        var facts = new Wire.NodeFacts
        {
            Os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            OsVersion = Environment.OSVersion.Version.ToString()
        };

        try
        {
            var properties = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties();

            facts.Domain = properties.DomainName ?? string.Empty;

            facts.IpAddress = System.Net.Dns.GetHostAddresses(properties.HostName)
                .FirstOrDefault(a =>
                    a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                ?.ToString() ?? string.Empty;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Best effort, deliberately. Every one of these is decoration on an operator's
            // listing, and a machine with no network configuration a .NET API can read is still
            // a machine that can host agents — refusing to join over it would take a working box
            // off the air to protect a column.
        }

        return facts;
    }
}
