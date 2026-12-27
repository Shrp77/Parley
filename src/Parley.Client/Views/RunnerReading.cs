using Parley.Core;

namespace Parley.Client.Views;

/// <summary>What one read of every project says of runners that cannot take turns.</summary>
/// <param name="Holds">The banners, one for each machine and reason, from the projects that were read.</param>
/// <param name="Working">Each agent that works again (<see cref="RunnerHolds.WorksAgain"/>), named by
/// <see cref="RunnerReading.Working"/>, and each whose setup is right, named by <see cref="RunnerReading.SetUp"/>.</param>
/// <param name="Complete">Whether every project was read: a banner missing from a read that left one out may only have been
/// in that project.</param>
public sealed record RunnerRead(IReadOnlyList<WorkHold> Holds, IReadOnlySet<string> Working, bool Complete)
{
    /// <summary>Gets the projects that could not be read, with <see cref="AgentProjects.Unlisted"/> first when one could not even be listed.</summary>
    public IReadOnlyList<string> Unread { get; init; } = [];

    /// <summary>Gets every project that was listed, read or not.</summary>
    public IReadOnlyList<string> Listed { get; init; } = [];

    /// <summary>Whether what a project last said may still be so: it could not be read, or it may be the one that could not be listed.</summary>
    /// <param name="project">The project.</param>
    /// <returns>True when nothing in this read speaks for it.</returns>
    public bool MissedOut(string project) =>
        Unread.Contains(project, StringComparer.Ordinal)
        || (Unread.Contains(AgentProjects.Unlisted, StringComparer.Ordinal) && !Listed.Contains(project, StringComparer.Ordinal));

    /// <summary>Gets every agent, as the projects that were read have it.</summary>
    public IReadOnlyList<AgentEverywhere> Agents { get; init; } = [];

    /// <summary>Gets who is stopping and who is stopped, over the projects that were read (SPEC.md §14).</summary>
    public StopNotice? Stops { get; init; }

    /// <summary>Gets the moves of a repository that stand (SPEC.md §14).</summary>
    public IReadOnlyList<RepositoryMove> Moves { get; init; } = [];

    /// <summary>Gets the folder each agent read works in, by <see cref="RunnerReading.Working"/>, so a move that has gone is told
    /// apart: finished in another folder, or cancelled.</summary>
    public IReadOnlyDictionary<string, string> Folders { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Where a move that has gone ended.</summary>
    /// <param name="move">The move, as it last stood.</param>
    /// <returns>The agent's folder now, on one neutralised line, or null when it is the one it was leaving or is not known.</returns>
    public string? MovedTo(RepositoryMove move)
    {
        ArgumentNullException.ThrowIfNull(move);

        return move.Projects
            .Select(at => Folders.GetValueOrDefault(RunnerReading.Working(at.Project, at.Name)))
            .FirstOrDefault(folder => RepositoryMove.IsElsewhere(folder, move.From)) is { } folder
                ? HistoryText.Neutralised(folder)
                : null;
    }
}

/// <summary>
/// Reads every project for the banners saying Claude cannot take turns (feature 049, FR-005), for the web console and the
/// terminal alike.
/// </summary>
/// <remarks>
/// <b>Every project</b>: a sign-in is a machine's, not a project's, so a view inside one project still says the machine is
/// signed out for the agents of another, whose next turn there fails the same way.
/// </remarks>
public static class RunnerReading
{
    /// <summary>How long one project's broker is given to answer a read, both calls together: every project's, where the
    /// read is shared and kept for a while, as the web console's is, and the project in view's in the terminal.</summary>
    public static readonly TimeSpan ReadFor = TimeSpan.FromSeconds(5);

    /// <summary>How long the broker of a project other than the one in view is given where the person waits on the read, as
    /// in the terminal, whose pane refresh and project opening both wait for it: the patience its other reads of other
    /// projects have
    /// (<see cref="TurnsElsewhere"/>). The project in view keeps <see cref="ReadFor"/>, so a slow broker still shows its own
    /// banner.</summary>
    public static readonly TimeSpan Glance = TurnsElsewhere.Patience;

    /// <summary>How <see cref="RunnerRead.Working"/> names an agent: its project and its name there.</summary>
    /// <param name="project">The project.</param>
    /// <param name="agent">The agent's name in it.</param>
    /// <returns>The entry.</returns>
    public static string Working(string project, string agent) => project + "\n" + agent;

    /// <summary>How <see cref="RunnerRead.Working"/> names an agent whose setup is right, whether or not it runs yet.</summary>
    /// <param name="project">The project.</param>
    /// <param name="agent">The agent's name in it.</param>
    /// <returns>The entry.</returns>
    public static string SetUp(string project, string agent) => "set up\n" + Working(project, agent);

    /// <summary>Reads every project at once, each on its own guard.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <param name="inView">The project the person is looking at, given <see cref="ReadFor"/> while every other is given
    /// <see cref="Glance"/>; when null, every project is given <see cref="ReadFor"/>.</param>
    /// <returns>What was read.</returns>
    /// <remarks>
    /// One broker that is down costs one wait and hides only its own agents. A broker that answers nothing is given
    /// <see cref="ReadFor"/> or <see cref="Glance"/>, not the client's whole patience, since whatever waits for this read would otherwise wait for
    /// the slowest broker. Not read in time counts as not read.
    /// </remarks>
    public static async Task<RunnerRead> ReadAsync(BrokerDirectory directory, CancellationToken cancellationToken, ProjectName? inView = null)
    {
        ArgumentNullException.ThrowIfNull(directory);

        // The list and its problem from one look: a project left out of it still runs, so nothing is safe on this read's word.
        var (listed, unlisted) = directory.Read();

        var reads = await Task.WhenAll(listed.Select(async settings =>
        {
            using var guard = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            guard.CancelAfter(inView is not { } here || settings.Name.Equals(here) ? ReadFor : Glance);
            var token = guard.Token;

            var read = await BrokerDirectory.ReadAsync(async () =>
            {
                var client = new BrokerClient(directory.ClientFor(settings));
                var agents = await client.RegistryAsync(token).ConfigureAwait(false);

                // The wait-for graph is a second call, only made where there is a banner to count for.
                IReadOnlyList<WaitingEdge> waiting = agents.Any(
                        agent => RunnerHolds.HeldBy(agent) is not null || SetupHolds.HeldBy(agent) is not null || agent.Move is not null)
                    ? await client.WaitingAsync(token).ConfigureAwait(false)
                    : [];

                return (Agents: agents, Waiting: waiting);
            }).ConfigureAwait(false);

            return (Project: settings.Name.Value, read.Value.Agents, read.Value.Waiting, Read: read.Problem is null);
        })).ConfigureAwait(false);

        var read = reads.Where(one => one.Read).ToList();
        var projects = read.Select(one => (one.Project, one.Agents, one.Waiting)).ToList();
        IReadOnlyList<string> unread =
        [
            .. unlisted is { Length: > 0 } ? [AgentProjects.Unlisted] : Array.Empty<string>(),
            .. reads.Where(one => !one.Read).Select(one => one.Project),
        ];

        var agents = AgentEverywhere.Of(read.SelectMany(one => one.Agents.Select(agent => new AgentIn(one.Project, agent))), inView?.Value);

        return new RunnerRead(
            [.. RunnerHolds.From(projects), .. SetupHolds.From(projects)],
            read.SelectMany(one => one.Agents.Where(RunnerHolds.WorksAgain).Select(agent => Working(one.Project, agent.Name.Value))
                    .Concat(one.Agents.Where(SetupHolds.IsRight).Select(agent => SetUp(one.Project, agent.Name.Value))))
                .ToHashSet(StringComparer.Ordinal),
            unread.Count == 0)
        {
            Unread = unread,
            Listed = [.. listed.Select(project => project.Name.Value)],
            Agents = agents,
            Stops = StopNotice.Of(agents, DateTimeOffset.UtcNow),
            Moves = RepositoryMove.Every(projects, unread),
            Folders = read
                .SelectMany(one => one.Agents
                    .Select(agent => (Key: Working(one.Project, agent.Name.Value), Folder: RepositoryMove.FolderNow(agent)))
                    .Where(agent => agent.Folder is not null))
                .GroupBy(one => one.Key, StringComparer.Ordinal)
                .ToDictionary(one => one.Key, one => one.First().Folder!, StringComparer.Ordinal),
        };
    }

    /// <summary>A read's banners, with those a read that left a project out may only have missed kept as they were.</summary>
    /// <param name="read">The read.</param>
    /// <param name="shown">The banners last shown.</param>
    /// <returns>The banners to show.</returns>
    /// <remarks>
    /// Kept only for an agent that a project not read lists, and that no project read has found past it: another that cannot be read says
    /// nothing of it, and an agent put right would be called broken for as long as that one is.
    /// </remarks>
    public static IReadOnlyList<WorkHold> Kept(RunnerRead read, IReadOnlyList<WorkHold> shown)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(shown);

        if (read.Complete)
        {
            return read.Holds;
        }

        var keys = read.Holds.Select(hold => hold.Key).ToHashSet(StringComparer.Ordinal);

        // One the read holds for another reason has that one now.
        var held = read.Holds.SelectMany(hold => hold.Agents).SelectMany(agent => agent.Projects).ToHashSet();

        return
        [
            .. read.Holds,
            .. shown
                .Where(hold => !keys.Contains(hold.Key))
                .Select(hold => (Hold: hold, Left: hold.Agents
                    .Where(agent => agent.Projects.Any(at => read.MissedOut(at.Project))
                        && !agent.Projects.Any(held.Contains)
                        && !hold.PastIt(agent, read.Working))
                    .ToList()))
                .Where(one => one.Left.Count > 0)
                .Select(one => one.Hold.Only(one.Left)),
        ];
    }

    /// <summary>A read's moves, with those a read that left a project out may only have missed kept, as <see cref="Kept"/> keeps banners.</summary>
    /// <param name="read">The read.</param>
    /// <param name="shown">The moves last shown.</param>
    /// <returns>The moves to show.</returns>
    /// <remarks>
    /// Kept only while a project it stood in was not read: another that is down, or one it never started in, says nothing of it, and a
    /// move that is over would be drawn, and the agent not started, for as long as that one is. Nor one whose agent is in another folder now, which is over
    /// wherever it stood. One kept says its project can't be read: what it last said of the folder may be untrue by now, and safe above all.
    /// </remarks>
    public static IReadOnlyList<RepositoryMove> KeptMoves(RunnerRead read, IReadOnlyList<RepositoryMove> shown)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(shown);

        if (read.Complete)
        {
            return read.Moves;
        }

        return
        [
            .. read.Moves.Select(move => WithMissed(move, [.. shown.Where(move.Same)])),
            .. shown
                .Where(move => !read.Moves.Any(move.Same)
                    && move.Projects.Any(at => read.MissedOut(at.Project) && !move.NotIn.Contains(at.Project, StringComparer.Ordinal))
                    && read.MovedTo(move) is null)
                .Select(move => move with { Wait = MoveWait.Unread, Unread = read.Unread }),
        ];

        // With the projects of its own that this read missed, after those it read: the agent is still being moved there, so a list of
        // such a project goes on saying so.
        RepositoryMove WithMissed(RepositoryMove move, IReadOnlyList<RepositoryMove> before)
        {
            IReadOnlyList<ActIn> missed = [.. before.SelectMany(was => was.Projects).Where(at => read.MissedOut(at.Project)).Distinct()];

            return missed.Count == 0 ? move : move with
            {
                Projects = [.. move.Projects, .. missed],
                NotIn = [.. move.NotIn, .. Missed(was => was.NotIn)],
                StoppedIn = [.. move.StoppedIn, .. Missed(was => was.StoppedIn)],
            };

            IEnumerable<string> Missed(Func<RepositoryMove, IReadOnlyList<string>> of) =>
                before.SelectMany(of).Where(read.MissedOut).Distinct(StringComparer.Ordinal);
        }
    }
}
