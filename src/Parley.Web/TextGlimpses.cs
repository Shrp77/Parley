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
/// the draw: the files after it are still asked, within the same budget, so no one file can hold the rest back.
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

    private static readonly TextGlimpse Nothing = new(string.Empty, []);

    private readonly ConcurrentDictionary<(string Project, string Conversation, string Key, string Sha), TextGlimpse> _kept = new();

    /// <summary>The tiles a page draws for a conversation's files, through the console's own <see cref="TextGlimpses"/>.</summary>
    /// <param name="context">The request, whose services hold the glimpses and whose end cancels the reads.</param>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="project">The project.</param>
    /// <param name="conversation">The conversation.</param>
    /// <param name="files">Every file placed in it.</param>
    /// <returns>The tiles; none when there are no files or no glimpses are kept.</returns>
    public static async Task<TextTiles> ForPageAsync(
        HttpContext context,
        BrokerDirectory directory,
        ProjectSettings project,
        string conversation,
        IReadOnlyList<SharedFile> files)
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
            new BrokerClient(directory.ClientFor(project)), project.Name.Value, conversation, files, context.RequestAborted)
            .ConfigureAwait(false);
    }

    /// <summary>What each of a conversation's text file tiles says, reading the files not kept yet.</summary>
    /// <param name="broker">The project's broker.</param>
    /// <param name="project">The project's name.</param>
    /// <param name="conversation">The conversation.</param>
    /// <param name="files">Every file placed in it.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>Each tile; a file not read yet has none.</returns>
    /// <remarks>The images are counted against this conversation's files at every draw, because a later placement adds one.</remarks>
    public async Task<TextTiles> TilesAsync(
        IParleyBrokerClient broker,
        string project,
        string conversation,
        IReadOnlyList<SharedFile> files,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);

        var glimpses = await ForAsync(broker, project, conversation, files, cancellationToken).ConfigureAwait(false);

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
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(broker);

        var found = new Dictionary<string, TextGlimpse>(StringComparer.Ordinal);
        var tried = 0;

        foreach (var file in files.Where(f => PlacedText.IsText(f.Name.Value) && !PlacedText.TooLargeToShow(f)))
        {
            var key = (project, conversation, file.Name.Key, file.Sha256.Value);

            if (_kept.TryGetValue(key, out var kept))
            {
                found[file.Name.Key] = kept;
                continue;
            }

            if (tried >= ReadsPerDraw)
            {
                continue;
            }

            tried++;

            // Contained: a read that fails costs this file its preview, never the transcript.
            var read = await BrokerDirectory.ReadAsync(
                () => broker.ReadSharedFileAsync(conversation, file.Name.Value, file.Sha256, PlacedText.ShownLimitBytes, cancellationToken))
                .ConfigureAwait(false);

            // A failure of the call itself is not kept and stops nothing: this file is asked again at a later draw, within
            // the same budget, and the files after it are still asked now.
            if (!read.Reachable)
            {
                continue;
            }

            // A file held for writing for a moment (a scanner just after placement) is refused as Changed, which a later
            // draw may not be: only an answer that will not change is kept.
            if (read.Value is { Refusal.Rejection: FileRejection.Changed })
            {
                continue;
            }

            var glimpse = read.Value is { Refusal: null, TooLarge: false, Bytes: { } bytes }
                ? Glimpse(file, bytes)
                : Nothing;

            if (_kept.Count >= Kept)
            {
                _kept.Clear();
            }

            _kept[key] = glimpse;
            found[file.Name.Key] = glimpse;
        }

        return found;
    }

    private static TextGlimpse Glimpse(SharedFile file, ReadOnlyMemory<byte> bytes)
    {
        var shown = PlacedText.Shown(bytes);
        var markdown = PlacedText.IsMarkdown(file.Name.Value);

        return new TextGlimpse(
            PlacedText.Preview(shown, markdown),
            markdown ? [.. MarkdownText.ImageReferences(shown).Take(ImagesKept)] : []);
    }
}
