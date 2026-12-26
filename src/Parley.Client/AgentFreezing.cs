using Parley.Client.Views;
using Parley.Core;

namespace Parley.Client;

/// <summary>What freezing or unfreezing an agent did in one project.</summary>
/// <param name="Project">The project.</param>
/// <param name="Changed">Whether its state there changed: it was not frozen before (a freeze), or it was frozen (an unfreeze).</param>
/// <param name="Process">What became of its process, for a freeze; null for an unfreeze or when the project could not be reached.</param>
/// <param name="Problem">Why it could not be done there, or null when it could.</param>
/// <param name="Named">
/// The agent's name in this project, or null when the project could not be read. It differs from the name the person acted on
/// when the repository carries another name here (SPEC.md §4.1.1).
/// </param>
public sealed record FrozenIn(string Project, bool Changed, StopProcess? Process, string? Problem, AgentName? Named = null);

/// <summary>A project that serves an agent, and the agent's name there.</summary>
/// <param name="Project">The project.</param>
/// <param name="Agent">The agent's name in that project, which need not be the name it has where the person acted (SPEC.md §4.1.1).</param>
public sealed record ServedIn(string Project, AgentName Agent)
{
    /// <summary>Gets whether a person's move of its repository stands there (SPEC.md §14).</summary>
    public bool Moving { get; init; }

    /// <summary>Gets whether the person has frozen it there, apart from a move that did.</summary>
    public bool Frozen { get; init; }

    /// <summary>Gets whether its machine does not start it there (<see cref="AgentRecord.NotStartedHere"/>), so a move has nothing to stop there.</summary>
    public bool NotStartedHere { get; init; }
}

/// <summary>What freezing or unfreezing one agent did across every project that serves it.</summary>
/// <param name="Agent">The agent, by its name in the project the person acted in.</param>
/// <param name="Projects">One entry per project.</param>
public sealed record FreezeOutcome(AgentName Agent, IReadOnlyList<FrozenIn> Projects)
{
    /// <summary>Whether it worked in every project that serves the agent.</summary>
    public bool Complete => Projects.Count > 0 && Projects.All(p => p.Problem is null);

    /// <summary>Whether anything changed anywhere.</summary>
    public bool AnyChanged => Projects.Any(p => p.Changed);
}

/// <summary>What freezing or unfreezing every agent of a project did.</summary>
/// <param name="Agents">One outcome per agent that was acted on.</param>
/// <param name="Problem">Why the project's agents could not be read, so nothing was done, or null when they were read.</param>
/// <remarks>
/// The problem is kept apart from an empty list because they mean opposite things to a person about to restart the machine:
/// "nobody needed freezing" and "nobody was frozen".
/// </remarks>
public sealed record FreezeAllOutcome(IReadOnlyList<FreezeOutcome> Agents, string? Problem)
{
    /// <summary>Gets the agents left as they are in the project, because a move of their repository keeps them stopped (SPEC.md §14). A freeze
    /// has one in <see cref="Agents"/> too when there is a project that its move has not reached.</summary>
    public IReadOnlyList<AgentName> Moving { get; init; } = [];

    /// <summary>How many agents it worked for in every project that serves them.</summary>
    public int Done => Agents.Count(agent => agent.Complete);
}

/// <summary>
/// Freezes and unfreezes an agent in every project that serves it, so one act freezes the agent whichever project's work would wake it
/// (SPEC.md §14).
/// </summary>
/// <remarks>
/// <para>
/// <b>The surface loops, not the broker.</b> A broker freezes one project and a store has one broker, so what is the same agent in
/// several projects is frozen by asking each project's broker. The one process serves them all (SPEC.md §11.6): freezing it in one
/// project only would end the process and let the next project's work start it again.
/// </para>
/// <para>
/// <b>The same agent is the same identity, never the same name.</b> A repository's identifier is the agent and its name is only
/// what a project shows (SPEC.md §4.1.1), so one checkout may be <c>inv@pc</c> in one project and <c>stock@pc</c> in another,
/// and two unrelated repositories may share a name in two projects. Each project's row is found by the identity and the machine
/// of the row where the person acted, and acted on under that project's own name (review, lens 2 run A on 5de89187: matching by
/// name froze an unrelated agent, missed a renamed one, and let an agent that took another's name shed its freeze).
/// </para>
/// <para>
/// A project that cannot be reached is reported, never skipped: the agent is not frozen there, and the person is told so that they
/// can freeze it when it is back.
/// </para>
/// <para>
/// Shared by the web console, the terminal and the command line, so none calls the broker's operation itself.
/// </para>
/// </remarks>
public static class AgentFreezing
{
    private enum Act
    {
        Stop,
        Start,
        Hold,
    }

    /// <summary>What a project this machine could not list is called where the ones not read are named: nothing read says its name.</summary>
    /// <remarks>It may serve the agent, and its broker goes on working while its file cannot be read.</remarks>
    public const string Unlisted = "A project";

    /// <summary>Projects not read, named in the middle of a sentence.</summary>
    /// <param name="unread">The projects, with <see cref="Unlisted"/> for any that could not be listed.</param>
    /// <returns>For example <c>a project and warehouse</c>.</returns>
    public static string Named(IReadOnlyList<string> unread)
    {
        ArgumentNullException.ThrowIfNull(unread);

        return RunnerHolds.Names([.. unread.Select(name => name == Unlisted ? "a project" : name)]);
    }

    /// <summary>The projects that serve the agent the person acts on in one project, and its name in each.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="project">The project the person acts in, whose registry says which agent this is.</param>
    /// <param name="agent">The agent, by its name in that project.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>
    /// The projects and the agent's name in each, and those that could not be read, with why. When the acting project cannot be
    /// read nothing else is asked: without its row there is no telling which agent elsewhere is this one.
    /// </returns>
    public static async Task<(IReadOnlyList<ServedIn> Serving, IReadOnlyList<(string Project, string Problem)> Unreachable)> ServedByAsync(
        BrokerDirectory directory, string project, AgentName agent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(directory);

        var acting = directory.Find(project);

        if (acting is null)
        {
            return ([], [(project, $"This machine has no project named '{project}'.")]);
        }

        var read = await RegistryAsync(directory, acting, cancellationToken).ConfigureAwait(false);

        if (read.Value is not { } registry)
        {
            return ([], [(acting.Name.Value, read.Problem ?? "it did not answer")]);
        }

        // Its row whatever its standing here, so an agent retired in this project is still found where it is active.
        return registry.FirstOrDefault(a => a.Name == agent) is { } row
            ? await ServedByAsync(directory, acting, registry, row, cancellationToken).ConfigureAwait(false)
            : ([], []);
    }

    private static async Task<(IReadOnlyList<ServedIn> Serving, IReadOnlyList<(string Project, string Problem)> Unreachable)> ServedByAsync(
        BrokerDirectory directory,
        ProjectSettings acting,
        IReadOnlyList<AgentRecord> actingRegistry,
        AgentRecord row,
        CancellationToken cancellationToken)
    {
        var serving = new List<ServedIn>();
        var unreachable = new List<(string, string)>();

        // The list and its problem from one look: a project left out of it may serve the agent, and its broker still runs.
        var (projects, unlisted) = directory.Read();

        if (unlisted is { Length: > 0 })
        {
            unreachable.Add((Unlisted, unlisted));
        }

        foreach (var project in projects)
        {
            IReadOnlyList<AgentRecord>? registry = string.Equals(project.Name.Value, acting.Name.Value, StringComparison.Ordinal)
                ? actingRegistry
                : null;
            string? problem = null;

            if (registry is null)
            {
                var read = await RegistryAsync(directory, project, cancellationToken).ConfigureAwait(false);

                registry = read.Value;
                problem = read.Problem;
            }

            if (registry is null)
            {
                unreachable.Add((project.Name.Value, problem ?? "it did not answer"));
            }
            else if (registry.FirstOrDefault(a => a.Status == AgentStatus.Active && IsTheSameAgent(row, a)) is { } match)
            {
                serving.Add(new ServedIn(project.Name.Value, match.Name)
                {
                    Moving = match.Move is not null,
                    Frozen = match.Move?.StaysStopped ?? match.Held,
                    NotStartedHere = match.NotStartedHere,
                });
            }
        }

        return (serving, unreachable);
    }

    /// <summary>Whether a row in some project is the agent the person acted on.</summary>
    /// <param name="acted">The agent's row in the project the person acted in.</param>
    /// <param name="candidate">A row in some project.</param>
    /// <returns>Whether they are one agent.</returns>
    /// <remarks>
    /// The identity and the machine, because the same identifier on another machine is another agent (SPEC.md §4.1.1). A row
    /// with no identity was registered by an adapter that presented none, which registers by name alone; for that row the name
    /// is all there is to match on, so it is matched by name, knowing that a name may be another repository's elsewhere.
    /// </remarks>
    private static bool IsTheSameAgent(AgentRecord acted, AgentRecord candidate) =>
        acted.Identity.Known
            ? candidate.Identity == acted.Identity
              && string.Equals(candidate.Name.Machine, acted.Name.Machine, StringComparison.Ordinal)
            : candidate.Name == acted.Name;

    private static Task<ProjectRead<IReadOnlyList<AgentRecord>>> RegistryAsync(
        BrokerDirectory directory, ProjectSettings project, CancellationToken cancellationToken) =>
        BrokerDirectory.ReadAsync(async () =>
            await new BrokerClient(directory.ClientFor(project)).RegistryAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>Says which projects a freeze or an unfreeze of an agent reaches, for the person to read before agreeing (SPEC.md §14).</summary>
    /// <param name="agent">The agent, by its name where the person acts.</param>
    /// <param name="serving">The projects that serve it, and its name in each.</param>
    /// <param name="unreachable">The projects that could not be asked.</param>
    /// <returns>The sentences, the same on every surface.</returns>
    public static string Reach(
        AgentName agent, IReadOnlyList<ServedIn> serving, IReadOnlyList<(string Project, string Problem)> unreachable)
    {
        ArgumentNullException.ThrowIfNull(serving);
        ArgumentNullException.ThrowIfNull(unreachable);

        return serving.Count == 0
            ? $"No project that can be reached lists '{agent.Value}'."
            : $"This reaches {string.Join(", ", serving.Select(s => s.Project + As(agent, s.Agent)))}."
              + (unreachable.Count > 0
                  ? $" It cannot be reached in {Named([.. unreachable.Select(u => u.Project)])}, so it is not done there."
                  : string.Empty);
    }

    /// <summary>Freezes an agent in every project that serves it.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="project">The project the person acts in.</param>
    /// <param name="agent">The agent, by its name in that project.</param>
    /// <param name="cancellationToken">Cancels the acts.</param>
    /// <returns>What happened in each project.</returns>
    public static Task<FreezeOutcome> FreezeAsync(
        BrokerDirectory directory, string project, AgentName agent, CancellationToken cancellationToken = default) =>
        ActAsync(directory, project, agent, Act.Stop, cancellationToken);

    /// <summary>Unfreezes an agent in every project where it is frozen.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="project">The project the person acts in.</param>
    /// <param name="agent">The agent, by its name in that project.</param>
    /// <param name="cancellationToken">Cancels the acts.</param>
    /// <returns>What happened in each project.</returns>
    public static Task<FreezeOutcome> UnfreezeAsync(
        BrokerDirectory directory, string project, AgentName agent, CancellationToken cancellationToken = default) =>
        ActAsync(directory, project, agent, Act.Start, cancellationToken);

    /// <summary>Takes back what the safe restart held (<see cref="AllAsync"/>): in the projects where it did, and in no other.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="made">What the freeze did.</param>
    /// <param name="only">The only projects to ask, or null for every one it was made in.</param>
    /// <param name="silent">Projects known not to answer, which are reported and not asked, or null.</param>
    /// <param name="cancellationToken">Cancels the acts.</param>
    /// <returns>Where it still stands, or may; null when there was nothing of it to take back.</returns>
    /// <remarks>
    /// <b>Not <see cref="UnfreezeAsync"/>, which is a person's wish that the agent runs</b> and so reaches every project. This puts
    /// back what was there: a freeze the person had made in one of the agent's projects is not this one's to lift, and one project
    /// that has gone silent does not keep the rest from being asked. Where the answer to the freeze was lost it may have been made,
    /// or the person's may have stood there before, so that project is reported and not asked.
    /// </remarks>
    public static async Task<IReadOnlyList<FrozenIn>?> UndoAsync(
        BrokerDirectory directory, FreezeOutcome made, IReadOnlyList<string>? only = null, IReadOnlyList<string>? silent = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(made);

        var mine = made.Projects
            .Where(p => p.Changed || (p.Problem is not null && p.Named is not null))
            .Where(p => only is null || only.Contains(p.Project, StringComparer.Ordinal))
            .ToList();
        var left = new List<FrozenIn>();

        foreach (var each in mine)
        {
            if (!each.Changed
                || silent?.Contains(each.Project, StringComparer.Ordinal) == true
                || directory.Find(each.Project) is not { } settings
                || !await LiftedAsync(directory, settings, each.Named ?? made.Agent, cancellationToken).ConfigureAwait(false))
            {
                left.Add(each);
            }
        }

        return mine.Count == 0 ? null : left;
    }

    private static async Task<bool> LiftedAsync(
        BrokerDirectory directory, ProjectSettings project, AgentName agent, CancellationToken cancellationToken)
    {
        // Being moved since, which took the hold over (SPEC.md §14): the agent is still held.
        if ((await RegistryAsync(directory, project, cancellationToken).ConfigureAwait(false)).Value?.Any(a => a.Name == agent && a.Move is not null) == true)
        {
            return false;
        }

        var lifted = await BrokerDirectory.ReadAsync(async () =>
            await new BrokerClient(directory.ClientFor(project)).ReleaseAsync(agent, cancellationToken).ConfigureAwait(false))
            .ConfigureAwait(false);

        if (!lifted.Reachable || lifted.Value)
        {
            return lifted.Reachable;
        }

        // Nothing to lift: somebody lifted it already, or the agent was renamed since and is frozen under its new name.
        return (await RegistryAsync(directory, project, cancellationToken).ConfigureAwait(false)).Value is { } registry
            && registry.Any(a => a.Name == agent && !a.Held);
    }

    /// <summary>Freezes one agent for a person who is freezing every agent, in each project that serves it and that no move stands in.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="project">A project that lists it.</param>
    /// <param name="agent">The agent, by its name in that project.</param>
    /// <param name="cancellationToken">Cancels the acts.</param>
    /// <returns>What happened in each of those projects; none where a move stands in all of them.</returns>
    /// <remarks>A move that has not reached a project leaves its work able to start the agent, and a person who freezes everything may be
    /// about to stop the broker.</remarks>
    public static async Task<FreezeOutcome> FreezeAmongAllAsync(
        BrokerDirectory directory, string project, AgentName agent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(directory);

        var served = await ServedByAsync(directory, project, agent, cancellationToken).ConfigureAwait(false);

        return await ActAsync(directory, agent, (NotMoving(served.Serving), served.Unreachable), Act.Stop, cancellationToken)
            .ConfigureAwait(false);
    }

    // What a move has stopped stays as it is: a freeze there would go with the move.
    private static IReadOnlyList<ServedIn> NotMoving(IReadOnlyList<ServedIn> serving) => [.. serving.Where(at => !at.Moving)];

    private static async Task<FreezeOutcome> ActAsync(
        BrokerDirectory directory, string project, AgentName agent, Act act, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(directory);

        var served = await ServedByAsync(directory, project, agent, cancellationToken).ConfigureAwait(false);

        // A move keeps it stopped until it ends.
        return served.Serving.Any(at => at.Moving)
            ? new FreezeOutcome(agent, [.. served.Serving.Select(at => new FrozenIn(at.Project, false, null, Moves.Held, at.Agent))])
            : await ActAsync(directory, agent, served, act, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<FreezeOutcome> ActAsync(
        BrokerDirectory directory,
        AgentName agent,
        (IReadOnlyList<ServedIn> Serving, IReadOnlyList<(string Project, string Problem)> Unreachable) served,
        Act act,
        CancellationToken cancellationToken)
    {
        var results = new List<FrozenIn>();

        foreach (var (project, problem) in served.Unreachable)
        {
            results.Add(new FrozenIn(project, false, null, problem));
        }

        // A start reaches one project, the last, once every other has let go: one of them that still says stopped keeps its node from
        // starting the agent for any (SPEC.md §11.1), and each one asked to start it would buy a turn.
        var held = served.Serving.Where(at => at.Frozen).ToList();
        var starts = act is Act.Start ? held.LastOrDefault(static at => !at.NotStartedHere) ?? held.LastOrDefault() : null;

        foreach (var at in served.Serving.OrderBy(at => ReferenceEquals(at, starts)))
        {
            var (name, named) = at;

            if (act is Act.Start && !at.Frozen)
            {
                results.Add(new FrozenIn(name, false, null, null, named));

                continue;
            }

            // Read again since it was listed, and a directory that follows the disk may not find it in the instant its file is replaced.
            if (directory.Find(name) is not { } settings)
            {
                results.Add(new FrozenIn(name, false, null, "Its project could not be read just now.", named));

                continue;
            }

            var broker = new BrokerClient(directory.ClientFor(settings));

            // Under this project's own name for it: a broker knows the agent by nothing else.
            var done = await BrokerDirectory.ReadAsync(async () => act switch
            {
                Act.Stop => await broker.StopAsync(named, "a person stopped it", now: false, cancellationToken).ConfigureAwait(false),
                Act.Hold => await broker.HoldAsync(named, cancellationToken).ConfigureAwait(false),
                _ => new StopResult(
                    ReferenceEquals(at, starts)
                        ? await broker.StartAsync(named, "a person started it", cancellationToken).ConfigureAwait(false) is { Asked: true } or { NoLongerStopped: true }
                        : await broker.EndStopAsync(named, cancellationToken).ConfigureAwait(false),
                    StopProcess.NotRunning),
            }).ConfigureAwait(false);

            results.Add(done.Value is { } result
                ? new FrozenIn(name, result.Changed, act is Act.Start ? null : result.Process, null, named)
                : new FrozenIn(name, false, null, done.Problem, named));
        }

        return new FreezeOutcome(agent, [.. results.OrderBy(r => r.Project, StringComparer.Ordinal)]);
    }

    /// <summary>Freezes every agent the project lists, in every project that serves each.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="project">The project whose agents they are.</param>
    /// <param name="freeze"><see langword="true"/> to freeze them, <see langword="false"/> to unfreeze them.</param>
    /// <param name="forRestart">Whether it is the safe restart that freezes them: a hold that the broker's next start ends, which is never the person's stop (SPEC.md §14).</param>
    /// <param name="cancellationToken">Cancels the acts.</param>
    /// <returns>One outcome per agent, and why the project could not be read when it could not.</returns>
    /// <remarks>
    /// The person's seat and the facilitator are left out: neither is started by a node, and storage refuses to freeze either.
    /// A retired agent is left out too, since nothing wakes it. Each agent is found elsewhere by its identity, as one is.
    /// </remarks>
    public static async Task<FreezeAllOutcome> AllAsync(
        BrokerDirectory directory, string project, bool freeze, bool forRestart = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(directory);

        var settings = directory.Find(project);

        if (settings is null)
        {
            return new FreezeAllOutcome([], $"This machine has no project named '{project}'.");
        }

        var read = await RegistryAsync(directory, settings, cancellationToken).ConfigureAwait(false);

        if (read.Value is not { } registry)
        {
            return new FreezeAllOutcome([], read.Problem ?? "This project's broker did not answer.");
        }

        var outcomes = new List<FreezeOutcome>();
        var moving = new List<AgentName>();

        foreach (var row in registry
            .Where(a => a.Status == AgentStatus.Active && !a.Facilitator && !PersonSeat.Is(a.Name))
            .Where(a => a.Move is not null || (freeze ? !a.Held : a.Held)))
        {
            var served = await ServedByAsync(directory, settings, registry, row, cancellationToken).ConfigureAwait(false);

            if (row.Move is not null || (!freeze && served.Serving.Any(at => at.Moving)))
            {
                moving.Add(row.Name);
            }

            // Never unfrozen by an act on everybody: that would end its move. It is still frozen in each project the move has not
            // reached, whichever the person acts in, since one who freezes everything may be about to stop the broker. One that can't
            // be read may be such a project, so it is named.
            if (moving.Contains(row.Name) && (!freeze || (NotMoving(served.Serving).Count == 0 && served.Unreachable.Count == 0)))
            {
                continue;
            }

            outcomes.Add(await ActAsync(directory, row.Name, (NotMoving(served.Serving), served.Unreachable), !freeze ? Act.Start : forRestart ? Act.Hold : Act.Stop, cancellationToken).ConfigureAwait(false));
        }

        return new FreezeAllOutcome(outcomes, null) { Moving = moving };
    }

    /// <summary>Names, for a freeze or unfreeze of every agent in one project, each left as it is because its repository is being moved.</summary>
    /// <param name="all">What the act did.</param>
    /// <returns>A sentence per agent, each starting with a space, or empty.</returns>
    public static string StillMoving(FreezeAllOutcome all)
    {
        ArgumentNullException.ThrowIfNull(all);

        return string.Concat(all.Moving.Select(agent => $" '{agent.Value}' was left as it is in this project. {Moves.Held}"));
    }

    /// <summary>Names, for a freeze or unfreeze of every agent in one project, each agent it also changed in another project.</summary>
    /// <param name="all">What the act did.</param>
    /// <param name="project">The project the person acted in.</param>
    /// <param name="freeze">Whether it froze rather than unfroze.</param>
    /// <returns>A sentence per agent, each starting with a space, or empty.</returns>
    /// <remarks>
    /// One process serves every project an agent is in, so the act reaches them all; said by name, so a person who unfreezes
    /// one project learns an agent frozen for another project's sake was released there too (review, lens 2 run B on 44c8e1e6),
    /// and by that project's name for it where it has another.
    /// </remarks>
    public static string Elsewhere(FreezeAllOutcome all, string project, bool freeze)
    {
        ArgumentNullException.ThrowIfNull(all);

        return string.Concat(all.Agents
            .Select(o => (o.Agent, Others: o.Projects
                .Where(p => p.Problem is null && p.Changed && !string.Equals(p.Project, project, StringComparison.Ordinal))
                .Select(p => $"'{p.Project}'{As(o.Agent, p.Named)}")
                .ToList()))
            .Where(o => o.Others.Count > 0)
            .Select(o => $" '{o.Agent.Value}' was {(freeze ? "frozen" : "unfrozen")} in {string.Join(", ", o.Others)} too."));
    }

    /// <summary>Says what freezing did, in a few sentences a person can act on.</summary>
    /// <param name="outcome">What happened.</param>
    /// <returns>The sentences.</returns>
    public static string Describe(FreezeOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        if (outcome.Projects.Count == 0)
        {
            return $"No project this machine can reach lists '{outcome.Agent.Value}', so there was nothing to do.";
        }

        var lines = outcome.Projects.Select(p => p.Problem is { } problem
            ? $"{p.Project}{As(outcome.Agent, p.Named)}: not done. {problem}"
            : $"{p.Project}{As(outcome.Agent, p.Named)}: {(p.Changed ? "changed" : "already so")}{ProcessWords(p.Process)}.");

        return string.Join(' ', lines);
    }

    // The agent's name in a project, said only where it differs from the name the person acted on.
    private static string As(AgentName acted, AgentName? named) =>
        named is { } there && there != acted ? $" (as '{there.Value}')" : string.Empty;

    private static string ProcessWords(StopProcess? process) => process switch
    {
        StopProcess.Stopping => "; its node was asked to stop it once its turn ends",
        StopProcess.OpenOutside => "; it is open outside Parley, so its process stays until somebody closes it, but nothing will start it again",
        StopProcess.LeftRunning => "; a node that is gone left its process running, so it runs until you end it with Kill, but nothing will start it again",
        StopProcess.NoNode => "; no node is joined to stop it, so the freeze stands when one returns",
        _ => string.Empty
    };
}
