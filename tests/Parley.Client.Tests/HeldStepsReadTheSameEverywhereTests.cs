using Parley.Client.Rendering;
using Parley.Client.Seating;
using Parley.Core;
using Xunit;

namespace Parley.Client.Tests;

/// <summary>
/// The steps held under a Request to the person, and who is held up, as the lists and the message show them
/// (SPEC.md §5.3, specs/075 User Stories 4 and 5).
/// </summary>
[Unit]
public sealed class HeldStepsReadTheSameEverywhereTests
{
    private static readonly AgentName Me = AgentName.Create("human-user@alpha");
    private static readonly AgentName Orders = AgentName.Create("orders@alpha");
    private static readonly AgentName Billing = AgentName.Create("billing@alpha");
    private static readonly AgentName Inventory = AgentName.Create("inventory@alpha");
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

    private static readonly string[] Two =
        ["Merge https://example.com/acme/billing/pull/155", "Turn on the spring prices"];

    private static Message Asked(long id, long exchange, AgentName from, AgentName to) =>
        new(id, exchange, MessageType.Request, from, to, "test", """{"text":"Merge pull request 152"}""", "talk", Now.AddMinutes(id), null);

    private static ExchangeSnapshot Open(long id, AgentName requester, params string[] held) =>
        new(id, ExchangeState.Open, Now, null, RequestGroup: "todo-3", Requester: requester) { HeldSteps = held };

    [Theory]
    [InlineData("Merge https://example.com/acme/billing/pull/155.", "Merge pull/155.")]
    [InlineData("Merge (HTTPS://example.com/acme/billing/pull/155), then wait", "Merge (pull/155), then wait")]
    [InlineData("Open http://example.com/a/b/?token=1#top", "Open a/b")]
    [InlineData("Open https://example.com/prices", "Open example.com/prices")]
    [InlineData("Open https://example.com", "Open example.com")]
    [InlineData("Read pull/155 of billing", "Read pull/155 of billing")]
    public void An_address_is_drawn_as_its_last_two_parts(string step, string drawn)
    {
        var line = Assert.Single(HeldStepWords.Listed([step]));

        Assert.Equal(HeldStepWords.Next, line.Place);
        Assert.Equal(drawn, line.Words);
    }

    [Fact]
    public void A_character_that_would_move_the_line_is_drawn_as_a_space() =>
        Assert.Equal("Next: a b", Assert.Single(HeldStepWords.Whole(["a" + (char)0x202E + "b"])).Text);

    [Fact]
    public void A_list_shows_three_and_counts_the_rest_and_the_message_shows_all()
    {
        string[] five = ["one", "two", "three", "four", "five"];

        Assert.Equal(["Next: one", "Then: two", "Then: three", "and 2 more"], HeldStepWords.Listed(five).Select(l => l.Text));
        Assert.Equal(["Next: one", "Then: two", "Then: three"], HeldStepWords.Listed([.. five.Take(3)]).Select(l => l.Text));
        Assert.Equal(5, HeldStepWords.Whole(five).Count);
    }

    [Fact]
    public void What_close_ends_is_counted()
    {
        Assert.Equal("ends the step after it too", HeldStepWords.CloseEnds(["one"]));
        Assert.Equal("ends the 2 steps after it too", HeldStepWords.CloseEnds(Two));
    }

    /// <summary>Every choice beside a reply, held to what the broker does with it: only a Result ends an exchange (SPEC.md §5.3).</summary>
    [Fact]
    public void What_a_reply_does_is_said_for_each_choice_beside_it()
    {
        Assert.Equal("This stays open, and the 2 steps after it still wait.", HeldStepWords.Chosen(string.Empty, Two));
        Assert.Equal("This stays open, and the step after it still waits.", HeldStepWords.Chosen(string.Empty, ["one"]));

        foreach (var (outcome, _) in Parley.Client.Seating.SeatVoice.Outcomes)
        {
            Assert.Equal(
                outcome.StartsWith("blocked", StringComparison.Ordinal)
                    ? "This ends the 2 steps after it too, and its agent is told which."
                    : "This goes on to the next step, which then waits on you.",
                HeldStepWords.Chosen(outcome, Two));
        }

        Assert.Equal(
            "As Blocked, it ends the 2 steps after it too; as anything else, it goes on to the next step, which then waits on you.",
            HeldStepWords.ByOutcome(Two));
    }

    /// <summary>The step after a to-do opened at the end, in the write that closed it, so its entry says where (SPEC.md §5.3).</summary>
    [Theory]
    [InlineData(ExchangeOutcome.Complete, true, "The next step is open: exchange #11")]
    [InlineData(ExchangeOutcome.Accepted, true, "The next step is open: exchange #11")]
    [InlineData(ExchangeOutcome.Complete, false, "The next step was exchange #11")]
    [InlineData(ExchangeOutcome.Closed, true, null)]
    public void The_entry_marked_done_names_the_step_that_opened_next(ExchangeOutcome how, bool open, string? says)
    {
        var done = Now.AddMinutes(5);
        var first = new ExchangeSnapshot(10, ExchangeState.Closed, Now, done, how, RequestGroup: "todo-3", Requester: Orders);

        // Behind it stood a step of another Result, so the two groups differ. The rest opened at another time or by another agent.
        var next = Open(11, Orders) with { OpenedUtc = done, RequestGroup = "todo-7", State = open ? ExchangeState.Open : ExchangeState.Closed };
        var export = new ConversationExport(
            [Asked(1, 10, Orders, Me), Asked(2, 9, Billing, Me), Asked(3, 11, Orders, Me)],
            [Open(14, Orders), Open(12, Billing) with { OpenedUtc = done }, first, Open(13, Orders) with { OpenedUtc = done, RequestGroup = null }, next]);

        var ending = TodoEndings.Of(first, export)!;

        Assert.Equal(says, ending.Next?.Says);
        Assert.Equal(says is null ? null : 3, ending.Next?.Message);
        Assert.Equal(says is not null, TodoEndings.Line(ending).EndsWith($". {says}", StringComparison.Ordinal) && says is not null);
    }

    [Fact]
    public void Who_is_held_up_is_named_up_to_two_and_then_counted()
    {
        Assert.Null(HeldStepWords.WhoWaits([], Orders));
        Assert.Equal("billing waits for orders", HeldStepWords.WhoWaits([Billing], Orders));
        Assert.Equal("billing and inventory wait for orders", HeldStepWords.WhoWaits([Billing, Inventory], Orders));
        Assert.Equal(
            "billing, inventory and 2 more wait for orders",
            HeldStepWords.WhoWaits([Billing, Inventory, AgentName.Create("a@alpha"), AgentName.Create("b@alpha")], Orders));
    }

    [Fact]
    public void The_question_and_the_inbox_row_carry_the_steps_and_count_none_of_them()
    {
        var export = new ConversationExport([Asked(1, 10, Orders, Me)], [Open(10, Orders, Two)]);
        WaitingEdge[] edges = [new(Orders, Me, 10)];

        Assert.Equal(Two, Assert.Single(Assert.Single(WaitingOnYou.From(export, edges, Me)).Questions).HeldSteps);

        var inbox = Inbox.Build(Me, edges, [export], [], [], 7, 0, Now.AddDays(-7), Now.AddDays(1));

        Assert.Equal(Two, Assert.Single(inbox.Rows).HeldSteps);
        Assert.Equal(1, inbox.Count(InboxView.WaitingOnYou));
    }

    [Fact]
    public void Who_waits_stands_on_the_agents_oldest_question_and_only_for_waits_in_this_conversation()
    {
        var facilitator = AgentName.Create("parley-facilitator@alpha");
        var export = new ConversationExport(
            [Asked(1, 10, Orders, Me), Asked(2, 11, Orders, Me), Asked(3, 12, Billing, Orders), Asked(4, 14, facilitator, Orders)],
            [Open(10, Orders), Open(11, Orders), Open(12, Billing), Open(14, facilitator)]);

        // Inventory waits on orders too, in another conversation: exchange 13 is not here.
        WaitingEdge[] edges =
            [new(Orders, Me, 11), new(Orders, Me, 10), new(Billing, Orders, 12), new(Inventory, Orders, 13), new(facilitator, Orders, 14)];

        var questions = Assert.Single(WaitingOnYou.From(export, edges, Me)).Questions;

        Assert.Equal([Billing], questions.Single(q => q.Exchange == 10).HeldUp);
        Assert.Empty(questions.Single(q => q.Exchange == 11).HeldUp);

        var inbox = Inbox.Build(Me, edges, [export], [], [], 7, 0, Now.AddDays(-7), Now.AddDays(1));

        Assert.Equal([Billing], inbox.Rows.Single(r => r.Exchange == 10).HeldUp);
        Assert.Empty(inbox.Rows.Single(r => r.Exchange == 11).HeldUp);

        // The person writes back on 10 and is answered: 11 is now the first in the list, whose order is by the latest words.
        var answered = export with { Messages = [.. export.Messages, Asked(5, 10, Me, Orders), Asked(6, 10, Orders, Me)] };

        questions = Assert.Single(WaitingOnYou.From(answered, edges, Me)).Questions;
        inbox = Inbox.Build(Me, edges, [answered], [], [], 7, 0, Now.AddDays(-7), Now.AddDays(1));

        Assert.Equal([Billing], questions.Single(q => q.Exchange == 11).HeldUp);
        Assert.Empty(questions.Single(q => q.Exchange == 10).HeldUp);
        Assert.Equal([Billing], inbox.Rows.Single(r => r.Exchange == 11).HeldUp);
        Assert.Empty(inbox.Rows.Single(r => r.Exchange == 10).HeldUp);
    }

    [Fact]
    public void The_transcript_shows_every_step_beneath_its_request_and_the_file_gives_them_whole()
    {
        string[] five = [Two[0], "two", "three", "four", "five"];
        var export = new ConversationExport(
            [
                Asked(1, 10, Orders, Me),
                new(2, 10, MessageType.Clarify, Me, Orders, "human", """{"text":"why?"}""", "talk", Now.AddMinutes(2), null)
            ],
            [Open(10, Orders, five)]);

        var drawn = Reading.Lines(export).Where(l => l.Kind == LineKind.Annotation).ToList();

        Assert.Equal(
            ["Next: Merge pull/155", "Then: two", "Then: three", "Then: four", "Then: five"],
            drawn.Select(l => l.Text.Trim()).Where(text => text.StartsWith("Next", StringComparison.Ordinal) || text.StartsWith("Then", StringComparison.Ordinal)));
        Assert.All(drawn, line => Assert.StartsWith("    ", line.Text, StringComparison.Ordinal));

        var file = Transcript.Write("talk", "alpha", export);

        Assert.Contains("  Next: " + Two[0] + Environment.NewLine + "  Then: two", file, StringComparison.Ordinal);
        Assert.Equal(1, file.Split("Then: five").Length - 1);
    }
}
