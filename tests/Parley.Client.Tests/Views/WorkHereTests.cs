using Parley.Client.Views;
using Parley.Core;
using Xunit;

namespace Parley.Client.Tests.Views;

/// <summary>Which open Request a conversation shows an agent's work on (feature 076).</summary>
[Unit]
public sealed class WorkHereTests
{
    private static readonly AgentName Me = AgentName.Create("human-user@alpha");
    private static readonly AgentName Orders = AgentName.Create("orders@here");
    private static readonly AgentName Billing = AgentName.Create("billing@here");
    private static readonly DateTimeOffset Noon = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = Noon.AddMinutes(6);
    private static readonly TurnStanding Turn = new(true, Noon, null, false, 0);
    private static readonly TurnStanding Ended = new(true, null, Noon, true, 0);

    private static Message Said(
        long id, long exchange, AgentName from, AgentName to, MessageType type = MessageType.Request, bool read = true) =>
        new(id, exchange, type, from, to, "", """{"ask":"Update the prices."}""", "prices", Noon.AddMinutes(-9), read ? Noon.AddMinutes(-8) : null);

    private static ConversationExport Conversation(params Message[] messages) => new(
        messages, [.. messages.Select(m => m.ExchangeId).Distinct().Select(x => new ExchangeSnapshot(x, ExchangeState.Open, Noon, null))], null);

    private static AgentRecord Row(AgentName name, TurnStanding turns, AgentPresence presence = AgentPresence.Running) =>
        new(name, "mcp", AgentTier.Pull, null, null, null, true, AgentStatus.Active, Presence: presence, Turns: turns);

    private static IReadOnlyList<WorkHere> Of(ConversationExport export, IReadOnlyList<WaitingEdge> waiting, params AgentRecord[] rows) =>
        WorkHere.Of("prices", export, waiting, Activities.Of(export, waiting, rows), [], rows);

    [Fact]
    public void A_turn_its_helpers_or_both_are_work_on_the_request_it_holds()
    {
        var asked = Conversation(Said(1, 1, Me, Orders));
        BackgroundTask task = new("t1", TaskKind.Agent, "Update product page prices");

        var turn = Assert.Single(Of(asked, [], Row(Orders, Turn)));
        var helpers = Assert.Single(Of(asked, [], Row(Orders, Ended with { BackgroundTasks = 3, Tasks = [task] })));
        var both = Assert.Single(Of(asked, [], Row(Orders, Turn with { BackgroundTasks = 1, Tasks = [task] })));

        Assert.Equal((Orders, new RequestHere(1, 1), 0), (turn.Agent, turn.On, turn.Helpers));
        Assert.Equal(["◆ orders is working on this, 6m"], turn.Lines("orders", Now));
        Assert.Equal(3, helpers.Helpers);
        Assert.Equal(["◈ orders is working on this with 3 helpers"], helpers.Lines("orders", Now));
        Assert.Equal([task], both.Busy!.Tasks);
        Assert.Equal(["◆ orders is working on this with 1 helper, 6m"], both.Lines("orders", Now));
    }

    [Fact]
    public void One_send_to_several_agents_has_an_entry_for_each_busy_one()
    {
        var sent = Conversation(Said(1, 1, Me, Orders), Said(2, 2, Me, Billing));

        Assert.Equal(
            [(Orders, 1L), (Billing, 2L)],
            Of(sent, [], Row(Billing, Turn), Row(Orders, Turn)).Select(entry => (entry.Agent, entry.On!.Value.Exchange)));
        Assert.Equal(Billing, Assert.Single(Of(sent, [], Row(Billing, Turn), Row(Orders, Ended))).Agent);
    }

    [Fact]
    public void A_progress_note_leaves_it_on_the_request_though_the_next_word_is_the_persons()
    {
        var noted = Conversation(Said(1, 1, Me, Orders), Said(2, 1, Orders, Me, MessageType.Clarify));

        Assert.Equal(new RequestHere(1, 1), Assert.Single(Of(noted, [new WaitingEdge(Orders, Me, 1)], Row(Orders, Turn))).On);
    }

    [Fact]
    public void Several_requests_held_are_one_entry_on_the_newest_that_names_the_others()
    {
        var two = Assert.Single(Of(Conversation(Said(1, 1, Me, Orders), Said(5, 4, Me, Orders)), [], Row(Orders, Turn)));
        var three = Assert.Single(Of(
            Conversation(Said(1, 1, Me, Orders), Said(3, 9, Billing, Orders), Said(5, 4, Me, Orders)), [], Row(Orders, Turn)));

        Assert.Equal(new RequestHere(4, 5), two.On);
        Assert.Equal([new RequestHere(1, 1)], two.Also);
        Assert.Equal("It also holds exchange #1, above. Parley can’t tell which one it is on.", two.Lines("orders", Now)[1]);
        Assert.Equal("It also holds exchanges #1 and #9, above. Parley can’t tell which of them it is on.", three.Lines("orders", Now)[1]);
    }

    [Fact]
    public void A_request_between_two_agents_has_it_too()
    {
        Assert.Equal(Billing, Assert.Single(Of(Conversation(Said(1, 1, Orders, Billing)), [], Row(Billing, Turn), Row(Orders, Turn))).Agent);
    }

    [Fact]
    public void One_not_collected_is_not_worked_on_nor_named_among_the_others()
    {
        Assert.Empty(Of(Conversation(Said(1, 1, Me, Orders, read: false)), [new WaitingEdge(Me, Orders, 1)], Row(Orders, Turn)));

        var second = Assert.Single(Of(Conversation(Said(1, 1, Me, Orders), Said(2, 2, Me, Orders, read: false)), [], Row(Orders, Turn)));

        Assert.Equal(1, second.On?.Exchange);
        Assert.Empty(second.Also);
    }

    [Fact]
    public void A_result_or_a_close_ends_it()
    {
        var closed = Conversation(Said(1, 1, Me, Orders)) with
        {
            Exchanges = [new ExchangeSnapshot(1, ExchangeState.Closed, Noon, Noon.AddMinutes(1))],
        };

        Assert.Empty(Of(closed, [], Row(Orders, Turn)));
    }

    [Theory]
    [InlineData(AgentPresence.Running, false)]
    [InlineData(AgentPresence.Startable, true)]
    public void An_agent_doing_nothing_or_whose_turns_nobody_reports_is_not_at_work(AgentPresence presence, bool reported)
    {
        var asked = Conversation(Said(1, 1, Me, Orders));

        Assert.Empty(Of(asked, [], Row(Orders, reported ? Ended : TurnStanding.Unreported, presence)));
        Assert.Empty(Of(asked, []));
    }

    [Fact]
    public void One_that_holds_nothing_is_on_its_own_request_once_it_read_the_reply()
    {
        // SPEC.md 5.6: the person replied on its Request, so the next word is its own.
        var replied = Conversation(Said(1, 1, Orders, Me), Said(2, 1, Me, Orders, MessageType.Clarify));
        var unread = Conversation(Said(1, 1, Orders, Me), Said(2, 1, Me, Orders, MessageType.Clarify, read: false));
        WaitingEdge[] owed = [new(Me, Orders, 1)];

        Assert.Equal(new RequestHere(1, 1), Assert.Single(Of(replied, owed, Row(Orders, Turn))).On);
        Assert.Empty(Of(unread, owed, Row(Orders, Turn)));
        Assert.Empty(Of(replied, [], Row(Orders, Turn)));

        // A Request it holds comes first, and its own is not one it holds.
        var both = Conversation(Said(1, 3, Me, Orders), Said(2, 1, Orders, Me), Said(3, 1, Me, Orders, MessageType.Clarify));
        var held = Assert.Single(Of(both, owed, Row(Orders, Turn)));

        Assert.Equal(3, held.On?.Exchange);
        Assert.Empty(held.Also);
    }

    [Fact]
    public void One_that_stopped_is_said_on_the_request_it_read_and_never_beside_its_own_work()
    {
        var export = Conversation(Said(1, 1, Me, Orders), Said(5, 4, Me, Orders));
        NotWorkingHere rest = new(Orders, Noon, RestReason.Stopped, 0, null, null, null, "orders") { Exchange = 1 };

        var stopped = Assert.Single(WorkHere.Of("prices", export, [], new Dictionary<AgentName, Activity>(), [rest], [Row(Orders, Ended)]));

        Assert.Equal((new RequestHere(1, 1), rest, null), (stopped.On, stopped.Resting, stopped.Busy));
        Assert.Equal([new RequestHere(4, 5)], stopped.Also);
        Assert.Empty(stopped.Lines("orders", Now));

        var working = Assert.Single(WorkHere.Of(
            "prices", export, [], new Dictionary<AgentName, Activity> { [Orders] = new(Doing.Working, Noon) }, [rest], [Row(Orders, Turn)]));

        Assert.Null(working.Resting);
    }

    private static BackgroundTask Helper(string id, string link, string name = "") =>
        new(id, TaskKind.Agent, name.Length > 0 ? name : id, Link: BackgroundTaskText.Link(link));

    private static ConversationExport Closed(ConversationExport export, params long[] exchanges) => export with
    {
        Exchanges =
        [
            .. export.Exchanges.Select(exchange => exchanges.Contains(exchange.ExchangeId)
                ? new ExchangeSnapshot(exchange.ExchangeId, ExchangeState.Closed, Noon, Noon.AddMinutes(1))
                : exchange),
        ],
    };

    [Fact]
    public void A_helper_linked_to_a_closed_request_is_still_work_on_it()
    {
        // FR-010: the agent closed the Request and its helper goes on.
        var closed = Closed(Conversation(Said(1, 1, Me, Orders)), 1);
        var work = Assert.Single(Of(closed, [], Row(Orders, Ended with { BackgroundTasks = 1, Tasks = [Helper("t1", "exchange #1")] })));

        Assert.Equal(new RequestHere(1, 1, Closed: true), work.On);
        Assert.True(work.Linked);
        Assert.Equal(["◈ orders is still working on this with 1 helper"], work.Lines("orders", Now));
    }

    [Fact]
    public void A_link_to_one_of_the_requests_it_holds_puts_the_strip_there_and_claims_no_doubt()
    {
        var export = Conversation(Said(1, 1, Me, Orders), Said(5, 4, Me, Orders));
        var work = Assert.Single(Of(export, [], Row(Orders, Turn with { BackgroundTasks = 1, Tasks = [Helper("t1", "exchange #1")] })));

        Assert.Equal(new RequestHere(1, 1), work.On);
        Assert.Equal([new RequestHere(4, 5)], work.Also);
        Assert.Equal(["◆ orders is working on this with 1 helper, 6m", "It also holds exchange #4."], work.Lines("orders", Now));
    }

    [Fact]
    public void Work_with_no_link_stays_on_the_newest_it_holds_beside_what_it_linked_elsewhere()
    {
        var export = Closed(Conversation(Said(1, 1, Me, Orders), Said(5, 4, Me, Orders)), 1);
        var work = Of(export, [], Row(Orders, Ended with
        {
            BackgroundTasks = 2,
            Tasks = [Helper("t1", "exchange #1"), new("t2", TaskKind.Command, "tests")],
        }));

        Assert.Equal([(1L, 1), (4L, 1)], work.Select(entry => (entry.On!.Value.Exchange, entry.Helpers)));
        Assert.Equal("1 agent is working", WorkHere.AgentsSay(work).ToString());
    }

    [Theory]
    [InlineData("exchange #7")]
    [InlineData("conversation:another")]
    [InlineData("file:notes.md")]
    public void A_link_to_something_that_is_not_here_claims_nothing_here(string link)
    {
        var closed = Closed(Conversation(Said(1, 1, Me, Orders)), 1);

        Assert.Empty(Of(closed, [], Row(Orders, Ended with { BackgroundTasks = 1, Tasks = [Helper("t1", link)] })));
    }

    [Fact]
    public void A_link_to_the_conversation_is_work_on_no_request_and_says_what_it_is()
    {
        var closed = Closed(Conversation(Said(1, 1, Me, Orders)), 1);
        var one = Assert.Single(Of(closed, [], Row(Orders, Ended with
        {
            BackgroundTasks = 1,
            Tasks = [Helper("t1", "conversation:prices", "Update product pages")],
        })));
        var several = Assert.Single(Of(closed, [], Row(Orders, Ended with
        {
            BackgroundTasks = 2,
            Tasks = [Helper("t1", "conversation:prices"), Helper("t2", "conversation:prices")],
        })));

        Assert.Null(one.On);
        Assert.Empty(one.Lines("orders", Now));
        Assert.Equal(("Update product pages", "2 helpers"), (one.What, several.What));
    }

    [Fact]
    public void Work_whose_helper_ended_goes_on_until_its_result_is_read()
    {
        var closed = Closed(Conversation(Said(1, 1, Me, Orders)), 1);
        var link = BackgroundTaskText.Link("exchange #1")!;

        Assert.True(Assert.Single(Of(closed, [], Row(Orders, Ended with { Linked = [new(link, Noon)] }))).Linked);
        Assert.Empty(Of(closed, [], Row(Orders, Ended with { Linked = [new(link, Noon, Noon.AddMinutes(1))] })));
    }

    [Fact]
    public void Agents_that_could_not_be_read_are_not_said_to_be_at_work()
    {
        var asked = Conversation(Said(1, 1, Me, Orders));

        Assert.Empty(WorkHere.Of("prices", asked, [], new Dictionary<AgentName, Activity>(), [], null));
    }

    [Fact]
    public void The_count_before_the_names_claims_no_more_than_each_agents_own_notice()
    {
        WorkHere working = new(Orders, new RequestHere(1, 1), [], new Activity(Doing.Working, Noon), null);
        NotWorkingHere rest = new(Orders, Noon, RestReason.Stopped, 0, null, null, null, "orders") { Exchange = 1 };
        var stopped = working with { Busy = null, Resting = rest };
        var unsure = working with { Busy = null, Resting = rest with { Reason = RestReason.Unsure } };

        Assert.Equal("1 agent is working", WorkHere.AgentsSay([working]).ToString());
        Assert.Equal("1 agent is working", WorkHere.AgentsSay([working, working]).ToString());
        Assert.Equal("2 agents are working", WorkHere.AgentsSay([working, working with { Agent = Billing }]).ToString());
        Assert.Equal("1 agent is not working", WorkHere.AgentsSay([stopped]).ToString());
        Assert.Equal("2 agents are not working", WorkHere.AgentsSay([stopped, stopped with { Agent = Billing }]).ToString());
        Assert.Equal("1 agent may not be working", WorkHere.AgentsSay([unsure]).ToString());
        Assert.Equal("2 agents may not be working", WorkHere.AgentsSay([stopped, unsure with { Agent = Billing }]).ToString());
    }
}
