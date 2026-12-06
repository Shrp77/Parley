using System.Collections.Concurrent;
using Parley.Client;
using Parley.Core;

namespace Parley.Web;

/// <summary>The glimpses of placed text files the console has read, kept by what was read.</summary>
/// <remarks>
/// <para>
/// <b>A transcript is drawn every few seconds while it is followed, so a tile must not read its file each time.</b> A placed
/// file never changes, so what was read under a hash is kept under it, and a file is read once for as long as the console
/// runs. Each draw tries at most <see cref="ReadsPerDraw"/> files not yet kept; the rest have no preview until a later draw,
/// so a conversation with many files fills in over a few follows rather than holding up the first.
/// </para>
/// <para>
/// <b>An answer that will not change is kept whatever it was.</b> A file the broker refuses or says is too large is kept as
/// having no preview, under the same hash, so it is not asked for again at every draw and cannot hold the files after it back
/// for ever. Two answers are not kept, because a later draw may get another: a refusal that the file changed (the broker says
/// that of a file held for writing for a moment, as by a scanner just after placement), and a call that failed. Neither stops
/// the draw: the files after it are still asked, within the same budget.
/// </para>
/// <para>
/// <b>A file that just got an answer not kept waits <see cref="RetryAfter"/> before it is asked again</b>, and files never
/// asked come before it. Without that, four files the broker says are changed at every read (another program holding them
/// open is enough) would take the whole budget at every draw, and the files after them would never be asked.
/// </para>
/// <para>
/// <b>A Markdown file's images are the ones its drawing shows</b> (<see cref="MarkdownText.ImageReferences"/>, with the
/// finder its page draws with), so the tile counts what the viewer draws. Which images a file shows depends on the images
/// its conversation holds, so a Markdown file's glimpse is kept under those too, and read again when an image is placed or
/// removed.
/// </para>
/// <para>
/// Bounded at <see cref="Kept"/> entries, after which the store starts again: a glimpse is small and cheap to read back, and
/// emptying is simpler and no less correct than choosing what to forget.
/// </para>
/// </remarks>
public sealed class TextGlimpses
{
    /// <summary>The most files one draw tries to read for their glimpses.</summary>
    public const int ReadsPerDraw = 4;

    /// <summary>The most glimpses kept.</summary>
    public const int Kept = 2048;

    /// <summary>The most image names kept for one file; a file naming more counts this many.</summary>
    public const int ImagesKept = 64;

    /// <summary>How long a file whose answer was not kept waits before it is asked again.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);

    private static readonly TextGlimpse Nothing = new(string.Empty, []);

    private readonly ConcurrentDictionary<(string Project, string Conversation, string Key, string Sha), TextGlimpse> _kept = new();

    // When each file's last answer that was not kept came, in Environment.TickCount64's milliseconds.
    private readonly ConcurrentDictionary<(string Project, string Conversation, string Key, string Sha), long> _failed = new();

    /// <summary>The tiles a page draws for a conversation's files, through the console's own <see cref="TextGlimpses"/>.</summary>
    /// <param name="context">The request, whose services hold the glimpses and whose end cancels the reads.</param>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="project">The project.</param>
    /// <param name="conversation">The conversation.</param>
    /// <param name="files">Every file placed in it.</param>
    /// <param name="url">The page's URL helper, which makes the images' addresses as the file's own page does.</param>
    /// <returns>The tiles; none when there are no files or no glimpses are kept.</returns>
    public static async Task<TextTiles> ForPageAsync(
        HttpContext context,
        BrokerDirectory directory,
        ProjectSettings project,
        string conversation,
        IReadOnlyList<SharedFile> files,
        Microsoft.AspNetCore.Mvc.IUrlHelper url)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(files);

        if (files.Count == 0 || context.RequestServices.GetService(typeof(TextGlimpses)) is not TextGlimpses glimpses)
        {
            return TextTiles.None;
        }

        return await glimpses.TilesAsync(
            new BrokerClient(directory.ClientFor(project)),
            project.Name.Value,
            conversation,
            files,
            Pages.Conversations.DocumentModel.ImageFinder(url, project.Name.Value, conversation, files),
            context.RequestAborted)
            .ConfigureAwait(false);
    }

    /// <summary>What each of a conversation's text file tiles says, reading the files not kept yet.</summary>
    /// <param name="broker">The project's broker.</param>
    /// <param name="project">The project's name.</param>
    /// <param name="conversation">The conversation.</param>
    /// <param name="files">Every file placed in it.</param>
    /// <param name="placed">Finds a placed image among <paramref name="files"/> as the file's own page does.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>Each tile; a file not read yet has none.</returns>
    /// <remarks>The images are counted against this conversation's files at every draw, because a later placement adds one.</remarks>
    public async Task<TextTiles> TilesAsync(
        IParleyBrokerClient broker,
        string project,
        string conversation,
        IReadOnlyList<SharedFile> files,
        Func<string, PlacedImage?> placed,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(placed);

        var glimpses = await ForAsync(broker, project, conversation, files, placed, cancellationToken).ConfigureAwait(false);

        return new TextTiles(glimpses.ToDictionary(
            pair => pair.Key,
            pair => new TextTile(pair.Value.Preview, PlacedText.ImagesNamed(pair.Value.Images, files).Count),
            StringComparer.Ordinal));
    }

    private async Task<IReadOnlyDictionary<string, TextGlimpse>> ForAsync(
        IParleyBrokerClient broker,
        string project,
        string conversation,
        IReadOnlyList<SharedFile> files,
        Func<string, PlacedImage?> placed,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(broker);

        var images = ImagesStamp(files);

        var found = new Dictionary<string, TextGlimpse>(StringComparer.Ordinal);
        var now = Environment.TickCount64;
        var unasked = new List<(SharedFile File, (string, string, string, string) Key)>();
        var waiting = new List<(SharedFile File, (string, string, string, string) Key, long At)>();

        foreach (var file in files.Where(f => PlacedText.IsText(f.Name.Value) && !PlacedText.TooLargeToShow(f)))
        {
            // A Markdown file is kept under the images its conversation holds as well, which decide what it shows.
            var key = (project, conversation, file.Name.Key, PlacedText.IsMarkdown(file.Name.Value) ? file.Sha256.Value + "|" + images : file.Sha256.Value);

            if (_kept.TryGetValue(key, out var kept))
            {
                found[file.Name.Key] = kept;
            }
            else if (!_failed.TryGetValue(key, out var at))
            {
                unasked.Add((file, key));
            }
            else if (now - at >= (long)RetryAfter.TotalMilliseconds)
            {
                waiting.Add((file, key, at));
            }
        }

        // Files never asked first, then those whose last answer was not kept, longest waiting first.
        var asking = unasked.Concat(waiting.OrderBy(entry => entry.At).Select(entry => (entry.File, entry.Key))).Take(ReadsPerDraw);

        foreach (var (file, key) in asking)
        {
            // Contained: a read that fails costs this file its preview, never the transcript.
            var read = await BrokerDirectory.ReadAsync(
                () => broker.ReadSharedFileAsync(conversation, file.Name.Value, file.Sha256, PlacedText.ShownLimitBytes, cancellationToken))
                .ConfigureAwait(false);

            // A failure of the call itself, or a file held for writing for a moment (a scanner just after placement, refused
            // as Changed), may answer otherwise later: it is not kept, and waits before it is asked again.
            if (!read.Reachable || read.Value is { Refusal.Rejection: FileRejection.Changed })
            {
                if (_failed.Count >= Kept)
                {
                    _failed.Clear();
                }

                _failed[key] = Environment.TickCount64;
                continue;
            }

            var glimpse = read.Value is { Refusal: null, TooLarge: false, Bytes: { } bytes }
                ? Glimpse(file, bytes, placed)
                : Nothing;

            if (_kept.Count >= Kept)
            {
                _kept.Clear();
            }

            _kept[key] = glimpse;
            _failed.TryRemove(key, out _);
            found[file.Name.Key] = glimpse;
        }

        return found;
    }

    private static TextGlimpse Glimpse(SharedFile file, ReadOnlyMemory<byte> bytes, Func<string, PlacedImage?> placed)
    {
        var shown = PlacedText.Shown(bytes);
        var markdown = PlacedText.IsMarkdown(file.Name.Value);

        return new TextGlimpse(
            PlacedText.Preview(shown, markdown),
            markdown ? [.. MarkdownText.ImageReferences(shown, placed).Take(ImagesKept)] : []);
    }

    /// <summary>A short mark of the images a conversation holds, which changes when one is placed or removed.</summary>
    /// <param name="files">Every file placed in the conversation.</param>
    /// <returns>Their count and a 64-bit FNV-1a hash of their names and hashes, in name order.</returns>
    private static string ImagesStamp(IReadOnlyList<SharedFile> files)
    {
        var hash = 14695981039346656037UL;
        var count = 0;

        foreach (var image in files.Where(Parley.Client.Files.Placements.IsImage).OrderBy(f => f.Name.Key, StringComparer.Ordinal))
        {
            count++;

            foreach (var c in image.Name.Key + "/" + image.Sha256.Value + "/" + image.SizeBytes.ToString(System.Globalization.CultureInfo.InvariantCulture) + ";")
            {
                hash = (hash ^ c) * 1099511628211UL;
            }
        }

        return count.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + hash.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);
    }
}
