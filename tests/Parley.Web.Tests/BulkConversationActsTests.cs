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
        RoadmapConsole console, string address, IEnumerable<KeyValuePair<string, string>> fields, bool follow = false)
    {
        using var client = console.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = follow });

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

    /// <summary>The page the person is back on after an act, which says once what it did.</summary>
    private static async Task<string> SaidAsync(RoadmapConsole console, string op, params string[] ids)
    {
        using var response = await PostAsync(
            console,
            $"/Projects/Agents?project={RoadmapConsole.Project}&handler=Bulk",
            [new("op", op), .. ids.Select(id => new KeyValuePair<string, string>("ids", id))],
            follow: true);

        return System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));
    }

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

        Assert.Equal(["open", "closed"], Assert.Single(console.Broker.ArchiveAsked).ConversationIds);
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
    public async Task Archiving_all_closed_leaves_it_to_the_broker_which_they_are_whatever_is_ticked()
    {
        using var console = Console();

        using var response = await BulkAsync(console, "archiveclosed", "open");

        var asked = Assert.Single(console.Broker.ArchiveAsked);

        Assert.True(asked.AllClosed);
        Assert.Empty(asked.ConversationIds);
        Assert.Equal(0, Asked(console, Unarchive));
    }

    [Fact]
    public async Task The_list_says_how_many_archived_conversations_are_open()
    {
        // Work two agents start in a quiet conversation the person filed reaches neither the person's Inbox nor the list:
        // the line under the filter is where they see it.
        using var console = Console();

        console.Broker.OmitsArchived = true;
        console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = "filed-busy", Archived = true, HasOpenExchange = true });

        using var client = console.CreateClient();
        var page = await client.GetStringAsync(new Uri($"/Projects/Agents?project={RoadmapConsole.Project}", UriKind.Relative), Ct);

        Assert.Contains("2 archived conversations are not shown, 1 of them open.", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_count_of_archived_work_is_left_unsaid_when_nothing_archived_holds_work()
    {
        using var console = Console();

        console.Broker.OmitsArchived = true;

        using var client = console.CreateClient();
        var page = await client.GetStringAsync(new Uri($"/Projects/Agents?project={RoadmapConsole.Project}", UriKind.Relative), Ct);

        Assert.Contains("1 archived conversation is not shown.", page, StringComparison.Ordinal);
        Assert.DoesNotContain("of them open", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Archiving_all_closed_files_the_agents_own_too_and_says_how_many_they_were()
    {
        using var console = Console();

        console.Broker.Archives = new Wire.ArchiveReply { Archived = 3, AgentOnly = 1 };

        Assert.Contains(
            "3 conversations archived. 1 of them was agent-to-agent.", await SaidAsync(console, "archiveclosed"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("archiveclosed")]
    [InlineData("archive")]
    public async Task What_was_left_is_said_once_with_why(string op)
    {
        // FR-009.
        using var console = Console();

        console.Broker.Archives = new Wire.ArchiveReply
        {
            Archived = 2,
            Left = { new Wire.ConversationLeft { ConversationId = "spring-prices", Agents = { "orders@devbox" } } },
        };

        Assert.Contains(
            "2 conversations archived. spring-prices was left, because orders is working on it.",
            await SaidAsync(console, op, "open", "closed"),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Archiving_from_one_row_says_why_a_conversation_was_left()
    {
        using var console = Console();

        console.Broker.Archives = new Wire.ArchiveReply
        {
            Left = { new Wire.ConversationLeft { ConversationId = "closed", Agents = { "orders@devbox" } } },
        };

        using var response = await PostAsync(
            console,
            $"/Projects/Agents?project={RoadmapConsole.Project}&handler=Archive",
            [new("id", "closed"), new("archived", "false")],
            follow: true);

        Assert.Equal(["closed"], Assert.Single(console.Broker.ArchiveAsked).ConversationIds);
        Assert.Contains(
            "closed was left, because orders is working on it.", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DescribeRegistry")]
    [InlineData("Archive")]
    public async Task Nothing_is_archived_and_the_page_says_why_when_the_broker_cannot_say_who_works(string down)
    {
        using var console = Console();

        using var client = console.CreateClient();
        var page = await client.GetStringAsync(new Uri($"/Projects/Agents?project={RoadmapConsole.Project}", UriKind.Relative), Ct);

        console.Broker.FailsOn = down;

        using var form = new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", Token().Match(page).Groups[1].Value),
            new("project", RoadmapConsole.Project),
            new("op", "archiveclosed"),
        ]);
        using var response = await client.PostAsync(
            new Uri($"/Projects/Agents?project={RoadmapConsole.Project}&handler=Bulk", UriKind.Relative), form, Ct);
        var after = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));

        Assert.Empty(console.Broker.ArchiveAsked);
        Assert.Matches("role=\"status\">This project's broker", after);
        Assert.DoesNotContain("archived.</p>", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_those_being_worked_on_is_asked_of_the_broker_and_kept_by_every_way_back()
    {
        // FR-007: the broker narrows it, over every page.
        using var console = Console();

        console.Broker.Conversations[0].Working.Add("orders@devbox");

        using var client = console.CreateClient();
        var page = await client.GetStringAsync(
            new Uri($"/Projects/Agents?project={RoadmapConsole.Project}&onlyWorkedOn=true", UriKind.Relative), Ct);

        Assert.True(Assert.Single(console.Broker.ListingsAsked).OnlyWorkedOn);
        Assert.DoesNotContain("Tick idle", page, StringComparison.Ordinal);
        Assert.Contains("name=\"onlyWorkedOn\" value=\"true\"", page, StringComparison.Ordinal);
        Assert.Contains("onlyWorkedOn=true&amp;sort=name", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_bulk_act_changes_no_more_than_its_bound_however_many_are_ticked()
    {
        using var console = Console();

        using var response = await BulkAsync(console, "archive", [.. Enumerable.Range(0, 600).Select(i => $"c{i}")]);

        Assert.Equal(500, Assert.Single(console.Broker.ArchiveAsked).ConversationIds.Count);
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
            [new("op", "unarchive"), new("ids", "filed"), new("showArchived", "true"), new("onlyWorkedOn", "true"), new("sort", "name")]);

        var back = response.Headers.Location!.ToString();

        Assert.Contains("showArchived=True", back, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("onlyWorkedOn=true", back, StringComparison.Ordinal);
        Assert.Contains("sort=name", back, StringComparison.Ordinal);
        Assert.Contains(
            "1 conversation brought back. 1 could not be changed; they may have been destroyed since this page was drawn.",
            await SaidAsync(console, "unarchive", "filed", "gone"),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_an_act_did_is_never_taken_from_the_address()
    {
        // An address is a link anybody can write, an agent's message included.
        using var console = Console();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(
            new Uri($"/Projects/Agents?project={RoadmapConsole.Project}&did=9+conversations+archived.&filed=9", UriKind.Relative), Ct);

        Assert.DoesNotContain("9 conversations archived.", page, StringComparison.Ordinal);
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

        // Said before the word is typed: a question or to-do in one may hold steps (SPEC.md §5.3).
        Assert.Contains(Parley.Client.Rendering.HeldStepWords.ConversationEnds, page, StringComparison.Ordinal);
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
