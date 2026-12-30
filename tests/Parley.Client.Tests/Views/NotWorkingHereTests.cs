using Parley.Client.Rendering;
using Parley.Client.Views;
using Parley.Core;
using Xunit;

namespace Parley.Client.Tests.Views;

/// <summary>Which agents a conversation says are not working, and what it offers (feature 059).</summary>
[Unit]
public sealed class NotWorkingHereTests
{
    private static readonly AgentName Me = AgentName.Create("human-user@alpha");
    private static readonly AgentName Billing = AgentName.Create("billing@server-b");
    private static readonly AgentName Orders = AgentName.Create("orders@server-b");
    private static readonly AgentIdentity Identity = AgentIdentity.Mint();
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 10, 17, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Read = Now.AddMinutes(-16);
    private static readonly TurnStanding Ended = new(true, null, Now.AddMinutes(-10), true, 0);
    private static readonly WaitingEdge Owed = new(Me, Billing, 1);

    private static AgentRecord Row(
        TurnStanding? turns, AgentPresence presence = AgentPresence.Running, string name = "billing@server-b",
        bool outside = false, bool left = false, bool held = false) =>
        new(AgentName.Create(name), "mcp", AgentTier.Pull, null, null, null, true, AgentStatus.Active, Presence: presence, Turns: turns,
            OpenOutside: outside, Identity: Identity, Unsupervised: left, HeldUtc: held ? Now.AddHours(-1) : null);

    private static Message Sent(long id, long exchange, AgentName from, AgentName to, DateTimeOffset? delivered) =>
        new(id, exchange, MessageType.Request, from, to, "", """{"ask":"Pay refunds as store credit."}""", "refunds", Read.AddMinutes(-1), delivered);

    private static ConversationExport Conversation(DateTimeOffset? delivered, params (long Id, AgentName From, AgentName To, string? Group)[] more) =>
        new(
            [Sent(1, 1, Me, Billing, delivered), .. more.Select(m => Sent(m.Id, m.Id, m.From, m.To, null))],
            [
                new ExchangeSnapshot(1, ExchangeState.Open, Read, null),
                .. more.Select(m => new ExchangeSnapshot(m.Id, ExchangeState.Open, Read, null, RequestGroup: m.Group)),
            ],
            null);

    private static RowsEverywhere Alone(AgentRecord row) => new([row], [new ProjectRows("alpha", [row])], false);

    private static IReadOnlyList<NotWorkingHere> Said(
        RowsEverywhere rows, ConversationExport? export = null, params WaitingEdge[] more) =>
        NotWorkingHere.Of(export ?? Conversation(Read), [Owed, .. more], Me, "alpha", rows, Now);

    [Fact]
    public void An_agent_that_read_the_message_and_ended_its_turn_is_said_with_when_and_can_be_started()
    {
        var said = Assert.Single(Said(Alone(Row(Ended))));

        Assert.Equal(RestReason.Stopped, said.Reason);
        Assert.Equal(new ActIn("alpha", "billing@server-b"), said.Start);
        Assert.Equal("billing@server-b has stopped, and still has work to do here.", said.Head());
        Assert.Equal("It read this at 10:01 and still owes you an answer.", said.Why(Now, clock: PersonClock.Utc));
    }

    [Fact]
    public void One_its_runner_holds_is_not_offered_a_start_and_is_told_what_moves_it()
    {
        var limited = Ended with
        {
            Problem = RunnerProblem.Create(RunnerProblemKind.UsageLimit, "limit", Now.AddHours(2), Now, Now.AddMinutes(-9)),
        };
        var said = Assert.Single(Said(Alone(Row(limited))));

        Assert.Equal(RestReason.Runner, said.Reason);
        Assert.Null(said.Start);
        Assert.Equal("billing@server-b is not working, and can’t be started now.", said.Head());
        var why = said.Why(Now, clock: PersonClock.Utc);

        Assert.StartsWith("Claude can’t take its turns here: Claude's usage limit reached, resets at ", why, StringComparison.Ordinal);
        Assert.EndsWith(
            "12:17. The banner at the top says what to do, and Parley starts it again by itself once Claude works. "
            + "It read this at 10:01 and still owes you an answer.",
            why,
            StringComparison.Ordinal);
    }

    [Fact]
    public void One_that_is_not_set_up_is_said_before_it_reads_anything_and_no_start_is_offered()
    {
        var row = Row(Ended with { Setup = SetupProblem.Create(SetupProblemKind.OldFormat, "C:/src/billing/.mcp.json") }, AgentPresence.Startable);
        var unread = Conversation(null);
        var said = Assert.Single(Said(Alone(row), unread));

        Assert.Equal(RestReason.Setup, said.Reason);
        Assert.Null(said.Start);
        Assert.Equal("billing@server-b is not working: its setup is out of date.", said.Head());
        Assert.Equal(
            "Starting it can’t help until that is fixed. One command on server-b fixes it and starts billing. "
            + "It has not collected your message yet. It is kept.",
            said.Why(Now, clock: PersonClock.Utc));
        Assert.True(NotWorkingHere.Possible(unread, [Owed], Me, [row]));
        Assert.False(NotWorkingHere.Possible(unread, [Owed], Me, [Row(Ended)]));

        // One that had read it says when, and one attached somewhere works.
        Assert.Contains("It read this at 10:01 and still owes you an answer.", Assert.Single(Said(Alone(row))).Why(Now, clock: PersonClock.Utc), StringComparison.Ordinal);
        Assert.Empty(Said(new RowsEverywhere([row], [new ProjectRows("alpha", [row]), new ProjectRows("beta", [Row(Ended)])], false), unread));
    }

    [Fact]
    public void One_that_waits_for_memory_is_never_said_to_have_stopped_and_may_be_started_anyway()
    {
        var wait = new MemoryWait(Now.AddMinutes(-57), 2L << 30, 8L << 30);
        var row = Row(Ended with { Memory = wait }, AgentPresence.Startable);
        var unread = Conversation(null);
        var said = Assert.Single(Said(Alone(row), unread));

        Assert.Equal(RestReason.Memory, said.Reason);
        Assert.Equal(new ActIn("alpha", "billing@server-b"), said.Start);
        Assert.Equal("billing is waiting for memory since 09:20.", said.Head(Now, "billing", now: Now, clock: PersonClock.Utc));
        Assert.Equal("2.0 GB is left for new work and it needs 8.0 GB. Parley starts it by itself when there is room.", said.Why(Now, Now, clock: PersonClock.Utc));
        Assert.True(NotWorkingHere.Possible(unread, [Owed], Me, [row]));

        // Nothing calls it stopped, idle or not working.
        Assert.StartsWith(Activities.RunningMark + " waiting for memory since", Activities.Now(row, Now).Words, StringComparison.Ordinal);
        Assert.Equal("1 agent is waiting for memory", WorkHere.AgentsSay(WorkHere.Of("prices", unread, [Owed], new Dictionary<AgentName, Activity>(), [said], [row])).ToString());

        // The other day is said with its day; and it is let through in the project that asked for the work.
        Assert.Equal("waiting for memory since 13 Dec at 09:20", MemoryHolds.State(wait with { Since = wait.Since.AddDays(-1) }, Now, PersonClock.Utc));
        Assert.Equal(new ActIn("beta", "billing@server-b"), Assert.Single(Said(new RowsEverywhere(
            [Row(Ended)], [new ProjectRows("alpha", [Row(Ended)]), new ProjectRows("beta", [row])], false), unread)).Start);

        // One a person opened has a command that waits: its lists say so, and no notice promises that Parley starts it.
        var opened = row with { OpenOutside = true, Presence = AgentPresence.Running, Turns = TurnStanding.Unreported with { Memory = wait } };
        Assert.StartsWith(Activities.OutsideMark + " waiting for memory since", Activities.Now(opened, Now).Words, StringComparison.Ordinal);
        Assert.DoesNotContain(Said(Alone(opened)), entry => entry.Reason == RestReason.Memory);

        // Nor beside its own process, which is as stopped as it would be without that command.
        var beside = Row(Ended with { Memory = wait with { Opened = true } });
        Assert.Equal(RestReason.Stopped, Assert.Single(Said(Alone(beside))).Reason);
        Assert.Null(MemoryHolds.HeldBy(beside));
        Assert.NotNull(MemoryHolds.AnyFor(beside));

        // Letting that command through moves nothing the agent owes, so where a start is offered it is offered that instead.
        var offers = Assert.NotNull(WorkNow.AtRest([("alpha", beside)], "alpha", [], false, Now)).Offers;
        Assert.Null(offers.Anyway);
        Assert.NotNull(offers.Turn);
        Assert.Equal(Activities.Now(Row(Ended), Now), Activities.Now(beside, Now));

        // Background work of its own is said as ever, and it has not stopped.
        var busy = Row(Ended with { BackgroundTasks = 2, Memory = wait with { Opened = true } });
        Assert.Empty(Said(Alone(busy)));
        Assert.Equal(Activities.Now(Row(Ended with { BackgroundTasks = 2 }), Now), Activities.Now(busy, Now));

        // At work or held says that instead.
        Assert.Null(MemoryHolds.HeldBy(row with { Turns = row.Turns! with { RunningSince = Now } }));
        Assert.Null(MemoryHolds.HeldBy(row with { HeldUtc = Now }));
    }

    [Fact]
    public void One_that_nothing_runs_is_said_too()
    {
        var said = Assert.Single(Said(Alone(Row(null, AgentPresence.Startable))));

        Assert.Equal(RestReason.Stopped, said.Reason);
        Assert.NotNull(said.Start);
    }

    [Fact]
    public void Nothing_is_said_before_it_reads_the_message_or_while_it_works()
    {
        Assert.Empty(Said(Alone(Row(Ended)), Conversation(null)));
        Assert.Empty(Said(Alone(Row(Ended with { RunningSince = Now.AddMinutes(-1) }))));
        Assert.Empty(Said(Alone(Row(Ended with { BackgroundTasks = 1 }))));
    }

    [Fact]
    public void Nothing_is_said_where_it_is_not_known_whether_it_works()
    {
        Assert.Empty(Said(Alone(Row(Ended, outside: true))));
        Assert.Empty(Said(Alone(Row(Ended, outside: true, left: true))));
        Assert.Empty(Said(Alone(Row(TurnStanding.Unreported))));
    }

    [Fact]
    public void Nothing_is_said_between_two_turns_or_as_it_reads()
    {
        Assert.Empty(Said(Alone(Row(Ended with { LastEnded = Now.AddSeconds(-9) }))));
        Assert.Empty(Said(Alone(Row(Ended)), Conversation(Now.AddSeconds(-9))));
        Assert.Single(Said(Alone(Row(Ended with { LastEnded = Now.AddSeconds(-10) })), Conversation(Now.AddSeconds(-11))));
        Assert.Single(Said(Alone(Row(null, AgentPresence.Startable)), Conversation(Now.AddSeconds(-10))));
    }

    [Fact]
    public void One_that_works_for_another_project_is_working_even_where_it_is_not_attached_here()
    {
        var here = Row(Ended);
        var away = Row(null, AgentPresence.Startable);
        var busy = new ProjectRows("beta", [Row(Ended with { RunningSince = Now.AddMinutes(-1) }, name: "invoices@server-b")]);

        Assert.Empty(Said(new RowsEverywhere([here], [new ProjectRows("alpha", [here]), busy], false)));
        Assert.Empty(Said(new RowsEverywhere([away], [new ProjectRows("alpha", [away]), busy], false)));
    }

    [Fact]
    public void A_turn_found_on_a_row_another_project_retired_is_working_all_the_same()
    {
        var here = Row(Ended);
        var busy = Row(Ended with { RunningSince = Now.AddMinutes(-1) });
        var retired = busy with { Status = AgentStatus.Retired };

        Assert.Empty(Said(new RowsEverywhere(
            TurnsElsewhere.Merge([here], [retired]), [new ProjectRows("alpha", [here]), new ProjectRows("beta", [retired])], false)));
    }

    [Fact]
    public void One_that_asked_somebody_here_is_waiting_and_a_to_do_it_left_is_not_asking()
    {
        var asked = Conversation(Read, (2, Billing, Orders, null));
        var question = Conversation(Read, (2, Billing, Me, null));
        var todo = Conversation(Read, (2, Billing, Me, ResultTodos.GroupPrefix + "9"));

        Assert.Empty(Said(Alone(Row(Ended)), asked, new WaitingEdge(Billing, Orders, 2)));
        Assert.Empty(Said(Alone(Row(Ended)), question, new WaitingEdge(Billing, Me, 2)));
        Assert.Single(Said(Alone(Row(Ended)), todo, new WaitingEdge(Billing, Me, 2)));

        // Waiting in another conversation is not waiting here.
        Assert.Single(Said(Alone(Row(Ended)), null, new WaitingEdge(Billing, Orders, 7)));
    }

    [Fact]
    public void One_that_read_the_persons_reply_on_its_own_request_owes_the_next_word_and_can_be_started()
    {
        // Feature 073: its own Request to the person waits on it once the person replied.
        var asked = new Message(1, 1, MessageType.Request, Billing, Me, "", """{"ask":"Which refunds?"}""", "refunds", Read.AddMinutes(-5), Read.AddMinutes(-4));
        var reply = new Message(2, 1, MessageType.Clarify, Me, Billing, "", """{"text":"All of them."}""", "refunds", Read.AddMinutes(-1), Read);
        var own = new ConversationExport(
            [asked, reply], [new ExchangeSnapshot(1, ExchangeState.Open, Read.AddMinutes(-5), null, Requester: Billing)], null);
        var said = Assert.Single(NotWorkingHere.Of(own, [Owed], Me, "alpha", Alone(Row(Ended)), Now));

        Assert.Equal(RestReason.Stopped, said.Reason);
        Assert.Equal(new ActIn("alpha", "billing@server-b"), said.Start);
        Assert.Equal("billing@server-b has stopped, and still has work to do here.", said.Head());
        Assert.Equal("It read your reply on exchange #1 at 10:01 and owes the next word on its own request.", said.Why(Now, clock: PersonClock.Utc));

        // Not while it waits on the person in another exchange here.
        var question = own with
        {
            Messages = [asked, reply, Sent(3, 2, Billing, Me, null)],
            Exchanges = [.. own.Exchanges, new ExchangeSnapshot(2, ExchangeState.Open, Read, null, Requester: Billing)],
        };

        Assert.Empty(NotWorkingHere.Of(question, [Owed, new WaitingEdge(Billing, Me, 2)], Me, "alpha", Alone(Row(Ended)), Now));

        // Gate round 3: with a Request of the person's collected at 10:01 and its reply on its own request not yet collected,
        // it is not said to have read that reply, nor at the other's time.
        var theirs = Sent(10, 10, Me, Billing, Read);
        var ownAsk = new Message(11, 11, MessageType.Request, Billing, Me, "", """{"ask":"Which refunds?"}""", "refunds", Read, Read);
        var waiting = new Message(12, 11, MessageType.Clarify, Me, Billing, "", """{"text":"All."}""", "refunds", Read.AddMinutes(2), null);
        var both = new ConversationExport(
            [theirs, ownAsk, waiting],
            [new ExchangeSnapshot(10, ExchangeState.Open, Read, null), new ExchangeSnapshot(11, ExchangeState.Open, Read, null, Requester: Billing)],
            null);
        var edges = new[] { new WaitingEdge(Me, Billing, 10), new WaitingEdge(Me, Billing, 11) };

        Assert.Equal(
            "It read this at 10:01 and still owes you an answer.",
            Assert.Single(NotWorkingHere.Of(both, edges, Me, "alpha", Alone(Row(Ended)), Now)).Why(Now, clock: PersonClock.Utc));

        // Once collected, at 10:05, the reply is named with that time.
        var collected = both with { Messages = [theirs, ownAsk, waiting with { DeliveredUtc = Read.AddMinutes(4) }] };

        Assert.Equal(
            "It read your reply on exchange #11 at 10:05 and owes the next word on its own request.",
            Assert.Single(NotWorkingHere.Of(collected, edges, Me, "alpha", Alone(Row(Ended)), Now)).Why(Now, clock: PersonClock.Utc));

        // A Request of the person's still says it owes them an answer.
        Assert.EndsWith("and still owes you an answer.", Assert.Single(Said(Alone(Row(Ended)))).Why(Now), StringComparison.Ordinal);
    }

    [Fact]
    public void It_is_said_on_the_exchange_whose_message_it_read_or_that_waits_for_it()
    {
        // Feature 076: the words stand inside one Request, so they must be about that one.
        static WaitingEdge Edge(long exchange) => new(Me, Billing, exchange);
        var older = Sent(1, 1, Me, Billing, Read);
        var newer = Sent(2, 2, Me, Billing, null);
        var two = new ConversationExport(
            [older, newer], [new ExchangeSnapshot(1, ExchangeState.Open, Read, null), new ExchangeSnapshot(2, ExchangeState.Open, Read, null)], null);
        var unready = Row(Ended with { Setup = SetupProblem.Create(SetupProblemKind.OldFormat, "C:/src/billing/.mcp.json") }, AgentPresence.Startable);

        NotWorkingHere On(ConversationExport export, AgentRecord row) =>
            Assert.Single(NotWorkingHere.Of(export, [Edge(1), Edge(2)], Me, "alpha", Alone(row), Now));

        Assert.Equal(1, On(two, Row(Ended)).Exchange);
        Assert.Equal(2, On(two with { Messages = [older, newer with { DeliveredUtc = Read.AddMinutes(1) }] }, Row(Ended)).Exchange);
        Assert.Equal(2, On(two, unready).Exchange);

        // The answer to its own question, on the person's Request: it is not "this", the Request, that it read then.
        var answered = new ConversationExport(
            [
                older,
                new Message(3, 1, MessageType.Clarify, Billing, Me, "", """{"text":"Which refunds?"}""", "refunds", Read.AddMinutes(1), Read.AddMinutes(1)),
                new Message(4, 1, MessageType.Clarify, Me, Billing, "", """{"text":"All of them."}""", "refunds", Read.AddMinutes(2), Read.AddMinutes(4)),
            ],
            [new ExchangeSnapshot(1, ExchangeState.Open, Read, null)],
            null);

        Assert.Equal("It read your reply at 10:05 and still owes you an answer.", On(answered, Row(Ended)).Why(Now, clock: PersonClock.Utc));
        Assert.Equal("billing has stopped, and still has work to do here.", On(answered, Row(Ended)).Head(name: "billing"));
    }

    [Fact]
    public void What_another_agent_waits_for_is_not_said_to_the_person()
    {
        var export = new ConversationExport(
            [Sent(1, 1, Orders, Billing, Read)], [new ExchangeSnapshot(1, ExchangeState.Open, Read, null)], null);

        Assert.Empty(NotWorkingHere.Of(export, [new WaitingEdge(Orders, Billing, 1)], Me, "alpha", Alone(Row(Ended)), Now));
        Assert.False(NotWorkingHere.Possible(export, [new WaitingEdge(Orders, Billing, 1)], Me, [Row(Ended)]));
    }

    [Fact]
    public void A_refused_permission_is_counted_and_comes_before_the_start()
    {
        var one = Assert.Single(Said(Alone(Row(Ended with { LastPermissionDenials = 1 }))));
        var two = Assert.Single(Said(Alone(Row(Ended with { LastPermissionDenials = 2 }, AgentPresence.Startable))));

        Assert.Equal("billing@server-b is not working: 1 permission was refused.", one.Head());
        Assert.Equal("billing@server-b is not working: 2 permissions were refused.", two.Head());
        Assert.StartsWith(
            "Allow it in its Claude Code or Antigravity settings, then start it. It read this", one.Why(Now), StringComparison.Ordinal);
        Assert.NotNull(one.Start);
    }

    [Fact]
    public void One_whose_machine_is_gone_says_what_to_check_and_offers_nothing()
    {
        var said = Assert.Single(Said(Alone(Row(null, AgentPresence.Stranded))));

        Assert.Equal(RestReason.Unreachable, said.Reason);
        Assert.Null(said.Start);
        Assert.Equal("billing@server-b is not working, and can’t be started now.", said.Head());
        Assert.StartsWith("Parley is not running on its machine, server-b. Check that server-b is on", said.Why(Now), StringComparison.Ordinal);
    }

    [Fact]
    public void One_the_person_stopped_is_said_wherever_the_stop_is_kept_and_whether_or_not_it_read_the_message()
    {
        var here = Row(Ended);
        var there = new ProjectRows("beta", [ByThePerson(Row(Ended))]);
        var said = Assert.Single(Said(new RowsEverywhere([here], [new ProjectRows("alpha", [here]), there], false)));

        Assert.Equal(RestReason.ByThePerson, said.Reason);
        Assert.Null(said.Start);
        Assert.Equal("billing@server-b is stopped, so this waits.", said.Head());
        Assert.Equal("You stopped it at 09:17. Messages wait until you start it.", said.Why(Now, clock: PersonClock.Utc));

        // Nothing starts it, so it reads nothing, and the message sent since is the one that waits.
        var own = ByThePerson(Row(Ended));

        Assert.Equal(RestReason.ByThePerson, Assert.Single(Said(Alone(own), Conversation(null))).Reason);
        Assert.True(NotWorkingHere.Possible(Conversation(null), [Owed], Me, [own]));
        Assert.False(NotWorkingHere.Possible(Conversation(null), [Owed], Me, [here]));
    }

    [Fact]
    public void One_that_stops_when_its_turn_ends_is_still_working()
    {
        var stopping = ByThePerson(Row(Ended with { RunningSince = Now.AddMinutes(-5) }));

        Assert.Empty(Said(Alone(stopping)));
    }

    [Fact]
    public void One_the_restart_holds_is_not_said_to_be_stopped_by_the_person()
    {
        var said = Assert.Single(Said(Alone(Row(Ended, AgentPresence.Startable, held: true) with { HeldFor = HoldReason.Restart })));

        Assert.Equal(RestReason.Held, said.Reason);
        Assert.StartsWith("Parley is restarting. It can start once that is done. ", said.Why(Now), StringComparison.Ordinal);
    }

    private static AgentRecord ByThePerson(AgentRecord row) => row with { HeldUtc = Now.AddHours(-1), HeldFor = HoldReason.Person };

    [Fact]
    public void One_whose_repository_is_being_moved_is_said_with_where_its_steps_are()
    {
        // Review, lens 3 run 2 on 5a24f95d: a move raises no alarm, so the conversation said nothing at all.
        var move = new AgentMove(Now.AddMinutes(-5), "C:/src/billing", MoveStep.Safe);
        var said = Assert.Single(Said(Alone(Row(Ended, AgentPresence.Startable, held: true) with { Move = move })));

        Assert.True(said.Moving);
        Assert.Null(said.Start);
        Assert.Equal("billing@server-b is not working, and can’t be started now.", said.Head());
        Assert.StartsWith("Its repository is being moved. See the steps on billing’s page, or in its menu. It read this", said.Why(Now), StringComparison.Ordinal);

        // Open in the person's own window, where whether it works is not known.
        Assert.Empty(Said(Alone(Row(Ended, outside: true, held: true) with { Move = move with { Step = MoveStep.OpenOutside } })));
    }

    [Fact]
    public void An_attached_agent_may_not_be_working_while_a_project_that_may_be_running_its_turn_could_not_be_read()
    {
        // Held or not: Parley's own hold does not end the turn under way.
        foreach (var here in new[] { Row(Ended), Row(Ended, held: true) })
        {
            var said = Assert.Single(Said(new RowsEverywhere([here], [new ProjectRows("alpha", [here]), new ProjectRows("beta", null)], false)));

            Assert.Equal(RestReason.Unsure, said.Reason);
            Assert.Null(said.Start);
            Assert.Equal("billing@server-b may not be working.", said.Head());
            Assert.StartsWith("beta could not be read, so Parley can’t tell whether it is working there. It read this", said.Why(Now), StringComparison.Ordinal);
        }

        var unlisted = Row(Ended);

        Assert.Equal(RestReason.Unsure, Assert.Single(Said(new RowsEverywhere([unlisted], [new ProjectRows("alpha", [unlisted])], true))).Reason);
    }

    [Fact]
    public void An_attached_agent_is_said_only_when_a_turn_ended_after_it_read_the_message()
    {
        // A node that joined again, or a broker that restarted, forgot the turn under way, and holds only how the one before it ended.
        Assert.Empty(Said(Alone(Row(Ended with { LastEnded = Read.AddMinutes(-5) }))));
        Assert.Empty(Said(Alone(Row(Ended with { LastEnded = null }))));
        Assert.Single(Said(Alone(Row(Ended with { LastEnded = Read.AddMinutes(-5) }, AgentPresence.Startable))));
    }

    [Fact]
    public void One_retired_here_is_not_said_though_another_project_could_start_it()
    {
        var here = Row(Ended) with { Status = AgentStatus.Retired };
        var there = new ProjectRows("beta", [Row(Ended)]);

        Assert.Empty(Said(new RowsEverywhere([here], [new ProjectRows("alpha", [here]), there], false)));
    }

    [Fact]
    public void A_project_that_could_not_be_read_takes_the_start_of_one_nothing_runs_away_and_is_named()
    {
        var here = Row(Ended, AgentPresence.Startable);
        var said = Assert.Single(Said(new RowsEverywhere([here], [new ProjectRows("alpha", [here]), new ProjectRows("beta", null)], false)));
        var unlisted = Assert.Single(Said(new RowsEverywhere([here], [new ProjectRows("alpha", [here])], true)));

        Assert.Equal(RestReason.NotKnown, said.Reason);
        Assert.Null(said.Start);
        Assert.StartsWith("beta could not be read, so it may be stopped there. It read this", said.Why(Now), StringComparison.Ordinal);
        Assert.Null(unlisted.Start);
    }

    [Fact]
    public void A_start_asked_and_one_that_did_not_work_are_said()
    {
        var said = Assert.Single(Said(Alone(Row(Ended))));

        Assert.Equal("billing@server-b is not working yet.", said.Head(Now));
        Assert.Equal(
            "You asked for it to start at 10:17. It shows as working here once it begins.", said.Why(Now, asked: Now, clock: PersonClock.Utc));
        Assert.StartsWith("The start you asked for at 10:15 did not work. It read this", said.Why(Now, failed: Now.AddMinutes(-2), clock: PersonClock.Utc), StringComparison.Ordinal);
    }

    [Fact]
    public void A_start_whose_turn_ended_with_the_work_unfinished_says_both_times_and_that_work_is_left()
    {
        var said = Assert.Single(Said(Alone(Row(Ended))));
        var ran = new StartEnded(Now.AddMinutes(-2), Now.AddMinutes(-1));

        Assert.Equal(
            "billing started at 10:15, but stopped at 10:16 without finishing this.",
            said.Head(name: "billing", ended: ran, now: Now, clock: PersonClock.Utc));

        var why = said.Why(Now, clock: PersonClock.Utc, ended: ran);

        Assert.Contains("and still owes you an answer.", why, StringComparison.Ordinal);
        Assert.EndsWith(" If it stops again, send it a message saying what you want next.", why, StringComparison.Ordinal);
    }

    [Fact]
    public void A_message_read_on_another_day_says_the_day()
    {
        var said = Assert.Single(Said(Alone(Row(Ended))));

        Assert.StartsWith("It read this on 14 Dec at 10:01", said.Why(Now.AddDays(1), clock: PersonClock.Utc), StringComparison.Ordinal);
    }
}
