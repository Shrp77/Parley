using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>
/// How a to-do ended shows on its own entry, with no entry for the message that only said so, and Close sits beside Mark
/// done on a to-do (SPEC.md §5.3, exchange #251).
/// </summary>
[Integration]
public sealed class TodoStateOnTheEntryTests
{
    private const string Billing = "billing@test";
    private const string Person = "human-user@" + TranscriptConsole.Project;

    private static readonly Uri PageUri = new(
        $"/Conversations/Detail?project={TranscriptConsole.Project}&id=shared", UriKind.Relative);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Said(TranscriptConsole console, long id, long exchange, string from, string to, string responder, string payload) =>
        console.Broker.Messages.Add(new Wire.Message
        {
            Id = id,
            ExchangeId = exchange,
            Type = Wire.MessageType.Result,
            From = from,
            To = to,
            ResponderModel = responder,
            PayloadJson = payload,
            ConversationId = "shared",
            CreatedUtc = "2026-09-19T14:40:00Z",
        });

    private static void Ended(TranscriptConsole console, long exchange, Wire.ExchangeOutcome outcome)
    {
        var snapshot = console.Broker.Exchanges.Single(e => e.ExchangeId == exchange);

        snapshot.State = Wire.ExchangeState.Closed;
        snapshot.Outcome = outcome;
        snapshot.ClosedUtc = "2026-09-19T14:40:00Z";
    }

    private static TranscriptConsole Todos()
    {
        var console = new TranscriptConsole();

        // Exchange 1: a to-do marked done. 3: a to-do the person closed. 5: a to-do still open. 6: an ordinary question.
        foreach (var (id, ask) in new[] { (1L, "Merge billing PR #152"), (3L, "Approve the staging deploy"), (5L, "Tell support it is live") })
        {
            console.Broker.Request(id, Billing, Person, ask);
            console.Broker.Exchanges.Single(e => e.ExchangeId == id).RequestGroup = ResultTodos.GroupFor(90);
        }

        console.Broker.Request(6, Billing, Person, "Old invoices too?");

        Said(console, 2, 1, Person, Billing, "parley-console", """{"outcomes":[{"id":"request","outcome":"done","text":"Done."}]}""");
        Ended(console, 1, Wire.ExchangeOutcome.Complete);

        var closed = $$"""{"outcomes":[{"id":"request","outcome":"closed","text":"{{ClosedWords.Request}}"}],"closed_by":"person"}""";
        Said(console, 4, 3, Person, Billing, Responder.Broker, closed);
        Said(console, 7, 3, Billing, Person, Responder.Broker, closed);
        Ended(console, 3, Wire.ExchangeOutcome.Closed);

        foreach (var exchange in new[] { 5L, 6L })
        {
            console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = Billing, WaitedOn = Person, ExchangeId = exchange });
        }

        return console;
    }

    [Fact]
    public async Task A_todo_that_ended_shows_how_and_when_on_its_entry_and_nothing_is_added_below()
    {
        using var console = Todos();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);

        // The person's "Done." and both of the broker's closed notices are not entries, nor ticks on the timeline.
        foreach (var folded in new[] { 2, 4, 7 })
        {
            Assert.DoesNotContain($"id=\"m{folded}\"", page, StringComparison.Ordinal);
            Assert.DoesNotContain($"href=\"#m{folded}\"", page, StringComparison.Ordinal);
        }

        Assert.Contains("class=\"todo-state done\"", page, StringComparison.Ordinal);
        Assert.Contains("<span>Done</span>", page, StringComparison.Ordinal);
        Assert.Contains("<span>Closed</span>", page, StringComparison.Ordinal);

        // A to-do the person closed is not faded as closed unfinished: its state says how it ended.
        var closedEntry = page[page.IndexOf("id=\"m3\"", StringComparison.Ordinal)..page.IndexOf("id=\"m5\"", StringComparison.Ordinal)];
        var closedTag = System.Text.RegularExpressions.Regex.Match(page, "<li id=\"m3\"[^>]*>").Value;

        Assert.NotEmpty(closedTag);
        Assert.DoesNotContain("ghosted", closedTag, StringComparison.Ordinal);
        Assert.DoesNotContain("closed by a person", closedEntry, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Close_is_offered_beside_mark_done_on_an_open_todo_and_nowhere_else()
    {
        using var console = Todos();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);

        Assert.Contains("class=\"close-todo quiet\" data-exchange=\"5\"", page, StringComparison.Ordinal);
        Assert.Contains("class=\"mark-done tonal\" data-exchange=\"5\"", page, StringComparison.Ordinal);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(page, "class=\"close-todo quiet\""));

        // An ordinary question keeps its one Mark as done, as before.
        Assert.Contains("class=\"mark-done quiet\" data-exchange=\"6\">Mark as done</button>", page, StringComparison.Ordinal);

        // Each button says what it sends before it is pressed, and that the last one can vote yes (SPEC.md §5.0).
        Assert.Contains(System.Net.WebUtility.HtmlEncode(ResultTodos.AgreesToClose), page, StringComparison.Ordinal);
        Assert.Contains("id=\"close-todo\"", page, StringComparison.Ordinal);

        // Each form says which button it is; a handler refuses any other (see the next test).
        Assert.Contains("name=\"Pressed\" value=\"MarkDone\"", page, StringComparison.Ordinal);
        Assert.Contains("name=\"Pressed\" value=\"CloseTodo\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public void The_buttons_set_their_handler_rather_than_add_one_to_the_address()
    {
        // A link carrying &handler=MarkDone would otherwise run first, so Close would send Mark done (and the reverse).
        var page = ScriptSource.Page("src/Parley.Web/Pages/Conversations/Detail.cshtml");

        Assert.DoesNotContain("\"&handler=", page, StringComparison.Ordinal);
        Assert.Contains("searchParams.set(\"handler\"", page, StringComparison.Ordinal);
        Assert.Contains("key.toLowerCase() === \"handler\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Mark_done_and_close_keep_the_entry_where_it_was_rather_than_open_at_the_end()
    {
        // Exchange #257: the page that answers the press opened at the newest message, so the person lost their place.
        var page = ScriptSource.Page("src/Parley.Web/Pages/Conversations/Detail.cshtml");

        Assert.Equal(2, page.Split("window.parleyHeldEntry.hold(", StringSplitOptions.None).Length - 1);
        Assert.Contains("if (window.parleyHeldEntry) { window.parleyHeldEntry.hold(done); }", page, StringComparison.Ordinal);
        Assert.Contains("if (window.parleyHeldEntry) { window.parleyHeldEntry.hold(close); }", page, StringComparison.Ordinal);

        // Only this conversation's own answer uses the place, and only while the entry is on it: a place left by a press
        // answered by another page would otherwise open the next conversation at the top rather than at its newest message.
        Assert.Contains("&& saved.page === page()", page, StringComparison.Ordinal);
        Assert.Contains("&& !window.location.hash", page, StringComparison.Ordinal);
        Assert.Contains("&& document.getElementById(saved.id) ? saved : null;", page, StringComparison.Ordinal);

        var opening = page.IndexOf("var kept = take();", StringComparison.Ordinal);

        Assert.True(opening > 0, "the opening scroll no longer reads the place a press saved");
        Assert.True(
            page.IndexOf("} else if (!window.location.hash) {", opening, StringComparison.Ordinal) > opening,
            "the page goes to the newest message even after a press");
    }
}
