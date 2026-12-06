using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>
/// That Choose recipients opens as a dialog where the person is (exchange 128), as a view of the recipients tree, and is
/// still a link to the tree without script.
/// </summary>
/// <remarks>
/// The dialog's behaviour is script and is looked at in a browser (the 128-built screens); what is pinned here is the
/// markup the script reads and the no-script path it falls back to.
/// </remarks>
[Integration]
public sealed class ChooseRecipientsDialogTests
{
    private static readonly Uri PageUri = new(
        $"/Conversations/Detail?project={TranscriptConsole.Project}&id=shared", UriKind.Relative);

    private static TranscriptConsole Project()
    {
        var console = new TranscriptConsole();

        console.Broker.Request(1, "orders@beta", "human-user@alpha", "Which month do you want?");
        console.Broker.Request(2, "billing@beta", "human-user@alpha", "And which year?");
        console.Broker.Registry.AddRange(
        [
            Row("orders@beta", "Order intake and fulfilment."), Row("billing@beta", ""), Row("ledger@gamma", "The general ledger."),
            Row("human-user@alpha", "", Parley.Core.PersonSeat.Adapter),
        ]);

        return console;
    }

    private static Wire.RegistryRow Row(string name, string owns, string adapter = "claude-code") =>
        new()
        {
            Name = name,
            Adapter = adapter,
            Owns = owns,
            Tier = Wire.AgentTier.Full,
            Status = Wire.AgentStatus.Active,
            Presence = Wire.AgentPresence.Running,
        };

    private static async Task<string> PageAsync(TranscriptConsole console)
    {
        using var client = console.CreateClient();

        return await client.GetStringAsync(PageUri, TestContext.Current.CancellationToken);
    }

    private static string Dialog(string page)
    {
        var from = page.IndexOf("<dialog class=\"recipients-dialog\" id=\"recipients-dialog\"", StringComparison.Ordinal);

        Assert.True(from >= 0, "the page draws no Choose recipients dialog");

        return page[from..(page.IndexOf("</dialog>", from, StringComparison.Ordinal) + "</dialog>".Length)];
    }

    [Fact]
    public async Task The_dialog_carries_a_box_for_every_agent_the_tree_offers_and_none_the_form_sends()
    {
        using var console = Project();
        var dialog = Dialog(await PageAsync(console));

        foreach (var agent in new[] { "human-user@alpha", "orders@beta", "billing@beta", "ledger@gamma" })
        {
            Assert.Contains($"<input type=\"checkbox\" data-for=\"{agent}\" />", dialog, StringComparison.Ordinal);
        }

        // Its boxes tick the tree's: a name or a form here would send each agent twice, or send one the tree had unticked.
        Assert.DoesNotContain("name=\"Targets\"", dialog, StringComparison.Ordinal);
        Assert.DoesNotContain("form=\"composer\"", dialog, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_dialog_groups_who_is_in_it_before_the_others_and_shows_each_ones_ownership_line()
    {
        using var console = Project();
        var dialog = Dialog(await PageAsync(console));

        var inIt = dialog.IndexOf("aria-label=\"In this conversation\"", StringComparison.Ordinal);
        var others = dialog.IndexOf($"aria-label=\"Others in {TranscriptConsole.Project}, not in it yet\"", StringComparison.Ordinal);
        var orders = dialog.IndexOf("data-for=\"orders@beta\"", StringComparison.Ordinal);
        var ledger = dialog.IndexOf("data-for=\"ledger@gamma\"", StringComparison.Ordinal);

        Assert.True(inIt >= 0 && others > inIt, "the groups are missing or out of order");
        Assert.True(inIt < orders && orders < others && others < ledger, "an agent is in the wrong group");
        Assert.Contains("<span class=\"rcp-owns\" title=\"The general ledger.\">The general ledger.</span>", dialog, StringComparison.Ordinal);

        // An agent that has said nothing about what it owns gets no line, never one put in its mouth.
        var billing = dialog[dialog.IndexOf("data-for=\"billing@beta\"", StringComparison.Ordinal)..];
        Assert.DoesNotContain("rcp-owns", billing[..billing.IndexOf("</li>", StringComparison.Ordinal)], StringComparison.Ordinal);

        // What the filter matches: name, machine and ownership line.
        Assert.Contains("data-find=\"ledger gamma the general ledger.\"", dialog, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_dialog_offers_one_select_all_a_filter_clear_and_done_and_no_everyone_box()
    {
        using var console = Project();
        var page = await PageAsync(console);
        var dialog = Dialog(page);

        Assert.Contains("id=\"recipients-every\"", dialog, StringComparison.Ordinal);
        Assert.Contains("id=\"recipients-filter\"", dialog, StringComparison.Ordinal);
        Assert.Contains("data-recipients-clear", dialog, StringComparison.Ordinal);
        Assert.Contains("data-recipients-done", dialog, StringComparison.Ordinal);
        Assert.Contains("data-recipients-close", dialog, StringComparison.Ordinal);

        // The person dropped "Everyone in this conversation" (exchange 128): it is drawn nowhere on the page.
        Assert.DoesNotContain("name=\"Everyone\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Everyone in this conversation", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_script_the_button_is_a_link_to_the_list_the_form_sends()
    {
        using var console = Project();
        var page = await PageAsync(console);

        Assert.Contains(
            "<a class=\"button quiet choose-to\" id=\"choose-to\" href=\"#to-list\" target=\"_self\"",
            page,
            StringComparison.Ordinal);
        Assert.Matches("""<aside class="recipients" aria-label="Who to talk to" data-new="(true|false)">\s*<h2 id="to-list">To</h2>""", page);

        // And the list is still where the boxes the form sends are.
        var list = page[page.IndexOf("id=\"to-list\"", StringComparison.Ordinal)..];
        Assert.Contains("name=\"Targets\" value=\"ledger@gamma\"", list, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_region_a_following_page_replaces_carries_the_dialogs_rows_fresh()
    {
        using var console = Project();
        using var client = console.CreateClient();
        var token = TestContext.Current.CancellationToken;

        var region = await client.GetStringAsync(new Uri(PageUri + "&handler=Follow", UriKind.Relative), token);
        var template = region.IndexOf("<template id=\"recipients-fresh\">", StringComparison.Ordinal);

        Assert.True(template >= 0, "the followed region carries no fresh rows for an open dialog");
        Assert.Contains("data-for=\"ledger@gamma\"", region[template..], StringComparison.Ordinal);
    }

    [Fact]
    public void The_dialog_closes_on_the_backdrop_only_for_a_press_that_began_there_and_hands_the_box_back_unscrolled()
    {
        var page = ScriptSource.Page("src/Parley.Web/Pages/Conversations/Detail.cshtml");
        var code = ScriptSource.Code(page, "var dialog = document.getElementById(\"recipients-dialog\");");

        // A drag that selects text in the box and ends on the backdrop must not close it (the image viewer's rule).
        ScriptSource.Once(
            code,
            "dialog.addEventListener(\"pointerdown\", function (e) { pressedOutside = e.target === dialog && outside(e); });",
            "the backdrop no longer remembers where a press began");
        ScriptSource.Once(
            code,
            "if (pressedOutside && e.target === dialog && outside(e)) { dialog.close(); }",
            "the backdrop closes the dialog on a press that began inside it");

        // Back to the message box without moving the conversation, the point of the dialog.
        ScriptSource.Once(
            code,
            "(box && box.offsetParent !== null ? box : choose).focus({ preventScroll: true });",
            "closing no longer hands focus back to the message box where it is");

        // A tick goes to the tree's box, with the event its script, the draft memory and the chips listen for.
        ScriptSource.Once(
            code,
            "box.checked = on; box.dispatchEvent(new Event(\"change\", { bubbles: true }));",
            "a tick in the dialog no longer reaches the box the form sends");
    }

    [Fact]
    public void The_stylesheet_closes_every_block_it_opens()
    {
        // A merge dropped the brace closing the Register dialog's phone rules, which put every rule after it, this dialog's
        // and the file viewer's, inside a phone-only media query: on a tablet the dialog drew as stacked cards.
        var css = System.Text.RegularExpressions.Regex.Replace(
            File.ReadAllText(ScriptSource.RepositoryPath("src/Parley.Web/Brand/components.css")),
            @"/\*.*?\*/",
            string.Empty,
            System.Text.RegularExpressions.RegexOptions.Singleline,
            TimeSpan.FromSeconds(2));
        var depth = 0;

        foreach (var c in css)
        {
            depth += c == '{' ? 1 : c == '}' ? -1 : 0;
            Assert.True(depth >= 0, "a block is closed that was never opened");
        }

        Assert.Equal(0, depth);
    }
}
