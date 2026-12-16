using System.IO.Compression;
using System.Net;
using System.Text.RegularExpressions;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>
/// That a placed <c>.md</c> or <c>.txt</c> file is shown in its conversation as markup the console made, never served as a
/// document, and that its downloads are attachments (SPEC.md §9.5, the third recorded reduction).
/// </summary>
/// <remarks>
/// Each refusal is checked by what was not read or served as well as by its status, because the control is what does not
/// reach the browser.
/// </remarks>
[Integration]
public sealed class PlacedTextInTheConversationTests : IDisposable
{
    private const string Conversation = "pricing";

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52];

    private static readonly byte[] Page = "<html><script>alert(1)</script></html>"u8.ToArray();

    private static readonly byte[] Notes = System.Text.Encoding.UTF8.GetBytes(
        "# Release notes\n\n" +
        "![The flow](flow.png)\n\n" +
        "![Again](./flow.png)\n\n" +
        "![Badge](https://ci.example.com/badge.svg)\n\n" +
        "![Tracker](//tracker.example.com/pixel.png)\n\n" +
        "![Up a folder](../flow.png)\n\n" +
        "![In a folder](img/flow.png)\n\n" +
        "![Elsewhere](other.png)\n\n" +
        "![Missing](gone.png)\n\n" +
        "![Fake](fake.png)\n\n" +
        "<script>alert(1)</script>\n");

    private static readonly byte[] Code = System.Text.Encoding.UTF8.GetBytes(
        "using System;\r\n<script>alert('x')</script>\n\tindented\u0007bell‮turned\u001B[31m\n");

    private readonly FilesConsole _console = new();

    public PlacedTextInTheConversationTests()
    {
        Add("flow.png", Png, "2026-09-14T09:00:00Z");
        Add("fake.png", Page, "2026-09-14T09:01:00Z");
        Add("notes.md", Notes, "2026-09-14T10:00:00Z");
        Add("Snapshot.cs.txt", Code, "2026-09-14T11:00:00Z");
        Add("other.png", Png, "2026-09-14T09:00:00Z", conversation: "elsewhere");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _console.Dispose();

    private void Add(string name, byte[] bytes, string placed, long? size = null, string conversation = Conversation)
    {
        _console.Broker.Files.Add(new Wire.SharedFileView
        {
            ConversationId = conversation,
            Folder = conversation,
            Name = name,
            SizeBytes = size ?? bytes.Length,
            Sha256 = ContentHash.Of(bytes).Value,
            PlacedBy = "billing@alpha",
            PlacedUtc = placed,
        });
        _console.Broker.Contents[name] = bytes;
    }

    private static Uri Document(string name, byte[] bytes, string? handler = null) => new(
        $"/Conversations/Document?{(handler is null ? string.Empty : $"handler={handler}&")}project={FilesConsole.Project}&id={Conversation}&name={name}&sha={ContentHash.Of(bytes).Value}",
        UriKind.Relative);

    [Fact]
    public async Task A_markdown_file_shows_its_conversations_images_from_the_image_route_and_fetches_nothing_else()
    {
        using var client = _console.CreateClient();

        var body = await client.GetStringAsync(Document("notes.md", Notes, "Body"), Ct);

        // The placed sibling, twice named, is drawn from the console's image route under its hash.
        var sources = Regex.Matches(body, "<img[^>]*\\ssrc=\"(?<src>[^\"]*)\"", RegexOptions.None, TimeSpan.FromSeconds(1))
            .Select(m => WebUtility.HtmlDecode(m.Groups["src"].Value))
            .ToList();

        // flow.png twice, and fake.png, which is placed here: the route checks its bytes when the browser asks.
        Assert.Equal(3, sources.Count);
        Assert.All(sources, src => Assert.StartsWith("/Conversations/Media?", src, StringComparison.Ordinal));
        Assert.Equal(2, sources.Count(src => src.Contains("name=flow.png", StringComparison.Ordinal)));
        Assert.Single(sources, src => src.Contains("name=fake.png", StringComparison.Ordinal));
        Assert.All(sources, src => Assert.Contains("handler=Image", src, StringComparison.Ordinal));

        // No address off this console anywhere, as a source or a link.
        Assert.DoesNotMatch(new Regex("(src|href)=\"(https?:)?//", RegexOptions.None, TimeSpan.FromSeconds(1)), body);

        // A remote image, a path with a folder and one up a folder are notes that show the reference as words.
        Assert.Contains("not loaded: not a file in this conversation</span><code>https://ci.example.com/badge.svg</code>", body, StringComparison.Ordinal);
        Assert.Contains("<code>//tracker.example.com/pixel.png</code>", body, StringComparison.Ordinal);
        Assert.Contains("<code>../flow.png</code>", body, StringComparison.Ordinal);
        Assert.Contains("<code>img/flow.png</code>", body, StringComparison.Ordinal);

        // Another conversation's image, and a name nobody placed, are not in this conversation.
        Assert.Contains("other.png isn't in this conversation", body, StringComparison.Ordinal);
        Assert.Contains("gone.png isn't in this conversation", body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=other.png", body, StringComparison.Ordinal);

        // Raw HTML stays words.
        Assert.DoesNotContain("<script>alert", body, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", body, StringComparison.Ordinal);

        // It is a fragment, with the viewer's close, and says how many images it shows.
        Assert.DoesNotContain("<html", body, StringComparison.Ordinal);
        Assert.Contains("<form method=\"dialog\">", body, StringComparison.Ordinal);
        Assert.Contains("2 images", body, StringComparison.Ordinal);

        // No image was read to draw it: the browser asks the image route, which checks the bytes.
        Assert.DoesNotContain(_console.Broker.Read, r => r.Name.EndsWith(".png", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_text_file_is_drawn_as_encoded_lines_with_every_control_character_a_space()
    {
        using var client = _console.CreateClient();

        var body = await client.GetStringAsync(Document("Snapshot.cs.txt", Code, "Body"), Ct);

        Assert.Contains("<span class=\"ln\">using System;</span>", body, StringComparison.Ordinal);
        Assert.Contains("<span class=\"ln\">&lt;script&gt;alert(&#x27;x&#x27;)&lt;/script&gt;</span>", body, StringComparison.Ordinal);
        Assert.Contains("<span class=\"ln\">&#x9;indented bell turned [31m</span>", body, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>alert", body, StringComparison.Ordinal);
        Assert.DoesNotContain('\u0007', body);
        Assert.DoesNotContain('‮', body);
        Assert.DoesNotContain('\u001B', body);
        Assert.DoesNotContain('\r', body.Split("<pre>")[1].Split("</pre>")[0]);
    }

    [Fact]
    public async Task A_file_over_the_limit_is_not_read_to_be_shown_and_offers_its_download_and_at_the_computer_opening_it()
    {
        var big = "a line\n"u8.ToArray();
        Add("trace.txt", big, "2026-09-14T12:00:00Z", size: Parley.Web.PlacedText.ShownLimitBytes + 1);

        using var client = _console.CreateClient();

        var body = await client.GetStringAsync(Document("trace.txt", big, "Body"), Ct);

        Assert.Contains("Too large to show here", body, StringComparison.Ordinal);
        Assert.DoesNotContain("a line", body, StringComparison.Ordinal);
        Assert.DoesNotContain("fv-copy", body, StringComparison.Ordinal);
        Assert.Contains("handler=Download", body, StringComparison.Ordinal);
        Assert.DoesNotContain(_console.Broker.Read, r => r.Name == "trace.txt");

        // At the computer, opening it in its own app is the way out, as Files' Open was before it showed files (feature 061).
        Assert.Contains("Open on this computer", body, StringComparison.Ordinal);

        using var away = _console.CreateClient();
        away.DefaultRequestHeaders.Add("X-Forwarded-For", "100.64.0.7");
        Assert.DoesNotContain("Open on this computer", await away.GetStringAsync(Document("trace.txt", big, "Body"), Ct), StringComparison.Ordinal);

        // The tile says so too, and the transcript did not read it for a preview.
        var media = await client.GetStringAsync(new Uri($"/Conversations/Media?project={FilesConsole.Project}&id={Conversation}", UriKind.Relative), Ct);

        Assert.Contains("Text · 1 MiB · too large to show here", WebUtility.HtmlDecode(media), StringComparison.Ordinal);
        Assert.DoesNotContain(_console.Broker.Read, r => r.Name == "trace.txt");
    }

    [Theory]
    [InlineData("flow.png")]
    [InlineData("fake.png")]
    public async Task A_name_that_is_not_a_text_files_is_refused_and_never_read(string name)
    {
        var bytes = _console.Broker.Contents[name];

        using var client = _console.CreateClient();

        foreach (var handler in new string?[] { null, "Body", "Download", "Zip" })
        {
            using var response = await client.GetAsync(Document(name, bytes, handler), Ct);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        Assert.DoesNotContain(_console.Broker.Read, r => r.Name == name);
    }

    [Fact]
    public async Task A_stale_hash_and_another_conversations_file_are_not_found()
    {
        using var client = _console.CreateClient();

        using var stale = await client.GetAsync(Document("notes.md", "older"u8.ToArray(), "Body"), Ct);
        using var elsewhere = await client.GetAsync(new Uri(
            $"/Conversations/Document?handler=Download&project={FilesConsole.Project}&id=elsewhere&name=notes.md&sha={ContentHash.Of(Notes).Value}",
            UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.NotFound, stale.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, elsewhere.StatusCode);
    }

    [Fact]
    public async Task A_download_is_an_attachment_typed_as_text_that_nothing_can_sniff_or_run()
    {
        using var client = _console.CreateClient();

        using var response = await client.GetAsync(Document("Snapshot.cs.txt", Code, "Download"), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Code, await response.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("utf-8", response.Content.Headers.ContentType?.CharSet);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("Snapshot.cs.txt", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));

        var policy = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("default-src 'none'", policy, StringComparison.Ordinal);
        Assert.Contains("sandbox", policy, StringComparison.Ordinal);

        using var markdown = await client.GetAsync(Document("notes.md", Notes, "Download"), Ct);

        Assert.Equal("text/markdown", markdown.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", markdown.Content.Headers.ContentDisposition?.DispositionType);
    }

    [Fact]
    public async Task The_zip_holds_exactly_the_file_and_the_images_it_names_that_its_conversation_holds()
    {
        using var client = _console.CreateClient();

        using var response = await client.GetAsync(Document("notes.md", Notes, "Zip"), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));

        await using var stream = await response.Content.ReadAsStreamAsync(Ct);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);

        // flow.png once though named twice; fake.png is named and placed but its bytes are not a PNG, so it is left out;
        // other.png is another conversation's.
        Assert.Equal(["notes.md", "flow.png"], zip.Entries.Select(e => e.FullName));

        using var image = new MemoryStream();
        await using (var entry = zip.GetEntry("flow.png")!.Open())
        {
            await entry.CopyToAsync(image, Ct);
        }

        Assert.Equal(Png, image.ToArray());
        Assert.DoesNotContain(_console.Broker.Read, r => r.Name == "other.png");
    }

    [Theory]
    [InlineData("../escape.png")]
    [InlineData("..\\escape.png")]
    [InlineData("folder/escape.png")]
    [InlineData("C:escape.png")]
    [InlineData("..")]
    [InlineData("")]
    public void A_zip_entry_cannot_name_a_place_outside_its_folder(string name)
    {
        Assert.False(Parley.Web.PlacedText.SafeEntryName(name));
        using var written = new MemoryStream();
        using var zip = new ZipArchive(written, ZipArchiveMode.Create);

        Assert.Throws<ArgumentException>(() => Parley.Web.PlacedText.AddEntry(zip, name, [1]));
    }

    [Fact]
    public async Task A_tile_opens_the_viewer_and_without_script_is_a_link_to_the_files_own_page()
    {
        using var client = _console.CreateClient();

        var media = await client.GetStringAsync(new Uri($"/Conversations/Media?project={FilesConsole.Project}&id={Conversation}", UriKind.Relative), Ct);
        var tile = Regex.Matches(media, "<a class=\"ft\".*?</a>", RegexOptions.Singleline, TimeSpan.FromSeconds(1))
            .Select(m => m.Value)
            .Single(t => t.Contains("name=notes.md", StringComparison.Ordinal));

        Assert.Contains("href=\"/Conversations/Document?", tile, StringComparison.Ordinal);
        Assert.Matches(new Regex("data-body=\"/Conversations/Document\\?[^\"]*handler=Body\"", RegexOptions.None, TimeSpan.FromSeconds(1)), tile);

        // The first line of the file, and the images it names that this conversation holds (flow.png and fake.png by name).
        var said = WebUtility.HtmlDecode(tile);

        Assert.Contains("Markdown · ", said, StringComparison.Ordinal);
        Assert.Contains(" · 2 images", said, StringComparison.Ordinal);
        // Image lines leave no trace in the preview; the raw HTML line is words, encoded.
        Assert.Contains("<span class=\"ft-preview\">Release notes · <script>alert(1)</script></span>", said, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", tile, StringComparison.Ordinal);

        // The page of its own shows the same, as a whole page.
        var page = await client.GetStringAsync(Document("notes.md", Notes), Ct);

        Assert.Contains("<html", page, StringComparison.Ordinal);
        Assert.Contains("class=\"fv fv-page\"", page, StringComparison.Ordinal);
        Assert.Contains("<h1>Release notes</h1>", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Open_on_this_computer_is_offered_only_to_a_browser_on_this_machine()
    {
        // Feature 061: it opens on the console's machine, so it is offered where the browser is there, wherever the broker is.
        using var away = _console.CreateClient();
        away.DefaultRequestHeaders.Add("X-Forwarded-For", "100.64.0.7");

        var there = await away.GetStringAsync(Document("notes.md", Notes, "Body"), Ct);

        Assert.DoesNotContain("Open on this computer", there, StringComparison.Ordinal);
        Assert.Contains("Download", there, StringComparison.Ordinal);

        using var client = _console.CreateClient();

        var here = await client.GetStringAsync(Document("notes.md", Notes, "Body"), Ct);

        Assert.Contains("Open on this computer", here, StringComparison.Ordinal);
        Assert.Matches(new Regex("<form method=\"post\"[^>]*action=\"/Projects/Files\\?[^\"]*handler=Open", RegexOptions.None, TimeSpan.FromSeconds(1)), here);
        Assert.Contains("__RequestVerificationToken", here, StringComparison.Ordinal);
    }

    [Fact]
    public void The_viewers_close_on_a_tap_that_began_and_ended_on_the_backdrop()
    {
        var viewer = File.ReadAllText(RepositoryPath("src/Parley.Web/Pages/Conversations/_Viewer.cshtml"));
        var code = ScriptSource.Code(viewer, "closesOnTheBackdrop");

        // On the dialog itself and outside its box, at the press and at the click: a tap on the box's own padding beside a
        // narrow image lands on the dialog too, and must not close it.
        Assert.Contains("return e.clientX < box.left || e.clientX > box.right || e.clientY < box.top || e.clientY > box.bottom;", code, StringComparison.Ordinal);
        Assert.Contains("pressedOutside = e.target === dialog && outsideTheBox(dialog, e);", code, StringComparison.Ordinal);
        Assert.Contains("if (pressedOutside && e.target === dialog && outsideTheBox(dialog, e)) { dialog.close(); }", code, StringComparison.Ordinal);
        Assert.Contains("closesOnTheBackdrop(viewer);", code, StringComparison.Ordinal);
        Assert.Contains("closesOnTheBackdrop(files);", code, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_named_image_over_the_inline_limit_is_offered_by_name_rather_than_said_to_be_missing()
    {
        var big = new byte[Png.Length];
        Png.CopyTo(big, 0);
        big[^1] = 0x53;
        Add("huge.png", big, "2026-09-14T08:00:00Z", size: Parley.Client.Files.Placements.InlineLimitBytes + 5L * 1024 * 1024);
        var notes = "# Big\n\n![The huge one](huge.png)\n"u8.ToArray();
        Add("big.md", notes, "2026-09-14T12:00:00Z");

        using var client = _console.CreateClient();

        var body = await client.GetStringAsync(Document("big.md", notes, "Body"), Ct);

        Assert.Contains("huge.png is 25 MiB, larger than is shown here.", body, StringComparison.Ordinal);
        Assert.Matches(new Regex("<a href=\"/Conversations/Media\\?[^\"]*name=huge.png[^\"]*large=[Tt]rue[^\"]*\" target=\"_blank\" rel=\"noopener\">Show it</a>", RegexOptions.None, TimeSpan.FromSeconds(1)), body);
        Assert.DoesNotContain("<img", body, StringComparison.Ordinal);
        Assert.DoesNotContain("isn't in this conversation", body, StringComparison.Ordinal);

        // Not shown, so neither counted nor zipped: the zip is the file and the images it shows (SPEC.md §9.5).
        var huge = new SharedFile(
            Conversation, Conversation, SharedFileName.Create("huge.png"), Parley.Client.Files.Placements.InlineLimitBytes + 1,
            ContentHash.Of(big), null, DateTimeOffset.UnixEpoch);
        Assert.Empty(Parley.Web.PlacedText.ImagesNamed(["huge.png"], [huge]));
        Assert.Single(Parley.Web.PlacedText.ImagesNamed(["huge.png"], [huge with { SizeBytes = Parley.Client.Files.Placements.InlineLimitBytes }]));

        using var response = await client.GetAsync(Document("big.md", notes, "Zip"), Ct);
        await using var stream = await response.Content.ReadAsStreamAsync(Ct);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);

        Assert.Equal(["big.md"], zip.Entries.Select(e => e.FullName));
        Assert.DoesNotContain(_console.Broker.Read, r => r.Name == "huge.png");
    }

    [Fact]
    public async Task A_refused_file_is_asked_for_once_and_a_draw_tries_at_most_its_share_of_files()
    {
        // A text file the broker refuses (no bytes for it), and more readable ones than a draw tries.
        _console.Broker.Files.Add(new Wire.SharedFileView
        {
            ConversationId = Conversation, Folder = Conversation, Name = "held.md", SizeBytes = 10,
            Sha256 = ContentHash.Of("held"u8.ToArray()).Value, PlacedBy = "billing@alpha", PlacedUtc = "2026-09-14T13:00:00Z",
        });

        for (var i = 0; i < 6; i++)
        {
            Add($"extra{i}.txt", System.Text.Encoding.UTF8.GetBytes($"line {i}\n"),$"2026-09-14T14:0{i}:00Z");
        }

        using var client = _console.CreateClient();
        var media = new Uri($"/Conversations/Media?project={FilesConsole.Project}&id={Conversation}", UriKind.Relative);

        int TextReads() => _console.Broker.Read.Count(r => Parley.Web.PlacedText.IsText(r.Name));

        await client.GetStringAsync(media, Ct);
        Assert.Equal(Parley.Web.TextGlimpses.ReadsPerDraw, TextReads());

        // Every draw after tries only files not yet answered, so all nine are answered within three, each read once.
        await client.GetStringAsync(media, Ct);
        await client.GetStringAsync(media, Ct);
        await client.GetStringAsync(media, Ct);

        Assert.Equal(9, TextReads());
        Assert.Single(_console.Broker.Read, r => r.Name == "held.md");
        Assert.All(
            _console.Broker.Read.Where(r => Parley.Web.PlacedText.IsText(r.Name)).GroupBy(r => r.Name),
            group => Assert.Single(group));
    }

    [Fact]
    public async Task Files_refused_as_changed_at_every_read_never_hold_back_a_file_never_asked()
    {
        // Review gate round 2 on #129: a Changed answer is not kept, but it took one of the draw's reads, so four such files
        // listed first took every read of every draw and the file after them was never asked.
        for (var i = 0; i < Parley.Web.TextGlimpses.ReadsPerDraw; i++)
        {
            Add($"busy{i}.txt", System.Text.Encoding.UTF8.GetBytes($"busy {i}\n"), $"2026-09-14T14:0{i}:00Z");
            _console.Broker.ChangedOnEveryRead.Add($"busy{i}.txt");
        }

        Add("plain.txt", "the line that shows\n"u8.ToArray(), "2026-09-14T13:00:00Z");

        using var client = _console.CreateClient();
        var media = new Uri($"/Conversations/Media?project={FilesConsole.Project}&id={Conversation}", UriKind.Relative);

        var body = string.Empty;

        for (var draw = 0; draw < 3 && !body.Contains("the line that shows", StringComparison.Ordinal); draw++)
        {
            body = await client.GetStringAsync(media, Ct);
        }

        Assert.Contains("the line that shows", body, StringComparison.Ordinal);
        Assert.Single(_console.Broker.Read, r => r.Name == "plain.txt");

        // And the busy files, each asked once, wait before they are asked again.
        await client.GetStringAsync(media, Ct);
        Assert.All(Enumerable.Range(0, Parley.Web.TextGlimpses.ReadsPerDraw), i => Assert.Single(_console.Broker.Read, r => r.Name == $"busy{i}.txt"));
    }

    [Fact]
    public async Task A_text_file_of_only_line_breaks_is_one_block_and_a_bounded_body()
    {
        // Gate round 5 on #129: a line was an element of its own, so 1 MiB of line breaks drew 31 MB.
        var breaks = new byte[(int)Parley.Web.PlacedText.ShownLimitBytes];
        Array.Fill(breaks, (byte)'\n');
        Add("breaks.txt", breaks, "2026-09-14T15:00:00Z");

        using var client = _console.CreateClient();

        var body = await client.GetStringAsync(Document("breaks.txt", breaks, "Body"), Ct);

        Assert.True(body.Length < 3 * 1024 * 1024, $"the body is {body.Length} characters");
        Assert.DoesNotContain("class=\"ln\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("<textarea", body, StringComparison.Ordinal);
        Assert.Contains("Numbered up to 5,000 lines; this file has 1,048,576.", body, StringComparison.Ordinal);
        Assert.Contains("<pre class=\"fv-plain\"><code>", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_text_file_within_the_line_bound_keeps_its_numbered_lines()
    {
        var text = System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(1, 3_000).Select(i => $"line {i}\n")));
        Add("long.txt", text, "2026-09-14T15:00:00Z");

        using var client = _console.CreateClient();

        var body = await client.GetStringAsync(Document("long.txt", text, "Body"), Ct);

        Assert.Equal(3_000, Regex.Matches(body, "<span class=\"ln\">", RegexOptions.None, TimeSpan.FromSeconds(5)).Count);
        Assert.Contains("<span class=\"ln\">line 3000</span>", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Numbered up to", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_empty_line_and_a_final_line_break_are_marked_so_copy_gives_them_back()
    {
        // Gate round 6 on #129: Copy text took any line of one space for an empty one, and lost a final line break.
        var text = "one\n\n \nlast\n"u8.ToArray();
        Add("gaps.txt", text, "2026-09-14T15:00:00Z");

        using var client = _console.CreateClient();

        var body = await client.GetStringAsync(Document("gaps.txt", text, "Body"), Ct);

        Assert.Contains(
            "<pre><code class=\"final-break\"><span class=\"ln\">one</span><span class=\"ln\" data-empty> </span><span class=\"ln\"> </span><span class=\"ln\">last</span></code></pre>",
            body,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("flow.png")]
    [InlineData("miss.png")]
    public async Task A_markdown_file_of_thousands_of_short_image_references_is_a_bounded_body(string target)
    {
        var notes = System.Text.Encoding.UTF8.GetBytes($"[r]: {target}\n\n" + string.Concat(Enumerable.Repeat("![r]", 15_000)));
        Add("many.md", notes, "2026-09-14T15:00:00Z");

        using var client = _console.CreateClient();

        var body = await client.GetStringAsync(Document("many.md", notes, "Body"), Ct);

        Assert.True(body.Length < 512 * 1024, $"the body is {body.Length} characters");
        Assert.Contains("This file shows its first 64 images", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_tile_the_header_and_the_zip_count_the_images_the_drawing_shows(bool overTheCap)
    {
        // Gate round 6 on #129: the count and the zip came from a second walk of the parse, which named an image inside
        // another image's words that is never drawn, and named every image of a file shown as written for its markup.
        Add("nested.png", Png, "2026-09-14T09:02:00Z");
        var words = "![outer ![inner](nested.png)](flow.png)\n\n";
        var notes = System.Text.Encoding.UTF8.GetBytes(
            overTheCap ? words + string.Concat(Enumerable.Repeat(new string('>', 10) + "a\n\n", 4_900)) : words + "Plain words.\n");
        Add("nest.md", notes, "2026-09-14T16:00:00Z");

        using var client = _console.CreateClient();

        var body = await client.GetStringAsync(Document("nest.md", notes, "Body"), Ct);

        using var response = await client.GetAsync(Document("nest.md", notes, "Zip"), Ct);
        await using var stream = await response.Content.ReadAsStreamAsync(Ct);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);

        var media = new Uri($"/Conversations/Media?project={FilesConsole.Project}&id={Conversation}", UriKind.Relative);
        var page = string.Empty;

        for (var draw = 0; draw < 3; draw++)
        {
            page = await client.GetStringAsync(media, Ct);
        }

        var tile = Regex.Match(
            page, "<span class=\"ft-name\">nest.md</span>\\s*<span class=\"ft-detail\">([^<]*)</span>", RegexOptions.None, TimeSpan.FromSeconds(5));
        Assert.True(tile.Success, "no tile for nest.md");
        Assert.DoesNotContain("inner", body.Split("fv-body")[0], StringComparison.Ordinal);
        Assert.DoesNotContain("nested.png", zip.Entries.Select(e => e.FullName));

        if (overTheCap)
        {
            Assert.Contains("Too large to format, so shown as written.", body, StringComparison.Ordinal);
            Assert.DoesNotContain(" image", body.Split("fv-body")[0], StringComparison.Ordinal);
            Assert.Equal(["nest.md"], zip.Entries.Select(e => e.FullName));
            Assert.DoesNotContain("image", tile.Groups[1].Value, StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain("nested.png", body, StringComparison.Ordinal);
            Assert.Contains("<span class=\"nw\">1 image</span>", body, StringComparison.Ordinal);
            Assert.Equal(["nest.md", "flow.png"], zip.Entries.Select(e => e.FullName));
            Assert.EndsWith(" 1 image", tile.Groups[1].Value, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(_console.Broker.Read, r => r.Name == "nested.png");
    }

    [Fact]
    public async Task A_tile_counts_an_image_placed_after_its_file_was_first_read()
    {
        // Which images a file shows depends on the images its conversation holds, so its tile is read again when one is placed.
        var notes = "![Later](later.png)\n"u8.ToArray();
        Add("later.md", notes, "2026-09-14T16:00:00Z");

        using var client = _console.CreateClient();
        var media = new Uri($"/Conversations/Media?project={FilesConsole.Project}&id={Conversation}", UriKind.Relative);

        string Detail(string page) => Regex.Match(
            page, "<span class=\"ft-name\">later.md</span>\\s*<span class=\"ft-detail\">([^<]*)</span>", RegexOptions.None, TimeSpan.FromSeconds(5)).Groups[1].Value;

        await client.GetStringAsync(media, Ct);
        var before = Detail(await client.GetStringAsync(media, Ct));

        Add("later.png", Png, "2026-09-14T16:01:00Z");
        await client.GetStringAsync(media, Ct);
        var after = Detail(await client.GetStringAsync(media, Ct));

        Assert.DoesNotContain("image", before, StringComparison.Ordinal);
        Assert.EndsWith(" 1 image", after, StringComparison.Ordinal);
    }

    private static string RepositoryPath(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Parley.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);

        return Path.Combine(directory!.FullName, relative);
    }
}
