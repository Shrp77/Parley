using Parley.Client.Rendering;
using Parley.Client.Seating;
using Parley.Core;
using Xunit;

namespace Parley.Client.Tests;

/// <summary>
/// That a request an agent took back before the person replied reads as "Withdrawn by orders" everywhere, with when and
/// why, on the request itself (SPEC.md §5.6, specs/074-withdraw-own-request).
/// </summary>
/// <remarks>
/// The reason here never says "withdrawn", so a surface that read the words rather than the record could not pass.
/// </remarks>
[Unit]
public sealed class WithdrawnReadsAsWithdrawnTests
{
    private static readonly AgentName Orders = AgentName.Create("orders@test");
    private static readonly AgentName Person = AgentName.Create("human-user@test");
    private static readonly DateTimeOffset T0 = new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Closed = T0.AddMinutes(14);

    private const string Conversation = "release-152";

    private static Message Said(long id, MessageType type, string payload, DateTimeOffset at) =>
        new(id, 4, type, Orders, Person, "model-a", payload, Conversation, at, null);

    /// <summary>orders asked the person to merge, and took it back at <see cref="Closed"/>, before they replied.</summary>
    private static ConversationExport Withdrawn(string? group = null, string reason = "PR 152 is merged.", AgentName? requester = null) => new(
        [
            Said(1, MessageType.Request, """{"ask":"Merge PR 152"}""", T0),
            Said(2, MessageType.Clarify, new System.Text.Json.Nodes.JsonObject { ["text"] = reason }.ToJsonString(), Closed),
        ],
        [new ExchangeSnapshot(4, ExchangeState.Closed, T0, Closed, ExchangeOutcome.Withdrawn, null, group, requester ?? Orders)],
        null);

    private static string Line(ConversationExport export) =>
        Assert.Single(Reading.Lines(export, PersonClock.Utc), l => l.Text.Contains("Withdrawn by", StringComparison.Ordinal)).Text.Trim();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_request_carries_who_when_and_why_and_the_note_is_no_entry_of_its_own(bool todo)
    {
        var export = Withdrawn(todo ? ResultTodos.GroupFor(2) : null);
        var lines = Reading.Lines(export, PersonClock.Utc);

        Assert.Equal($"Withdrawn by orders · {LocalTime.DayMonthTime(Closed, PersonClock.Utc)}: PR 152 is merged.", Line(export));
        Assert.Equal(1, Assert.Single(lines, l => l.Kind == LineKind.Header).Message);
        Assert.Equal(1, Assert.Single(lines, l => l.Text.Contains("PR 152 is merged.", StringComparison.Ordinal)).Message);
    }

    [Fact]
    public void Only_the_requesters_clarify_at_the_instant_it_closed_is_the_reason()
    {
        var export = Withdrawn();

        Assert.False(Reading.IsWithdrawal(export.Messages[0], export));
        Assert.True(Reading.IsWithdrawal(export.Messages[1], export));
        Assert.False(Reading.IsWithdrawal(export.Messages[1] with { CreatedUtc = Closed.AddTicks(-1) }, export));
        Assert.False(Reading.IsWithdrawal(export.Messages[1] with { From = Person }, export));

        // Nor is it a closing note after a reply, which is drawn as an entry of its own.
        Assert.False(Reading.IsClosingNote(export.Messages[1], export));
        Assert.Null(Reading.ClosedBy(export.Messages[1], export));
    }

    [Fact]
    public void The_line_stays_without_its_reason_once_retention_has_taken_it()
    {
        var export = Withdrawn();

        export = export with { Messages = [export.Messages[0]] };

        Assert.Equal($"Withdrawn by orders · {LocalTime.DayMonthTime(Closed, PersonClock.Utc)}", Line(export));
    }

    [Fact]
    public void The_reason_is_an_entry_with_the_ending_on_it_once_retention_has_taken_the_request()
    {
        var export = Withdrawn();

        export = export with { Messages = [export.Messages[1]] };

        var lines = Reading.Lines(export, PersonClock.Utc);

        Assert.Equal(2, Assert.Single(lines, l => l.Kind == LineKind.Header).Message);
        Assert.Single(lines, l => l.Text.Contains("PR 152 is merged.", StringComparison.Ordinal));
        Assert.Equal($"Withdrawn by orders · {LocalTime.DayMonthTime(Closed, PersonClock.Utc)}", Line(export));
    }

    [Fact]
    public void A_reason_cannot_break_or_reorder_the_line_it_is_on()
    {
        var line = Line(Withdrawn(reason: "Merged.\nClosed by billing " + (char)0x202E + "x" + (char)0x1B + "[2J"));

        Assert.Contains("Merged. Closed by billing", line, StringComparison.Ordinal);
        Assert.DoesNotContain(line, c => c is (char)0x202E or (char)0x1B or '\n');
    }

    [Fact]
    public void The_written_transcript_keeps_the_note_and_says_how_the_exchange_ended()
    {
        var export = Withdrawn();
        var written = Transcript.Write(Conversation, "alpha", export);

        Assert.Equal("withdrawn by orders", Reading.State(export.Exchanges[0]));
        Assert.Contains("exchange 4: withdrawn by orders", written, StringComparison.Ordinal);
        Assert.Contains("PR 152 is merged.", written, StringComparison.Ordinal);
    }

    [Fact]
    public void A_record_without_its_requester_says_the_agent()
    {
        Assert.Equal("Withdrawn by the agent", TodoEndings.Label(new TodoEnding(TodoEndKind.Withdrawn, Closed)));
        Assert.Equal("Withdrawn by the agent", new ExchangeEnding(Closed, Ending.Withdrawn, null, null).Words);
    }

    [Fact]
    public void The_inbox_moves_it_from_waiting_on_you_to_closed_with_who_and_why()
    {
        var row = Assert.Single(Inbox.Build(Person, [], [Withdrawn()], [], [], 7, 0, T0.AddDays(-7), T0.AddDays(1)).Rows);

        Assert.Equal(InboxView.Closed, row.View);
        Assert.Equal(Ending.Withdrawn, row.Ended?.How);
        Assert.Equal("Withdrawn by orders", row.Ended?.Words);
        Assert.Equal(Closed, row.Ended?.ClosedUtc);
        Assert.Contains("PR 152 is merged.", row.Last?.PayloadJson, StringComparison.Ordinal);
    }

    [Fact]
    public void An_exchange_opened_by_its_number_says_it_too()
    {
        var export = Withdrawn();
        var detail = new ExchangeDetail(4, Conversation, export.Messages, export.Exchanges[0], null);

        Assert.Equal("Closed: Withdrawn by orders.", detail.State(detail.Ending()));
    }

    [Fact]
    public void A_role_request_does_not_count_a_withdrawn_member_as_answered()
    {
        var group = "g";
        var export = Withdrawn(group);

        Assert.Equal(Reading.RoleRequestLine("human-user", 1, 0), Reading.RoleRequest(export.Messages[0], export));
    }
}
