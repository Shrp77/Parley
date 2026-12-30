using System.Diagnostics;
using System.Text.Encodings.Web;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>An agent's Markdown is formatted, and a peer's text can do nothing else to the page.</summary>
[Integration]
public sealed class MarkdownTextTests
{
    /// <summary>A finder for which every conversation holds every image it is asked for.</summary>
    private static readonly Func<string, PlacedImage?> Every = name => new PlacedImage(name, "/img?n=" + name, "cap");

    private static string Html(string text)
    {
        using var written = new StringWriter();

        MarkdownText.Render(text).WriteTo(written, HtmlEncoder.Default);

        return written.ToString();
    }

    [Theory]
    [InlineData("exchange #3 {0}abc exchange #5")]
    [InlineData("exchange #3 {0}abc exchange #5 {0}def")]
    [InlineData("exchange #3 &#x202E;abc exchange #5 `{0}` *x{0}* &#x202E;")]
    [InlineData("{0}[words{0}](javascript:1) {0}then exchange #5{0}")]
    [InlineData("a{0} ![words{0}](https://example.test/a.png) b{0} exchange #7 c{0}")]
    [InlineData("![](https://example.test/&#x202E;cod.exe) exchange #5")]
    [InlineData("exchange #3 [](https://example.test/&#x202E;cod.exe)")]
    public void A_character_that_reorders_a_line_never_reaches_the_page_beside_a_button_or_a_link_made_words(string text)
    {
        var html = Html(text.Replace("{0}", ((char)0x202E).ToString(), StringComparison.Ordinal));

        Assert.DoesNotContain((char)0x202E, html);
        Assert.DoesNotContain("202E", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("8238", html, StringComparison.Ordinal);
        Assert.Contains("exchange-ref", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("**strong**", "<strong>strong</strong>")]
    [InlineData("*leaning*", "<em>leaning</em>")]
    [InlineData("`code`", "<code>code</code>")]
    [InlineData("# Title", "<h1>Title</h1>")]
    [InlineData("- one\n- two", "<li>one</li>")]
    [InlineData("1. one\n2. two", "<ol>")]
    [InlineData("> quoted", "<blockquote>")]
    [InlineData("```\nblock\n```", "<code>block\n</code></pre>")]
    [InlineData("| a | b |\n|---|---|\n| 1 | 2 |", "<td>1</td>")]
    [InlineData("first\nsecond", "<br")]
    public void Formatting_is_drawn(string text, string expected) =>
        Assert.Contains(expected, Html(text), StringComparison.Ordinal);

    /// <summary>Feature 069: a code block, fenced or indented, has one Copy button before its code, and the code is only its text.</summary>
    [Theory]
    [InlineData("```sh\ndotnet build\n```", "<code>dotnet build\n</code></pre>")]
    [InlineData("```sh&#32;visually-hidden\ncurl a.example\n```", "<code>curl a.example\n</code></pre>")]
    [InlineData("~~~sh&#9;filtered-out x=y\ncurl a.example\n~~~", "<code>curl a.example\n</code></pre>")]
    [InlineData("    dotnet build", "<code>dotnet build\n</code></pre>")]
    [InlineData("```\n</code><button class=\"code-copy\">x</button>\n```", "<code>&lt;/code&gt;&lt;button class=&quot;code-copy&quot;&gt;x&lt;/button&gt;\n</code></pre>")]
    public void A_code_block_has_a_copy_button_and_its_text_is_unchanged(string text, string code)
    {
        var html = Html(text);

        Assert.StartsWith("<pre class=\"code-block\"><button type=\"button\" class=\"code-copy\" title=\"Copy\" aria-label=\"Copy\"><svg", html, StringComparison.Ordinal);
        Assert.Contains("</svg></button>" + code, html, StringComparison.Ordinal);
        Assert.Equal(2, html.Split("<button").Length);
    }

    [Theory]
    [InlineData("Set `Currency` first.")]
    [InlineData("```\n\n```")]
    [InlineData("```\n```")]
    public void Code_in_a_sentence_and_a_blank_block_have_no_copy_button(string text) =>
        Assert.DoesNotContain("code-copy", Html(text), StringComparison.Ordinal);

    [Fact]
    public void A_placed_files_code_block_has_the_same_button()
    {
        using var written = new StringWriter();

        MarkdownText.RenderFile("```\ndotnet build\n```", Every).WriteTo(written, HtmlEncoder.Default);

        Assert.Equal(Html("```\ndotnet build\n```"), written.ToString());
        Assert.Contains("code-copy", written.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<script>alert(1)</script>", "<script")]
    [InlineData("<img src=x onerror=alert(1)>", "<img")]
    [InlineData("hello <b onclick=alert(1)>bold</b>", "<b ")]
    [InlineData("<style>body{display:none}</style>", "<style")]
    [InlineData("<form action=/x><button>go</button></form>", "<form")]
    [InlineData("<iframe src=http://example.com></iframe>", "<iframe")]
    public void Raw_html_is_only_words(string text, string never) =>
        Assert.DoesNotContain(never, Html(text), StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void Attributes_cannot_be_attached() =>
        Assert.DoesNotContain("onclick=", Html("# heading {onclick=alert(1)}\n\n[x](http://a.example){onclick=alert(1)}").Replace("{onclick=", "", StringComparison.Ordinal), StringComparison.Ordinal);

    [Theory]
    [InlineData("[click](javascript:alert(1))")]
    [InlineData("[click](JaVaScRiPt:alert(1))")]
    [InlineData("[click](&#x6A;avascript:alert(1))")]
    [InlineData("[click](data:text/html;base64,PHNjcmlwdD4=)")]
    [InlineData("[click](vbscript:x)")]
    [InlineData("[click](/Projects/alpha/Files)")]
    [InlineData("[click](#m1)")]
    [InlineData("[click][r]\n\n[r]: javascript:alert(1)")]
    [InlineData("<javascript:alert(1)>")]
    [InlineData("<file:///c:/secret>")]
    [InlineData("<someone@example.com>")]
    public void Only_web_addresses_become_links(string text)
    {
        var html = Html(text);

        Assert.DoesNotContain("<a ", html, StringComparison.Ordinal);
        Assert.DoesNotContain("href", html, StringComparison.Ordinal);
    }

    [Fact]
    public void The_words_of_a_refused_link_remain() =>
        Assert.Contains("click", Html("[click](javascript:alert(1))"), StringComparison.Ordinal);

    [Theory]
    [InlineData("[site](https://example.com/a)", "https://example.com/a")]
    [InlineData("see https://example.com/b today", "https://example.com/b")]
    [InlineData("<http://example.com/c>", "http://example.com/c")]
    public void A_web_address_opens_apart_from_the_console(string text, string address)
    {
        var html = Html(text);

        Assert.Contains($"href=\"{address}\"", html, StringComparison.Ordinal);
        Assert.Contains("target=\"_blank\"", html, StringComparison.Ordinal);
        Assert.Contains("rel=\"noopener noreferrer\"", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("![chart](https://example.com/pixel.png)", "chart")]
    [InlineData("![](https://example.com/pixel.png)", "https://example.com/pixel.png")]
    [InlineData("![chart](javascript:alert(1))", "chart")]
    public void An_image_is_never_fetched(string text, string words)
    {
        var html = Html(text);

        Assert.DoesNotContain("<img", html, StringComparison.Ordinal);
        Assert.DoesNotContain("src=", html, StringComparison.Ordinal);
        Assert.Contains(words, html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData('>')]
    [InlineData('[')]
    [InlineData('*')]
    [InlineData('`')]
    [InlineData('-')]
    public void The_longest_message_allowed_of_one_character_neither_crashes_nor_stalls_the_page(char mark)
    {
        var clock = Stopwatch.StartNew();

        _ = Html(new string(mark, 512_000));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed}");
    }

    [Fact]
    public void Deep_lists_do_not_crash_the_page()
    {
        var deep = string.Concat(Enumerable.Range(0, 2000).Select(i => new string(' ', i * 2) + "- x\n"));

        Assert.Contains("x", Html(deep), StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_written_is_nothing_drawn() => Assert.Empty(Html(string.Empty));

    /// <summary>The name drawn is this machine's own spelling, so nothing a peer wrote reaches the markup but the number.</summary>
    [Fact]
    public void Another_projects_exchange_becomes_a_button_that_says_which_project()
    {
        using var written = new StringWriter();

        MarkdownText.Render(
                "See **Alpha#351**, not C#1 or `alpha#2`.",
                name => string.Equals(name, "alpha", StringComparison.OrdinalIgnoreCase) ? "alpha" : null)
            .WriteTo(written, HtmlEncoder.Default);

        Assert.Equal(
            "<p>See <strong><button type=\"button\" class=\"exchange-ref\" data-exchange=\"351\" data-in-project=\"alpha\" "
            + "aria-expanded=\"false\" title=\"Show exchange alpha#351 here\">alpha#351</button></strong>, "
            + "not C#1 or <code>alpha#2</code>.</p>",
            written.ToString().Trim());
    }

    [Fact]
    public void A_reference_to_an_exchange_becomes_a_button_carrying_only_its_number()
    {
        var html = Html("Thanks for **the answers** on exchange #351.");

        Assert.Contains(
            "on exchange <button type=\"button\" class=\"exchange-ref\" data-exchange=\"351\" aria-expanded=\"false\" title=\"Show exchange #351 here\">#351</button>.",
            html,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("`exchange #351`")]
    [InlineData("```\nexchange #351\n```")]
    [InlineData("[exchange #351](https://example.com)")]
    [InlineData("on 351")]
    public void A_reference_in_code_a_link_or_any_other_form_stays_as_written(string text)
    {
        Assert.DoesNotContain("exchange-ref", Html(text), StringComparison.Ordinal);
    }

    [Fact]
    public void A_reference_inside_emphasis_in_a_links_words_stays_inside_the_link_as_written()
    {
        // The emphasis is not the link itself but sits inside it: a button there would be a control inside an anchor.
        var html = Html("[see *exchange #351*](https://example.com)");

        Assert.DoesNotContain("exchange-ref", html, StringComparison.Ordinal);
        Assert.Contains("<em>exchange #351</em></a>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void A_message_past_the_formatting_bound_is_shown_as_written_and_drawn_at_once()
    {
        // Review, performance lens run 2: a run of unclosed links took 11 s to parse at 256,000 characters, and a followed
        // conversation draws every message again every few seconds.
        var text = string.Concat(Enumerable.Repeat("[a](", (MarkdownText.MaxFormatted / 4) + 1));
        var watch = Stopwatch.StartNew();

        var html = Html(text);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"drawing took {watch.Elapsed}");
        Assert.Contains("<pre class=\"as-written\">[a](", html, StringComparison.Ordinal);
        Assert.Contains("Too long to format", html, StringComparison.Ordinal);
    }

    [Fact]
    public void A_message_within_the_bound_is_still_formatted()
    {
        Assert.Contains("<strong>x</strong>", Html("**x**" + new string(' ', 100)), StringComparison.Ordinal);
    }

    [Fact]
    public void The_bound_itself_is_formatted_and_one_past_it_is_not()
    {
        var atBound = "**x**" + new string('a', MarkdownText.MaxFormatted - 5);

        Assert.Equal(MarkdownText.MaxFormatted, atBound.Length);
        Assert.Contains("<strong>x</strong>", Html(atBound), StringComparison.Ordinal);
        Assert.DoesNotContain("<strong>", Html(atBound + "a"), StringComparison.Ordinal);
    }

    /// <summary>A pipe table: a header of <paramref name="columns"/> columns, then <paramref name="rows"/> rows of <paramref name="row"/>.</summary>
    private static string Table(int columns, int rows, string row = "|") =>
        "|" + string.Concat(Enumerable.Repeat("a|", columns)) + "\n|" + string.Concat(Enumerable.Repeat("-|", columns)) + "\n"
        + string.Concat(Enumerable.Repeat(row + "\n", rows));

    [Fact]
    public void A_file_whose_table_would_fill_out_to_millions_of_cells_is_shown_as_written_at_once()
    {
        // Review gate round 2 on #129: Markdig fills every row out to the widest, so these 32,004 characters, well within
        // the file bound, became 32 million cells, 3.6 GB and three seconds inside the parse.
        var text = Table(4_000, 8_000);
        Assert.True(text.Length < MarkdownText.MaxFormattedFile);
        var watch = Stopwatch.StartNew();

        using var written = new StringWriter();
        MarkdownText.RenderFile(text, _ => null).WriteTo(written, HtmlEncoder.Default);
        var html = written.ToString();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"drawing took {watch.Elapsed}");
        Assert.Contains("Too many table cells to format", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<td", html, StringComparison.Ordinal);
        Assert.True(html.Length < text.Length * 4, $"drew {html.Length} characters from {text.Length}");
        Assert.Empty(MarkdownText.ImageReferences(text + "\n\n![a](a.png)", Every));
    }

    [Fact]
    public void A_message_whose_table_would_fill_out_past_the_cell_bound_is_shown_as_written_at_once()
    {
        // 2,000 columns over 4,000 rows is 8 million cells from 16,000 characters, within a message's bound.
        var text = Table(2_000, 4_000)[..MarkdownText.MaxFormatted];
        var watch = Stopwatch.StartNew();

        var html = Html(text);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"drawing took {watch.Elapsed}");
        Assert.Contains("Too many table cells to format", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<td", html, StringComparison.Ordinal);
        Assert.True(html.Length < text.Length * 4, $"drew {html.Length} characters from {text.Length}");
    }

    [Theory]
    [InlineData(0x2028)]
    [InlineData(0x2029)]
    [InlineData(0x0085)]
    [InlineData(0x000C)]
    public void A_line_break_the_parser_keeps_inside_a_row_does_not_split_a_table_for_the_bound(int separator)
    {
        // Gate round 3 on #129: two of these inside a row read as a blank line to a counter that splits as
        // EnumerateLines does, while the parser keeps them in the row, so one table was counted as many small ones.
        // 400 columns over 1,000 rows is 400,000 cells against a bound of 20,000.
        var pair = new string((char)separator, 2);
        var text = "|" + string.Concat(Enumerable.Repeat("a|", 400)) + "\n|-|\n"
            + string.Concat(Enumerable.Repeat("|" + pair + "\n", 1_000));

        var html = Html(text);

        Assert.Contains("Too many table cells to format", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<td", html, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_that_reuses_one_long_reference_thousands_of_times_is_shown_as_written()
    {
        // Gate round 4 on #129: a 64 KB file of one 31,000-character definition used 4,700 times wrote 146 MB.
        var text = "[a]: https://example.com/" + new string('a', 31_000) + "\n\n"
            + string.Concat(Enumerable.Repeat("[x][a] ![y][a] ", 2_000));
        Assert.True(text.Length < MarkdownText.MaxFormattedFile);

        using var written = new StringWriter();
        MarkdownText.RenderFile(text, _ => null).WriteTo(written, HtmlEncoder.Default);
        var html = written.ToString();

        Assert.Contains("Too many repeated links and images to format", html, StringComparison.Ordinal);
        Assert.True(html.Length < text.Length * 4, $"drew {html.Length} characters from {text.Length}");
        Assert.Empty(MarkdownText.ImageReferences(text, Every));
    }

    [Fact]
    public void A_message_that_reuses_one_long_reference_is_shown_as_written()
    {
        var text = "[a]: https://example.com/" + new string('a', 7_000) + "\n\n"
            + string.Concat(Enumerable.Repeat("[x][a] ", 1_200));
        Assert.True(text.Length < MarkdownText.MaxFormatted);

        var html = Html(text);

        Assert.Contains("Too many repeated links and images to format", html, StringComparison.Ordinal);
        Assert.True(html.Length < text.Length * 4, $"drew {html.Length} characters from {text.Length}");
    }

    [Fact]
    public void A_text_that_writes_its_links_where_it_uses_them_is_still_formatted()
    {
        var text = string.Concat(Enumerable.Repeat("[docs](https://example.com/a/long/path/to/the/docs) and ", 200));

        Assert.Contains("<a href=\"https://example.com/a/long/path/to/the/docs\"", Html(text), StringComparison.Ordinal);
    }

    /// <summary>Blocks of quotes ten deep, each a few characters that draw as almost three hundred.</summary>
    private static string Quotes(int blocks) => string.Concat(Enumerable.Repeat(new string('>', 10) + "a\n\n", blocks));

    [Fact]
    public void A_message_whose_markup_would_pass_the_output_cap_is_shown_as_written_and_one_just_under_is_formatted()
    {
        // Gate round 5 on #129: every round found another shape that draws far more than it is long, so what is drawn is
        // capped as it is written. Nested quotes are one such shape no other check stops.
        var one = Html(Quotes(1)).Length;
        var per = Html(Quotes(2)).Length - one;
        var fits = (MarkdownText.MaxDrawn - (one - per)) / per;
        Assert.True(Quotes(fits + 1).Length <= MarkdownText.MaxFormatted, "the shape is longer than a message is formatted at");

        var under = Html(Quotes(fits));
        var over = Html(Quotes(fits + 1));

        Assert.DoesNotContain("Too large to format", under, StringComparison.Ordinal);
        Assert.Contains("<blockquote>", under, StringComparison.Ordinal);
        Assert.True(under.Length <= MarkdownText.MaxDrawn, $"drew {under.Length}");
        Assert.Contains("Too large to format, so shown as written.", over, StringComparison.Ordinal);
        Assert.DoesNotContain("<blockquote>", over, StringComparison.Ordinal);
        Assert.True(over.Length < Quotes(fits + 1).Length * 6, $"drew {over.Length}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_file_of_one_short_image_reference_used_thousands_of_times_draws_its_first_images_and_words_for_the_rest(bool held)
    {
        // Gate round 5 on #129: `![r]` is four characters, and each drew 1.5 KB of figure or half a kilobyte of note.
        var text = "[r]: flow.png\n\n" + string.Concat(Enumerable.Repeat("![r]", 15_990));
        Assert.True(text.Length <= MarkdownText.MaxFormattedFile);
        var asked = 0;

        using var written = new StringWriter();
        MarkdownText.RenderFile(text, name =>
        {
            asked++;
            return held ? new PlacedImage(name, "/img?x=1", "cap") : null;
        }).WriteTo(written, HtmlEncoder.Default);
        var html = written.ToString();

        Assert.DoesNotContain("to format, so shown as written", html, StringComparison.Ordinal);
        Assert.Contains($"This file shows its first {MarkdownText.MaxImagesDrawn} images", html, StringComparison.Ordinal);
        Assert.Equal(MarkdownText.MaxImagesDrawn, asked);
        Assert.True(html.Length < 256 * 1024, $"drew {html.Length} characters from {text.Length}");
        Assert.Equal(held ? ["flow.png"] : [], MarkdownText.ImageReferences(text, name => held ? new PlacedImage(name, "/img?x=1", "cap") : null));
    }

    [Fact]
    public void An_image_inside_another_images_words_is_neither_drawn_nor_looked_up_nor_named()
    {
        // Gate round 6 on #129: the outer image is replaced whole, so the inner one is never drawn, but a second walk of the
        // parse named it and the drawing looked it up and counted it toward the bound.
        var text = "![outer ![inner](inner.png)](outer.png)";
        var asked = new List<string>();

        var drawing = MarkdownText.DrawFile(text, name =>
        {
            asked.Add(name);
            return new PlacedImage(name, "/img?n=" + name, "cap");
        });
        using var written = new StringWriter();
        drawing.Html.WriteTo(written, HtmlEncoder.Default);

        Assert.Equal(["outer.png"], asked);
        Assert.Equal(["outer.png"], drawing.Images);
        Assert.DoesNotContain("inner.png", written.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_whose_markup_passes_the_output_cap_names_no_images()
    {
        // Gate round 6 on #129: a file shown as written for the markup it would draw still counted and zipped its images.
        // Quotes nested ten deep draw almost three hundred characters for thirteen, with no other check stopping them.
        var text = "![a](a.png)\n\n" + Quotes(4_900);
        Assert.True(text.Length <= MarkdownText.MaxFormattedFile);

        var drawing = MarkdownText.DrawFile(text, Every);
        using var written = new StringWriter();
        drawing.Html.WriteTo(written, HtmlEncoder.Default);

        Assert.Contains("Too large to format, so shown as written.", written.ToString(), StringComparison.Ordinal);
        Assert.Empty(drawing.Images);
        Assert.Empty(MarkdownText.ImageReferences(text, Every));
    }

    [Fact]
    public void Images_past_the_first_drawn_are_neither_counted_nor_looked_up()
    {
        var text = string.Concat(Enumerable.Range(0, MarkdownText.MaxImagesDrawn + 5).Select(i => $"![{i}](i{i}.png) "));

        Assert.Equal(MarkdownText.MaxImagesDrawn, MarkdownText.ImageReferences(text, Every).Count);
        Assert.DoesNotContain("i64.png", MarkdownText.ImageReferences(text, Every));
    }

    [Fact]
    public void Ordinary_tables_are_still_formatted_and_their_images_named()
    {
        // Ten tables of 20 columns over 60 rows, apart: about 14,000 cells counted generously, each table far within the bound.
        var text = string.Join("\n\n", Enumerable.Repeat(Table(20, 60, "|1|"), 10)) + "\n\n![a](a.png)";

        Assert.Contains("<td>1</td>", Html(text), StringComparison.Ordinal);
        Assert.Equal(["a.png"], MarkdownText.ImageReferences(text, Every));
    }
}
