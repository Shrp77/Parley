using System.Text.RegularExpressions;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>That the side menu's buttons for a conversation each bring out one part of its closed panel.</summary>
/// <remarks>
/// The panel starts closed at every width. Each button names a part of it (<c>data-pop</c>), and the stylesheet shows only
/// that part in the box the button brings out. A button with no rule would bring out the whole panel at once, which is
/// what closing it was for avoiding; a rule with no button is dead. The parts must stay inside the one wrapper the
/// stylesheet turns into that box, or one outside it would sit in the page.
/// The script is not run here.
/// </remarks>
[Integration]
public sealed class ClosedPanelBringsOutOneBoxTests
{
    private static readonly Uri PageUri = new(
        $"/Conversations/Detail?project={TranscriptConsole.Project}&id=shared", UriKind.Relative);

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Every_icon_has_a_rule_and_every_rule_an_icon_and_the_boxes_are_in_the_wrapper()
    {
        using var console = new TranscriptConsole();

        console.Broker.Request(1, "orders@test", "billing@test", "Which rate applies?");

        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, TestContext.Current.CancellationToken);
        var strip = Regex.Match(page, """<div class="convo-buttons">[\s\S]*?</div>""", RegexOptions.None, Patience);

        Assert.True(strip.Success, "The page has no buttons.");

        // A phone's top bar brings out parts of the same panel, so its buttons are held to the same rules, and each is a second
        // place for one of the side menu's, which keeps all of its own.
        var topBar = Regex.Match(page, "<header[\\s\\S]*?</header>", RegexOptions.None, Patience);

        string[] Pops(string from) =>
            [.. Regex.Matches(from, """data-pop="([a-z]+)" """.Trim(), RegexOptions.None, Patience).Select(m => m.Groups[1].Value)];

        Assert.Equal(["waiting", "about", "find"], Pops(topBar.Value));
        Assert.Equal(["waiting", "elsewhere", "about", "find", "filter"], Pops(strip.Value));

        var icons = Pops(strip.Value).ToHashSet(StringComparer.Ordinal);

        var layout = ScriptSource.Page("src/Parley.Web/Pages/Shared/_Layout.cshtml");
        var rules = Regex.Matches(layout, """\.panel-closed\[data-pop="([a-z]+)"\] \.panel-body""", RegexOptions.None, Patience)
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(icons);
        Assert.Equal(icons.Order(StringComparer.Ordinal), rules.Order(StringComparer.Ordinal));

        var body = page.IndexOf("id=\"panel-body\"", StringComparison.Ordinal);
        var end = page.IndexOf("class=\"convo-main\"", StringComparison.Ordinal);

        Assert.True(body > 0 && end > body, "The panel has no wrapper for its boxes.");
        foreach (var box in new[] { "class=\"panel-tools\"", "id=\"followed-side\"" })
        {
            var at = page.IndexOf(box, StringComparison.Ordinal);

            Assert.True(at > body && at < end, $"{box} is outside the wrapper.");
        }
    }

    [Fact]
    public void Pressed_with_a_key_a_button_takes_the_keyboard_into_its_part()
    {
        // The part is drawn far from the button in the page's order, so without this the keyboard went on down the side menu.
        var script = ScriptSource.Code(ScriptSource.Page("src/Parley.Web/Pages/Conversations/Detail.cshtml"), "function goToPart(");

        ScriptSource.Once(script, "if (e.detail === 0) { goToPart(name); }", "a button pressed with a key leaves the keyboard behind");

        var goes = ScriptSource.Body(script, "goToPart");

        // The entry the page is at, or the first control that can be used: one that is hidden or off takes no focus.
        Assert.Contains("return el.offsetParent && !el.disabled;", goes, StringComparison.Ordinal);
        Assert.Contains("(name === \"waiting\" && current()) ||", goes, StringComparison.Ordinal);
        Assert.Contains("into.scrollIntoView({ block: \"nearest\" }); into.focus({ preventScroll: true });", goes, StringComparison.Ordinal);

        // Other conversations is folded in a panel kept open, and a link that is folded away takes no focus: open, then look.
        Assert.Contains("var folded = name === \"elsewhere\" && part && part.querySelector(\"details\");", goes, StringComparison.Ordinal);
        Assert.InRange(
            goes.IndexOf("if (folded) { folded.open = true; }", StringComparison.Ordinal), 0, goes.IndexOf("var usable", StringComparison.Ordinal));
    }

    [Fact]
    public void A_list_in_a_panel_kept_open_is_never_pressed_together()
    {
        // Free to shrink, it gave its height away in a low panel, and the part after it was drawn over its entries.
        Assert.Contains(
            ".convo-page:not(.panel-closed) .waiting-on-you { min-height: auto; overflow: visible; }",
            ScriptSource.Styles(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Inside_a_roadmap_item_the_box_comes_over_the_messages()
    {
        // The box is a child of the buttons' own column there, and that column was under the messages, so their headers were
        // drawn through the list.
        Assert.Contains(
            "body.embed .panel-closed[data-pop] .convo-panel, body.embed .panel-closed .convo-panel:has(.move-bar:not([hidden])) { z-index: 6; }",
            ScriptSource.Fold(ScriptSource.Styles()),
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_phones_Details_has_no_button_that_opens_the_panel()
    {
        // The sheet shows every row of Details, so the rule that hides this one has to win over that.
        Assert.Contains(".convo-page.sheets #panel-body #panel-open { display: none; }", ScriptSource.Styles(), StringComparison.Ordinal);
    }
}
