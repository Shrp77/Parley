using Parley.Client;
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
    internal static readonly string[] OwnOptions = [Safe];

    /// <summary>How the command is typed.</summary>
    internal const string Grammar = "parley broker start | stop [--safe] | restart [--safe]";

    private const string Safe = "--safe";
    private const int Usage = 64;          // EX_USAGE
    private const int Unavailable = 69;    // EX_UNAVAILABLE
    private const int Interrupted = 130;   // As a shell reports Ctrl+C.

    // How long a supervisor is given to end or start a process. A bound on a machine doing what it was told, not on anybody's work.
    private const int Looks = 60;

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

        if (!running && (await LookAsync(cancellationToken).ConfigureAwait(false)).Any(look => look.Answers))
        {
            return await RefusedAsync(
                $"A broker is answering that {entry.Description} did not start, so it was left alone. "
                + "Stop it where it was started, with Ctrl+C.").ConfigureAwait(false);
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

    private async Task<int> RefusedAsync(string why)
    {
        await error.WriteLineAsync(why).ConfigureAwait(false);

        return Unavailable;
    }

    private async Task<int> StopAsync(bool safe, CancellationToken cancellationToken)
    {
        var frozen = new List<(string Project, FreezeOutcome Outcome)>();

        if (safe)
        {
            string? problem;

            try
            {
                problem = await FreezeAsync(frozen, cancellationToken).ConfigureAwait(false)
                    ?? await WaitAsync(cancellationToken).ConfigureAwait(false);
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
        if (!await UntilAsync(GoneAsync).ConfigureAwait(false))
        {
            await error.WriteLineAsync(
                $"The broker is still running: {Inert.Line(refused ?? "it was asked to stop and did not")}").ConfigureAwait(false);
            await UnfreezeAsync(frozen).ConfigureAwait(false);

            return Unavailable;
        }

        await output.WriteLineAsync(
            "The broker has stopped, and the web console it runs with it."
            + (frozen.Count > 0 ? " The agents frozen for this are unfrozen when it next starts." : string.Empty))
            .ConfigureAwait(false);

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

        var up = await UntilAsync(async () =>
        {
            looked = await LookAsync(cancellationToken).ConfigureAwait(false);

            return looked.All(look => look.Answers) && await entry.RunningAsync(cancellationToken).ConfigureAwait(false);
        }).ConfigureAwait(false);

        if (!up)
        {
            var silent = looked.Where(look => !look.Answers).Select(look => look.Project).ToList();

            return await RefusedAsync(
                (silent.Count > 0
                    ? $"The broker was started, but {string.Join(", ", silent)} has not answered yet. "
                    : "The broker was started, and has stopped again. ")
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
        List<(string Project, FreezeOutcome Outcome)> frozen, CancellationToken cancellationToken)
    {
        using var directory = open();

        var (projects, unread) = directory.Read();

        if (unread is { Length: > 0 })
        {
            return $"This machine's projects could not all be read, so nobody can say whose agents are working: {Inert.Line(unread)}.";
        }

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

            if (all.Agents.FirstOrDefault(agent => !agent.Complete) is { } partly)
            {
                return $"'{partly.Agent.Value}' could not be frozen. {Inert.Line(AgentFreezing.Describe(partly))}";
            }
        }

        await output.WriteLineAsync(
            frozen.Count == 0
                ? "No agent needed freezing."
                : $"Frozen, so that no new work starts them: {string.Join(", ", frozen.Select(f => f.Outcome.Agent.Value))}.")
            .ConfigureAwait(false);

        var held = frozen
            .Where(f => f.Outcome.Projects.Any(p => p.Process is FreezeProcess.OpenOutside or FreezeProcess.LeftRunning))
            .Select(f => f.Outcome.Agent.Value)
            .ToList();

        if (held.Count > 0)
        {
            await output.WriteLineAsync(
                $"Running where Parley cannot stop them, so not waited for: {string.Join(", ", held)}. They attach again when the broker is back.")
                .ConfigureAwait(false);
        }

        return null;
    }

    // Every agent a node holds, whoever froze it: one the person froze a moment ago may still be finishing its turn.
    private async Task<string?> WaitAsync(CancellationToken cancellationToken)
    {
        var said = string.Empty;

        while (true)
        {
            var waiting = new List<string>();

            using (var directory = open())
            {
                foreach (var project in directory.Projects)
                {
                    var read = await BrokerDirectory.ReadAsync(async () =>
                        await new BrokerClient(directory.ClientFor(project)).RegistryAsync(cancellationToken).ConfigureAwait(false))
                        .ConfigureAwait(false);

                    cancellationToken.ThrowIfCancellationRequested();

                    if (read.Value is not { } registry)
                    {
                        waiting.Add($"{project.Name.Value}, which has stopped answering");

                        continue;
                    }

                    waiting.AddRange(registry.Where(Working).Select(Named));
                }
            }

            if (waiting.Count == 0)
            {
                await output.WriteLineAsync("No agent is working.").ConfigureAwait(false);

                return null;
            }

            // Once per change: a line a second for an hour-long turn would bury the one that says what changed.
            var now = string.Join("; ", waiting.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

            if (!string.Equals(now, said, StringComparison.Ordinal))
            {
                await output.WriteLineAsync($"Waiting for {now}. Ctrl+C gives up and unfreezes them.").ConfigureAwait(false);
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
        && !agent.OpenOutside
        && (agent.Connected || agent.Turns?.RunningSince is not null);

    private static string Named(AgentRecord agent) =>
        agent.Name.Value
        + (agent.Frozen ? string.Empty : " (not frozen: somebody unfroze it, or it joined since)")
        + (agent.Turns?.BackgroundTasks is > 0 and var tasks ? $" (its {tasks} background tasks end with it)" : string.Empty);

    private async Task UnfreezeAsync(List<(string Project, FreezeOutcome Outcome)> frozen)
    {
        if (frozen.Count == 0)
        {
            return;
        }

        using var directory = open();

        var kept = new List<string>();
        var undone = 0;

        foreach (var (project, outcome) in frozen.Where(f => f.Outcome.AnyChanged))
        {
            // Frozen somewhere before this began: that was the person's, and unfreezing reaches every project at once.
            var theirs = outcome.Projects.Any(p => p.Problem is null && !p.Changed);

            var changed = outcome.Projects.Where(p => p.Changed).Select(p => p.Project).ToHashSet(StringComparer.Ordinal);

            if (!theirs
                && (await AgentFreezing.UnfreezeAsync(directory, project, outcome.Agent, CancellationToken.None).ConfigureAwait(false))
                    .Projects.Count(p => p.Problem is null && changed.Contains(p.Project)) == changed.Count)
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
                $"Still frozen: {string.Join(", ", kept)}. Unfreeze them in the terminal or the web console if you want them running.")
                .ConfigureAwait(false);
        }
    }

    private async Task<bool> GoneAsync() =>
        !await entry.RunningAsync(CancellationToken.None).ConfigureAwait(false)
        && !(await LookAsync(CancellationToken.None).ConfigureAwait(false)).Any(look => look.Answers);

    private async Task<bool> UntilAsync(Func<Task<bool>> met)
    {
        for (var look = 0; look < Looks; look++)
        {
            if (await met().ConfigureAwait(false))
            {
                return true;
            }

            await _pause(BetweenLooks, CancellationToken.None).ConfigureAwait(false);
        }

        return false;
    }

    private async Task<IReadOnlyList<(string Project, bool Answers)>> LookAsync(CancellationToken cancellationToken)
    {
        using var directory = open();

        var looks = new List<(string, bool)>();

        foreach (var project in directory.Projects)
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

        return looks;
    }
}
