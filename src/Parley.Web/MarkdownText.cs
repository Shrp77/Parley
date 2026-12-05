using Markdig;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.AspNetCore.Html;
using Parley.Client.Rendering;
using Parley.Core;

namespace Parley.Web;

/// <summary>A placed image a file's Markdown names, as the console serves it.</summary>
/// <param name="Name">The file's name.</param>
/// <param name="Address">The console's own address for its bytes, which checks them before serving.</param>
/// <param name="Caption">What the full view says of it: who placed it, its size and when.</param>
public sealed record PlacedImage(string Name, string Address, string Caption);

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
/// <b>A reference to an exchange becomes a button</b> (spec 036, FR-020): <c>exchange #351</c>, in the one form
/// <see cref="ExchangeReferences"/> reads, opens that exchange under the line it is on. Only in plain text: code and the
/// words of a link stay as written. The button carries the number and nothing else the agent wrote, so it can do nothing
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
    /// The soft limit on a message, so no ordinary message reaches it. Markdown parsing is worse than linear on
    /// some input (a run of unclosed links took 0.7 s at 64,000 characters and 11 s at 256,000, and a crafted 32,768 still took about 0.27 s), a message may be 512,000
    /// long, and a followed conversation draws every message again every few seconds, so one such message would stall its page.
    /// </remarks>
    public const int MaxFormatted = 16_000;

    /// <summary>Formats one message's words.</summary>
    /// <param name="text">The words as written.</param>
    /// <returns>Markup safe to write to the page.</returns>
    /// <remarks>
    /// Text the parser refuses, such as nesting too deep to walk, is shown as plain encoded words. The words matter more
    /// than their formatting, and a message must not be able to take down the page that shows it.
    /// </remarks>
    public static IHtmlContent Render(string? text) => Render(text, MaxFormatted, placed: null);

    /// <summary>The view data key under which a placed Markdown file's page hands <c>_MessageBody</c> its image finder.</summary>
    public const string FileImages = "Parley.PlacedImages";

    /// <summary>The most characters of a placed file that are formatted; a longer one is shown as the words it was written as.</summary>
    /// <remarks>
    /// Higher than <see cref="MaxFormatted"/> because a file is formatted once, when the person opens it, never again every
    /// few seconds as a followed transcript is. Still bounded, for the same worse than linear parse: a crafted 64,000 took
    /// under a second, where 256,000 took eleven.
    /// </remarks>
    public const int MaxFormattedFile = 64_000;

    /// <summary>Formats a placed Markdown file as a message is, showing the images it names that its conversation holds.</summary>
    /// <param name="text">The file's text, already decoded and neutralised.</param>
    /// <param name="placed">
    /// Finds a placed image in the file's own conversation by a bare name; <see langword="null"/> when there is none.
    /// </param>
    /// <returns>Markup safe to write to the page.</returns>
    /// <remarks>
    /// <para>
    /// <b>The third recorded reduction in the control (SPEC.md §9.5) is answered here.</b> Everything a message may not do,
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

        return Render(text, MaxFormattedFile, placed);
    }

    /// <summary>The bare names of the images a placed Markdown file refers to, each once, in the order first named.</summary>
    /// <param name="text">The file's text, already decoded and neutralised.</param>
    /// <returns>The names; none for a file too long to format, whose images are not shown.</returns>
    /// <remarks>Read by the same parse <see cref="RenderFile"/> draws, so what is counted and zipped is what is shown.</remarks>
    public static IReadOnlyList<string> ImageReferences(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > MaxFormattedFile)
        {
            return [];
        }

        try
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var link in Markdown.Parse(text, Pipeline).Descendants<LinkInline>())
            {
                if (link.IsImage && BareImageName(link.Url) is { } name && seen.Add(name))
                {
                    names.Add(name);
                }
            }

            return names;
        }
        catch (Exception failure) when (failure is InvalidOperationException or ArgumentException or IndexOutOfRangeException or NullReferenceException)
        {
            return [];
        }
    }

    /// <summary>The placed file's name an image reference gives, when it gives one and nothing else.</summary>
    /// <param name="reference">The reference as written, such as <c>flow.png</c> or <c>./flow.png</c>.</param>
    /// <returns>The name, or <see langword="null"/> for anything else.</returns>
    /// <remarks>
    /// A name, not an address: no scheme, no folder, no <c>..</c>, and nothing outside the characters a placed file's name
    /// is made of (<see cref="SharedFileName"/>), with an image's extension. One leading <c>./</c> is allowed because it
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
            || name.Contains("..", StringComparison.Ordinal)
            || !SharedFileName.TryCreate(name, out var valid)
            || !ImageSignature.IsImageName(valid.Value))
        {
            return null;
        }

        return valid.Value;
    }

    private static IHtmlContent Render(string? text, int limit, Func<string, PlacedImage?>? placed)
    {
        if (string.IsNullOrEmpty(text))
        {
            return HtmlString.Empty;
        }

        if (text.Length > limit)
        {
            return new HtmlContentBuilder()
                .AppendHtml("<p><em>Too long to format, so shown as written.</em></p><pre>")
                .Append(text)
                .AppendHtml("</pre>");
        }

        try
        {
            var document = Markdown.Parse(text, Pipeline);

            if (placed is null)
            {
                MakeSafe(document);
                OpenReferences(document);
            }
            else
            {
                ShowPlaced(document, placed);
                MakeSafe(document);
            }

            using var written = new StringWriter();
            var renderer = new HtmlRenderer(written);

            Pipeline.Setup(renderer);
            renderer.Render(document);
            written.Flush();

            return new HtmlString(written.ToString());
        }
        catch (Exception failure) when (failure is InvalidOperationException or ArgumentException or IndexOutOfRangeException or NullReferenceException)
        {
            return new HtmlContentBuilder().AppendHtml("<p>").Append(text).AppendHtml("</p>");
        }
    }

    /// <summary>Puts each image of a placed file in its place: the image when its conversation holds it, a note when not.</summary>
    /// <param name="document">The parsed file, before <see cref="MakeSafe"/>, which would make the images links.</param>
    /// <param name="placed">Finds a placed image by a bare name.</param>
    /// <remarks>
    /// Every value written into the markup is encoded here: the address the finder gives, the name, and the words the
    /// file gave the image. An image inside a link is drawn without the full-size control, so no link holds another.
    /// </remarks>
    private static void ShowPlaced(MarkdownDocument document, Func<string, PlacedImage?> placed)
    {
        foreach (var image in document.Descendants<LinkInline>().Where(link => link.IsImage).ToList())
        {
            var reference = image.GetDynamicUrl?.Invoke() ?? image.Url ?? string.Empty;
            var words = Words(image);
            var name = BareImageName(reference);
            var found = name is null ? null : placed(name);

            image.ReplaceBy(new HtmlInline(found is not null
                ? Figure(found, words, insideLink: HasLinkAbove(image))
                : NotLoaded(words, name, reference)), copyChildren: false);
        }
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

    private static string Encode(string value) => System.Text.Encodings.Web.HtmlEncoder.Default.Encode(value);

    private const string ExpandIcon =
        "<svg class=\"svgi\" viewBox=\"0 -960 960 960\" width=\"18\" height=\"18\" aria-hidden=\"true\" focusable=\"false\">" +
        "<path fill=\"currentColor\" d=\"M120-120v-320h80v184l504-504H520v-80h320v320h-80v-184L256-200h184v80H120Z\"/></svg>";

    private const string NoImageIcon =
        "<svg class=\"svgi\" viewBox=\"0 -960 960 960\" width=\"22\" height=\"22\" aria-hidden=\"true\" focusable=\"false\">" +
        "<path fill=\"currentColor\" d=\"m840-234-80-80v-446H314l-80-80h526q33 0 56.5 23.5T840-760v526ZM792-56l-64-64H200q-33 0-56.5-23.5T120-200v-528l-64-64 56-56 736 736-56 56ZM240-280l120-160 90 120 33-44-283-283v447h447l-80-80H240Zm297-257ZM424-424Z\"/></svg>";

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
                link.AppendChild(new LiteralInline(url ?? string.Empty));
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
    /// <remarks>
    /// Runs of plain text are joined before matching, because the parser may split one sentence into several pieces and a
    /// reference must not be missed for falling across two. Text inside a link is left alone: its words already go
    /// somewhere.
    /// </remarks>
    private static void OpenReferences(MarkdownDocument document)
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

                Open(run);
                run = [];
            }

            Open(run);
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

    private static void Open(List<LiteralInline> run)
    {
        if (run.Count == 0)
        {
            return;
        }

        var text = string.Concat(run.Select(literal => literal.Content.ToString()));
        var found = ExchangeReferences.Find(text);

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

            // Digits only, so nothing the agent wrote reaches the markup but the number.
            var number = reference.Exchange.ToString(System.Globalization.CultureInfo.InvariantCulture);

            anchor.InsertBefore(new HtmlInline(
                $"<button type=\"button\" class=\"exchange-ref\" data-exchange=\"{number}\" aria-expanded=\"false\" " +
                $"title=\"Show exchange #{number} here\">#{number}</button>"));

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
