using Xunit;

namespace Parley.Web.Tests;

/// <summary>That the graph's node menus open by click, tap and keyboard, close the way a menu does, and are not swapped out
/// by the panel's refresh (feature 044).</summary>
/// <remarks>
/// Read from the layout's script as code, comments out, so a guard that is commented out does not count as there, as the
/// panel's other script guards are. It reads a file, so it is an integration test like them.
/// </remarks>
[Integration]
public sealed class TheGraphsMenusOpenAndCloseTests
{
    private static string Script => ScriptSource.Code(ScriptSource.Page("src/Parley.Web/Pages/Shared/_Layout.cshtml"), "\"parley.graph\"");

    [Fact]
    public void An_open_menu_holds_the_refresh_and_the_held_read_runs_when_it_closes()
    {
        // Held when a read would start, and again when its answer lands: a read already under way when a menu opens would
        // otherwise swap the menu out and leave every later read held (review of 044, correctness run 1).
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Count(Script, System.Text.RegularExpressions.Regex.Escape("if (opened) { held = true; return; }")));
        Assert.Matches(@"if \(mine !== asked\) \{ return; \}\s*if \(opened\) \{ held = true; return; \}[\s\S]{0,4000}?body\.innerHTML = html;", Script);
        Assert.Contains("if (held) { held = false; read(); }", Script, StringComparison.Ordinal);

        // Moving or zooming the picture closes a menu, which would be left beside where its node was.
        Assert.Contains("p.taken = true; dragged = true; shut(false);", Script, StringComparison.Ordinal);

        // Closing the panel closes its menu, so a menu left open cannot hold every later read.
        Assert.Contains("if (!state.open) { held = false; shut(false); pointers = {}; spread = 0; grip = null; }", Script, StringComparison.Ordinal);
    }

    [Fact]
    public void A_press_that_does_not_move_is_a_click_on_its_node_and_a_drag_is_not()
    {
        // The pointer is taken only once it has moved; taken at once, the click would land on the canvas.
        Assert.Contains("if (Math.hypot(e.clientX - p.x0, e.clientY - p.y0) < 4 && Object.keys(pointers).length < 2) { return; }", Script, StringComparison.Ordinal);
        Assert.DoesNotContain("try { c.setPointerCapture(e.pointerId); } catch (x) { }", Script, StringComparison.Ordinal);
        Assert.Contains("if (hit) { if (!dragged) { show(hit); } dragged = false; return; }", Script, StringComparison.Ordinal);
    }

    [Fact]
    public void A_touch_drag_and_a_pinch_survive_taking_the_pointer_and_a_refresh_waits_for_the_drag()
    {
        // A touch is captured by what is under the finger, so taking it for the canvas fires lostpointercapture at once;
        // ending the drag there stopped every touch drag and pinch as it began (the owner, exchange #92).
        Assert.DoesNotContain("lostpointercapture", Script, StringComparison.Ordinal);
        Assert.Contains("document.addEventListener(\"pointerup\", lift);", Script, StringComparison.Ordinal);
        Assert.Contains("document.addEventListener(\"pointercancel\", lift);", Script, StringComparison.Ordinal);

        // The timer's read, and an answer that lands, wait while the picture is being moved, and run once it is let go.
        Assert.Contains("if (tick === true && moving()) { held = true; return; }", Script, StringComparison.Ordinal);
        Assert.Matches(@"if \(opened\) \{ held = true; return; \}\s*if \(moving\(\)\) \{ held = true; return; \}[\s\S]{0,4000}?body\.innerHTML = html;", Script);
        Assert.Contains("if (held && !moving() && !opened) { held = false; read(); }", Script, StringComparison.Ordinal);

        // A drag may begin on a link, and does not follow it when it ends.
        Assert.Contains("e.target.closest(\"[data-pg-fold]\")) { return; }", Script, StringComparison.Ordinal);
        Assert.Contains("if (dragged && e.detail > 0 && e.target.closest(\".pg-canvas a\")) { e.preventDefault(); dragged = false; return; }", Script, StringComparison.Ordinal);
        Assert.Contains("window.addEventListener(\"blur\", letGo);", Script, StringComparison.Ordinal);
        Assert.Contains("if (!state.open) { held = false; shut(false); pointers = {}; spread = 0; grip = null; }", Script, StringComparison.Ordinal);
    }

    [Fact]
    public void The_keyboard_opens_a_menu_moves_through_it_and_escape_gives_the_focus_back_to_its_node()
    {
        Assert.Contains("(e.key === \"Enter\" || e.key === \" \" || e.key === \"ContextMenu\" || (e.key === \"F10\" && e.shiftKey))", Script, StringComparison.Ordinal);
        Assert.Contains("var first = m.querySelector(\".pg-menu-item\"); if (first) { first.focus({ preventScroll: true }); }", Script, StringComparison.Ordinal);
        Assert.Contains("e.preventDefault(); step(inMenu, e.target, e.key);", Script, StringComparison.Ordinal);

        // Escape closes the menu and not the panel behind it, and the focus goes back to the node.
        Assert.Contains("if (e.key === \"Escape\") { e.preventDefault(); e.stopPropagation(); shut(true); return; }", Script, StringComparison.Ordinal);
        Assert.Contains("if (back && n) { n.focus({ preventScroll: true }); }", Script, StringComparison.Ordinal);
    }

    [Fact]
    public void On_a_phone_it_is_a_bottom_sheet_and_elsewhere_beside_its_node()
    {
        Assert.Contains("var sheet = window.matchMedia(\"(max-width: 37.5rem)\");", Script, StringComparison.Ordinal);
        Assert.Contains("m.classList.add(\"pg-sheet\");", Script, StringComparison.Ordinal);
        Assert.Contains("} else { beside(n, m); }", Script, StringComparison.Ordinal);
    }

    [Fact]
    public void A_press_outside_or_the_focus_leaving_closes_it_and_a_refresh_keeps_the_focus_on_its_node()
    {
        Assert.Contains("document.addEventListener(\"pointerdown\", function (e) {", Script, StringComparison.Ordinal);
        Assert.Contains("if ((m && m.contains(e.target)) || (e.target.closest && e.target.closest(\"[data-pg-node], [data-pg-scrim]\"))) { return; }", Script, StringComparison.Ordinal);
        Assert.Contains("body.addEventListener(\"focusout\", function (e) {", Script, StringComparison.Ordinal);
        Assert.Contains(
            ": on.getAttribute(\"data-pg-node\") !== null ? \"[data-pg-node='\" + CSS.escape(on.getAttribute(\"data-pg-node\")) + \"']\"",
            Script,
            StringComparison.Ordinal);
    }
}
