using System.Globalization;
using Parley.Client.Rendering;
using Parley.Core;

namespace Parley.Client.Views;

/// <summary>Every agent on one machine whose checkout is not set up, for one reason (feature 065, SPEC.md §11.6).</summary>
/// <param name="Machine">The machine whose files these are.</param>
/// <param name="Kind">Why.</param>
/// <param name="Agents">Who cannot work, in name order.</param>
/// <param name="Since">When a broker first heard of it, the earliest across the agents.</param>
/// <param name="Problem">What is wrong with the first of them, whose path and detail are said when it is the only one.</param>
public sealed record SetupHold(
    string Machine, SetupProblemKind Kind, IReadOnlyList<HeldAgent> Agents, DateTimeOffset? Since, SetupProblem Problem)
    : WorkHold(Machine, Agents, Since)
{
    /// <inheritdoc/>
    public override string Key => SetupHolds.KeyFor(Problem, Machine);

    /// <inheritdoc/>
    public override string Title => SetupHolds.Title(this);

    /// <inheritdoc/>
    public override string Act => SetupHolds.Act;

    /// <inheritdoc/>
    public override string DialogTitle => SetupHolds.DialogTitle(this);

    /// <inheritdoc/>
    public override string Why => SetupHolds.Why(this);

    /// <inheritdoc/>
    public override IReadOnlyList<string> Paths => Agents.Count == 1 && Problem.Path.Length > 0 ? [Problem.Path] : [];

    /// <inheritdoc/>
    public override string? Keep => SetupHolds.Keep(this);

    /// <inheritdoc/>
    public override string Body(PersonClock clock) => SetupHolds.Body(this, clock);

    /// <inheritdoc/>
    public override FolderQuestion? Question(PersonClock clock) =>
        Kind == SetupProblemKind.FolderMissing ? MissingFolders.Question(this, clock) : null;

    /// <inheritdoc/>
    public override string Standing(PersonClock clock) => SetupHolds.Standing(this, clock);

    /// <inheritdoc/>
    public override (IReadOnlyList<string> Steps, string? Command) Steps(PersonClock clock) => SetupHolds.Steps(this);

    /// <inheritdoc/>
    public override bool PastIt(HeldAgent agent, IReadOnlySet<string> read)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(read);

        return agent.Projects.Any(at => read.Contains(RunnerReading.SetUp(at.Project, at.Name)));
    }

    /// <inheritdoc/>
    public override WorkHold Only(IReadOnlyList<HeldAgent> agents)
    {
        ArgumentNullException.ThrowIfNull(agents);

        // Each agent has its own folder and file: the one said when it is the only one left must be its own.
        var problems = agents.Select(agent => agent.Setup).OfType<SetupProblem>().ToList();

        return problems.Count == 0
            ? this with { Agents = agents }
            : this with { Agents = agents, Since = problems.Min(problem => problem.Since), Problem = problems[0] };
    }

    /// <inheritdoc/>
    public override string Done() => SetupHolds.Done(this);
}

/// <summary>What every surface says of an agent whose checkout is not set up, and the one thing that fixes it.</summary>
/// <remarks>
/// One place for the words, as <see cref="RunnerHolds"/> is for a runner's. The reason is the node's reading of a file, never
/// an agent's words, and a path or a detail in it was bounded and neutralised when it was read (<see cref="SetupProblem.Create"/>).
/// </remarks>
public static class SetupHolds
{
    /// <summary>The one button's label, on a banner, a card and a box.</summary>
    public const string Act = "What to do";

    /// <summary>Why an agent's setup holds it, or null: the one rule every surface uses (feature 065).</summary>
    /// <param name="agent">The agent's row.</param>
    /// <returns>The reason, never on an agent that is running, held or retired.</returns>
    /// <remarks>
    /// <b>Never a running one</b>: a session that is attached took its name before the file changed, and works. This is the
    /// opposite of <see cref="RunnerHolds.HeldBy"/>, whose agents are all running.
    /// </remarks>
    public static SetupProblem? HeldBy(AgentRecord agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return agent.Presence != AgentPresence.Running && !agent.Held && agent.Status != AgentStatus.Retired
            ? agent.Turns?.Setup
            : null;
    }

    /// <summary>Why one agent's setup holds it, across every project's row of it.</summary>
    /// <param name="rows">Its rows. A retired one says nothing: a stop made before it was retired stays on it.</param>
    /// <returns>The reason, or null while a session of it is attached in any of them, or the person stopped it in one.</returns>
    public static SetupProblem? HeldAcross(IEnumerable<AgentRecord> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var all = rows.Where(row => row.Status != AgentStatus.Retired).ToList();

        return all.Any(row => row.Presence == AgentPresence.Running || row.Held)
            ? null
            : all.Select(HeldBy).FirstOrDefault(problem => problem is not null);
    }

    /// <summary>Whether an agent's setup is known to be right, so a banner that has gone may say it was fixed.</summary>
    /// <param name="agent">The agent's row.</param>
    /// <returns>True when a node that is here has read it and found it right, never when it has only not said.</returns>
    public static bool IsRight(AgentRecord agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return !agent.Held && !agent.Unsupervised && agent.Status != AgentStatus.Retired
            && agent.Turns is { Reported: true, Setup: null, SetupRight: true };
    }

    /// <summary>The file Antigravity reads a repository's servers from, as a person reads it.</summary>
    public const string RunnerFile = ".agents/mcp_config.json";

    /// <summary>The files a hold may name, for a surface that draws a file's name apart.</summary>
    public static IReadOnlyList<string> Files { get; } = [".mcp.json", RunnerFile];

    /// <summary>The key that names one banner: <c>OldFormat@devbox</c>.</summary>
    /// <param name="problem">What is wrong. One about the runner's own file has a banner of its own, since another command fixes it.</param>
    /// <param name="machine">The machine, neutralised as a banner holds it.</param>
    /// <returns>The key.</returns>
    public static string KeyFor(SetupProblem problem, string machine)
    {
        ArgumentNullException.ThrowIfNull(problem);

        return $"{problem.Kind}{(OfTheRunner(problem) ? "-runner" : string.Empty)}@{machine}";
    }

    /// <summary>Groups every agent whose setup holds it into one banner a machine and reason.</summary>
    /// <param name="projects">Each project read in full: its registry and its wait-for graph.</param>
    /// <returns>The banners, by machine and then reason.</returns>
    public static IReadOnlyList<SetupHold> From(
        IEnumerable<(string Project, IReadOnlyList<AgentRecord> Agents, IReadOnlyList<WaitingEdge> Waiting)> projects)
    {
        ArgumentNullException.ThrowIfNull(projects);

        var agents = projects
            .SelectMany(p => p.Agents
                .Where(WorkNow.Counts)
                .Select(agent => (p.Project, Agent: agent, Owes: WorkNow.Owes(p.Waiting, agent.Name))))
            .GroupBy(row => WorkNow.Key(row.Agent), StringComparer.Ordinal)
            .Select(one => (
                Problem: HeldAcross(one.Select(row => row.Agent)),
                Rows: one.OrderBy(row => row.Project, StringComparer.Ordinal).ToList()))
            .Where(one => one.Problem is not null);

        return
        [
            .. agents
                .GroupBy(one => (one.Rows[0].Agent.Name.Machine, one.Problem!.Kind, OfTheRunner: OfTheRunner(one.Problem)))
                .Select(group =>
                {
                    var held = group
                        .Select(one => (Problem: one.Problem!, Agent: Held(one.Rows) with { CalledThere = one.Problem!.CalledThere, Setup = one.Problem }))
                        .OrderBy(one => one.Agent.Name, StringComparer.Ordinal)
                        .ToList();

                    return new SetupHold(
                        HistoryText.Neutralised(group.Key.Machine),
                        group.Key.Kind,
                        [.. held.Select(one => one.Agent)],
                        held.Min(one => one.Problem.Since),
                        held[0].Problem);
                })
                .OrderBy(hold => hold.Machine, StringComparer.Ordinal)
                .ThenBy(hold => hold.Kind)
                .ThenBy(hold => OfTheRunner(hold.Problem)),
        ];
    }

    /// <summary>One agent's hold, for a surface that shows its steps alone, such as the answer to a start.</summary>
    /// <param name="agent">Its name.</param>
    /// <param name="problem">What is wrong.</param>
    /// <param name="owes">How many open exchanges wait on it.</param>
    /// <returns>The hold.</returns>
    public static SetupHold Of(AgentName agent, SetupProblem problem, int owes)
    {
        ArgumentNullException.ThrowIfNull(problem);

        return new SetupHold(
            HistoryText.Neutralised(agent.Machine),
            problem.Kind,
            [new HeldAgent(HistoryText.Neutralised(agent.Value), owes, []) { CalledThere = problem.CalledThere, Setup = problem }],
            problem.Since,
            problem);
    }

    /// <summary>The reason, as a list, a card and a notice say it: <c>its setup is out of date</c>.</summary>
    /// <param name="kind">Why.</param>
    /// <returns>The words.</returns>
    public static string Reason(SetupProblemKind kind) =>
        kind == SetupProblemKind.RegistryUnreadable
            ? "its machine’s list of agents can’t be read"
            : kind == SetupProblemKind.RunnerSettingsUnreadable ? "Antigravity’s settings file can’t be used"
            : $"its {Subject(kind)} {Predicate(kind)}";

    /// <summary>The banner's heading: <c>billing’s setup is out of date on devbox</c>.</summary>
    /// <param name="hold">The banner.</param>
    /// <returns>The words.</returns>
    public static string Title(SetupHold hold)
    {
        ArgumentNullException.ThrowIfNull(hold);

        if (hold.Kind == SetupProblemKind.RegistryUnreadable)
        {
            return $"The list of agents on {hold.Machine} can’t be read";
        }

        if (hold.Kind == SetupProblemKind.RunnerSettingsUnreadable)
        {
            return $"Antigravity’s settings file on {hold.Machine} can’t be used";
        }

        if (hold.Kind == SetupProblemKind.FolderMissing)
        {
            return MissingFolders.Title(hold);
        }

        var subject = One(hold) ? Whose(hold, Subject(hold.Kind)) : $"The {Subject(hold.Kind)} of {Who(hold)}";

        return $"{subject} {Predicate(hold.Kind)} on {hold.Machine}";
    }

    /// <summary>The banner's line: who cannot work, what waits, that nothing is lost, and what to do.</summary>
    /// <param name="hold">The banner.</param>
    /// <param name="clock">Where a time is said.</param>
    /// <returns>The words.</returns>
    public static string Body(SetupHold hold, PersonClock clock)
    {
        ArgumentNullException.ThrowIfNull(hold);

        if (hold.Kind == SetupProblemKind.FolderMissing)
        {
            return MissingFolders.Body(hold, clock);
        }

        var them = One(hold) ? "it" : "them";
        var waiting = hold.Waiting switch
        {
            0 => "",
            1 => $" 1 message is waiting for {them}.",
            var n => $" {Number(n)} messages are waiting for {them}.",
        };
        var act = hold.Kind == SetupProblemKind.FileHeld
            ? $"Close the program that has {(One(hold) ? "its file" : "a file of theirs")} open on {hold.Machine}, and Parley starts the work again."
            : Mends(hold.Kind) ? $"Run one command on {hold.Machine}, and Parley starts the work again."
            : hold.Kind is SetupProblemKind.RegistryUnreadable or SetupProblemKind.RunnerSettingsUnreadable or SetupProblemKind.FileUnreadable
                ? $"Put {(One(hold) || OfTheMachine(hold.Kind) ? "one" : "each")} file right on {hold.Machine}, and Parley starts the work again."
                : $"What to do says how to put it right on {hold.Machine}. Parley starts the work again after that.";

        return $"{Who(hold)} can’t work until this is fixed.{waiting} Nothing is lost. {act}";
    }

    /// <summary>The dialog's heading: <c>Fix billing’s setup on devbox</c>.</summary>
    /// <param name="hold">The banner.</param>
    /// <returns>The words.</returns>
    public static string DialogTitle(SetupHold hold)
    {
        ArgumentNullException.ThrowIfNull(hold);

        return hold.Kind == SetupProblemKind.RegistryUnreadable ? $"Fix the list of agents on {hold.Machine}"
            : hold.Kind == SetupProblemKind.RunnerSettingsUnreadable ? $"Fix Antigravity’s settings on {hold.Machine}"
            : hold.Kind == SetupProblemKind.FolderMissing ? MissingFolders.DialogTitle(hold)
            : One(hold) ? $"Fix {Whose(hold, "setup")} on {hold.Machine}"
            : $"Fix the setup of {Who(hold)} on {hold.Machine}";
    }

    /// <summary>What is wrong, in the dialog's first lines: the file, and what it stops.</summary>
    /// <param name="hold">The banner.</param>
    /// <returns>The words.</returns>
    public static string Why(SetupHold hold)
    {
        ArgumentNullException.ThrowIfNull(hold);

        if (hold.Kind == SetupProblemKind.FolderMissing)
        {
            return MissingFolders.Why(hold);
        }

        var one = One(hold);
        var detail = one || OfTheMachine(hold.Kind) ? hold.Problem.Detail.TrimEnd('.') : "";
        var said = detail.Length > 0 ? $" ({detail})" : "";

        // The agent would run, and that is what is wrong: on no rules, and nobody told.
        if (hold.Kind == SetupProblemKind.RunnerSettingsUnreadable)
        {
            return $"The file {hold.Problem.Path} can’t be used{said}. Antigravity would ignore your permission rules and say "
                + $"nothing, so Parley does not start {Who(hold)}.";
        }

        var runners = OfTheRunner(hold.Problem);
        var file = one ? $"The file {hold.Problem.Path}" : $"The {(runners ? RunnerFile : ".mcp.json")} of each of these agents";
        var folder = one ? $"The folder {hold.Problem.Path}" : "The folder of each of these agents";
        var what = hold.Kind switch
        {
            SetupProblemKind.OldFormat => $"{file} is in an old format that Parley no longer accepts",
            SetupProblemKind.FileMissing => $"{file} is not there",
            SetupProblemKind.FileUnreadable => $"{file} can’t be {(runners ? "used" : "read")}{said}",
            SetupProblemKind.RefusedSetting => $"{file} sets {(detail.Length > 0 ? detail : "something")}, which Parley does not accept there",
            SetupProblemKind.SettingTwice => $"{file} sets {(detail.Length > 0 ? detail : "one thing")} twice, spelled differently",
            SetupProblemKind.NoIdentity => $"{file} does not say which agent it is",
            SetupProblemKind.RegistryUnreadable => $"The file {hold.Problem.Path}, which lists the agents on {hold.Machine}, can’t be read{said}",
            SetupProblemKind.FileHeld => one
                ? $"Another program has the file {hold.Problem.Path} open, and Parley can’t read it"
                : $"Another program has a file open that Parley needs for these agents, such as {hold.Problem.Path}",
            SetupProblemKind.FolderUnreadable => $"{folder} can’t be opened from {hold.Machine}",
            _ => $"{file} says it is another agent",
        };

        return one ? $"{what}, so {Who(hold)} can’t collect its messages." : $"{what}, so they can’t collect their messages.";
    }

    /// <summary>How long it has stood, and that the work is kept.</summary>
    /// <param name="hold">The banner.</param>
    /// <param name="clock">Where the time is said.</param>
    /// <returns>The words; empty when neither is known.</returns>
    public static string Standing(SetupHold hold, PersonClock clock)
    {
        ArgumentNullException.ThrowIfNull(hold);
        ArgumentNullException.ThrowIfNull(clock);

        var answers = One(hold) ? "answers" : "answer";
        var kept = hold.Waiting switch
        {
            0 => "",
            1 => $"Nothing is lost: Parley keeps it until {Who(hold)} {answers} it.",
            var n => $"Nothing is lost: Parley keeps all {Number(n)} until {Who(hold)} {answers} them.",
        };

        return (hold.Since is { } at ? $"Since {When(at, clock)}. {kept}" : kept).TrimEnd();
    }

    /// <summary>The steps the dialog gives, and the command to copy for the first, or null where none helps.</summary>
    /// <param name="hold">The banner.</param>
    /// <returns>The steps.</returns>
    public static (IReadOnlyList<string> Steps, string? Command) Steps(SetupHold hold)
    {
        ArgumentNullException.ThrowIfNull(hold);

        // Asked, not told: what to do depends on what happened to the folder (Question).
        if (hold.Kind == SetupProblemKind.FolderMissing)
        {
            return ([], Command(hold));
        }

        var who = Who(hold);
        var one = One(hold);
        var first = hold.Kind switch
        {
            SetupProblemKind.FileMissing when OfTheRunner(hold.Problem) =>
                $"On {hold.Machine}, open a terminal in {Folder(hold)} and run this. It writes the file, and Parley starts {who}.",
            SetupProblemKind.FileUnreadable when OfTheRunner(hold.Problem) =>
                $"On {hold.Machine}, open a terminal in {Folder(hold)} and run this. It puts the file right, or says what to change in it. "
                + $"Once it is right, Parley starts {who}.",
            SetupProblemKind.FileUnreadable =>
                $"On {hold.Machine}, fix {(one ? "that file" : "each file")}, or delete it if nothing else in it matters. "
                + $"Then open a terminal and run this. It puts the rest right, then starts {who}.",
            SetupProblemKind.NotEnrolled or SetupProblemKind.OtherFolder =>
                $"On {hold.Machine}, open a terminal and run this. It says what {(one ? "the file" : "each file")} should hold. "
                + $"Change that, and Parley starts {who}.",
            SetupProblemKind.FolderUnreadable =>
                $"On {hold.Machine}, see whether you can open {(one ? "that folder" : "each folder")}. Its drive may have to be unlocked, or your "
                + "account may have lost the right to read it. Once it opens, that is all. If the agent works in another folder now, open a "
                + "terminal there and run this.",
            SetupProblemKind.RegistryUnreadable => $"On {hold.Machine}, fix that file, or put back a copy that works.",
            SetupProblemKind.RunnerSettingsUnreadable =>
                $"On {hold.Machine}, fix that file. A missing comma, or one \\ where a Windows path needs two, is often the cause. If Antigravity "
                + $"offers to overwrite the file, say no, or your rules are gone. Once it is right, Parley starts {who}.",
            SetupProblemKind.FileHeld =>
                $"On {hold.Machine}, close the program that has {(one ? "that file" : "the file")} open. It may be an editor, a backup or a virus scan. "
                + $"Nothing in the file needs changing. Parley looks again every ten seconds, then starts {who}.",
            _ => $"On {hold.Machine}, open a terminal and run this. It puts {(one ? "the" : "each")} file right, then starts {who}.",
        };
        var after = hold.Waiting switch
        {
            0 => "That’s all. There is nothing to press here.",
            1 => $"That’s all. {who} {(one ? "picks" : "pick")} up the 1 message waiting. There is nothing to press here.",
            var n => $"That’s all. {who} {(one ? "picks up its" : "pick up their")} {Number(n)} messages. There is nothing to press here.",
        };

        return ([$"{first} {Renamed(hold)}".TrimEnd(), after], Command(hold));
    }

    /// <summary>The command the person copies, or null where no command helps.</summary>
    /// <param name="hold">The banner.</param>
    /// <returns>For example <c>parley repair billing</c>.</returns>
    public static string? Command(SetupHold hold)
    {
        ArgumentNullException.ThrowIfNull(hold);

        return hold.Kind switch
        {
            SetupProblemKind.RegistryUnreadable or SetupProblemKind.RunnerSettingsUnreadable or SetupProblemKind.FileHeld => null,
            SetupProblemKind.FolderMissing or SetupProblemKind.FolderUnreadable => Moves.Command,

            // An enrolment writes the runner's file, and a repair does not.
            _ when OfTheRunner(hold.Problem) => Moves.Command,
            _ => "parley repair " + string.Join(' ', hold.Agents.Select(agent => agent.CalledThere)),
        };
    }

    /// <summary>Why the command has another name in it than the screen does, or nothing when it has not.</summary>
    /// <param name="hold">The banner.</param>
    /// <returns>For example <c>billing is now called invoicing there.</c></returns>
    public static string Renamed(SetupHold hold)
    {
        ArgumentNullException.ThrowIfNull(hold);

        var renamed = hold.Agents.Where(agent => agent.CalledThere != agent.Role).ToList();

        // Only a command that names the agent needs it said.
        return renamed.Count == 0 || Command(hold) is null or Moves.Command
            ? string.Empty
            : string.Join(", and ", renamed.Select(agent => $"{agent.Role} is now called {agent.CalledThere} there")) + ".";
    }

    /// <summary>What keeps a repaired file from going back, or null for a reason a repair does not mend.</summary>
    /// <param name="hold">The banner.</param>
    /// <returns>The words.</returns>
    public static string? Keep(SetupHold hold)
    {
        ArgumentNullException.ThrowIfNull(hold);

        return Mends(hold.Kind) && OfTheRunner(hold.Problem)
            ? $"To keep it fixed, commit {RunnerFile} in {(One(hold) ? "that folder" : "each folder")} when you can. Until then, a new "
              + "checkout will not have it."
            : Mends(hold.Kind)
            ? $"To keep it fixed, commit .mcp.json in {(One(hold) ? "that folder" : "each folder")} when you can. Until then, a "
              + "checkout can bring the old file back."
            : null;
    }

    /// <summary>Whether one command alone puts a reason right: <see cref="Command"/> says which.</summary>
    /// <param name="kind">The reason.</param>
    /// <returns>True when it does.</returns>
    public static bool Mends(SetupProblemKind kind) =>
        kind is SetupProblemKind.OldFormat or SetupProblemKind.FileMissing or SetupProblemKind.RefusedSetting
            or SetupProblemKind.SettingTwice or SetupProblemKind.NoIdentity;

    /// <summary>What the graph's menu says above the command, or null where the steps have to be read first.</summary>
    /// <param name="hold">The agent's own hold.</param>
    /// <returns>For example <c>Run this on devbox. It puts the setup right and starts billing.</c></returns>
    public static string? Brief(SetupHold hold)
    {
        ArgumentNullException.ThrowIfNull(hold);

        var where = OfTheRunner(hold.Problem) ? $", in {Folder(hold)}" : string.Empty;

        return Mends(hold.Kind) ? $"Run this on {hold.Machine}{where}. It puts the setup right and starts {Who(hold)}. {Renamed(hold)}".TrimEnd() : null;
    }

    /// <summary>The line said once the banner has gone.</summary>
    /// <param name="hold">The banner as it last stood.</param>
    /// <returns>The words.</returns>
    public static string Done(SetupHold hold)
    {
        ArgumentNullException.ThrowIfNull(hold);

        var one = One(hold);
        var opening = hold.Kind == SetupProblemKind.RegistryUnreadable
            ? $"The list of agents on {hold.Machine} can be read again."
            : hold.Kind == SetupProblemKind.RunnerSettingsUnreadable ? $"Antigravity’s settings file on {hold.Machine} can be used again."
            : hold.Kind is SetupProblemKind.FolderMissing
            ? $"Parley found {(one ? Whose(hold, "folder") : "the folders of " + Who(hold))} again on {hold.Machine}."
            : $"{(one ? Whose(hold, "setup") : "The setup of " + Who(hold))} is right again on {hold.Machine}.";
        var collect = hold.Waiting switch
        {
            0 => "",
            1 => $" Parley is starting {(one ? "it" : "them")} for the 1 message waiting.",
            var n => $" Parley is starting {(one ? "it for its" : "them for their")} {Number(n)} messages.",
        };

        return opening + collect;
    }

    /// <summary>What a surface says when a start did not start it: <c>billing was not started: its setup is out of date.</c></summary>
    /// <param name="agent">Its name.</param>
    /// <param name="problem">What is wrong.</param>
    /// <returns>The words.</returns>
    public static string NotStarted(AgentName agent, SetupProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);

        return $"{HistoryText.Neutralised(agent.Role)} was not started: {Reason(problem.Kind)}.";
    }

    /// <summary>What a surface says when a restart was not made, whole: why, the file, and what to do.</summary>
    /// <param name="agent">Its name.</param>
    /// <param name="problem">What is wrong.</param>
    /// <returns>The words, which say nothing of whether it is running: a stop asked before may still end it.</returns>
    public static string NotRestarted(AgentName agent, SetupProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);

        var then = problem.Kind == SetupProblemKind.RunnerSettingsUnreadable ? "it would have worked without your permission rules" : "it could not have worked again";

        return $"{HistoryText.Neutralised(agent.Role)} was not restarted: {Reason(problem.Kind)}, so {then}. "
            + $"{InOneLine(agent, problem)} Then restart it, or leave it if it has stopped: it starts by itself for what is waiting.";
    }

    /// <summary>What to do about a reason, where a surface has one line for it and no steps to open.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="problem">What is wrong.</param>
    /// <returns>For example <c>On devbox, run `parley repair billing`.</c></returns>
    public static string InOneLine(AgentName agent, SetupProblem problem)
    {
        var hold = Of(agent, problem, owes: 0);
        var act = hold.Kind switch
        {
            SetupProblemKind.FileMissing when OfTheRunner(problem) => $"run `{Command(hold)}` in {Folder(hold)}",
            SetupProblemKind.FileUnreadable when OfTheRunner(problem) =>
                $"run `{Command(hold)}` in {Folder(hold)}, which puts the file {problem.Path} right or says what to change in it",
            SetupProblemKind.FileUnreadable => $"fix the file {problem.Path}, or delete it if nothing else in it matters, and then run `{Command(hold)}`",
            SetupProblemKind.NotEnrolled or SetupProblemKind.OtherFolder =>
                $"run `{Command(hold)}`, which says what the file {problem.Path} should hold, and change that",
            SetupProblemKind.FolderMissing =>
                $"connect the drive that holds {problem.Path}, or run `{Command(hold)}` in the folder where it is now",
            SetupProblemKind.FolderUnreadable => $"see why the folder {problem.Path} can’t be opened, or run `{Command(hold)}` in the folder where it is now",
            SetupProblemKind.FileHeld => $"close the program that has the file {problem.Path} open",
            SetupProblemKind.RegistryUnreadable => $"fix the file {problem.Path}, or put back a copy that works",
            SetupProblemKind.RunnerSettingsUnreadable => $"fix the file {problem.Path}, because Antigravity would ignore your permission rules as it is",
            _ => $"run `{Command(hold)}`",
        };

        return $"On {hold.Machine}, {act}. {Renamed(hold)}".TrimEnd();
    }

    /// <summary>What the answer to a start says next: that the setup was read again, and that nothing was used or lost.</summary>
    /// <param name="hold">The agent's own hold.</param>
    /// <returns>The words.</returns>
    public static string ReadAgain(SetupHold hold)
    {
        ArgumentNullException.ThrowIfNull(hold);

        var found = hold.Kind == SetupProblemKind.OldFormat
            ? "Parley read the file again just now, and it is still the old one."
            : hold.Kind == SetupProblemKind.FolderMissing ? "Parley looked again just now, and the folder is still not there."
            : "Parley looked again just now, and it is still not right.";

        return $"{found} No turn was used, and nothing {Who(hold)} owes has changed.";
    }

    private static HeldAgent Held(List<(string Project, AgentRecord Agent, int Owes)> rows) => new(
        HistoryText.Neutralised(rows[0].Agent.Name.Value),
        rows.Sum(row => row.Owes),
        [.. rows.Select(row => new ActIn(row.Project, row.Agent.Name.Value))]);

    private static string Subject(SetupProblemKind kind) => kind switch
    {
        SetupProblemKind.OldFormat or SetupProblemKind.FileHeld => "setup",
        SetupProblemKind.FolderMissing or SetupProblemKind.FolderUnreadable => "folder",
        _ => "setup file",
    };

    private static string Predicate(SetupProblemKind kind) => kind switch
    {
        SetupProblemKind.OldFormat => "is out of date",
        SetupProblemKind.FileMissing => "is missing",
        // An Antigravity file that reads well and starts no adapter is this kind too, so only this is true of every one.
        SetupProblemKind.FileUnreadable => "can’t be used",
        SetupProblemKind.RefusedSetting => "holds a setting Parley refuses",
        SetupProblemKind.SettingTwice => "sets one thing twice",
        SetupProblemKind.NoIdentity => "doesn’t say which agent it is",
        SetupProblemKind.FolderMissing => "is not where it was",
        SetupProblemKind.FolderUnreadable => "can’t be opened",
        SetupProblemKind.FileHeld => "is held open by another program",
        _ => "names another agent",
    };

    // One file for every agent there, so it is fixed once and said once.
    private static bool OfTheMachine(SetupProblemKind kind) =>
        kind is SetupProblemKind.RegistryUnreadable or SetupProblemKind.RunnerSettingsUnreadable;

    // Told by the file named, which the node reads as missing or unusable only for an agent whose runner reads it.
    private static bool OfTheRunner(SetupProblem problem) =>
        problem.Path.Replace('\\', '/').EndsWith("/" + RunnerFile, StringComparison.OrdinalIgnoreCase);

    private static string Folder(SetupHold hold) => One(hold) ? Whose(hold, "folder") : "the folder of each of them";

    private static bool One(SetupHold hold) => hold.Agents.Count == 1;

    private static string Who(SetupHold hold) => RunnerHolds.Names([.. hold.Agents.Select(agent => agent.Role)]);

    private static string Whose(SetupHold hold, string what) => $"{Who(hold)}’s {what}";

    private static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);

    private static string When(DateTimeOffset at, PersonClock clock)
    {
        return LocalTime.ShortClock(at, clock)
            + (clock.DayOf(at) == clock.DayOf(DateTimeOffset.UtcNow) ? string.Empty : " on " + LocalTime.DayMonth(at, clock));
    }
}
