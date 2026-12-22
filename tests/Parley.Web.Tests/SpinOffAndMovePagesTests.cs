using System.Net;
using System.Text.RegularExpressions;
using Parley.Client.Rendering;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>That the web console's two new pages do what they describe, and only on a POST (SPEC.md §5.0).</summary>
[Integration]
public sealed class SpinOffAndMovePagesTests
{
    private const string Orders = "orders@test";
    private const string Billing = "billing@test";
    private const string Project = TranscriptConsole.Project;

    private const string Alert = "class=\"unreachable\" role=\"alert\"";

    private const string EmptyBox = """<textarea data-composer id="says" name="Says"[^>]*>\s*</textarea>""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Uri At(string path) => new(path, UriKind.Relative);

    private static string Spin(string more = "") => $"/Conversations/SpinOff?project={Project}&id=shared{more}";

    private static string Move(string more = "") => $"/Conversations/Move?project={Project}&id=shared{more}";

    private static TranscriptConsole Console()
    {
        var console = new TranscriptConsole();

        console.Broker.Request(1, Orders, Billing, "The disk is <b>full</b>.\nFix it.");
        console.Broker.Request(2, Billing, Orders, "Which disk?");
        console.Broker.Registry.Add(new Wire.RegistryRow { Name = Orders });
        console.Broker.Registry.Add(new Wire.RegistryRow { Name = Billing });

        return console;
    }

    private static string Token(string html) => WebUtility.HtmlDecode(Regex.Match(
        html, """name="__RequestVerificationToken"[^>]*value="([^"]+)""", RegexOptions.None, TimeSpan.FromSeconds(2)).Groups[1].Value);

    private static async Task<(HttpResponseMessage Response, string Body)> PostAsync(
        HttpClient client, string path, params (string Name, string Value)[] fields)
    {
        var form = await client.GetStringAsync(At(path), Ct);
        var content = new FormUrlEncodedContent(
            [new("__RequestVerificationToken", Token(form)), .. fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value))]);
        var response = await client.PostAsync(At(path), content, Ct);

        return (response, await response.Content.ReadAsStringAsync(Ct));
    }

    private static HttpClient NoRedirects(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> console) =>
        console.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [Fact]
    public async Task A_spin_off_opens_with_the_message_quoted_only_its_author_ticked_and_nothing_done()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At(Spin("&from=1")), Ct);

        Assert.Contains("orders@test said in shared:", page, StringComparison.Ordinal);
        Assert.Contains("&gt; The disk is &lt;b&gt;full&lt;/b&gt;.", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>full", page, StringComparison.Ordinal);
        Assert.Matches("""name="Targets" value="orders@test" checked""", page);
        Assert.DoesNotMatch("""name="Targets" value="billing@test" checked""", page);
        Assert.Empty(console.Broker.SpinOffs);
    }

    [Fact]
    public async Task A_link_cannot_fill_the_box_or_tick_anybody()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At(Spin("&from=1&Says=evil-words&Targets=billing@test&Name=evil-name")), Ct);

        Assert.DoesNotContain("evil-words", page, StringComparison.Ordinal);
        Assert.DoesNotContain("evil-name", page, StringComparison.Ordinal);
        Assert.DoesNotMatch("""name="Targets" value="billing@test" checked""", page);

        // With no message to start from, nothing overwrites what the link tried to fill.
        var plain = await client.GetStringAsync(At(Spin("&Says=evil-words&Targets=billing@test&Name=evil-name")), Ct);

        Assert.DoesNotContain("evil-words", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("evil-name", plain, StringComparison.Ordinal);
        Assert.DoesNotMatch("""name="Targets" value="billing@test" checked""", plain);
    }

    [Fact]
    public async Task The_other_conversations_list_takes_no_seat_where_one_could_be_taken()
    {
        using var console = Seated();
        using var client = console.CreateClient();

        using var response = await client.GetAsync(At($"/Conversations/Detail?project={RoadmapConsole.Project}&id=shared&handler=WaitingElsewhere"), Ct);

        Assert.True(response.IsSuccessStatusCode);
        Assert.NotEmpty(console.Broker.Paths);
        Assert.All(console.Broker.Paths, path => Assert.StartsWith("/parley.v1.Operators/", path, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_moves_entry_in_the_bell_leads_to_where_it_went()
    {
        using var console = Console();
        using var client = NoRedirects(console);

        _ = await PostAsync(client, Move("&x=1"), ("Exchanges", "1"), ("Where", "new"), ("NewName", "disk-cleanup"));

        var told = await client.GetStringAsync(At("/Notifications"), Ct);

        Assert.Contains("id=disk-cleanup", told, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_spin_off_says_why_when_the_person_cannot_be_seated()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var (_, body) = await PostAsync(client, Spin(), Spinning(Orders));

        Assert.Matches("role=\"alert\">Nothing was sent: [^<]+<", body);
    }

    [Fact]
    public async Task Each_moves_note_on_the_page_is_where_its_entries_were_whichever_came_first()
    {
        using var console = Console();

        console.Broker.Request(5, Orders, Billing, "A third.");
        console.Broker.Moves.Add(new Wire.MoveRecord
        {
            Id = 1, Source = "shared", Destination = "tax-questions", MovedBy = "human-user@alpha", MovedUtc = "2026-09-16T10:00:00Z", FirstMessage = 4, Messages = 1, Exchanges = { 4 },
        });
        console.Broker.Moves.Add(new Wire.MoveRecord
        {
            Id = 2, Source = "shared", Destination = "stock-questions", MovedBy = "human-user@alpha", MovedUtc = "2026-09-16T10:01:00Z", FirstMessage = 2, Messages = 1, Exchanges = { 3 },
        });
        console.Broker.Messages[1].Id = 3;
        console.Broker.Messages[1].ExchangeId = 3;
        console.Broker.Exchanges[1].ExchangeId = 3;

        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At($"/Conversations/Detail?project={Project}&id=shared"), Ct);
        var one = page.IndexOf("id=\"m1\"", StringComparison.Ordinal);
        var three = page.IndexOf("id=\"m3\"", StringComparison.Ordinal);
        var five = page.IndexOf("id=\"m5\"", StringComparison.Ordinal);

        Assert.InRange(page.IndexOf("moved from here to stock-questions", StringComparison.Ordinal), one, three);
        Assert.InRange(page.IndexOf("moved from here to tax-questions", StringComparison.Ordinal), three, five);
    }

    [Fact]
    public async Task A_destroyed_conversations_panel_offers_nobody_to_write_to()
    {
        using var console = Console();
        console.Broker.Gone = new Wire.DestroyedConversation { ConversationId = "shared", DestroyedUtc = "2026-09-16T11:00:00Z", Messages = 2 };
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = Orders, WaitedOn = "human-user@alpha", ExchangeId = 1 });
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At($"/Conversations/Detail?project={Project}&id=shared"), Ct);

        Assert.DoesNotContain("class=\"waiting-on-you\"", page, StringComparison.Ordinal);
        Assert.DoesNotMatch("<input[^>]*name=\"Targets\"", page);
    }

    [Fact]
    public async Task A_link_cannot_choose_where_a_move_goes()
    {
        using var console = Console();
        console.Broker.AlsoListed.Add(new Wire.ConversationSummary { ConversationId = "other-work" });
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At(Move("&x=1&NewName=evil-name&Existing=other-work&Where=existing")), Ct);

        Assert.DoesNotContain("evil-name", page, StringComparison.Ordinal);
        Assert.DoesNotMatch("""<option value="other-work" selected""", page);
        Assert.DoesNotMatch("""value="existing" checked""", page);
    }

    [Fact]
    public async Task A_tick_carries_the_exchange_and_not_the_message()
    {
        using var console = Console();

        console.Broker.Messages[1].ExchangeId = 77;
        console.Broker.Exchanges[1].ExchangeId = 77;

        using var client = console.CreateClient();

        Assert.Contains("data-exchanges=\"77\"", await client.GetStringAsync(At($"/Conversations/Detail?project={Project}&id=shared"), Ct), StringComparison.Ordinal);

        var pick = await client.GetStringAsync(At(Move()), Ct);

        Assert.Contains("name=\"x\" value=\"77\"", pick, StringComparison.Ordinal);

        // With no script Continue is a plain form, and it has to say which conversation it was on.
        Assert.Contains("name=\"id\" value=\"shared\"", pick, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_message_that_is_not_there_opens_an_empty_box_and_says_so()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At(Spin("&from=99")), Ct);

        Assert.Contains("not in this conversation any more", page, StringComparison.Ordinal);
        Assert.DoesNotMatch("""name="Targets" value="[^"]*" checked""", page);
        Assert.Matches(EmptyBox, page);
    }

    [Fact]
    public async Task A_quote_goes_out_under_a_line_saying_what_this_conversation_is_for()
    {
        using var console = Seated();
        using var client = console.CreateClient();

        var (response, _) = await PostAsync(
            client,
            Spin(),
            ("Name", "disk-cleanup"),
            ("Says", "orders@test said in shared:\n> The disk is full.\n"),
            ("Targets", Orders));

        Assert.True(response.IsSuccessStatusCode, response.StatusCode.ToString());

        var ask = System.Text.Json.JsonDocument.Parse(Assert.Single(console.Broker.Requested).PayloadJson).RootElement.GetProperty("ask").GetString()!;

        Assert.StartsWith(
            "Side conversation disk-cleanup has been stood up to discuss the following conversation entry from shared.\n\n",
            ask,
            StringComparison.Ordinal);
        Assert.Contains("> The disk is full.", ask, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_send_that_reached_nobody_leaves_the_box_as_written_with_no_line_added()
    {
        using var console = Seated();
        console.Broker.RefusesRequestsTo.Add(Orders);
        using var client = console.CreateClient();

        var (_, body) = await PostAsync(client, Spin(), Spinning(Orders));

        Assert.DoesNotContain("Side conversation disk-cleanup", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_person_is_told_about_the_line_before_sending()
    {
        using var console = Console();
        using var client = console.CreateClient();

        Assert.Contains(
            Parley.Client.Rendering.Quoting.OpeningIsAdded,
            await client.GetStringAsync(At(Spin("&from=1")), Ct),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_spin_off_with_no_message_opens_empty()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At(Spin()), Ct);

        Assert.DoesNotContain("said in shared", page, StringComparison.Ordinal);
        Assert.Matches(EmptyBox, page);
    }

    [Fact]
    public async Task A_post_that_is_missing_something_sends_nothing_and_keeps_what_was_written()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var (_, body) = await PostAsync(client, Spin(), ("Name", "disk-cleanup"), ("Says", "my own words"));

        Assert.Contains("Nobody was picked", body, StringComparison.Ordinal);
        Assert.Contains("my own words", body, StringComparison.Ordinal);
        Assert.Contains("value=\"disk-cleanup\"", body, StringComparison.Ordinal);
        Assert.Empty(console.Broker.SpinOffs);
    }

    [Fact]
    public async Task Every_message_leads_to_a_spin_off_and_every_conversation_to_a_move()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At($"/Conversations/Detail?project={Project}&id=shared"), Ct);

        Assert.Equal(2, Regex.Matches(page, "class=\"spin-off\"", RegexOptions.None, TimeSpan.FromSeconds(2)).Count);
        Assert.Contains($"<a class=\"spin-off\" target=\"_top\" href=\"/Conversations/SpinOff?project={Project}&amp;id=shared&amp;from=2\"", page, StringComparison.Ordinal);
        Assert.Contains("id=\"move-start\"", page, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Matches(page, "class=\"move-pick\"", RegexOptions.None, TimeSpan.FromSeconds(2)).Count);
    }

    [Fact]
    public async Task The_panel_starts_a_spin_off_from_no_particular_message()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At($"/Conversations/Detail?project={Project}&id=shared"), Ct);

        Assert.Matches("<a class=\"file-button\" target=\"_top\" href=\"/Conversations/SpinOff\\?project=[^\"&]+&amp;id=shared\"", page);
    }

    private static RoadmapConsole Seated()
    {
        var console = new RoadmapConsole();

        console.Broker.Seats = true;
        console.Broker.Registry.Add(new Wire.RegistryRow
        {
            Name = "human-user@" + RoadmapConsole.Project, Adapter = "parley-console", Tier = Wire.AgentTier.Full, Status = Wire.AgentStatus.Active,
        });

        foreach (var agent in new[] { Orders, Billing })
        {
            console.Broker.Registry.Add(new Wire.RegistryRow { Name = agent, Adapter = "mcp", Tier = Wire.AgentTier.Full, Status = Wire.AgentStatus.Active });
        }

        return console;
    }

    private static (string, string)[] Spinning(params string[] to) =>
        [("Name", "disk-cleanup"), ("Says", "my own words"), .. to.Select(agent => ("Targets", agent))];

    [Fact]
    public async Task A_send_links_first_then_sends_and_goes_to_the_new_conversation()
    {
        using var console = Seated();
        using var client = NoRedirects(console);

        var (response, _) = await PostAsync(client, Spin(), Spinning(Orders));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("id=disk-cleanup", response.Headers.Location!.ToString(), StringComparison.Ordinal);

        var link = Assert.Single(console.Broker.SpunOff);

        Assert.Equal(("shared", "disk-cleanup"), (link.Parent, link.Child));

        var sent = Assert.Single(console.Broker.Requested);

        Assert.Equal(("disk-cleanup", Orders), (sent.ConversationId, sent.To));
        Assert.Contains("my own words", sent.PayloadJson, StringComparison.Ordinal);
        Assert.Empty(console.Broker.Abandoned);
    }

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];

    /// <summary>Posts the spin-off form as a browser does with a file in the box: multipart, the file under <c>Attachments</c>.</summary>
    private static async Task<(HttpResponseMessage Response, string Body)> PostWithAFileAsync(
        HttpClient client, string fileName, byte[] bytes, params (string Name, string Value)[] fields)
    {
        var form = await client.GetStringAsync(At(Spin()), Ct);
        using var content = new MultipartFormDataContent
        {
            { new StringContent(Token(form)), "__RequestVerificationToken" },
        };

        foreach (var (name, value) in fields)
        {
            content.Add(new StringContent(value, System.Text.Encoding.UTF8), name);
        }

        var part = new ByteArrayContent(bytes);

        part.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        content.Add(part, "Attachments", fileName);

        var response = await client.PostAsync(At(Spin()), content, Ct);

        return (response, await response.Content.ReadAsStringAsync(Ct));
    }

    private static string AskOf(Wire.OpenRequest sent) =>
        System.Text.Json.JsonDocument.Parse(sent.PayloadJson).RootElement.GetProperty("ask").GetString()!;

    [Fact]
    public async Task A_spin_off_with_a_file_sends_the_words_first_then_places_the_file_there_and_names_it_to_whoever_took_them()
    {
        // The new conversation does not exist until its first Request is sent, so it has nowhere to hold a file: the words
        // go first, then the file is placed in it and a second message names it (SPEC.md §9.5). Billing refused the words,
        // so the files are named to orders alone. Nothing held this: with the files never sent, every test passed.
        using var console = Seated();
        console.Broker.RefusesRequestsTo.Add(Billing);

        var requestedWhenPlaced = -1;

        console.Broker.Placing = (header, bytes) =>
        {
            requestedWhenPlaced = console.Broker.Requested.Count;

            return new Wire.PlaceFileReply
            {
                Outcome = Wire.PlaceOutcome.Placed,
                Rejection = Wire.FileRejection.None,
                ConversationId = header.ConversationId,
                Name = header.Name,
                SizeBytes = bytes.Length,
                Sha256 = Parley.Core.ContentHash.Of(bytes).Value,
            };
        };

        using var client = NoRedirects(console);

        var (response, _) = await PostWithAFileAsync(client, "shot.png", Png, Spinning(Orders, Billing));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("id=disk-cleanup", response.Headers.Location!.ToString(), StringComparison.Ordinal);

        // The file is placed once, in the new conversation, as sent, and only after the words that started it.
        var (header, bytes) = Assert.Single(console.Broker.Placed);

        Assert.Equal(("disk-cleanup", "shot.png"), (header.ConversationId, header.Name));
        Assert.Equal(Png, bytes);
        Assert.Equal(2, requestedWhenPlaced);

        // The words to orders, the words billing refused, then the files, to orders alone.
        Assert.Equal(3, console.Broker.Requested.Count);

        var words = console.Broker.Requested[0];
        var files = console.Broker.Requested[2];

        Assert.Equal(Billing, console.Broker.Requested[1].To);
        Assert.Equal(("disk-cleanup", Orders), (words.ConversationId, words.To));
        Assert.Contains("my own words", AskOf(words), StringComparison.Ordinal);
        Assert.DoesNotContain("shot.png", AskOf(words), StringComparison.Ordinal);

        Assert.Equal(("disk-cleanup", Orders), (files.ConversationId, files.To));
        Assert.Contains($"shot.png (sha256: {Parley.Core.ContentHash.Of(Png).Value})", AskOf(files), StringComparison.Ordinal);
        Assert.Empty(console.Broker.Abandoned);
    }

    [Fact]
    public async Task A_spin_off_nobody_took_places_none_of_its_files_and_says_to_attach_them_again()
    {
        // Every recipient refused, so the conversation was never started and its files had nowhere to go. A browser cannot
        // fill a file field again, so a page that said nothing would send the retry without them.
        using var console = Seated();
        console.Broker.RefusesRequestsTo.Add(Orders);
        using var client = console.CreateClient();

        var (_, body) = await PostWithAFileAsync(client, "shot.png", Png, Spinning(Orders));

        Assert.Empty(console.Broker.Placed);

        // The one Request is the words orders refused: no second message names a file nobody holds.
        Assert.DoesNotContain("shot.png", AskOf(Assert.Single(console.Broker.Requested)), StringComparison.Ordinal);
        Assert.Equal("disk-cleanup", Assert.Single(console.Broker.Abandoned).Child);
        Assert.Matches("role=\"alert\">[^<]*the files you attached were not placed\\. Attach them again when you send\\.", body);
        Assert.Contains("my own words", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_spin_off_nobody_took_with_no_file_says_nothing_about_files()
    {
        using var console = Seated();
        console.Broker.RefusesRequestsTo.Add(Orders);
        using var client = console.CreateClient();

        var (_, body) = await PostAsync(client, Spin(), Spinning(Orders));

        Assert.DoesNotContain("Attach them again", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_spin_off_with_no_file_sends_one_message_and_tells_the_bell_of_nothing_that_failed()
    {
        // With no file there is no second message, and nothing to say about one. Sent anyway, the message naming no file was
        // refused as empty and the bell said, under the agent's name, that nothing was sent, after a send that went.
        using var console = Seated();
        using var client = NoRedirects(console);

        var (response, _) = await PostAsync(client, Spin(), Spinning(Orders));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Single(console.Broker.Requested);
        Assert.Empty(console.Broker.Placed);

        var told = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
            .GetRequiredService<Parley.Web.Notifications.NotificationLog>(console.Services).All();

        Assert.NotEmpty(told);
        Assert.All(told, one => Assert.True(one.Good, one.Text));
    }

    [Fact]
    public async Task A_link_refused_sends_nothing_and_keeps_everything()
    {
        using var console = Seated();
        console.Broker.SpinOffRefusal = "There is already a conversation called disk-cleanup.";
        using var client = console.CreateClient();

        var (_, body) = await PostAsync(client, Spin(), Spinning(Orders));

        Assert.Contains("Nothing was sent: There is already", body, StringComparison.Ordinal);
        Assert.Empty(console.Broker.Requested);
        Assert.Contains("my own words", body, StringComparison.Ordinal);
        Assert.Contains("value=\"disk-cleanup\"", body, StringComparison.Ordinal);
        Assert.Matches($"name=\"Targets\" value=\"{Orders}\" checked", body);
    }

    [Fact]
    public async Task A_send_that_reached_nobody_takes_the_link_back_and_keeps_everything()
    {
        using var console = Seated();
        console.Broker.RefusesRequestsTo.Add(Orders);
        using var client = console.CreateClient();

        var (_, body) = await PostAsync(client, Spin(), Spinning(Orders));

        Assert.Equal("disk-cleanup", Assert.Single(console.Broker.Abandoned).Child);
        Assert.Contains("my own words", body, StringComparison.Ordinal);
        Assert.Matches($"<ul class=\"sent\" role=\"status\">\\s*<li><strong>{Regex.Escape(Orders)}</strong>", body);
        Assert.Contains("value=\"disk-cleanup\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_send_that_reached_anybody_keeps_the_link_and_goes_there_rather_than_offering_a_retry_it_would_refuse()
    {
        using var console = Seated();
        console.Broker.RefusesRequestsTo.Add(Billing);
        using var client = NoRedirects(console);

        var (response, _) = await PostAsync(client, Spin(), Spinning(Orders, Billing));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Empty(console.Broker.Abandoned);

        // The page goes on to the conversation, so the bell is the only place that says who it did not reach.
        var told = await client.GetStringAsync(At("/Notifications"), Ct);

        Assert.Contains(Billing, told, StringComparison.Ordinal);
        Assert.Contains(Orders, told, StringComparison.Ordinal);
        Assert.Contains("not sent", told, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/DescribeRegistry", "")]
    [InlineData("/Export", "&from=1")]
    public async Task A_spin_off_page_says_so_when_what_it_reads_cannot_be_read(string failing, string more)
    {
        using var console = Console();
        console.Broker.FailsOn = failing;
        using var client = console.CreateClient();

        Assert.Contains(Alert, await client.GetStringAsync(At(Spin(more)), Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_move_page_says_so_when_its_preview_cannot_be_read()
    {
        using var console = Console();
        console.Broker.FailsOn = "/PreviewMove";
        using var client = console.CreateClient();

        Assert.Contains(Alert, await client.GetStringAsync(At(Move("&x=1")), Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_note_is_drawn_on_the_page_when_what_moved_was_the_last_of_the_conversation()
    {
        using var console = Console();
        console.Broker.Moves.Add(new Wire.MoveRecord
        {
            Id = 1, Source = "shared", Destination = "disk-cleanup", MovedBy = "human-user@alpha", MovedUtc = "2026-09-16T10:00:00Z", FirstMessage = 9, Messages = 1,
            Exchanges = { 9 },
        });
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At($"/Conversations/Detail?project={Project}&id=shared"), Ct);

        Assert.InRange(page.IndexOf("moved from here to disk-cleanup", StringComparison.Ordinal), page.IndexOf("id=\"m2\"", StringComparison.Ordinal), int.MaxValue);
        Assert.Contains(">Open disk-cleanup</a>", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_send_to_several_goes_together_and_the_page_says_why_it_grew()
    {
        using var console = new TranscriptConsole();
        console.Broker.Request(1, Orders, Billing, "Same words.");
        console.Broker.Request(2, Orders, "inventory@test", "Same words.");
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At(Move("&x=1")), Ct);

        Assert.Contains("name=\"Exchanges\" value=\"1\"", page, StringComparison.Ordinal);
        Assert.Contains("name=\"Exchanges\" value=\"2\"", page, StringComparison.Ordinal);
        Assert.Contains(WebUtility.HtmlEncode(Parley.Client.Rendering.MovePicking.SentTogether), page, StringComparison.Ordinal);
    }

    [Fact]
    public void The_json_export_carries_links_moves_and_settled_pairs()
    {
        var export = new Parley.Core.ConversationExport(
            [],
            [],
            Links: new Parley.Core.ConversationLinks("logging", Parley.Core.ConversationLinkKind.Move, ["child-one"]),
            Moves: [new Parley.Core.MoveRecord(1, "a", "b", "human-user@test", DateTimeOffset.UnixEpoch, 5, 3, [7])],
            SettledElsewhere: [new Parley.Core.SettledElsewhere(3, 4, "other")]);

        var file = System.Text.Encoding.UTF8.GetString(Parley.Web.Pages.Conversations.DetailModel.RawExport("shared", export));

        foreach (var expected in new[] { "logging", "child-one", "destination", "settledElsewhere", "other", "human-user@test", "movedUtc", "firstMessage", "movedBy" })
        {
            Assert.Contains(expected, file, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_move_page_lists_what_goes_and_changes_nothing_until_the_post()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At(Move("&x=1")), Ct);

        Assert.Contains("This will move 1 exchange", page, StringComparison.Ordinal);
        Assert.Contains("is still in progress", page, StringComparison.Ordinal);
        Assert.Contains("name=\"Exchanges\" value=\"1\"", page, StringComparison.Ordinal);
        Assert.Contains("deck.md", page, StringComparison.Ordinal);
        Assert.Contains("You can move them back afterwards, unless shared has closed.", page, StringComparison.Ordinal);
        Assert.Empty(console.Broker.MovesAsked);
    }

    [Fact]
    public async Task With_nothing_picked_it_offers_everything_to_pick_from_and_cannot_move()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At(Move()), Ct);

        Assert.Equal(2, Regex.Matches(page, "name=\"x\"", RegexOptions.None, TimeSpan.FromSeconds(2)).Count);
        Assert.DoesNotContain("method=\"post\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_post_moves_what_it_carried_and_goes_to_the_destination()
    {
        using var console = Console();
        using var client = NoRedirects(console);

        var (response, _) = await PostAsync(client, Move("&x=1"), ("Exchanges", "1"), ("Where", "new"), ("NewName", "disk-cleanup"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("id=disk-cleanup", response.Headers.Location!.ToString(), StringComparison.Ordinal);

        var asked = Assert.Single(console.Broker.MovesAsked);

        Assert.Equal(("shared", "disk-cleanup", true), (asked.Source, asked.Destination, asked.NewConversation));
        Assert.Equal([1L], asked.Exchanges);
    }

    [Fact]
    public async Task What_the_address_picked_does_not_decide_what_a_post_moves()
    {
        using var console = Console();
        using var client = NoRedirects(console);

        _ = await PostAsync(client, Move("&x=1&x=2"), ("Exchanges", "2"), ("Where", "new"), ("NewName", "disk-cleanup"));

        Assert.Equal([2L], Assert.Single(console.Broker.MovesAsked).Exchanges);
    }

    [Fact]
    public async Task A_refusal_says_why_and_keeps_what_was_chosen()
    {
        using var console = Console();
        console.Broker.MoveRefusal = "disk-cleanup is closed, and a closed conversation stays closed.";
        using var client = console.CreateClient();

        var (_, body) = await PostAsync(client, Move("&x=1"), ("Exchanges", "1"), ("Where", "new"), ("NewName", "disk-cleanup"));

        Assert.Contains("Nothing moved:", body, StringComparison.Ordinal);
        Assert.Contains("stays closed", body, StringComparison.Ordinal);
        Assert.Contains("value=\"disk-cleanup\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_destination_named_moves_nothing()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var (_, body) = await PostAsync(client, Move("&x=1"), ("Exchanges", "1"), ("Where", "new"), ("NewName", "  "));

        Assert.Contains("It needs a name", body, StringComparison.Ordinal);
        Assert.Empty(console.Broker.MovesAsked);
    }

    [Fact]
    public async Task The_transcript_says_what_moved_where_the_entries_were_and_the_panel_says_who_is_related()
    {
        using var console = Console();
        console.Broker.Moves.Add(new Wire.MoveRecord
        {
            Id = 1, Source = "shared", Destination = "disk-cleanup", MovedBy = "human-user@alpha", MovedUtc = "2026-09-16T10:00:00Z", FirstMessage = 2, Messages = 3,
            Exchanges = { 7 },
        });
        console.Broker.Parent = "logging";
        console.Broker.Children.Add("child-one");
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At($"/Conversations/Detail?project={Project}&id=shared"), Ct);
        var note = page.IndexOf("moved from here to disk-cleanup", StringComparison.Ordinal);

        Assert.InRange(note, page.IndexOf("id=\"m1\"", StringComparison.Ordinal), page.IndexOf("id=\"m2\"", StringComparison.Ordinal));
        Assert.Contains("Spun off from", page, StringComparison.Ordinal);
        Assert.Contains("id=logging", page, StringComparison.Ordinal);
        Assert.Contains($"<a target=\"_top\" href=\"/Conversations/Detail?project={Project}&amp;id=child-one\">child-one</a>", page, StringComparison.Ordinal);
        Assert.Contains($"<a target=\"_top\" href=\"/Conversations/Detail?project={Project}&amp;id=disk-cleanup\">Open disk-cleanup</a>", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Both_name_fields_correct_as_they_are_typed_as_the_rule_under_them_says()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var correct = $"data-correct=\"{WebUtility.HtmlEncode(Parley.Client.ConversationName.Allowed)}\"";
        var pattern = $"pattern=\"{WebUtility.HtmlEncode(Parley.Client.ConversationName.Pattern)}\"";

        foreach (var page in new[] { await client.GetStringAsync(At(Move("&x=1")), Ct), await client.GetStringAsync(At(Spin()), Ct) })
        {
            Assert.Contains(correct, page, StringComparison.Ordinal);
            Assert.Contains(pattern, page, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_lone_surrogate_in_a_message_does_not_stop_the_page()
    {
        using var console = new TranscriptConsole();

        console.Broker.Stored(1, Orders, Billing, Wire.MessageType.Request, """{"ask":"hello \ud800 there"}""");

        using var client = console.CreateClient();

        using var response = await client.GetAsync(At($"/Conversations/Detail?project={Project}&id=shared"), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task The_panel_lists_what_was_started_from_a_conversation_with_no_parent_of_its_own()
    {
        using var console = Console();
        console.Broker.Children.Add("child-one");
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At($"/Conversations/Detail?project={Project}&id=shared"), Ct);

        Assert.Contains("Started from this one", page, StringComparison.Ordinal);
        Assert.Matches("""<a target="_top" href="[^"]*id=child-one">child-one</a>""", page);
    }

    [Fact]
    public async Task The_panel_says_when_a_conversation_was_made_by_a_move_rather_than_spun_off()
    {
        using var console = Console();
        console.Broker.Parent = "logging";
        console.Broker.ParentByMove = true;
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At($"/Conversations/Detail?project={Project}&id=shared"), Ct);

        Assert.Contains("Made by moving entries out of", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Spun off from", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_destroyed_conversation_still_reads_as_linked_by_name()
    {
        using var console = Console();
        console.Broker.Parent = "logging";
        console.Broker.Children.Add("child-one");
        console.Broker.Gone = new Wire.DestroyedConversation { ConversationId = "shared", DestroyedUtc = "2026-09-16T11:00:00Z", Messages = 2 };
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At($"/Conversations/Detail?project={Project}&id=shared"), Ct);

        Assert.Contains("Spun off from", page, StringComparison.Ordinal);
        Assert.Matches("""<a target="_top" href="[^"]*id=logging">logging</a>""", page);
        Assert.Matches("""<a target="_top" href="[^"]*id=child-one">child-one</a>""", page);
    }

    [Fact]
    public async Task A_confirmation_says_why_a_whole_exchange_goes_and_how_each_row_stands()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At(Move("&x=1")), Ct);

        Assert.Contains("a whole exchange goes", page, StringComparison.Ordinal);
        Assert.Matches("""1 message, still open:\s+the first words""", page);
        Assert.Contains("<strong>orders@test</strong> to <strong>billing@test</strong>", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_confirmation_gives_the_brokers_reason_when_the_broker_says_why_a_row_was_added()
    {
        const string Reason = "It was asked of a role with the others, which go together.";

        using var console = Console();
        console.Broker.PreviewAddedBecause = Reason;
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At(Move("&x=1&x=2")), Ct);

        Assert.Contains($"Added: {Reason}", page, StringComparison.Ordinal);
        Assert.DoesNotContain(MovePicking.SentTogether, page, StringComparison.Ordinal);

        // What the page lists is what the post carries, or the broker refuses a group with a part left out.
        Assert.Contains("name=\"Exchanges\" value=\"1\"", page, StringComparison.Ordinal);
        Assert.Contains("name=\"Exchanges\" value=\"2\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_move_keeps_the_conversation_that_was_chosen()
    {
        using var console = Console();
        console.Broker.MoveRefusal = "That conversation has closed.";
        console.Broker.AlsoListed.Add(new Wire.ConversationSummary { ConversationId = "other-work" });
        using var client = console.CreateClient();

        var (_, body) = await PostAsync(client, Move("&x=1"), ("Exchanges", "1"), ("Where", "existing"), ("Existing", "other-work"));

        Assert.Contains("That conversation has closed.", body, StringComparison.Ordinal);
        Assert.Matches("""<input[^>]*name="Where"[^>]*value="existing"[^>]*checked""", body);
        Assert.Matches("""<option value="other-work" selected""", body);
    }

    [Fact]
    public async Task A_move_page_says_so_when_the_broker_cannot_be_read()
    {
        using var console = Console();
        console.Broker.FailsOn = "/Export";
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At(Move("&x=1")), Ct);

        Assert.Contains(Alert, page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_move_says_so_when_the_broker_goes_at_the_last_step()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var form = await client.GetStringAsync(At(Move("&x=1")), Ct);

        console.Broker.FailsOn = "/MoveExchanges";

        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token(form), ["Exchanges"] = "1", ["Where"] = "new", ["NewName"] = "disk-cleanup",
        });
        using var response = await client.PostAsync(At(Move("&x=1")), content, Ct);

        Assert.Contains(Alert, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_spin_off_says_so_when_the_broker_goes_at_the_last_step_and_keeps_the_words()
    {
        using var console = Seated();
        using var client = console.CreateClient();

        var form = await client.GetStringAsync(At(Spin()), Ct);

        console.Broker.FailsOn = "/SpinOff";

        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token(form), ["Name"] = "disk-cleanup", ["Says"] = "my own words", ["Targets"] = Orders,
        });
        using var response = await client.PostAsync(At(Spin()), content, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Contains("Nothing was sent", body, StringComparison.Ordinal);
        Assert.Contains(Alert, body, StringComparison.Ordinal);
        Assert.Matches("role=\"alert\">Nothing was sent: [^<]+<", body);
        Assert.Contains("my own words", body, StringComparison.Ordinal);
        Assert.Empty(console.Broker.Requested);
    }

    [Fact]
    public async Task A_conversation_with_everything_moved_out_says_where_it_went()
    {
        using var console = new TranscriptConsole();
        console.Broker.Moves.Add(new Wire.MoveRecord
        {
            Id = 1, Source = "shared", Destination = "disk-cleanup", MovedBy = "human-user@alpha", MovedUtc = "2026-09-16T10:00:00Z", Messages = 3,
            Exchanges = { 7 },
        });
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At($"/Conversations/Detail?project={Project}&id=shared"), Ct);

        Assert.Contains("moved from here to disk-cleanup", page, StringComparison.Ordinal);
        Assert.Contains(">Open disk-cleanup</a>", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Nothing was recorded", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_list_says_what_a_conversation_was_spun_off_from_apart_from_its_name()
    {
        using var console = Console();
        console.Broker.Parent = "logging";
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At($"/Projects/Agents?project={Project}"), Ct);

        Assert.Contains(
            $"shared<span class=\"spinoff-of\">{WebUtility.HtmlEncode(ConversationWording.SpinoffSuffix("logging"))}</span>",
            page,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_destroy_page_says_what_a_conversation_was_spun_off_from()
    {
        using var console = Console();
        console.Broker.Parent = "logging";
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At($"/Conversations/Destroy?project={Project}&id=shared"), Ct);

        Assert.Contains($"<li>{WebUtility.HtmlEncode(ConversationWording.Listed("shared", "logging"))}</li>", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_destination_is_chosen_by_its_name_alone_though_its_row_says_more()
    {
        using var console = Console();
        console.Broker.Parent = "logging";
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At($"/Conversations/Move?project={Project}&id=other&x=1"), Ct);

        Assert.Matches(
            $"<option value=\"shared\"[^>]*>{Regex.Escape(WebUtility.HtmlEncode(ConversationWording.Listed("shared", "logging")))}</option>",
            page);
    }

    [Fact]
    public async Task A_list_to_choose_a_destination_from_says_what_each_was_spun_off_from_and_reads_every_page()
    {
        using var console = Console();
        console.Broker.Parent = "logging";
        console.Broker.TwoPages = true;
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At($"/Conversations/Move?project={Project}&id=other&x=1"), Ct);

        Assert.Contains($"value=\"shared\"", page, StringComparison.Ordinal);
        Assert.Contains(WebUtility.HtmlEncode(ConversationWording.Listed("shared", "logging")), page, StringComparison.Ordinal);
        Assert.Contains("value=\"second-page\"", page, StringComparison.Ordinal);
        Assert.All(console.Broker.Listings, asked => Assert.True(asked.IncludeArchived));
    }

    [Fact]
    public async Task The_conversation_on_screen_is_not_offered_as_where_its_entries_go()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At(Move("&x=1")), Ct);

        Assert.DoesNotContain("<option value=\"shared\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agents_next_message_elsewhere_is_said_after_the_message_it_followed_and_links_to_it()
    {
        using var console = new TranscriptConsole();
        console.Broker.Request(1, Orders, "billing@test", "first");
        console.Broker.Request(5, Orders, "billing@test", "second");
        console.Broker.WroteElsewhere.Add(new Wire.WroteElsewhere { Message = 3, AfterMessage = 1, From = Orders, To = "billing@test", ConversationId = "sync-around" });
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At($"/Conversations/Detail?project={Project}&id=shared"), Ct);
        var note = page.IndexOf("next message went to billing@test in sync-around", StringComparison.Ordinal);

        Assert.True(note > page.IndexOf("id=\"m1\"", StringComparison.Ordinal) && note < page.IndexOf("id=\"m5\"", StringComparison.Ordinal), "not between the two messages");
        Assert.Contains("id=sync-around#m3\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_message_whose_exchange_lives_in_another_conversation_still_says_its_number()
    {
        // The meta line said "exchange N" only beside a state, and the state comes from this conversation's export, which
        // leaves out an exchange whose home is elsewhere; so the number vanished on exactly those entries (exchange #359).
        using var console = new TranscriptConsole();
        console.Broker.Request(1, Orders, Billing, "here");
        console.Broker.Request(7, Billing, Orders, "answered from elsewhere");
        console.Broker.Exchanges.RemoveAll(e => e.ExchangeId == 7);
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At($"/Conversations/Detail?project={Project}&id=shared"), Ct);
        var entry = page[page.IndexOf("id=\"m7\"", StringComparison.Ordinal)..];

        Assert.Contains(" · exchange 7</span>", entry[..entry.IndexOf("</li>", StringComparison.Ordinal)], StringComparison.Ordinal);
        Assert.Contains(" · exchange 1, still open, awaiting a result</span>", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_note_after_the_newest_message_is_drawn_and_any_export_file_carries_it()
    {
        using var console = new TranscriptConsole();
        console.Broker.Request(1, Orders, "billing@test", "only");
        console.Broker.WroteElsewhere.Add(new Wire.WroteElsewhere { Message = 3, AfterMessage = 1, From = Orders, To = "billing@test", ConversationId = "sync-around" });
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At($"/Conversations/Detail?project={Project}&id=shared"), Ct);

        Assert.Contains("next message went to billing@test in sync-around", page[..page.IndexOf("</ol>", page.IndexOf("id=\"m1\"", StringComparison.Ordinal), StringComparison.Ordinal)], StringComparison.Ordinal);

        var export = new Parley.Core.ConversationExport(
            [],
            [],
            WroteElsewhere: [new Parley.Core.WroteElsewhere(3, 1, Parley.Core.AgentName.Create(Orders), Parley.Core.AgentName.Create("billing@test"), "sync-around")]);

        var file = System.Text.Encoding.UTF8.GetString(Parley.Web.Pages.Conversations.DetailModel.RawExport("shared", export));

        foreach (var expected in new[] { "wroteElsewhere", "afterMessage", "sync-around" })
        {
            Assert.Contains(expected, file, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_text_export_carries_where_an_agents_next_message_went()
    {
        // Without the WroteElsewhere lines in Transcript.Write, the Export TXT file left out "next message went to ..."
        // that the page and the JSON file both say (SPEC.md §10.2) (review, lens 3 round 32).
        var export = new Parley.Core.ConversationExport(
            [],
            [],
            WroteElsewhere: [new Parley.Core.WroteElsewhere(3, 1, Parley.Core.AgentName.Create(Orders), Parley.Core.AgentName.Create("billing@test"), "sync-around")]);

        var file = System.Text.Encoding.UTF8.GetString(Parley.Web.Pages.Conversations.DetailModel.TextExport("shared", Project, export));

        Assert.Contains("next message went to billing@test in sync-around", file, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_split_settled_pair_is_said_on_the_page()
    {
        using var console = Console();
        console.Broker.SettledElsewhere.Add(new Wire.SettledElsewhere { ExchangeId = 3, SettledBy = 4, ConversationId = "other" });
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At($"/Conversations/Detail?project={Project}&id=shared"), Ct);

        Assert.Contains("One of them is now in other", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_panels_move_link_goes_to_the_move_page_for_this_project_and_conversation()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At($"/Conversations/Detail?project={Project}&id=shared"), Ct);
        var link = Regex.Match(page, """<a [^>]*id="move-start"[^>]*>""", RegexOptions.None, TimeSpan.FromSeconds(2));

        Assert.True(link.Success);

        var href = WebUtility.HtmlDecode(Regex.Match(link.Value, """href="([^"]+)""", RegexOptions.None, TimeSpan.FromSeconds(2)).Groups[1].Value);

        Assert.Equal(Move(), href);
        Assert.Contains("Move entries out of shared", await client.GetStringAsync(At(href), Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_was_picked_has_no_note_and_what_was_added_says_why()
    {
        // FR-009. The row picked says nothing, because nobody needs telling why what they chose is going.
        using var console = new TranscriptConsole();
        console.Broker.Request(1, Orders, Billing, "Same words.");
        console.Broker.Request(2, Orders, "inventory@test", "Same words.");
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At(Move("&x=1")), Ct);
        var rows = Regex.Matches(page, "<li>.*?</li>", RegexOptions.Singleline, TimeSpan.FromSeconds(2)).Select(row => row.Value).Where(row => row.Contains("the first words", StringComparison.Ordinal)).ToList();

        Assert.Equal(2, rows.Count);
        Assert.DoesNotContain("Added:", rows[0], StringComparison.Ordinal);
        Assert.Contains("Added:", rows[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_post_to_an_existing_conversation_moves_there_and_starts_nothing_new()
    {
        using var console = Console();
        using var client = NoRedirects(console);

        var (response, _) = await PostAsync(client, Move("&x=1"), ("Exchanges", "1"), ("Where", "existing"), ("Existing", "other-work"), ("NewName", "not-this"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("id=other-work", response.Headers.Location!.ToString(), StringComparison.Ordinal);

        var asked = Assert.Single(console.Broker.MovesAsked);

        Assert.Equal(("shared", "other-work", false), (asked.Source, asked.Destination, asked.NewConversation));
    }

    [Fact]
    public async Task Choosing_from_the_list_with_no_name_means_the_list_though_the_radio_did_not_follow()
    {
        using var console = Console();
        using var client = NoRedirects(console);

        var (response, _) = await PostAsync(client, Move("&x=1"), ("Exchanges", "1"), ("Where", "new"), ("Existing", "other-work"), ("NewName", " "));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        var asked = Assert.Single(console.Broker.MovesAsked);

        Assert.Equal(("other-work", false), (asked.Destination, asked.NewConversation));
    }

    [Fact]
    public async Task A_new_name_and_a_chosen_conversation_together_move_nothing_and_say_why()
    {
        using var console = Console();
        console.Broker.AlsoListed.Add(new Wire.ConversationSummary { ConversationId = "other-work" });
        using var client = console.CreateClient();

        var (_, body) = await PostAsync(client, Move("&x=1"), ("Exchanges", "1"), ("Where", "new"), ("Existing", "other-work"), ("NewName", "typed-earlier"));

        Assert.Contains("both given", body, StringComparison.Ordinal);
        Assert.Empty(console.Broker.MovesAsked);

        // The form comes back as it was, since the sentence asks the person to clear one of them.
        Assert.Contains("value=\"typed-earlier\"", body, StringComparison.Ordinal);
        Assert.Matches("""<option value="other-work" selected""", body);
    }

    [Fact]
    public async Task An_existing_conversation_not_chosen_moves_nothing()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var (_, body) = await PostAsync(client, Move("&x=1"), ("Exchanges", "1"), ("Where", "existing"), ("Existing", ""), ("NewName", "not-this"));

        Assert.Contains("No conversation was chosen", body, StringComparison.Ordinal);
        Assert.Empty(console.Broker.MovesAsked);
    }

    [Fact]
    public async Task A_picked_exchange_that_has_since_moved_says_so_and_offers_no_way_to_move()
    {
        using var console = Console();
        console.Broker.PreviewRefusal = "Exchange 1 is not in shared. It may have moved already, so look at the conversation again.";
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At(Move("&x=1")), Ct);

        Assert.Contains("It may have moved already", page, StringComparison.Ordinal);
        Assert.DoesNotContain("method=\"post\" class=\"move-form\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("This will move", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_move_page_says_a_follow_up_stays_behind_unless_it_is_picked()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At(Move("&x=1")), Ct);

        Assert.Contains("stays behind unless you pick it too", page, StringComparison.Ordinal);
        Assert.Contains("name=\"Exchanges\" value=\"1\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"Exchanges\" value=\"2\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_roadmap_items_conversation_and_an_ownership_conversation_are_not_offered_as_destinations()
    {
        using var console = Console();
        console.Broker.AlsoListed.Add(new Wire.ConversationSummary { ConversationId = "plain-work", HasOpenExchange = true });
        console.Broker.AlsoListed.Add(new Wire.ConversationSummary { ConversationId = "owns-billing", HasOpenExchange = true });
        console.Broker.AlsoListed.Add(new Wire.ConversationSummary
        {
            ConversationId = "work-item", HasOpenExchange = true, Item = new Wire.RoadmapItemRef { ItemNumber = 1 },
        });
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At(Move("&x=1")), Ct);

        // The first row is the one the filters leave, so the list is known to be read.
        Assert.Contains("<option value=\"plain-work\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<option value=\"owns-billing\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<option value=\"work-item\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_conversation_with_no_parent_lists_as_its_name_alone()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(At($"/Projects/Agents?project={Project}"), Ct);

        Assert.DoesNotContain("spinoff from", page, StringComparison.Ordinal);
    }
}
