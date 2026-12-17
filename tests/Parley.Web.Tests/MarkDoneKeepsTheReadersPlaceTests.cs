using Xunit;

namespace Parley.Web.Tests;

/// <summary>
/// That pressing Mark done, Mark as done or Close on a conversation page leaves the reader where they were, and does not carry
/// them to the newest message.
/// </summary>
/// <remarks>
/// Owner, exchange #257: each press posts the whole page, and the page that came back opened at the bottom, as if a message had
/// been added; it should not scroll at all. There is no script engine in these tests, so each guard is read from the page's
/// source (<see cref="ScriptSource"/>), whole statements at a time, so that weakening any one condition fails.
/// </remarks>
[Integration]
public sealed class MarkDoneKeepsTheReadersPlaceTests
{
    private static string Page => ScriptSource.Page("src/Parley.Web/Pages/Conversations/Detail.cshtml");

    private static string Presses => ScriptSource.Code(Page, "function keepPlace(");

    private static string Opening => ScriptSource.Code(Page, "sessionStorage.removeItem(\"parley.pressed-place\")");

    [Fact]
    public void Every_press_writes_the_place_for_this_conversation_before_the_page_is_posted()
    {
        Assert.Contains(
            "sessionStorage.setItem(\"parley.pressed-place\", JSON.stringify({ conversation: document.getElementById(\"mark-done\").getAttribute(\"data-conversation\"), at: Date.now(), y: window.scrollY, id: turn ? turn.id : \"\", top: turn ? turn.getBoundingClientRect().top : 0 }));",
            Presses,
            StringComparison.Ordinal);
        Assert.Contains("var turn = button.closest(\"li.turn[id]\");", Presses, StringComparison.Ordinal);
        Assert.Contains("keepPlace(done); marker.submit();", Presses, StringComparison.Ordinal);
        Assert.Contains("keepPlace(close); closer.submit();", Presses, StringComparison.Ordinal);

        // Every conversation shares one path, so the form names the conversation the place belongs to.
        Assert.Contains("data-conversation=\"@($\"{Model.Project}/{Model.Id}\")\"", Page, StringComparison.Ordinal);
    }

    [Fact]
    public void The_place_counts_once_only_for_this_conversation_while_fresh_and_never_over_a_named_message()
    {
        Assert.Contains(
            "var stored = sessionStorage.getItem(\"parley.pressed-place\"); sessionStorage.removeItem(\"parley.pressed-place\"); place = JSON.parse(stored || \"null\");",
            Opening,
            StringComparison.Ordinal);
        Assert.Contains(
            "if (!place || !conversation || place.conversation !== conversation || !(Date.now() - place.at >= 0 && Date.now() - place.at < 60000) || window.location.hash) { place = null; }",
            Opening,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_else_sets_what_the_guards_compare()
    {
        // A pinned guard is defeated by a second assignment anywhere, or by reading the conversation from somewhere else,
        // without touching the statement pinned, so every assignment is held.
        Assert.Equal(
            ["place = null", "place = JSON.parse(stored || \"null\")", "place = null", "place = null"],
            ScriptSource.Assignments(Opening, "place"));
        Assert.Equal(["pressedOn = document.getElementById(\"mark-done\")"], ScriptSource.Assignments(Opening, "pressedOn"));
        Assert.Equal(
            ["conversation = pressedOn ? pressedOn.getAttribute(\"data-conversation\") : null"],
            ScriptSource.Assignments(Opening, "conversation"));
        Assert.Equal(["settled = false", "settled = true"], ScriptSource.Assignments(Opening, "settled"));
    }

    [Fact]
    public void The_page_that_comes_back_puts_the_reader_back_until_they_move_instead_of_at_the_newest_message()
    {
        Assert.Contains(
            "var back = function () { if (settled) { return; } var held = place.id ? document.getElementById(place.id) : null; if (held) { jump(window.scrollY + held.getBoundingClientRect().top - place.top); } else { jump(place.y); } };",
            Opening,
            StringComparison.Ordinal);
        Assert.Contains(
            "[\"wheel\", \"keydown\", \"pointerdown\", \"touchstart\"].forEach(function (name) { window.addEventListener(name, function () { settled = true; }, { once: true, passive: true, capture: true }); });",
            Opening,
            StringComparison.Ordinal);
        Assert.Contains(
            "back(); window.addEventListener(\"load\", back); } else if (!window.location.hash) { tail(); window.addEventListener(\"load\", tail); }",
            Opening,
            StringComparison.Ordinal);
    }
}
