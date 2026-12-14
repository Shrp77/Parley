using System.Globalization;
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
/// <remarks>
/// <para>
/// <b>Only acts that can be undone</b> (the owner, exchange #57; SPEC.md §10.2). A stop waits for the turn, and what an agent owes
/// stays owed. Retiring, purging and killing lose something, so a person reads what first, on a screen.
/// </para>
/// <para>
/// <b>An agent is one thing here, whatever each project calls it.</b> One process serves every project it is in, so it is
/// listed once, found by its identity as a freeze finds it (SPEC.md §4.1.1), and asked once.
/// </para>
/// <para>
/// <b>Every name is resolved before anything is asked</b>, so a misspelt second name does not leave the first one stopped.
/// </para>
/// <para>
/// <b>It reads the projects this machine holds.</b> One an agent here is in by address is another broker's, and that machine's
/// to list; it is named rather than passed over, because a freeze that misses it leaves work there able to start the agent.
/// </para>
/// </remarks>
internal sealed class AgentsCommand(Func<BrokerDirectory> open, NodeCatalogue catalogue, TextWriter output, TextWriter error)
{
    /// <summary>The option only this command takes: every agent, where names would go.</summary>
    internal const string Everyone = "--all";

    /// <summary>How the command is typed.</summary>
    internal const string Grammar = "parley agents [list] | start | stop | restart | freeze | unfreeze <agent>... | --all";

    private const int Usage = 64;          // EX_USAGE
    private const int Unavailable = 69;    // EX_UNAVAILABLE

    private static readonly string[] Acts = ["start", "stop", "restart", "freeze", "unfreeze"];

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

        var (agents, unreachable) = await ReadAsync(directory, cancellationToken).ConfigureAwait(false);

        foreach (var (project, problem) in unreachable)
        {
            await error.WriteLineAsync($"{project} is left out: {Inert.Line(problem)}").ConfigureAwait(false);
        }

        // Read once: the same files answer every question below about which projects are another broker's.
        var held = directory.Projects;

        if (action == "list")
        {
            var listed = await ListAsync(directory, agents, unreachable.Count > 0, cancellationToken).ConfigureAwait(false);

            foreach (var project in catalogue.Identities.SelectMany(identity => Elsewhere(held, identity)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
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
            var found = agents.Where(a => a.IsCalled(name)).ToList();

            if (found is [var only])
            {
                chosen.Add(only);

                continue;
            }

            // Two agents can have one whole name, each in a project of its own, and then no name tells them apart.
            var apart = found.TrueForAll(a => a.In.Any(i => agents.Count(other => other.IsCalled(i.Row.Name.Value)) == 1));

            await error.WriteLineAsync(found.Count == 0
                ? $"No agent is called '{Inert.Line(name)}', so nothing was done. `parley agents` lists them."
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
            // In no project held here, so no broker here can act on it: every agent was asked for, and this one was not done.
            if (catalogue.ProjectsOf(identity).Count is > 0 and var included && Elsewhere(held, identity) is var away && away.Count == included)
            {
                all = false;
                await error.WriteLineAsync(
                    $"{catalogue.NameOf(identity)}: it is only in {string.Join(", ", away)}, on another broker, so it was left alone.")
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
            var (did, said) = await ActAsync(directory, action, agent, everyone, cancellationToken).ConfigureAwait(false);

            if (action is "freeze" or "unfreeze" && !agent.Retired && Elsewhere(held, agent) is { Count: > 0 } missed)
            {
                did = false;
                said += $" Not in {string.Join(", ", missed)}, on another broker: "
                    + (action == "freeze" ? "work from there can still start it." : "a freeze there stands.");
            }

            await (did ? output : error).WriteLineAsync($"{agent.Name}: {Inert.Line(said)}").ConfigureAwait(false);

            all &= did;
        }

        return all ? 0 : Unavailable;
    }

    private async Task<int> ListAsync(
        BrokerDirectory directory, IReadOnlyList<Agent> agents, bool partly, CancellationToken cancellationToken)
    {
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
        }

        foreach (var agent in agents.OrderBy(a => a.Retired).ThenBy(a => a.Name, StringComparer.Ordinal))
        {
            var counted = agent.In.All(i => waiting.ContainsKey(i.Project));
            var owes = agent.In.Sum(i => waiting.GetValueOrDefault(i.Project, [])
                .Where(edge => edge.WaitedOn == i.Row.Name).Select(edge => edge.ExchangeId).Distinct().Count());

            rows.Add((
                agent.Name,
                StandingOf(agent),
                owes == 0 && counted ? "-" : owes.ToString(CultureInfo.InvariantCulture) + (counted ? string.Empty : "+?"),
                string.Join(", ", agent.In.Select(i => i.Project + (i.Row.Name.Value == agent.Name ? string.Empty : $" as {i.Row.Name.Value}")))));
        }

        var (name, standing, owing) = (rows.Max(r => r.Name.Length), rows.Max(r => r.Standing.Length), rows.Max(r => r.Owes.Length));

        foreach (var row in rows)
        {
            await output.WriteLineAsync(
                $"{row.Name.PadRight(name)}  {row.Standing.PadRight(standing)}  {row.Owes.PadRight(owing)}  {row.Projects}")
                .ConfigureAwait(false);
        }

        return partly ? Unavailable : 0;
    }

    // One process serves every project, so the project where most is going on says what it is doing: a turn outranks being
    // attached, and a freeze outranks being at rest.
    private string StandingOf(Agent agent)
    {
        var (project, row) = agent.In
            .OrderByDescending(i => i.Row.Status == AgentStatus.Active)
            .ThenByDescending(i => i.Row.Turns?.RunningSince is not null)
            .ThenByDescending(i => i.Row.Frozen)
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
    private IReadOnlyList<string> Elsewhere(IReadOnlyList<ProjectSettings> held, AgentIdentity identity) =>
    [
        .. catalogue.ProjectsOf(identity)
            .Where(of => of.Value.Broker is not null
                && !held.Any(p => p.Name.Value == of.Key
                    && !catalogue.ElsewhereIn(of.Key, p.Endpoint).Contains(catalogue.NameOf(identity), StringComparer.Ordinal)))
            .Select(of => of.Key)
            .Order(StringComparer.Ordinal),
    ];

    private IReadOnlyList<string> Elsewhere(IReadOnlyList<ProjectSettings> held, Agent agent) =>
        agent.In[0].Row is { Identity.Known: true } row && row.Name.Machine == NodeCatalogue.Machine ? Elsewhere(held, row.Identity) : [];

    private static async Task<(bool Did, string Said)> ActAsync(
        BrokerDirectory directory, string action, Agent agent, bool everyone, CancellationToken cancellationToken)
    {
        if (agent.Retired)
        {
            return (false, "it is retired, so nothing was asked. Reinstate it in the terminal or the web console first.");
        }

        var active = agent.In.Where(i => i.Row.Status == AgentStatus.Active).ToList();
        var first = active[0];

        if (action is "freeze" or "unfreeze")
        {
            var outcome = action == "freeze"
                ? await AgentFreezing.FreezeAsync(directory, first.Project, first.Row.Name, cancellationToken: cancellationToken).ConfigureAwait(false)
                : await AgentFreezing.UnfreezeAsync(directory, first.Project, first.Row.Name, cancellationToken).ConfigureAwait(false);

            return (outcome.Complete, AgentFreezing.Describe(outcome));
        }

        var running = active.Where(i => i.Row.Connected).ToList();
        var held = running.Find(i => !i.Row.OpenOutside);

        if (action == "start")
        {
            // One still finishing the turn a stop waits for reads as running, and nothing here tells it apart. The broker keeps
            // a start asked of it and makes it once the process has gone, so a running agent named is asked, as the screens ask
            // it. For everyone that would buy a turn from each agent that is simply running, so it is said instead.
            return active.Exists(i => i.Row.Frozen) ? (false, "it is frozen, so nothing was asked. Unfreeze it first.")
                : running.Count > 0 && held is null ? (true, "it is already running.")
                : held is not null && everyone ? (true, "it is already running. If you have just stopped it, start it by name.")
                : held is not null ? await AskAsync(directory, [held], (broker, name) => broker.StartAsync(name, "a person asked from the command line", cancellationToken),
                    "it is running, so its node was asked to give it a turn. If it is stopping, it starts again once it has stopped.",
                    "nothing was asked: no node on its machine is running.").ConfigureAwait(false)
                : await AskAsync(directory, active, (broker, name) => broker.StartAsync(name, "a person asked from the command line", cancellationToken),
                    "its node was asked to start it.", "nothing was asked: no node on its machine is running.").ConfigureAwait(false);
        }

        if (held is null)
        {
            // Everyone is whoever this applies to: one already at rest is as a stop wants it, and is not somebody to start.
            return running.Count == 0
                ? (action == "stop" || everyone, action == "stop" ? "it is not running." : "it is not running, so there is nothing to restart.")
                : (false, running.Exists(i => i.Row.Unsupervised)
                    ? "a node that is gone left it running, so only Kill ends it, in the terminal or the web console."
                    : "it is open outside Parley, so only whoever opened it can close it.");
        }

        if (action == "restart" && active.Exists(i => i.Row.Frozen))
        {
            return (false, "it is frozen, so it stops and is not started again. Unfreeze it first.");
        }

        var restart = action == "restart";

        // Once, at one broker: each asks the same node about the same process.
        return await AskAsync(
            directory,
            [held],
            (broker, name) => restart
                ? broker.RestartAsync(name, "a person restarted it from the command line", cancellationToken)
                : broker.StopAsync(name, "a person stopped it from the command line", cancellationToken),
            $"its node was asked to {action} it once its current turn is over.",
            "nothing was asked: it stopped running meanwhile.").ConfigureAwait(false);
    }

    private static async Task<(bool Did, string Said)> AskAsync(
        BrokerDirectory directory,
        IReadOnlyList<Placed> places,
        Func<BrokerClient, AgentName, Task<bool>> ask,
        string asked,
        string notAsked)
    {
        string? problem = null;

        foreach (var (project, row) in places)
        {
            var done = await BrokerDirectory.ReadAsync(() => ask(new BrokerClient(directory.ClientFor(project)), row.Name))
                .ConfigureAwait(false);

            if (done is { Reachable: true, Value: true })
            {
                return (true, asked);
            }

            problem ??= done.Problem?.Replace(BrokerDirectory.OfThePage, string.Empty, StringComparison.Ordinal);
        }

        return (false, problem ?? notAsked);
    }

    private static async Task<(IReadOnlyList<Agent> Agents, IReadOnlyList<(string Project, string Problem)> Unreachable)> ReadAsync(
        BrokerDirectory directory, CancellationToken cancellationToken)
    {
        var (projects, unread) = directory.Read();
        var unreachable = new List<(string, string)>();
        var placed = new List<Placed>();

        if (unread is { Length: > 0 })
        {
            unreachable.Add(("A project", unread));
        }

        foreach (var project in projects)
        {
            var read = await BrokerDirectory.ReadAsync(async () =>
                await new BrokerClient(directory.ClientFor(project)).RegistryAsync(cancellationToken).ConfigureAwait(false))
                .ConfigureAwait(false);

            if (read.Value is not { } registry)
            {
                unreachable.Add((project.Name.Value,
                    read.Problem?.Replace(BrokerDirectory.OfThePage, string.Empty, StringComparison.Ordinal) ?? "it did not answer"));

                continue;
            }

            placed.AddRange(registry.Where(a => !a.Facilitator && !PersonSeat.Is(a.Name)).Select(a => new Placed(project, a)));
        }

        // The identity and the machine are the agent (SPEC.md §4.1.1); a row with none is known only by its name.
        var agents = placed
            .GroupBy(p => p.Row.Identity.Known ? $"{p.Row.Identity}\n{p.Row.Name.Machine}" : p.Row.Name.Value, StringComparer.Ordinal)
            .Select(g => new Agent([.. g]))
            .ToList();

        return (agents, unreachable);
    }

    // The project as it was read, so nothing looks it up again in the instant its file is being replaced.
    private sealed record Placed(ProjectSettings At, AgentRecord Row)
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
