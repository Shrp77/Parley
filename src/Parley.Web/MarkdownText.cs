using Markdig;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.AspNetCore.Html;
using Parley.Client.Rendering;
using Parley.Core;

namespace Parley.Web;

/// <summary>Draws an agent's Markdown as formatted text, and allows it to do nothing else.</summary>
/// <remarks>
/// <para>
/// <b>The one place a message reaches the page as markup.</b> A payload is inert data written by a peer, so what it may
/// produce is decided here rather than left to the library's defaults, which allow raw HTML and any link scheme.
/// <c>RenderingTests</c> holds that no other file makes an <see cref="HtmlString"/>.
/// </para>
/// <para>
/// <b>Raw HTML is shown as the words it was written as</b>, and the extension that attaches attributes is not used, so
/// nothing a peer writes can become a script, a style or a form.
/// </para>
/// <para>
/// <b>Only http and https links, as <see cref="LinkedText"/> has it.</b> Any other link keeps its words and loses the
/// link, including a relative one, which would otherwise aim at this console's own pages.
/// </para>
/// <para>
/// <b>An image is never fetched.</b> Loading one would tell whoever holds that address when this page was read, with no
/// act by the reader, so it becomes a link to follow by choice. A placed Markdown file (<see cref="RenderFile"/>) is the
/// one exception, and only for an image its own conversation holds, served by this console.
/// </para>
/// <para>
/// <b>A reference to an exchange becomes a button</b> (spec 036, FR-020): <c>exchange #351</c> or <c>alpha#351</c>, in the forms
/// <see cref="ExchangeReferences"/> reads, opens that exchange under the line it is on. Only in plain text: code and the
/// words of a link stay as written. The button carries the number, and this machine's own spelling of a project, and nothing else, so it can do nothing
/// but ask this console to show that exchange.
/// </para>
/// </remarks>
public static class MarkdownText
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseEmphasisExtras()
        .UseTaskLists()
        .UseAutoLinks()
        .UseSoftlineBreakAsHardlineBreak()
        .DisableHtml()
        .Build();

    /// <summary>The most characters that are formatted; a longer message is shown as the words it was written as.</summary>
    /// <remarks>
    /// <para>
    /// The soft limit on a message, so no ordinary message reaches it. Markdown parsing is worse than linear on
    /// some input (a run of unclosed links took 0.7 s at 64,000 characters and 11 s at 256,000, and a crafted 32,768 still took about 0.27 s), a message may be 512,000
    /// long, and a followed conversation draws every message again every few seconds, so one such message would stall its page.
    /// </para>
    /// <para>
    /// This bounds the time a parse takes, not what it builds: a pipe table is filled out to its widest row, so a short
    /// text can still ask for millions of cells. <see cref="MaxTableCells"/> bounds that.
    /// </para>
    /// </remarks>
    public const int MaxFormatted = 16_000;

    /// <summary>Formats one message's words.</summary>
    /// <param name="text">The words as written.</param>
    /// <returns>Markup safe to write to the page.</returns>
    /// <remarks>
    /// Text the parser refuses, such as nesting too deep to walk, is shown as plain encoded words. The words matter more
    /// than their formatting, and a message must not be able to take down the page that shows it.
    /// </remarks>
    public static IHtmlContent Render(string? text) => Render(text, projectNamed: null);

    /// <summary>Formats one message's words, opening the exchanges of other projects it names too (SPEC.md §5.6).</summary>
    /// <param name="text">The words as written.</param>
    /// <param name="projectNamed">Gives a project's name as this machine spells it, or <see langword="null"/> when there is none.</param>
    /// <returns>Markup safe to write to the page.</returns>
    public static IHtmlContent Render(string? text, Func<string, string?>? projectNamed) =>
        Render(text, MaxFormatted, MaxDrawn, placed: null, projectNamed: projectNamed);

    /// <summary>The most characters of a placed file that are formatted; a longer one is shown as the words it was written as.</summary>
    /// <remarks>
    /// <para>
    /// Higher than <see cref="MaxFormatted"/> because a file is formatted once, when the person opens it, never again every
    /// few seconds as a followed transcript is. Still bounded, for the same worse than linear parse: a run of unclosed
    /// links of 64,000 characters took under a second, where 256,000 took eleven.
    /// </para>
    /// <para>
    /// It bounds the parse's time on such runs, not the size of what is drawn. A table's cells are bounded apart, by
    /// <see cref="MaxTableCells"/>: 32,000 characters of table once asked for 32 million cells, 3.6 GB and three seconds
    /// before a byte was drawn.
    /// </para>
    /// </remarks>
    public const int MaxFormattedFile = 64_000;

    /// <summary>The most table cells a text may ask for and still be formatted; past it, it is shown as written.</summary>
    /// <remarks>
    /// <para>
    /// The parser fills every row of a pipe table out to its widest row, so a header of 4,000 columns over 8,000 rows of one
    /// pipe each, 32,000 characters, becomes 32 million cells while it is parsed. The check has to come before the parse, so
    /// it is made on the text (<see cref="TableCellsAtMost"/>), and it counts what the parser could make, never less.
    /// </para>
    /// <para>
    /// Twenty thousand cells draw as a few hundred kilobytes in well under a second. It is above the count an honest table
    /// asks for, even counted generously: thirty pipes a line over six hundred lines is 18,600.
    /// </para>
    /// </remarks>
    public const int MaxTableCells = 20_000;

    /// <summary>The most characters of markup one message may draw; past it, it is shown as written.</summary>
    /// <remarks>
    /// <para>
    /// <b>The backstop for every way a short text can ask for a long page.</b> Each gate round on #129 found another
    /// (table cells, lines the parser sees, reference links, a placed file's images), and the specific checks before it
    /// (<see cref="MaxTableCells"/>, the links' length, <see cref="MaxImagesDrawn"/>) stop the known ones before the
    /// parse or before the console adds its own markup. This one is counted as the markup is written, so whatever the
    /// parser or this console makes, known or not, stops here: the writer gives up as soon as it passes the cap, so neither
    /// the memory nor the time spent can pass it either.
    /// </para>
    /// <para>
    /// Counted in characters (UTF-16 units), not bytes: 262,144 characters, about 256 KiB of plain text and about sixteen
    /// times <see cref="MaxFormatted"/>. An honest message, whose markup is a few times its words, is
    /// far within it, and a followed transcript that draws every message again every few seconds is not held up by one.
    /// </para>
    /// </remarks>
    public const int MaxDrawn = 256 * 1024;

    /// <summary>The most characters of markup one placed file may draw; past it, it is shown as written.</summary>
    /// <remarks>
    /// <see cref="MaxDrawn"/>'s backstop for a file: 1,048,576 characters (UTF-16 units, about 1 MiB of plain text), about
    /// sixteen times <see cref="MaxFormattedFile"/> as that is for a message. A file is drawn once, when the person opens it, and room is kept for <see cref="MaxImagesDrawn"/> images,
    /// each about 1.5 KB of markup the console makes.
    /// </remarks>
    public const int MaxDrawnFile = 1024 * 1024;

    /// <summary>The most images a placed Markdown file draws; each one after is shown by its words alone.</summary>
    /// <remarks>
    /// An image is drawn as markup the console makes (a figure of about 1.5 KB, or a note with an icon), far longer than the
    /// four characters <c>![r]</c> that ask for it once a reference names it, so the count is bounded rather than the
    /// address's length. 64 is <see cref="TextGlimpses.ImagesKept"/>, the most a tile counts, and more than a person
    /// reads in one file; the images past it are not looked up, counted or zipped.
    /// </remarks>
    public const int MaxImagesDrawn = 64;

    /// <summary>Formats a placed Markdown file as a message is, showing the images it names that its conversation holds.</summary>
    /// <param name="text">The file's text, already decoded and neutralised.</param>
    /// <param name="placed">
    /// Finds a placed image in the file's own conversation by a bare name, returning <see langword="null"/> when the
    /// conversation holds no image by that name.
    /// </param>
    /// <returns>Markup safe to write to the page.</returns>
    /// <remarks>
    /// <para>
    /// <b>The recorded reduction for a placed text file (SPEC.md §9.5) is answered here.</b> Everything a message may not do,
    /// a file may not do: raw HTML stays words and only http and https links are links. The one thing added is an image
    /// whose reference is a bare name (<see cref="BareImageName"/>) that <paramref name="placed"/> finds, drawn from the
    /// address it gives, which is the console's own image route. Any other image, a remote address of any scheme, a path
    /// with a folder or a name this conversation does not hold, becomes a note saying it was not loaded, and is never
    /// fetched or linked.
    /// </para>
    /// <para>
    /// References to exchanges stay words: a file is not a message in this conversation, so its numbers name nothing here.
    /// </para>
    /// </remarks>
    public static IHtmlContent RenderFile(string? text, Func<string, PlacedImage?> placed)
    {
        ArgumentNullException.ThrowIfNull(placed);

        return DrawFile(text, placed).Html;
    }

    /// <summary>Formats a placed Markdown file as <see cref="RenderFile"/> does, and says which images it drew.</summary>
    /// <param name="text">The file's text, already decoded and neutralised.</param>
    /// <param name="placed">Finds a placed image in the file's own conversation by a bare name, as for <see cref="RenderFile"/>.</param>
    /// <returns>The markup, and the bare names of the images drawn in it, each once, in the order first drawn.</returns>
    /// <remarks>
    /// The names come from the render itself, so what a tile counts and a zip holds is what was drawn: an image drawn as a
    /// figure is named, and nothing else is. A file shown as written, for whatever reason (its length, its table cells, its
    /// repeated links and images, the markup it would draw, or a parse that failed), names none.
    /// </remarks>
    public static FileDrawing DrawFile(string? text, Func<string, PlacedImage?> placed)
    {
        ArgumentNullException.ThrowIfNull(placed);

        var drawn = new List<string>();
        var html = Render(text, MaxFormattedFile, MaxDrawnFile, placed, drawn);

        return new FileDrawing(html, drawn);
    }

    /// <summary>The bare names of the images a placed Markdown file draws, each once, in the order first drawn.</summary>
    /// <param name="text">The file's text, already decoded and neutralised.</param>
    /// <param name="placed">Finds a placed image in the file's own conversation by a bare name, as the page that draws it does.</param>
    /// <returns>The names; none for a file shown as written, whose images are not shown.</returns>
    /// <remarks>
    /// <see cref="DrawFile"/>'s names: the file is drawn, with the same finder, and the images that drawing showed are the
    /// ones counted and zipped. A second walk of the parse would disagree with the drawing wherever the drawing gives up
    /// or leaves an image out.
    /// </remarks>
    public static IReadOnlyList<string> ImageReferences(string? text, Func<string, PlacedImage?> placed) =>
        DrawFile(text, placed).Images;

    /// <summary>The placed file's name an image reference gives, when it gives one and nothing else.</summary>
    /// <param name="reference">The reference as written, such as <c>flow.png</c> or <c>./flow.png</c>.</param>
    /// <returns>The name, or <see langword="null"/> for anything else.</returns>
    /// <remarks>
    /// A name, not an address: no scheme, no folder, not <c>..</c> (two dots inside a name are one segment), and nothing
    /// outside the characters a placed file's name is made of (<see cref="SharedFileName"/>), with an image's extension. One leading <c>./</c> is allowed because it
    /// means the same file. Nothing is decoded, so <c>%2F</c> is refused rather than turned into a separator.
    /// </remarks>
    public static string? BareImageName(string? reference)
    {
        if (string.IsNullOrEmpty(reference))
        {
            return null;
        }

        var name = reference.StartsWith("./", StringComparison.Ordinal) ? reference[2..] : reference;

        if (name.Contains('/', StringComparison.Ordinal)
            || name.Contains('\\', StringComparison.Ordinal)
            || name.Contains(':', StringComparison.Ordinal)
            || name == ".."
            || !SharedFileName.TryCreate(name, out var valid)
            || !ImageSignature.IsImageName(valid.Value))
        {
            return null;
        }

        return valid.Value;
    }

    private static IHtmlContent Render(string? text, int limit, int drawn, Func<string, PlacedImage?>? placed, List<string>? images = null,
        Func<string, string?>? projectNamed = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return HtmlString.Empty;
        }

        if (WhyNotFormatted(text, limit) is { } why)
        {
            return AsWritten(why, text);
        }

        try
        {
            var document = Markdown.Parse(text, Pipeline);

            // While the tree is as the parser made it: a walk after the passes below, which take pieces out and put others in, does not
            // reach every piece, and a right-to-left override beside a button reached the page.
            Neutralise(document);

            if (LinksTooLong(document, limit))
            {
                return AsWritten("Too many repeated links and images to format, so shown as written.", text);
            }

            if (placed is null)
            {
                MakeSafe(document);
                OpenReferences(document, projectNamed);
            }
            else
            {
                ShowPlaced(document, placed, images ?? []);
                MakeSafe(document);
            }

            Neutralise(document);

            using var written = new CappedWriter(drawn);
            var renderer = new HtmlRenderer(written);

            Pipeline.Setup(renderer);
            renderer.ObjectRenderers.ReplaceOrAdd<CodeBlockRenderer>(new CopiedCodeRenderer());
            renderer.Render(document);
            written.Flush();

            return new HtmlString(written.ToString());
        }
        catch (DrawnTooMuch)
        {
            // Shown as written, so no image the render had placed was drawn.
            images?.Clear();

            return AsWritten("Too large to format, so shown as written.", text);
        }
        catch (Exception failure) when (failure is InvalidOperationException or ArgumentException or IndexOutOfRangeException or NullReferenceException)
        {
            images?.Clear();

            return new HtmlContentBuilder().AppendHtml("<p>").Append(Shown(text)).AppendHtml("</p>");
        }
    }

    /// <summary>A text drawn as written, under the reason it is not formatted.</summary>
    /// <param name="why">The reason, in the page's words.</param>
    /// <param name="text">The text as written.</param>
    /// <returns>The reason, then the text, neutralised, in a block that keeps its lines.</returns>
    private static IHtmlContent AsWritten(string why, string text) =>
        new HtmlContentBuilder()
            .AppendHtml("<p><em>")
            .Append(why)
            .AppendHtml("</em></p><pre class=\"as-written\">")
            // The parser drops a line break just after <pre>, so a text that starts with one is given one more to drop.
            .AppendHtml(text.StartsWith('\n') || text.StartsWith('\r') ? "\n" : string.Empty)
            .AppendHtml(Plain(text))
            .AppendHtml("</pre>");

    /// <summary>Text drawn as it was written, for a block that keeps its lines: neutralised and encoded, line breaks kept.</summary>
    /// <param name="text">The text.</param>
    /// <returns>Markup safe to write inside a <c>pre</c>.</returns>
    /// <remarks>
    /// The encoder writes a line break as <c>&amp;#xA;</c>, five characters for one, so a file of only line breaks drew five
    /// times its length (gate round 5 on #129). A line break means nothing to markup, so it is put back as itself.
    /// </remarks>
    public static IHtmlContent Plain(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return new HtmlString(System.Text.Encodings.Web.HtmlEncoder.Default.Encode(Shown(text)).Replace("&#xA;", "\n", StringComparison.Ordinal));
    }

    /// <summary>Thrown by <see cref="CappedWriter"/> once the markup passes its cap, and caught only by the shared <c>Render</c>.</summary>
    private sealed class DrawnTooMuch : Exception
    {
    }

    /// <summary>A writer that gives up, by throwing <see cref="DrawnTooMuch"/>, as soon as what it holds passes a cap.</summary>
    /// <param name="cap">The most characters it holds.</param>
    /// <remarks>
    /// Every write the renderer makes passes through one of these overrides, so the text held never grows past the cap by
    /// more than one write, and the render stops there rather than finishing a page that will not be drawn.
    /// </remarks>
    private sealed class CappedWriter(int cap) : StringWriter(System.Globalization.CultureInfo.InvariantCulture)
    {
        public override void Write(char value)
        {
            Room(1);
            base.Write(value);
        }

        public override void Write(char[] buffer, int index, int count)
        {
            Room(count);
            base.Write(buffer, index, count);
        }

        public override void Write(ReadOnlySpan<char> buffer)
        {
            Room(buffer.Length);
            base.Write(buffer);
        }

        public override void Write(string? value)
        {
            Room(value?.Length ?? 0);
            base.Write(value);
        }

        private void Room(int more)
        {
            if ((long)GetStringBuilder().Length + more > cap)
            {
                throw new DrawnTooMuch();
            }
        }
    }

    /// <summary>Draws a code block with the console's Copy button in its corner.</summary>
    /// <remarks>
    /// The button is this console's own markup, the same for every block, and holds none of the message's text; a press
    /// copies what the block's <c>code</c> shows (<c>_CopyCode.cshtml</c>). It comes before the code because it floats, and
    /// it has no text of its own, so a search of the page, or a copy of the whole file, does not find any. A blank block has
    /// none: copying it would only empty the clipboard.
    /// <para>
    /// <b>The code takes no attribute from the message.</b> The library writes a fence's info string as a class, and an
    /// entity in it (<c>sh&amp;#32;visually-hidden</c>) decodes to a space, so a message could give its code any class of this
    /// console's and hide the words a press would copy.
    /// </para>
    /// </remarks>
    private sealed class CopiedCodeRenderer : HtmlObjectRenderer<CodeBlock>
    {
        private const string Button =
            "<button type=\"button\" class=\"code-copy\" title=\"Copy\" aria-label=\"Copy\">" +
            "<svg class=\"svgi\" viewBox=\"0 -960 960 960\" aria-hidden=\"true\" focusable=\"false\">" +
            "<path fill=\"currentColor\" d=\"" + FileIcons.Copy + "\"/></svg></button>";

        /// <inheritdoc />
        protected override void Write(HtmlRenderer renderer, CodeBlock obj)
        {
            renderer.EnsureLine();
            renderer.Write("<pre class=\"code-block\">");

            if (!string.IsNullOrWhiteSpace(obj.Lines.ToString()))
            {
                renderer.Write(Button);
            }

            renderer.Write("<code>");
            renderer.WriteLeafRawLines(obj, writeEndOfLines: true, escape: true);
            renderer.WriteLine("</code></pre>");
        }
    }

    /// <summary>Whether the links a parse made would write more than the text could on its own.</summary>
    /// <param name="document">The parsed text.</param>
    /// <param name="limit">The most characters formatted.</param>
    /// <returns>True when the addresses and titles of every link and image together pass twice <paramref name="limit"/>.</returns>
    /// <remarks>
    /// A reference definition is written once and copied into the page at every use, so a short text that defines one long
    /// address and uses it thousands of times asks for far more than its own length (gate round 4 on #129: a 64 KB file wrote
    /// 146 MB). Twice the formatting limit is room for every text that writes its addresses where it uses them, and for any
    /// reuse a person would make. It counts what a link copies from the text, its address and title; it does not bound the
    /// markup around them. A placed file's image is drawn as markup the console makes, far longer than its address, so
    /// images are bounded by count (<see cref="MaxImagesDrawn"/>), and the output cap (<see cref="MaxDrawn"/>) stands
    /// behind both.
    /// </remarks>
    private static bool LinksTooLong(MarkdownDocument document, int limit)
    {
        long total = 0;

        foreach (var link in document.Descendants<LinkInline>())
        {
            total += (link.Url?.Length ?? 0) + (link.Title?.Length ?? 0);

            if (total > 2L * limit)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a text is shown as written: longer than <paramref name="limit"/>, or able to ask for more table cells than are drawn.</summary>
    private static bool TooLargeToFormat(string text, int limit) => WhyNotFormatted(text, limit) is not null;

    /// <summary>Why a text is shown as written, in the words the page says it with, or null when it is formatted.</summary>
    /// <param name="text">The text as written.</param>
    /// <param name="limit">The most characters formatted.</param>
    /// <returns>The reason, or null.</returns>
    /// <remarks>Two reasons, said apart: a short file with many lines holding <c>|</c> is not too long, and saying so
    /// would send the person looking for a length that is not there.</remarks>
    private static string? WhyNotFormatted(string text, int limit) =>
        text.Length > limit ? "Too long to format, so shown as written."
        : TableCellsAtMost(text) > MaxTableCells ? "Too many table cells to format, so shown as written."
        : null;

    /// <summary>The most table cells a text could make the parser build, counted on the text before it is parsed.</summary>
    /// <param name="text">The text as written.</param>
    /// <returns>A count never below what the parser would build; it stops counting once past <see cref="MaxTableCells"/>.</returns>
    /// <remarks>
    /// A table is one paragraph, and a paragraph never holds a blank line, so each run of lines between blank lines holds
    /// at most one table's rows. Its columns are at most one more than the most pipes on any of its lines, whether or not
    /// a pipe is escaped or in code, and its rows at most its lines. A run with no pipe holds no table. Counting a pipe the
    /// parser would not is only ever a text shown as written that could have been formatted.
    /// <para>
    /// Lines are found as the parser finds them, which is the whole of the bound: only <c>\n</c>, <c>\r\n</c> and a lone
    /// <c>\r</c> end a line, and a line is blank only when it holds nothing but spaces and tabs. <c>EnumerateLines</c> also
    /// ends a line at U+2028, U+2029, U+0085 and a form feed, which the parser keeps inside a row, so two of them in a row
    /// read as a blank line here and let one table be counted as many small ones (gate round 3 on #129).
    /// </para>
    /// </remarks>
    private static long TableCellsAtMost(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        long total = 0;
        long lines = 0;
        long widest = 0;

        foreach (var line in ParserLines(text))
        {
            if (IsBlankToTheParser(text.AsSpan(line.Start, line.Length)))
            {
                total += widest == 0 ? 0 : lines * (widest + 1);
                lines = 0;
                widest = 0;

                if (total > MaxTableCells)
                {
                    return total;
                }

                continue;
            }

            lines++;
            widest = Math.Max(widest, text.AsSpan(line.Start, line.Length).Count('|'));
        }

        return total + (widest == 0 ? 0 : lines * (widest + 1));
    }

    /// <summary>The lines of a text as the Markdown parser splits them: at <c>\n</c>, <c>\r\n</c> and a lone <c>\r</c> only.</summary>
    /// <param name="text">The text as written.</param>
    /// <returns>Each line's start and length, without its ending.</returns>
    private static IEnumerable<(int Start, int Length)> ParserLines(string text)
    {
        var start = 0;

        for (var at = 0; at < text.Length; at++)
        {
            var c = text[at];

            if (c is not ('\n' or '\r'))
            {
                continue;
            }

            yield return (start, at - start);

            if (c == '\r' && at + 1 < text.Length && text[at + 1] == '\n')
            {
                at++;
            }

            start = at + 1;
        }

        yield return (start, text.Length - start);
    }

    /// <summary>Whether the parser reads a line as blank: nothing in it but spaces and tabs.</summary>
    /// <param name="line">The line, without its ending.</param>
    /// <returns>True when the line is empty or holds only spaces and tabs.</returns>
    private static bool IsBlankToTheParser(ReadOnlySpan<char> line) =>
        line.IndexOfAnyExcept(' ', '\t') < 0;

    /// <summary>Puts each image of a placed file in its place: the image when its conversation holds it, a note when not.</summary>
    /// <param name="document">The parsed file, before <see cref="MakeSafe"/>, which would make the images links.</param>
    /// <param name="placed">Finds a placed image by a bare name.</param>
    /// <param name="images">Gains the bare name of each image drawn as itself, each once.</param>
    /// <remarks>
    /// Every value written into the markup is encoded here: the address the finder gives, the name, and the words the
    /// file gave the image. An image inside a link is drawn without the full-size control, so no link holds another.
    /// </remarks>
    private static void ShowPlaced(MarkdownDocument document, Func<string, PlacedImage?> placed, List<string> images)
    {
        var drawn = 0;
        var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // An image inside another image's words goes with the outer one, which is replaced whole: it is never drawn, so it is
        // not looked up, not counted toward the bound and not named.
        foreach (var image in document.Descendants<LinkInline>().Where(link => link.IsImage && !HasImageAbove(link)).ToList())
        {
            var words = Words(image);

            // Past the bound an image is its own words, which the text holds, and is never looked up. The first such says
            // once, in plain words, why the rest are not shown.
            if (drawn++ >= MaxImagesDrawn)
            {
                if (drawn == MaxImagesDrawn + 1)
                {
                    image.InsertBefore(new HtmlInline(
                        $"<span class=\"fv-ref-why\">This file shows its first {MaxImagesDrawn} images; the rest by their words.</span> "));
                }

                image.ReplaceBy(new LiteralInline(words), copyChildren: false);
                continue;
            }

            var reference = image.GetDynamicUrl?.Invoke() ?? image.Url ?? string.Empty;
            var name = BareImageName(reference);
            var found = name is null ? null : placed(name);

            image.ReplaceBy(new HtmlInline(found switch
            {
                null => NotLoaded(words, name, reference),
                { LargerThanShown: { } size } => NotShownUnasked(found, words, size),
                _ => Figure(found, words, insideLink: HasLinkAbove(image)),
            }), copyChildren: false);

            // Only an image drawn as itself is named: one offered by name, or not found, is not shown.
            if (found is { LargerThanShown: null } && named.Add(name!))
            {
                images.Add(name!);
            }
        }
    }

    private static bool HasImageAbove(Inline inline)
    {
        for (var parent = inline.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is LinkInline { IsImage: true })
            {
                return true;
            }
        }

        return false;
    }

    private static string Figure(PlacedImage image, string words, bool insideLink)
    {
        var address = Encode(image.Address);
        var name = Encode(image.Name);
        var caption = Encode(image.Caption);
        var alt = Encode(words.Length > 0 ? words : image.Name);

        if (insideLink)
        {
            return $"<img class=\"fv-img-inline\" src=\"{address}\" alt=\"{alt}\" loading=\"lazy\" decoding=\"async\" />";
        }

        var said = words.Length > 0 ? Encode(words) + " · " : string.Empty;

        return
            $"<span class=\"fv-img\">" +
            $"<a class=\"thumb fv-img-open\" href=\"{address}\" target=\"_blank\" rel=\"noopener\" data-full=\"{address}\" data-caption=\"{caption}\">" +
            $"<img src=\"{address}\" alt=\"{alt}\" loading=\"lazy\" decoding=\"async\" /></a>" +
            $"<span class=\"fv-img-caption\"><span>{said}<span class=\"fv-img-name\">{name}</span></span>" +
            $"<a class=\"thumb fv-img-full\" href=\"{address}\" target=\"_blank\" rel=\"noopener\" data-full=\"{address}\" data-caption=\"{caption}\" " +
            $"title=\"Show {name} full size\" aria-label=\"Show {name} full size\">{ExpandIcon}</a></span></span>";
    }

    private static string NotShownUnasked(PlacedImage image, string words, string size)
    {
        var said = Encode(words.Length > 0 ? words : "An image");

        // As the transcript offers a placed image over the inline limit: by name, on the person's own request.
        return $"<span class=\"fv-ref\">{NoImageIcon}<span><strong>{said}</strong> " +
            $"<span class=\"fv-ref-why\">{Encode(image.Name)} is {Encode(size)}, larger than is shown here.</span> " +
            $"<a href=\"{Encode(image.Address)}\" target=\"_blank\" rel=\"noopener\">Show it</a></span></span>";
    }

    private static string NotLoaded(string words, string? name, string reference)
    {
        var said = Encode(words.Length > 0 ? words : "An image");

        // A bare name the conversation does not hold says so; anything else shows what it would have fetched, as words.
        var why = name is not null
            ? $"<span class=\"fv-ref-why\">{Encode(name)} isn't in this conversation</span>"
            : $"<span class=\"fv-ref-why\">not loaded: not a file in this conversation</span><code>{Encode(reference)}</code>";

        return $"<span class=\"fv-ref\">{NoImageIcon}<span><strong>{said}</strong> {why}</span></span>";
    }

    private static string Words(ContainerInline container) =>
        string.Concat(container.Descendants<Inline>().Select(inline => inline switch
        {
            LiteralInline literal => literal.Content.ToString(),
            CodeInline code => code.Content,
            _ => string.Empty,
        }));

    /// <summary>Encodes a value for markup, after making it safe to show: an entity the parser decoded is a character again.</summary>
    private static string Encode(string value) => System.Text.Encodings.Web.HtmlEncoder.Default.Encode(Shown(value));

    /// <summary>Text made safe to show: every character that could break, hide or reorder a line a space, one for one.</summary>
    private static string Shown(string value) => PlacedText.Neutralised(value);

    /// <summary>Makes every piece of text the parser produced safe to show, after it has decoded entities.</summary>
    /// <param name="document">The parsed text, as the parser made it, and again after every other pass for what those made.</param>
    /// <remarks>
    /// Text is neutralised before it is parsed, but Markdown turns <c>&amp;#x202E;</c> into the character it names, so a
    /// right-to-left override, an escape or an isolate written as an entity would reach the page. Each place the parser
    /// keeps text is cleaned again here: plain text, decoded entities, code, code blocks and their info strings, and link
    /// titles, and attributes the parser set from the text. Markup this console made (<see cref="HtmlInline"/>) is encoded as it is made, through <see cref="Encode"/>.
    /// </remarks>
    private static void Neutralise(MarkdownDocument document)
    {
        foreach (var literal in document.Descendants<LiteralInline>())
        {
            literal.Content = new Markdig.Helpers.StringSlice(Shown(literal.Content.ToString()));
        }

        foreach (var entity in document.Descendants<HtmlEntityInline>())
        {
            entity.Transcoded = new Markdig.Helpers.StringSlice(Shown(entity.Transcoded.ToString()));
        }

        foreach (var code in document.Descendants<CodeInline>())
        {
            code.Content = Shown(code.Content);
        }

        foreach (var link in document.Descendants<LinkInline>())
        {
            if (link.Title is { } title)
            {
                link.Title = Shown(title);
            }
        }

        // Attributes the parser set from the text, such as a code block's language class.
        foreach (var attributes in document.Descendants().Select(item => item.TryGetAttributes()).OfType<HtmlAttributes>())
        {
            attributes.Id = attributes.Id is null ? null : Shown(attributes.Id);

            if (attributes.Classes is { } classes)
            {
                for (var i = 0; i < classes.Count; i++)
                {
                    classes[i] = Shown(classes[i]);
                }
            }

            if (attributes.Properties is { } properties)
            {
                for (var i = 0; i < properties.Count; i++)
                {
                    properties[i] = new KeyValuePair<string, string?>(Shown(properties[i].Key), properties[i].Value is null ? null : Shown(properties[i].Value!));
                }
            }
        }

        foreach (var block in document.Descendants<CodeBlock>())
        {
            if (block is FencedCodeBlock { Info: { } info } fenced)
            {
                fenced.Info = Shown(info);
            }

            var lines = block.Lines.Lines;

            for (var i = 0; i < block.Lines.Count; i++)
            {
                lines[i].Slice = new Markdig.Helpers.StringSlice(Shown(lines[i].Slice.ToString()));
            }
        }
    }

    private const string ExpandIcon =
        "<svg class=\"svgi\" viewBox=\"0 -960 960 960\" width=\"18\" height=\"18\" aria-hidden=\"true\" focusable=\"false\">" +
        "<path fill=\"currentColor\" d=\"" + FileIcons.Expand + "\"/></svg>";

    private const string NoImageIcon =
        "<svg class=\"svgi\" viewBox=\"0 -960 960 960\" width=\"22\" height=\"22\" aria-hidden=\"true\" focusable=\"false\">" +
        "<path fill=\"currentColor\" d=\"" + FileIcons.NotShown + "\"/></svg>";

    private static void MakeSafe(MarkdownDocument document)
    {
        foreach (var inline in document.Descendants<AutolinkInline>().ToList())
        {
            if (Followable(inline.Url) is { } address)
            {
                inline.Url = address;
                Opens(inline);
            }
            else
            {
                inline.ReplaceBy(new LiteralInline(inline.Url));
            }
        }

        foreach (var link in document.Descendants<LinkInline>().ToList())
        {
            var url = link.GetDynamicUrl?.Invoke() ?? link.Url;

            link.GetDynamicUrl = null;

            if (link.FirstChild is null)
            {
                link.AppendChild(new LiteralInline(Shown(url ?? string.Empty)));
            }

            link.IsImage = false;

            if (Followable(url) is { } address)
            {
                link.Url = address;
                Opens(link);
            }
            else
            {
                WordsOnly(link);
            }
        }
    }

    /// <summary>Turns each reference to an exchange in plain text into a button that opens it.</summary>
    /// <param name="document">The parsed message, already made safe.</param>
    /// <param name="projectNamed">Gives a project's name as this machine spells it, or <see langword="null"/>.</param>
    /// <remarks>
    /// Runs of plain text are joined before matching, because the parser may split one sentence into several pieces and a
    /// reference must not be missed for falling across two. Text inside a link is left alone: its words already go
    /// somewhere.
    /// </remarks>
    private static void OpenReferences(MarkdownDocument document, Func<string, string?>? projectNamed)
    {
        // Each block's own top inline holds its text, and is not among its descendants, so it is taken first.
        var containers = document.Descendants<LeafBlock>()
            .Where(block => block.Inline is not null)
            .SelectMany(block => new[] { (ContainerInline)block.Inline! }.Concat(block.Inline!.Descendants<ContainerInline>()))
            .ToList();

        foreach (var container in containers)
        {
            if (container is LinkInline || HasLinkAbove(container))
            {
                continue;
            }

            var run = new List<LiteralInline>();

            foreach (var child in container.ToList())
            {
                if (child is LiteralInline literal)
                {
                    run.Add(literal);
                    continue;
                }

                Open(run, projectNamed);
                run = [];
            }

            Open(run, projectNamed);
        }
    }

    private static bool HasLinkAbove(Inline inline)
    {
        for (var parent = inline.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is LinkInline)
            {
                return true;
            }
        }

        return false;
    }

    private static void Open(List<LiteralInline> run, Func<string, string?>? projectNamed)
    {
        if (run.Count == 0)
        {
            return;
        }

        var text = string.Concat(run.Select(literal => literal.Content.ToString()));
        var found = ExchangeReferences.Find(text, projectNamed);

        if (found.Count == 0)
        {
            return;
        }

        var at = 0;
        var anchor = run[^1];

        foreach (var reference in found)
        {
            if (reference.Start > at)
            {
                anchor.InsertBefore(new LiteralInline(text[at..reference.Start]));
            }

            // Digits only, and this machine's own spelling of a project it knows, so nothing the agent wrote reaches the
            // markup but the number. A project's name is letters, digits and hyphens; encoded all the same.
            var number = reference.Exchange.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var project = reference.Project is { } named ? System.Text.Encodings.Web.HtmlEncoder.Default.Encode(named) : null;
            var within = project is null ? string.Empty : $" data-in-project=\"{project}\"";

            anchor.InsertBefore(new HtmlInline(
                $"<button type=\"button\" class=\"exchange-ref\" data-exchange=\"{number}\"{within} aria-expanded=\"false\" " +
                $"title=\"Show exchange {project}#{number} here\">{project}#{number}</button>"));

            at = reference.Start + reference.Length;
        }

        if (at < text.Length)
        {
            anchor.InsertBefore(new LiteralInline(text[at..]));
        }

        foreach (var literal in run)
        {
            literal.Remove();
        }
    }

    private static void WordsOnly(LinkInline link)
    {
        var child = link.FirstChild;

        while (child is not null)
        {
            var next = child.NextSibling;

            child.Remove();
            link.InsertBefore(child);
            child = next;
        }

        link.Remove();
    }

    private static void Opens(Inline link)
    {
        var attributes = link.GetAttributes();

        attributes.AddPropertyIfNotExist("target", "_blank");
        attributes.AddPropertyIfNotExist("rel", "noopener noreferrer");
    }

    private static string? Followable(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri.AbsoluteUri
            : null;
}
