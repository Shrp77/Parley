using System.Globalization;
using Parley.Client;
using Parley.Client.Views;
using Parley.Configuration;
using Parley.Core;
using Parley.Setup;

namespace Parley.Cli;

/// <summary>Lists this machine's deployment's agents in every project at once, and starts, stops and restarts them.</summary>
/// <param name="open">Opens the projects to ask.</param>
/// <param name="catalogue">This machine's Agents registry, which says what it can start.</param>
/// <param name="output">Where to report.</param>
/// <param name="error">Where to report what was not done.</param>
/// <param name="settling">How long after a broker starts an act waits; <see cref="Settling"/> but in a test.</param>
/// <remarks>
/// <para>
/// <b>Only acts that can be undone</b> (the owner, exchange #57; SPEC.md §10.2), and the same three as on every screen: what each
/// reaches is <see cref="AgentActs"/>'s rule, and <see cref="AgentActing"/> does it. Here a stop and a restart always wait for the
/// turn, since nobody is asked. Retiring, purging and killing lose something, so a person reads what first, on a screen.
/// </para>
/// <para>
/// <b>An agent is one thing here, whatever each project calls it.</b> One process serves every project it is in, so it is
/// listed once and found by its identity (SPEC.md §4.1.1).
/// </para>
/// <para>
/// <b>Every name is resolved before anything is asked</b>, so a misspelt second name does not leave the first one stopped.
/// </para>
/// <para>
/// <b>It reads the projects this machine holds.</b> One an agent here is in by address is another broker's, and that machine's
/// to list; it is named rather than passed over, because an agent stopped there stays stopped whatever is typed here.
/// </para>
/// </remarks>
internal sealed class AgentsCommand(Func<BrokerDirectory> open, NodeCatalogue catalogue, TextWriter output, TextWriter error, TimeSpan? settling = null)
{
    /// <summary>The option only this command takes: every agent, where names would go.</summary>
    internal const string Everyone = "--all";

    /// <summary>How the command is typed.</summary>
    internal const string Grammar = "parley agents [list] | start | stop | restart | start-anyway <agent>... | --all";

    /// <summary>How long after a broker takes its store the agents that outlived the last one may still be connecting again.</summary>
    /// <remarks>
    /// An adapter that lost its broker tries again every two seconds (<c>BrokerLink.RetryAfter</c>), and one opened while the broker
    /// was down every ten (<c>AdapterLinks.LookEvery</c>). Longer than both, because it is counted from before the broker
    /// answers. The broker's own wakes wait five seconds for the first kind (<c>BrokerRuntime.RestartWakeDelay</c>).
    /// </remarks>
    internal static readonly TimeSpan Settling = TimeSpan.FromSeconds(15);

    private const int Usage = 64;          // EX_USAGE
    private const int Unavailable = 69;    // EX_UNAVAILABLE

    private static readonly string[] Acts = ["start", LetThrough, "stop", "restart"];

    /// <summary>Lets through a start or turn that waits for memory.</summary>
    private const string LetThrough = "start-anyway";

    /// <summary>The one checkout an act is for, when the caller knows it and not only a name.</summary>
    internal AgentIdentity Checkout { get; init; }

    /// <summary>Whether a start is not the person's own word but follows from something else they asked, so it ends no stop (SPEC.md §14).</summary>
    internal bool KeepsStops { get; init; }

    /// <summary>Does what the command line asked.</summary>
    /// <param name="arguments">What followed <c>parley agents</c>.</param>
    /// <param name="everyone">Whether <see cref="Everyone"/> was given, which is taken with the options several commands share.</param>
    /// <param name="launchedByParley">Whether this runs inside an agent a node started.</param>
    /// <param name="cancellationToken">Cancels the calls.</param>
    /// <returns>The exit code: 0 done, 64 not understood, 69 when anything was not done.</returns>
    public async Task<int> RunAsync(
        IReadOnlyList<string> arguments, bool everyone, bool launchedByParley, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        var action = arguments.Count == 0 ? "list" : arguments[0];

        if (InsteadOf(action) is { } instead)
        {
            await error.WriteLineAsync(instead).ConfigureAwait(false);

            return Usage;
        }

        // A list typed with commas, as PowerShell's own lists are, names the same agents.
        var named = arguments.Skip(1)
            .SelectMany(each => each.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var understood = action == "list" ? named.Count == 0 && !everyone
            : Acts.Contains(action, StringComparer.Ordinal) && everyone == (named.Count == 0);

        if (!understood)
        {
            await error.WriteLineAsync($"Usage: {Grammar}").ConfigureAwait(false);

            return Usage;
        }

        if (launchedByParley && action != "list")
        {
            await error.WriteLineAsync(
                "This is an agent Parley started. No agent has authority over another, so starting and stopping them is the "
                + "person's to do, from a window of their own.").ConfigureAwait(false);

            return Unavailable;
        }

        using var directory = open();

        // A stop is recorded whoever is running, and ends one that attaches later (SPEC.md §14); waiting would let the broker's own
        // wakes go first.
        var settles = action is not ("list" or "stop");

        var (agents, unreachable) = !settles
            ? await ReadAsync(directory, cancellationToken).ConfigureAwait(false)
            : await ReadSettledAsync(directory, cancellationToken).ConfigureAwait(false);

        foreach (var (project, problem) in unreachable)
        {
            await error.WriteLineAsync($"{project} is left out: {Inert.Line(problem)}").ConfigureAwait(false);
        }

        // Read once: the same files answer every question below about which projects are another broker's.
        var here = directory.Projects;

        if (action == "list")
        {
            var listed = await ListAsync(directory, agents, [.. unreachable.Select(one => one.Project)], cancellationToken).ConfigureAwait(false);

            foreach (var project in catalogue.Identities.SelectMany(identity => Elsewhere(here, identity)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                await error.WriteLineAsync(
                    $"{project} is on another broker, reached by address, so its agents and what they owe there are not listed.")
                    .ConfigureAwait(false);
            }

            return listed;
        }

        var chosen = new List<Agent>();

        foreach (var name in named)
        {
            var found = Found(agents, name);

            if (found is [var only])
            {
                chosen.Add(only);

                continue;
            }

            // Two agents can have one whole name, each in a project of its own, and then no name tells them apart.
            var apart = found.TrueForAll(a => a.In.Any(i => agents.Count(other => other.IsCalled(i.Row.Name.Value)) == 1));

            await error.WriteLineAsync(found.Count == 0
                ? $"No agent{(unreachable.Count > 0 ? " in a project that answered" : string.Empty)} is called '{Inert.Line(name)}', so nothing was done. `parley agents` lists them."
                : $"'{Inert.Line(name)}' is more than one agent, so nothing was done. "
                    + (apart ? "Name one: " : "No name tells them apart, so use the agent's page in the terminal or the web console: ")
                    + $"{string.Join(", ", found.SelectMany(a => a.In.Select(i => $"{i.Row.Name.Value} in {i.Project}")))}.")
                .ConfigureAwait(false);

            return Unavailable;
        }

        if (everyone)
        {
            chosen = [.. agents.Where(a => !a.Retired)];
        }

        var all = unreachable.Count == 0;

        foreach (var identity in everyone ? catalogue.Identities : [])
        {
            // Active in no project held here, so no broker here can act on it: every agent was asked for, and this one was not done.
            if (Elsewhere(here, identity) is { Count: > 0 } away
                && !chosen.Exists(a => a.In.Any(i => i.Row.Identity == identity && i.Row.Name.Machine == NodeCatalogue.Machine)))
            {
                all = false;
                await error.WriteLineAsync(
                    $"{catalogue.NameOf(identity)}: it is in {string.Join(", ", away)}, on another broker, so it was left alone.")
                    .ConfigureAwait(false);
            }
        }

        if (chosen.Count == 0)
        {
            await output.WriteLineAsync("There is no agent to do that to.").ConfigureAwait(false);

            return all ? 0 : Unavailable;
        }

        // Started again since it was read, so what was read no longer says who is running.
        if (settles && StillSettling(here) > TimeSpan.Zero)
        {
            await error.WriteLineAsync("A project's broker started meanwhile, so nothing was asked. Type the command again.").ConfigureAwait(false);

            return Unavailable;
        }

        chosen = [.. chosen.Distinct()];

        foreach (var agent in KeepsStops && action == "start" ? chosen.Where(agent => agent.Everywhere.Stopped).ToList() : [])
        {
            _ = chosen.Remove(agent);
            await output.WriteLineAsync($"{agent.Name}: {EnrollCommand.LeftStopped}").ConfigureAwait(false);
        }

        if (chosen.Count == 0)
        {
            return all ? 0 : Unavailable;
        }

        all &= action == LetThrough
            ? await LetThroughAsync(directory, chosen, everyone, cancellationToken).ConfigureAwait(false)
            : await ActAsync(directory, Enum.Parse<AgentAct>(action, ignoreCase: true), chosen, everyone, cancellationToken).ConfigureAwait(false);

        foreach (var agent in action == "start" ? chosen.Where(agent => !agent.Retired) : [])
        {
            if (Elsewhere(here, agent) is { Count: > 0 } away)
            {
                await output.WriteLineAsync(
                    $"{agent.Name} is also in {string.Join(", ", away)}, on another broker. If you stopped it there, it stays stopped until you start it there.")
                    .ConfigureAwait(false);
            }
        }

        return all ? 0 : Unavailable;
    }

    /// <summary>What to type in place of two verbs there are no longer, or null for any other.</summary>
    /// <param name="verb">What was typed.</param>
    /// <returns>The sentence.</returns>
    internal static string? InsteadOf(string verb) => verb switch
    {
        "freeze" => "'freeze' is not a command here. Use `parley agents stop <agent>`: it stays stopped until you start it.",
        "unfreeze" => "'unfreeze' is not a command here. Use `parley agents start <agent>`.",
        _ => null,
    };

    // An agent renamed on this machine keeps its older name at a broker until it attaches (SPEC.md §4.1.1), so its new name is
    // looked up here and the checkout found by its identifier. A name a broker has means that agent, as it always did.
    private List<Agent> Found(IReadOnlyList<Agent> agents, string name)
    {
        List<Agent> Holding(AgentIdentity identity) =>
            [.. agents.Where(a => a.In.Any(i => i.Row.Identity == identity && i.Row.Name.Machine == NodeCatalogue.Machine))];

        if (Checkout.Known && Holding(Checkout) is { Count: > 0 } known)
        {
            return known;
        }

        var called = agents.Where(a => a.IsCalled(name)).ToList();

        // Its own row was not read. Another checkout's may have its name, so only a row that names no checkout can be meant.
        if (Checkout.Known)
        {
            return [.. called.Where(a => a.In.All(i => !i.Row.Identity.Known))];
        }

        var role = AgentName.TryCreate(name, out var whole) ? whole.Machine == NodeCatalogue.Machine ? whole.Role : string.Empty : name;

        return called.Count == 0 && catalogue.TryResolve(role, project: null, out var renamed, out _) ? Holding(renamed) : called;
    }

    private async Task<int> ListAsync(
        BrokerDirectory directory, IReadOnlyList<Agent> agents, IReadOnlyList<string> unread, CancellationToken cancellationToken)
    {
        var partly = unread.Count > 0;

        if (agents.Count == 0)
        {
            await output.WriteLineAsync(partly ? "No project that answered has an agent." : "No agents registered.")
                .ConfigureAwait(false);

            return partly ? Unavailable : 0;
        }

        var rows = new List<(string Name, string Standing, string Owes, string Projects)> { ("AGENT", "STATE", "OWES", "PROJECTS") };

        // The wait-for graph the screens count from: one edge for each open exchange, on whoever holds the next word, whether
        // or not its message has been collected. The count an agent is told of its own work leaves the uncollected out, and
        // one that is stopped is the one with those.
        var waiting = new Dictionary<string, IReadOnlyList<WaitingEdge>>(StringComparer.Ordinal);

        foreach (var at in agents.SelectMany(a => a.In).Select(i => i.At).DistinctBy(at => at.Name.Value))
        {
            if ((await BrokerDirectory.ReadAsync(() => new BrokerClient(directory.ClientFor(at)).WaitingAsync(cancellationToken))
                    .ConfigureAwait(false)).Value is { } edges)
            {
                waiting[at.Name.Value] = edges;
            }
            else
            {
                partly = true;
                await error.WriteLineAsync($"{at.Name.Value} did not say what waits on its agents.").ConfigureAwait(false);
            }
        }

        foreach (var agent in agents.OrderBy(a => a.Retired).ThenBy(a => a.Name, StringComparer.Ordinal))
        {
            // A retired name's work is not this agent's to do any more, as the screens have it.
            var counting = agent.In.Where(i => agent.Retired || i.Row.Status == AgentStatus.Active).ToList();
            var counted = counting.TrueForAll(i => waiting.ContainsKey(i.Project));
            var owes = counting.Sum(i => waiting.GetValueOrDefault(i.Project, [])
                .Where(edge => edge.WaitedOn == i.Row.Name).Select(edge => edge.ExchangeId).Distinct().Count());

            rows.Add((
                agent.Name,
                StandingOf(agent),
                owes == 0 && counted ? "-" : owes.ToString(CultureInfo.InvariantCulture) + (counted ? string.Empty : "+?"),
                string.Join(", ", agent.In.Select(i => i.Project
                    + (i.Row.Name.Value == agent.Name ? string.Empty : $" as {i.Row.Name.Value}")

                    // Each broker retires its own row, so one can be retired here and at work there: the state says only the second.
                    + (!agent.Retired && i.Row.Status == AgentStatus.Retired ? " (retired)" : string.Empty)))));
        }

        var (name, standing, owing) = (rows.Max(r => r.Name.Length), rows.Max(r => r.Standing.Length), rows.Max(r => r.Owes.Length));

        foreach (var row in rows)
        {
            await output.WriteLineAsync(
                $"{row.Name.PadRight(name)}  {row.Standing.PadRight(standing)}  {row.Owes.PadRight(owing)}  {row.Projects}")
                .ConfigureAwait(false);
        }

        // A repository the person is moving: whether its folder may be moved yet, and the command once it may (feature 067).
        var moves = RepositoryMove.Every(
            agents.SelectMany(a => a.In.Select(i => (i.Project, i.Row)))
                .GroupBy(i => i.Project, i => i.Row, StringComparer.Ordinal)
                .Select(rows => (rows.Key, (IReadOnlyList<AgentRecord>)[.. rows], waiting.GetValueOrDefault(rows.Key, []))),
            unread);

        foreach (var move in moves)
        {
            // A project on another broker is not read from here, so what it may start is said beside the word safe.
            var away = agents.Where(a => a.In.Any(i => move.Is(i.Project, i.Row.Name.Value)))
                .SelectMany(a => Elsewhere(directory.Projects, a)).Distinct(StringComparer.Ordinal).ToList();

            await output.WriteLineAsync(
                $"{Environment.NewLine}{move.Name.Value}: {Moves.InALine(move)}."
                + (Moves.CanMove(move)
                    ? $" {Moves.Steps(move, Parley.Client.Rendering.PersonClock.Here)[^1].Text}{Environment.NewLine}    {Moves.Command}"
                        + (move.StoppedIn.Count > 0 ? $"{Environment.NewLine}{Moves.Steps(move, Parley.Client.Rendering.PersonClock.Here)[^1].After}" : string.Empty)
                    : string.Empty)
                + (away.Count > 0
                    ? $"{Environment.NewLine}{move.Role} is also in {string.Join(", ", away)}, on another broker: work from there can still start it. "
                        + "Stop it there before you move the folder."
                    : string.Empty)).ConfigureAwait(false);
        }

        // Under the table, since a command has to stand on its own line to be copied (feature 065).
        foreach (var agent in agents.Where(a => !a.Retired).OrderBy(a => a.Name, StringComparer.Ordinal))
        {
            if (SetupHolds.HeldAcross(agent.In.Select(i => i.Row)) is { } setup)
            {
                // The row the reason is on, which is never a retired one.
                var named = agent.In.First(i => SetupHolds.HeldBy(i.Row) is not null).Row.Name;

                await output.WriteLineAsync(
                    $"{Environment.NewLine}{agent.Name}: {SetupHolds.Reason(setup.Kind)}, so it can’t collect its messages. "
                    + HowTo(SetupHolds.Of(named, setup, owes: 0))).ConfigureAwait(false);
            }
        }

        return partly ? Unavailable : 0;
    }

    // One process serves every project, so the project where most is going on says what it is doing: a turn outranks being
    // attached, a stop outranks a start that waits for memory, that outranks being at rest, and a turn stopped on a refused
    // permission outranks one that ended well.
    private string StandingOf(Agent agent)
    {
        var (project, row, _) = agent.In
            .OrderByDescending(i => i.Row.Status == AgentStatus.Active)
            .ThenByDescending(i => i.Row.Move is not null)
            .ThenByDescending(i => i.Row.Turns?.RunningSince is not null)
            .ThenByDescending(i => i.Row.Held)
            .ThenByDescending(i => MemoryHolds.HeldBy(i.Row) is not null)
            .ThenByDescending(i => i.Row is { Connected: true, Turns: { LastEnded: not null, LastPermissionDenials: > 0 } })
            .ThenByDescending(i => i.Row.Connected)
            .First();

        return Standing.Join(
                [row],
                catalogue.NamesIn(project.Name.Value).Values.ToHashSet(StringComparer.Ordinal),
                PersonSeat.Adapter,
                NodeCatalogue.Machine)
            .First(each => each.Name == row.Name.Value).Standing;
    }

    // The projects an agent here is in that are another broker's: at an address, and not the one a project held here is at.
    private IReadOnlyList<string> Elsewhere(IReadOnlyList<ProjectSettings> here, AgentIdentity identity) =>
    [
        .. catalogue.ProjectsOf(identity)
            .Where(of => of.Value.Broker is not null
                && !here.Any(p => p.Name.Value == of.Key
                    && !catalogue.ElsewhereIn(of.Key, p.Endpoint).Contains(catalogue.NameOf(identity), StringComparer.Ordinal)))
            .Select(of => of.Key)
            .Order(StringComparer.Ordinal),
    ];

    private IReadOnlyList<string> Elsewhere(IReadOnlyList<ProjectSettings> here, Agent agent) =>
        agent.In[0].Row is { Identity.Known: true } row && row.Name.Machine == NodeCatalogue.Machine ? Elsewhere(here, row.Identity) : [];

    // An agent that outlived a broker reads as not running until it connects again, so a start would put a second process beside
    // it and a stop would pass it over. The broker writes the owner file as it takes the store, so its time is when that was.
    //
    // Looked at again after the read, because a broker can come up while the projects are being asked. A broker that keeps
    // starting over is not waited for without end: the look before each act refuses it.
    private async Task<(IReadOnlyList<Agent> Agents, IReadOnlyList<(string Project, string Problem)> Unreachable)> ReadSettledAsync(
        BrokerDirectory directory, CancellationToken cancellationToken)
    {
        for (var waits = 0; ; waits++)
        {
            if (StillSettling(directory.Projects) is var left && left > TimeSpan.Zero)
            {
                await output.WriteLineAsync(
                    "A project's broker started a moment ago, so this waits a few seconds for agents that were already open to connect to it.")
                    .ConfigureAwait(false);

                // A little over, since a timer may end a moment before the clock agrees, and that would read as a wait still owed.
                await Task.Delay(left + TimeSpan.FromMilliseconds(100), cancellationToken).ConfigureAwait(false);
            }

            var read = await ReadAsync(directory, cancellationToken).ConfigureAwait(false);

            if (waits == 2 || StillSettling(directory.Projects) == TimeSpan.Zero)
            {
                return read;
            }
        }
    }

    // How much longer an agent that outlived a broker may take to connect again to the one that took its place.
    private TimeSpan StillSettling(IReadOnlyList<ProjectSettings> projects)
    {
        var within = settling ?? Settling;
        var now = DateTimeOffset.UtcNow;

        // Ahead of the clock is a clock put back, and says nothing about when the broker started.
        return projects
            .Select(p => now - TakenAt(p.Store))
            .Where(age => age >= TimeSpan.Zero && age < within)
            .Select(age => within - age)
            .DefaultIfEmpty(TimeSpan.Zero)
            .Max();
    }

    private static DateTimeOffset TakenAt(string store)
    {
        try
        {
            return new DateTimeOffset(File.GetLastWriteTimeUtc(store + StoreFiles.Owner));
        }
        catch (Exception unread) when (unread is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return DateTimeOffset.MinValue;
        }
    }

    // What was done goes to the output and what was not to the error, each in the words every surface uses.
    private async Task<bool> ActAsync(
        BrokerDirectory directory, AgentAct act, IReadOnlyList<Agent> chosen, bool everyone, CancellationToken cancellationToken)
    {
        var outcome = await AgentActing.DoAsync(
            directory,
            act,
            [.. chosen.Select(agent => agent.Everywhere)],
            $"a person asked for a {act.ToString().ToLowerInvariant()} on the command line",
            readFrom: chosen.SelectMany(agent => agent.In).DistinctBy(at => at.Project).ToDictionary(at => at.Project, at => at.Run, StringComparer.Ordinal),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        ActOutcome Only(IEnumerable<ActedOn> done, IEnumerable<LeftAlone> left) => outcome with { Done = [.. done], Left = [.. left] };

        // One whose checkout is not set up has steps of its own, a command to copy among them.
        var unready = outcome.Done.Where(done => Answer(done)?.Setup is not null).ToList();
        var whole = outcome.Done.Except(unready).Where(done => Only([done], []).Complete).ToList();
        var not = outcome.Done.Except(unready).Except(whole).ToList();
        var fine = outcome.Left.Where(left => AsWanted(act, left.Agent, everyone)).ToList();
        var left = outcome.Left.Except(fine).ToList();

        if (whole.Count + fine.Count > 0)
        {
            await output.WriteLineAsync(Inert.Line(Only(whole, fine).Says())).ConfigureAwait(false);
        }

        foreach (var done in whole)
        {
            if (Answer(done)?.Memory is { } wait)
            {
                await output.WriteLineAsync(
                    $"{done.On.Agent.Name.Role}: {MemoryHolds.Amounts(wait)} {MemoryHolds.Next} To let it go on now, run `parley agents {LetThrough}` with its name.")
                    .ConfigureAwait(false);
            }
        }

        if (not.Count + left.Count > 0)
        {
            await error.WriteLineAsync(Inert.Line(Only(not, left).Says())).ConfigureAwait(false);
        }

        foreach (var done in unready)
        {
            var (agent, setup) = (done.On.Agent.Name, Answer(done)!.Setup!);

            await error.WriteLineAsync(act == AgentAct.Start
                ? $"{agent.Value}: {NotStarted(SetupHolds.Of(agent, setup, owes: 0))}"
                : $"{agent.Value}: {SetupHolds.NotRestarted(agent, setup)}").ConfigureAwait(false);
        }

        return not.Count + left.Count + unready.Count == 0;
    }

    private static StartAnswer? Answer(ActedOn done) => done.In.Select(at => at.Start).FirstOrDefault(start => start is not null);

    // Left alone because it is as the act wants it already; for everyone, also because the act is not for one like it.
    private static bool AsWanted(AgentAct act, AgentEverywhere agent, bool everyone) =>
        !agent.Moving && !agent.Left
        && ((act == AgentAct.Stop && agent.Stopped)
            || (act == AgentAct.Start && !agent.Stopping && (agent.HeldByANode || agent.Outside))
            || (everyone && !agent.Away && !(act == AgentAct.Start && agent.Stopping)));

    // Lets through each start or turn that waits for memory: every project holds its own, so each is asked, and one that could not be
    // is named, because what waits there still does.
    private async Task<bool> LetThroughAsync(
        BrokerDirectory directory, IReadOnlyList<Agent> chosen, bool everyone, CancellationToken cancellationToken)
    {
        var all = true;

        foreach (var agent in chosen)
        {
            var waits = agent.In.Where(i => i.Row.Status == AgentStatus.Active && MemoryHolds.AnyFor(i.Row) is not null).ToList();
            var went = false;
            string? problem = null;

            foreach (var at in waits)
            {
                var asked = await BrokerDirectory.ReadAsync(() => new BrokerClient(directory.ClientFor(at.At)).StartAnywayAsync(
                    at.Row.Name, "a person asked from the command line", cancellationToken)).ConfigureAwait(false);

                went |= asked is { Reachable: true, Value: true };

                if (asked.Problem?.Replace(BrokerDirectory.OfThePage, string.Empty, StringComparison.Ordinal) is { } lost)
                {
                    problem ??= $"{at.Project} could not be asked, so what waits there still does: {lost}";
                }
            }

            var did = problem is null && (went || (everyone && waits.Count == 0));
            var said = waits.Count == 0 ? "it does not wait for memory, so nothing was asked."
                : went ? "it was let through, though its machine is short of memory."
                : problem is null ? "it no longer waits for memory, so nothing was asked." : string.Empty;

            await (did ? output : error).WriteLineAsync($"{agent.Name}: {Inert.Line($"{said} {problem}".Trim())}").ConfigureAwait(false);
            all &= did;
        }

        return all;
    }

    // What a person runs, on a line of its own so it can be copied, after what is wrong, the file named, and the
    // whole first step where the command alone is not it.
    private static string HowTo(SetupHold hold)
    {
        // Where a missing folder went is the person's to say, so the likeliest answer is given with the others' first words.
        if (hold.Question(Parley.Client.Rendering.PersonClock.Here) is { } question)
        {
            var moved = question.Answers[0];

            return string.Join(
                Environment.NewLine,
                [
                    string.Join(' ', [hold.Why, .. question.FirstMissing, $"{moved.Title}: {moved.Text}"]),
                    "    " + moved.Command,
                    .. question.Answers.Skip(1).Select(other => $"{other.Title}: {other.Text}"),
                ]);
        }

        var (steps, command) = SetupHolds.Steps(hold);
        var renamed = SetupHolds.Renamed(hold);

        // A command that names no agent is run in the agent's folder, which the first step says.
        var first = !SetupHolds.Mends(hold.Kind) || command == Moves.Command ? $"{hold.Why} {steps[0]}"
            : renamed.Length > 0 ? $"On {hold.Machine}, run this. {renamed}"
            : $"On {hold.Machine}, run:";

        return command is null ? first : $"{first}{Environment.NewLine}    {command}";
    }

    private static string NotStarted(SetupHold hold) => string.Join(
        Environment.NewLine,
        $"it was not started: {SetupHolds.Reason(hold.Kind)}. No turn was used. {HowTo(hold)}",
        SetupHolds.Mends(hold.Kind)
            ? "That puts it right and starts it. Nothing it owes is lost."
            : "Parley starts it for what is waiting once that is right. Nothing it owes is lost.");

    private static async Task<(IReadOnlyList<Agent> Agents, IReadOnlyList<(string Project, string Problem)> Unreachable)> ReadAsync(
        BrokerDirectory directory, CancellationToken cancellationToken)
    {
        var (projects, unread) = directory.Read();
        var unreachable = new List<(string, string)>();
        var placed = new List<Placed>();

        if (unread is { Length: > 0 })
        {
            unreachable.Add((AgentProjects.Unlisted, unread));
        }

        foreach (var project in projects)
        {
            var broker = new BrokerClient(directory.ClientFor(project));
            var read = await BrokerDirectory.ReadAsync(() => broker.RegistryAsync(cancellationToken)).ConfigureAwait(false);

            if (read.Value is not { } registry)
            {
                unreachable.Add((project.Name.Value,
                    read.Problem?.Replace(BrokerDirectory.OfThePage, string.Empty, StringComparison.Ordinal) ?? "it did not answer"));

                continue;
            }

            placed.AddRange(registry.Where(a => !a.Facilitator && !PersonSeat.Is(a.Name)).Select(a => new Placed(project, a, broker.RegistryRun)));
        }

        // The identity and the machine are the agent (SPEC.md §4.1.1); a row with none is known only by its name.
        var agents = placed
            .GroupBy(p => p.Row.Identity.Known ? $"{p.Row.Identity}\n{p.Row.Name.Machine}" : p.Row.Name.Value, StringComparer.Ordinal)
            .Select(g => new Agent([.. g]))
            .ToList();

        return (agents, unreachable);
    }

    // The project as it was read, so nothing looks it up again in the instant its file is being replaced, and the run of its
    // broker that answered.
    private sealed record Placed(ProjectSettings At, AgentRecord Row, string Run)
    {
        public string Project => At.Name.Value;
    }

    private sealed record Agent(IReadOnlyList<Placed> In)
    {
        // What it is called where it is active: an earlier name can stand, retired, in another project.
        public string Name => (In.FirstOrDefault(i => i.Row.Status == AgentStatus.Active) ?? In[0]).Row.Name.Value;

        public bool Retired => In.All(i => i.Row.Status == AgentStatus.Retired);

        // As every surface acts on it: where it is active, under each project's own name for it.
        public AgentEverywhere Everywhere => new(
            (In.FirstOrDefault(i => i.Row.Status == AgentStatus.Active) ?? In[0]).Row.Name,
            [.. In.Where(i => i.Row.Status == AgentStatus.Active).Select(i => new AgentIn(i.Project, i.Row))]) { Retired = Retired };

        public bool IsCalled(string name) =>
            In.Any(i => string.Equals(i.Row.Name.Value, name, StringComparison.Ordinal)
                || string.Equals(i.Row.Name.Role, name, StringComparison.Ordinal));
    }
}
