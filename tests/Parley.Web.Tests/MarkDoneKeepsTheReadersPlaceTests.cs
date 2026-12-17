using Xunit;

namespace Parley.Web.Tests;

/// <summary>
/// That pressing Mark done or Close on a conversation page leaves the reader where they were, and does not carry them to the
/// newest message.
/// </summary>
/// <remarks>
/// Owner, exchange #257: each press posts the whole page, and the page that came back opened at the bottom, as if a message had
/// been added. Nothing is added: the to-do's own entry changes where it stands. There is no script engine in these tests, so
/// each guard is read from the page's source (<see cref="ScriptSource"/>).
/// </remarks>
[Integration]
public sealed class MarkDoneKeepsTheReadersPlaceTests
{
    private static string Page => ScriptSource.Page("src/Parley.Web/Pages/Conversations/Detail.cshtml");

    private static string Presses => ScriptSource.Code(Page, "function keepPlace(");

    private static string Opening => ScriptSource.Code(Page, "sessionStorage.removeItem(\"parley.todo-place\")");

    [Fact]
    public void Both_presses_write_the_place_before_the_page_is_posted()
    {
        Assert.Contains("sessionStorage.setItem(\"parley.todo-place\"", Presses, StringComparison.Ordinal);
        Assert.Contains("var turn = button.closest(\"li.turn[id]\");", Presses, StringComparison.Ordinal);
        Assert.Contains("top: turn ? turn.getBoundingClientRect().top : 0", Presses, StringComparison.Ordinal);
        Assert.Contains("keepPlace(done); marker.submit();", Presses, StringComparison.Ordinal);
        Assert.Contains("keepPlace(close); closer.submit();", Presses, StringComparison.Ordinal);
    }

    [Fact]
    public void The_page_that_comes_back_puts_the_reader_back_instead_of_at_the_newest_message()
    {
        // Read once and removed, for this page only and only while fresh, so a later visit opens at the newest message.
        Assert.Contains("place.path !== location.pathname", Opening, StringComparison.Ordinal);
        Assert.Contains("Date.now() - place.at < 60000", Opening, StringComparison.Ordinal);

        // The entry goes back where it stood on screen; the tail is only the other branch.
        Assert.Contains(
            "jump(window.scrollY + held.getBoundingClientRect().top - place.top)", Opening, StringComparison.Ordinal);
        Assert.Contains(
            "back(); window.addEventListener(\"load\", back); } else if (!window.location.hash) { tail(); window.addEventListener(\"load\", tail); }",
            Opening,
            StringComparison.Ordinal);

        // The reader moving ends it, so the second look after load does not pull them back.
        Assert.Contains("\"wheel\", \"keydown\", \"pointerdown\", \"touchstart\"", Opening, StringComparison.Ordinal);
    }
}
