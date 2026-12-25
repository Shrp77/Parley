using System.Text.RegularExpressions;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>
/// A conversation on a phone (feature 070): the version in the top bar, the two buttons above the message box that open
/// the sheets, the top bar's Find, and the exchange number on every line of what waits on the person.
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

    private static string Dock(string page) => Section(page, "<div class=\"phone-dock\"", "</div>");

    private static string DockButton(string dock, string pop)
    {
        var button = Regex.Match(dock, $"""<button [^>]*data-pop="{pop}"[^>]*>[\s\S]*?</button>""", RegexOptions.None, Patience);

        Assert.True(button.Success, $"the dock has no {pop} button");

        return button.Value;
    }

    [Fact]
    public async Task The_top_bar_names_the_build_in_full_and_on_a_phone_as_Web()
    {
        using var console = new TranscriptConsole();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);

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
        var dock = Dock(page);

        // The page script closes a sheet by these and names it by its button (the screenshot round shows them at work).
        Assert.Contains("id=\"sheet-scrim\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"sheet-close\" aria-label=\"Close\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"sheet-title\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"find-close\" aria-label=\"Close find\"", page, StringComparison.Ordinal);
        Assert.Contains("data-sheet-title=\"Waiting on you\"", DockButton(dock, "waiting"), StringComparison.Ordinal);
        Assert.Contains("data-sheet-title=\"Details\"", DockButton(dock, "about"), StringComparison.Ordinal);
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
    public async Task The_dock_has_two_buttons_Waiting_with_its_count_and_Details()
    {
        using var console = Waiting();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);
        var dock = Dock(page);

        // Shown by the script, so with none the sections are in the page and nothing is a button that does nothing.
        Assert.Matches(new Regex("""<div class="phone-dock"[^>]*\bhidden\b""", RegexOptions.None, Patience), dock);
        Assert.Contains("<span class=\"dock-count\" id=\"dock-waiting-count\">2</span>", DockButton(dock, "waiting"), StringComparison.Ordinal);
        Assert.Contains("Details", DockButton(dock, "about"), StringComparison.Ordinal);
        Assert.Equal(2, Regex.Count(dock, "<button ", RegexOptions.None, Patience));

        // Above the message box, so a thumb finds them beside Send.
        Assert.True(
            page.IndexOf("<div class=\"phone-dock\"", StringComparison.Ordinal) < page.IndexOf("id=\"composer\"", StringComparison.Ordinal),
            "the dock is not above the message box");
    }

    [Fact]
    public async Task With_nothing_waiting_the_button_has_no_count_and_the_sheet_says_so()
    {
        using var console = new TranscriptConsole();
        console.Broker.Request(1, Orders, Billing, "Not the person's.");
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);

        Assert.Contains("<span class=\"dock-count\" id=\"dock-waiting-count\"></span>", DockButton(Dock(page), "waiting"), StringComparison.Ordinal);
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
    public async Task A_destroyed_conversation_offers_only_Details()
    {
        using var console = Waiting();
        console.Broker.Gone = new Wire.DestroyedConversation { ConversationId = "shared", DestroyedUtc = "2026-09-16T11:00:00Z", Messages = 2 };
        console.Broker.Parent = "logging";
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);
        var dock = Dock(page);

        Assert.DoesNotContain("data-pop=\"waiting\"", dock, StringComparison.Ordinal);
        Assert.Contains("data-pop=\"about\"", dock, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Details_ends_with_the_build_and_the_protocol()
    {
        using var console = Waiting();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);
        var body = Section(page, "id=\"panel-body\"", "class=\"convo-main\"");

        Assert.Contains($"parley-web-ui {WebBuild.Version}, speaking protocol {ProtocolVersion.Current}", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_top_bar_has_Find_on_a_conversation_and_not_on_another_page()
    {
        using var console = Waiting();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);
        var header = Section(page, "<header>", "</header>");

        Assert.Matches(new Regex("""<button [^>]*class="[^"]*\btop-find\b[^"]*"[^>]*data-pop="find"[^>]*hidden""", RegexOptions.None, Patience), header);

        var other = await client.GetStringAsync(new Uri("/Notifications", UriKind.Relative), Ct);

        Assert.DoesNotContain("top-find", Section(other, "<header>", "</header>"), StringComparison.Ordinal);
    }
}
