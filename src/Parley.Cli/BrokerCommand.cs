using System.Globalization;
using Parley.Client;
using Parley.Core;

namespace Parley.Cli;

/// <summary>Starts, stops and restarts this machine's broker, says how it is, and with <c>--safe</c> lets its agents finish first.</summary>
/// <param name="entry">What runs the broker here.</param>
/// <param name="open">
/// Opens the projects the broker serves. Called again for each look while the broker comes or goes: a channel that saw it go
/// waits longer and longer before it tries again, so a kept one would report a broker that is back as still away.
/// </param>
/// <param name="log">Where the broker writes its log, to name when it does not answer.</param>
/// <param name="output">Where to report.</param>
/// <param name="error">Where to report what stopped it.</param>
/// <param name="pause">Waits between two looks.</param>
/// <param name="ask">Reads the person's answer to a question, or null where nobody is there to give one, as in a script.</param>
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
/// <b>Who would be cut off is asked of the process being stopped</b> (<see cref="BrokerIdentity.Hosted"/>), never worked out from what a
/// registry says. A registry forgets a turn when a node joins again, keeps no row of a purged agent, and never lists an agent here
/// that works for a project another broker serves (SPEC.md §4.1.2), and each of those ends with this broker like the rest. Such an
/// agent is waited for and not frozen: that broker is not starting again, so nothing would lift the freeze.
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
    Func<TimeSpan, CancellationToken, Task>? pause = null,
    Func<CancellationToken, Task<string?>>? ask = null)
{
    /// <summary>The options only this command takes.</summary>
    internal static readonly string[] OwnOptions = [Safe, LineCount];

    /// <summary>How the command is typed.</summary>
    internal const string Grammar = "parley broker start | stop [--safe] | restart [--safe] | status | log [--lines <count>]";

    private const string Safe = "--safe";
    private const string LineCount = "--lines";
    private const int Usage = 64;          // EX_USAGE
    private const int Unavailable = 69;    // EX_UNAVAILABLE
    private const int Interrupted = 130;   // As a shell reports Ctrl+C.

    // How long a supervisor is given to end or start a process. A bound on a machine doing what it was told, not on anybody's work.
    private const int Looks = 60;

    // How many looks in a row a project may be missing for before it is not an outage to wait out: a file being replaced, a
    // broker that restarted by itself. Also how long projects that still answer after the stop are looked at before another broker
    // is taken to serve them.
    private const int Grace = 15;

    private const int DefaultLines = 40;

    // Enough for a few thousand lines, and a bound on what is read of a file that is never cut short.
    private const int MostOfTheLog = 1 << 20;

    // How many looks in a row must not hear a project before it is believed silent.
    private const int Silent = 3;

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
        if (arguments is ["status"])
        {
            return await StatusAsync(cancellationToken).ConfigureAwait(false);
        }

        if (arguments is ["log"])
        {
            return await LogAsync(DefaultLines, cancellationToken).ConfigureAwait(false);
        }

        if (arguments is ["log", LineCount, var count]
            && int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var lines) && lines > 0)
        {
            return await LogAsync(lines, cancellationToken).ConfigureAwait(false);
        }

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

    // What a person looks at before a restart: whether it runs, what it is, who answers and who is in a turn.
    private async Task<int> StatusAsync(CancellationToken cancellationToken)
    {
        var exists = entry.Exists();
        var running = exists && await entry.RunningAsync(cancellationToken).ConfigureAwait(false);

        await output.WriteLineAsync(
            !exists ? "entry:     none. `parley autostart install` registers one."
            : $"entry:     {entry.Description}, {(running ? "running" : "not running")}").ConfigureAwait(false);

        using var directory = open();

        var (projects, unread) = directory.Read();
        var well = exists && running && unread is null;

        // Who a stop would cut off is who the broker's own process runs, which no registry says in full: one working for a
        // project on another broker is in none of these, and a node that has just joined again has not said whose turns go on.
        var busy = new SortedSet<string>(StringComparer.Ordinal);
        var everyoneHeard = unread is null;

        foreach (var project in projects)
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            patience.CancelAfter(Patience);

            var client = new BrokerClient(directory.ClientFor(project));
            var read = await BrokerDirectory.ReadAsync(async () => (
                Is: await client.ImplementsAsync(patience.Token).ConfigureAwait(false),
                Agents: await client.RegistryAsync(patience.Token).ConfigureAwait(false))).ConfigureAwait(false);

            if (!read.Reachable)
            {
                cancellationToken.ThrowIfCancellationRequested();
                well = everyoneHeard = false;
                await output.WriteLineAsync($"project:   {project.Name.Value}, not answering").ConfigureAwait(false);

                continue;
            }

            var (said, agents) = read.Value;
            busy.UnionWith(agents.Where(a => a.Turns?.RunningSince is not null).Select(a => a.Name.Value));
            busy.UnionWith(said.Hosted.Where(a => a.Working).Select(a => a.Name.Value));

            await output.WriteLineAsync(
                $"project:   {project.Name.Value}, answering; Parley {Inert.Line(said.BrokerVersion)}, protocol "
                + $"{Inert.Line(said.Protocol)}").ConfigureAwait(false);
        }

        await output.WriteLineAsync("in a turn: " + (busy.Count > 0 ? string.Join(", ", busy) + (everyoneHeard ? string.Empty : ", and not every project could be asked")
            : everyoneHeard ? "nobody" : "nobody known, and not every project could be asked")).ConfigureAwait(false);

        if (unread is not null)
        {
            await output.WriteLineAsync($"left out:  {Inert.Line(unread)}").ConfigureAwait(false);
        }

        await output.WriteLineAsync($"log:       {log}").ConfigureAwait(false);

        return well ? 0 : Unavailable;
    }

    private async Task<int> LogAsync(int lines, CancellationToken cancellationToken)
    {
        try
        {
            // Shared with the broker, which is writing it, and read from near its end: it grows for as long as the broker runs.
            var file = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            await using (file.ConfigureAwait(false))
            {
                var from = Math.Max(0, file.Length - MostOfTheLog);
                _ = file.Seek(from, SeekOrigin.Begin);

                using var reader = new StreamReader(file);
                var text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

                // Only a line feed ends a line, so nothing else in somebody's text starts one of its own.
                var read = text.TrimEnd('\r', '\n').Split('\n').Select(line => line.TrimEnd('\r')).ToList();

                // Cut in the middle of a line, unless it was read from the start. One line longer than all that is read is
                // shown from there, rather than nothing.
                if (from > 0 && read.Count > 1)
                {
                    read.RemoveAt(0);
                }

                if (text.Length == 0)
                {
                    await error.WriteLineAsync("The broker's log is empty.").ConfigureAwait(false);

                    return 0;
                }

                if (from > 0 && read.Count < lines)
                {
                    await error.WriteLineAsync($"Only the end of the log is read, so this is fewer lines than asked. The whole of it: {log}")
                        .ConfigureAwait(false);
                }

                foreach (var line in read.TakeLast(lines))
                {
                    await output.WriteLineAsync(Inert.Line(line)).ConfigureAwait(false);
                }
            }

            return 0;
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return await RefusedAsync($"The broker's log could not be read: {Inert.Line(unreadable.Message)}").ConfigureAwait(false);
        }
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

        if (safe)
        {
            string? problem;

            try
            {
                problem = await FreezeAsync(frozen, served, cancellationToken).ConfigureAwait(false)
                    ?? await WaitAsync(served, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                problem = string.Empty;
            }

            if (problem is not null || cancellationToken.IsCancellationRequested)
            {
                await error.WriteLineAsync(
                    problem is { Length: > 0 } ? problem + " Nothing was stopped. Without --safe it does not wait, and cuts off whoever is working." : "Given up. Nothing was stopped.")
                    .ConfigureAwait(false);
                await UnfreezeAsync(frozen).ConfigureAwait(false);

                return problem is { Length: > 0 } ? Unavailable : Interrupted;
            }
        }
        else if (!await AgreedAsync(cancellationToken).ConfigureAwait(false))
        {
            await error.WriteLineAsync("Nothing was stopped.").ConfigureAwait(false);

            return Interrupted;
        }

        await output.WriteLineAsync("Stopping the broker.").ConfigureAwait(false);

        var refused = await entry.StopAsync(CancellationToken.None).ConfigureAwait(false);

        // A supervisor can refuse and the broker be gone all the same, so what it does is what is believed.
        if (!await UntilAsync(async () => !await entry.RunningAsync(CancellationToken.None).ConfigureAwait(false), Looks).ConfigureAwait(false))
        {
            await error.WriteLineAsync(
                $"The broker is still running: {Inert.Line(refused ?? "it was asked to stop and did not")}").ConfigureAwait(false);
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

    // Says who a plain stop cuts off, and asks whether to go on where somebody is there to answer. One that cannot find out goes
    // on, because a broker that no longer answers is one a person has to be able to stop.
    private async Task<bool> AgreedAsync(CancellationToken cancellationToken)
    {
        var working = new SortedDictionary<string, string>(StringComparer.Ordinal);
        List<string> silent;

        using (var directory = open())
        {
            var (projects, unread) = directory.Read();

            // All at once, each with its own limit: a broker that hangs holds this for one patience, however many projects it has.
            var heard = await Task.WhenAll(projects.Select(async project =>
            {
                using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                patience.CancelAfter(Patience);

                var read = await BrokerDirectory.ReadAsync(async () =>
                    (await new BrokerClient(directory.ClientFor(project)).ImplementsAsync(patience.Token).ConfigureAwait(false)).Hosted)
                    .ConfigureAwait(false);

                return (Project: project.Name.Value, Hosted: read.Reachable ? read.Value : null);
            })).ConfigureAwait(false);

            silent = [.. heard.Where(h => h.Hosted is null).Select(h => h.Project)];

            if (unread is not null)
            {
                silent.Add("a project whose settings could not be read");
            }

            foreach (var agent in heard.SelectMany(h => h.Hosted ?? []).Where(a => a.Working))
            {
                working[agent.Name.Value] = agent.Name.Value + Background(agent.BackgroundTasks);
            }
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        if (silent.Count > 0)
        {
            await output.WriteLineAsync($"Nobody can say whether agents are working in: {string.Join(", ", silent)}.").ConfigureAwait(false);
        }

        if (working.Count == 0)
        {
            return true;
        }

        await output.WriteLineAsync(
            $"Working now: {string.Join(", ", working.Values)}. Whoever has not finished about 10 seconds after the broker is told "
            + "to stop is cut off. What they owe stays owed. To let them finish first, use --safe.").ConfigureAwait(false);

        if (ask is null)
        {
            return true;
        }

        await output.WriteAsync("Stop the broker anyway? [y/N] ").ConfigureAwait(false);

        try
        {
            return (await ask(cancellationToken).ConfigureAwait(false))?.Trim().ToUpperInvariant() is "Y" or "YES";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await output.WriteLineAsync().ConfigureAwait(false);

            return false;
        }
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
                ? "The broker is running. This machine has no project yet."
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
        if (projects.Count == 0)
        {
            return "No project was found where the broker's entry says they are, so nobody can say whether an agent is working.";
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
                return $"Nobody can say whether the agents in {AgentFreezing.Named([lost.Project])} are working: {Said(lost.Problem!)}";
            }
        }

        await output.WriteLineAsync(
            frozen.Count == 0
                ? "No agent needed freezing."
                : $"Frozen, so that no new work starts them: {string.Join(", ", frozen.Select(f => f.Agent.Value).Distinct(StringComparer.Ordinal))}.")
            .ConfigureAwait(false);

        return null;
    }

    // Every agent the broker's process runs that is in a turn, and every one a node still holds in a project it serves, whoever
    // froze it: the node may be on its way to ending it, or to giving it a turn it was asked for before the freeze.
    //
    // A project is one this knows of, never only one the look in hand lists: a project.json caught while it is being replaced is
    // missing from that look without a word, and its agents would count as nobody.
    private async Task<string?> WaitAsync(HashSet<string> served, CancellationToken cancellationToken)
    {
        var said = string.Empty;
        var quiet = 0;
        var told = new HashSet<string>(StringComparer.Ordinal);
        var missing = new Dictionary<string, int>(StringComparer.Ordinal);

        while (true)
        {
            var waiting = new Dictionary<AgentName, string>();
            var absent = new List<string>();
            var hosted = new Dictionary<AgentName, HostedAgent>();
            var frozen = new HashSet<AgentName>();
            var outside = new List<AgentName>();

            using (var directory = open())
            {
                var listed = directory.Read().Projects.ToDictionary(p => p.Name.Value, StringComparer.Ordinal);
                served.UnionWith(listed.Keys);

                foreach (var name in served)
                {
                    var answer = listed.TryGetValue(name, out var project)
                        ? await AskAsync(directory, project, cancellationToken).ConfigureAwait(false)
                        : null;

                    cancellationToken.ThrowIfCancellationRequested();

                    if (answer is not { } heard)
                    {
                        if ((missing[name] = missing.GetValueOrDefault(name) + 1) > Grace)
                        {
                            return $"{name} has stopped answering, so nobody can say whether its agents are working.";
                        }

                        absent.Add($"{name} to answer");

                        continue;
                    }

                    _ = missing.Remove(name);

                    // Two processes can each run the same checkout's agent for a project of their own, and either may be at work.
                    foreach (var agent in heard.Hosted.Where(a => a.Working || !hosted.ContainsKey(a.Name)))
                    {
                        hosted[agent.Name] = agent;
                    }

                    foreach (var agent in heard.Registry.Where(Held))
                    {
                        waiting[agent.Name] = Named(agent);
                    }

                    frozen.UnionWith(heard.Registry.Where(a => a.Frozen).Select(a => a.Name));
                    outside.AddRange(heard.Registry.Where(a => a.Status == AgentStatus.Active && a.Connected && a.OpenOutside).Select(a => a.Name));
                }
            }

            foreach (var agent in hosted.Values.Where(a => a.Working))
            {
                _ = waiting.TryAdd(agent.Name, agent.Name.Value + (frozen.Contains(agent.Name) ? string.Empty : " (not frozen)") + Background(agent.BackgroundTasks));
            }

            // One open in an editor, or left by a node that is gone, does not end with the broker. One this process runs is not
            // one of those, whatever a registry that lost sight of it says.
            var beyond = outside.Where(name => !hosted.ContainsKey(name) && !waiting.ContainsKey(name) && told.Add(name.Value))
                .Select(name => name.Value).ToList();

            if (beyond.Count > 0)
            {
                await output.WriteLineAsync(
                    "Running where Parley cannot stop them, so not waited for: "
                    + $"{string.Join(", ", beyond)}. They attach again when the broker is back.")
                    .ConfigureAwait(false);
            }

            if (waiting.Count == 0 && absent.Count == 0)
            {
                if (++quiet == Quiet)
                {
                    await output.WriteLineAsync("No agent this would end is working.").ConfigureAwait(false);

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
            var now = string.Join("; ", waiting.Values.Concat(absent).Order(StringComparer.Ordinal));

            if (!string.Equals(now, said, StringComparison.Ordinal))
            {
                await output.WriteLineAsync($"Waiting for {now}. Ctrl+C gives up, and unfreezes those this froze.").ConfigureAwait(false);
                said = now;
            }

            await _pause(BetweenLooks, cancellationToken).ConfigureAwait(false);
        }
    }

    // Attached and held by a node, which the freeze asked to end it. A retired one was asked nothing, so it is waited for only
    // where the process that runs it says it is in a turn.
    private static bool Held(AgentRecord agent) =>
        agent.Status == AgentStatus.Active && agent.Connected && !agent.OpenOutside
        && !agent.Facilitator && !PersonSeat.Is(agent.Name);

    private static string Named(AgentRecord agent) =>
        agent.Name.Value
        + (agent.Frozen ? string.Empty : " (not frozen: somebody unfroze it, or it joined since)")
        + Background(agent.Turns?.BackgroundTasks ?? 0);

    private static string Background(int tasks) => tasks switch
    {
        <= 0 => string.Empty,
        1 => " (its background task ends with it)",
        _ => $" (its {tasks} background tasks end with it)",
    };

    // One project's agents and those its broker's process runs, or null when it does not answer.
    private static async Task<(IReadOnlyList<AgentRecord> Registry, IReadOnlyList<HostedAgent> Hosted)?> AskAsync(
        BrokerDirectory directory, ProjectSettings project, CancellationToken cancellationToken)
    {
        var read = await BrokerDirectory.ReadAsync(async () =>
        {
            var client = new BrokerClient(directory.ClientFor(project));
            var registry = await client.RegistryAsync(cancellationToken).ConfigureAwait(false);

            return (registry, (await client.ImplementsAsync(cancellationToken).ConfigureAwait(false)).Hosted);
        }).ConfigureAwait(false);

        return read.Reachable ? read.Value : null;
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
