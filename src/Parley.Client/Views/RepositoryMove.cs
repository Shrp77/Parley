using Parley.Core;

namespace Parley.Client.Views;

/// <summary>What a move of a repository waits for, over every project that lists the agent.</summary>
public enum MoveWait
{
    /// <summary>The agent has not stopped yet: it finishes its turn first.</summary>
    Stopping,

    /// <summary>A session the person opened themselves, which only they can close.</summary>
    OpenOutside,

    /// <summary>A process a node that is gone left running, which only the person's kill ends.</summary>
    LeftRunning,

    /// <summary>The agent's machine is not connected, so nothing can say that its process has gone.</summary>
    NoNode,

    /// <summary>A project lists the agent and is not part of the move, so its work can start the agent.</summary>
    NotEverywhere,

    /// <summary>A project could not be read, so whether its work can start the agent is not known.</summary>
    Unread,

    /// <summary>Nothing of Parley's has the folder open: it can be moved.</summary>
    Safe,

    /// <summary>The folder is not there any more. Only the command is left.</summary>
    Gone,
}

/// <summary>One person's move of one repository, over every project that lists its agent (SPEC.md §14).</summary>
/// <param name="Name">The agent's name, as the first project that lists it has it.</param>
/// <param name="Projects">Every project that was read and lists it, in name order, each with its name there; none where its machine does not start it. Last, those only an earlier read saw (<see cref="RunnerReading.KeptMoves"/>).</param>
/// <param name="Started">When the person started it, the earliest across the projects.</param>
/// <param name="From">The folder it is leaving, on one neutralised line.</param>
/// <param name="Wait">What it waits for.</param>
/// <param name="Stopped">When the agent's process was heard to go, the latest across the projects, or null when none heard it.</param>
/// <param name="Owes">How many open exchanges wait on the agent, across the projects read.</param>
/// <remarks>Derived at each read, never kept: each project's broker holds its own part.</remarks>
public sealed record RepositoryMove(
    AgentName Name, IReadOnlyList<ActIn> Projects, DateTimeOffset Started, string From, MoveWait Wait, DateTimeOffset? Stopped, int Owes)
{
    /// <summary>Gets the projects that list the agent and are not part of the move.</summary>
    public IReadOnlyList<string> NotIn { get; init; } = [];

    /// <summary>Gets the projects that could not be read.</summary>
    public IReadOnlyList<string> Unread { get; init; } = [];

    /// <summary>Gets the projects where the person had stopped the agent before, so that the end of the move does not start it.</summary>
    public IReadOnlyList<string> StoppedIn { get; init; } = [];

    /// <summary>Gets whether a turn of the agent is running, so what is waited for is its end.</summary>
    public bool InATurn { get; init; }

    /// <summary>Gets the agent's role, neutralised: the part of its name a person says.</summary>
    public string Role => HistoryText.Neutralised(Name.Role);

    /// <summary>Gets the machine its folder is on, neutralised.</summary>
    public string Machine => HistoryText.Neutralised(Name.Machine);

    /// <summary>Gets what names it on a page: the agent, whole.</summary>
    public string Key => $"moving@{HistoryText.Neutralised(Name.Value)}";

    /// <summary>Whether a project's agent is the one being moved.</summary>
    /// <param name="project">The project.</param>
    /// <param name="agent">The agent's name there.</param>
    /// <returns>True when it is.</returns>
    public bool Is(string project, string agent) => Projects.Contains(new ActIn(project, agent));

    /// <summary>Gets what the agent is, whatever it is called (<see cref="WorkNow.Key"/>).</summary>
    internal string Agent { get; init; } = string.Empty;

    /// <summary>Whether another read's move is this one: the same repository, or the same name in any project.</summary>
    /// <param name="other">The other.</param>
    /// <returns>True when it is.</returns>
    /// <remarks>
    /// Never by <see cref="Key"/>, which is the agent's name in the first project read: a read that misses that one has another, and so has
    /// an agent renamed since.
    /// </remarks>
    public bool Same(RepositoryMove other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return (Agent.Length > 0 && string.Equals(Agent, other.Agent, StringComparison.Ordinal)) || Projects.Any(other.Projects.Contains);
    }

    /// <summary>The projects the move can be acted on from, the best first: one that was read, and the one in view.</summary>
    /// <param name="inView">The project in view, or null.</param>
    /// <returns>Each project, with the agent's name there.</returns>
    /// <remarks>An act finds the other projects from the one it is asked in, so asked in one that can't be read it reaches none.</remarks>
    public IEnumerable<ActIn> ToActFrom(string? inView) =>
        Projects.OrderBy(at => Unread.Contains(at.Project, StringComparer.Ordinal)).ThenByDescending(at => at.Project == inView);

    /// <summary>Every move that stands in the projects read.</summary>
    /// <param name="projects">Each project read: its registry and its wait-for graph.</param>
    /// <param name="unread">The projects that could not be read. While there is one, no move is safe.</param>
    /// <returns>The moves, by agent.</returns>
    public static IReadOnlyList<RepositoryMove> Every(
        IEnumerable<(string Project, IReadOnlyList<AgentRecord> Agents, IReadOnlyList<WaitingEdge> Waiting)> projects,
        IReadOnlyList<string> unread)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(unread);

        return
        [
            .. projects
                .SelectMany(p => p.Agents
                    .Where(WorkNow.Counts)
                    .Select(agent => (p.Project, Agent: agent, Owes: WorkNow.Owes(p.Waiting, agent.Name))))
                .GroupBy(row => WorkNow.Key(row.Agent), StringComparer.Ordinal)
                .Select(rows => WhereStarted([.. rows]))
                .Where(rows => rows.Any(row => row.Agent.Move is not null))
                .Select(rows => Of([.. rows.OrderBy(row => row.Project, StringComparer.Ordinal)], unread))
                .OrderBy(move => move.Name.Value, StringComparer.Ordinal),
        ];
    }

    // Without each project whose node is joined and does not start the agent: work there starts nothing, so it holds no folder.
    private static List<(string Project, AgentRecord Agent, int Owes)> WhereStarted(List<(string Project, AgentRecord Agent, int Owes)> rows)
    {
        var started = rows.Where(row => !row.Agent.NotStartedHere).ToList();

        return started.Exists(row => row.Agent.Move is not null) ? started : rows;
    }

    private static RepositoryMove Of(List<(string Project, AgentRecord Agent, int Owes)> rows, IReadOnlyList<string> unread)
    {
        var moves = rows.Select(row => row.Agent.Move).OfType<AgentMove>().ToList();

        // A project that already reads it in another folder has ended its part, so it is not one the move never started in.
        var notIn = rows
            .Where(row => row.Agent.Move is null && !IsElsewhere(FolderNow(row.Agent), moves[0].From))
            .Select(row => row.Project)
            .ToList();

        return new RepositoryMove(
            rows[0].Agent.Name,
            [.. rows.Select(row => new ActIn(row.Project, row.Agent.Name.Value))],
            moves.Min(move => move.Started),
            moves[0].From,
            WaitOf([.. moves.Select(move => move.Step)], notIn, unread, rows.Any(row => row.Agent.Turns?.Setup is { Kind: SetupProblemKind.FolderMissing })),
            moves.Max(move => move.Stopped),
            rows.Sum(row => row.Owes))
        {
            Agent = WorkNow.Key(rows[0].Agent),
            NotIn = notIn,
            Unread = unread,
            StoppedIn = [.. rows.Where(row => row.Agent.Move?.StaysStopped ?? row.Agent.Held).Select(row => row.Project)],
            InATurn = rows.Any(row => row.Agent.Turns?.RunningSince is not null),
        };
    }

    /// <summary>The folder an agent's machine has it in now, or null while nothing connected says.</summary>
    /// <param name="agent">Its row in a project.</param>
    /// <returns>The folder, as it was reported.</returns>
    /// <remarks>With its machine not connected the row holds the folder last stored, which an earlier move may have left behind.</remarks>
    internal static string? FolderNow(AgentRecord agent) =>
        agent.Presence != AgentPresence.Stranded && agent.Workspace is { Length: > 0 } folder ? folder : null;

    /// <summary>Whether a folder is known to be another than the one a move leaves.</summary>
    /// <param name="folder">The folder, as it was reported, or null when it is not known.</param>
    /// <param name="from">The folder the move leaves (<see cref="AgentMove.From"/>), bounded and neutralised for a screen.</param>
    /// <returns>True when it is another.</returns>
    /// <remarks>
    /// Both are compared as a screen shows them: a path with a character a screen does not draw would otherwise never be the
    /// folder it is, and the person would be told that it is safe to move, or has moved, when neither is so. Two folders that
    /// differ only in such a character read as one, which says too little and never that it is safe. So do two that differ only in
    /// case, which on some machines are one folder typed two ways and which nothing here can tell.
    /// </remarks>
    internal static bool IsElsewhere(string? folder, string from) =>
        folder is { Length: > 0 }
        && !WorkspacePath.SameRepository(SetupProblem.Create(SetupProblemKind.FolderMissing, folder).Path, from, anyCase: true);

    // What has the folder open first, then what could open it, then what is not known. Safe only when every one of them says it.
    private static MoveWait WaitOf(IReadOnlyList<MoveStep> steps, List<string> notIn, IReadOnlyList<string> unread, bool gone) =>
        steps.Contains(MoveStep.Stopping) ? MoveWait.Stopping
        : steps.Contains(MoveStep.OpenOutside) ? MoveWait.OpenOutside
        : steps.Contains(MoveStep.LeftRunning) ? MoveWait.LeftRunning
        : gone ? MoveWait.Gone
        : steps.Contains(MoveStep.NoNode) ? MoveWait.NoNode
        : notIn.Count > 0 ? MoveWait.NotEverywhere
        : unread.Count > 0 ? MoveWait.Unread
        : MoveWait.Safe;
}

/// <summary>A move that ended because the agent was found in another folder.</summary>
/// <param name="Was">The move as it last stood.</param>
/// <param name="Folder">Where the agent works now.</param>
public sealed record RepositoryMoved(RepositoryMove Was, string Folder);
