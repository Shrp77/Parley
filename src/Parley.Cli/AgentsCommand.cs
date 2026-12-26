using System.Globalization;
using Grpc.Core;
using Parley.Client;
using Parley.Client.Views;
using Parley.Configuration;
using Parley.Core;

namespace Parley.Cli;

/// <summary>Lists this machine's deployment's agents in every project at once, and starts, stops, restarts, freezes and unfreezes them.</summary>
/// <param name="open">Opens the projects to ask.</param>
/// <param name="catalogue">This machine's Agents registry, which says what it can start.</param>
/// <param name="output">Where to report.</param>
/// <param name="error">Where to report what was not done.</param>
/// <param name="settling">How long after a broker starts an act waits; <see cref="Settling"/> but in a test.</param>
/// <remarks>
/// <para>
/// <b>Only acts that can be undone</b> (the owner, exchange #57; SPEC.md §10.2). A stop waits for the turn, and what an agent owes
/// stays owed. Retiring, purging and killing lose something, so a person reads what first, on a screen.
/// </para>
/// <para>
/// <b>An agent is one thing here, whatever each project calls it.</b> One process serves every project it is in, so it is
/// listed once, found by its identity as a freeze finds it (SPEC.md §4.1.1), and asked through one project: the next only when
/// that one did not pass it on, and never after a start was refused, whose reason is as true there.
/// </para>
/// <para>
/// <b>Every name is resolved before anything is asked</b>, so a misspelt second name does not leave the first one stopped.
/// </para>
/// <para>
/// <b>It reads the projects this machine holds.</b> One an agent here is in by address is another broker's, and that machine's
/// to list; it is named rather than passed over, because a freeze that misses it leaves work there able to start the agent.
/// </para>
/// </remarks>
internal sealed class AgentsCommand(Func<BrokerDirectory> open, NodeCatalogue catalogue, TextWriter output, TextWriter error, TimeSpan? settling = null)
{
    /// <summary>The option only this command takes: every agent, where names would go.</summary>
    internal const string Everyone = "--all";

    /// <summary>How the command is typed.</summary>
    internal const string Grammar = "parley agents [list] | start | stop | restart | freeze | unfreeze | start-anyway <agent>... | --all";

    /// <summary>How long after a broker takes its store the agents that outlived the last one may still be connecting again.</summary>
    /// <remarks>
    /// An adapter that lost its broker tries again every two seconds (<c>BrokerLink.RetryAfter</c>), and one opened while the broker
    /// was down every ten (<c>AdapterLinks.LookEvery</c>). Longer than both, because it is counted from before the broker
    /// answers. The broker's own wakes wait five seconds for the first kind (<c>BrokerRuntime.RestartWakeDelay</c>).
    /// </remarks>
    internal static readonly TimeSpan Settling = TimeSpan.FromSeconds(15);

    private const int Usage = 64;          // EX_USAGE
    private const int Unavailable = 69;    // EX_UNAVAILABLE

    private static readonly string[] Acts = ["start", LetThrough, "stop", "restart", "freeze", "unfreeze"];

    /// <summary>Lets through a start or turn that waits for memory.</summary>
    private const string LetThrough = "start-anyway";

    /// <summary>The one checkout an act is for, when the caller knows it and not only a name.</summary>
    internal AgentIdentity Checkout { get; init; }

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

        // A freeze is recorded whoever is running, and stops one that attaches later (SPEC.md §14); waiting would let the broker's
        // own wakes go first.
        var settles = action is not ("list" or "freeze");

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

        foreach (var agent in chosen.Distinct())
        {
            // Started again since it was read, so what was read no longer says who is running.
            if (settles && StillSettling(here) > TimeSpan.Zero)
            {
                await error.WriteLineAsync(
                    $"{agent.Name}: a project's broker started meanwhile, so nothing more was asked. Type the command again.").ConfigureAwait(false);

                return Unavailable;
            }

            // Lines that go under the answer, a command to copy among them: the answer itself is held to one.
            List<string> under = [];
            var (did, said) = await ActAsync(directory, action, agent, everyone, unreachable.Count > 0, under, cancellationToken).ConfigureAwait(false);

            if (action is "freeze" or "unfreeze" && !agent.Retired && Elsewhere(here, agent) is { Count: > 0 } missed)
            {
                // Lifting one where it was made is all an unfreeze is asked for; a freeze that misses a project does not hold.
                did &= action == "unfreeze";
                said += $" Not in {string.Join(", ", missed)}, on another broker: "
                    + (action == "freeze" ? "work from there can still start it." : "any freeze made there stands.");
            }

            await (did ? output : error).WriteLineAsync($"{agent.Name}: {Inert.Line(said)}").ConfigureAwait(false);

            foreach (var line in under)
            {
                await (did ? output : error).WriteLineAsync(line).ConfigureAwait(false);
            }

            all &= did;
        }

        return all ? 0 : Unavailable;
    }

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
        // one that is stopped or frozen is the one with those.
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
                        + "Freeze it there before you move the folder."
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
    // attached, a freeze outranks a start that waits for memory, that outranks being at rest, and a turn stopped on a refused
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

    private static async Task<(bool Did, string Said)> ActAsync(
        BrokerDirectory directory, string action, Agent agent, bool everyone, bool partly, List<string> under, CancellationToken cancellationToken)
    {
        if (agent.Retired)
        {
            return (false, "it is retired, so nothing was asked. Reinstate it in the terminal or the web console first.");
        }

        var active = agent.In.Where(i => i.Row.Status == AgentStatus.Active).ToList();
        var first = active[0];

        // A move keeps it stopped until it ends. An unfreeze would end that too, and start it in a folder the person may be moving.
        if (action != "stop" && active.Exists(i => i.Row.Move is not null))
        {
            // Everyone is frozen in a project the move has not reached, as Freeze all has it: its work could start the agent.
            if (action == "freeze" && everyone && active.Exists(i => i.Row.Move is null))
            {
                var there = await AgentFreezing.FreezeAmongAllAsync(directory, first.Project, first.Row.Name, cancellationToken).ConfigureAwait(false);
                var moving = string.Join(", ", active.Where(i => i.Row.Move is not null).Select(i => i.Project));

                return (there.Complete, AgentFreezing.Describe(there).Replace(BrokerDirectory.OfThePage, string.Empty, StringComparison.Ordinal)
                    + $" In {moving} the move of its repository keeps it stopped.");
            }

            return (false, "its repository is being moved, so nothing was asked. Finish the move, or cancel it in the terminal or the web console.");
        }

        if (action is "freeze" or "unfreeze")
        {
            // Only one that reads frozen, as the screens offer it. A freeze the broker's last start lifted is kept in its store
            // until the start it owes is made, and an unfreeze would spend that start before the agent's node is back to hear it,
            // or beside a session that is still connecting again.
            if (action == "unfreeze" && !active.Exists(i => i.Row.Held))
            {
                return (true, partly ? "it is not frozen in any project that answered." : "it is not frozen.");
            }

            var outcome = action == "freeze"
                ? await AgentFreezing.FreezeAsync(directory, first.Project, first.Row.Name, cancellationToken: cancellationToken).ConfigureAwait(false)
                : await AgentFreezing.UnfreezeAsync(directory, first.Project, first.Row.Name, cancellationToken).ConfigureAwait(false);

            return (outcome.Complete, AgentFreezing.Describe(outcome).Replace(BrokerDirectory.OfThePage, string.Empty, StringComparison.Ordinal));
        }

        var running = active.Where(i => i.Row.Connected).ToList();
        var held = running.Where(i => !i.Row.OpenOutside).ToList();

        // Reads as not running, but its node holds it in a turn and may start it again after (SPEC.md §10.2).
        if (action == "stop" && running.Count == 0)
        {
            held = [.. active.Where(i => i.Row.FinishingUnattached)];
        }

        const string LeftRunning = "a node that is gone left it running, so only Kill ends it, in the terminal or the web console.";
        const string NoNode = "nothing was asked: no node on its machine is running.";

        if (action == LetThrough)
        {
            var let = active.Where(i => MemoryHolds.AnyFor(i.Row) is not null).ToList();

            return let.Count == 0
                ? (everyone, "it does not wait for memory, so nothing was asked.")
                : await AskAsync(
                    directory,
                    let,
                    (broker, at) => broker.StartAnywayAsync(at.Row.Name, "a person asked from the command line", cancellationToken),
                    "it was let through, though its machine is short of memory.",
                    "it no longer waits for memory, so nothing was asked.",
                    refusalStands: true,
                    everyPlace: true).ConfigureAwait(false);
        }

        if (action == "start")
        {
            if (active.Exists(i => i.Row.Held))
            {
                return (false, "it is frozen, so nothing was asked. Unfreeze it first.");
            }

            SetupHold? unready = null;
            MemoryWait? waiting = null;

            Func<BrokerClient, Placed, Task<bool>> start = async (broker, at) =>
            {
                var answer = await broker.StartAsync(at.Row.Name, "a person asked from the command line", at.Run, cancellationToken)
                    .ConfigureAwait(false);

                // Its checkout stopped it (feature 065), which is as true of every project: one folder serves them all, so no
                // other broker is asked.
                unready = answer.Setup is { } setup ? SetupHolds.Of(at.Row.Name, setup, owes: 0) : null;
                waiting = answer.Memory;

                return answer.Asked || unready is not null;
            };

            if (running.Count == 0)
            {
                var asked = await AskAsync(directory, active, start, "its node was asked to start it.", NoNode, refusalStands: true).ConfigureAwait(false);

                return unready is not null ? (false, NotStarted(unready, under))
                    : waiting is { } wait && asked.Did
                        ? (true, $"it is {MemoryHolds.State(wait)}. {MemoryHolds.Amounts(wait)} {MemoryHolds.Next} To let it go on now, run `parley agents {LetThrough}` with its name.")
                    : asked;
            }

            if (held.Count == 0)
            {
                return running.Exists(i => i.Row.Unsupervised)
                    ? (false, LeftRunning)
                    : (true, "it is already running, open outside Parley, so whoever opened it gives it its turns.");
            }

            // One still finishing the turn a stop waits for reads as running, and nothing here tells it apart, so a running
            // agent that is named is asked, as the screens ask it. The broker makes that start once the process has gone,
            // unless another turn began first, which answers it (SPEC.md §11.1), so it is not promised. For everyone it would
            // buy a turn from each agent that is simply running, so it is said instead.
            //
            // One whose runner cannot take turns is asked too, since a stop may be waiting for it and nothing here shows one,
            // but the person is told what a turn comes to until Claude works (FR-009), rather than promised one.
            var why = held.Select(i => RunnerHolds.HeldBy(i.Row)).FirstOrDefault(problem => problem is not null);

            return everyone
                ? (true, "it is already running. If you have just stopped it, start it by name.")
                : await AskAsync(
                    directory,
                    held,
                    start,
                    why is null
                        ? "it is still running, so its node was asked to give it a turn. If you have just stopped it, look again "
                          + "with `parley agents` once its turn is over, and start it again if it has stopped."
                        : $"it is running but cannot take turns ({RunnerHolds.Reason(why.Kind)}). Its node was asked, which "
                          + "starts it again if you have just stopped it; until Claude works, a turn stops the same way.",
                    NoNode,
                    refusalStands: true).ConfigureAwait(false);
        }

        // One whose start waits for memory runs nothing yet, and would start after the person said stop.
        if (action == "stop" && running.Count == 0 && held.Count == 0
            && active.Where(i => MemoryHolds.HeldBy(i.Row) is not null).ToList() is { Count: > 0 } waits)
        {
            return await AskAsync(
                directory,
                waits,
                async (broker, at) => (await broker.StopAsync(at.Row.Name, "a person stopped it from the command line", cancellationToken: cancellationToken).ConfigureAwait(false)).Acted,
                "it waited for memory to start, and that start was taken back.",
                "it no longer waits for memory, and it is not running.",
                everyPlace: true).ConfigureAwait(false);
        }

        if (held.Count == 0)
        {
            // Everyone is whoever this applies to: one already at rest is as a stop wants it, and is not somebody to start.
            return running.Count == 0
                ? (action == "stop" || everyone, action == "stop" ? "it is not running." : "it is not running, so there is nothing to restart.")
                : (false, running.Exists(i => i.Row.Unsupervised)
                    ? LeftRunning
                    : "it is open outside Parley, so only whoever opened it can close it.");
        }

        if (action == "restart" && active.Exists(i => i.Row.Held))
        {
            return (false, "it is frozen, so it stops and is not started again. Unfreeze it first.");
        }

        var restart = action == "restart";

        string? unmade = null;

        // A start that waits for memory is one project's own, so a stop takes back each: the rest would start it again.
        List<Placed> waitsToo = restart ? [] : [.. active.Where(i => MemoryHolds.HeldBy(i.Row) is not null)];

        // Until one broker has asked: each asks the same node about the same process.
        var ended = await AskAsync(
            directory,
            [.. held, .. waitsToo.Where(i => !held.Contains(i))],
            async (broker, at) =>
            {
                if (!restart)
                {
                    return (await broker.StopAsync(at.Row.Name, "a person stopped it from the command line", cancellationToken: cancellationToken)
                        .ConfigureAwait(false)).Acted;
                }

                var answer = await broker.RestartAsync(at.Row.Name, "a person restarted it from the command line", cancellationToken: cancellationToken)
                    .ConfigureAwait(false);

                // As for a start: one folder serves every project, so no other broker is asked.
                unmade = answer.Setup is { } setup ? SetupHolds.NotRestarted(at.Row.Name, setup) : null;

                return answer.Asked || unmade is not null;
            },
            $"its node was asked to {action} it once its current turn is over.",
            "nothing was asked: it stopped running meanwhile.",
            everyPlace: waitsToo.Count > 0).ConfigureAwait(false);

        return unmade is null ? ended : (false, unmade);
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
        var first = SetupHolds.Mends(hold.Kind) ? renamed.Length > 0 ? $"On {hold.Machine}, run this. {renamed}" : $"On {hold.Machine}, run:" : $"{hold.Why} {steps[0]}";

        return command is null ? first : $"{first}{Environment.NewLine}    {command}";
    }

    private static string NotStarted(SetupHold hold, List<string> under)
    {
        var how = HowTo(hold).Split(Environment.NewLine);

        under.AddRange(how[1..]);
        under.Add(SetupHolds.Mends(hold.Kind)
            ? "That puts it right and starts it. Nothing it owes is lost."
            : "Parley starts it for what is waiting once that is right. Nothing it owes is lost.");

        return $"it was not started: {SetupHolds.Reason(hold.Kind)}. No turn was used. {how[0]}";
    }

    // Asks each project until one says yes, which is enough for the one process they share, or every project where each holds
    // something of its own. Then one that could not be asked is named, because what it holds still stands.
    private static async Task<(bool Did, string Said)> AskAsync(
        BrokerDirectory directory,
        IReadOnlyList<Placed> places,
        Func<BrokerClient, Placed, Task<bool>> ask,
        string asked,
        string notAsked,
        bool refusalStands = false,
        bool everyPlace = false)
    {
        var did = false;
        string? problem = null;
        string? refused = null;

        foreach (var at in places)
        {
            var done = await BrokerDirectory.ReadAsync(async () =>
            {
                try
                {
                    return await ask(new BrokerClient(directory.ClientFor(at.At)), at).ConfigureAwait(false);
                }
                catch (RpcException refusal) when (refusalStands && refusal.StatusCode == StatusCode.FailedPrecondition)
                {
                    refused = refusal.Status.Detail;

                    return false;
                }
            }).ConfigureAwait(false);

            // A broker refuses a start because the agent is frozen or open outside Parley, or because it is not the run that was
            // read. Each is as true of the next project, whose broker may not have heard yet.
            if (refused is not null)
            {
                return (false, refused);
            }

            if (done is { Reachable: true, Value: true })
            {
                if (!everyPlace)
                {
                    return (true, asked);
                }

                did = true;
            }

            if (done.Problem?.Replace(BrokerDirectory.OfThePage, string.Empty, StringComparison.Ordinal) is { } lost)
            {
                problem ??= everyPlace ? $"{at.At.Name.Value} could not be asked, so what waits there still does: {lost}" : lost;
            }
        }

        return did ? (problem is null, problem is null ? asked : $"{asked} {problem}") : (false, problem ?? notAsked);
    }

    private static async Task<(IReadOnlyList<Agent> Agents, IReadOnlyList<(string Project, string Problem)> Unreachable)> ReadAsync(
        BrokerDirectory directory, CancellationToken cancellationToken)
    {
        var (projects, unread) = directory.Read();
        var unreachable = new List<(string, string)>();
        var placed = new List<Placed>();

        if (unread is { Length: > 0 })
        {
            unreachable.Add((AgentFreezing.Unlisted, unread));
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

        public bool IsCalled(string name) =>
            In.Any(i => string.Equals(i.Row.Name.Value, name, StringComparison.Ordinal)
                || string.Equals(i.Row.Name.Role, name, StringComparison.Ordinal));
    }
}
