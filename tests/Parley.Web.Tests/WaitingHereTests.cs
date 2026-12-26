using System.Text.Json;
using Parley.Client.Seating;
using Parley.Core;
using Parley.Web.Pages.Conversations;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>
/// The one list of what waits on the person in a conversation: its order and places, the way from one to the next, and who
/// a press of <i>Ask which are still open</i> asks (feature 075).
/// </summary>
[Unit]
public sealed class WaitingHereTests
{
    private const string Project = "shop";
    private const string Talk = "spring-prices";

    private static readonly AgentName Orders = AgentName.Create("orders@shop");
    private static readonly AgentName Billing = AgentName.Create("billing@shop");
    private static readonly AgentName Facilitator = AgentName.Create("parley-facilitator@shop");
    private static readonly AgentName Me = AgentName.Create("human-user@shop");
    private static readonly DateTimeOffset Start = new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);

    private static Message Said(long id, long exchange, MessageType type, AgentName from, AgentName to, string text) => new(
        id, exchange, type, from, to, "test", JsonSerializer.Serialize(new { text }), Talk, Start.AddMinutes(id), null);

    private static Message Ask(long exchange, AgentName of, params long[] about) => Said(
        exchange, exchange, MessageType.Request, Me, of, StillOpen.Ask(about.Select(one => (one, "Something")), here: true));

    private static ExchangeSnapshot Open(long exchange) => new(exchange, ExchangeState.Open, Start, null);

    private static ExchangeSnapshot Closed(long exchange) => new(exchange, ExchangeState.Closed, Start, Start.AddHours(1), ExchangeOutcome.Complete);

    /// <summary>Orders waits on exchanges 1 and 4, billing on 2, and 4 was asked before 2 was asked again.</summary>
    private static WaitingHere Here(IReadOnlyList<Message>? more = null, IReadOnlyList<ExchangeSnapshot>? exchanges = null, IReadOnlyList<WaitingOn>? waiting = null) =>
        WaitingHere.Of(
            new ConversationExport(more ?? [], [Open(1), Open(2), Open(4), .. exchanges ?? []]),
            waiting ?? [On(Orders, (1, 10), (4, 12)), On(Billing, (2, 15))],
            Project,
            Talk,
            Me);

    private static WaitingOn On(AgentName from, params (long Exchange, long? At)[] questions) => new(
        from, [.. questions.Select(one => new WaitingQuestion(one.Exchange, Start, one.At, "Something"))]);

    /// <summary>An agent's first words, drawn in the lists: a right-to-left override and an escape character reach no page.</summary>
    [Fact]
    public void The_first_words_of_a_question_carry_no_control_character()
    {
        var asked = "Merge" + (char)0x202E + "pull\r\nrequest" + (char)0x1B + "[31m 156";

        Assert.Equal("Merge pull request [31m 156", DetailModel.Start(asked));
        Assert.Equal(new string('a', 99) + "\u2026", DetailModel.Start(new string('a', 101)));
    }

    [Fact]
    public void The_list_is_in_the_order_of_the_conversation_and_not_by_agent()
    {
        var here = Here();

        Assert.Equal([(1L, 1), (4L, 2), (2L, 3)], here.Entries.Select(entry => (entry.Question.Exchange, entry.Place)));
        Assert.Equal([Orders, Orders, Billing], here.Entries.Select(entry => entry.From));
        Assert.Equal(2, here.Entry(4)!.Place);
        Assert.Null(here.Entry(3));
    }

    [Fact]
    public void One_with_no_message_left_here_comes_first_and_the_arrows_pass_over_it()
    {
        var here = Here(waiting: [On(Orders, (1, 10), (4, null)), On(Billing, (2, 15))]);

        Assert.Equal([4L, 1L, 2L], here.Entries.Select(entry => entry.Question.Exchange));
        Assert.Null(here.Beside(here.Entry(1)!, -1));
        Assert.Equal(15, here.Beside(here.Entry(1)!, 1));
    }

    [Fact]
    public void The_arrows_go_up_and_down_the_page_and_stop_at_its_ends()
    {
        var here = Here();

        Assert.Null(here.Beside(here.Entry(1)!, -1));
        Assert.Equal(12, here.Beside(here.Entry(1)!, 1));
        Assert.Equal(10, here.Beside(here.Entry(4)!, -1));
        Assert.Null(here.Beside(here.Entry(2)!, 1));
    }

    [Fact]
    public void Two_things_in_one_message_are_one_place_on_the_page()
    {
        var here = Here(waiting: [On(Orders, (1, 10), (4, 10)), On(Billing, (2, 15))]);

        Assert.Equal(15, here.Beside(here.Entry(1)!, 1));
        Assert.Equal(10, here.Beside(here.Entry(2)!, -1));
    }

    [Fact]
    public void An_agent_that_has_not_answered_is_not_asked_again_and_the_foot_says_when_it_was()
    {
        var here = Here([Ask(20, Orders, 1, 4)], [Open(20)]);

        Assert.Equal([Billing], here.ToAsk);
        Assert.Equal([new AskedAgent(Orders, Start.AddMinutes(20))], here.Asked);
        Assert.Equal(new AskedMark(Start.AddMinutes(20), false, null), here.Entry(4)!.Asked);
        Assert.Null(here.Entry(2)!.Asked);

        var says = here.AskSays(agent => agent.Role);

        Assert.Equal(2, says.Count);
        Assert.StartsWith("Asked orders at ", says[0], StringComparison.Ordinal);
        Assert.EndsWith("It has not answered yet.", says[0], StringComparison.Ordinal);
        Assert.Equal("Asks billing, only in this conversation. It closes what no longer needs you.", says[1]);
    }

    [Fact]
    public void An_agent_with_something_new_since_it_was_asked_is_asked_again()
    {
        Assert.Equal([Orders, Billing], Here([Ask(20, Orders, 1)], [Open(20)]).ToAsk);
    }

    [Fact]
    public void An_agent_that_answered_can_be_asked_again_and_its_answer_is_named()
    {
        var here = Here([Ask(20, Orders, 1, 4), Said(21, 20, MessageType.Result, Orders, Me, "Both still open.")], [Closed(20)]);

        Assert.Equal([Orders, Billing], here.ToAsk);
        Assert.Empty(here.Asked);
        Assert.Equal(new AskedMark(Start.AddMinutes(20), true, 21), here.Entry(1)!.Asked);
        Assert.Equal(["Asks billing and orders, only in this conversation. They close what no longer needs you."], here.AskSays(agent => agent.Role));
    }

    [Fact]
    public void Parleys_own_question_is_listed_and_nobody_is_asked_about_it()
    {
        var here = Here(waiting: [On(Facilitator, (1, 10))]);

        Assert.Single(here.Entries);
        Assert.Empty(here.ToAsk);
        Assert.Equal(["Only Parley itself waits on you here, so there is nobody to ask."], here.AskSays(agent => agent.Role));
    }

    [Fact]
    public void Many_agents_are_counted_and_not_named()
    {
        var many = Enumerable.Range(1, 4).Select(at => On(AgentName.Create($"agent-{at}@shop"), (at, 10 + at))).ToList();

        Assert.StartsWith("Asks 4 agents, ", Here(waiting: many).AskSays(agent => agent.Role)[0], StringComparison.Ordinal);
        Assert.StartsWith("Asks agent-1, agent-2 and agent-3, ", Here(waiting: many[..3]).AskSays(agent => agent.Role)[0], StringComparison.Ordinal);
    }
}
