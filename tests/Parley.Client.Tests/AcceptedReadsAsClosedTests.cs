using Parley.Client.Rendering;
using Parley.Client.Seating;
using Parley.Core;
using Xunit;

namespace Parley.Client.Tests;

/// <summary>
/// That a request an agent closed with its note after the person's reply reads as "Closed by orders" everywhere, from the
/// record and never from the note's words (SPEC.md §5.6; the person's word, exchange #379).
/// </summary>
/// <remarks>
/// Every note here says nothing about closing, so a surface that read the words could not pass.
/// </remarks>
[Unit]
public sealed class AcceptedReadsAsClosedTests
{
    private static readonly AgentName Orders = AgentName.Create("orders@test");
    private static readonly AgentName Person = AgentName.Create("human-user@test");
    private static readonly DateTimeOffset T0 = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);

    private const string Conversation = "release-141";

    private static Message Said(long id, MessageType type, AgentName from, AgentName to, string payload, DateTimeOffset at, long exchange = 4) =>
        new(id, exchange, type, from, to, "model-a", payload, Conversation, at, null);

    // orders asked the person to merge; the person replied; orders' note closed it at T0 + 10.
    private static ConversationExport Accepted(string? group = null)
    {
        var closed = T0.AddMinutes(10);

        return new ConversationExport(
            [
                Said(1, MessageType.Request, Orders, Person, """{"ask":"Merge PR 141"}""", T0),
                Said(2, MessageType.Clarify, Person, Orders, """{"text":"141 merged"}""", T0.AddMinutes(5)),
                Said(3, MessageType.Clarify, Orders, Person, """{"text":"Thanks."}""", closed),
            ],
            [new ExchangeSnapshot(4, ExchangeState.Closed, T0, closed, ExchangeOutcome.Accepted, null, group, Orders)],
            null);
    }

    [Fact]
    public void The_exchange_reads_closed_by_the_agent_after_the_persons_reply()
    {
        Assert.Equal("closed by orders after your reply", Reading.State(Accepted().Exchanges[0]));
    }

    [Fact]
    public void Only_the_requesters_clarify_at_the_instant_it_closed_is_the_closing_note()
    {
        var export = Accepted();

        Assert.False(Reading.IsClosingNote(export.Messages[0], export));
        Assert.False(Reading.IsClosingNote(export.Messages[1], export));
        Assert.True(Reading.IsClosingNote(export.Messages[2], export));
    }

    [Fact]
    public void The_line_beneath_the_note_says_who_closed_it()
    {
        var export = Accepted();
        var lines = Reading.Lines(export).ToList();
        var noteHeader = lines.FindIndex(l => l.Kind == LineKind.Header && l.Message == 3);
        var closedBy = lines.FindIndex(l => l.Text.Contains("Closed by orders", StringComparison.Ordinal));

        Assert.True(closedBy > noteHeader, "nothing beneath the note says who closed it");
        Assert.Equal(3, lines[closedBy].Message);
    }

    [Fact]
    public void The_written_transcript_says_who_closed_it_beneath_the_note()
    {
        var written = Transcript.Write(Conversation, "alpha", Accepted());
        var note = written.IndexOf("Thanks.", StringComparison.Ordinal);
        var closedBy = written.IndexOf("Closed by orders", StringComparison.Ordinal);

        Assert.Contains("closed by orders after your reply", written, StringComparison.Ordinal);
        Assert.True(closedBy > note && note > 0, "the written transcript does not say who closed it beneath the note");
    }

    [Fact]
    public void A_todo_the_agent_closed_ends_closed_by_it()
    {
        var export = Accepted(ResultTodos.GroupFor(2));
        var ending = TodoEndings.Of(export.Exchanges[0], export)!;

        Assert.Equal(TodoEndKind.Accepted, ending.Kind);
        Assert.Equal("Closed by orders", TodoEndings.Label(ending));
    }

    [Fact]
    public void A_todo_the_agent_closed_has_no_closed_by_line_beneath_its_note()
    {
        // Its ending is drawn on the to-do itself; a second line beneath the note would say it twice.
        var export = Accepted(ResultTodos.GroupFor(2));
        var note = export.Messages[2];

        Assert.True(Reading.IsClosingNote(note, export));
        Assert.Null(Reading.ClosedBy(note, export));
        Assert.Null(Reading.ClosedByLine(note, export));
        Assert.DoesNotContain(Reading.Lines(export), l => l.Message == 3 && l.Text.Contains("Closed by orders", StringComparison.Ordinal));
    }

    [Fact]
    public void The_inbox_lists_an_accepted_request_under_closed_with_who_closed_it()
    {
        var export = Accepted() with
        {
            Messages = [.. Accepted().Messages.Select(m => m with { DeliveredUtc = m.CreatedUtc })],
        };

        var reading = Inbox.Build(Person, [], [export], [], [], 7, 0, T0.AddDays(-7), T0.AddDays(1));
        var row = Assert.Single(reading.In(InboxView.Closed));

        Assert.Empty(reading.In(InboxView.WaitingOnYou));
        Assert.Equal(4L, row.Exchange);
        Assert.Equal(Ending.Accepted, row.Ended?.How);
        Assert.Equal("Closed by orders", row.Ended?.Words);
    }

    [Fact]
    public void The_inbox_says_closed_by_the_agent()
    {
        var ending = new ExchangeEnding(T0, Ending.Accepted, null, Orders);

        Assert.Equal("Closed by orders", ending.Words);
    }
}
