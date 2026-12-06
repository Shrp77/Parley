using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Client;
using Parley.Client.Files;
using Parley.Core;

namespace Parley.Web.Pages.Conversations;

/// <summary>
/// One placed <c>.md</c> or <c>.txt</c> file, shown in its conversation: as a page of its own, as the body of the viewer a
/// tile opens over the transcript, and as a download (SPEC.md §9.5).
/// </summary>
/// <remarks>
/// <para>
/// <b>The third recorded reduction in the control (§9.5), and what answers it.</b> Only a name ending <c>.md</c> or
/// <c>.txt</c> is read, only from the conversation asked for, only under the hash the page that linked it saw, and only
/// up to <see cref="PlacedText.ShownLimitBytes"/> for showing. What is shown is markup this console made from the text,
/// a Markdown file through <see cref="MarkdownText.RenderFile"/> and a text file as encoded lines; the bytes are never
/// served as a document. A download is an attachment, typed as text, with sniffing off and the image route's policy, so
/// a file opened from the download list cannot run anything either.
/// </para>
/// <para>
/// <b>A Markdown file shows the images it names that its own conversation holds</b>, from the image route, which checks
/// their leading bytes. Nothing else it names is fetched. Its zip holds it and those images, each read the same way and
/// each image checked as the route checks it.
/// </para>
/// <para>
/// <b>Reading records nothing</b>, as for an image: <c>read_shared_file</c> records no fetch, so every handler here is a
/// GET that changes nothing. Opening on this computer is the Files page's own POST, offered only when the broker says the
/// file is on the machine this console runs on.
/// </para>
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
public sealed class DocumentModel(BrokerDirectory directory) : PageModel
{
    /// <summary>Which project.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Project { get; set; }

    /// <summary>Which conversation.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Id { get; set; }

    /// <summary>The file's name.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Name { get; set; }

    /// <summary>The hash the page that linked it saw.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Sha { get; set; }

    /// <summary>The file, as its conversation lists it.</summary>
    public SharedFile? Placement { get; private set; }

    /// <summary>Its text, decoded and made safe, or <see langword="null"/> when it is too large to show or was not read.</summary>
    public string? Text { get; private set; }

    /// <summary>Whether it is too large to show here.</summary>
    public bool TooLarge { get; private set; }

    /// <summary>Whether it is Markdown.</summary>
    public bool Markdown => PlacedText.IsMarkdown(Name);

    /// <summary>The images a Markdown file names that its conversation holds, in the order it first names them.</summary>
    public IReadOnlyList<SharedFile> Images { get; private set; } = [];

    /// <summary>A Markdown file as drawn, whose images are <see cref="Images"/>; null for a text file or one not read.</summary>
    public FileDrawing? Drawn { get; private set; }

    /// <summary>Whether the broker's machine is the one this console runs on, so the file can be opened here.</summary>
    public bool OnThisMachine { get; private set; }

    /// <summary>Why it could not be read, or <see langword="null"/>.</summary>
    public string? Problem { get; private set; }

    /// <summary>Whether it is drawn as the body of the viewer rather than a page of its own.</summary>
    public bool InViewer { get; private set; }

    /// <summary>The images the zip may hold: those of <see cref="Images"/> that fit under its limit.</summary>
    /// <remarks>
    /// "May", because an image whose bytes are not the format its name says is left out when the zip is made, and that is
    /// known only by reading it, which drawing the viewer does not do.
    /// </remarks>
    public IReadOnlyList<SharedFile> ZipImages => PlacedText.InZip(Placement?.SizeBytes ?? 0, Images);

    /// <summary>The most bytes the zip holds: the file and each of <see cref="ZipImages"/>.</summary>
    public long ZipBytes => (Placement?.SizeBytes ?? 0) + ZipImages.Sum(image => image.SizeBytes);

    private IReadOnlyList<SharedFile> _conversationFiles = [];

    /// <summary>Shows the file as a page of its own, for a browser with no script.</summary>
    /// <returns>The page, or 404.</returns>
    public async Task<IActionResult> OnGetAsync() =>
        await LoadAsync().ConfigureAwait(false) ? Page() : NotFound();

    /// <summary>Shows the file as the viewer's body, which the tile's script places in its dialog.</summary>
    /// <returns>The fragment, or 404.</returns>
    public async Task<IActionResult> OnGetBodyAsync()
    {
        InViewer = true;

        return await LoadAsync().ConfigureAwait(false) ? Partial("_Document", this) : NotFound();
    }

    /// <summary>Hands the file over as an attachment.</summary>
    /// <returns>The bytes, or 404 or 413.</returns>
    public async Task<IActionResult> OnGetDownloadAsync()
    {
        if (Target() is not { } target)
        {
            return NotFound();
        }

        var read = await BrokerDirectory.ReadAsync(
            () => target.Broker.ReadSharedFileAsync(Id!, Name!, target.Sha, Placements.CopyLimitBytes, HttpContext.RequestAborted))
            .ConfigureAwait(false);

        if (read.Value is not { Refusal: null } got || got.File is null)
        {
            return NotFound();
        }

        if (got.TooLarge || got.Bytes is not { } bytes)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        // Handed to the response as it was read, with no second copy.
        var stream = System.Runtime.InteropServices.MemoryMarshal.TryGetArray(bytes, out var held)
            ? new MemoryStream(held.Array!, held.Offset, held.Count, writable: false)
            : new MemoryStream(bytes.ToArray(), writable: false);

        return Attachment(stream, PlacedText.ContentType(Name!), got.File.Name.Value);
    }

    /// <summary>Hands a Markdown file over as a zip holding it and the images it names that its conversation holds.</summary>
    /// <returns>The zip, or 404 or 413.</returns>
    /// <remarks>
    /// An image the broker refuses, whose bytes are not the format its name says, or that would take the zip past
    /// <see cref="PlacedText.ZipLimitBytes"/>, is left out rather than costing the rest.
    /// </remarks>
    public async Task<IActionResult> OnGetZipAsync()
    {
        if (!PlacedText.IsMarkdown(Name) || Target() is not { } target)
        {
            return NotFound();
        }

        var token = HttpContext.RequestAborted;
        var read = await BrokerDirectory.ReadAsync(
            () => target.Broker.ReadSharedFileAsync(Id!, Name!, target.Sha, PlacedText.ShownLimitBytes, token))
            .ConfigureAwait(false);

        if (read.Value is not { Refusal: null } got || got.File is null)
        {
            return NotFound();
        }

        if (got.TooLarge || got.Bytes is not { } markdown)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        var listed = await BrokerDirectory.ReadAsync(() => Placements.EveryAsync(target.Broker, Id!, token)).ConfigureAwait(false);
        var files = listed.Value ?? [];
        var named = PlacedText.ImagesNamed(
            MarkdownText.ImageReferences(PlacedText.Shown(markdown), ImageFinder(Url, Project, Id!, files)), files);
        var stem = got.File.Name.Value[..^".md".Length];

        // Written to a file of its own that goes when the response is sent, one entry as each is read, so a zip near its
        // limit is never held in memory whole, and the response is still written asynchronously.
        var zipped = PlacedText.TemporaryFile();

        try
        {
            using (var zip = new System.IO.Compression.ZipArchive(zipped, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            {
                PlacedText.AddEntry(zip, got.File.Name.Value, markdown.Span);

                foreach (var image in PlacedText.InZip(markdown.Length, named))
                {
                    var bytes = await BrokerDirectory.ReadAsync(
                        () => target.Broker.ReadSharedFileAsync(Id!, image.Name.Value, image.Sha256, image.SizeBytes, token))
                        .ConfigureAwait(false);

                    if (bytes.Value is { Refusal: null, TooLarge: false, Bytes: { } content }
                        && ImageSignature.Matches(image.Name.Value, content.Span))
                    {
                        PlacedText.AddEntry(zip, image.Name.Value, content.Span);
                    }
                }
            }

            zipped.Position = 0;

            return Attachment(zipped, "application/zip", stem + ".zip");
        }
        catch
        {
            await zipped.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>The address of one file's page, its viewer body or a download.</summary>
    /// <param name="url">The page's URL helper.</param>
    /// <param name="project">The project.</param>
    /// <param name="conversation">The conversation.</param>
    /// <param name="file">The file.</param>
    /// <param name="handler"><see langword="null"/> for the page, or <c>Body</c>, <c>Download</c> or <c>Zip</c>.</param>
    /// <returns>The address, built by the helper so no value can add a parameter of its own.</returns>
    public static string? Address(IUrlHelper url, string? project, string conversation, SharedFile file, string? handler = null)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(file);

        return url.Page(
            "/Conversations/Document",
            handler,
            new { project, id = conversation, name = file.Name.Value, sha = file.Sha256.Value });
    }

    /// <summary>Finds a placed image this file names, for <see cref="MarkdownText.RenderFile"/>.</summary>
    /// <param name="name">A bare name.</param>
    /// <returns>The image as the route serves it, or <see langword="null"/> when this conversation does not show one by it.</returns>
    /// <remarks>
    /// An image larger than is shown without being asked for is found too, with the address that asks for it by name, so
    /// the file offers it as the transcript does rather than saying it is not here.
    /// </remarks>
    public PlacedImage? Placed(string name) => ImageFinder(Url, Project, Id!, _conversationFiles)(name);

    /// <summary>Finds a placed image a Markdown file names, among a conversation's files, as its page and its tile do.</summary>
    /// <param name="url">The page's URL helper, which makes the image's address.</param>
    /// <param name="project">The project.</param>
    /// <param name="conversation">The conversation.</param>
    /// <param name="files">Every file placed in the conversation.</param>
    /// <returns>The finder <see cref="MarkdownText.DrawFile"/> draws with.</returns>
    /// <remarks>
    /// One finder for the viewer, the zip and the tile, so each draws the file alike and counts the same images. An image
    /// larger than is shown without being asked for is found too, with the address that asks for it by name, so the file
    /// offers it as the transcript does rather than saying it is not here.
    /// </remarks>
    public static Func<string, PlacedImage?> ImageFinder(IUrlHelper url, string? project, string conversation, IReadOnlyList<SharedFile> files)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(files);

        return name => Find(url, project, conversation, files, name);
    }

    private static PlacedImage? Find(IUrlHelper url, string? project, string conversation, IReadOnlyList<SharedFile> files, string name)
    {
        if (!SharedFileName.TryCreate(name, out var asked)
            || files.FirstOrDefault(file =>
                Placements.IsImage(file) && string.Equals(file.Name.Key, asked.Key, StringComparison.Ordinal)) is not { } image)
        {
            return null;
        }

        var shown = Placements.ShownInline(image);

        if (MediaModel.ImageUrl(url, project, conversation, image, large: !shown) is not { } address)
        {
            return null;
        }

        return new PlacedImage(
            image.Name.Value,
            address,
            $"{image.Name.Value} · placed by {Placements.Placer(image)} · {Placements.Size(image.SizeBytes)} · {Parley.Client.Rendering.LocalTime.Clock(image.PlacedUtc)}",
            shown ? null : Placements.Size(image.SizeBytes));
    }

    private (BrokerClient Broker, ContentHash Sha)? Target()
    {
        if (directory.Find(Project) is not { } project
            || string.IsNullOrWhiteSpace(Id)
            || !PlacedText.IsText(Name)
            || !SharedFileName.TryCreate(Name, out _)
            || !ContentHash.TryParse(Sha, out var sha))
        {
            return null;
        }

        return (new BrokerClient(directory.ClientFor(project)), sha);
    }

    private async Task<bool> LoadAsync()
    {
        if (Target() is not { } target)
        {
            return false;
        }

        var token = HttpContext.RequestAborted;
        var listed = await BrokerDirectory.ReadAsync(() => Placements.EveryAsync(target.Broker, Id!, token)).ConfigureAwait(false);

        if (!listed.Reachable)
        {
            Problem = listed.Problem;

            return true;
        }

        _conversationFiles = listed.Value ?? [];
        Placement = _conversationFiles.FirstOrDefault(file =>
            string.Equals(file.Name.Value, Name, StringComparison.Ordinal) && file.Sha256.Equals(target.Sha));

        if (Placement is null)
        {
            return false;
        }

        if (PlacedText.TooLargeToShow(Placement))
        {
            TooLarge = true;
        }
        else
        {
            var read = await BrokerDirectory.ReadAsync(
                () => target.Broker.ReadSharedFileAsync(Id!, Placement.Name.Value, target.Sha, PlacedText.ShownLimitBytes, token))
                .ConfigureAwait(false);

            if (read.Value is { Refusal: null, TooLarge: false, Bytes: { } bytes })
            {
                Text = PlacedText.Shown(bytes);
                // Drawn once, here: the header's count and the zip's line read the same drawing the body shows.
                Drawn = Markdown ? MarkdownText.DrawFile(Text, Placed) : null;
                Images = Drawn is { } drawing ? PlacedText.ImagesNamed(drawing.Images, _conversationFiles) : [];
            }
            else if (read.Value is { TooLarge: true })
            {
                TooLarge = true;
            }
            else
            {
                // A refusal's detail is the broker's words, drawn neutralised as other broker text is.
                Problem = read.Problem ?? (read.Value?.Refusal?.Detail is { Length: > 0 } detail ? HistoryText.Neutralised(detail) : null)
                    ?? "The broker would not read that file.";
            }
        }

        // Contained: a location that cannot be described costs the Open button, never the file.
        var located = await BrokerDirectory.ReadAsync(
            () => target.Broker.DescribeFileLocationAsync(Id, Placement.Name.Value, token))
            .ConfigureAwait(false);

        OnThisMachine = located.Value?.Location is { } location && Launcher.IsOnThisMachine(location);

        return true;
    }

    private FileStreamResult Attachment(Stream bytes, string type, string name)
    {
        var headers = Response.Headers;
        headers.ContentSecurityPolicy = MediaModel.ImagePolicy;
        headers.XContentTypeOptions = "nosniff";
        headers.CacheControl = "private, no-store";

        // FileDownloadName makes the disposition an attachment, with the name both plainly and encoded.
        return File(bytes, type, name);
    }

    /// <summary>The launcher: the one the host registered, which a test replaces, or the real one.</summary>
    private LocalLauncher Launcher =>
        HttpContext.RequestServices.GetService(typeof(LocalLauncher)) as LocalLauncher ?? LocalLauncher.ForThisMachine;
}
