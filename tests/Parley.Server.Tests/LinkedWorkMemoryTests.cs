using Parley.Core;
using Xunit;

namespace Parley.Server.Tests;

/// <summary>An agent is still at work on what a helper was for until the turn that reads its result has ended (FR-001(c), SPEC.md §11.6).</summary>
/// <remarks>Every case is an order of events. Nothing here waits: the times are the test's own.</remarks>
[Unit]
public sealed class LinkedWorkMemoryTests
{
    private static readonly AgentName Orders = AgentName.Create("orders@m1");
    private static readonly DateTimeOffset Noon = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly TaskLink Eight = BackgroundTaskText.Link("exchange #8")!;
    private static readonly TaskLink Nine = BackgroundTaskText.Link("exchange #9")!;

    private readonly LinkedWorkMemory _memory = new();

    private static DateTimeOffset At(int minute) => Noon.AddMinutes(minute);

    /// <summary>The node's list at a minute, which is also the report's number.</summary>
    private void Listed(int minute, DateTimeOffset? turn, params (string, TaskLink?)[] running) =>
        _memory.Listed(Orders, running, minute, turn, turnOver: false, At(minute));

    private void TurnOver(int minute, params (string, TaskLink?)[] running) =>
        _memory.Listed(Orders, running, minute, null, turnOver: true, At(minute));

    private IReadOnlyList<LinkedWork> Ended(bool alive = true) => _memory.Ended(Orders, alive);

    private void StillAtWork(TaskLink on) => Assert.Contains(Ended(), work => work.Link == on && work.Stopped is null);

    private void StoppedAt(int minute, TaskLink on, int began = 0) => Assert.Equal(new LinkedWork(on, At(began), At(minute)), Assert.Single(Ended()));

    [Fact]
    public void A_task_that_ends_while_the_turn_runs_is_over_with_that_turn()
    {
        Listed(0, turn: At(-1), ("a", Eight));
        Assert.Empty(Ended());

        Listed(5, turn: At(-1));
        StillAtWork(Eight);

        _memory.TurnEnded(Orders, At(-1), At(6), latest: true);
        StoppedAt(6, Eight);
    }

    [Fact]
    public void A_task_that_ends_between_turns_is_over_with_the_turn_that_starts_next()
    {
        Listed(0, null, ("a", Eight));
        Listed(5, null);
        StillAtWork(Eight);

        _memory.TurnStarted(Orders, At(6));
        StillAtWork(Eight);

        // The end of the turn before, told late, is not the end of the one that reads it.
        _memory.TurnEnded(Orders, At(-3), At(-1), latest: true);
        StillAtWork(Eight);

        _memory.TurnEnded(Orders, At(6), At(8), latest: true);
        StoppedAt(8, Eight);
    }

    [Fact]
    public void With_no_turn_told_here_it_is_over_when_the_node_next_says_the_agent_is_idle()
    {
        // Another project asked for the turn, so only the node's word that it ended reaches this broker.
        Listed(0, null, ("a", Eight));
        Listed(5, null);
        StillAtWork(Eight);

        TurnOver(9);
        StoppedAt(9, Eight);
    }

    [Fact]
    public void A_task_the_idle_report_is_the_first_to_leave_out_waits_for_the_next_turn()
    {
        Listed(0, null, ("a", Eight), ("b", Nine));
        Listed(4, null, ("b", Nine));
        TurnOver(6);

        Assert.Equal(At(6), Assert.Single(Ended(), work => work.Link == Eight).Stopped);
        StillAtWork(Nine);
    }

    [Fact]
    public void An_idle_report_does_not_end_what_a_turn_known_here_still_reads()
    {
        Listed(0, null, ("a", Eight));
        Listed(5, null);
        _memory.TurnStarted(Orders, At(6));

        TurnOver(7);
        StillAtWork(Eight);
    }

    [Fact]
    public void A_task_that_starts_meanwhile_changes_nothing_for_the_one_that_ended()
    {
        Listed(0, turn: At(-1), ("a", Eight));
        Listed(3, turn: At(-1), ("b", Nine));
        StillAtWork(Eight);

        _memory.TurnEnded(Orders, At(-1), At(4), latest: true);

        // The one that runs on is on the row as a running task, and only the other has stopped.
        StoppedAt(4, Eight);
    }

    [Fact]
    public void A_new_task_for_the_same_request_keeps_its_own_beginning()
    {
        Listed(0, turn: At(-1), ("a", Eight));
        Listed(3, turn: At(-1), ("b", Eight));
        _memory.TurnEnded(Orders, At(-1), At(4), latest: true);
        StoppedAt(4, Eight);

        Listed(7, null);
        _memory.TurnStarted(Orders, At(8));
        _memory.TurnEnded(Orders, At(8), At(9), latest: true);

        StoppedAt(9, Eight, began: 3);
    }

    [Fact]
    public void Two_helpers_read_in_one_turn_are_one_piece_of_work_from_when_the_first_began()
    {
        Listed(0, null, ("a", Eight));
        Listed(2, null, ("a", Eight), ("b", Eight));
        Listed(5, turn: At(1));
        _memory.TurnEnded(Orders, At(1), At(6), latest: true);

        StoppedAt(6, Eight);
    }

    [Fact]
    public void An_end_that_comes_late_or_twice_ends_nothing_that_waits_for_the_next_turn()
    {
        _memory.TurnStarted(Orders, At(-5));
        Listed(0, null, ("a", Eight));
        Listed(5, null);

        // Of a turn before one whose end was already heard.
        _memory.TurnEnded(Orders, At(-5), At(-2), latest: false);
        StillAtWork(Eight);

        // A turn whose beginning was never heard does read it.
        _memory.TurnEnded(Orders, At(6), At(7), latest: true);
        StoppedAt(7, Eight);
    }

    [Fact]
    public void A_link_said_or_changed_while_it_runs_is_the_one_kept()
    {
        Listed(0, null, ("a", null));
        _memory.Described(Orders, "a", Nine);
        _memory.Described(Orders, "a", Eight);
        _memory.Described(Orders, "unlisted", Nine);
        Listed(5, null);

        Assert.Equal([Eight], Ended().Select(work => work.Link));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("file:notes.md")]
    public void Work_that_names_no_exchange_and_no_conversation_is_not_kept(string? link)
    {
        Listed(0, null, ("a", link is null ? null : BackgroundTaskText.Link(link)));
        Listed(5, null);

        Assert.Empty(Ended());
    }

    [Fact]
    public void When_its_last_session_goes_what_ran_and_what_was_unread_stopped_then()
    {
        Listed(0, null, ("a", Eight), ("b", Nine));
        Listed(3, null, ("b", Nine));
        _memory.Detached(Orders, At(4));

        Assert.Equal([(Eight, At(4)), (Nine, At(4))], Ended(alive: false).Select(work => (work.Link, work.Stopped!.Value)));

        // It is only read so while it is gone: the same process attached again goes on where it was.
        StillAtWork(Eight);
    }

    [Fact]
    public void A_turn_that_ended_after_the_session_went_says_when_it_stopped()
    {
        Listed(0, turn: At(-1), ("a", Eight));
        _memory.Detached(Orders, At(4));
        _memory.TurnEnded(Orders, At(-1), At(6), latest: true);

        Assert.Equal(At(6), Assert.Single(Ended(alive: false)).Stopped);
    }

    [Fact]
    public void A_new_process_carries_nothing_on_and_the_same_one_announced_again_does()
    {
        _memory.Launched(Orders, "t-1", attached: false, reported: false, Noon);
        Listed(0, null, ("a", Eight));
        _memory.Launched(Orders, "t-1", attached: true, reported: true, At(1));
        Listed(3, null, ("a", Eight), ("b", Nine));
        Listed(4, null, ("b", Nine));
        StillAtWork(Eight);

        _memory.Detached(Orders, At(5));
        _memory.Launched(Orders, "t-2", attached: false, reported: false, At(9));

        Assert.Equal([(Eight, At(5)), (Nine, At(5))], Ended().Select(work => (work.Link, work.Stopped!.Value)));
    }

    [Fact]
    public void What_the_new_process_was_already_said_to_run_goes_on()
    {
        _memory.Launched(Orders, "t-1", attached: true, reported: false, Noon);
        Listed(2, null, ("a", Eight));
        _memory.Launched(Orders, "t-2", attached: true, reported: true, At(3));

        Assert.Empty(Ended());

        Listed(4, null);
        StillAtWork(Eight);
    }

    [Fact]
    public void After_its_node_left_nothing_is_claimed_for_what_ended_meanwhile()
    {
        Listed(0, null, ("a", Eight), ("b", Nine));
        Listed(3, null, ("b", Nine));
        _memory.NodeLeft("m1");

        Assert.Empty(Ended());
        Assert.Empty(Ended(alive: false));

        // Rejoined: the helper that is gone ended while nobody listened, and turns may have followed.
        Listed(9, null);
        Assert.Empty(Ended());
    }

    [Fact]
    public void Of_an_agent_that_had_gone_nothing_is_claimed_either_once_its_node_left()
    {
        Listed(0, null, ("a", Eight));
        _memory.Detached(Orders, At(2));
        _memory.NodeLeft("m1");

        Assert.Empty(Ended(alive: false));
    }

    [Fact]
    public void The_first_turn_after_it_ended_is_the_one_that_reads_it_though_another_began_since()
    {
        Listed(0, null, ("a", Eight));
        Listed(5, null);
        _memory.TurnStarted(Orders, At(6));
        _memory.TurnStarted(Orders, At(10));

        _memory.TurnEnded(Orders, At(6), At(8), latest: false);
        StoppedAt(8, Eight);
    }

    [Fact]
    public void Another_machines_node_leaves_it_alone()
    {
        Listed(0, null, ("a", Eight));
        Listed(3, null);
        _memory.NodeLeft("m2");

        StillAtWork(Eight);
    }

    [Fact]
    public void A_new_name_keeps_it_and_a_purge_does_not()
    {
        var renamed = AgentName.Create("sales@m1");

        Listed(0, null, ("a", Eight));
        Listed(3, null);
        _memory.Renamed(Orders, renamed);

        Assert.Empty(Ended());
        Assert.Single(_memory.Ended(renamed, alive: true));

        _memory.Forget(renamed);
        Assert.Empty(_memory.Ended(renamed, alive: true));
    }

    [Fact]
    public void It_is_bounded_and_the_oldest_goes_first()
    {
        for (var i = 0; i < LinkedWork.MostUnread + 30; i++)
        {
            Listed(i * 2, null, ($"t{i}", BackgroundTaskText.Link($"exchange #{i + 1}")));
            Listed((i * 2) + 1, null);
        }

        Assert.Equal(LinkedWork.MostUnread, Ended().Count);
        Assert.Equal("31", Ended()[0].Link.Target);

        _memory.TurnEnded(Orders, At(500), At(501), latest: true);

        Assert.Equal(LinkedWork.MostStopped, Ended().Count);
        Assert.Equal("80", Ended()[^1].Link.Target);
    }
}
