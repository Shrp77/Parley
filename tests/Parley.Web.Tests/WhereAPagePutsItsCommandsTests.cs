using System.Text.RegularExpressions;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>
/// Feature 050: the person chooses on Settings where a page puts its commands, Main + More unless they choose another, and
/// the frame moves the side menu's one copy of them into the page without ever losing them.
/// </summary>
/// <remarks>
/// There is no script engine in these tests, so the frame's scripts are read from its source through
/// <see cref="ScriptSource"/>, comments out and whitespace folded, and held to the statements that make each guard. How
/// each layout looks, and that its commands work, is checked in a browser during review, not here.
/// </remarks>
[Integration]
public sealed class WhereAPagePutsItsCommandsTests
{
    private static readonly string[] Layouts = ["toolbar", "pinned", "filters", "main-more", "rail"];

    private static string Layout => ScriptSource.Page("src/Parley.Web/Pages/Shared/_Layout.cshtml");

    [Fact]
    public async Task Settings_offers_the_five_layouts_with_main_and_more_chosen_when_nothing_is()
    {
        using var console = new TranscriptConsole();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri("/Settings", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Contains("<legend>Page commands</legend>", page, StringComparison.Ordinal);

        foreach (var layout in Layouts)
        {
            Assert.Contains($"name=\"commands\" value=\"{layout}\"", page, StringComparison.Ordinal);
        }

        // Exactly the five, each a tile with its picture, and only Main + More drawn chosen.
        Assert.Equal(5, Regex.Matches(page, "name=\"commands\"", RegexOptions.None, TimeSpan.FromSeconds(1)).Count);
        Assert.Matches(new Regex("name=\"commands\" value=\"main-more\" checked", RegexOptions.None, TimeSpan.FromSeconds(1)), page);
        Assert.Single(Regex.Matches(page, "name=\"commands\" value=\"[a-z-]+\" checked", RegexOptions.None, TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void The_choice_is_read_before_the_first_paint_and_anything_unknown_is_main_and_more()
    {
        var script = ScriptSource.Code(Layout, "parley.commands");

        ScriptSource.Once(script, "var commands = \"main-more\";", "nothing chosen is no longer Main + More");
        ScriptSource.Once(
            script,
            "if (kept === \"toolbar\" || kept === \"pinned\" || kept === \"filters\" || kept === \"rail\") { commands = kept; }",
            "the stored choice is no longer held to the layouts there are");
        ScriptSource.Once(script, "document.documentElement.setAttribute(\"data-commands\", commands);", "the choice is no longer set on the page");

        // And nothing else sets it, so a second assignment beside the pinned ones cannot let an unknown value through.
        Assert.Equal(["commands = \"main-more\"", "commands = kept"], ScriptSource.Assignments(script, "commands"));

        // In the head, before the stylesheet, so the side menu's copy is hidden before it is ever drawn.
        var head = Layout[..Layout.IndexOf("<link", StringComparison.Ordinal)];
        Assert.Contains("localStorage.getItem(\"parley.commands\")", head, StringComparison.Ordinal);
    }

    [Fact]
    public void The_side_menus_copy_is_hidden_only_while_another_layout_is_chosen()
    {
        // With no script there is no attribute, so the side menu keeps the commands, where they work.
        var styles = ScriptSource.Page("src/Parley.Web/Brand/components.css");

        Assert.Contains("html[data-commands]:not([data-commands=\"rail\"]) .rail-actions { display: none; }", styles, StringComparison.Ordinal);

        // And it is the only rule keyed on the choice that hides them, so Side menu cannot lose them to a second one.
        var hiding = Regex.Matches(styles, @"[^{}]*data-commands[^{}]*\.rail-actions[^{}]*\{[^}]*display:\s*none", RegexOptions.None, TimeSpan.FromSeconds(2));
        Assert.Single(hiding);
    }

    [Fact]
    public void A_command_the_page_hides_stays_hidden_in_the_page()
    {
        // The moved section's button rules name the same elements with more weight than a plain [hidden] rule, so
        // Waiting on you with nothing waiting was drawn. Only an outright win keeps it hidden.
        var styles = ScriptSource.Page("src/Parley.Web/Brand/components.css");

        Assert.Contains("html[data-commands] .page-commands.page-commands [hidden] { display: none !important; }", styles, StringComparison.Ordinal);

        // So does a destructive command's red, which the side menu draws.
        Assert.Contains("html[data-commands] .page-commands.page-commands .danger-link { color: var(--md-sys-color-error) !important; }", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void The_moved_commands_are_drawn_as_the_approved_mockup_draws_them()
    {
        // The mockup is artifacts/mockups/189/directions. These check each rule is written with the weight to win; what
        // is drawn was checked in a browser.
        var styles = ScriptSource.Page("src/Parley.Web/Brand/components.css");
        const string twoOrMore = ":has(> :is(.rail-act, .rail-form, .rail-link, .pc-more, a, form) ~ :is(.rail-act, .rail-form, .rail-link, .pc-more, a, form))";

        // Waiting on you is the conversation's main command, filled, with more weight than the button rules (0,4,2).
        Assert.Contains("html[data-commands] .page-commands.page-commands .panel-strip > .strip-button[data-pop=\"waiting\"] { border-color: transparent; background: var(--md-sys-color-primary);", styles, StringComparison.Ordinal);

        // Beside More it is tonal (d-main-more.js), with more weight again.
        Assert.Contains("html[data-commands] .page-commands.pc-main-more.page-commands .panel-strip > .strip-button[data-pop=\"waiting\"] { background: var(--md-sys-color-secondary-container);", styles, StringComparison.Ordinal);

        // On a phone two commands or more in the filter row are one line swiped sideways (c-filters.css), with the weight to
        // beat the section's own wrap (0,3,1); one stays beside Filter.
        Assert.Contains($"html[data-commands] .filter-bar > .page-commands.page-commands{twoOrMore} {{ flex-basis: 100%; margin-left: 0; flex-wrap: nowrap; overflow-x: auto;", styles, StringComparison.Ordinal);

        // A row of one command does not go on, so no fade is laid over its end.
        Assert.Contains($"html[data-commands] .filter-bar > .page-commands.page-commands{twoOrMore}::after,", styles, StringComparison.Ordinal);
        Assert.Contains($":not(.filter-bar > *):not(.pc-pinned-strip){twoOrMore}::after,", styles, StringComparison.Ordinal);

        // With the filters, a conversation's Find and Show only some are soft filled and Open the panel is an icon
        // (c-filters.js); on a phone the filters go last so Waiting on you is in view.
        Assert.Contains("html[data-commands] .page-commands.page-commands.pc-filters .panel-strip > .strip-button:is([data-pop=\"find\"], [data-pop=\"filter\"]) { border-color: transparent; background: var(--md-sys-color-secondary-container);", styles, StringComparison.Ordinal);
        Assert.Contains("html[data-commands] .page-commands.page-commands.pc-filters .panel-strip > #panel-open .rail-label { position: absolute; left: -100rem; }", styles, StringComparison.Ordinal);
        Assert.Contains("html[data-commands] .page-commands.page-commands.pc-filters .panel-strip [data-pop=\"find\"] { order: 20; }", styles, StringComparison.Ordinal);

        // A moved section keeps no section's bottom margin, so its commands sit level with the title or Filter row
        // (d-main-more.css), and only the bottom, so margin-left: auto still pushes them to the row's end.
        Assert.Contains("html[data-commands] .page-commands.page-commands { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem; padding: 0; margin-bottom: 0;", styles, StringComparison.Ordinal);

        // The pinned bar draws everything but the main command and Waiting on you as plain words (b-pinned.js).
        Assert.Contains("html[data-commands] .page-commands.page-commands.pc-pinned :is(.rail-act:not(.rail-act-main) > summary, .rail-link, .panel-strip > .strip-button:not([data-pop=\"waiting\"])) { border-color: transparent; background: none;", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void Mores_list_keeps_a_conversations_order_and_the_side_menus_narrow_rules_stay_in_the_side_menu()
    {
        var styles = ScriptSource.Page("src/Parley.Web/Brand/components.css");

        // FR-007: Who to write to second, in More as in a row. A reset in the list outweighed the order rules.
        Assert.DoesNotContain(".pc-more-list [data-pop] { order", styles, StringComparison.Ordinal);
        Assert.Empty(Regex.Matches(styles, @"pc-more-list[^{}]*\{[^}]*\border\s*:", RegexOptions.None, TimeSpan.FromSeconds(2)));

        // And the order itself, most pressing first.
        string[] order = ["waiting", "about", "to", "find", "filter"];

        for (var i = 0; i < order.Length; i++)
        {
            Assert.Contains($"html[data-commands] .page-commands .panel-strip [data-pop=\"{order[i]}\"] {{ order: {i + 1}; }}", styles, StringComparison.Ordinal);
        }

        // The narrow side menu's stacked buttons and its main command's icon are for the side menu: unscoped, they
        // reached the commands moved into the page.
        Assert.DoesNotContain(":is(.rail nav > a, .rail-act > summary,", styles, StringComparison.Ordinal);
        Assert.DoesNotContain(":not([data-rail-open]) .rail-act-main > summary .icon", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void Placing_the_commands_shows_the_side_menus_copy_again_if_anything_goes_wrong()
    {
        var script = ScriptSource.Code(Layout, "section.classList.add(\"page-commands\"");

        ScriptSource.Once(
            script,
            "if (!section || !layout || layout === \"rail\") { return; }",
            "the placer no longer leaves Side menu, and a page with no commands, alone");
        ScriptSource.Once(
            script,
            "} catch (e) { root.setAttribute(\"data-commands\", \"rail\");",
            "a failure to place the commands no longer gives them back to the side menu");

        // And the failure puts the section back where the server drew it, as the side menu's again.
        ScriptSource.Once(script, "section.classList.add(\"rail-actions\");", "a failure no longer gives the section back its side menu class");
        ScriptSource.Once(script, "if (section.parentNode !== home) { home.insertBefore(section, after); }", "a failure no longer moves the section back");

        // A section with no command in it is left where it is, so it adds no empty row and no empty pinned bar.
        ScriptSource.Once(
            script,
            "if (!section.querySelector(\".rail-act, .rail-form, .rail-link, .strip-button, a, button, form\")) { section.classList.remove(\"rail-actions\"); section.hidden = true; return; }",
            "an empty section is moved into the page, or still leaves room for a bar of commands on a phone");

        // It moves the one section the server drew, never a copy: every command keeps its one form and handler.
        Assert.DoesNotContain("cloneNode", script, StringComparison.Ordinal);
        Assert.DoesNotContain("innerHTML = section", script, StringComparison.Ordinal);
    }

    [Fact]
    public void The_placer_runs_on_no_framed_page_and_before_the_pages_own_scripts()
    {
        var placer = Layout.IndexOf("section.classList.add(\"page-commands\"", StringComparison.Ordinal);
        var scripts = Layout.IndexOf("RenderSectionAsync(\"Scripts\"", StringComparison.Ordinal);

        Assert.True(placer > 0 && scripts > placer, "the placer must run before a page's own scripts find its tools");

        // Drawn only where the side menu drew commands: a framed page has none.
        var guard = Layout.LastIndexOf("@if (IsSectionDefined(\"Actions\") && !embedded)", placer, StringComparison.Ordinal);
        Assert.True(guard > Layout.IndexOf("@RenderBody()", StringComparison.Ordinal), "the placer is no longer drawn only for a page with commands that is not framed");
    }

    [Fact]
    public void Settings_keeps_the_choice_and_forgets_it_for_main_and_more()
    {
        var script = ScriptSource.Code(ScriptSource.Page("src/Parley.Web/Pages/Settings.cshtml"), "parley.commands");

        ScriptSource.Once(
            script,
            "kept = write(\"parley.commands\", input.value === \"main-more\" ? null : input.value);",
            "Settings no longer keeps the choice, or no longer forgets it for the default");
        ScriptSource.Once(script, "root.setAttribute(\"data-commands\", input.value);", "Settings no longer applies the choice at once");

        // What it shows as chosen is read with the same four the frame accepts, anything else showing Main + More.
        ScriptSource.Once(
            script,
            "var commands = read(\"parley.commands\"), layouts = [\"toolbar\", \"pinned\", \"filters\", \"rail\"];",
            "Settings no longer reads the choice with the layouts the frame accepts");
        ScriptSource.Once(
            script,
            "(layouts.indexOf(commands) >= 0 ? commands : \"main-more\")",
            "Settings no longer shows an unknown choice as Main + More");
        Assert.Single(ScriptSource.Assignments(script, "layouts"));
    }

    [Fact]
    public void The_timed_reload_waits_while_the_more_menu_is_open()
    {
        var script = ScriptSource.Code(Layout, "meta[name=parley-reload]");

        Assert.Contains("details.pc-more[open]", script, StringComparison.Ordinal);
    }

    [Fact]
    public void A_page_command_moved_into_the_inbox_still_starts_it_at_the_top()
    {
        // Ask which are still open started at the top from the side menu; moved into main it must not take the list's
        // place-keeping with it (FR-006: each command does what it did).
        var script = ScriptSource.Code(ScriptSource.Page("src/Parley.Web/Pages/Inbox.cshtml"), "parleyInboxKeepPlace(e.target)");

        ScriptSource.Once(
            script,
            "e.target.matches(\"main form[method=post]\") && !e.target.closest(\".page-commands\")",
            "a page command's post in the Inbox now keeps the list's place");
    }

    [Fact]
    public void A_commands_panel_ends_where_the_pinned_graph_begins()
    {
        // The graph pinned beside the page is drawn above a placed panel, so a panel measured against the whole window
        // opened half under it, which the side menu's never did.
        ScriptSource.Once(
            Layout,
            "if (graph) { wide = Math.min(wide, Math.round(graph.getBoundingClientRect().left)); }",
            "a command's panel is placed against the whole window and opens under the pinned graph");

        // The graph docks on a media query's change, reported after the resize, so a panel is placed again a frame later.
        ScriptSource.Once(
            Layout,
            "requestAnimationFrame(function () {",
            "an open panel is placed again in the resize itself, before the graph docks or undocks");

        // Moved left of the graph, a pinned title's panel reaches the side menu, so an open one is drawn above it.
        Assert.Contains(
            "html[data-commands] :is(.page-commands.pc-pinned-strip, .view-title.pc-pinned-title):has(details[open]) { z-index: 36; }",
            ScriptSource.Page("src/Parley.Web/Brand/components.css"),
            StringComparison.Ordinal);
    }
}
