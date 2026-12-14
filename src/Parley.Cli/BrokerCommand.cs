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
    Func<TimeSpan, CancellationToken, Task>? pause = null)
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
    // broker that restarted by itself.
    private const int Grace = 15;

    private const int DefaultLines = 40;

    // Enough for a few thousand lines, and a bound on what is read of a file that is never cut short.
    private const int MostOfTheLog = 1 << 20;

    /// <summary>How many looks in a row must see nobody working before a safe stop goes on.</summary>
    /// <remarks>
    /// An agent a node was already starting when it was frozen reads as stopped until the node has started it, and one whose
    /// node is joining again reads as held by nobody, so one quiet look is not an agent at rest.
    /// </remarks>
    internal const int Quiet = 10;

    private static readonly TimeSpan BetweenLooks = TimeSpan.FromSeconds(1);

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
                + "`parley autostart install` registers one and starts the broker.").ConfigureAwait(false);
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

            return 0;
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
        return await StartAsync(CancellationToken.None).ConfigureAwait(false);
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

        foreach (var project in projects)
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            patience.CancelAfter(TimeSpan.FromSeconds(3));

            var client = new BrokerClient(directory.ClientFor(project));
            var read = await BrokerDirectory.ReadAsync(async () => (
                Is: await client.ImplementsAsync(patience.Token).ConfigureAwait(false),
                Agents: await client.RegistryAsync(patience.Token).ConfigureAwait(false))).ConfigureAwait(false);

            if (!read.Reachable)
            {
                well = false;
                await output.WriteLineAsync($"project:   {project.Name.Value}, not answering").ConfigureAwait(false);

                continue;
            }

            var (said, agents) = read.Value;
            var busy = agents.Where(a => a.Turns?.RunningSince is not null).Select(a => a.Name.Value).ToList();

            await output.WriteLineAsync(
                $"project:   {project.Name.Value}, answering; Parley {Inert.Line(said.BrokerVersion)}, protocol "
                + $"{Inert.Line(said.Protocol)}; "
                + (busy.Count == 0 ? "nobody in a turn" : $"in a turn: {string.Join(", ", busy)}")).ConfigureAwait(false);
        }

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

                // Cut in the middle of a line, unless it was read from the start.
                var read = text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n').Skip(from > 0 ? 1 : 0);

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
        var frozen = new List<(string Project, FreezeOutcome Outcome)>();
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
                    problem is { Length: > 0 } ? problem + " Nothing was stopped." : "Given up. Nothing was stopped.")
                    .ConfigureAwait(false);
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
            await UnfreezeAsync(frozen).ConfigureAwait(false);

            return Unavailable;
        }

        await output.WriteLineAsync(
            "The broker has stopped, and any web console it ran with it."
            + (frozen.Count > 0 ? " The agents frozen for this are unfrozen when it next starts." : string.Empty))
            .ConfigureAwait(false);

        // The entry is down by now, so a project that goes on answering is served by another broker, as one a person runs for it
        // by hand is. Looked at for a while first: a process that was ended is not gone in the same instant.
        IReadOnlyList<string> elsewhere = [];

        _ = await UntilAsync(
            async () =>
            {
                elsewhere = [.. (await LookAsync(CancellationToken.None).ConfigureAwait(false)).Looks
                    .Where(look => look.Answers).Select(look => look.Project)];

                return elsewhere.Count == 0;
            },
            Grace).ConfigureAwait(false);

        if (elsewhere.Count > 0)
        {
            await output.WriteLineAsync(
                $"Still answering, because another broker serves it, and left alone: {string.Join(", ", elsewhere)}.")
                .ConfigureAwait(false);

            // That broker is not starting again, so nothing there would lift what this froze.
            await UnfreezeAsync(
                [.. frozen.Where(f => f.Outcome.Projects.Any(p => p.Changed && elsewhere.Contains(p.Project, StringComparer.Ordinal)))],
                elsewhere).ConfigureAwait(false);
        }

        return 0;
    }

    private async Task<int> StartAsync(CancellationToken cancellationToken)
    {
        await output.WriteLineAsync("Starting the broker.").ConfigureAwait(false);

        if (await entry.StartAsync(cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return await RefusedAsync($"The broker could not be started: {Inert.Line(refused)}").ConfigureAwait(false);
        }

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
                (silent.Count > 0 ? $"The broker was started, but {string.Join(", ", silent)} has not answered yet. "
                    : unread is null ? "The broker was started, and has stopped again. "
                    : "The broker was started. ")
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

    private async Task<string?> FreezeAsync(
        List<(string Project, FreezeOutcome Outcome)> frozen, HashSet<string> served, CancellationToken cancellationToken)
    {
        using var directory = open();

        var (projects, unread) = directory.Read();

        if (unread is { Length: > 0 })
        {
            return $"This machine's projects could not all be read, so nobody can say whose agents are working: {Inert.Line(unread)}.";
        }

        served.UnionWith(projects.Select(p => p.Name.Value));

        foreach (var project in projects.Select(p => p.Name.Value))
        {
            // Looked at between projects and never handed on: a call given up part-way may have frozen an agent this would
            // then not know to unfreeze.
            cancellationToken.ThrowIfCancellationRequested();

            var all = await AgentFreezing.AllAsync(directory, project, freeze: true, cancellationToken: CancellationToken.None)
                .ConfigureAwait(false);

            frozen.AddRange(all.Agents.Select(agent => (project, agent)));

            if (all.Problem is { } problem)
            {
                return $"Nobody can say whether the agents in {project} are working: {Inert.Line(problem)}";
            }

            if (all.Agents.SelectMany(agent => agent.Projects).FirstOrDefault(p => p.Problem is not null) is { } silent)
            {
                return $"Nobody can say whether the agents in {silent.Project} are working: {Inert.Line(silent.Problem)}";
            }
        }

        await output.WriteLineAsync(
            frozen.Count == 0
                ? "No agent needed freezing."
                : $"Frozen, so that no new work starts them: {string.Join(", ", frozen.Select(f => f.Outcome.Agent.Value))}.")
            .ConfigureAwait(false);

        return null;
    }

    // Every agent a node holds, whoever froze it: one the person froze a moment ago may still be finishing its turn.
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
            var waiting = new List<string>();
            var beyond = new List<string>();

            using (var directory = open())
            {
                var listed = directory.Read().Projects.ToDictionary(p => p.Name.Value, StringComparer.Ordinal);
                served.UnionWith(listed.Keys);

                foreach (var name in served)
                {
                    var registry = listed.TryGetValue(name, out var project)
                        ? (await BrokerDirectory.ReadAsync(async () =>
                            await new BrokerClient(directory.ClientFor(project)).RegistryAsync(cancellationToken).ConfigureAwait(false))
                            .ConfigureAwait(false)).Value
                        : null;

                    cancellationToken.ThrowIfCancellationRequested();

                    if (registry is null)
                    {
                        if ((missing[name] = missing.GetValueOrDefault(name) + 1) > Grace)
                        {
                            return $"{name} has stopped answering, so nobody can say whether its agents are working.";
                        }

                        waiting.Add($"{name} to answer again");

                        continue;
                    }

                    _ = missing.Remove(name);
                    waiting.AddRange(registry.Where(Working).Select(Named));
                    beyond.AddRange(registry.Where(a => a.Connected && a.OpenOutside && !Working(a)).Select(a => a.Name.Value));
                }
            }

            beyond.RemoveAll(name => !told.Add(name));

            if (beyond.Count > 0)
            {
                await output.WriteLineAsync(
                    "Running where Parley cannot stop them, so not waited for: "
                    + $"{string.Join(", ", beyond)}. They attach again when the broker is back.")
                    .ConfigureAwait(false);
            }

            if (waiting.Count == 0)
            {
                if (++quiet == Quiet)
                {
                    await output.WriteLineAsync("No agent is working.").ConfigureAwait(false);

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
            var now = string.Join("; ", waiting.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

            if (!string.Equals(now, said, StringComparison.Ordinal))
            {
                await output.WriteLineAsync($"Waiting for {now}. Ctrl+C gives up, and unfreezes those this froze.").ConfigureAwait(false);
                said = now;
            }

            await _pause(BetweenLooks, cancellationToken).ConfigureAwait(false);
        }
    }

    // Attached and held by a node, or in a turn its node reports. One open outside Parley, or left by a node that is gone, is
    // held by nothing that could end it.
    private static bool Working(AgentRecord agent) =>
        agent.Status == AgentStatus.Active
        && !agent.Facilitator
        && !PersonSeat.Is(agent.Name)
        && ((agent.Connected && !agent.OpenOutside) || agent.Turns?.RunningSince is not null);

    private static string Named(AgentRecord agent) =>
        agent.Name.Value
        + (agent.Frozen ? string.Empty : " (not frozen: somebody unfroze it, or it joined since)")
        + (agent.Turns?.BackgroundTasks is > 0 and var tasks ? $" (its {tasks} background tasks end with it)" : string.Empty);

    /// <summary>Undoes what this froze.</summary>
    /// <param name="frozen">What it froze.</param>
    /// <param name="only">The projects that can still be asked, when the rest are down and lift theirs by starting again.</param>
    private async Task UnfreezeAsync(List<(string Project, FreezeOutcome Outcome)> frozen, IReadOnlyList<string>? only = null)
    {
        if (frozen.Count == 0)
        {
            return;
        }

        using var directory = open();

        var kept = new List<string>();
        var undone = 0;

        foreach (var (_, outcome) in frozen)
        {
            // Frozen somewhere before this began: that was the person's, and unfreezing reaches every project at once.
            var theirs = outcome.Projects.Any(p => p.Problem is null && !p.Changed);

            var changed = outcome.Projects
                .Where(p => p.Changed && (only is null || only.Contains(p.Project, StringComparer.Ordinal))).ToList();

            if (changed.Count == 0)
            {
                // A freeze whose answer was lost may have been made all the same; one never asked for was not.
                if (only is null && outcome.Projects.Any(p => p.Problem is not null && p.Named is not null))
                {
                    kept.Add(outcome.Agent.Value);
                }

                continue;
            }

            if (!theirs
                && (await AgentFreezing.UnfreezeAsync(
                    directory, changed[0].Project, changed[0].Named ?? outcome.Agent, CancellationToken.None).ConfigureAwait(false))
                    .Projects.Count(p => p.Problem is null && changed.Exists(c => c.Project == p.Project)) == changed.Count)
            {
                undone++;
            }
            else
            {
                kept.Add(outcome.Agent.Value);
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

    private async Task<(IReadOnlyList<(string Project, bool Answers)> Looks, string? Unread)> LookAsync(CancellationToken cancellationToken)
    {
        using var directory = open();

        var looks = new List<(string, bool)>();

        var (projects, unread) = directory.Read();

        foreach (var project in projects)
        {
            // Bounded, because a process holding the port without answering would otherwise hold this for ever.
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            patience.CancelAfter(TimeSpan.FromSeconds(3));

            var read = await BrokerDirectory.ReadAsync(async () =>
                await new BrokerClient(directory.ClientFor(project)).ImplementsAsync(patience.Token).ConfigureAwait(false))
                .ConfigureAwait(false);

            looks.Add((project.Name.Value, read.Reachable));
        }

        cancellationToken.ThrowIfCancellationRequested();

        return (looks, unread);
    }
}
