using System.Text.RegularExpressions;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>
/// That acting on several conversations from the list does what its buttons say, to no more than it was given, and ends
/// nothing until the word is typed.
/// </summary>
/// <remarks>
/// Every case posts the real form to the real page and counts what the broker was asked. These were once checks of the
/// source text, and review of 0.64.3 turned the typed word off, removed the cap and swapped archive with bring-back, all
/// at once, with every one of them still passing.
/// </remarks>
[Integration]
public sealed partial class BulkConversationActsTests
{
    private const string Archive = "/parley.v1.Operators/Archive";
    private const string Unarchive = "/parley.v1.Operators/Unarchive";
    private const string ForceConclude = "/parley.v1.Operators/ForceConclude";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("""name="__RequestVerificationToken"[^>]*value="([^"]+)""")]
    private static partial Regex Token();

    /// <summary>
    /// A console whose project has one conversation with work open, one idle and never ended, one closed and one
    /// closed-and-archived.
    /// </summary>
    /// <remarks>
    /// The idle one is what tells "holds nothing open" from "ended": the person reads a conversation with no "still open"
    /// tag as closed, so Archive all closed files it too, and a page that filed only what was ended would fail here.
    /// </remarks>
    private static RoadmapConsole Console()
    {
        var console = new RoadmapConsole();

        console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = "open", HasOpenExchange = true });
        console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = "idle" });
        console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = "closed", Closed = true });
        console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = "filed", Closed = true, Archived = true });

        return console;
    }

    private static int Asked(RoadmapConsole console, string path) => console.Broker.Paths.Count(p => p == path);

    private static async Task<HttpResponseMessage> PostAsync(
        RoadmapConsole console, string address, IEnumerable<KeyValuePair<string, string>> fields)
    {
        using var client = console.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var page = await client.GetStringAsync(
            new Uri($"/Projects/Agents?project={RoadmapConsole.Project}&showArchived=true", UriKind.Relative), Ct);

        using var form = new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", Token().Match(page).Groups[1].Value),
            new("project", RoadmapConsole.Project),
            .. fields,
        ]);

        return await client.PostAsync(new Uri(address, UriKind.Relative), form, Ct);
    }

    private static Task<HttpResponseMessage> BulkAsync(RoadmapConsole console, string op, params string[] ids) =>
        PostAsync(
            console,
            $"/Projects/Agents?project={RoadmapConsole.Project}&handler=Bulk",
            [new("op", op), .. ids.Select(id => new KeyValuePair<string, string>("ids", id))]);

    private static Task<HttpResponseMessage> EndAsync(RoadmapConsole console, string? typed, params string[] ids) =>
        PostAsync(
            console,
            "/Projects/EndMany",
            [
                .. ids.Select(id => new KeyValuePair<string, string>("Ids", id)),
                .. typed is null ? Array.Empty<KeyValuePair<string, string>>() : [new("Typed", typed)],
            ]);

    [Fact]
    public async Task Archiving_the_ticked_asks_the_broker_to_archive_each_once_and_to_bring_none_back()
    {
        using var console = Console();

        using var response = await BulkAsync(console, "archive", "open", "closed", "closed", " ");

        Assert.Equal(2, Asked(console, Archive));
        Assert.Equal(0, Asked(console, Unarchive));
        Assert.Equal(0, Asked(console, ForceConclude));
    }

    [Fact]
    public async Task Bringing_back_the_ticked_asks_the_broker_to_bring_each_back_and_to_archive_none()
    {
        using var console = Console();

        using var response = await BulkAsync(console, "unarchive", "filed");

        Assert.Equal(1, Asked(console, Unarchive));
        Assert.Equal(0, Asked(console, Archive));
    }

    [Fact]
    public async Task Archiving_all_closed_takes_every_conversation_the_broker_says_holds_nothing_open_and_is_not_archived_whatever_is_ticked()
    {
        using var console = Console();

        using var response = await BulkAsync(console, "archiveclosed", "open");

        // The idle one and the ended one; never the one with work open, nor the one already archived.
        Assert.Equal(["idle", "closed"], console.Broker.ArchiveAsked);
        Assert.Equal(0, Asked(console, Unarchive));
    }

    [Fact]
    public async Task The_list_says_how_many_archived_conversations_hold_work_still_open()
    {
        // Work two agents start in a quiet conversation the person filed reaches neither the person's Inbox nor the list:
        // the line under the filter is where they see it.
        using var console = Console();

        console.Broker.OmitsArchived = true;
        console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = "filed-busy", Archived = true, HasOpenExchange = true });

        using var client = console.CreateClient();
        var page = await client.GetStringAsync(new Uri($"/Projects/Agents?project={RoadmapConsole.Project}", UriKind.Relative), Ct);

        Assert.Contains("2 archived conversations are not shown, 1 with work still open.", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_count_of_archived_work_stops_at_its_bound_and_says_at_least()
    {
        using var console = new RoadmapConsole();

        console.Broker.OmitsArchived = true;
        console.Broker.ConversationPageSize = 1;

        for (var i = 0; i < 12; i++)
        {
            console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = $"filed-{i}", Archived = true, HasOpenExchange = true });
        }

        using var client = console.CreateClient();
        var page = await client.GetStringAsync(new Uri($"/Projects/Agents?project={RoadmapConsole.Project}", UriKind.Relative), Ct);

        // Ten pages of one: ten of the twelve seen.
        Assert.Contains("12 archived conversations are not shown, at least 10 with work still open.", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_count_of_archived_work_is_exact_once_every_archived_one_is_seen_however_long_the_list()
    {
        // The broker lists most recently active first, so the archived ones can all be seen early; reading on to the bound
        // would then say "at least" about a count that is exact.
        using var console = new RoadmapConsole();

        console.Broker.OmitsArchived = true;
        console.Broker.ConversationPageSize = 1;
        console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = "filed-busy", Archived = true, HasOpenExchange = true });
        console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = "filed-quiet", Archived = true });

        for (var i = 0; i < 12; i++)
        {
            console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = $"quiet-{i}" });
        }

        using var client = console.CreateClient();
        var page = await client.GetStringAsync(new Uri($"/Projects/Agents?project={RoadmapConsole.Project}", UriKind.Relative), Ct);

        Assert.Contains("2 archived conversations are not shown, 1 with work still open.", page, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, "2 archived conversations are not shown; they could not be checked for work still open.")]
    [InlineData(3, "3 archived conversations are not shown, at least 2 with work still open.")]
    public async Task A_count_the_broker_stops_answering_never_reads_as_none(int listingsAnswered, string says)
    {
        // The list itself is the first listing; the count's pages follow. Failing at the count's first page knows nothing;
        // failing later keeps what was found and says it is not all.
        using var console = new RoadmapConsole();

        console.Broker.OmitsArchived = true;
        console.Broker.ConversationPageSize = 1;
        console.Broker.ListingsBeforeFailure = listingsAnswered;
        console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = "filed-a", Archived = true, HasOpenExchange = true });
        console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = "filed-b", Archived = true, HasOpenExchange = true });

        if (listingsAnswered > 1)
        {
            console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = "filed-c", Archived = true });
        }

        using var client = console.CreateClient();
        var page = await client.GetStringAsync(new Uri($"/Projects/Agents?project={RoadmapConsole.Project}", UriKind.Relative), Ct);

        Assert.Contains(says, page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_count_that_stops_at_its_bound_finding_nothing_says_not_all_were_checked()
    {
        using var console = new RoadmapConsole();

        console.Broker.OmitsArchived = true;
        console.Broker.ConversationPageSize = 1;

        for (var i = 0; i < 12; i++)
        {
            console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = $"filed-{i}", Archived = true });
        }

        using var client = console.CreateClient();
        var page = await client.GetStringAsync(new Uri($"/Projects/Agents?project={RoadmapConsole.Project}", UriKind.Relative), Ct);

        Assert.Contains("12 archived conversations are not shown; not all were checked for work still open.", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_count_of_archived_work_is_left_unsaid_when_nothing_archived_holds_work()
    {
        using var console = Console();

        console.Broker.OmitsArchived = true;

        using var client = console.CreateClient();
        var page = await client.GetStringAsync(new Uri($"/Projects/Agents?project={RoadmapConsole.Project}", UriKind.Relative), Ct);

        Assert.Contains("1 archived conversation is not shown.", page, StringComparison.Ordinal);
        Assert.DoesNotContain("with work still open", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Archiving_all_closed_never_takes_a_closed_conversation_that_holds_open_work()
    {
        // A conversation a person ended can still hold an exchange somebody owes. Filing it would take that work off the list.
        using var console = Console();

        console.Broker.Conversations.Add(
            new Wire.ConversationSummary { ConversationId = "closed-owing", Closed = true, HasOpenExchange = true });

        using var response = await BulkAsync(console, "archiveclosed");

        // Only the fixture's two that hold nothing.
        Assert.Equal(2, Asked(console, Archive));
        Assert.Equal(0, Asked(console, Unarchive));
    }

    [Fact]
    public async Task Archiving_all_closed_reads_the_whole_list_and_not_only_its_first_page()
    {
        // The broker lists fifty at a time, most recently active first, and what is closed is mostly what is oldest: a
        // page that read only the first answer would file nothing and say so every time it was pressed.
        using var console = Console();

        console.Broker.ConversationPageSize = 2;
        console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = "closed-later", Closed = true });
        console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = "closed-last", Closed = true });

        using var response = await BulkAsync(console, "archiveclosed");

        // The fixture's idle and closed conversations are on the first and second pages, and these two are on the third.
        Assert.Equal(4, Asked(console, Archive));
        Assert.Equal(0, Asked(console, Unarchive));
    }

    [Fact]
    public async Task A_bulk_act_changes_no_more_than_its_bound_however_many_are_ticked()
    {
        using var console = Console();

        using var response = await BulkAsync(console, "archive", [.. Enumerable.Range(0, 600).Select(i => $"c{i}")]);

        Assert.Equal(500, Asked(console, Archive));
    }

    [Theory]
    [InlineData("end")]
    [InlineData("ARCHIVE")]
    [InlineData("destroy")]
    [InlineData("")]
    public async Task An_operation_the_list_does_not_have_changes_nothing(string op)
    {
        using var console = Console();

        using var response = await BulkAsync(console, op, "open", "closed");

        Assert.Equal(0, Asked(console, Archive));
        Assert.Equal(0, Asked(console, Unarchive));
        Assert.Equal(0, Asked(console, ForceConclude));
    }

    [Fact]
    public async Task A_bulk_act_says_what_it_did_and_keeps_the_listing_as_it_was()
    {
        using var console = Console();

        using var response = await PostAsync(
            console,
            $"/Projects/Agents?project={RoadmapConsole.Project}&handler=Bulk",
            [new("op", "unarchive"), new("ids", "filed"), new("showArchived", "true"), new("sort", "name")]);

        var back = response.Headers.Location!.ToString();

        Assert.Contains("did=restored", back, StringComparison.Ordinal);
        Assert.Contains("showArchived=True", back, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sort=name", back, StringComparison.Ordinal);
        Assert.Contains("filed=", back, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("END")]
    [InlineData("ending")]
    [InlineData("yes")]
    public async Task Ending_lists_what_would_end_and_ends_nothing_until_the_word_is_typed(string? typed)
    {
        using var console = Console();

        using var response = await EndAsync(console, typed, "open", "closed");
        var page = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(0, Asked(console, ForceConclude));
        Assert.Contains("name=\"Typed\"", page, StringComparison.Ordinal);
        Assert.Contains("value=\"open\"", page, StringComparison.Ordinal);
        Assert.Contains("value=\"closed\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ending_with_the_word_typed_ends_each_chosen_conversation_once_and_no_more_than_its_bound()
    {
        using var console = Console();

        using (await EndAsync(console, "end", "open", "closed", "open", " "))
        {
        }

        Assert.Equal(2, Asked(console, ForceConclude));

        using var many = Console();

        using (await EndAsync(many, " end ", [.. Enumerable.Range(0, 150).Select(i => $"c{i}")]))
        {
        }

        Assert.Equal(100, Asked(many, ForceConclude));
    }

    [Fact]
    public async Task Ending_says_how_many_ended_and_counts_one_the_broker_did_not_end_as_not_ended()
    {
        // One the broker says was already closed did not end, and the page must not say it did.
        using var console = Console();

        console.Broker.AlreadyClosed.Add("closed");

        using var response = await EndAsync(console, "end", "open", "closed");
        var page = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));

        Assert.Equal(2, console.Broker.Concluded.Count);
        Assert.Contains("1 ended.", page, StringComparison.Ordinal);
        Assert.Contains("1 could not be ended", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Conversations_a_broker_that_is_down_did_not_end_are_not_said_to_have_ended()
    {
        // A failed call is not an ending: the count is of what the broker said it closed.
        using var console = Console();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(
            new Uri($"/Projects/Agents?project={RoadmapConsole.Project}&showArchived=true", UriKind.Relative), Ct);

        console.Broker.FailsOn = "ForceConclude";

        using var form = new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", Token().Match(page).Groups[1].Value),
            new("project", RoadmapConsole.Project),
            new("Ids", "open"),
            new("Ids", "closed"),
            new("Typed", "end"),
        ]);

        using var response = await client.PostAsync(new Uri("/Projects/EndMany", UriKind.Relative), form, Ct);
        var after = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));

        Assert.Contains("0 ended.", after, StringComparison.Ordinal);
        Assert.Contains("2 could not be ended", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_reason_the_person_gave_goes_with_every_ending_and_none_goes_when_none_was_given()
    {
        // The page promises each participant holding open work is told why.
        using var console = Console();

        using (await PostAsync(
            console,
            "/Projects/EndMany",
            [new("Ids", "open"), new("Ids", "closed"), new("Typed", "end"), new("reason", "The plan changed.")]))
        {
        }

        Assert.Equal(2, console.Broker.Concluded.Count);
        Assert.All(console.Broker.Concluded, asked => Assert.Equal("The plan changed.", asked.Reason));

        using var silent = Console();

        using (await EndAsync(silent, "end", "open"))
        {
        }

        Assert.Equal(string.Empty, Assert.Single(silent.Broker.Concluded).Reason);
    }

    [Fact]
    public async Task The_list_offers_a_tick_on_each_row_and_sends_ending_to_its_own_page()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri($"/Projects/Agents?project={RoadmapConsole.Project}&showArchived=true", UriKind.Relative), Ct);

        Assert.Contains("form=\"bulk\" name=\"ids\" value=\"open\"", page, StringComparison.Ordinal);
        Assert.Contains("form=\"bulk\" name=\"ids\" value=\"filed\"", page, StringComparison.Ordinal);
        Assert.Contains("formaction=\"/Projects/EndMany\"", page, StringComparison.Ordinal);
        Assert.Contains("value=\"archiveclosed\"", page, StringComparison.Ordinal);
    }
}
