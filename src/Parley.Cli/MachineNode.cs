using System.Collections.Concurrent;
using Grpc.Core;
using Grpc.Net.Client;
using Parley.Configuration;
using Parley.Core;
using Parley.Headless;
using Parley.Setup;

namespace Parley.Cli;

/// <summary>
/// This machine's one node: a loop for each project its Agents registry includes an agent in, all sharing one table of
/// running agents (SPEC.md §4.1.2).
/// </summary>
/// <remarks>
/// <para>
/// <b>One process, because a checkout is one process.</b> A checkout in two projects must be one running agent with one
/// launch token, however many brokers ask for it (§11.7, §12). Two node processes would hold two tables, so one project
/// could start it while the other read it as open outside Parley and never woke it. Each loop is
/// <see cref="NodeCommand.RunAsync"/>, unchanged, handed the shared table.
/// </para>
/// <para>
/// <b>The registry says which projects, and is watched.</b> A project an agent is included in while this runs gets its
/// loop within <see cref="ServeCommand.WatchInterval"/>, one that loses its last agent has its loop ended, and one whose
/// address changes is joined again at the new one. A registry that cannot be read changes nothing until it reads again,
/// as the serve watcher does.
/// </para>
/// <para>
/// <b>Where a project is</b>: the address its inclusions give, or else the project this machine describes. Two addresses
/// for one project are said and that project is not joined: a node offers a project's agents to one broker, and choosing
/// between two would be a guess about which one is that project. An address beside an inclusion that this machine's own
/// project answers is no guess: the own project is joined, with only the agents that are in it, as <c>serve --with-node</c> does.
/// </para>
/// </remarks>
public static class MachineNode
{
    private const int Config = 78; // EX_CONFIG
    private const int Protocol = 76; // EX_PROTOCOL

    /// <summary>Where one project's loop joins, or why it does not.</summary>
    /// <param name="Project">The project.</param>
    /// <param name="Endpoint">Its broker's address, or null when it is not joined.</param>
    /// <param name="ByAddress">Whether the address came from the registry rather than this machine's own project.</param>
    /// <param name="Problem">Why it is not joined, or null.</param>
    internal sealed record Reach(string Project, string? Endpoint, bool ByAddress, string? Problem);

    /// <summary>Where each project the registry includes an agent in is reached.</summary>
    /// <param name="catalogue">This machine's registry.</param>
    /// <param name="local">The projects this machine describes.</param>
    /// <returns>One per project, in name order.</returns>
    internal static IReadOnlyList<Reach> Projects(NodeCatalogue catalogue, IReadOnlyList<ProjectSettings> local)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(local);

        var reached = new List<Reach>();

        foreach (var (project, reach) in catalogue.Included.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var here = local.FirstOrDefault(p => string.Equals(p.Name.Value, project, StringComparison.Ordinal));

            reached.Add(reach switch
            {
                { Local: true } when here is not null => new Reach(project, here.Endpoint, false, null),

                { Addresses.Count: > 1 } => new Reach(
                    project, null, true,
                    $"{project}: agents here reach it at different addresses ({string.Join(", ", reach.Addresses)}), so this "
                    + "node joins none of them. Include each agent in it at the same address."),

                { Addresses.Count: 1 } => new Reach(project, reach.Addresses[0], true, null),

                _ => new Reach(
                    project, null, false,
                    $"{project}: this machine has no project by that name and its agents give no address, so this node "
                    + "cannot join it. A person names the project again, or withdraws its agents from it."),
            });
        }

        return reached;
    }

    /// <summary>What reads the projects this machine describes, as <see cref="RunAsync"/> looks at them again.</summary>
    /// <param name="root">The machine's root, or null.</param>
    /// <returns>A function giving them.</returns>
    /// <remarks>
    /// <b>The last read that left nothing out stands until the next one</b>, as for a served root (<c>ServeCommand.Rereader</c>): a
    /// project.json being written is briefly unreadable, and that must not be taken for its project being removed.
    /// </remarks>
    internal static Func<IReadOnlyList<ProjectSettings>> Described(string? root)
    {
        IReadOnlyList<ProjectSettings>? whole = null;

        return () =>
        {
            if (root is null || !ProjectManifest.TryRead(root, out var described, out var leftOut))
            {
                return whole ?? [];
            }

            if (leftOut is { Length: > 0 })
            {
                return whole ?? described;
            }

            return whole = described;
        };
    }

    /// <summary>Runs a loop for each project this machine's registry includes an agent in, until stopped.</summary>
    /// <param name="catalogueFile">This machine's Agents registry.</param>
    /// <param name="local">Reads the projects this machine describes, again at every look.</param>
    /// <param name="output">Where to report.</param>
    /// <param name="onlyByAddress">
    /// Whether to join only the projects reached by address, for <c>serve --with-node</c>, which hosts a loop for each
    /// project it serves already.
    /// </param>
    /// <param name="residents">
    /// The table of running agents to share, or null to make one, which this then sends away when it ends.
    /// </param>
    /// <param name="keepTrying">Whether each loop waits for a broker it cannot reach (<see cref="NodeCommand.RunAsync"/>).</param>
    /// <param name="cancellationToken">Stops every loop.</param>
    /// <param name="interval">How often the registry is looked at; <see cref="ServeCommand.WatchInterval"/> unless a test says.</param>
    /// <returns>
    /// Zero when stopped with every loop well, else the first failing loop's code. Without <paramref name="keepTrying"/> it
    /// also returns once every loop has ended by itself, and at once, with 78, when the registry includes nothing.
    /// </returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="catalogueFile"/> is blank.</exception>
    /// <remarks>
    /// <b>A loop that ends by itself is not started again for the same address.</b> It ended because its broker refused
    /// this node or could not be reached by a node told not to wait, and joining again every two seconds would say the
    /// same thing thirty times a minute. A change of address is a new join.
    /// </remarks>
    public static async Task<int> RunAsync(
        string catalogueFile,
        Func<IReadOnlyList<ProjectSettings>> local,
        TextWriter output,
        bool onlyByAddress = false,
        ConcurrentDictionary<AgentIdentity, ResidentAgent>? residents = null,
        bool keepTrying = false,
        CancellationToken cancellationToken = default,
        TimeSpan? interval = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogueFile);
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(output);

        output = TextWriter.Synchronized(output);

        var unreadableSaid = false;

        if (!NodeCatalogue.TryReadFrom(catalogueFile, out var catalogue, out var unreadable))
        {
            // A registry nobody can read is a person's to put right. A node somebody typed stops on it and says which file and
            // why; one that keeps trying says so and waits for it to read, so a stray comma does not leave the machine with no
            // node (SPEC.md §4.1.2).
            if (!keepTrying)
            {
                await output.WriteLineAsync(
                    $"This machine's Agents registry, {Inert.Line(catalogueFile)}, could not be read, so this node starts "
                    + $"nothing and stops: {Inert.Line(unreadable)} Fix the file and start it again.").ConfigureAwait(false);

                return Config;
            }

            await output.WriteLineAsync(
                $"This machine's Agents registry, {Inert.Line(catalogueFile)}, could not be read: {Inert.Line(unreadable)} "
                + "This node offers nothing until it reads, and joins then.").ConfigureAwait(false);

            unreadableSaid = true;
        }

        var ours = residents is null;

        residents ??= new ConcurrentDictionary<AgentIdentity, ResidentAgent>();

        var running = new Dictionary<string, Joined>(StringComparer.Ordinal);
        var ended = new Dictionary<string, string>(StringComparer.Ordinal);
        var said = new HashSet<string>(StringComparer.Ordinal);
        var joinedOnce = new HashSet<string>(StringComparer.Ordinal);
        var ownOnce = new HashSet<string>(StringComparer.Ordinal);
        var code = 0;

        var keeper = new ConnectionKeeper(Ssh.Find(), Connections.Beside(catalogueFile), output) { NodeStops = cancellationToken };

        // Not with the node's own end: its agents are stopped first, and what they still send goes over these.
        using var letGo = new CancellationTokenSource();
        var connections = keeper.RunAsync(letGo.Token);

        try
        {
            if (!keepTrying)
            {
                // A loop that does not wait for its broker would end before the connection to it is open.
                await keeper.OpenAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            }

            while (true)
            {
                var reached = Projects(catalogue, local());
                var wanted = reached
                    .Where(reach => !onlyByAddress || reach.ByAddress)
                    .ToList();

                foreach (var reach in wanted.Where(reach => reach.Problem is not null))
                {
                    // Once for each wording, so a log is not filled with the same line every two seconds.
                    if (said.Add(reach.Problem!))
                    {
                        await output.WriteLineAsync(reach.Problem).ConfigureAwait(false);
                    }
                }

                var joinable = wanted
                    .Where(reach => reach.Endpoint is not null)
                    .ToDictionary(reach => reach.Project, reach => reach.Endpoint!, StringComparer.Ordinal);
                var own = wanted.Where(reach => !reach.ByAddress).Select(reach => reach.Project).ToHashSet(StringComparer.Ordinal);

                // A loop that ended by itself keeps its code and leaves the table; its project is joined again only at a
                // new address.
                foreach (var (project, joined) in running.Where(pair => pair.Value.Task.IsCompleted).ToList())
                {
                    var finished = await joined.EndAsync().ConfigureAwait(false);

                    code = code == 0 ? finished : code;
                    ended[project] = joined.Endpoint;
                    running.Remove(project);
                }

                // A project no agent here is in any more, or reached somewhere else now.
                foreach (var (project, joined) in running
                    .Where(pair => !joinable.TryGetValue(pair.Key, out var endpoint)
                        || !string.Equals(endpoint, pair.Value.Endpoint, StringComparison.Ordinal))
                    .ToList())
                {
                    await output.WriteLineAsync($"{project}: no longer joined at {joined.Endpoint}.").ConfigureAwait(false);
                    _ = await joined.StopAsync().ConfigureAwait(false);
                    running.Remove(project);
                }

                // No longer on this machine, and not only away: whom it said was stopped there can be started nowhere else otherwise.
                foreach (var project in joinedOnce
                    .Where(project => !reached.Any(reach => reach.Project == project && (reach.Endpoint is not null || reach.ByAddress)))
                    .ToList())
                {
                    NodeCommand.ForgetProject(project, residents);
                    _ = joinedOnce.Remove(project);
                }

                // This machine's own one has gone, and one of the name elsewhere is joined now: what the own broker said is over too.
                foreach (var project in ownOnce.Where(project => !own.Contains(project)).ToList())
                {
                    NodeCommand.ForgetProject(project, residents, ownOnly: true);
                    _ = ownOnce.Remove(project);
                }

                foreach (var (project, endpoint) in joinable)
                {
                    if (running.ContainsKey(project)
                        || (ended.TryGetValue(project, out var gone) && string.Equals(gone, endpoint, StringComparison.Ordinal)))
                    {
                        continue;
                    }

                    ended.Remove(project);
                    _ = joinedOnce.Add(project);

                    if (own.Contains(project))
                    {
                        _ = ownOnce.Add(project);
                    }

                    running[project] = Joined.Start(
                        project, endpoint, own.Contains(project), catalogueFile, output, residents, keepTrying, cancellationToken);
                }

                if (running.Count == 0 && !keepTrying)
                {
                    if (joinable.Count == 0 && ended.Count == 0)
                    {
                        await output.WriteLineAsync(
                            $"This machine's Agents registry ({catalogueFile}) includes no agent in a project this node can "
                            + "join, so there is nothing to run. Enrol one with `parley enroll <folder> --into <project>`, "
                            + "or run `parley up --keep-trying` to wait for one.").ConfigureAwait(false);

                        return code == 0 ? Config : code;
                    }

                    return code;
                }

                await Task.Delay(interval ?? ServeCommand.WatchInterval, cancellationToken).ConfigureAwait(false);

                if (NodeCatalogue.TryReadFrom(catalogueFile, out var again, out var problem))
                {
                    catalogue = again;
                    unreadableSaid = false;
                }
                else if (!unreadableSaid)
                {
                    unreadableSaid = true;
                    await output.WriteLineAsync(
                        $"This machine's Agents registry, {Inert.Line(catalogueFile)}, could not be read: {Inert.Line(problem)} "
                        + "Keeping the projects joined until it reads again.").ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Ctrl+C, or the process that hosts this stopping: how it is meant to end.
        }
        finally
        {
            try
            {
                foreach (var joined in running.Values)
                {
                    var finished = await joined.StopAsync().ConfigureAwait(false);

                    code = code == 0 ? finished : code;
                }

                if (ours)
                {
                    await NodeCommand.StopEveryoneAsync(residents, output).ConfigureAwait(false);
                }
            }
            finally
            {
                await letGo.CancelAsync().ConfigureAwait(false);
                await connections.ConfigureAwait(false);
            }
        }

        return code;
    }

    /// <summary>The connection a node loop holds to one broker.</summary>
    /// <param name="endpoint">The broker's address.</param>
    /// <returns>The channel.</returns>
    /// <remarks>
    /// <b>Pinged</b>, as the adapter's connection is: a node waiting on a stream cannot otherwise tell a tunnel that went
    /// silent from a quiet broker, and would stay joined to nothing for as long as the machine is up.
    /// </remarks>
    internal static GrpcChannel Channel(string endpoint) =>
        GrpcChannel.ForAddress(endpoint, new GrpcChannelOptions
        {
            HttpHandler = new System.Net.Http.SocketsHttpHandler
            {
                KeepAlivePingDelay = TimeSpan.FromSeconds(60),
                KeepAlivePingTimeout = TimeSpan.FromSeconds(30),
                EnableMultipleHttp2Connections = true,
            },
        });

    /// <summary>One project's loop, running.</summary>
    /// <param name="Endpoint">Where it joined.</param>
    /// <param name="Task">The loop.</param>
    /// <param name="Stopping">Ends this loop alone; linked to the stop that ends them all.</param>
    private sealed record Joined(string Endpoint, Task<int> Task, CancellationTokenSource Stopping)
    {
        /// <summary>Starts one project's loop.</summary>
        /// <param name="project">The project.</param>
        /// <param name="endpoint">Its broker.</param>
        /// <param name="own">Whether it is this machine's own project, which is offered only the agents that are in it here.</param>
        /// <param name="catalogueFile">This machine's registry.</param>
        /// <param name="output">Where to report.</param>
        /// <param name="residents">The shared table.</param>
        /// <param name="keepTrying">Whether it waits for a broker it cannot reach.</param>
        /// <param name="cancellationToken">Stops every loop.</param>
        /// <returns>The loop.</returns>
        public static Joined Start(
            string project,
            string endpoint,
            bool own,
            string catalogueFile,
            TextWriter output,
            ConcurrentDictionary<AgentIdentity, ResidentAgent> residents,
            bool keepTrying,
            CancellationToken cancellationToken)
        {
            var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            async Task<int> LoopAsync()
            {
                await output.WriteLineAsync($"{project}: joining the broker at {endpoint}.").ConfigureAwait(false);

                using var channel = Channel(endpoint);

                // Never ends because the registry is unreadable: a loop restarted while the file is broken waits for it,
                // rather than returning a code that would leave its project in `ended` for good (review, round 7).
                try
                {
                    return await NodeCommand.RunAsync(
                            channel, endpoint, catalogueFile, output, project, residents, stopping.Token, keepTrying,
                            onlyAt: endpoint, ownAddress: own ? endpoint : null, waitForRegistry: true)
                        .ConfigureAwait(false);
                }
                catch (RpcException refused)
                {
                    // One broker's answer, which may be another computer's, must not end the loops of the other projects.
                    await output.WriteLineAsync(
                        $"{project}: the broker at {endpoint} refused this node ({refused.StatusCode}): {Inert.Line(refused.Status.Detail)} "
                        + "It is not joined again until this node starts again or the project's address changes.").ConfigureAwait(false);

                    return Protocol;
                }
            }

            return new Joined(endpoint, System.Threading.Tasks.Task.Run(LoopAsync, CancellationToken.None), stopping);
        }

        /// <summary>Ends this loop and says how it ended.</summary>
        /// <returns>Its code.</returns>
        public async Task<int> StopAsync()
        {
            await Stopping.CancelAsync().ConfigureAwait(false);

            return await EndAsync().ConfigureAwait(false);
        }

        /// <summary>Waits for this loop to have ended, and lets go of it.</summary>
        /// <returns>Its code.</returns>
        public async Task<int> EndAsync()
        {
            try
            {
                return await Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return 0;
            }
            finally
            {
                // Ended, whichever way, for whatever still holds its token.
                await Stopping.CancelAsync().ConfigureAwait(false);
                Stopping.Dispose();
            }
        }
    }
}
