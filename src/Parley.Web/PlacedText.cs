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

    /// <summary>The most lines a text file is drawn with, one numbered element each; a longer one is drawn as one block.</summary>
    /// <remarks>
    /// A line is an element of its own, so a file of only line breaks (1 MiB, the most shown) would be a million elements and
    /// 31 MB of markup that hangs the browser (gate round 5 on #129). Five thousand lines is far past what a person reads
    /// numbered on a phone, and its markup stays a few hundred kilobytes; past it the text is one block, as long as the file.
    /// </remarks>
    public const int MaxNumberedLines = 5_000;

    /// <summary>How many lines <see cref="Lines"/> would give, counted without making them.</summary>
    /// <param name="shown">Text from <see cref="Shown"/>.</param>
    /// <returns>The count; a final line break does not add an empty line.</returns>
    public static int LineCount(string shown)
    {
        ArgumentNullException.ThrowIfNull(shown);

        var breaks = shown.AsSpan().Count('\n');

        return shown.Length > 0 && shown[^1] == '\n' ? Math.Max(1, breaks) : breaks + 1;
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
    /// <param name="references">The images the file's drawing shows (<see cref="MarkdownText.DrawFile"/>).</param>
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
    /// <returns>Whether it is a placed file's name with no separator and no drive, and is not <c>..</c>.</returns>
    /// <remarks>
    /// Placed names already allow no separator, no drive and no leading dot; this is checked again where the zip is written,
    /// so an entry can never name a place outside the folder it is unpacked into, whatever reached it. Two dots inside a
    /// name (<c>notes..v2.md</c>) are a placed name like any other: with no separator they are one segment, never a step up.
    /// </remarks>
    public static bool SafeEntryName(string? name) =>
        !string.IsNullOrEmpty(name)
        && name.IndexOfAny(['/', '\\', ':']) < 0
        && name != ".."
        && SharedFileName.TryCreate(name, out var valid)
        && string.Equals(valid.Value, name, StringComparison.Ordinal);

    /// <summary>The images a zip of a Markdown file may hold: each, in order, that still fits under its limit.</summary>
    /// <param name="markdownBytes">The file's own size.</param>
    /// <param name="images">The images it names that its conversation holds and shows (<see cref="ImagesNamed"/>).</param>
    /// <returns>Those whose name may be an entry and whose size keeps the total within <see cref="ZipLimitBytes"/>.</returns>
    public static IReadOnlyList<SharedFile> InZip(long markdownBytes, IReadOnlyList<SharedFile> images)
    {
        ArgumentNullException.ThrowIfNull(images);

        var total = markdownBytes;
        var fits = new List<SharedFile>();

        foreach (var image in images)
        {
            if (SafeEntryName(image.Name.Value) && total + image.SizeBytes <= ZipLimitBytes)
            {
                fits.Add(image);
                total += image.SizeBytes;
            }
        }

        return fits;
    }

    /// <summary>Adds one entry to a zip of a Markdown file and its images.</summary>
    /// <param name="zip">The zip being written.</param>
    /// <param name="name">The entry's name: a placed file's own.</param>
    /// <param name="bytes">Its bytes.</param>
    /// <exception cref="ArgumentException">The name is not <see cref="SafeEntryName"/>.</exception>
    public static void AddEntry(ZipArchive zip, string name, ReadOnlySpan<byte> bytes)
    {
        ArgumentNullException.ThrowIfNull(zip);

        if (!SafeEntryName(name))
        {
            throw new ArgumentException($"'{name}' is not a name a zip entry may have.", nameof(name));
        }

        // Images are compressed already, so only the text is worth the time.
        var entry = zip.CreateEntry(name, IsText(name) ? CompressionLevel.Optimal : CompressionLevel.NoCompression);

        using var into = entry.Open();
        into.Write(bytes);
    }

    /// <summary>A file of this process's own to build a download in, deleted when it is closed.</summary>
    /// <returns>The open, empty file.</returns>
    /// <remarks>
    /// In the temporary folder under a name nobody can guess, created new so nothing already there is written through, and
    /// on Linux and macOS readable by this account alone, since that folder is shared by every account on the machine.
    /// </remarks>
    public static FileStream TemporaryFile()
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            Options = FileOptions.DeleteOnClose | FileOptions.Asynchronous,
        };

        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return new FileStream(Path.Combine(Path.GetTempPath(), "parley-zip-" + Guid.NewGuid().ToString("N") + ".tmp"), options);
    }
}
