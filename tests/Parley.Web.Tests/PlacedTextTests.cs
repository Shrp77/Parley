using System.Text;
using System.Text.Encodings.Web;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>
/// How a placed text file's words are made safe to show, which image references name a placed file, and what a tile
/// previews; and that a character the Markdown parser decodes from an entity is made safe again, in a message and a file.
/// </summary>
[Unit]
public sealed class PlacedTextTests
{
    // Each could break, hide or reorder a line: right-to-left override, escape, the four isolates, a tag character from
    // outside the Basic Multilingual Plane, and a line separator.
    private static readonly string[] Unprintable =
        ["‮", "\u001B", "⁦", "⁧", "⁨", "⁩", char.ConvertFromUtf32(0xE0001), ((char)0x2028).ToString()];

    private static string Html(Microsoft.AspNetCore.Html.IHtmlContent content)
    {
        using var written = new StringWriter();

        content.WriteTo(written, HtmlEncoder.Default);

        return written.ToString();
    }

    private static void HoldsNone(string html)
    {
        foreach (var character in Unprintable)
        {
            Assert.DoesNotContain(character, html, StringComparison.Ordinal);

            var entity = $"&#x{char.ConvertToUtf32(character, 0):X};";

            Assert.DoesNotContain(entity, html, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Shown_text_keeps_its_lines_and_tabs_and_makes_every_other_unprintable_character_one_space()
    {
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("a\r\nb\rc\td‮e" + char.ConvertFromUtf32(0xE0041) + "f\u0007")).ToArray();

        var shown = PlacedText.Shown(bytes);

        // The byte-order mark is read, not shown; a lone CR is a line break; the tag character (two UTF-16 units) is one space.
        Assert.Equal("a\nb\nc\td e f ", shown);
    }

    [Theory]
    [InlineData("a‮b", "a b")]
    [InlineData("⁦x⁩", " x ")]
    [InlineData("a\u001B[31mb", "a [31mb")]
    [InlineData("plain words", "plain words")]
    [InlineData("é ü 漢字", "é ü 漢字")]
    public void Neutralised_is_one_for_one(string text, string expected) =>
        Assert.Equal(expected, PlacedText.Neutralised(text));

    [Fact]
    public void A_character_outside_the_basic_plane_that_could_hide_text_is_one_space()
    {
        var tag = char.ConvertFromUtf32(0xE0001);

        Assert.Equal("a b", PlacedText.Neutralised("a" + tag + "b"));

        // And a printable one is kept.
        var emoji = char.ConvertFromUtf32(0x1F600);

        Assert.Equal("a" + emoji, PlacedText.Neutralised("a" + emoji));
    }

    [Theory]
    [InlineData("flow.png", "flow.png")]
    [InlineData("./flow.png", "flow.png")]
    [InlineData("Flow.PNG", "Flow.PNG")]
    [InlineData("img%2Fflow.png", null)]
    [InlineData("..%2Fflow.png", null)]
    [InlineData("a..b.png", "a..b.png")]
    [InlineData("..", null)]
    [InlineData("../flow.png", null)]
    [InlineData(".\\flow.png", null)]
    [InlineData("img\\flow.png", null)]
    [InlineData("img/flow.png", null)]
    [InlineData("././flow.png", null)]
    [InlineData("https://example.com/flow.png", null)]
    [InlineData("//example.com/flow.png", null)]
    [InlineData("file:flow.png", null)]
    [InlineData("data:image/png;base64,AAAA", null)]
    [InlineData("notes.md", null)]
    [InlineData("flow.svg", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Only_a_bare_placed_image_name_is_a_name(string? reference, string? expected) =>
        Assert.Equal(expected, MarkdownText.BareImageName(reference));

    [Fact]
    public void A_markdown_preview_is_its_first_words_without_marks_and_cut_to_one_line()
    {
        Assert.Equal("Title · Words and a link here", PlacedText.Preview("# Title\n\n![An image](a.png)\n\nWords and [a link](https://x) here\n", markdown: true));
        Assert.Equal("using System; namespace X;", PlacedText.Preview("using System;\n\nnamespace X;\n", markdown: false));
        Assert.Equal(string.Empty, PlacedText.Preview("\n\n---\n", markdown: true));

        var long_ = PlacedText.Preview(new string('a', 5000), markdown: false);

        Assert.Equal(PlacedText.PreviewCharacters + 1, long_.Length);
        Assert.EndsWith("…", long_, StringComparison.Ordinal);
    }

    [Fact]
    public void A_message_whose_entities_decode_to_unprintable_characters_shows_none_of_them()
    {
        var entities = string.Concat(Unprintable.Select(c => $"&#x{char.ConvertToUtf32(c, 0):X};"));
        var raw = string.Concat(Unprintable);

        var html = Html(MarkdownText.Render(
            $"words {entities} end\n\n" +
            $"[a link](https://example.com/ \"title {entities}\")\n\n" +
            $"`code {raw}`\n\n" +
            $"```lang{entities}\nblock {raw}\n```\n"));

        HoldsNone(html);
        Assert.Contains("words", html, StringComparison.Ordinal);
        Assert.Contains("<code>code", html, StringComparison.Ordinal);
    }

    [Fact]
    public void A_files_entities_shown_in_its_image_notes_and_words_are_made_safe_too()
    {
        var entities = string.Concat(Unprintable.Select(c => $"&#x{char.ConvertToUtf32(c, 0):X};"));

        var html = Html(MarkdownText.RenderFile(
            $"# A {entities}\n\n![alt {entities}](a&#x202E;gnp.exe)\n\n![x](https://e.com/{entities}.png)\n\n![shown {entities}](flow.png)\n",
            name => name == "flow.png" ? new PlacedImage("flow.png", "/img?x=1", $"cap {entities}") : null));

        HoldsNone(html);
        Assert.Contains("not loaded: not a file in this conversation", html, StringComparison.Ordinal);
        Assert.Contains("src=\"/img?x=1\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void An_image_larger_than_is_shown_is_offered_by_its_address_and_not_drawn()
    {
        var html = Html(MarkdownText.RenderFile(
            "![The huge one](huge.png)",
            name => new PlacedImage(name, "/Conversations/Media?large=true", "cap", "25 MiB")));

        Assert.Contains("huge.png is 25 MiB, larger than is shown here.", html, StringComparison.Ordinal);
        Assert.Contains("<a href=\"/Conversations/Media?large=true\" target=\"_blank\" rel=\"noopener\">Show it</a>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<img", html, StringComparison.Ordinal);
    }
}
