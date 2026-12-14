using Parley.Client;
using Parley.Configuration;
using Parley.Core;

namespace Parley.Cli;

/// <summary>Starts, stops and restarts this machine's broker, and with <c>--safe</c> lets its agents finish first.</summary>
/// <param name="entry">What runs the broker here.</param>
/// <param name="open">
/// Opens the projects the broker serves. Called again for each look while the broker comes or goes: a channel that saw it go
/// waits longer and longer before it tries again, so a kept one would report a broker that is back as still away.
/// </param>
/// <param name="log">Where the broker writes its log, to name when it does not answer.</param>
/// <param name="output">Where to report.</param>
/// <param name="error">Where to report what stopped it.</param>
/// <param name="reach">
/// Reads the projects other brokers serve in which this machine's node runs agents (<see cref="ReachedProject.Read"/>), or null
/// when there is none to read.
/// </param>
/// <param name="pause">Waits between two looks.</param>
/// <remarks>
/// <para>
/// <b>Only the broker the autostart entry runs.</b> One a person started by hand is theirs to stop where they started it, so it
/// is named and left alone.
/// </para>
/// <para>
/// <b>Safe is a freeze, not a new kind of stop</b> (SPEC.md §14). An ordinary freeze ends each agent once its turn is over,
/// keeps new work from starting it, and lapses at the next start of the broker, which starts again whoever owes work. So a safe
/// restart freezes, waits, and restarts, and owes nothing afterwards. It goes through <see cref="AgentFreezing"/>, as the
/// terminal and the web console do.
/// </para>
/// <para>
/// <b>An agent here may work for a project another broker serves</b> (SPEC.md §4.1.2), and it ends with this broker's node like the
/// rest. It is asked to stop once its turn is over and waited for until it has gone, as a frozen one is. It is not frozen: that broker
/// is not starting again, so nothing would lift the freeze, where an agent that was stopped starts again at its next work. What is
/// waited for is that it has gone and never only that no turn is reported, because a broker forgets a turn when the node rejoins.
/// </para>
/// <para>
/// <b>The wait has no limit, because nothing times out.</b> It says who it waits for, and Ctrl+C gives up: the broker is
/// left running and what this froze is unfrozen.
/// </para>
/// </remarks>
internal sealed class BrokerCommand(
    IBrokerEntry entry,
    Func<BrokerDirectory> open,
    string log,
    TextWriter output,
    TextWriter error,
    Func<(IReadOnlyList<ReachedProject> Reached, IReadOnlyList<string> Unclear, string? Problem)>? reach = null,
    Func<TimeSpan, CancellationToken, Task>? pause = null)
{
    /// <summary>The options only this command takes.</summary>
    internal static readonly string[] OwnOptions = [Safe];

    /// <summary>How the command is typed.</summary>
    internal const string Grammar = "parley broker start | stop [--safe] | restart [--safe]";

    private const string Safe = "--safe";
    private const int Usage = 64;          // EX_USAGE
    private const int Unavailable = 69;    // EX_UNAVAILABLE
    private const int Interrupted = 130;   // As a shell reports Ctrl+C.

    // How long a supervisor is given to end or start a process. A bound on a machine doing what it was told, not on anybody's work.
    private const int Looks = 60;

    // How many looks in a row a project may be missing for before it is not an outage to wait out: a file being replaced, a
    // broker that restarted by itself. Also how long projects that still answer after the stop are looked at before another broker
    // is taken to serve them.
    private const int Grace = 15;

    // How many looks in a row must not hear a project before it is believed silent.
    private const int Silent = 3;

    // How many looks an agent of another broker's project that no node reports on is waited for: longer than the half minute a
    // node can leave between two tries to join a broker it lost.
    private const int Rejoin = 45;

    /// <summary>How many looks in a row must see nobody working before a safe stop goes on.</summary>
    /// <remarks>
    /// An agent a node was already starting when it was frozen reads as stopped until the node has started it, and one whose
    /// node is joining again reads as held by nobody, so one quiet look is not an agent at rest.
    /// </remarks>
    internal const int Quiet = 10;

    private static readonly TimeSpan BetweenLooks = TimeSpan.FromSeconds(1);

    // How long one look waits for one project, where a process that holds the port without answering must not hold the look.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    private readonly Func<TimeSpan, CancellationToken, Task> _pause = pause ?? Task.Delay;

    /// <summary>Does what the command line asked.</summary>
    /// <param name="arguments">What followed <c>parley broker</c>.</param>
    /// <param name="launchedByParley">Whether this runs inside an agent a node started, which carries a launch token.</param>
    /// <param name="cancellationToken">Gives up a safe wait. Once the broker is being stopped it is no longer read.</param>
    /// <returns>The exit code: 0 done, 64 not understood, 69 could not, 130 given up.</returns>
    public async Task<int> RunAsync(
        IReadOnlyList<string> arguments, bool launchedByParley, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        try
        {
            return await ActAsync(arguments, launchedByParley, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Before anything was frozen or stopped: what comes after that answers for itself.
            return Interrupted;
        }
    }

    private async Task<int> ActAsync(IReadOnlyList<string> arguments, bool launchedByParley, CancellationToken cancellationToken)
    {
        var safe = arguments.Contains(Safe, StringComparer.Ordinal);
        var words = arguments.Where(a => a != Safe).ToList();

        if (words is not ["start" or "stop" or "restart"] || (safe && words[0] == "start"))
        {
            await error.WriteLineAsync($"Usage: {Grammar}").ConfigureAwait(false);

            return Usage;
        }

        var action = words[0];

        // An agent that stops the broker ends the node that holds it, mid-turn, and a safe stop would wait for that same turn for ever.
        if (launchedByParley && action != "start")
        {
            return await RefusedAsync(
                "This is an agent Parley started, and the broker is what holds it. Stopping or restarting the broker is the "
                + "person's to do, from a window of their own.").ConfigureAwait(false);
        }

        if (!entry.Exists())
        {
            return await RefusedAsync(
                $"This machine has no {Parley.Setup.AutostartPlan.Name} entry, which is what this starts and stops. "
                + "`parley autostart install` registers one and starts the broker. A broker you started yourself is stopped where it "
                + "runs, with Ctrl+C. If this machine only runs agents, its broker is on another machine: type this there.")
                .ConfigureAwait(false);
        }

        var running = await entry.RunningAsync(cancellationToken).ConfigureAwait(false);

        if (!running)
        {
            var looks = (await LookAsync(cancellationToken).ConfigureAwait(false)).Looks;
            var answering = looks.Where(look => look.Answers).Select(look => look.Project).ToList();

            // With some projects still silent there is a broker to start: it serves those, and leaves the others to whoever has them.
            if (answering.Count > 0 && (action == "stop" || answering.Count == looks.Count))
            {
                return await RefusedAsync(
                    $"A broker that {entry.Description} did not start is answering for {string.Join(", ", answering)}, so it was "
                    + "left alone. Stop it where it was started, with Ctrl+C.").ConfigureAwait(false);
            }
        }

        if (!running && action == "stop")
        {
            await output.WriteLineAsync("The broker is not running, so there was nothing to stop.").ConfigureAwait(false);

            return 0;
        }

        if (running && action == "start")
        {
            await output.WriteLineAsync("The broker is already running.").ConfigureAwait(false);

            // A supervisor says the same of one that ends and is started again for ever, so what it serves is what is believed.
            return await AnsweringAsync("The broker was running", cancellationToken).ConfigureAwait(false);
        }

        if (running)
        {
            var stopped = await StopAsync(safe, cancellationToken).ConfigureAwait(false);

            if (stopped != 0 || action == "stop")
            {
                return stopped;
            }
        }

        // Not the caller's token: the broker is down by now, and giving up here would leave it so.
        return await StartAsync().ConfigureAwait(false);
    }

    private async Task<int> RefusedAsync(string why)
    {
        await error.WriteLineAsync(why).ConfigureAwait(false);

        return Unavailable;
    }

    private async Task<int> StopAsync(bool safe, CancellationToken cancellationToken)
    {
        var frozen = new List<FreezeOutcome>();
        var served = new HashSet<string>(StringComparer.Ordinal);
        var asked = new HashSet<(string Project, AgentName Agent)>();

        if (safe)
        {
            string? problem;

            try
            {
                problem = Unreadable()
                    ?? await FreezeAsync(frozen, served, cancellationToken).ConfigureAwait(false)
                    ?? await WaitAsync(served, asked, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                problem = string.Empty;
            }

            if (problem is not null || cancellationToken.IsCancellationRequested)
            {
                await error.WriteLineAsync(
                    problem is { Length: > 0 } ? problem + " Nothing was stopped. Without --safe the broker stops at once, whoever is working." : "Given up. Nothing was stopped.")
                    .ConfigureAwait(false);

                await SayAskedAsync(asked).ConfigureAwait(false);
                await UnfreezeAsync(frozen).ConfigureAwait(false);

                return problem is { Length: > 0 } ? Unavailable : Interrupted;
            }
        }

        await output.WriteLineAsync("Stopping the broker.").ConfigureAwait(false);

        var refused = await entry.StopAsync(CancellationToken.None).ConfigureAwait(false);

        // A supervisor can refuse and the broker be gone all the same, so what it does is what is believed.
        if (!await UntilAsync(async () => !await entry.RunningAsync(CancellationToken.None).ConfigureAwait(false), Looks).ConfigureAwait(false))
        {
            await error.WriteLineAsync(
                $"The broker is still running: {Inert.Line(refused ?? "it was asked to stop and did not")}").ConfigureAwait(false);
            await SayAskedAsync(asked).ConfigureAwait(false);
            await UnfreezeAsync(frozen).ConfigureAwait(false);

            return Unavailable;
        }

        await output.WriteLineAsync(
            "The broker has stopped, and any web console it ran with it."
            + (frozen.Count > 0 ? " The agents frozen for this are unfrozen when it next starts." : string.Empty))
            .ConfigureAwait(false);

        await LeaveOthersAsync(frozen).ConfigureAwait(false);

        return 0;
    }

    // What this froze in a project another broker serves is lifted here, because that broker is not starting again.
    private async Task LeaveOthersAsync(List<FreezeOutcome> frozen)
    {
        // The entry is down by now, so a project that goes on answering is served by another broker, as one a person runs for it
        // by hand is. Looked at for a while first: a process that was ended is not gone in the same instant.
        // Each is believed silent only when it is so for a few looks in a row, as one look may miss it.
        var heard = new Dictionary<string, int>(StringComparer.Ordinal);
        IReadOnlyList<string> elsewhere = [];
        var look = 0;

        _ = await UntilAsync(
            async () =>
            {
                look++;

                foreach (var (project, answers) in (await LookAsync(CancellationToken.None).ConfigureAwait(false)).Looks)
                {
                    if (answers)
                    {
                        heard[project] = look;
                    }
                }

                elsewhere = [.. heard.Where(h => look - h.Value < Silent).Select(h => h.Key).Order(StringComparer.Ordinal)];

                return look >= Silent && elsewhere.Count == 0;
            },
            Grace).ConfigureAwait(false);

        if (elsewhere.Count > 0)
        {
            await output.WriteLineAsync(
                $"Still answering, because another broker serves it, and left alone: {string.Join(", ", elsewhere)}.")
                .ConfigureAwait(false);

            await UnfreezeAsync(frozen, elsewhere).ConfigureAwait(false);
        }
    }

    private async Task<int> StartAsync()
    {
        await output.WriteLineAsync("Starting the broker.").ConfigureAwait(false);

        if (await entry.StartAsync(CancellationToken.None).ConfigureAwait(false) is { } refused)
        {
            return await RefusedAsync($"The broker could not be started: {Inert.Line(refused)}").ConfigureAwait(false);
        }

        return await AnsweringAsync("The broker was started", CancellationToken.None).ConfigureAwait(false);
    }

    private async Task<int> AnsweringAsync(string so, CancellationToken cancellationToken)
    {
        IReadOnlyList<(string Project, bool Answers)> looked = [];
        string? unread = null;

        var up = await UntilAsync(async () =>
        {
            (looked, unread) = await LookAsync(cancellationToken).ConfigureAwait(false);

            return unread is null && looked.All(look => look.Answers)
                && await entry.RunningAsync(cancellationToken).ConfigureAwait(false);
        }, Looks).ConfigureAwait(false);

        if (!up)
        {
            var silent = looked.Where(look => !look.Answers).Select(look => look.Project).ToList();

            return await RefusedAsync(
                (silent.Count > 0 ? $"{so}, but {string.Join(", ", silent)} has not answered yet. "
                    : unread is null ? $"{so}, and has stopped again. "
                    : $"{so}. ")
                + (unread is null ? string.Empty : $"Not every project could be read: {Inert.Line(unread)}. ")
                + $"A large store being upgraded takes longer. Its log says what happened: {log}").ConfigureAwait(false);
        }

        await output.WriteLineAsync(
            looked.Count == 0
                ? "The broker is running. It serves no project on this machine yet."
                : $"The broker is running and answers for {string.Join(", ", looked.Select(look => look.Project))}.")
            .ConfigureAwait(false);

        return 0;
    }

    private static string Said(string problem) =>
        Inert.Line(problem.Replace(BrokerDirectory.OfThePage, string.Empty, StringComparison.Ordinal));

    private async Task<string?> FreezeAsync(
        List<FreezeOutcome> frozen, HashSet<string> served, CancellationToken cancellationToken)
    {
        // Before anything is frozen, and bounded: a broker that takes a call and never answers it would be asked once for each agent.
        var silent = await SilentAsync(null, cancellationToken).ConfigureAwait(false);

        if (silent.Count > 0)
        {
            return $"No answer from {string.Join(", ", silent)}, so nobody can say whether the agents there are working.";
        }

        using var directory = open();

        var (projects, unread) = directory.Read();

        if (unread is { Length: > 0 })
        {
            return $"This machine's projects could not all be read, so nobody can say whose agents are working: {Inert.Line(unread)}.";
        }

        // Nothing found is not nobody working: a root that was moved, or that the entry spells in a way only its supervisor reads,
        // holds no project either.
        if (projects.Count == 0 && reach?.Invoke().Reached is not { Count: > 0 })
        {
            return "No project was found where the broker's entry says they are, so nobody can say whether an agent is working.";
        }

        if (projects.Count == 0)
        {
            await output.WriteLineAsync(
                "No project of this machine's own was found where the broker's entry says they are, only those another broker serves.")
                .ConfigureAwait(false);
        }

        served.UnionWith(projects.Select(p => p.Name.Value));

        foreach (var project in projects.Select(p => p.Name.Value))
        {
            // Looked at between projects and never handed on: a call given up part-way may have frozen an agent this would
            // then not know to unfreeze.
            cancellationToken.ThrowIfCancellationRequested();

            var all = await AgentFreezing.AllAsync(directory, project, freeze: true, cancellationToken: CancellationToken.None)
                .ConfigureAwait(false);

            frozen.AddRange(all.Agents);

            if (all.Problem is { } problem)
            {
                return $"Nobody can say whether the agents in {project} are working: {Said(problem)}";
            }

            if (all.Agents.SelectMany(agent => agent.Projects).FirstOrDefault(p => p.Problem is not null) is { } lost)
            {
                return $"Nobody can say whether the agents in {lost.Project} are working: {Said(lost.Problem!)}";
            }
        }

        await output.WriteLineAsync(
            frozen.Count == 0
                ? "No agent needed freezing."
                : $"Frozen, so that no new work starts them: {string.Join(", ", frozen.Select(f => f.Agent.Value))}.")
            .ConfigureAwait(false);

        return null;
    }

    // Every agent a node holds, whoever froze it: one the person froze a moment ago may still be finishing its turn.
    //
    // A project is one this knows of, never only one the look in hand lists: a project.json caught while it is being replaced is
    // missing from that look without a word, and its agents would count as nobody.
    private async Task<string?> WaitAsync(
        HashSet<string> served, HashSet<(string Project, AgentName Agent)> asked, CancellationToken cancellationToken)
    {
        var said = string.Empty;
        var quiet = 0;
        var told = new HashSet<(string Project, string Agent, bool Seen)>();
        var held = new Dictionary<string, IReadOnlyList<AgentRecord>>(StringComparer.Ordinal);
        var missing = new Dictionary<string, int>(StringComparer.Ordinal);
        var heard = new HashSet<string>(StringComparer.Ordinal);
        var adrift = new Dictionary<(string Project, AgentName Agent), int>();
        var asks = new Dictionary<(string Project, AgentName Agent), (int Wait, int Refused)>();

        // By name, and kept once reached: an agent withdrawn from its project while it works is still this process's.
        var reached = new Dictionary<string, ReachedProject>(StringComparer.Ordinal);

        if (Unreadable() is { } problem)
        {
            return problem;
        }

        while (true)
        {
            var waiting = new List<string>();
            var beyond = new List<string>();
            var unseen = new List<(string Project, AgentRecord Agent)>();
            var working = new List<AgentRecord>();

            using (var directory = open())
            {
                var listed = directory.Read().Projects.ToDictionary(p => p.Name.Value, StringComparer.Ordinal);
                served.UnionWith(listed.Keys);

                // Kept as it was when the registry cannot be read just now, as the node keeps the projects it has joined.
                var now = reach?.Invoke();

                foreach (var which in (now?.Unclear ?? []).Where(which => told.Add((which, string.Empty, false))))
                {
                    await output.WriteLineAsync(
                        $"{Inert.Line(which)} So nobody can say whether one is working for it, and a turn may be cut off. Ctrl+C gives up.")
                        .ConfigureAwait(false);
                }

                foreach (var each in now?.Reached ?? [])
                {
                    var agents = new Dictionary<AgentIdentity, string>(each.Agents);

                    foreach (var (identity, called) in reached.GetValueOrDefault(each.Name)?.Agents ?? agents)
                    {
                        _ = agents.TryAdd(identity, called);
                    }

                    reached[each.Name] = each with { Agents = agents };
                }

                var watched = served
                    .Select(name => (Name: name, Project: listed.GetValueOrDefault(name), Elsewhere: (ReachedProject?)null))
                    .Concat(reached.Values.Select(r => (Name: r.Name, Project: (ProjectSettings?)r.Project, Elsewhere: (ReachedProject?)r)));

                foreach (var (name, project, elsewhere) in watched.ToList())
                {
                    var registry = project is null ? null
                        : elsewhere is null ? await AgentsAsync(directory, project, null, cancellationToken).ConfigureAwait(false)
                        : await AgentsAsync(directory, project, Patience, cancellationToken).ConfigureAwait(false);

                    cancellationToken.ThrowIfCancellationRequested();

                    if (registry is null)
                    {
                        var looks = missing[name] = missing.GetValueOrDefault(name) + 1;

                        if (looks <= (elsewhere is null || heard.Contains(name) ? Grace : Silent))
                        {
                            waiting.Add($"{name} to answer");
                        }
                        else if (elsewhere is null)
                        {
                            return $"{name} has stopped answering, so nobody can say whether its agents are working.";
                        }
                        else if (told.Add((name, string.Empty, false)))
                        {
                            // Named rather than waited for without end: a tunnel that is down for the week is no reason never to restart.
                            await output.WriteLineAsync(
                                $"{name} does not answer, so nobody can say whether an agent here is working for it, and a turn may be cut off: "
                                + $"{string.Join(", ", elsewhere.Agents.Values.Order(StringComparer.Ordinal))}. Ctrl+C gives up.").ConfigureAwait(false);
                        }

                        continue;
                    }

                    // One that was away has agents still attaching to it again, so the looks that missed them say nothing.
                    if (missing.Remove(name))
                    {
                        quiet = 0;
                    }

                    _ = heard.Add(name);

                    if (elsewhere is not null)
                    {
                        // One no node reports on is named whoever it is: an agent withdrawn while it worked is in no registry here.
                        registry = [.. registry.Where(a => string.Equals(a.Name.Machine, NodeCatalogue.Machine, StringComparison.Ordinal)
                            && (elsewhere.Agents.ContainsKey(a.Identity) || a.Unsupervised))];
                    }

                    // Whoever the freeze did not reach: one of another broker's project, and a retired one of any.
                    foreach (var agent in registry.Where(a => elsewhere is not null || a.Status != AgentStatus.Active))
                    {
                        await LeaveAsync(directory, project!, name, elsewhere is not null, agent, asked, asks, cancellationToken).ConfigureAwait(false);
                    }

                    // Taken out of that project here since: its node will not be back for it, and its adapter leaves by itself,
                    // in the middle of a turn or not.
                    bool Withdrawn(AgentRecord a) => elsewhere is not null && now is { Problem: null } current
                        && !current.Reached.Any(r => string.Equals(r.Name, name, StringComparison.Ordinal) && r.Agents.ContainsKey(a.Identity));

                    // One that cannot be asked to stop stays attached at rest for ever, so it is waited for only while a turn is seen.
                    // One left by its node may be one whose node is joining that broker again, which it tries at most half a minute apart.
                    bool Adrift(AgentRecord a) => elsewhere is not null && a.Connected && a.Unsupervised;

                    foreach (var agent in registry)
                    {
                        adrift[(name, agent.Name)] = Adrift(agent) ? adrift.GetValueOrDefault((name, agent.Name)) + 1 : 0;
                    }

                    bool Rejoining(AgentRecord a) => adrift[(name, a.Name)] is > 0 and <= Rejoin && !Withdrawn(a);
                    bool Refused(AgentRecord a) => asks.GetValueOrDefault((name, a.Name)).Refused >= Silent;

                    var busy = registry.Where(a => Rejoining(a) || (Working(a) && (!Refused(a) || a.Turns?.RunningSince is not null))).ToList();

                    working.AddRange(busy);
                    waiting.AddRange(busy.Select(a => elsewhere is null ? Named(a) : $"{a.Name.Value} in {name}{Background(a)}"));

                    unseen.AddRange(registry.Where(a => a.Connected && (a.Unsupervised || Refused(a)) && !busy.Contains(a)).Select(a => (name, a)));
                    beyond.AddRange(registry
                        .Where(a => elsewhere is null && a.Connected && a.OpenOutside && !a.Unsupervised && !Working(a) && told.Add((name, a.Name.Value, true)))
                        .Select(a => a.Name.Value));

                    // Purged while it worked: its row is gone and its process is not. Or withdrawn, and gone from that broker since.
                    unseen.AddRange(held.GetValueOrDefault(name, [])
                        .Where(was => !registry.Any(a => a.Name == was.Name || Same(a, was))
                            || (Withdrawn(was) && !busy.Any(a => a.Name == was.Name)))
                        .Select(was => (name, was)));
                    held[name] = busy;
                }
            }

            // One that another of its projects is waited on for is seen there.
            unseen.RemoveAll(each => working.Any(a => Same(a, each.Agent)) || !told.Add((each.Project, each.Agent.Name.Value, false)));

            // Left by a node that is gone, or retired or taken out of the project while it worked: its node reports on it no more,
            // so a turn it is in cannot be seen, and it may be one that ends with the broker.
            if (unseen.Count > 0)
            {
                await output.WriteLineAsync(
                    "Running with no node that reports on them, so not waited for, and a turn one of them is in may be cut off: "
                    + $"{string.Join(", ", unseen.Select(each => each.Agent.Name.Value).Distinct(StringComparer.Ordinal))}. Ctrl+C gives up.").ConfigureAwait(false);
            }

            if (beyond.Count > 0)
            {
                await output.WriteLineAsync(
                    "Running where Parley cannot stop them, so not waited for: "
                    + $"{string.Join(", ", beyond.Distinct(StringComparer.Ordinal))}. They attach again when the broker is back.")
                    .ConfigureAwait(false);
            }

            if (waiting.Count == 0)
            {
                if (++quiet == Quiet)
                {
                    await output.WriteLineAsync(
                        told.Any(each => !each.Seen) ? "No other agent is working." : "No agent is working.").ConfigureAwait(false);

                    return null;
                }

                if (quiet == 1)
                {
                    await output.WriteLineAsync(
                        "Nobody seems to be working. Looking for a few seconds more, in case one was just being started.")
                        .ConfigureAwait(false);
                }

                said = string.Empty;
                await _pause(BetweenLooks, cancellationToken).ConfigureAwait(false);

                continue;
            }

            quiet = 0;

            // Once per change: a line a second for an hour-long turn would bury the one that says what changed.
            var whom = string.Join("; ", waiting.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

            if (!string.Equals(whom, said, StringComparison.Ordinal))
            {
                await output.WriteLineAsync($"Waiting for {whom}. Ctrl+C gives up, and unfreezes those this froze.").ConfigureAwait(false);
                said = whom;
            }

            await _pause(BetweenLooks, cancellationToken).ConfigureAwait(false);
        }
    }

    // Asks an agent the freeze did not reach to stop once its turn is over, and again after a while if it is still here: a node
    // whose connection was lost while it waited for the turn may have forgotten, and work that arrived may have started it again.
    private async Task LeaveAsync(
        BrokerDirectory directory,
        ProjectSettings project,
        string called,
        bool elsewhere,
        AgentRecord agent,
        HashSet<(string Project, AgentName Agent)> asked,
        Dictionary<(string Project, AgentName Agent), (int Wait, int Refused)> asks,
        CancellationToken cancellationToken)
    {
        var key = (called, agent.Name);

        if (!Working(agent))
        {
            _ = asks.Remove(key);

            return;
        }

        var (wait, refused) = asks.GetValueOrDefault(key);

        // While a turn is reported it is the turn that keeps it here, so asking again would say nothing new.
        if (wait > 0)
        {
            asks[key] = (agent.Turns?.RunningSince is null ? wait - 1 : wait, refused);

            return;
        }

        // Before the call, so that one given up part-way is told of too: the broker may have passed it on. Nothing starts a
        // retired one again, so there is nothing to tell of it.
        var first = !asks.ContainsKey(key);
        var added = agent.Status == AgentStatus.Active && asked.Add(key);

        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(Patience);

        var stopped = await BrokerDirectory.ReadAsync(async () =>
            await new BrokerClient(directory.ClientFor(project))
                .StopAsync(agent.Name, "the broker on its machine is being stopped", patience.Token).ConfigureAwait(false))
            .ConfigureAwait(false);

        if (stopped is { Reachable: true, Value: true })
        {
            asks[key] = (Grace, 0);

            if (first || refused > 0)
            {
                await output.WriteLineAsync(
                    elsewhere
                        ? $"Asked to stop once its turn is over, and not frozen, because another broker serves its project: {agent.Name.Value} in {called}."
                        : $"Asked to stop once its turn is over, because a retired agent is not frozen: {agent.Name.Value} in {called}.")
                    .ConfigureAwait(false);
            }

            return;
        }

        asks[key] = (0, refused + 1);

        if (added && stopped.Reachable)
        {
            _ = asked.Remove(key);
        }
    }

    // What an agent that was asked to stop does next, for a person whose broker is not stopping after all.
    private async Task SayAskedAsync(HashSet<(string Project, AgentName Agent)> asked)
    {
        if (asked.Count > 0)
        {
            await output.WriteLineAsync(
                "Asked to stop, and started again by their next work, or by a person in that project's console: "
                + $"{string.Join(", ", asked.Select(a => $"{a.Agent.Value} in {a.Project}").Order(StringComparer.Ordinal))}.")
                .ConfigureAwait(false);
        }
    }

    private string? Unreadable() => reach?.Invoke().Problem is { } problem
        ? $"This machine's Agents registry could not be read, so nobody can say who works here for a project on another broker: {Inert.Line(problem)}"
        : null;

    // Attached and held by a node, or in a turn its node reports. One open outside Parley, or left by a node that is gone, is
    // held by nothing that could end it. Retired or not: a broker forgets a turn when the node joins it again, so only its going
    // says that it is over, and each was asked to leave, by the freeze or by LeaveAsync.
    private static bool Working(AgentRecord agent) =>
        !agent.Facilitator
        && !PersonSeat.Is(agent.Name)
        && ((agent.Connected && !agent.OpenOutside) || agent.Turns?.RunningSince is not null);

    private static bool Same(AgentRecord one, AgentRecord other) =>
        one.Identity.Known && one.Identity == other.Identity
        && string.Equals(one.Name.Machine, other.Name.Machine, StringComparison.Ordinal);

    private static string Named(AgentRecord agent) =>
        agent.Name.Value
        + (agent.Status != AgentStatus.Active ? " (retired)" : agent.Frozen ? string.Empty : " (not frozen: somebody unfroze it, or it joined since)")
        + Background(agent);

    private static string Background(AgentRecord agent) =>
        agent.Turns?.BackgroundTasks is > 0 and var tasks ? $" (its {tasks} background tasks end with it)" : string.Empty;

    // One project's agents, or null when it does not answer, in the time given where one is.
    private static async Task<IReadOnlyList<AgentRecord>?> AgentsAsync(
        BrokerDirectory directory, ProjectSettings project, TimeSpan? within, CancellationToken cancellationToken)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        if (within is { } bound)
        {
            patience.CancelAfter(bound);
        }

        return (await BrokerDirectory.ReadAsync(async () =>
            await new BrokerClient(directory.ClientFor(project)).RegistryAsync(patience.Token).ConfigureAwait(false))
            .ConfigureAwait(false)).Value;
    }

    /// <summary>Undoes what this froze.</summary>
    /// <param name="frozen">What it froze.</param>
    /// <param name="only">The projects that can still be asked, when the rest are down and lift theirs by starting again.</param>
    private async Task UnfreezeAsync(List<FreezeOutcome> frozen, IReadOnlyList<string>? only = null)
    {
        // What UndoAsync takes back: a freeze made there, or one whose answer was lost and may have been.
        if (!frozen.SelectMany(made => made.Projects).Any(p => (p.Changed || p is { Problem: not null, Named: not null })
            && only?.Contains(p.Project, StringComparer.Ordinal) != false))
        {
            return;
        }

        // Said before it is done, because a second Ctrl+C ends the command and leaves the rest frozen with nobody told.
        await output.WriteLineAsync("Unfreezing the agents this froze. Wait until it is done: Ctrl+C now would leave them frozen.").ConfigureAwait(false);

        // Looked at first and reported rather than asked: one that takes a call and never answers costs the whole patience of a call,
        // and would be asked once for each agent, with nobody told why nothing happens.
        var silent = await SilentAsync(only, CancellationToken.None).ConfigureAwait(false);

        using var directory = open();

        var kept = new List<string>();
        var undone = 0;

        foreach (var outcome in frozen)
        {
            var left = await AgentFreezing.UndoAsync(directory, outcome, only, silent, CancellationToken.None).ConfigureAwait(false);

            if (left is null)
            {
                continue;
            }

            if (left.Count == 0)
            {
                undone++;
            }
            else
            {
                kept.Add($"{string.Join(" and ", left.Select(each => $"{(each.Named ?? outcome.Agent).Value} in {each.Project}"))}");
            }
        }

        if (undone > 0)
        {
            await output.WriteLineAsync($"Unfrozen again: {undone}.").ConfigureAwait(false);
        }

        if (kept.Count > 0)
        {
            await error.WriteLineAsync(
                $"Still frozen, or may be: {string.Join(", ", kept)}. Unfreeze them in the terminal or the web console if you want them running.")
                .ConfigureAwait(false);
        }
    }

    private async Task<bool> UntilAsync(Func<Task<bool>> met, int looks)
    {
        for (var look = 0; look < looks; look++)
        {
            if (await met().ConfigureAwait(false))
            {
                return true;
            }

            await _pause(BetweenLooks, CancellationToken.None).ConfigureAwait(false);
        }

        return false;
    }

    // The projects that answer none of a few looks in a row.
    private async Task<IReadOnlyList<string>> SilentAsync(IReadOnlyList<string>? only, CancellationToken cancellationToken)
    {
        HashSet<string>? silent = null;

        _ = await UntilAsync(
            async () =>
            {
                var still = (await LookAsync(cancellationToken).ConfigureAwait(false)).Looks
                    .Where(look => !look.Answers && only?.Contains(look.Project, StringComparer.Ordinal) != false)
                    .Select(look => look.Project)
                    .ToList();

                if (silent is null)
                {
                    silent = [.. still];
                }
                else
                {
                    silent.IntersectWith(still);
                }

                return silent.Count == 0;
            },
            Silent).ConfigureAwait(false);

        return [.. (silent ?? []).Order(StringComparer.Ordinal)];
    }

    private async Task<(IReadOnlyList<(string Project, bool Answers)> Looks, string? Unread)> LookAsync(CancellationToken cancellationToken)
    {
        using var directory = open();

        var (projects, unread) = directory.Read();

        // All at once: a port nobody holds takes seconds to say so on Windows, and the broker is down while this asks.
        var looks = await Task.WhenAll(projects.Select(async project =>
        {
            // Bounded, because a process holding the port without answering would otherwise hold this for ever.
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            patience.CancelAfter(Patience);

            var read = await BrokerDirectory.ReadAsync(async () =>
                await new BrokerClient(directory.ClientFor(project)).ImplementsAsync(patience.Token).ConfigureAwait(false))
                .ConfigureAwait(false);

            return (project.Name.Value, read.Reachable);
        })).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        return (looks, unread);
    }
}
