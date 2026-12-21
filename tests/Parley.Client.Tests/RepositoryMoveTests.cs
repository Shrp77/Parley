using Parley.Client.Rendering;
using Parley.Client.Views;
using Parley.Core;
using Xunit;

namespace Parley.Client.Tests;

/// <summary>What a move of a repository waits for over every project, and what each surface says of it (SPEC.md §14, feature 067).</summary>
/// <remarks><b>Safe is the word that must not be wrong</b>: a person who reads it moves the folder.</remarks>
[Unit]
public sealed class RepositoryMoveTests
{
    private static readonly DateTimeOffset Now = new(2025, 12, 20, 9, 14, 0, TimeSpan.Zero);

    private static AgentRecord Agent(MoveStep? step, bool working = false, SetupProblem? setup = null, string folder = "C:/src/billing", string name = "billing@devbox") =>
        new(AgentName.Create(name), "mcp", AgentTier.Full, folder, null, null, false, AgentStatus.Active,
            Presence: AgentPresence.Startable,
            Turns: new TurnStanding(true, working ? Now : null, Now.AddHours(-1), true, 0, Setup: setup, SetupRight: setup is null),
            FrozenUtc: step is null ? null : Now,
            Move: step is { } at ? new AgentMove(Now, "C:/src/billing", at, at == MoveStep.Safe ? Now.AddMinutes(17) : null) : null);

    private static RepositoryMove One(string[] unread, params AgentRecord[] rows) => Assert.Single(RepositoryMove.Every(
        rows.Select((row, at) => ($"project{at}", (IReadOnlyList<AgentRecord>)[row], (IReadOnlyList<WaitingEdge>)
            [new WaitingEdge(AgentName.Create("orders@devbox"), row.Name, at + 1)])),
        unread));

    [Fact]
    public void It_is_safe_only_when_every_project_that_lists_the_agent_says_so()
    {
        Assert.Equal(MoveWait.Safe, One([], Agent(MoveStep.Safe), Agent(MoveStep.Safe)).Wait);

        Assert.Equal(MoveWait.Stopping, One([], Agent(MoveStep.Safe), Agent(MoveStep.Stopping)).Wait);
        Assert.Equal(MoveWait.OpenOutside, One([], Agent(MoveStep.Safe), Agent(MoveStep.OpenOutside)).Wait);
        Assert.Equal(MoveWait.LeftRunning, One([], Agent(MoveStep.Safe), Agent(MoveStep.LeftRunning)).Wait);
        Assert.Equal(MoveWait.NoNode, One([], Agent(MoveStep.Safe), Agent(MoveStep.NoNode)).Wait);
    }

    [Fact]
    public void A_project_the_move_never_started_in_or_that_cannot_be_read_keeps_it_from_being_safe()
    {
        var notIn = One([], Agent(MoveStep.Safe), Agent(null));

        Assert.Equal(MoveWait.NotEverywhere, notIn.Wait);
        Assert.Equal(["project1"], notIn.NotIn);

        // Nor is it said to be covered while the agent has yet to stop.
        Assert.Contains("start it in project0.", Moves.Steps(One([], Agent(MoveStep.Stopping), Agent(null)), PersonClock.Utc)[0].Text, StringComparison.Ordinal);
        Assert.Equal(MoveWait.Unread, One(["warehouse"], Agent(MoveStep.Safe)).Wait);
    }

    [Fact]
    public void A_project_whose_connected_machine_does_not_start_the_agent_is_no_part_of_the_move()
    {
        var left = Agent(null) with { NotStartedHere = true };
        var move = One([], left, Agent(MoveStep.Safe));

        Assert.Equal(MoveWait.Safe, move.Wait);
        Assert.Equal(["project1"], move.Projects.Select(at => at.Project));
        Assert.Contains("for this project", Moves.CannotStart(left), StringComparison.Ordinal);

        // Left out of nothing else: a move that stands nowhere but there is still shown.
        Assert.Equal(MoveWait.NoNode, One([], Agent(MoveStep.NoNode) with { NotStartedHere = true }).Wait);
    }

    [Fact]
    public void A_project_that_has_ended_its_part_already_is_not_said_to_have_never_started_it() =>
        Assert.Empty(One([], Agent(MoveStep.Safe), Agent(null, folder: "D:/work/billing")).NotIn);

    [Theory]
    [InlineData("C:/work\u3000files/billing")]
    [InlineData("C:/work\u00A0files/billing")]
    [InlineData("C:/work\u200Dfiles/billing")]
    public void A_folder_whose_name_a_screen_cannot_draw_is_still_the_folder_being_left(string folder)
    {
        // Review, lens 2 run 1 on 7271a279: the move's folder comes neutralised and was compared with the row's as it is, so a
        // project that never joined the move read as one that had ended it, and the folder as safe to move.
        var shown = SetupProblem.Create(SetupProblemKind.FolderMissing, folder).Path;
        var moving = Agent(MoveStep.Safe, folder: folder) with { Move = new AgentMove(Now, shown, MoveStep.Safe) };

        var move = One([], moving, Agent(null, folder: folder));

        Assert.NotEqual(folder, shown);
        Assert.Equal(MoveWait.NotEverywhere, move.Wait);
        Assert.Equal(["project1"], move.NotIn);
        Assert.Null(Ended(folder).MovedTo(move));
    }

    [Fact]
    public void A_folder_last_stored_by_a_project_whose_machine_is_not_connected_does_not_say_that_its_part_is_over()
    {
        var away = Agent(null, folder: "C:/old/billing") with { Presence = AgentPresence.Stranded };

        Assert.Equal(["project1"], One([], Agent(MoveStep.Safe), away).NotIn);
        Assert.Null(RepositoryMove.FolderNow(away));
    }

    [Fact]
    public void A_folder_named_in_another_case_is_not_said_to_be_another() =>
        Assert.Null(Ended("c:/SRC/Billing").MovedTo(One([], Agent(MoveStep.Safe))));

    private static RunnerRead Ended(string folder) => new([], new HashSet<string>(), Complete: true)
    {
        Folders = new Dictionary<string, string> { [RunnerReading.Working("project0", "billing@devbox")] = folder },
    };

    [Fact]
    public void A_folder_that_is_gone_is_said_to_have_moved_only_once_the_agent_has_stopped()
    {
        var missing = SetupProblem.Create(SetupProblemKind.FolderMissing, "C:/src/billing");

        Assert.Equal(MoveWait.Gone, One([], Agent(MoveStep.Safe, setup: missing)).Wait);
        Assert.Equal(MoveWait.Stopping, One([], Agent(MoveStep.Stopping, setup: missing)).Wait);
    }

    [Fact]
    public void Only_safe_and_gone_say_that_the_folder_may_be_moved_and_give_the_command()
    {
        foreach (var wait in Enum.GetValues<MoveWait>())
        {
            var move = One([], Agent(MoveStep.Safe)) with { Wait = wait, NotIn = ["warehouse"], Unread = ["warehouse"] };
            var may = wait is MoveWait.Safe or MoveWait.Gone;
            string[] said =
            [
                Moves.Head(move), Moves.BannerTitle(move), Moves.BannerBody(move), Moves.InALine(move), Moves.Cancelling(move),
                Moves.Why(move).Then, .. Moves.Steps(move, PersonClock.Utc).Select(step => step.Text),
            ];

            Assert.Equal(may, Moves.CanMove(move));
            Assert.Equal(!may, Moves.Head(move).StartsWith("Don’t", StringComparison.Ordinal));
            Assert.Equal(!may, Moves.InALine(move).StartsWith("don’t", StringComparison.Ordinal));
            Assert.Equal(!may, Moves.BannerTitle(move).StartsWith("Don’t", StringComparison.Ordinal));
            Assert.Equal(may, Moves.Steps(move, PersonClock.Utc).Any(step => step.Command is not null));
            Assert.All(said, words =>
            {
                Assert.NotEmpty(words);
                Assert.DoesNotContain("  ", words, StringComparison.Ordinal);
                Assert.DoesNotContain("..", words, StringComparison.Ordinal);
            });
        }
    }

    [Fact]
    public void Every_page_says_it_only_when_the_person_has_something_to_do()
    {
        var move = One([], Agent(MoveStep.Stopping, working: true));

        Assert.False(Moves.NeedsThePerson(move));
        Assert.False(Moves.NeedsThePerson(move with { Wait = MoveWait.Unread }));
        Assert.True(Moves.NeedsThePerson(move with { Wait = MoveWait.Safe }));
        Assert.True(Moves.NeedsThePerson(move with { Wait = MoveWait.OpenOutside }));
    }

    [Fact]
    public void The_steps_read_as_the_person_approved_them()
    {
        var move = One([], Agent(MoveStep.Safe), Agent(MoveStep.Safe));
        var steps = Moves.Steps(move, PersonClock.Utc);

        Assert.Equal(["Done", "Now", "Then"], steps.Select(step => step.Chip));
        Assert.Equal("It stopped at 09:31 on 20 Dec 2025. Nothing can start it in project0 or project1.", steps[0].Text);
        Assert.Equal(
            "Move C:/src/billing on devbox to where you want it. If the computer says it is in use, close any other program that has it open.",
            steps[1].Text);
        Assert.Equal("That’s all. The move ends by itself, and billing picks up its 2 messages there.", steps[2].After);
        Assert.Contains(steps[2].Strong, steps[2].Text, StringComparison.Ordinal);

        Assert.Equal(
            "don’t move its folder yet: waiting for its turn to end · owes 1",
            Moves.InALine(One([], Agent(MoveStep.Stopping, working: true))));
    }

    [Fact]
    public void An_agent_being_moved_heads_every_list_as_moving_and_never_as_frozen()
    {
        var agent = Agent(MoveStep.Safe);

        Assert.Equal($"{Activities.NotRunningMark} moving", Activities.Now(agent, Now).Words);
        Assert.True(Activities.Now(Agent(MoveStep.Stopping, working: true), Now).Working);

        var working = Assert.Single(WorkNow.Stalled(
            [new WorkInput("shop", [agent], [], null, [new WaitingEdge(AgentName.Create("orders@devbox"), agent.Name, 1)])], Now));

        Assert.Equal("its repository is being moved", working.Stalled!.Reason);
        Assert.False(working.Stalled.Alarm);
        Assert.True(working.Offers.Moving);
        Assert.Null(working.Offers.Start);
    }

    [Theory]
    [InlineData(AgentStatus.Retired, AgentPresence.Startable, "retired")]
    [InlineData(AgentStatus.Active, AgentPresence.Stranded, "is not connected")]
    public void Why_one_cannot_start_is_said_before_the_person_presses(AgentStatus status, AgentPresence presence, string why)
    {
        Assert.Null(Moves.CannotStart(Agent(null)));
        Assert.Contains(why, Moves.CannotStart(Agent(null) with { Status = status, Presence = presence })!, StringComparison.Ordinal);
        Assert.Contains(
            "parley enroll .",
            Moves.CannotStart(Agent(null, setup: SetupProblem.Create(SetupProblemKind.FolderMissing, "C:/src/billing")))!,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_read_that_left_a_project_out_never_keeps_a_move_as_safe()
    {
        var shown = One([], Agent(MoveStep.Safe));
        var read = new RunnerRead([], new HashSet<string>(), Complete: false) { Unread = ["project0"] };

        var kept = Assert.Single(RunnerReading.KeptMoves(read, [shown]));

        Assert.Equal(MoveWait.Unread, kept.Wait);
        Assert.Equal(["project0"], kept.Unread);
        Assert.Empty(RunnerReading.KeptMoves(read with { Complete = true }, [shown]));
    }

    [Fact]
    public void A_move_that_is_over_is_not_kept_because_another_project_is_down()
    {
        // Review, lens 1 run 3 on 1012f55b: a project that does not list the agent was down, so a move cancelled or finished was drawn on,
        // and its agent could not be started, until that one came back.
        var shown = One([], Agent(MoveStep.Safe), Agent(MoveStep.Safe));
        var read = new RunnerRead([], new HashSet<string>(), Complete: false) { Unread = ["elsewhere"] };

        Assert.Empty(RunnerReading.KeptMoves(read, [shown]));

        // One of its own is down: it may stand there still, unless the agent is known to be in another folder.
        Assert.Single(RunnerReading.KeptMoves(read with { Unread = ["project1"] }, [shown]));
        Assert.Empty(RunnerReading.KeptMoves(Ended("D:/work/billing") with { Complete = false, Unread = ["project1"] }, [shown]));

        // Named by another project while its first is down: one move, not two, and it stands in both.
        var renamed = shown with { Name = AgentName.Create("invoices@devbox"), Projects = [shown.Projects[1]], Unread = ["project0"] };
        var kept = Assert.Single(RunnerReading.KeptMoves(read with { Unread = ["project0"], Moves = [renamed] }, [shown]));
        Assert.Equal(renamed.Name, kept.Name);
        Assert.Equal([shown.Projects[1], shown.Projects[0]], kept.Projects);
    }

    [Fact]
    public void A_wait_that_only_the_person_ends_is_never_said_to_change_by_itself()
    {
        // Review, lens 3 run 15 on 08fed748: not started in one project, the steps said to wait for what never comes.
        static string Since(RepositoryMove move) => Moves.Since(move, PersonClock.Utc);

        Assert.EndsWith("This stays so until you start the move there too.", Since(One([], Agent(MoveStep.Safe), Agent(null))), StringComparison.Ordinal);
        Assert.EndsWith("by itself once the session is closed.", Since(One([], Agent(MoveStep.OpenOutside))), StringComparison.Ordinal);
        Assert.EndsWith("by itself once that process has ended.", Since(One([], Agent(MoveStep.LeftRunning))), StringComparison.Ordinal);
        Assert.EndsWith("by itself once devbox is connected.", Since(One([], Agent(MoveStep.NoNode))), StringComparison.Ordinal);
        Assert.EndsWith(
            "by itself once alpha can be read. If that takes long, make sure that Parley’s broker is running there.",
            Since(One(["alpha"], Agent(MoveStep.Safe))), StringComparison.Ordinal);
        Assert.EndsWith(
            "by itself once a project can be read. If that takes long, a project’s file on this computer may be damaged.",
            Since(One([AgentFreezing.Unlisted], Agent(MoveStep.Safe))), StringComparison.Ordinal);
        Assert.EndsWith("This changes by itself.", Since(One([], Agent(MoveStep.Stopping))), StringComparison.Ordinal);
        Assert.Empty(Since(One([], Agent(MoveStep.Safe))));
    }

    [Fact]
    public void A_project_the_move_never_started_in_never_keeps_it_and_stays_named_while_it_is_down()
    {
        // Review, lens 1 run 13 on 254f827d: cancelled while that project was down, the move was drawn on and the agent could not be started.
        var shown = One([], Agent(MoveStep.Stopping), Agent(null));
        var read = new RunnerRead([], new HashSet<string>(), Complete: false) { Unread = ["project1"] };

        var standing = Assert.Single(RunnerReading.KeptMoves(read with { Moves = [One(["project1"], Agent(MoveStep.Stopping))] }, [shown]));
        Assert.Equal(["project1"], standing.NotIn);
        Assert.Equal(shown.Projects, standing.Projects);
        Assert.Contains("Nothing new can start it in project0.", Moves.Steps(standing, PersonClock.Utc)[0].Text, StringComparison.Ordinal);

        Assert.Empty(RunnerReading.KeptMoves(read, [standing]));
        Assert.Empty(RunnerReading.KeptMoves(read, [shown]));
    }

    [Fact]
    public void A_project_that_could_not_be_listed_keeps_a_move_that_may_stand_there_and_one_taken_off_the_machine_does_not()
    {
        // Review, lens 2 run 4 on fa026562: a project whose file is half written was left out of the list, and so counted as read.
        var shown = One([], Agent(MoveStep.Safe), Agent(MoveStep.Safe));
        var read = new RunnerRead([], new HashSet<string>(), Complete: false) { Unread = [AgentFreezing.Unlisted], Listed = ["project0"] };

        Assert.Equal(MoveWait.Unread, Assert.Single(RunnerReading.KeptMoves(read, [shown])).Wait);
        Assert.Empty(RunnerReading.KeptMoves(read with { Listed = ["project0", "project1"] }, [shown]));
        Assert.Empty(RunnerReading.KeptMoves(read with { Unread = ["elsewhere"] }, [shown]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_agent_the_person_had_frozen_before_is_never_said_to_work_again(bool frozen)
    {
        // Review, lens 3 run 4 on fa026562.
        const string Still = "You froze billing in project1 before the move, and it is still frozen there. It works there again once you unfreeze it.";
        var there = Agent(MoveStep.Safe);
        var move = One([], Agent(MoveStep.Safe), there with { Move = there.Move! with { StaysFrozen = frozen } });
        var done = new RepositoryMoveOutcome(move.Name, [new MovedIn("project0", true, null)]);
        string[] said =
        [
            Moves.Done(new RepositoryMoved(move, "D:/work/billing")).Then,
            Moves.Cancelled(move.Role, done, move),
            Moves.Steps(move, PersonClock.Utc)[2].After,
            Moves.Before(move.Role, ["project0", "project1"], working: false, move.FrozenIn)[3].Then,
        ];

        Assert.Equal(frozen ? ["project1"] : [], move.FrozenIn);
        Assert.All(said, words => Assert.Equal(frozen, words.EndsWith(Still, StringComparison.Ordinal)));
        Assert.All(
            [Moves.Why(move).Then, Moves.Why(move with { Wait = MoveWait.Gone }).Then],
            words => Assert.Contains("until you run the command", words, StringComparison.Ordinal));
        Assert.DoesNotContain("until", Moves.Why(move with { FrozenIn = ["project0", "project1"] }).Then, StringComparison.Ordinal);

        // It works where it was not frozen, and only there.
        Assert.StartsWith(
            frozen ? "billing works from D:/work/billing now, in project0. You froze" : "billing works from D:/work/billing now, in project0 and project1.",
            said[0], StringComparison.Ordinal);
        Assert.Equal(
            "Nothing was cancelled: the move had ended already.",
            Moves.Cancelled(move.Role, new RepositoryMoveOutcome(move.Name, [new MovedIn("project0", false, null)]), move with { Wait = MoveWait.Gone }));
        Assert.Contains("can’t start", Moves.Cancelled(move.Role, done, move with { Wait = MoveWait.Gone, FrozenIn = [] }), StringComparison.Ordinal);
        Assert.Equal(!frozen, Moves.BannerBody(move with { Wait = MoveWait.Gone }).Contains("works again", StringComparison.Ordinal));

        // One whose part ended before the others' has no move any more, and is frozen on its row.
        Assert.Equal(
            ["project1"], One([], Agent(MoveStep.Safe), Agent(null, folder: "D:/work/billing") with { FrozenUtc = Now }).FrozenIn);
    }

    [Fact]
    public void A_banner_kept_for_one_agent_says_nothing_of_another_that_was_put_right()
    {
        // Review, lens 1 run 6 on eb61fef2: "Parley looks for orders in C:/src/billing", and since when billing's was missing.
        AgentRecord Missing(string name, string folder, int hour) => Agent(null, name: name, folder: folder, setup: SetupProblem.Create(
            SetupProblemKind.FolderMissing, folder) with { Since = new DateTimeOffset(2025, 12, 20, hour, 0, 0, TimeSpan.Zero) });

        var shown = SetupHolds.From(
        [
            ("shop", [Missing("billing@devbox", "C:/src/billing", 9)], []),
            ("warehouse", [Missing("orders@devbox", "E:/code/orders", 11)], []),
        ]);
        Assert.Equal(2, Assert.Single(shown).Agents.Count);

        var read = new RunnerRead([], new HashSet<string> { RunnerReading.SetUp("shop", "billing@devbox") }, Complete: false)
        {
            Unread = ["warehouse"], Listed = ["shop", "warehouse"],
        };
        var kept = Assert.Single(RunnerReading.Kept(read, shown));

        Assert.Equal(Assert.Single(SetupHolds.From([("warehouse", [Missing("orders@devbox", "E:/code/orders", 11)], [])])).Body(PersonClock.Utc),
            kept.Body(PersonClock.Utc));
        Assert.Contains("E:/code/orders", kept.Why, StringComparison.Ordinal);

        // Nor is it kept beside the reason it has now in a project that was read.
        var now = new RunnerRead(
            SetupHolds.From([("shop", [Agent(null, name: "orders@devbox", setup: SetupProblem.Create(SetupProblemKind.OldFormat, "E:/code/orders"))], [])]),
            new HashSet<string>(), Complete: false) { Unread = ["warehouse"], Listed = ["shop", "warehouse"] };
        var both = SetupHolds.From(
        [
            ("shop", [Missing("orders@devbox", "E:/code/orders", 11)], []),
            ("warehouse", [Missing("orders@devbox", "E:/code/orders", 11)], []),
        ]);

        Assert.Equal(SetupProblemKind.OldFormat, Assert.IsType<SetupHold>(Assert.Single(RunnerReading.Kept(now, both))).Kind);
    }

    [Fact]
    public void A_move_that_has_gone_ended_in_a_new_folder_or_was_cancelled()
    {
        var move = One([], Agent(MoveStep.Safe));

        Assert.Equal("D:/work/billing", Ended("D:/work/billing").MovedTo(move));
        Assert.Null(Ended("C:/src/billing").MovedTo(move));
        Assert.Equal(
            "billing works from D:/work/billing now, in project0. It is picking up its 1 message.",
            Moves.Done(new RepositoryMoved(move, "D:/work/billing")).Then);
    }
}
