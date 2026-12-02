using Parley.Client.Rendering;
using Parley.Client.Seating;
using Parley.Core;
using Xunit;

namespace Parley.Client.Tests;

/// <summary>
/// That a to-do an agent's Result handed the person (SPEC.md §5.3) reads as one on every derivation the surfaces draw
/// from, and is never read as a Request to a role.
/// </summary>
/// <remarks>
/// Known only from the exchange's group, which the broker writes: a Request whose words read like a task, in a group of
/// any other shape, is a question like any other.
/// </remarks>
[Unit]
public sealed class TodosReadAsTodosTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly AgentName Billing = AgentName.Create("billing@alpha");
    private static readonly AgentName Person = AgentName.Create("human-user@alpha");

    private static Message Request(long id, long exchange, string ask) =>
        new(id, exchange, MessageType.Request, Billing, Person, string.Empty, $$"""{"ask":"{{ask}}"}""", "c-1", T0.AddMinutes(id), null);

    private static ConversationExport Export(params (long Exchange, string? Group)[] exchanges) =>
        new(
            [.. exchanges.Select((e, at) => Request(at + 1, e.Exchange, $"Merge PR #{at + 1}"))],
            [.. exchanges.Select(e => new ExchangeSnapshot(e.Exchange, ExchangeState.Open, T0, null, null, null, e.Group))]);

    private static IReadOnlyList<WaitingEdge> WaitingOnThePerson(params long[] exchanges) =>
        [.. exchanges.Select(id => new WaitingEdge(Billing, Person, id))];

    [Fact]
    public void Beneath_a_todo_the_transcript_says_what_it_is_and_which_result_handed_it_over()
    {
        var export = Export((10, ResultTodos.GroupFor(7)), (11, ResultTodos.GroupFor(7)));

        Assert.All(export.Messages, message => Assert.Equal(Reading.TodoLine(7), Reading.RoleRequest(message, export)));
        Assert.Contains("exchange #7", Reading.TodoLine(7), StringComparison.Ordinal);
        Assert.DoesNotContain(Reading.Lines(export), line => line.Text.Contains("answered", StringComparison.Ordinal));
    }

    [Fact]
    public void A_question_and_a_request_to_a_role_are_no_todos()
    {
        var export = Export((10, null), (11, "3f9a0c1d2e4b5a6c"));

        var waiting = WaitingOnYou.From(export, WaitingOnThePerson(10, 11), Person);

        Assert.All(Assert.Single(waiting).Questions, question => Assert.Null(question.TodoFrom));
        Assert.DoesNotContain(export.Messages, message => Reading.RoleRequest(message, export) == Reading.TodoLine(7));
    }

    [Fact]
    public void What_waits_on_the_person_says_which_are_todos()
    {
        var export = Export((10, null), (11, ResultTodos.GroupFor(7)));

        var questions = Assert.Single(WaitingOnYou.From(export, WaitingOnThePerson(10, 11), Person)).Questions;

        Assert.Equal([null, 7L], questions.Select(q => q.TodoFrom));
    }

    [Fact]
    public void The_inbox_offers_mark_done_only_on_a_todo_still_waiting_on_the_person()
    {
        var export = Export((10, null), (11, ResultTodos.GroupFor(7)));

        var reading = Inbox.Build(Person, WaitingOnThePerson(10, 11), [export], [], [], 7, 0, T0.AddDays(-7), T0.AddDays(1));
        var rows = reading.In(InboxView.WaitingOnYou);

        Assert.Equal(2, rows.Count);
        Assert.False(rows.Single(r => r.Exchange == 10).CanMarkDone);
        Assert.True(rows.Single(r => r.Exchange == 11).CanMarkDone);
        Assert.Equal(7L, rows.Single(r => r.Exchange == 11).TodoFrom);

        Assert.True(new Delivered(export.Messages[1]) { TodoFrom = 7 }.CanMarkDone);
        Assert.False(new Delivered(export.Messages[0]).CanMarkDone);
    }

    [Fact]
    public void A_todo_already_closed_is_still_one_and_offers_no_mark_done()
    {
        var request = Request(1, 12, "Merge PR #1");
        var done = new Message(
            2, 12, MessageType.Result, Person, Billing, string.Empty,
            """{"outcomes":[{"id":"request","outcome":"done","text":"Done."}]}""", "c-1", T0.AddMinutes(30), null);
        var export = new ConversationExport(
            [request, done],
            [new ExchangeSnapshot(12, ExchangeState.Closed, T0, T0.AddMinutes(30), ExchangeOutcome.Complete, null, ResultTodos.GroupFor(7))]);

        var reading = Inbox.Build(Person, [], [export], [], [], 7, 0, T0.AddDays(-7), T0.AddDays(1));
        var row = Assert.Single(reading.In(InboxView.Closed));

        Assert.Equal(7L, row.TodoFrom);
        Assert.False(row.CanMarkDone);
    }

    [Fact]
    public void A_todo_is_picked_to_move_alone_and_a_request_to_a_role_whole()
    {
        var todos = Export((10, ResultTodos.GroupFor(7)), (11, ResultTodos.GroupFor(7)));
        var role = Export((10, "3f9a0c1d2e4b5a6c"), (11, "3f9a0c1d2e4b5a6c"));

        Assert.Equal([10L], MovePicking.Whole(todos, [10]));
        Assert.Equal([10L, 11L], MovePicking.Whole(role, [10]));
    }

    [Fact]
    public void A_group_starting_todo_that_names_no_result_is_neither_a_todo_nor_a_request_to_a_role()
    {
        // Built by hand: the broker never writes such a group, and RequestGroups.IsRole is what keeps it out of the role line.
        var export = Export((10, "todo-x"), (11, "todo-x"));

        Assert.All(export.Messages, message => Assert.Null(Reading.RoleRequest(message, export)));
        Assert.DoesNotContain(Reading.Lines(export), line => line.Text.Contains("answered", StringComparison.Ordinal));
    }
}
