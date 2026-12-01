using System.Text.RegularExpressions;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>That the conversations list lays out by its own width, so the pinned graph does not squeeze its names to one
/// letter a line (feature 044's screenshots, and the same on main).</summary>
/// <remarks>
/// At 1440 pixels with the graph pinned the list has about 24rem, and its five fixed columns need about 29rem before the name
/// gets any. Its narrow layout was a query on the window, which a pinned panel does not change. Read from the stylesheet as
/// code, comments out, so a rule left only in a comment does not count. It reads a file, so it is an integration test.
/// </remarks>
[Integration]
public sealed class TheConversationsListFitsBesideTheGraphTests
{
    private static string Css =>
        Regex.Replace(
            Regex.Replace(ScriptSource.Page("src/Parley.Web/Brand/components.css"), @"/\*[\s\S]*?\*/", string.Empty, RegexOptions.None, TimeSpan.FromSeconds(2)),
            @"\s+",
            " ",
            RegexOptions.None,
            TimeSpan.FromSeconds(2));

    [Fact]
    public void The_list_is_its_own_size_container_and_its_narrow_layout_asks_the_list_not_the_window()
    {
        var css = Css;

        Assert.Contains(".grid { container: grid / inline-size; }", css, StringComparison.Ordinal);

        const string Narrow = "@container grid (max-width: 40rem) {";
        const string Row = ".select-grid .grid-head, .select-grid .grid-row > summary { grid-template-columns: 1.6rem minmax(0, 1fr) auto auto; }";

        var query = css.IndexOf(Narrow, StringComparison.Ordinal);
        var row = css.IndexOf(Row, StringComparison.Ordinal);

        Assert.True(query >= 0, "No container query for the list.");
        Assert.True(row > query, "The list's narrow columns are not inside its container query.");
        Assert.DoesNotContain("@media", css[query..row], StringComparison.Ordinal);

        // Still inside the query's block where the row's rule starts: its braces never close the block before it.
        var depth = 1;

        foreach (var c in css[(query + Narrow.Length)..row])
        {
            depth += c switch { '{' => 1, '}' => -1, _ => 0 };
            Assert.True(depth > 0, "The container query's block closes before the list's narrow columns.");
        }
    }
}
