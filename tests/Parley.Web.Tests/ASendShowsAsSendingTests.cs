using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>A reply shows as sending until it lands, and says calmly when it did not.</summary>
/// <remarks>
/// <para>
/// <b>The owner, exchange 139:</b> the instant a send is pressed the Inbox's box locks and says Sending, and a conversation
/// shows the person's message at once, dimmed, until the next read draws the real one. The page's script sends the same form
/// with fetch and reads a header to know whether the words went; until the server says so, the draft is kept.
/// </para>
/// <para>
/// What a browser does with the markup (the box locking, the bubble taking the real message's place, Retry and Edit) needs
/// a browser: these tests hold the server's half (the headers, the draft the page says went, the hooks the script reads) and
/// the script's guards by its source, as the other script tests here do. The states were looked at in screenshots.
/// </para>
/// </remarks>
[Integration]
public sealed partial class ASendShowsAsSendingTests
{
    private const string Orders = "orders@test";
    private const string Person = "human-user@" + RoadmapConsole.Project;
    private const long Asked = 41;
    private static readonly string Conversation = $"/Conversations/Detail?project={RoadmapConsole.Project}&id=shared";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("""name="__RequestVerificationToken"[^>]*value="([^"]+)""")]
    private static partial Regex Token();

    private static RoadmapConsole Seated()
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
        console.Broker.Registry.Add(new Wire.RegistryRow
        {
            Name = Orders,
            Adapter = "mcp",
            Tier = Wire.AgentTier.Full,
            Status = Wire.AgentStatus.Active,
        });
        console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = "shared", HasOpenExchange = true });
        console.Broker.ExportMessages.Add(new Wire.Message
        {
            Id = Asked * 10,
            ExchangeId = Asked,
            Type = Wire.MessageType.Request,
            From = Orders,
            To = Person,
            ResponderModel = "test",
            PayloadJson = "{\"ask\":" + JsonSerializer.Serialize("Should the notes say the store moves by itself?") + "}",
            ConversationId = "shared",
            CreatedUtc = "2026-12-05T10:00:00Z",
        });
        console.Broker.ExportExchanges.Add(new Wire.ExchangeSnapshot
        {
            ExchangeId = Asked,
            State = Wire.ExchangeState.Open,
            OpenedUtc = "2026-12-05T10:00:00Z",
        });
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = Orders, WaitedOn = Person, ExchangeId = Asked });

        return console;
    }

    private static FormUrlEncodedContent Answer(string page, string words, string verdict) => new(
    [
        new("__RequestVerificationToken", Token().Match(page).Groups[1].Value),
        new("For", RoadmapConsole.Project),
        new("Exchange", Asked.ToString(CultureInfo.InvariantCulture)),
        new("Conversation", "shared"),
        new("Ids", "request"),
        new("Texts", words),
        new("Verdicts", verdict),
    ]);

    private static string Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? string.Join(",", values) : string.Empty;

    [Fact]
    public async Task The_inbox_box_draws_the_sending_and_not_sent_states_it_shows()
    {
        using var console = Seated();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);
        var form = Regex.Match(page, @"<form[^>]*data-one-box[^>]*>.*?</form>", RegexOptions.Singleline, TimeSpan.FromSeconds(2)).Value;

        Assert.Contains("data-draft-until-sent", form, StringComparison.Ordinal);
        Assert.Contains("data-asking=\"Sending your question to orders. This item leaves Waiting on you once it has gone.\"", form, StringComparison.Ordinal);
        Assert.Contains("data-closing=\"Sending your result to orders. This item leaves Waiting on you once it has gone.\"", form, StringComparison.Ordinal);
        Assert.Matches("""<p class="ob-status ob-failed" role="status" data-not-sent hidden>""", form);
        Assert.Contains("<strong data-not-sent-label>Not sent:</strong>", form, StringComparison.Ordinal);
        Assert.Contains("Your words are still here<span data-again>; send again when you are ready</span>.", form, StringComparison.Ordinal);

        // A console that failed, or never answered, may have sent it, so the box says neither "Not sent" nor "send again"
        // (features 059 and 076).
        Assert.Contains("uncertain ? \"May not have been sent:\" : \"Not sent:\"", page, StringComparison.Ordinal);
        Assert.Matches(@"var refused = failure\.status < 500;\s+unlock\(!failure\.status\s+\? ""this page heard nothing back from the console, so it may have gone\.[^;]*,\s+!refused\);", page);
        Assert.Matches("""<span class="ob-busy" hidden><span class="sending-spin" aria-hidden="true"></span> Sending…</span>""", form);
        Assert.Matches("""<span class="ob-busy" hidden><span class="sending-spin" aria-hidden="true"></span> Closing…</span>""", form);

        // The row's line says Sending while the words are on the way.
        Assert.Matches("""<span class="row-sending" data-row-sending hidden><span class="sending-spin" aria-hidden="true"></span> Sending…</span>""", page);
    }

    [Fact]
    public async Task An_answer_that_went_says_so_in_its_header_and_drops_its_draft()
    {
        using var console = Seated();
        using var client = console.CreateClient();

        var before = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

        using var form = Answer(before, "Leave it to the docs page.", "answered");
        using var response = await client.PostAsync(new Uri("/Inbox?handler=Result", UriKind.Relative), form, Ct);
        var after = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal("1", Header(response, Parley.Web.Pages.InboxModel.SentHeader));
        Assert.Equal("Sent, and the exchange is closed.", Uri.UnescapeDataString(Header(response, Parley.Web.Pages.InboxModel.OutcomeHeader)));
        Assert.Contains($"data-draft-sent=\"{RoadmapConsole.Project}/reply/{Asked}\"", after, StringComparison.Ordinal);

        // The key the page drops is the key the box keeps its draft under.
        Assert.Equal($"{RoadmapConsole.Project}/reply/{Asked}", Parley.Web.Pages.InboxModel.DraftKey(RoadmapConsole.Project, Asked));
    }

    [Fact]
    public async Task An_ask_back_that_went_says_so_in_its_header()
    {
        using var console = Seated();
        using var client = console.CreateClient();

        var before = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

        using var form = Answer(before, "Which notes?", "done");
        using var response = await client.PostAsync(new Uri("/Inbox?handler=Clarify", UriKind.Relative), form, Ct);

        Assert.Equal("1", Header(response, Parley.Web.Pages.InboxModel.SentHeader));
        Assert.Single(console.Broker.Clarified);
    }

    [Fact]
    public async Task An_answer_that_did_not_go_says_why_in_its_header_and_keeps_its_draft()
    {
        using var console = Seated();
        using var client = console.CreateClient();

        var before = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

        using var form = Answer(before, " ", "answered");
        using var response = await client.PostAsync(new Uri("/Inbox?handler=Result", UriKind.Relative), form, Ct);
        var after = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal("0", Header(response, Parley.Web.Pages.InboxModel.SentHeader));
        Assert.StartsWith("Write what came of it.", Uri.UnescapeDataString(Header(response, Parley.Web.Pages.InboxModel.OutcomeHeader)), StringComparison.Ordinal);
        Assert.DoesNotContain("data-draft-sent=\"", after, StringComparison.Ordinal);
        Assert.Empty(console.Broker.Resulted);
    }

    [Fact]
    public async Task An_answer_the_broker_could_not_take_keeps_its_draft()
    {
        using var console = Seated();
        using var client = console.CreateClient();

        var before = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);
        console.Broker.FailsOn = "/parley.v1.Agents/Result";

        using var form = Answer(before, "Leave it to the docs page.", "answered");
        using var response = await client.PostAsync(new Uri("/Inbox?handler=Result", UriKind.Relative), form, Ct);
        var after = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal("0", Header(response, Parley.Web.Pages.InboxModel.SentHeader));
        Assert.NotEmpty(Uri.UnescapeDataString(Header(response, Parley.Web.Pages.InboxModel.OutcomeHeader)));
        Assert.DoesNotContain("data-draft-sent=\"", after, StringComparison.Ordinal);
        Assert.Contains("Leave it to the docs page.", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_conversation_draws_the_pending_message_it_shows()
    {
        using var console = Seated();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri(Conversation, UriKind.Relative), Ct);
        var template = Regex.Match(page, """<template id="pending-turn">.*?</template>""", RegexOptions.Singleline, TimeSpan.FromSeconds(2)).Value;

        Assert.Matches("""<form method="post" id="composer" class="composer" enctype="multipart/form-data" data-draft-until-sent""", page);
        Assert.Contains("is-pending", template, StringComparison.Ordinal);
        Assert.Contains($"<strong>{Person}</strong>", template, StringComparison.Ordinal);
        Assert.Contains("Sending…", template, StringComparison.Ordinal);
        Assert.Contains("data-pending-failed hidden", template, StringComparison.Ordinal);
        Assert.Contains("data-pending-retry", template, StringComparison.Ordinal);
        Assert.Contains("data-pending-edit", template, StringComparison.Ordinal);
        Assert.Contains("data-pending-words", template, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "all")]
    [InlineData(false, "none")]
    public async Task A_conversation_send_says_in_its_header_whether_everybody_took_it(bool picked, string state)
    {
        using var console = Seated();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri(Conversation, UriKind.Relative), Ct);
        using var form = new MultipartFormDataContent
        {
            { new StringContent(Token().Match(page).Groups[1].Value), "__RequestVerificationToken" },
            { new StringContent("Put the roadmap shot first.", Encoding.UTF8), "Says" },
        };

        if (picked)
        {
            form.Add(new StringContent(Orders), "Targets");
        }

        using var response = await client.PostAsync(new Uri(Conversation, UriKind.Relative), form, Ct);
        var after = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(state, Header(response, Parley.Web.Pages.Conversations.DetailModel.SendHeader));

        // Told to the filter, which the browser remembers and which must not hide what was just sent (feature 076).
        Assert.Contains("data-just-sent=\"false\"", page, StringComparison.Ordinal);
        Assert.Contains($"data-just-sent=\"{(picked ? "true" : "false")}\"", after, StringComparison.Ordinal);

        if (picked)
        {
            Assert.Contains($"data-draft-sent=\"{RoadmapConsole.Project}/conversation/shared\"", after, StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain("data-draft-sent=\"", after, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("request", true)]
    [InlineData("reply", true)]
    [InlineData("refused", false)]
    public async Task A_send_from_a_page_showing_only_the_work_shows_everything_again_once_it_went(string what, bool went)
    {
        // The new message has no strip, so the page that answered hid it, as if it had not gone (feature 076).
        using var console = Seated();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri(Conversation + "&working=true", UriKind.Relative), Ct);
        var form = Regex.Match(page, """<form method="post" id="composer".*?</form>""", RegexOptions.Singleline, TimeSpan.FromSeconds(2)).Value;
        var action = System.Net.WebUtility.HtmlDecode(Regex.Match(form, "\\baction=\"([^\"]*)\"", RegexOptions.None, TimeSpan.FromSeconds(2)).Groups[1].Value);
        var carried = Regex.Match(form, """<input type="hidden" name="(\w+)" id="sent-while-working" value="(\w+)" />""", RegexOptions.None, TimeSpan.FromSeconds(2));

        // Its address shows everything, so with no script a send that went leaves the filter in neither the page nor its address.
        Assert.Equal(Conversation, action);

        using var sent = new MultipartFormDataContent
        {
            { new StringContent(Token().Match(form).Groups[1].Value), "__RequestVerificationToken" },
            { new StringContent(carried.Groups[2].Value), carried.Groups[1].Value },
            { new StringContent("Put the roadmap shot first.", Encoding.UTF8), "Says" },
        };

        if (what == "request")
        {
            sent.Add(new StringContent(Orders), "Targets");
        }
        else if (what == "reply")
        {
            sent.Add(new StringContent(Asked.ToString(CultureInfo.InvariantCulture)), "ReplyTo");
        }

        using var response = await client.PostAsync(new Uri(action, UriKind.Relative), sent, Ct);
        var after = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(went ? "all" : "none", Header(response, Parley.Web.Pages.Conversations.DetailModel.SendHeader));
        Assert.Contains($"data-working=\"{(went ? "false" : "true")}\"", after, StringComparison.Ordinal);
        Assert.Contains(went ? "<div class=\"conversation\">" : "<div class=\"conversation only-worked\">", after, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("MarkDone")]
    [InlineData("CloseTodo")]
    [InlineData("StillOpen")]
    public async Task A_message_can_be_sent_from_the_page_that_answers_another_button(string button)
    {
        // Exchange 428: the page that answered Mark done gave the message box that button's address, so nothing could be sent
        // from it, and Retry sent it to the same place.
        using var console = Seated();
        using var client = console.CreateClient();
        var first = await client.GetStringAsync(new Uri(Conversation, UriKind.Relative), Ct);

        using var press = new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", Token().Match(first).Groups[1].Value),
            new("Finishing", Asked.ToString(CultureInfo.InvariantCulture)),
            new("Pressed", button),
        ]);
        using var answer = await client.PostAsync(new Uri($"{Conversation}&handler={button}", UriKind.Relative), press, Ct);
        var page = await answer.Content.ReadAsStringAsync(Ct);
        var form = Regex.Match(page, """<form method="post" id="composer".*?</form>""", RegexOptions.Singleline, TimeSpan.FromSeconds(2)).Value;
        var action = System.Net.WebUtility.HtmlDecode(Regex.Match(form, "\\baction=\"([^\"]*)\"", RegexOptions.None, TimeSpan.FromSeconds(2)).Groups[1].Value);

        Assert.Equal(Conversation, action);

        using var sent = Message(form);
        using var response = await client.PostAsync(new Uri(action, UriKind.Relative), sent, Ct);

        Assert.Equal("all", Header(response, Parley.Web.Pages.Conversations.DetailModel.SendHeader));
        Assert.Contains(console.Broker.Requested, request => request.To == Orders);
    }

    [Fact]
    public async Task A_message_that_reaches_another_buttons_address_is_told_it_was_not_sent()
    {
        using var console = Seated();
        using var client = console.CreateClient();
        var first = await client.GetStringAsync(new Uri(Conversation, UriKind.Relative), Ct);

        using var sent = Message(first);
        using var response = await client.PostAsync(new Uri($"{Conversation}&handler=MarkDone", UriKind.Relative), sent, Ct);
        var after = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));

        Assert.Empty(console.Broker.Requested);
        Assert.Contains("Your message was not sent, because this page's address belongs to another button.", after, StringComparison.Ordinal);
        Assert.DoesNotContain("Nothing was marked done", after, StringComparison.Ordinal);
        Assert.Contains("Commit the installer fix.", after, StringComparison.Ordinal);
    }

    private static MultipartFormDataContent Message(string form) => new()
    {
        { new StringContent(Token().Match(form).Groups[1].Value), "__RequestVerificationToken" },
        { new StringContent("Commit the installer fix.", Encoding.UTF8), "Says" },
        { new StringContent(Orders), "Targets" },
    };

    [Fact]
    public void A_box_that_keeps_its_draft_until_told_is_not_emptied_by_its_send()
    {
        var drafts = ScriptSource.Code(ScriptSource.Page("src/Parley.Web/Pages/Shared/_Layout.cshtml"), "var prefix = \"parley-draft:\";");

        ScriptSource.Once(drafts, "if (e.target.hasAttribute(\"data-draft-until-sent\")) { return; }", "a send now drops a draft the server has not confirmed");
        ScriptSource.Once(drafts, "document.querySelectorAll(\"[data-draft-sent]\").forEach(function (sent) {", "a page saying the words went no longer drops their draft");
        ScriptSource.Once(drafts, "window.parleyDraftSent = function (key) { try { store.removeItem(prefix + key); } catch (e) { } };", "a page's script can no longer drop a draft once told");
    }

    [Fact]
    public void The_scripts_send_once_and_let_the_words_go_only_when_told()
    {
        var inbox = ScriptSource.Page("src/Parley.Web/Pages/Inbox.cshtml");
        var detail = ScriptSource.Page("src/Parley.Web/Pages/Conversations/Detail.cshtml");

        // A second press while one is on its way sends nothing.
        Assert.Contains("if (busy) { e.preventDefault(); return; }", inbox, StringComparison.Ordinal);
        Assert.Contains("if (pendings.some(function (p) { return p.state === \"sending\"; })) { e.preventDefault(); return; }", detail, StringComparison.Ordinal);

        // The draft goes only on the server's word.
        Assert.Contains("if (reply.headers.get(\"@InboxModel.SentHeader\") === \"1\") {", inbox, StringComparison.Ordinal);
        Assert.Contains("if (went === \"all\") {", detail, StringComparison.Ordinal);

        // Words a page could not send stay: nothing that unlocks the box writes into it.
        var unlock = inbox[inbox.IndexOf("function unlock(", StringComparison.Ordinal)..];
        unlock = unlock[..unlock.IndexOf("form.addEventListener(\"submit\"", StringComparison.Ordinal)];
        Assert.DoesNotContain("box.value", unlock, StringComparison.Ordinal);

        // Built from text, never markup.
        foreach (var script in new[] { inbox, detail })
        {
            Assert.DoesNotContain(".innerHTML = p", script, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Nothing_about_sending_wears_the_alarm_and_the_spinner_rests_for_reduced_motion()
    {
        var css = File.ReadAllText(ScriptSource.RepositoryPath("src/Parley.Web/Brand/components.css"));
        var rules = Regex.Matches(
            css, @"(?m)^[^{}/]*(?:sending|ob-status|ob-failed|pend-|is-pending|is-not-sent)[^{}]*\{[^}]*\}", RegexOptions.None, TimeSpan.FromSeconds(2));

        Assert.True(rules.Count >= 10, $"only {rules.Count} rules were found; the pattern no longer reads them");

        foreach (Match rule in rules)
        {
            Assert.DoesNotContain("--alarm", rule.Value, StringComparison.Ordinal);
            Assert.DoesNotContain("color-error", rule.Value, StringComparison.Ordinal);
        }

        Assert.Contains("@media (prefers-reduced-motion: reduce) { .sending-spin { animation: none; } }", css, StringComparison.Ordinal);
    }
}
