using System.Text.RegularExpressions;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>That the conversations list lays out by its own width, so the pinned graph does not squeeze its names to one
/// letter a line (feature 044's screenshots, and the same on main).</summary>
/// <remarks>
/// At 1440 pixels with the graph pinned the list has about 24rem, and its fixed columns need more than that before the name
/// gets any. Its narrow layout was a query on the window, which a pinned panel does not change. Read from the stylesheet as
/// code, comments out, so a rule left only in a comment does not count. It reads a file, so it is an integration test.
/// </remarks>
[Integration]
public sealed class TheConversationsListFitsBesideTheGraphTests
{
    private const string Columns = ".select-grid .grid-head, .select-grid .grid-row > summary { grid-template-columns: ";

    private static string Css =>
        Regex.Replace(
            Regex.Replace(ScriptSource.Page("src/Parley.Web/Brand/components.css"), @"/\*[\s\S]*?\*/", string.Empty, RegexOptions.None, TimeSpan.FromSeconds(2)),
            @"\s+",
            " ",
            RegexOptions.None,
            TimeSpan.FromSeconds(2));

    /// <summary>The rules of the container query that lays the list out at this width: its own braces, and no more.</summary>
    private static string Within(string css, string width)
    {
        foreach (Match query in Regex.Matches(css, $@"@container grid \(max-width: {Regex.Escape(width)}\) \{{", RegexOptions.None, TimeSpan.FromSeconds(2)))
        {
            var from = query.Index + query.Length;
            var depth = 1;
            var to = from;

            for (; depth > 0; to++)
            {
                depth += css[to] switch { '{' => 1, '}' => -1, _ => 0 };
            }

            if (css[from..to].Contains(Columns, StringComparison.Ordinal))
            {
                return css[from..to];
            }
        }

        Assert.Fail($"No container query for the list at {width}.");
        return string.Empty;
    }

    [Theory]
    [InlineData("56rem", "1.6rem minmax(0, 1fr) 4.75rem 10rem 6.5rem;")]
    [InlineData("40rem", "1.6rem minmax(0, 1fr) auto 3rem;")]
    [InlineData("17rem", "1.6rem minmax(0, 1fr) 3rem;")]
    public void The_list_is_its_own_size_container_and_its_narrow_layouts_ask_the_list_not_the_window(string width, string columns)
    {
        var css = Css;

        Assert.Contains(".grid { container: grid / inline-size; }", css, StringComparison.Ordinal);

        var rules = Within(css, width);

        Assert.Contains(Columns + columns, rules, StringComparison.Ordinal);
        Assert.DoesNotContain("@media", rules, StringComparison.Ordinal);
    }

    /// <summary>Feature 080: the state has a column of its own, and with no room for one a line of its own.</summary>
    [Fact]
    public void Every_rows_state_begins_at_one_place_and_every_row_is_as_high_as_the_others()
    {
        var css = Css;

        // Fixed columns, so one row's words move nothing in another; a shrinking name, so it cannot push them either.
        Assert.Contains(Columns + "1.6rem minmax(0, 1fr) 17rem 4.75rem 10rem 6.5rem;", css, StringComparison.Ordinal);
        Assert.Contains(".select-grid .grid-row > summary { box-sizing: border-box; min-height: 3.5rem;", css, StringComparison.Ordinal);

        // A tablet: both lines are there whether or not a row has a state.
        var tablet = Within(css, "56rem");

        Assert.Contains(".select-grid .grid-row > summary { grid-template-rows: 1.5rem 1.625rem;", tablet, StringComparison.Ordinal);
        Assert.Contains(".select-grid .grid-row > summary > .row-state { grid-column: 2 / 4; grid-row: 2;", tablet, StringComparison.Ordinal);
        Assert.Contains(".select-grid .head-state { display: none; }", tablet, StringComparison.Ordinal);

        // A phone: the short time, and Archive as an icon a finger can hit.
        var phone = Within(css, "40rem");

        Assert.Contains(".select-grid .when .long { display: none; }", phone, StringComparison.Ordinal);
        Assert.Contains(".select-grid .when .short { display: inline; }", phone, StringComparison.Ordinal);
        Assert.Contains("width: 3rem; min-width: 3rem; min-height: 3rem;", phone, StringComparison.Ordinal);
        Assert.Contains(".select-grid .row-act .word { display: none; }", phone, StringComparison.Ordinal);
        Assert.Contains(".grid-detail .row-more { display: block; }", phone, StringComparison.Ordinal);
    }
}
