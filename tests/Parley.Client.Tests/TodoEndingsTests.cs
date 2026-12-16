using Parley.Client.Rendering;
using Parley.Core;
using Xunit;

namespace Parley.Client.Tests;

/// <summary>
/// How a to-do ended shows on the to-do, and the messages that only say so are not drawn (SPEC.md §5.3, exchange #251).
/// </summary>
/// <remarks>
/// One rule for the web console and the terminal (<see cref="TodoEndings"/>), so each case is held here once, and the
/// terminal's layout (<see cref="Reading.Lines(ConversationExport, TimeZoneInfo?, string?, IReadOnlyList{SharedFile}?)"/>)
/// is held to it.
/// </remarks>
[Unit]
public sealed class TodoEndingsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 13, 9, 41, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Ended = new(2026, 12, 16, 14, 40, 0, TimeSpan.Zero);
    private static readonly AgentName Billing = AgentName.Create("billing@alpha");
    private static readonly AgentName Person = AgentName.Create("human-user@alpha");

    private const long Todo = 10;
    private static readonly string Group = ResultTodos.GroupFor(7);

    private static Message Ask(long id, long exchange) =>
        new(id, exchange, MessageType.Request, Billing, Person, "claude-opus", """{"ask":"Merge billing PR #152"}""", "c-1", T0, null);

    private static Message Said(long id, long exchange, AgentName from, AgentName to, string responder, string payload) =>
        new(id, exchange, MessageType.Result, from, to, responder, payload, "c-1", Ended, null);

    private static string Result(string outcome, string text) =>
        $$"""{"outcomes":[{"id":"request","outcome":"{{outcome}}","text":"{{text}}"}]}""";

    private static Message PersonsResult(string outcome, string text) =>
        Said(2, Todo, Person, Billing, "parley-console", Result(outcome, text));

    private static IEnumerable<Message> BrokerClosed(string text) =>
    [
        Said(2, Todo, Person, Billing, Responder.Broker, Result("closed", text)),
        Said(3, Todo, Billing, Person, Responder.Broker, Result("closed", text)),
    ];

    private static ConversationExport Export(ExchangeOutcome? outcome, IEnumerable<Message> after, string? group = null, long? settledBy = null) =>
        new(
            [Ask(1, Todo), .. after],
            [new ExchangeSnapshot(Todo, outcome is null ? ExchangeState.Open : ExchangeState.Closed, T0, outcome is null ? null : Ended, outcome, settledBy, group ?? Group, Billing)]);

    [Fact]
    public void Mark_done_is_done_on_the_todo_and_its_result_folds()
    {
        foreach (var words in new[] { ResultTodos.DoneWords, string.Empty })
        {
            var export = Export(ExchangeOutcome.Complete, [PersonsResult("done", words)]);

            var ending = Assert.IsType<TodoEnding>(TodoEndings.Of(export.Exchanges[0], export));

            Assert.Equal(TodoEndKind.Done, ending.Kind);
            Assert.Equal(Ended, ending.AtUtc);
            Assert.True(TodoEndings.Folds(export.Messages[1], export));
            Assert.False(TodoEndings.Folds(export.Messages[0], export));
        }
    }

    [Fact]
    public void A_result_with_the_persons_own_words_is_drawn_and_the_todo_still_says_how_it_ended()
    {
        // Words are something said, not a state (FR-003): only Mark done's fixed words fold.
        var done = Export(ExchangeOutcome.Complete, [PersonsResult("done", "Merged, and I told support too.")]);
        var answered = Export(ExchangeOutcome.Complete, [PersonsResult("answered", "Not needed: it was merged already.")]);

        Assert.False(TodoEndings.Folds(done.Messages[1], done));
        Assert.Equal(TodoEndKind.Done, TodoEndings.Of(done.Exchanges[0], done)!.Kind);

        Assert.False(TodoEndings.Folds(answered.Messages[1], answered));
        Assert.Equal(TodoEndKind.Answered, TodoEndings.Of(answered.Exchanges[0], answered)!.Kind);
    }

    [Fact]
    public void Close_is_closed_and_both_broker_notices_fold()
    {
        var export = Export(ExchangeOutcome.Closed, BrokerClosed(ClosedWords.Request));

        Assert.Equal(TodoEndKind.Closed, TodoEndings.Of(export.Exchanges[0], export)!.Kind);
        Assert.True(TodoEndings.Folds(export.Messages[1], export));
        Assert.True(TodoEndings.Folds(export.Messages[2], export));
    }

    [Fact]
    public void A_todo_closed_with_its_conversation_says_so()
    {
        var export = Export(ExchangeOutcome.Closed, BrokerClosed("The person running the deployment closed conversation c-1 before this was finished."));

        var ending = TodoEndings.Of(export.Exchanges[0], export)!;

        Assert.Equal(TodoEndKind.ClosedWithConversation, ending.Kind);
        Assert.Equal("Closed with the conversation", TodoEndings.Label(ending));
        Assert.All(export.Messages.Skip(1), message => Assert.True(TodoEndings.Folds(message, export)));
    }

    [Fact]
    public void A_participant_cannot_pass_for_the_broker_by_its_words()
    {
        // The broker's sentence in an agent's own Result is the agent's words: it is drawn, and it decides nothing.
        var export = Export(ExchangeOutcome.Complete, [Said(2, Todo, Person, Billing, "parley-console", Result("done", ClosedWords.Request))]);

        Assert.False(TodoEndings.Folds(export.Messages[1], export));
        Assert.Equal(TodoEndKind.Done, TodoEndings.Of(export.Exchanges[0], export)!.Kind);
    }

    [Fact]
    public void Settled_says_who_settled_it_and_where()
    {
        var export = Export(ExchangeOutcome.Settled, [], settledBy: 12);

        var ending = TodoEndings.Of(export.Exchanges[0], export)!;

        Assert.Equal(TodoEndKind.Settled, ending.Kind);
        Assert.Equal("Settled by billing@alpha in exchange #12", TodoEndings.Label(ending));
    }

    [Fact]
    public void A_pruned_todo_still_says_how_it_ended()
    {
        // Retention removed the words; the record says how and when it closed.
        Assert.Equal(TodoEndKind.Done, TodoEndings.Of(Export(ExchangeOutcome.Complete, []).Exchanges[0], Export(ExchangeOutcome.Complete, []))!.Kind);
        Assert.Equal(TodoEndKind.Closed, TodoEndings.Of(Export(ExchangeOutcome.Closed, []).Exchanges[0], Export(ExchangeOutcome.Closed, []))!.Kind);
    }

    [Fact]
    public void Nothing_folds_once_retention_has_taken_the_todos_request()
    {
        // The state sits on the Request; with that gone, folding the Result would leave no trace of the to-do at all.
        foreach (var export in new[]
        {
            Export(ExchangeOutcome.Complete, [PersonsResult("done", ResultTodos.DoneWords)]),
            Export(ExchangeOutcome.Closed, BrokerClosed(ClosedWords.Request)),
        })
        {
            var pruned = export with { Messages = [.. export.Messages.Skip(1)] };

            Assert.All(pruned.Messages, message => Assert.False(TodoEndings.Folds(message, pruned)));
            Assert.NotEmpty(Reading.Lines(pruned, TimeZoneInfo.Utc));
        }
    }

    [Fact]
    public void Once_the_request_is_pruned_the_state_sits_on_what_is_left()
    {
        var export = Export(ExchangeOutcome.Complete, [PersonsResult("done", ResultTodos.DoneWords)]);
        var pruned = export with { Messages = [.. export.Messages.Skip(1)] };

        Assert.True(TodoEndings.CarriesState(pruned.Messages[0], pruned));
        Assert.False(TodoEndings.CarriesState(export.Messages[1], export));

        var lines = Reading.Lines(pruned, TimeZoneInfo.Utc);

        Assert.Contains(lines, line => line.Kind == LineKind.Annotation && line.Text.Trim() == "Done · 16 Dec 14:40" && line.Message == 2);
    }

    [Fact]
    public void A_close_that_carries_the_persons_reason_is_drawn()
    {
        // The reason is the person's own words (FR-003); the bare notice says nothing the state does not.
        var export = Export(ExchangeOutcome.Closed, BrokerClosed(ClosedWords.Request + ClosedWords.Reason + "already merged by hand"));

        Assert.Equal(TodoEndKind.Closed, TodoEndings.Of(export.Exchanges[0], export)!.Kind);
        Assert.All(export.Messages.Skip(1), message => Assert.False(TodoEndings.Folds(message, export)));
        Assert.Contains(Reading.Lines(export, TimeZoneInfo.Utc), line => line.Text.Contains("already merged by hand", StringComparison.Ordinal));
    }

    [Fact]
    public void A_result_on_a_todo_still_open_folds_nothing()
    {
        var export = Export(null, [PersonsResult("done", ResultTodos.DoneWords)]);

        Assert.False(TodoEndings.Folds(export.Messages[1], export));
    }

    [Fact]
    public void Only_the_done_outcome_folds_even_with_no_words()
    {
        var export = Export(ExchangeOutcome.Complete, [PersonsResult("answered", string.Empty)]);

        Assert.False(TodoEndings.Folds(export.Messages[1], export));
    }

    [Fact]
    public void An_open_todo_and_any_other_exchange_have_no_ending_and_fold_nothing()
    {
        var open = Export(null, []);
        var question = Export(ExchangeOutcome.Complete, [PersonsResult("done", ResultTodos.DoneWords)], group: string.Empty);
        var role = Export(ExchangeOutcome.Closed, BrokerClosed(ClosedWords.Request), group: "3f9a0c1d2e4b5a6c");

        Assert.Null(TodoEndings.Of(open.Exchanges[0], open));
        Assert.Null(TodoEndings.Of(question.Exchanges[0], question));
        Assert.Null(TodoEndings.Of(role.Exchanges[0], role));
        Assert.False(TodoEndings.Folds(question.Messages[1], question));
        Assert.All(role.Messages, message => Assert.False(TodoEndings.Folds(message, role)));
    }

    [Fact]
    public void The_line_is_the_state_then_the_time_in_the_readers_zone()
    {
        var ending = new TodoEnding(TodoEndKind.Done, Ended);

        Assert.Equal("Done · 16 Dec 14:40", TodoEndings.Line(ending, TimeZoneInfo.Utc));
        Assert.Equal("Closed · 16 Dec 14:40", TodoEndings.Line(ending with { Kind = TodoEndKind.Closed }, TimeZoneInfo.Utc));
    }

    [Fact]
    public void The_terminal_lays_out_no_entry_for_mark_done_and_says_the_state_under_the_todo()
    {
        var export = Export(ExchangeOutcome.Complete, [PersonsResult("done", ResultTodos.DoneWords)]);

        var lines = Reading.Lines(export, TimeZoneInfo.Utc);

        Assert.Single(lines, line => line.Kind == LineKind.Header);
        Assert.DoesNotContain(lines, line => line.Message == 2);
        Assert.Contains(lines, line => line.Kind == LineKind.Annotation && line.Text.Trim() == "Done · 16 Dec 14:40" && line.Message == 1);
    }

    [Fact]
    public void The_terminal_lays_out_the_persons_own_words_on_a_todo()
    {
        var export = Export(ExchangeOutcome.Complete, [PersonsResult("answered", "Not needed: merged already.")]);

        var lines = Reading.Lines(export, TimeZoneInfo.Utc);

        Assert.Equal(2, lines.Count(line => line.Kind == LineKind.Header));
        Assert.Contains(lines, line => line.Text.Trim() == "Answered · 16 Dec 14:40");
    }
}
