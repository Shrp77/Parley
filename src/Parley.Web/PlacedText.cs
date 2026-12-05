using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using Parley.Client.Files;
using Parley.Core;

namespace Parley.Web;

/// <summary>A placed <c>.md</c> or <c>.txt</c> file as the console shows it in its conversation (SPEC.md §9.5).</summary>
/// <remarks>
/// <para>
/// <b>Read as text, never served as a document.</b> The bytes come through the person's <c>read_shared_file</c>, are
/// decoded here and reach the browser only as markup this console made: a Markdown file through
/// <see cref="MarkdownText.RenderFile"/>, a text file as lines Razor encodes. Only a download hands the bytes over, and
/// then as an attachment.
/// </para>
/// <para>
/// <b>Shown with every character that could break, hide or reorder a line made a space, one for one</b>, by
/// <see cref="HistoryText"/>'s rule, so a bidirectional override in a file cannot make it read as something else. Line
/// breaks and tabs are kept, because they are the file's layout.
/// </para>
/// </remarks>
public static partial class PlacedText
{
    /// <summary>The largest file shown in the console, in bytes; a larger one is offered as a download only.</summary>
    /// <remarks>So a page stays quick on a phone or a tablet, and one view holds a bounded amount in memory.</remarks>
    public const long ShownLimitBytes = 1024L * 1024;

    /// <summary>The most a zip of a Markdown file and its images may hold, in bytes, as for any copy (§9.5).</summary>
    public const long ZipLimitBytes = Placements.CopyLimitBytes;

    /// <summary>The longest a tile's preview line is, in characters.</summary>
    public const int PreviewCharacters = 160;

    /// <summary>Whether a name is a text file's this console shows: one ending <c>.md</c> or <c>.txt</c>.</summary>
    /// <param name="name">The name.</param>
    /// <returns>Whether it is.</returns>
    public static bool IsText(string? name) =>
        name is not null
        && (name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a name is a Markdown file's.</summary>
    /// <param name="name">The name.</param>
    /// <returns>Whether it ends <c>.md</c>.</returns>
    public static bool IsMarkdown(string? name) => name is not null && name.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a placed file is too large to show here.</summary>
    /// <param name="file">The file.</param>
    /// <returns>Whether it is over <see cref="ShownLimitBytes"/>.</returns>
    public static bool TooLargeToShow(SharedFile file)
    {
        ArgumentNullException.ThrowIfNull(file);

        return file.SizeBytes > ShownLimitBytes;
    }

    /// <summary>A text file's type as a download names it.</summary>
    /// <param name="name">The name.</param>
    /// <returns>Markdown or plain text, as UTF-8.</returns>
    public static string ContentType(string name) =>
        IsMarkdown(name) ? "text/markdown; charset=utf-8" : "text/plain; charset=utf-8";

    /// <summary>Decodes a file's bytes and makes them safe to show.</summary>
    /// <param name="bytes">The bytes.</param>
    /// <returns>The text, with its line breaks as <c>\n</c> and each unprintable character a space.</returns>
    /// <remarks>
    /// UTF-8 unless a byte-order mark says otherwise; bytes that are not valid become the replacement character rather than
    /// being refused, because the words that are there matter more than the ones that are not.
    /// </remarks>
    public static string Shown(ReadOnlyMemory<byte> bytes)
    {
        using var stream = new MemoryStream(bytes.ToArray(), writable: false);
        using var reader = new StreamReader(stream, new UTF8Encoding(false, false), detectEncodingFromByteOrderMarks: true);

        return Neutralised(reader.ReadToEnd());
    }

    /// <summary>Makes text safe to show, keeping its line breaks and tabs.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The same text with <c>\r\n</c> and a lone <c>\r</c> as <c>\n</c>, and every other unprintable character a space.</returns>
    public static string Neutralised(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var lined = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var builder = new StringBuilder(lined.Length);

        foreach (var rune in lined.EnumerateRunes())
        {
            if (rune.Value is '\n' or '\t' || rune.Value is >= 0x20 and < 0x7F)
            {
                builder.Append((char)rune.Value);
            }
            else if (rune.IsAscii || HistoryText.Unprintable(rune.ToString()))
            {
                builder.Append(' ');
            }
            else
            {
                builder.Append(rune.ToString());
            }
        }

        return builder.ToString();
    }

    /// <summary>The text's lines, for a text file's numbered view.</summary>
    /// <param name="shown">Text from <see cref="Shown"/>.</param>
    /// <returns>Its lines; a final line break does not add an empty line.</returns>
    public static IReadOnlyList<string> Lines(string shown)
    {
        ArgumentNullException.ThrowIfNull(shown);

        var lines = shown.Split('\n');

        return lines.Length > 1 && lines[^1].Length == 0 ? lines[..^1] : lines;
    }

    /// <summary>The faint first line a tile shows of a file.</summary>
    /// <param name="shown">Text from <see cref="Shown"/>.</param>
    /// <param name="markdown">Whether it is Markdown, whose heading and list marks are left out.</param>
    /// <returns>Its first lines joined on one line, cut to <see cref="PreviewCharacters"/>; empty when it has no words.</returns>
    public static string Preview(string shown, bool markdown)
    {
        ArgumentNullException.ThrowIfNull(shown);

        var words = new StringBuilder();

        foreach (var raw in shown.Split('\n'))
        {
            // Only a line's start can be shown, so only that much is looked at, whatever one line of the file holds.
            var start = raw.Length > PreviewCharacters * 4 ? HistoryText.Cut(raw, PreviewCharacters * 4) : raw;
            var line = string.Join(' ', start.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries));

            if (markdown)
            {
                line = MarkdownImage().Replace(line, string.Empty);
                line = MarkdownLink().Replace(line, "$1").Trim();
                line = line.TrimStart('#', '>', '-', '*', '+', ' ').Replace("**", string.Empty, StringComparison.Ordinal)
                    .Replace("`", string.Empty, StringComparison.Ordinal);
            }

            if (line.Length == 0 || (markdown && line.All(c => c is '-' or '=' or '|' or ':' or ' ')))
            {
                continue;
            }

            if (words.Length > 0)
            {
                words.Append(markdown ? " · " : " ");
            }

            words.Append(line);

            if (words.Length > PreviewCharacters)
            {
                break;
            }
        }

        var all = words.ToString();

        return all.Length > PreviewCharacters ? HistoryText.Cut(all, PreviewCharacters) + "…" : all;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"!\[[^\]]*\]\([^)]*\)", System.Text.RegularExpressions.RegexOptions.None, 1000)]
    private static partial System.Text.RegularExpressions.Regex MarkdownImage();

    [System.Text.RegularExpressions.GeneratedRegex(@"\[([^\]]*)\]\([^)]*\)", System.Text.RegularExpressions.RegexOptions.None, 1000)]
    private static partial System.Text.RegularExpressions.Regex MarkdownLink();

    /// <summary>The images a Markdown file names that its conversation holds and shows, each once.</summary>
    /// <param name="references">The names the file gives (<see cref="MarkdownText.ImageReferences"/>).</param>
    /// <param name="conversationFiles">Every file placed in the file's own conversation, and no other's.</param>
    /// <returns>The placed images, in the order the file first names them.</returns>
    public static IReadOnlyList<SharedFile> ImagesNamed(IEnumerable<string> references, IReadOnlyList<SharedFile> conversationFiles)
    {
        ArgumentNullException.ThrowIfNull(references);
        ArgumentNullException.ThrowIfNull(conversationFiles);

        var byKey = new Dictionary<string, SharedFile>(StringComparer.Ordinal);

        foreach (var file in conversationFiles.Where(f => Placements.IsImage(f) && Placements.ShownInline(f)))
        {
            byKey.TryAdd(file.Name.Key, file);
        }

        var found = new List<SharedFile>();

        foreach (var reference in references)
        {
            if (SharedFileName.TryCreate(reference, out var name)
                && byKey.Remove(name.Key, out var file))
            {
                found.Add(file);
            }
        }

        return found;
    }

    /// <summary>Whether a name may be an entry in a zip this console makes.</summary>
    /// <param name="name">The name.</param>
    /// <returns>Whether it is a placed file's name with no separator, no drive and no <c>..</c>.</returns>
    /// <remarks>
    /// Placed names already obey a rule that allows none of these; this is checked again where the zip is written, so an
    /// entry can never name a place outside the folder it is unpacked into, whatever reached it.
    /// </remarks>
    public static bool SafeEntryName(string? name) =>
        !string.IsNullOrEmpty(name)
        && name.IndexOfAny(['/', '\\', ':']) < 0
        && !name.Contains("..", StringComparison.Ordinal)
        && SharedFileName.TryCreate(name, out var valid)
        && string.Equals(valid.Value, name, StringComparison.Ordinal);

    /// <summary>Writes a zip of a Markdown file and its images.</summary>
    /// <param name="entries">Each entry's name and bytes, the file first.</param>
    /// <returns>The zip's bytes.</returns>
    /// <exception cref="ArgumentException">An entry's name is not <see cref="SafeEntryName"/>.</exception>
    public static byte[] Zip(IEnumerable<(string Name, ReadOnlyMemory<byte> Bytes)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        using var written = new MemoryStream();

        using (var zip = new ZipArchive(written, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in entries)
            {
                if (!SafeEntryName(name))
                {
                    throw new ArgumentException($"'{name}' is not a name a zip entry may have.", nameof(entries));
                }

                // Images are compressed already, so only the text is worth the time.
                var entry = zip.CreateEntry(name, IsText(name) ? CompressionLevel.Optimal : CompressionLevel.NoCompression);

                using var into = entry.Open();
                into.Write(bytes.Span);
            }
        }

        return written.ToArray();
    }
}

/// <summary>What a tile shows of a placed text file before it is opened: a first line and the images it names.</summary>
/// <param name="Preview">The first line, made safe; empty when it has no words.</param>
/// <param name="Images">The image names it gives, which a tile counts against its conversation's files.</param>
public sealed record TextGlimpse(string Preview, IReadOnlyList<string> Images);

/// <summary>What one text file's tile says beyond its name and size.</summary>
/// <param name="Preview">Its first line, made safe; empty when it has no words.</param>
/// <param name="Images">How many images it names that its conversation holds.</param>
public sealed record TextTile(string Preview, int Images);

/// <summary>The glimpses of placed text files the console has read, kept by what was read.</summary>
/// <remarks>
/// <para>
/// <b>A transcript is drawn every few seconds while it is followed, so a tile must not read its file each time.</b> A placed
/// file never changes, so what was read under a hash is kept under it, and a file is read once for as long as the console
/// runs. Each draw reads at most <see cref="ReadsPerDraw"/> files not yet kept; the rest have no preview until a later draw,
/// so a conversation with many files fills in over a few follows rather than holding up the first.
/// </para>
/// <para>
/// Bounded at <see cref="Kept"/> entries, after which the store starts again: a glimpse is small and cheap to read back, and
/// emptying is simpler and no less correct than choosing what to forget.
/// </para>
/// </remarks>
public sealed class TextGlimpses
{
    /// <summary>The most files one draw reads for their glimpses.</summary>
    public const int ReadsPerDraw = 4;

    /// <summary>The most glimpses kept.</summary>
    public const int Kept = 2048;

    private readonly ConcurrentDictionary<(string Project, string Conversation, string Key, string Sha), TextGlimpse> _kept = new();

    /// <summary>What each of a conversation's text file tiles says, reading the files not kept yet.</summary>
    /// <param name="broker">The project's broker.</param>
    /// <param name="project">The project's name.</param>
    /// <param name="conversation">The conversation.</param>
    /// <param name="files">Every file placed in it.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>Each tile, by its file name's key; a file not read yet is absent.</returns>
    /// <remarks>The images are counted against this conversation's files at every draw, because a later placement adds one.</remarks>
    public async Task<IReadOnlyDictionary<string, TextTile>> TilesAsync(
        IParleyBrokerClient broker,
        string project,
        string conversation,
        IReadOnlyList<SharedFile> files,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);

        var glimpses = await ForAsync(broker, project, conversation, files, cancellationToken).ConfigureAwait(false);

        return glimpses.ToDictionary(
            pair => pair.Key,
            pair => new TextTile(pair.Value.Preview, PlacedText.ImagesNamed(pair.Value.Images, files).Count),
            StringComparer.Ordinal);
    }

    /// <summary>The glimpses of a conversation's text files that are small enough to show, reading the ones not kept yet.</summary>
    /// <param name="broker">The project's broker.</param>
    /// <param name="project">The project's name.</param>
    /// <param name="conversation">The conversation.</param>
    /// <param name="files">Its files.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>Each file's glimpse, by its name's key; a file not read yet is absent.</returns>
    /// <remarks>A read the broker refuses, or that fails, costs that file its preview and nothing else.</remarks>
    public async Task<IReadOnlyDictionary<string, TextGlimpse>> ForAsync(
        IParleyBrokerClient broker,
        string project,
        string conversation,
        IReadOnlyList<SharedFile> files,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(broker);
        ArgumentNullException.ThrowIfNull(files);

        var found = new Dictionary<string, TextGlimpse>(StringComparer.Ordinal);
        var reads = 0;

        foreach (var file in files.Where(f => PlacedText.IsText(f.Name.Value) && !PlacedText.TooLargeToShow(f)))
        {
            var key = (project, conversation, file.Name.Key, file.Sha256.Value);

            if (_kept.TryGetValue(key, out var kept))
            {
                found[file.Name.Key] = kept;
                continue;
            }

            if (reads++ >= ReadsPerDraw)
            {
                continue;
            }

            // Contained: a read that fails costs this file its preview for this draw, never the transcript.
            var read = await Parley.Client.BrokerDirectory.ReadAsync(
                () => broker.ReadSharedFileAsync(conversation, file.Name.Value, file.Sha256, PlacedText.ShownLimitBytes, cancellationToken))
                .ConfigureAwait(false);

            if (read.Value is not { Refusal: null, TooLarge: false, Bytes: { } bytes })
            {
                continue;
            }

            var shown = PlacedText.Shown(bytes);
            var markdown = PlacedText.IsMarkdown(file.Name.Value);
            var glimpse = new TextGlimpse(
                PlacedText.Preview(shown, markdown),
                markdown ? MarkdownText.ImageReferences(shown) : []);

            if (_kept.Count >= Kept)
            {
                _kept.Clear();
            }

            _kept[key] = glimpse;
            found[file.Name.Key] = glimpse;
        }

        return found;
    }
}
