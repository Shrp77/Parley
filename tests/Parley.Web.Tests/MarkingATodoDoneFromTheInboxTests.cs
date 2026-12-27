using System.Text.Json;
using System.Text.RegularExpressions;
using Parley.Client.Rendering;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>A to-do an agent's Result handed the person (SPEC.md §5.3): labelled on the Inbox, and marked done in one press.</summary>
/// <remarks>
/// The to-do is known from its exchange's group, as the broker reports it, so the same row with no group is a question
/// with no Mark done, and a form naming it sends nothing.
/// </remarks>
[Integration]
public sealed partial class MarkingATodoDoneFromTheInboxTests
{
    private const string Billing = "billing@test";
    private const string Person = "human-user@" + RoadmapConsole.Project;
    private const long Exchange = 41;
    private const long RaisedBy = 40;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("""name="__RequestVerificationToken"[^>]*value="([^"]+)""")]
    private static partial Regex Token();

    private static RoadmapConsole Waiting(string? group)
    {
        var console = new RoadmapConsole();

        console.Broker.Seats = true;
        console.Broker.Registry.Add(new Wire.RegistryRow
        {
            Name = Person,
            Adapter = "parley-console",
            Tier = Wire.AgentTier.Full,
            Status = Wire.AgentStatus.Active,
        });
        console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = "shared", HasOpenExchange = true });
        console.Broker.ExportMessages.Add(new Wire.Message
        {
            Id = 410,
            ExchangeId = Exchange,
            Type = Wire.MessageType.Request,
            From = Billing,
            To = Person,
            ResponderModel = "test",
            PayloadJson = "{\"ask\":" + JsonSerializer.Serialize("Merge billing PR #152") + "}",
            ConversationId = "shared",
            CreatedUtc = "2026-12-01T10:00:00Z",
        });
        console.Broker.ExportExchanges.Add(new Wire.ExchangeSnapshot
        {
            ExchangeId = Exchange,
            State = Wire.ExchangeState.Open,
            OpenedUtc = "2026-12-01T10:00:00Z",
            RequestGroup = group ?? string.Empty,
        });
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = Billing, WaitedOn = Person, ExchangeId = Exchange });

        return console;
    }

    private static FormUrlEncodedContent Done(string page) => new(
    [
        new("__RequestVerificationToken", Token().Match(page).Groups[1].Value),
        new("For", RoadmapConsole.Project),
        new("Exchange", Exchange.ToString(System.Globalization.CultureInfo.InvariantCulture)),
    ]);

    [Fact]
    public async Task A_todo_is_labelled_names_the_result_it_came_with_and_offers_mark_done()
    {
        using var console = Waiting(ResultTodos.GroupFor(RaisedBy));
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

        Assert.Contains("Merge billing PR #152", page, StringComparison.Ordinal);
        Assert.Contains("class=\"svgi todo\"", page, StringComparison.Ordinal);
        Assert.Contains($"<span>{Parley.Web.Pages.InboxModel.ToDo}</span>", page, StringComparison.Ordinal);
        // Opens in place, as every other exchange reference on the console does.
        Assert.Contains($"class=\"exchange-ref\" data-exchange=\"{RaisedBy}\"", page, StringComparison.Ordinal);
        Assert.Contains("?handler=Done", page, StringComparison.Ordinal);
        Assert.Contains("Mark done", page, StringComparison.Ordinal);

        // Marking the last one done can close the conversation (SPEC.md §5.0), so the button says so before it is pressed.
        Assert.Contains(System.Net.WebUtility.HtmlEncode(ResultTodos.AgreesToClose), page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Held_steps_stand_under_the_row_and_the_buttons_say_what_they_do_to_them()
    {
        using var console = Waiting(ResultTodos.GroupFor(RaisedBy));
        console.Broker.ExportExchanges[0].HeldSteps.AddRange(["Merge https://example.com/shop/billing/pull/155", "two", "three", "four", "five"]);
        console.Broker.ExportExchanges[0].Requester = Billing;
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);
        var line = Regex.Match(page, "<summary class=\"dgrid-line\">.*?</summary>", RegexOptions.Singleline, TimeSpan.FromSeconds(1)).Value;
        var opened = page[page.IndexOf("class=\"dgrid-detail\"", StringComparison.Ordinal)..];

        // Three on the row, so they are seen before it is opened; all of them with the message.
        Assert.Contains("<li><b>Next</b><bdi>Merge pull/155</bdi></li>", line, StringComparison.Ordinal);
        Assert.Contains("<bdi>and 2 more</bdi>", line, StringComparison.Ordinal);
        Assert.DoesNotContain("<bdi>four</bdi>", line, StringComparison.Ordinal);
        Assert.Contains("<li><b>Then</b><bdi>five</bdi></li>", opened, StringComparison.Ordinal);

        Assert.Contains($"closes it and {HeldStepWords.DoneOpens}. <b>Close</b> closes it without an answer and ends the 5 steps after it too", opened, StringComparison.Ordinal);
        Assert.Contains("As Blocked, it ends the 5 steps after it too; as anything else,", opened, StringComparison.Ordinal);

        // Asked back about, it waits on the agent and still holds them.
        (console.Broker.Edges[0].Waiter, console.Broker.Edges[0].WaitedOn) = (Person, Billing);
        var flight = await client.GetStringAsync(new Uri("/Inbox?view=flight", UriKind.Relative), Ct);

        Assert.Contains("<li><b>Next</b><bdi>Merge pull/155</bdi></li>", flight, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mark_done_sends_the_persons_done_result_and_says_so()
    {
        using var console = Waiting(ResultTodos.GroupFor(RaisedBy));
        using var client = console.CreateClient();

        var before = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

        using var form = Done(before);
        using var response = await client.PostAsync(new Uri("/Inbox?handler=Done", UriKind.Relative), form, Ct);
        var after = await response.Content.ReadAsStringAsync(Ct);

        var sent = Assert.Single(console.Broker.Resulted, one => one.ExchangeId == Exchange);
        var outcome = JsonDocument.Parse(sent.PayloadJson).RootElement.GetProperty("outcomes")[0];

        Assert.Equal("done", outcome.GetProperty("outcome").GetString());
        Assert.Equal(ResultTodos.DoneWords, outcome.GetProperty("text").GetString());
        Assert.Equal(Person, sent.From);
        Assert.Contains("Marked done", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mark_done_under_a_filter_comes_back_to_the_same_filter()
    {
        // Owner, exchange #180: filtered on a project, marking a to-do done drew the page again with every project, because
        // the form posted to the page with no filters in its address.
        using var console = Waiting(ResultTodos.GroupFor(RaisedBy));
        using var client = console.CreateClient();

        var before = await client.GetStringAsync(new Uri($"/Inbox?scope={RoadmapConsole.Project}&q=billing", UriKind.Relative), Ct);
        var form = Regex.Match(before, "<form [^>]*class=\"reply mark-done\"[^>]*>").Value;
        var action = System.Net.WebUtility.HtmlDecode(Regex.Match(form, "action=\"([^\"]+)\"").Groups[1].Value);

        Assert.Contains("handler=Done", action, StringComparison.Ordinal);
        Assert.Contains($"scope={RoadmapConsole.Project}", action, StringComparison.Ordinal);
        Assert.Contains("q=billing", action, StringComparison.Ordinal);

        // Every address the page posts to carries them, a button's own formaction included: one left out is this bug again.
        var posts = Regex.Matches(before, "(?:action|formaction)=\"(/Inbox\\?[^\"]*handler=[^\"]*)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.True(posts.Count >= 4, $"expected the page's post addresses, found {posts.Count}");
        Assert.All(posts, post => Assert.Contains($"scope={RoadmapConsole.Project}", post, StringComparison.Ordinal));

        using var posted = Done(before);
        using var response = await client.PostAsync(new Uri(action, UriKind.Relative), posted, Ct);
        var after = await response.Content.ReadAsStringAsync(Ct);

        Assert.Contains("Marked done", after, StringComparison.Ordinal);
        Assert.Contains($"Project: {RoadmapConsole.Project}", after, StringComparison.Ordinal);
        Assert.Contains("Search: billing", after, StringComparison.Ordinal);

        // The row a send is pressed in is what the place is kept by (the script), so every row names itself.
        Assert.Contains($"data-place=\"{RoadmapConsole.Project}/{Exchange}\"", before, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_question_is_offered_no_mark_done_and_a_form_naming_it_sends_nothing()
    {
        using var console = Waiting(group: null);
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

        Assert.DoesNotContain("?handler=Done", page, StringComparison.Ordinal);

        using var form = Done(page);
        using var response = await client.PostAsync(new Uri("/Inbox?handler=Done", UriKind.Relative), form, Ct);

        Assert.Empty(console.Broker.Resulted);
        Assert.Contains("not a to-do", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Close_beside_mark_done_closes_a_todo_without_an_answer_and_a_question_not_at_all()
    {
        // Exchange #251: one press, no words, through close_request; to-dos only.
        foreach (var (group, closes) in new[] { (ResultTodos.GroupFor(RaisedBy), true), ((string?)null, false) })
        {
            using var console = Waiting(group);
            using var client = console.CreateClient();

            var page = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

            Assert.Equal(closes, page.Contains("?handler=CloseTodo", StringComparison.Ordinal));

            using var form = Done(page);
            using var response = await client.PostAsync(new Uri("/Inbox?handler=CloseTodo", UriKind.Relative), form, Ct);
            var after = await response.Content.ReadAsStringAsync(Ct);

            Assert.Empty(console.Broker.Resulted);

            if (closes)
            {
                var closed = Assert.Single(console.Broker.ClosedUnanswered);
                Assert.Equal(Exchange, closed.ExchangeId);
                Assert.Equal(string.Empty, closed.Reason);
                Assert.Contains("Closed, and the agent is told.", after, StringComparison.Ordinal);
            }
            else
            {
                Assert.Empty(console.Broker.ClosedUnanswered);
                Assert.Contains("not a to-do", after, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task The_held_up_close_without_answering_closes_no_todo()
    {
        // That act says the conversation stays open; closing the last to-do is the person's yes (SPEC.md §5.0), so a post
        // naming a to-do closes nothing. A question that is not a to-do still closes.
        foreach (var (group, closes) in new[] { (ResultTodos.GroupFor(RaisedBy), false), ((string?)null, true) })
        {
            using var console = Waiting(group);
            using var client = console.CreateClient();

            var page = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

            using var form = Done(page);
            using var response = await client.PostAsync(new Uri("/Inbox?handler=Close", UriKind.Relative), form, Ct);
            var after = await response.Content.ReadAsStringAsync(Ct);

            Assert.Equal(closes ? 1 : 0, console.Broker.ClosedUnanswered.Count);
            Assert.Contains(closes ? "Closed, and they have been told." : "That is a to-do, so nothing was closed.", after, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_held_up_close_refuses_a_todo_the_person_asked_back_on()
    {
        // Asked back on, the to-do waits on the agent and is on no list of what the person owes, yet its close is still their
        // yes to a waiting poll; the refusal reads the exchange's own group (lens 1, 2 and 3 on f9eecd9b).
        using var console = Waiting(ResultTodos.GroupFor(RaisedBy));
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

        // The person asks back on it from elsewhere after this page was drawn.
        console.Broker.Edges.Clear();
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = Person, WaitedOn = Billing, ExchangeId = Exchange });

        using var form = Done(page);
        using var response = await client.PostAsync(new Uri("/Inbox?handler=Close", UriKind.Relative), form, Ct);
        var after = await response.Content.ReadAsStringAsync(Ct);

        Assert.Empty(console.Broker.ClosedUnanswered);
        Assert.Contains("That is a to-do, so nothing was closed.", after, StringComparison.Ordinal);
        Assert.Contains("if you asked back on it, the agent answers first.", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_conversation_pages_close_refuses_a_todo_the_person_asked_back_on()
    {
        // Its button is drawn only while the to-do waits on the person, and the terminal's and Inbox's Close check the same,
        // so a post naming one the person has since asked back on closes nothing (lens 3 on 14eb0205).
        using var console = Waiting(ResultTodos.GroupFor(RaisedBy));
        using var client = console.CreateClient();

        var detail = $"/Conversations/Detail?project={RoadmapConsole.Project}&id=shared";
        var page = await client.GetStringAsync(new Uri(detail, UriKind.Relative), Ct);

        console.Broker.Edges.Clear();
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = Person, WaitedOn = Billing, ExchangeId = Exchange });

        using var form = new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", Token().Match(page).Groups[1].Value),
            new("Finishing", Exchange.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("Pressed", "CloseTodo"),
        ]);
        using var response = await client.PostAsync(new Uri(detail + "&handler=CloseTodo", UriKind.Relative), form, Ct);
        var after = await response.Content.ReadAsStringAsync(Ct);

        Assert.Empty(console.Broker.ClosedUnanswered);
        Assert.Contains("Nothing was closed: that is not a to-do waiting on you in this conversation.", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_conversation_pages_close_closes_a_todo_and_refuses_anything_else()
    {
        foreach (var (group, closes) in new[] { (ResultTodos.GroupFor(RaisedBy), true), ((string?)null, false) })
        {
            using var console = Waiting(group);
            using var client = console.CreateClient();

            var detail = $"/Conversations/Detail?project={RoadmapConsole.Project}&id=shared";
            var page = await client.GetStringAsync(new Uri(detail, UriKind.Relative), Ct);

            Assert.Equal(closes, page.Contains($"class=\"close-todo quiet\" data-exchange=\"{Exchange}\"", StringComparison.Ordinal));

            using var form = new FormUrlEncodedContent(
            [
                new("__RequestVerificationToken", Token().Match(page).Groups[1].Value),
                new("Finishing", Exchange.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new("Pressed", "CloseTodo"),
            ]);
            using var response = await client.PostAsync(new Uri(detail + "&handler=CloseTodo", UriKind.Relative), form, Ct);
            var after = await response.Content.ReadAsStringAsync(Ct);

            Assert.Equal(closes ? 1 : 0, console.Broker.ClosedUnanswered.Count);
            Assert.Contains(closes ? "Closed, and the agent is told." : "not a to-do waiting on you", after, StringComparison.Ordinal);

            // Exchange 257: a Close that went leaves the composer as the person had it, its entry saying how it ended; a
            // refusal keeps it open, in plain view.
            Assert.Contains($"data-keep-open=\"{(closes ? "false" : "true")}\"", after, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_link_carrying_a_handler_cannot_turn_one_button_into_the_other()
    {
        // The address picks the handler, and a link can carry one in any case; the form says which button was pressed.
        foreach (var (carried, pressed) in new[] { ("MarkDone", "CloseTodo"), ("CloseTodo", "MarkDone") })
        {
            using var console = Waiting(ResultTodos.GroupFor(RaisedBy));
            using var client = console.CreateClient();

            var detail = $"/Conversations/Detail?project={RoadmapConsole.Project}&id=shared";
            var page = await client.GetStringAsync(new Uri($"{detail}&Handler={carried}", UriKind.Relative), Ct);

            using var form = new FormUrlEncodedContent(
            [
                new("__RequestVerificationToken", Token().Match(page).Groups[1].Value),
                new("Finishing", Exchange.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new("Pressed", pressed),
            ]);
            using var response = await client.PostAsync(
                new Uri($"{detail}&Handler={carried}&handler={pressed}", UriKind.Relative), form, Ct);
            var after = await response.Content.ReadAsStringAsync(Ct);

            Assert.Empty(console.Broker.Resulted);
            Assert.Empty(console.Broker.ClosedUnanswered);
            Assert.Contains("because this page's address belongs to another button", System.Net.WebUtility.HtmlDecode(after), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_conversation_pages_waiting_panel_tags_a_todo_and_not_a_question()
    {
        // A to-do is said to be one on every list of what waits on the person, the conversation page's included (lens 3).
        foreach (var (group, tagged) in new[] { (ResultTodos.GroupFor(RaisedBy), true), ((string?)null, false) })
        {
            using var console = Waiting(group);
            using var client = console.CreateClient();

            var page = await client.GetStringAsync(
                new Uri($"/Conversations/Detail?project={RoadmapConsole.Project}&id=shared", UriKind.Relative), Ct);
            var panel = page[page.IndexOf("id=\"waiting-where\"", StringComparison.Ordinal)..];

            Assert.Equal(tagged, panel.Contains("<span class=\"waiting-todo\">To do</span>", StringComparison.Ordinal));
        }
    }
}
