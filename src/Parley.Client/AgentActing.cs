using Grpc.Core;
using Parley.Client.Views;
using Parley.Core;

namespace Parley.Client;

/// <summary>Every agent of every project, as one look read them.</summary>
/// <param name="Agents">The agents.</param>
/// <param name="Unread">The projects that could not be read, with why; one that could not be listed is <see cref="AgentProjects.Unlisted"/>.</param>
public sealed record AgentsRead(IReadOnlyList<AgentEverywhere> Agents, IReadOnlyList<(string Project, string Problem)> Unread);

/// <summary>What an act did to one agent in one project.</summary>
/// <param name="Project">The project.</param>
/// <param name="Problem">Why it could not be done there, or null when it was.</param>
/// <param name="Changed">Whether it changed anything there.</param>
/// <param name="Start">What a start or a restart came to, in the one project that was asked for it.</param>
public sealed record ActedIn(string Project, string? Problem, bool Changed = false, StartAnswer? Start = null);

/// <summary>What an act did to one agent.</summary>
/// <param name="On">The agent, and what it was doing when the act arrived.</param>
/// <param name="In">What was done in each project that was asked.</param>
public sealed record ActedOn(ActOn On, IReadOnlyList<ActedIn> In);

/// <summary>What one act did to the agents a person chose.</summary>
/// <param name="Act">The act.</param>
/// <param name="Now">Whether those at work were cut off.</param>
/// <param name="Done">The agents it reached.</param>
/// <param name="Left">The agents it left alone, with why.</param>
/// <param name="Unread">The projects that could not be asked, with why.</param>
/// <param name="Missing">The names nothing that was read lists.</param>
public sealed record ActOutcome(
    AgentAct Act,
    bool Now,
    IReadOnlyList<ActedOn> Done,
    IReadOnlyList<LeftAlone> Left,
    IReadOnlyList<(string Project, string Problem)> Unread,
    IReadOnlyList<string> Missing)
{
    /// <summary>The most reasons said one by one: a person can tick two hundred agents.</summary>
    private const int MostReasons = 8;

    /// <summary>Gets whether it was done for every agent chosen, in every project.</summary>
    public bool Complete => Done.Count > 0 && Left.Count == 0 && Unread.Count == 0 && Missing.Count == 0 && Done.All(Whole);

    /// <summary>Gets whether anything was done.</summary>
    public bool Any => Done.Any(Took);

    /// <summary>Says what was done and what was not, by name (feature 079, US1.6).</summary>
    /// <returns>The sentences, the same on every surface.</returns>
    public string Says()
    {
        var said = new List<string>();

        void Say(IEnumerable<ActedOn> which, Func<string, bool, string> sentence)
        {
            var agents = which.Select(done => done.On.Agent).ToList();

            if (agents.Count > 0)
            {
                said.Add(sentence(AgentActs.Names(agents), agents.Count == 1));
            }
        }

        var took = Done.Where(Took).ToList();
        var working = took.Where(done => done.On.Mark == ActMark.Working).ToList();
        var editor = took.Where(done => done.On.Mark == ActMark.Editor).ToList();
        var idle = took.Where(done => done.On.Mark == ActMark.Idle).ToList();

        switch (Act)
        {
            case AgentAct.Start:
                Say(idle.Where(done => Answer(done) is { Asked: true, Memory: null }), (names, _) => $"Started {names}.");
                Say(idle.Where(done => Answer(done) is { Memory: not null }), (names, one) => $"{names} {(one ? "waits its turn" : "wait their turn")}, because memory is low.");
                Say(editor, (names, one) => $"{names} {(one ? "is" : "are")} no longer stopped, and {(one ? "is" : "are")} open in an editor.");
                break;

            case AgentAct.Stop:
                Say(idle, (names, _) => $"Stopped {names}.");
                Say(working, (names, one) => Now
                    ? $"{names} {(one ? "ends" : "end")} in about 10 seconds."
                    : $"{names} {(one ? "stops when its turn ends" : "stop when their turns end")}.");
                Say(editor, (names, one) => $"{names} {(one ? "is" : "are")} open in an editor. Nothing starts {(one ? "it" : "them")} once you close {(one ? "it" : "them")}.");
                break;

            default:
                Say(idle, (names, _) => $"Restarted {names}.");
                Say(working, (names, one) => Now
                    ? $"{names} {(one ? "restarts" : "restart")} in about 10 seconds."
                    : $"{names} {(one ? "restarts when its turn ends" : "restart when their turns end")}.");
                break;
        }

        // By agent, since each may be for a reason of its own, and a line for each only while they are few.
        var not = new List<string>();

        foreach (var done in Done)
        {
            var name = done.On.Agent.Name.Role;

            if (Act != AgentAct.Stop && !Took(done) && done.In.All(at => at.Problem is null) && Answer(done) is { } answer)
            {
                not.Add(answer.Setup is { } setup
                    ? $"{name} was not {Past}: {SetupHolds.Reason(setup.Kind)}."
                    : Act == AgentAct.Start
                        ? $"{name} was not started: no node on its computer could be asked."
                        : $"{name} was not restarted: it is not running. Press Start for it.");
            }

            foreach (var at in done.In.Where(at => at.Problem is not null))
            {
                not.Add($"{name} was not {Past} in {at.Project}: {HistoryText.Neutralised(at.Problem!)}");
            }
        }

        not.AddRange(Left.Select(one => one.Why));
        not.AddRange(Missing.Select(name => $"{HistoryText.Neutralised(name)} is in no project that could be read."));
        said.AddRange(not.Take(MostReasons));

        if (not.Count > MostReasons)
        {
            said.Add($"And {(not.Count - MostReasons).ToString(System.Globalization.CultureInfo.InvariantCulture)} more were left as they were.");
        }

        if (Unread.Count > 0)
        {
            var projects = AgentProjects.Named([.. Unread.Select(one => one.Project)]);

            said.Add($"{char.ToUpperInvariant(projects[0])}{projects[1..]} could not be asked."
                + (Act == AgentAct.Start ? " An agent that is stopped there stays stopped until you press Start again." : string.Empty));
        }

        return said.Count == 0 ? $"Nothing was {Past}." : string.Join(' ', said);
    }

    private string Past => Act switch
    {
        AgentAct.Start => "started",
        AgentAct.Stop => "stopped",
        _ => "restarted",
    };

    private static StartAnswer? Answer(ActedOn done) => done.In.Select(at => at.Start).FirstOrDefault(start => start is not null);

    // A start and a restart took when the one project asked for it says so; a stop took where any project recorded it, since one is
    // enough for the agent's node. For the same reason a start did not take while a project it is stopped in did not let go.
    private bool Took(ActedOn done) => Act switch
    {
        AgentAct.Stop => done.In.Any(at => at.Problem is null),
        AgentAct.Start => Answer(done) is { } answer && (answer.Asked || answer.Memory is not null) && done.In.All(at => at.Problem is null),
        _ => Answer(done) is { Asked: true },
    };

    private bool Whole(ActedOn done) => Took(done) && done.In.All(at => at.Problem is null);
}

/// <summary>What <em>Let them carry on</em> did.</summary>
/// <param name="CarriedOn">The agents whose stop was taken back while they worked.</param>
/// <param name="Ended">The agents that had stopped already, so stay stopped.</param>
/// <param name="Problems">What could not be done, a sentence each.</param>
public sealed record CarryOnOutcome(IReadOnlyList<AgentEverywhere> CarriedOn, IReadOnlyList<AgentEverywhere> Ended, IReadOnlyList<string> Problems)
{
    /// <summary>Says what was done.</summary>
    /// <returns>The sentences.</returns>
    public string Says()
    {
        List<string> said = [];

        if (CarriedOn.Count > 0)
        {
            said.Add($"{AgentActs.Names(CarriedOn)} {(CarriedOn.Count == 1 ? "carries" : "carry")} on.");
        }

        if (Ended.Count > 0)
        {
            said.Add($"{AgentActs.Names(Ended)} had stopped already. Press Start for {(Ended.Count == 1 ? "it" : "them")}.");
        }

        said.AddRange(Problems);

        return said.Count == 0 ? "Nobody was still working." : string.Join(' ', said);
    }
}

/// <summary>Starts, stops and restarts the agents a person chose, each in every project that serves it (SPEC.md §14).</summary>
/// <remarks>
/// <para>
/// <b>The surface loops, not the broker</b>: a broker knows one project, and the one process of an agent serves them all (SPEC.md §11.6).
/// A stop is recorded in each project, so that each says it; a start ends it in each, and starts the agent once.
/// </para>
/// <para>
/// <b>Decided again here, from what is read now</b> (FR-001): what a page or a pane shows can be seconds old. The agents are asked at once,
/// not one after another (D8), so ten idle ones take about as long as one.
/// </para>
/// </remarks>
public static class AgentActing
{
    /// <summary>How long a project is waited for before it is said not to have answered.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(6);

    /// <summary>Reads every agent of every project.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="shownIn">The project whose names for the agents are used, or null.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The agents, and the projects that could not be read.</returns>
    public static async Task<AgentsRead> ReadAsync(BrokerDirectory directory, string? shownIn = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(directory);

        var look = directory.Read();
        var reads = await Task.WhenAll(look.Projects.Select(async project =>
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(Patience);

            try
            {
                var read = await BrokerDirectory.ReadAsync(async () =>
                    await new BrokerClient(directory.ClientFor(project)).RegistryAsync(limit.Token).ConfigureAwait(false)).ConfigureAwait(false);

                return (Project: project.Name.Value, read.Value, read.Problem);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return (Project: project.Name.Value, Value: (IReadOnlyList<AgentRecord>?)null, Problem: "Its broker did not answer in time.");
            }
        })).ConfigureAwait(false);

        List<(string, string)> unread = [.. reads.Where(read => read.Value is null).Select(read => (read.Project, read.Problem ?? "Its broker did not answer."))];

        if (look.Problem is { Length: > 0 } unlisted)
        {
            unread.Insert(0, (AgentProjects.Unlisted, unlisted));
        }

        return new AgentsRead(
            AgentEverywhere.Of(reads.Where(read => read.Value is not null).SelectMany(read => read.Value!.Select(row => new AgentIn(read.Project, row))), shownIn),
            unread);
    }

    /// <summary>Finds the agents a person named.</summary>
    /// <param name="read">What was read.</param>
    /// <param name="names">The whole names, as the surface shows them.</param>
    /// <param name="project">The project they were chosen in, or null when it was all of them.</param>
    /// <returns>The agents, and the names nothing lists.</returns>
    public static (IReadOnlyList<AgentEverywhere> Agents, IReadOnlyList<string> Missing) Named(
        AgentsRead read, IEnumerable<string> names, string? project = null)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(names);

        var found = new List<AgentEverywhere>();
        var missing = new List<string>();

        foreach (var name in names.Distinct(StringComparer.Ordinal))
        {
            // Two repositories may share a name in two projects: chosen outside any project, the one line drawn for both means both.
            var here = read.Agents
                .Where(agent => agent.In.Any(at => string.Equals(at.Agent.Name.Value, name, StringComparison.Ordinal)
                        && (project is null || string.Equals(at.Project, project, StringComparison.Ordinal)))
                    || (agent.In.Count == 0 && string.Equals(agent.Name.Value, name, StringComparison.Ordinal)))
                .ToList();

            if (here.Count == 0)
            {
                missing.Add(name);
            }

            found.AddRange(here.Where(agent => !found.Contains(agent)));
        }

        return (found, missing);
    }

    /// <summary>Does one act to the agents a person chose.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="act">The act.</param>
    /// <param name="names">The agents' whole names.</param>
    /// <param name="because">Why, for whoever reads the nodes' logs.</param>
    /// <param name="project">The project they were chosen in, or null when it was all of them.</param>
    /// <param name="now">Whether to cut off those at work.</param>
    /// <param name="cutOff">Whether this is about agents whose stop waits for their turn already, which are then reached too. Apart from
    /// <paramref name="now"/>, because a question that said one of them is left alone must leave it alone.</param>
    /// <param name="cancellationToken">Cancels the calls.</param>
    /// <returns>What was done.</returns>
    public static async Task<ActOutcome> DoAsync(
        BrokerDirectory directory,
        AgentAct act,
        IEnumerable<string> names,
        string because,
        string? project = null,
        bool now = false,
        bool cutOff = false,
        CancellationToken cancellationToken = default)
    {
        var read = await ReadAsync(directory, project, cancellationToken).ConfigureAwait(false);
        var (agents, missing) = Named(read, names, project);
        var outcome = await DoAsync(directory, act, agents, because, project, now, cutOff, cancellationToken: cancellationToken).ConfigureAwait(false);

        return outcome with { Unread = read.Unread, Missing = missing };
    }

    /// <summary>Does one act to agents that have just been read.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="act">The act.</param>
    /// <param name="agents">The agents, as every project has them.</param>
    /// <param name="because">Why, for whoever reads the nodes' logs.</param>
    /// <param name="project">The project they were chosen in, or null when it was all of them.</param>
    /// <param name="now">Whether to cut off those at work.</param>
    /// <param name="cutOff">Whether agents whose stop waits for their turn are reached too.</param>
    /// <param name="readFrom">The run of each project's broker that was read, so that a start never reaches a later one, where an agent that
    /// outlived the last has not attached yet; null to ask whichever answers.</param>
    /// <param name="cancellationToken">Cancels the calls.</param>
    /// <returns>What was done.</returns>
    public static async Task<ActOutcome> DoAsync(
        BrokerDirectory directory,
        AgentAct act,
        IReadOnlyList<AgentEverywhere> agents,
        string because,
        string? project = null,
        bool now = false,
        bool cutOff = false,
        IReadOnlyDictionary<string, string>? readFrom = null,
        CancellationToken cancellationToken = default)
    {
        var plan = AgentActs.Plan(act, agents, DateTimeOffset.UtcNow, project, cutOff);
        var done = await Task.WhenAll(plan.Who.Select(async on => new ActedOn(on, act switch
        {
            AgentAct.Stop => await StopAsync(directory, on.Agent, because, now, cancellationToken).ConfigureAwait(false),
            AgentAct.Start => await StartAsync(directory, on.Agent, because, project, readFrom, cancellationToken).ConfigureAwait(false),
            _ => await RestartAsync(directory, on.Agent, because, now, cancellationToken).ConfigureAwait(false),
        }))).ConfigureAwait(false);

        return new ActOutcome(act, now, done, plan.Left, [], []);
    }

    /// <summary>Takes a stop back for the agents that still work, and for no other.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="names">The agents' whole names, or null for every agent that is stopping.</param>
    /// <param name="project">The project they were chosen in, or null when it was all of them.</param>
    /// <param name="cancellationToken">Cancels the calls.</param>
    /// <returns>What was done.</returns>
    public static async Task<CarryOnOutcome> CarryOnAsync(
        BrokerDirectory directory, IReadOnlyList<string>? names = null, string? project = null, CancellationToken cancellationToken = default)
    {
        var read = await ReadAsync(directory, project, cancellationToken).ConfigureAwait(false);
        var agents = names is null ? read.Agents : Named(read, names, project).Agents;
        var problems = new List<string>();
        var tried = await Task.WhenAll(agents.Where(agent => agent.Stopping).Select(async agent =>
        {
            // The last word is the one that lets go: until then one of the others still says stopped to its node (SPEC.md §11.1).
            var stopped = agent.In.Where(at => at.Agent.Stopped)
                .OrderBy(at => at.Agent.Turns?.RunningSince is null ? 0 : 1).ToList();
            var last = stopped[^1];
            var others = await Task.WhenAll(stopped.SkipLast(1).Select(at =>
                AskAsync(directory, at, async (broker, named) => await broker.EndStopAsync(named, cancellationToken).ConfigureAwait(false))))
                .ConfigureAwait(false);
            var on = await AskAsync(directory, last, async (broker, named) => await broker.CarryOnAsync(named, cancellationToken).ConfigureAwait(false))
                .ConfigureAwait(false);

            return (Agent: agent, On: on, Problems: others.Append(on).Where(one => one.Problem is not null)
                .Select(one => $"{agent.Name.Role} is still stopped in {one.Project}: {HistoryText.Neutralised(one.Problem!)}").ToList());
        })).ConfigureAwait(false);

        problems.AddRange(tried.SelectMany(one => one.Problems));

        if (read.Unread.Count > 0)
        {
            problems.Add($"{string.Join(", ", read.Unread.Select(one => one.Project))} could not be asked.");
        }

        return new CarryOnOutcome(
            [.. tried.Where(one => one.Problems.Count == 0 && one.On.Changed).Select(one => one.Agent)],
            [.. tried.Where(one => one.On is { Problem: null, Changed: false }).Select(one => one.Agent)
                .Concat(names is null ? [] : agents.Where(agent => agent.AtRest))],
            problems);
    }

    private static async Task<IReadOnlyList<ActedIn>> StopAsync(
        BrokerDirectory directory, AgentEverywhere agent, string because, bool now, CancellationToken token) =>
        await Task.WhenAll(agent.In.Select(at => AskAsync(directory, at, async (broker, named) =>
            (await broker.StopAsync(named, because, now, token).ConfigureAwait(false)).Acted))).ConfigureAwait(false);

    private static async Task<IReadOnlyList<ActedIn>> StartAsync(
        BrokerDirectory directory, AgentEverywhere agent, string because, string? project, IReadOnlyDictionary<string, string>? readFrom, CancellationToken token)
    {
        // Once, and in one project: each asked to start it would buy a turn. Where most waits for it, so that turn finds it.
        var target = agent.In
            .OrderBy(at => at.Agent.NotStartedHere)
            .ThenBy(at => at.Agent.Presence == AgentPresence.Stranded)
            .ThenByDescending(at => at.Agent.MessagesWaiting)
            .ThenBy(at => string.Equals(at.Project, project, StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(at => at.Project, StringComparer.Ordinal)
            .First();

        // Every other project lets go first: while one says stopped, its node starts the agent for none (SPEC.md §11.1).
        var ended = await Task.WhenAll(agent.In
            .Where(at => !ReferenceEquals(at, target) && at.Agent.HeldFor is HoldReason.Person or HoldReason.Restart)
            .Select(at => AskAsync(directory, at, async (broker, named) => await broker.EndStopAsync(named, token).ConfigureAwait(false))))
            .ConfigureAwait(false);

        return [.. ended, await StartInAsync(directory, target, (broker, named) =>
            broker.StartAsync(named, because, readFrom?.GetValueOrDefault(target.Project) ?? string.Empty, token)).ConfigureAwait(false)];
    }

    private static async Task<IReadOnlyList<ActedIn>> RestartAsync(
        BrokerDirectory directory, AgentEverywhere agent, string because, bool now, CancellationToken token)
    {
        // One process, so one project asks: the one whose turn runs, else one it is attached to.
        var at = agent.In
            .OrderBy(at => at.Agent.Turns?.RunningSince is null)
            .ThenBy(at => at.Agent.Presence != AgentPresence.Running)
            .ThenBy(at => at.Project, StringComparer.Ordinal)
            .First();

        return [await StartInAsync(directory, at, (broker, named) => broker.RestartAsync(named, because, now, token)).ConfigureAwait(false)];
    }

    private static async Task<ActedIn> StartInAsync(BrokerDirectory directory, AgentIn at, Func<BrokerClient, AgentName, Task<StartAnswer>> ask)
    {
        StartAnswer? answer = null;
        var done = await AskAsync(directory, at, async (broker, named) =>
        {
            answer = await ask(broker, named).ConfigureAwait(false);

            return answer.Asked || answer.NoLongerStopped;
        }).ConfigureAwait(false);

        return done with { Start = done.Problem is null ? answer : null };
    }

    private static async Task<ActedIn> AskAsync(BrokerDirectory directory, AgentIn at, Func<BrokerClient, AgentName, Task<bool>> ask)
    {
        // Read again since it was listed, and a directory that follows the disk may not find it in the instant its file is replaced.
        if (directory.Find(at.Project) is not { } settings)
        {
            return new ActedIn(at.Project, "its project could not be read just now.");
        }

        var answer = await BrokerDirectory.ReadAsync(async () =>
        {
            try
            {
                // Under this project's own name for it: a broker knows the agent by nothing else.
                return new ActedIn(at.Project, null, await ask(new BrokerClient(directory.ClientFor(settings)), at.Agent.Name).ConfigureAwait(false));
            }
            catch (RpcException refused) when (refused.StatusCode is StatusCode.FailedPrecondition or StatusCode.NotFound)
            {
                // The broker's own sentence, which is written for the person.
                return new ActedIn(at.Project, refused.Status.Detail);
            }
        }).ConfigureAwait(false);

        return answer.Value ?? new ActedIn(at.Project, answer.Problem ?? "its broker did not answer.");
    }
}
