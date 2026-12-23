using System.Globalization;
using Parley.Client.Rendering;
using Parley.Core;

namespace Parley.Client.Views;

/// <summary>One of the three steps of a move, as it stands now.</summary>
/// <param name="Title">What the step is: <c>Stop billing</c>.</param>
/// <param name="Chip">Where it stands: <c>Now</c>, <c>Next</c>, <c>Then</c> or <c>Done</c>.</param>
/// <param name="Text">What the person does, or what is waited for.</param>
/// <param name="Strong">Words in <paramref name="Text"/> to stress, or empty.</param>
/// <param name="Command">The command to copy under it, or null.</param>
/// <param name="After">What is said under the command; empty without one.</param>
public sealed record MoveLine(string Title, string Chip, string Text, string Strong = "", string? Command = null, string After = "");

/// <summary>What every surface says of a person's move of a repository (SPEC.md §14, feature 067).</summary>
/// <remarks>
/// One place for the words, as <see cref="SetupHolds"/> is, so the web console, the terminal and the command line say one thing.
/// Parley moves no folder, so each sentence says who does what.
/// </remarks>
public static class Moves
{
    /// <summary>The command's name on every surface.</summary>
    public const string Act = "Move this repository";

    /// <summary>The label of what opens a move's steps.</summary>
    public const string See = "See the steps";

    /// <summary>The label that starts it.</summary>
    public const string Start = "Start the move";

    /// <summary>The label that leaves it alone.</summary>
    public const string Leave = "Don’t move it";

    /// <summary>The label that cancels it.</summary>
    public const string Cancel = "Cancel the move";

    /// <summary>The label that starts it where it has not started.</summary>
    public const string StartThere = "Start it there too";

    /// <summary>The command the person runs in the new folder.</summary>
    public const string Command = "parley enroll .";

    /// <summary>What the command's dot is.</summary>
    public const string TheDot = "Type the dot too: it means “this folder”.";

    /// <summary>The state a list heads the agent with.</summary>
    public const string State = "moving";

    /// <summary>Why an agent being moved is neither frozen, unfrozen nor started.</summary>
    public const string Held = "Its repository is being moved, so nothing here starts, freezes or unfreezes it until the move ends or you cancel it.";

    /// <summary>What it is, before it is started.</summary>
    /// <param name="role">The agent's role.</param>
    /// <returns>The words.</returns>
    public static string Intro(string role) =>
        $"Parley does not move the folder: you do. Parley stops {role} first, so that nothing of Parley’s has the folder open, and tells you when it is safe.";

    /// <summary>What will happen, before it is started: each point's stressed words, then the rest.</summary>
    /// <param name="role">The agent's role.</param>
    /// <param name="projects">The projects that list it.</param>
    /// <param name="working">Whether it is in a turn now.</param>
    /// <param name="frozenIn">The projects where the person has frozen it, which the move leaves as they are.</param>
    /// <returns>The four points, in order.</returns>
    public static IReadOnlyList<(string Strong, string Then)> Before(string role, IReadOnlyList<string> projects, bool working, IReadOnlyList<string> frozenIn)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(frozenIn);

        return
        [
            ($"{role} finishes its turn, then stops.",
                $"{(working ? "It is working now, and Parley does not cut it short. " : "")}Anything it left running in the background ends too."),
            ($"Nothing starts it in {AnyOf(projects)}", "until the move is over. New messages are kept."),
            ("Parley says when it is safe.", "Then you move the folder."),
            ("You run one command in the new folder.",
                frozenIn.Count > 0 ? $"That ends the move. {StillFrozen(role, frozenIn)}"
                : $"{role} works again from there{(projects.Count < 2 ? "" : projects.Count == 2 ? ", in both projects" : ", in every project")}."),
        ];
    }

    /// <summary>The heading before it is started.</summary>
    /// <param name="role">The agent's role.</param>
    /// <returns>For example <c>Move billing’s repository</c>.</returns>
    public static string Heading(string role) => $"Move {role}’s repository";

    /// <summary>Why a move can't be started, or null when it can: the broker's own rules (SPEC.md §10.2), said before the person presses.</summary>
    /// <param name="agent">The agent's row in the project in view.</param>
    /// <returns>The words.</returns>
    public static string? CannotStart(AgentRecord agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        var role = HistoryText.Neutralised(agent.Name.Role);
        var machine = HistoryText.Neutralised(agent.Name.Machine);

        return PersonSeat.Is(agent.Name) || Facilitation.Is(agent.Name) ? $"{role} has no repository to move."
            : agent.Status == AgentStatus.Retired ? $"{role} is retired in this project, so nothing here starts it. Reinstate it first."
            : agent.Turns?.Setup is { Kind: SetupProblemKind.FolderMissing } ? $"{role}’s folder has moved already. Run `{Command}` in the folder where it is now."
            : agent.Presence == AgentPresence.Stranded
                ? $"{machine} is not connected to Parley, so Parley can’t say when the folder is safe to move. Run `parley up` there first."
            : agent.NotStartedHere
                ? $"{machine} does not start {role} for this project. Start the move in a project it works in. If it has left this one for good, retire it here."
            : null;
    }

    /// <summary>The heading of a move that stands.</summary>
    /// <param name="move">The move.</param>
    /// <returns>For example <c>Moving billing’s repository</c>.</returns>
    public static string Title(RepositoryMove move)
    {
        ArgumentNullException.ThrowIfNull(move);

        return $"Moving {move.Role}’s repository";
    }

    /// <summary>The one thing to know now: whether the folder may be moved.</summary>
    /// <param name="move">The move.</param>
    /// <returns>The words.</returns>
    public static string Head(RepositoryMove move)
    {
        ArgumentNullException.ThrowIfNull(move);

        return move.Wait switch
        {
            MoveWait.Safe => "It is safe to move the folder now",
            MoveWait.Gone => "The folder has moved. Run one command there",
            _ => "Don’t move the folder yet",
        };
    }

    /// <summary>What it waits for, under <see cref="Head"/>: the words to stress, then the rest.</summary>
    /// <param name="move">The move.</param>
    /// <returns>The words.</returns>
    public static (string Strong, string Then) Why(RepositoryMove move)
    {
        ArgumentNullException.ThrowIfNull(move);

        var role = move.Role;
        var until = move.FrozenIn.Count == move.Projects.Count ? "" : " until you run the command or cancel";

        return move.Wait switch
        {
            MoveWait.Stopping => ("", move.InATurn
                ? $"{role} is finishing its turn. Parley does not cut it short, so this can take a while."
                : $"{role} is stopping."),
            MoveWait.OpenOutside => ($"Close your own session of {role} first.",
                $"It is open on {move.Machine}, and Parley did not start it, so Parley will not close it."),
            MoveWait.LeftRunning => ($"A process of {role} is still running on {move.Machine}.",
                $"Parley was restarted while it ran, so it can’t be asked to stop. End it with Kill process, on {role}’s page or in its menu."),
            MoveWait.NoNode => ($"{move.Machine} is not connected to Parley.",
                $"So Parley can’t tell whether {role} has stopped. Turn it on, or run `parley up` there."),
            MoveWait.NotEverywhere => ($"The move has not started in {RunnerHolds.Names(move.NotIn)}.",
                $"Work there could start {role} while you move the folder."),
            MoveWait.Unread => ($"{RunnerHolds.Names(move.Unread)} can’t be read just now.",
                $"So Parley can’t tell whether work there could start {role}."),
            MoveWait.Gone => ("", $"{move.From} is not there any more. {role} stays stopped{until}."),
            _ => ("", $"{role} has stopped, and it stays stopped{until}."),
        };
    }

    /// <summary>Since when it has waited, and what ends the wait; empty once it is safe.</summary>
    /// <param name="move">The move.</param>
    /// <param name="clock">Where the time is said.</param>
    /// <returns>The words.</returns>
    public static string Since(RepositoryMove move, PersonClock clock)
    {
        ArgumentNullException.ThrowIfNull(move);

        return CanMove(move) ? string.Empty
            : $"Waiting since {When(move.Started, clock)}. " + move.Wait switch
            {
                MoveWait.NotEverywhere => "This stays so until you start the move there too.",
                MoveWait.OpenOutside => "This changes by itself once the session is closed.",
                MoveWait.LeftRunning => "This changes by itself once that process has ended.",
                MoveWait.NoNode => $"This changes by itself once {move.Machine} is connected.",
                MoveWait.Unread => $"This changes by itself once {AgentFreezing.Named(move.Unread)} can be read. If that takes long, "
                    + (move.Unread.Contains(AgentFreezing.Unlisted, StringComparer.Ordinal)
                        ? "a project’s file on this computer may be damaged."
                        : "make sure that Parley’s broker is running there."),
                _ => "This changes by itself.",
            };
    }

    /// <summary>The three steps, as they stand.</summary>
    /// <param name="move">The move.</param>
    /// <param name="clock">Where a time is said.</param>
    /// <returns>The steps, in order.</returns>
    public static IReadOnlyList<MoveLine> Steps(RepositoryMove move, PersonClock clock)
    {
        ArgumentNullException.ThrowIfNull(move);

        var role = move.Role;
        var projects = AnyOf([.. move.Projects.Select(at => at.Project).Except(move.NotIn, StringComparer.Ordinal)]);
        var stop = $"Stop {role}";
        const string Folder = "Move the folder";
        const string Run = "Run one command in the new folder";

        if (!CanMove(move))
        {
            return
            [
                new(stop, "Now", move.Wait switch
                {
                    MoveWait.OpenOutside =>
                        $"On {move.Machine}, find the window where an AI coding tool, such as Claude Code, is open in {move.From}. Finish what you are doing there, then close it.",
                    MoveWait.Stopping when move.InATurn => $"Waiting for its turn to end. Nothing new can start it in {projects}. New messages are kept.",
                    MoveWait.Stopping => $"Waiting for it to stop. Nothing new can start it in {projects}. New messages are kept.",
                    _ => "Parley can’t say yet that it has stopped for good. New messages are kept.",
                }),
                new(Folder, "Next", "You are told here when it is safe."),
                new(Run, "Next", "The command is shown here when it is safe."),
            ];
        }

        var gone = move.Wait == MoveWait.Gone;
        var picksUp = move.Owes switch
        {
            0 => $"{role} works from there when the next message comes",
            1 => $"{role} picks up its 1 message there",
            var n => $"{role} picks up its {Number(n)} messages there",
        };

        return
        [
            new(stop, "Done", $"It {(move.Stopped is { } at ? $"stopped at {When(at, clock)}" : "has stopped")}. Nothing can start it in {projects}."),
            gone
                ? new(Folder, "Done", $"{move.From} is not there any more.")
                : new(Folder, "Now", $"Move {move.From} on {move.Machine} to where you want it. If the computer says it is in use, close any other program that has it open."),
            new(Run, gone ? "Now" : "Then", $"Open a terminal in the new folder and run this. {TheDot}", "in the new folder", Command,
                move.FrozenIn.Count > 0
                    ? $"That’s all. The move ends by itself. {StillFrozen(role, move.FrozenIn)}"
                    : $"That’s all. The move ends by itself, and {picksUp}."),
        ];
    }

    /// <summary>What to do about a folder that was copied, not moved; empty until the folder may be moved, and once it is gone.</summary>
    /// <param name="move">The move.</param>
    /// <returns>The words.</returns>
    public static string Copied(RepositoryMove move)
    {
        ArgumentNullException.ThrowIfNull(move);

        return move.Wait == MoveWait.Safe
            ? $"Did you copy the folder instead of moving it? Delete the old one, {move.From}, before you run the command."
            : string.Empty;
    }

    /// <summary>What cancelling does now.</summary>
    /// <param name="move">The move.</param>
    /// <returns>The words.</returns>
    public static string Cancelling(RepositoryMove move)
    {
        ArgumentNullException.ThrowIfNull(move);

        return CanMove(move)
            ? $"Changed your mind? If you already moved the folder, put it back in {move.From} first, then cancel."
            : $"Cancelling puts {move.Role} back as it was.";
    }

    /// <summary>That nothing has to stay open for it.</summary>
    /// <param name="move">The move.</param>
    /// <returns>The words.</returns>
    public static string Stays(RepositoryMove move)
    {
        ArgumentNullException.ThrowIfNull(move);

        return $"You can close this. The move stays as it is, even if {move.Machine} restarts.";
    }

    /// <summary>What a list says of the agent beside <see cref="State"/>.</summary>
    /// <param name="move">The move.</param>
    /// <returns>For example <c>don’t move its folder yet: waiting for its turn to end · owes 2</c>.</returns>
    public static string InALine(RepositoryMove move) => InALine(move, ": ");

    /// <summary>What the agent's own page says of its state.</summary>
    /// <param name="move">The move.</param>
    /// <returns>For example <c>moving: don’t move its folder yet, waiting for its turn to end · owes 2</c>.</returns>
    public static string OnItsPage(RepositoryMove move) => $"{State}: {InALine(move, ", ")}";

    private static string InALine(RepositoryMove move, string then)
    {
        ArgumentNullException.ThrowIfNull(move);

        var said = move.Wait switch
        {
            MoveWait.Safe => "safe to move its folder now",
            MoveWait.Gone => $"its folder has moved{then}run one command there",
            _ => $"don’t move its folder yet{then}" + move.Wait switch
            {
                MoveWait.Stopping => move.InATurn ? "waiting for its turn to end" : "waiting for it to stop",
                MoveWait.OpenOutside => "close your own session of it first",
                MoveWait.LeftRunning => "a process of it is still running",
                MoveWait.NoNode => $"{move.Machine} is not connected",
                MoveWait.NotEverywhere => $"the move has not started in {RunnerHolds.Names(move.NotIn)}",
                _ => $"{AgentFreezing.Named(move.Unread)} can’t be read just now",
            },
        };

        return said + (move.Owes > 0 ? $" · owes {Number(move.Owes)}" : string.Empty);
    }

    /// <summary>Whether the person has something to do, so every page says it; otherwise only the agent's own do.</summary>
    /// <param name="move">The move.</param>
    /// <returns>True when the folder may be moved, or only the person can bring that about.</returns>
    public static bool NeedsThePerson(RepositoryMove move)
    {
        ArgumentNullException.ThrowIfNull(move);

        return move.Wait is MoveWait.Safe or MoveWait.Gone or MoveWait.OpenOutside or MoveWait.LeftRunning or MoveWait.NotEverywhere;
    }

    /// <summary>Whether the folder may be moved, or has been.</summary>
    /// <param name="move">The move.</param>
    /// <returns>True when nothing holds it.</returns>
    public static bool CanMove(RepositoryMove move)
    {
        ArgumentNullException.ThrowIfNull(move);

        return move.Wait is MoveWait.Safe or MoveWait.Gone;
    }

    /// <summary>The banner's heading, on every page, while the person has something to do.</summary>
    /// <param name="move">The move.</param>
    /// <returns>For example <c>It is safe to move billing’s folder now</c>.</returns>
    public static string BannerTitle(RepositoryMove move)
    {
        ArgumentNullException.ThrowIfNull(move);

        return move.Wait switch
        {
            MoveWait.Safe => $"It is safe to move {move.Role}’s folder now",
            MoveWait.Gone => $"{move.Role}’s folder has moved",
            _ => $"Don’t move {move.Role}’s folder yet",
        };
    }

    /// <summary>The banner's line.</summary>
    /// <param name="move">The move.</param>
    /// <returns>The words.</returns>
    public static string BannerBody(RepositoryMove move)
    {
        ArgumentNullException.ThrowIfNull(move);

        var (strong, then) = Why(move);

        return move.Wait switch
        {
            MoveWait.Safe => $"{move.Role} has stopped. Move {move.From} on {move.Machine}, then run one command in the new folder.",
            MoveWait.Gone => $"Run one command in the new folder on {move.Machine}, and "
                + (move.FrozenIn.Count > 0 ? "the move ends." : $"{move.Role} works again."),
            _ => $"{strong} {then}".Trim(),
        };
    }

    /// <summary>What is said once it has ended in another folder: the words to stress, then the rest.</summary>
    /// <param name="moved">The move that ended.</param>
    /// <returns>The words.</returns>
    public static (string Strong, string Then) Done(RepositoryMoved moved)
    {
        ArgumentNullException.ThrowIfNull(moved);

        // Never said to work in a project where it is still frozen.
        var working = moved.Was.Projects.Select(at => at.Project).Except(moved.Was.FrozenIn, StringComparer.Ordinal).ToList();
        var where = working.Count > 0
            ? $"{moved.Was.Role} works from {moved.Folder} now, in {RunnerHolds.Names(working)}."
            : $"{moved.Was.Role}’s folder is {moved.Folder} now.";
        var waiting = moved.Was.Owes switch
        {
            _ when moved.Was.FrozenIn.Count > 0 => " " + StillFrozen(moved.Was.Role, moved.Was.FrozenIn),
            0 => "",
            1 => " It is picking up its 1 message.",
            var n => $" It is picking up its {Number(n)} messages.",
        };

        return ("The move is done.", where + waiting);
    }

    /// <summary>What is said once it has been started in every project.</summary>
    /// <param name="role">The agent's role.</param>
    /// <returns>The words.</returns>
    public static string Started(string role) => $"The move of {role}’s repository has started. Don’t move the folder until Parley says it is safe.";

    /// <summary>What is said of a move that is gone, when it is not known to have ended in another folder.</summary>
    /// <param name="role">The agent's role.</param>
    /// <returns>The words.</returns>
    public static string Over(string role) => $"The move of {role}’s repository is over.";

    /// <summary>What is said before one is started while a project can't be read.</summary>
    /// <param name="unread">The projects.</param>
    /// <returns>The words.</returns>
    public static string NotReached(IReadOnlyList<string> unread) =>
        $"{RunnerHolds.Names(unread)} can’t be read just now, so the move can’t start there. The folder is not safe to move until it has.";

    /// <summary>What is said once the person has cancelled.</summary>
    /// <param name="role">The agent's role.</param>
    /// <param name="outcome">What the cancel did.</param>
    /// <param name="was">The move as it last stood, or null when it is not known.</param>
    /// <returns>The words.</returns>
    public static string Cancelled(string role, RepositoryMoveOutcome outcome, RepositoryMove? was)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        var after = was is { FrozenIn.Count: > 0 } ? StillFrozen(role, was.FrozenIn)
            : was is { Wait: MoveWait.Gone } ? $"{role}’s folder is not where it was, so {role} can’t start. Put it back, or run `{Command}` in the folder where it is now."
            : $"{role} can start again.";

        return outcome.Complete && !outcome.Projects.Any(project => project.Changed) ? "Nothing was cancelled: the move had ended already."
            : outcome.Complete ? $"The move is cancelled. {after}"
            : outcome.Any ? $"The move is cancelled, but not everywhere, so {role} stays stopped there. {outcome.NotDone}"
            : $"The move was not cancelled. {outcome.NotDone}".TrimEnd();
    }

    /// <summary>What is said when a move could not be started anywhere, or not everywhere.</summary>
    /// <param name="outcome">What the start did.</param>
    /// <returns>The words, or null when it was started in every project.</returns>
    public static string? NotStarted(RepositoryMoveOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        return outcome.Complete ? null
            : outcome.Any ? $"The move has started, but not everywhere. {outcome.NotDone}"
            : outcome.Projects.Count == 0 ? "Nothing was started: no project that can be reached lists it."
            : $"The move was not started. {outcome.NotDone}";
    }

    /// <summary>A moment as a sentence says it: <c>09:14 today</c>, <c>14:20 on 29 Nov</c>, with the year when it is another.</summary>
    /// <param name="at">When.</param>
    /// <param name="clock">Where it is said.</param>
    /// <returns>The words.</returns>
    public static string When(DateTimeOffset at, PersonClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);

        var day = clock.DayOf(at);
        var today = clock.DayOf(DateTimeOffset.UtcNow);

        return LocalTime.ShortClock(at, clock)
            + (day == today ? " today"
                : " on " + (day.Year == today.Year ? LocalTime.DayMonth(at, clock) : LocalTime.DayMonthYear(at, clock)));
    }

    // Names the projects: one that was down when the person froze it has no freeze, and its work starts the agent.
    private static string StillFrozen(string role, IReadOnlyList<string> projects) =>
        $"You froze {role} in {RunnerHolds.Names(projects)} before the move, and it is still frozen there. It works there again once you unfreeze it.";

    private static string AnyOf(IReadOnlyList<string> projects) => projects.Count switch
    {
        0 => "any project",
        1 => projects[0],
        _ => string.Join(", ", projects.Take(projects.Count - 1)) + " or " + projects[^1],
    };

    private static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);
}
