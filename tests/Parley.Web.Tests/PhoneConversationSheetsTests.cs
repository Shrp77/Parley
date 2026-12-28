using System.Text.RegularExpressions;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>
/// A conversation on a phone (features 070 and 080): the version in the top bar, its buttons that open the sheets and Find,
/// and the exchange number on every line of what waits on the person.
/// </summary>
/// <remarks>
/// What the server draws is checked here; that the buttons are shown only on a phone, and that each opens its sheet, is
/// the stylesheet's and the page script's, photographed by the screenshot round <c>070-phone-sheets</c>.
/// </remarks>
[Integration]
public sealed class PhoneConversationSheetsTests
{
    private const string Orders = "orders@test";
    private const string Billing = "billing@test";
    private const string Person = "human-user@" + TranscriptConsole.Project;

    private static readonly Uri PageUri = new(
        $"/Conversations/Detail?project={TranscriptConsole.Project}&id=shared", UriKind.Relative);

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Uri Elsewhere(string conversation) => new(
        $"/Conversations/Detail?project={TranscriptConsole.Project}&id={conversation}&handler=WaitingElsewhere", UriKind.Relative);

    /// <summary>A question from orders on exchange 1, and a to-do from billing on exchange 5, handed over by the Result of 90.</summary>
    private static TranscriptConsole Waiting()
    {
        var console = new TranscriptConsole();

        console.Broker.Request(1, Orders, Person, "Gross or net? <b>bold</b>");
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = Orders, WaitedOn = Person, ExchangeId = 1 });
        console.Broker.Request(5, Billing, Person, "Merge billing PR #152");
        console.Broker.Exchanges.Single(e => e.ExchangeId == 5).RequestGroup = ResultTodos.GroupFor(90);
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = Billing, WaitedOn = Person, ExchangeId = 5 });

        return console;
    }

    private static string Section(string page, string start, string end)
    {
        var from = page.IndexOf(start, StringComparison.Ordinal);

        Assert.True(from >= 0, $"the page has no {start}");

        var to = page.IndexOf(end, from, StringComparison.Ordinal);

        Assert.True(to > from, $"{start} has no {end} after it");

        return page[from..to];
    }

    private static string TopBar(string page) => Section(page, "<header", "</header>");

    private static string Button(string topBar, string pop)
    {
        var button = Regex.Match(topBar, $"""<button [^>]*data-pop="{pop}"[^>]*>[\s\S]*?</button>""", RegexOptions.None, Patience);

        Assert.True(button.Success, $"the top bar has no {pop} button");

        return button.Value;
    }

    [Fact]
    public async Task The_top_bar_of_a_page_that_is_no_conversation_names_the_build_in_full_and_on_a_phone_as_Web()
    {
        using var console = new TranscriptConsole();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri($"/Projects/Agents?project={TranscriptConsole.Project}", UriKind.Relative), Ct);

        Assert.Contains(
            $"<span class=\"long-label\">parley-web-ui</span><span class=\"short-label\">Web</span> {WebBuild.Version}",
            page,
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_phone_no_longer_hides_the_build()
    {
        var styles = ScriptSource.Page("src/Parley.Web/Pages/Shared/_Layout.cshtml");

        Assert.DoesNotMatch(new Regex(@"header \.build \{\s*display: none", RegexOptions.None, Patience), styles);
    }

    [Fact]
    public async Task Each_waiting_line_names_its_exchange_and_a_todo_the_Result_it_came_with()
    {
        using var console = Waiting();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);
        var waiting = Section(page, "<section class=\"waiting-on-you\"", "</section>");

        Assert.Contains("orders</b> · exchange #1</span>", waiting, StringComparison.Ordinal);
        Assert.Contains("billing</b> · <span class=\"waiting-todo\">To do</span>exchange #5, from the Result of #90</span>", waiting, StringComparison.Ordinal);

        // The agent's words are text, as everywhere else.
        Assert.DoesNotContain("<b>bold", waiting, StringComparison.Ordinal);
        Assert.Contains("&lt;b&gt;bold", waiting, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_waiting_line_with_no_message_to_go_to_names_its_exchange_too()
    {
        using var console = Waiting();

        // Retention took the question's words: the exchange is still open and waits on the person, with nothing to link to.
        console.Broker.Messages.RemoveAll(m => m.ExchangeId == 1);
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);
        var waiting = Section(page, "<section class=\"waiting-on-you\"", "</section>");
        var line = Regex.Match(waiting, """<span class="waiting-go waiting-line">[\s\S]*?</span></span>""", RegexOptions.None, Patience);

        Assert.True(line.Success, "the question with no message is not drawn as a plain line");
        Assert.Contains("orders</b> · exchange #1</span>", line.Value, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sheet_has_its_dim_its_X_and_a_name_for_each_button_and_Find_its_way_back()
    {
        using var console = Waiting();
        console.Broker.Parent = "logging";
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);
        var topBar = TopBar(page);

        // The page script closes a sheet by these and names it by its button (the screenshot round shows them at work).
        Assert.Contains("id=\"sheet-scrim\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"sheet-close\" aria-label=\"Close\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"sheet-title\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"find-close\" aria-label=\"Close find\"", page, StringComparison.Ordinal);
        Assert.Contains("data-sheet-title=\"Waiting on you\"", Button(topBar, "waiting"), StringComparison.Ordinal);
        Assert.Contains("data-sheet-title=\"Details\"", Button(topBar, "about"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_line_in_other_conversations_names_its_conversation_and_exchange()
    {
        using var console = Waiting();
        using var client = console.CreateClient();

        var list = await client.GetStringAsync(Elsewhere("other"), Ct);

        Assert.Contains("shared · <span title=\"orders@test\">orders</span> · exchange #1", list, StringComparison.Ordinal);
        Assert.Contains("shared · <span title=\"billing@test\">billing</span> · exchange #5", list, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_top_bar_has_three_buttons_each_with_its_whole_name_under_a_short_word()
    {
        using var console = Waiting();
        using var client = console.CreateClient();

        var topBar = TopBar(await client.GetStringAsync(PageUri, Ct));

        foreach (var (pop, word, name) in new[]
        {
            ("waiting", "Waiting", "aria-label=\"Waiting on you, 2\""),
            ("about", "Details", "title=\"Details\""),
            ("find", "Find", "aria-label=\"Find in this conversation\""),
        })
        {
            var button = Button(topBar, pop);

            Assert.Contains(name, button, StringComparison.Ordinal);
            Assert.Contains($"<span class=\"top-word\">{word}</span>", button, StringComparison.Ordinal);
            Assert.Contains("aria-expanded=\"false\"", button, StringComparison.Ordinal);

            // Shown by the script, so with none the sections are in the page and nothing is a button that does nothing.
            Assert.Matches(new Regex("""^<button type="button" [^>]*\bhidden>""", RegexOptions.None, Patience), button);
        }

        Assert.Contains("<span class=\"top-count\" id=\"top-waiting-count\">2</span>", Button(topBar, "waiting"), StringComparison.Ordinal);
    }

    [Fact]
    public void They_are_drawn_on_a_phone_only()
    {
        var styles = ScriptSource.Fold(ScriptSource.Styles());

        // The side menu has all five of its own on a tablet and a desktop.
        var hidden = ScriptSource.Once(styles, " .top-button { display: none; }", "the buttons are drawn in every window");
        var shown = ScriptSource.Once(styles, " .top-button:not([hidden]) { position: relative; display: inline-flex;", "the buttons are not drawn");

        Assert.StartsWith("@@media (max-width: 37.49rem) {", styles[styles.LastIndexOf("@@media", shown, StringComparison.Ordinal)..], StringComparison.Ordinal);
        Assert.True(hidden < shown, "the rule that hides them wins");
    }

    [Fact]
    public void The_button_that_is_drawn_is_the_one_the_focus_comes_back_to()
    {
        var script = ScriptSource.Code(ScriptSource.Page("src/Parley.Web/Pages/Conversations/Detail.cshtml"), "function goToPart(");

        // One panel and two places for its button. A window that becomes a phone's, or stops being one, leaves the button
        // pressed where nobody sees it, and focus given to that went nowhere.
        ScriptSource.Once(script, "function mine(button) { return (strip.indexOf(button) < 0) === sheetMode(); }", "a button works while the other is drawn");
        ScriptSource.Once(
            ScriptSource.Body(script, "home"),
            "return !from || mine(from) ? from : pops.filter(function (button) { return mine(button) && !button.hidden && button.getAttribute(\"data-pop\") === from.getAttribute(\"data-pop\"); })[0] || from;",
            "the focus goes back to a button that is not drawn");
        ScriptSource.Once(script, "if (inside && home()) { home().focus({ preventScroll: true }); }", "the focus is lost when the window becomes a phone's");
        ScriptSource.Once(script, "var back = home();", "closing a sheet gives the focus to the button first pressed, drawn or not");

        // The count and the whole name are kept true as the page follows the conversation.
        ScriptSource.Once(script, "[\"strip-count\", \"top-waiting-count\"].forEach(", "the top bar's count is as old as the page");
        ScriptSource.Once(
            script,
            "button.setAttribute(\"aria-label\", \"Waiting on you\" + (lines > 0 ? \", \" + lines : \"\"));",
            "the count read aloud is as old as the page");
    }

    [Fact]
    public async Task With_nothing_waiting_the_button_has_no_count_and_the_sheet_says_so()
    {
        using var console = new TranscriptConsole();
        console.Broker.Request(1, Orders, Billing, "Not the person's.");
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);

        var button = Button(TopBar(page), "waiting");

        Assert.Contains("<span class=\"top-count\" id=\"top-waiting-count\"></span>", button, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Waiting on you\"", button, StringComparison.Ordinal);
        Assert.Contains("class=\"waiting-none\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Details_shows_the_linked_conversations_and_ends_with_the_other_ones()
    {
        using var console = Waiting();
        console.Broker.Parent = "logging";
        console.Broker.Children.Add("child-one");
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);
        var side = Section(page, "id=\"followed-side\"", "class=\"sheet-foot\"");

        Assert.True(
            side.IndexOf("child-one", StringComparison.Ordinal) is var linked and >= 0
            && linked < side.IndexOf("id=\"elsewhere\"", StringComparison.Ordinal),
            "the linked conversations are not above the other ones");

        // Last of everything in the panel, so it is the last part of the sheet, and shown there by the sheet's own rule.
        Assert.DoesNotContain("<section", side[side.IndexOf("id=\"elsewhere\"", StringComparison.Ordinal)..], StringComparison.Ordinal);
        Assert.Contains(
            ".convo-page.sheets[data-pop=\"about\"] #panel-body .side > :is(.history-searches, .convo-links, #elsewhere) { display: block; }",
            ScriptSource.Page("src/Parley.Web/Brand/components.css"),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_destroyed_conversation_offers_nothing_that_waits()
    {
        using var console = Waiting();
        console.Broker.Gone = new Wire.DestroyedConversation { ConversationId = "shared", DestroyedUtc = "2026-09-16T11:00:00Z", Messages = 2 };
        console.Broker.Parent = "logging";
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);
        var topBar = TopBar(page);

        Assert.DoesNotContain("data-pop=\"waiting\"", topBar, StringComparison.Ordinal);
        Assert.Contains("data-pop=\"about\"", topBar, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Details_ends_with_when_the_page_was_read_the_build_and_the_protocol()
    {
        using var console = Waiting();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);
        var body = Section(page, "id=\"panel-body\"", "class=\"convo-main\"");

        Assert.Contains($"parley-web-ui {WebBuild.Version}, speaking protocol {ProtocolVersion.Current}", body, StringComparison.Ordinal);

        // A phone's top bar has no room for when it was read.
        Assert.Matches("class=\"sheet-foot\"[^>]*>\\s*Read at [0-9]", body);
    }

    [Fact]
    public async Task Another_page_has_none_of_the_buttons()
    {
        using var console = Waiting();
        using var client = console.CreateClient();

        var other = await client.GetStringAsync(new Uri("/Notifications", UriKind.Relative), Ct);

        Assert.DoesNotContain("top-button", TopBar(other), StringComparison.Ordinal);
    }
}
