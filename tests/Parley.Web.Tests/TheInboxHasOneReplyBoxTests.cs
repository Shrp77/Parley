using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>An item waiting on the person has one box, and two buttons that say which act each is.</summary>
/// <remarks>
/// <para>
/// <b>The owner, exchanges #130 and #133:</b> a request had a Result box, a second box to ask back and a Close without
/// answering form, and the person closed conversations by mistake. Now one box: Ask back hands the turn to the agent and
/// keeps it open, and is what Enter does; Answer and close sends the words as the person's Result, with the outcome picked
/// as a second press. Done needs no words. Close without answering stays only on All Agents' Held-up work.
/// </para>
/// </remarks>
[Integration]
public sealed partial class TheInboxHasOneReplyBoxTests
{
    private const string Orders = "orders@test";
    private const string Billing = "billing@test";
    private const string Person = "human-user@" + RoadmapConsole.Project;
    private const long Asked = 41;
    private const long Todo = 42;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("""name="__RequestVerificationToken"[^>]*value="([^"]+)""")]
    private static partial Regex Token();

    /// <summary>A console where orders asked the person something (41) and billing handed the person a to-do (42).</summary>
    private static RoadmapConsole Waiting()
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
        Owed(console, Asked, Orders, "Should the notes say the store moves by itself?", group: null);
        Owed(console, Todo, Billing, "Merge billing PR #152", ResultTodos.GroupFor(40));

        return console;
    }

    private static void Owed(RoadmapConsole console, long exchange, string from, string ask, string? group)
    {
        console.Broker.ExportMessages.Add(new Wire.Message
        {
            Id = exchange * 10,
            ExchangeId = exchange,
            Type = Wire.MessageType.Request,
            From = from,
            To = Person,
            ResponderModel = "test",
            PayloadJson = "{\"ask\":" + JsonSerializer.Serialize(ask) + "}",
            ConversationId = "shared",
            CreatedUtc = "2026-12-05T10:00:00Z",
        });
        console.Broker.ExportExchanges.Add(new Wire.ExchangeSnapshot
        {
            ExchangeId = exchange,
            State = Wire.ExchangeState.Open,
            OpenedUtc = "2026-12-05T10:00:00Z",
            RequestGroup = group ?? string.Empty,
        });
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = from, WaitedOn = Person, ExchangeId = exchange });
    }

    /// <summary>The row of one exchange, as drawn.</summary>
    private static string RowOf(string page, string words) =>
        Assert.Single(page.Split("<details class=\"dgrid-row\" role=\"row\""), row => row.Contains(words, StringComparison.Ordinal));

    /// <summary>The one reply form in a row.</summary>
    private static string FormIn(string row) =>
        Regex.Match(row, @"<form[^>]*data-one-box[^>]*>.*?</form>", RegexOptions.Singleline, TimeSpan.FromSeconds(2)).Value;

    private static FormUrlEncodedContent Posted(string page, long exchange, string words, string? verdict = null) => new(
    [
        new("__RequestVerificationToken", Token().Match(page).Groups[1].Value),
        new("For", RoadmapConsole.Project),
        new("Exchange", exchange.ToString(CultureInfo.InvariantCulture)),
        new("Conversation", "shared"),
        new("Ids", "request"),
        new("Texts", words),
        .. verdict is null ? Array.Empty<KeyValuePair<string, string>>() : [new("Verdicts", verdict)],
    ]);

    [Fact]
    public async Task Every_item_owed_has_exactly_one_box()
    {
        using var console = Waiting();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

        foreach (var (words, exchange) in new[] { ("Should the notes say", Asked), ("Merge billing PR #152", Todo) })
        {
            var row = RowOf(page, words);

            Assert.Single(Regex.Matches(row, "<textarea ", RegexOptions.None, TimeSpan.FromSeconds(2)));
            Assert.Single(Regex.Matches(row, "<form[^>]*data-one-box", RegexOptions.None, TimeSpan.FromSeconds(2)));
            Assert.Contains($"<textarea data-composer id=\"r-{exchange}\" name=\"Texts\"", row, StringComparison.Ordinal);
            Assert.DoesNotContain("Send result and close", row, StringComparison.Ordinal);
            Assert.DoesNotContain("Or ask them to clarify", row, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Ask_back_is_the_forms_own_send_and_comes_first_so_enter_never_closes()
    {
        // Enter submits a form with its first submit button, with script (requestSubmit) or without.
        using var console = Waiting();
        using var client = console.CreateClient();

        var form = FormIn(RowOf(await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct), "Should the notes say"));
        var first = Regex.Match(form, """<button type="submit"[^>]*>""", RegexOptions.None, TimeSpan.FromSeconds(2)).Value;

        Assert.Matches("""<form method="post" class="reply one-box" enctype="multipart/form-data" data-one-box data-draft-until-sent action="[^"]*handler=Clarify""", form);
        Assert.Contains("ob-ask", first, StringComparison.Ordinal);
        Assert.Contains("handler=Clarify", first, StringComparison.Ordinal);
        Assert.Contains("Ask back", form, StringComparison.Ordinal);
        Assert.Contains("Enter does this.", form, StringComparison.Ordinal);

        // The box is not required: Done goes with no words.
        Assert.DoesNotContain("required", Regex.Match(form, "<textarea[^>]*>", RegexOptions.None, TimeSpan.FromSeconds(2)).Value, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Answer_and_close_offers_each_outcome_as_a_send_and_no_close_without_answering()
    {
        using var console = Waiting();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);
        var form = FormIn(RowOf(page, "Should the notes say"));
        var menu = Regex.Match(form, """<div class="ob-menu"[^>]*>.*?</div>""", RegexOptions.Singleline, TimeSpan.FromSeconds(2)).Value;

        Assert.Contains("Answer and close", form, StringComparison.Ordinal);
        Assert.Contains("Send and close this request as", menu, StringComparison.Ordinal);

        foreach (var (value, _) in Parley.Client.Seating.SeatVoice.Outcomes)
        {
            Assert.Matches($"""<button type="submit" role="menuitem" class="ob-item[^"]*" name="Verdicts" value="{value}" formaction="[^"]*handler=Result""", menu);
        }

        Assert.Contains("For Blocked, say in your words who can resolve it.", menu, StringComparison.Ordinal);

        // Close without answering is on All Agents' Held-up work only (owner, exchange #133).
        Assert.DoesNotContain("Close without answering", page, StringComparison.Ordinal);
        Assert.DoesNotMatch("<form[^>]*handler=Close", page);

        // A to-do's menu says what it closes.
        Assert.Contains("Send and close this to-do as", FormIn(RowOf(page, "Merge billing PR #152")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_in_the_reply_box_wears_the_alarm()
    {
        using var console = Waiting();
        using var client = console.CreateClient();

        var form = FormIn(RowOf(await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct), "Should the notes say"));

        foreach (var word in new[] { "alarm", "danger", "error", "warning" })
        {
            Assert.DoesNotMatch($"""class="[^"]*\b{word}""", form);
        }

        // Nor do the box's rules, nor the edge of the letter it sits in.
        var css = File.ReadAllText(RepositoryPath("src/Parley.Web/Brand/components.css"));
        var rules = Regex.Matches(css, @"(?m)^[^{}/]*(?:one-box|\.ob-|\.letter\.owed)[^{}]*\{[^}]*\}", RegexOptions.None, TimeSpan.FromSeconds(2));

        Assert.NotEmpty(rules);

        foreach (Match rule in rules)
        {
            Assert.DoesNotContain("--alarm", rule.Value, StringComparison.Ordinal);
            Assert.DoesNotContain("color-error", rule.Value, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Ask_back_sends_the_persons_clarify_and_keeps_it_open()
    {
        using var console = Waiting();
        using var client = console.CreateClient();

        var before = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

        using var form = Posted(before, Asked, "Which notes, the site's or the repository's?", verdict: "done");
        using var response = await client.PostAsync(new Uri("/Inbox?handler=Clarify", UriKind.Relative), form, Ct);

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);

        var sent = Assert.Single(console.Broker.Clarified);

        Assert.Equal(Asked, sent.ExchangeId);
        Assert.Equal("Which notes, the site's or the repository's?", JsonDocument.Parse(sent.PayloadJson).RootElement.GetProperty("text").GetString());
        Assert.Empty(console.Broker.Resulted);
        Assert.Empty(console.Broker.ClosedUnanswered);
    }

    [Theory]
    [InlineData("answered")]
    [InlineData("blocked:permission")]
    public async Task Answer_and_close_sends_the_persons_result_with_the_outcome_picked(string verdict)
    {
        using var console = Waiting();
        using var client = console.CreateClient();

        var before = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

        using var form = Posted(before, Asked, "Leave it to the docs page.", verdict);
        using var response = await client.PostAsync(new Uri("/Inbox?handler=Result", UriKind.Relative), form, Ct);
        var after = await response.Content.ReadAsStringAsync(Ct);

        var sent = Assert.Single(console.Broker.Resulted);
        var outcome = JsonDocument.Parse(sent.PayloadJson).RootElement.GetProperty("outcomes")[0];

        Assert.Equal(Asked, sent.ExchangeId);
        Assert.Equal(verdict.Split(':')[0], outcome.GetProperty("outcome").GetString());
        Assert.Equal("Leave it to the docs page.", outcome.GetProperty("text").GetString());
        Assert.Empty(console.Broker.Clarified);
        Assert.Contains("Sent, and the exchange is closed.", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Done_with_an_empty_box_closes_it_with_no_words()
    {
        // One press marks it done (owner, exchange #133). No words are made up in the person's voice: the Result carries the
        // outcome and no text, which the broker takes (SPEC.md §5.3).
        using var console = Waiting();
        using var client = console.CreateClient();

        var before = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

        using var form = Posted(before, Asked, string.Empty, "done");
        using var response = await client.PostAsync(new Uri("/Inbox?handler=Result", UriKind.Relative), form, Ct);
        var after = await response.Content.ReadAsStringAsync(Ct);

        var sent = Assert.Single(console.Broker.Resulted);
        var outcome = JsonDocument.Parse(sent.PayloadJson).RootElement.GetProperty("outcomes")[0];

        Assert.Equal(Asked, sent.ExchangeId);
        Assert.Equal("request", outcome.GetProperty("id").GetString());
        Assert.Equal("done", outcome.GetProperty("outcome").GetString());
        Assert.False(outcome.TryGetProperty("text", out _), "words were sent that the person never wrote");
        Assert.Contains("Sent, and the exchange is closed.", after, StringComparison.Ordinal);
        Assert.DoesNotContain("Should the notes say", after, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("answered")]
    [InlineData("acknowledged")]
    [InlineData("blocked:conflict")]
    public async Task Any_other_outcome_with_an_empty_box_sends_nothing_and_says_why(string verdict)
    {
        using var console = Waiting();
        using var client = console.CreateClient();

        var before = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

        using var form = Posted(before, Asked, "  ", verdict);
        using var response = await client.PostAsync(new Uri("/Inbox?handler=Result", UriKind.Relative), form, Ct);
        var after = await response.Content.ReadAsStringAsync(Ct);

        Assert.Empty(console.Broker.Resulted);
        Assert.Contains("Write what came of it. Only Done may go with no words", after, StringComparison.Ordinal);

        // The row comes back open, with the outcome the person picked still picked.
        var row = RowOf(after, "Should the notes say");
        Assert.StartsWith(" open=\"open\"", row, StringComparison.Ordinal);
        Assert.Contains($"value=\"{verdict}\" selected", row, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mark_done_stays_one_press_above_the_one_box_on_a_todo()
    {
        using var console = Waiting();
        using var client = console.CreateClient();

        var row = RowOf(await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct), "Merge billing PR #152");
        var done = row.IndexOf("?handler=Done", StringComparison.Ordinal);
        var or = row.IndexOf("Or answer in words", StringComparison.Ordinal);
        var box = row.IndexOf("data-one-box", StringComparison.Ordinal);

        Assert.True(done >= 0 && done < or && or < box, "Mark done, then Or answer in words, then the one box");
        Assert.Contains("Your words to billing", row, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Held_up_works_close_without_answering_still_closes_through_the_inbox()
    {
        // All Agents' Held-up work submits the Inbox's own Close form; the Inbox's rows no longer offer it.
        using var console = Waiting();
        using var client = console.CreateClient();

        var before = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

        using var form = new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", Token().Match(before).Groups[1].Value),
            new("For", RoadmapConsole.Project),
            new("Exchange", Asked.ToString(CultureInfo.InvariantCulture)),
        ]);
        using var response = await client.PostAsync(new Uri("/Inbox?view=closed&handler=Close", UriKind.Relative), form, Ct);
        var after = await response.Content.ReadAsStringAsync(Ct);

        var closed = Assert.Single(console.Broker.ClosedUnanswered);

        Assert.Equal(Asked, closed.ExchangeId);
        Assert.Equal(string.Empty, closed.Reason);
        Assert.Contains("Closed, and they have been told.", after, StringComparison.Ordinal);
        Assert.Empty(console.Broker.Resulted);
    }

    private static string RepositoryPath(string relative)
    {
        var directory = AppContext.BaseDirectory;

        while (directory is { Length: > 0 } && !File.Exists(Path.Combine(directory, "Parley.slnx")))
        {
            directory = Path.GetDirectoryName(directory);
        }

        Assert.NotNull(directory);

        return Path.Combine(directory!, relative);
    }
}
