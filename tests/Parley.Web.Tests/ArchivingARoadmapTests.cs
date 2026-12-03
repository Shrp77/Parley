using System.Text.RegularExpressions;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>
/// Archiving, restoring and deleting a roadmap on the web console (SPEC.md §5.7).
/// </summary>
/// <remarks>
/// A GET describes and a POST acts, so each test names what the broker was asked and what it was not.
/// </remarks>
[Integration]
public sealed class ArchivingARoadmapTests
{
    private const string Stamp = "2026-12-03T09:00:00.0000000+00:00";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Uri Page(string page, long id) =>
        new($"/Roadmaps/{page}?project={RoadmapConsole.Project}&id={id}", UriKind.Relative);

    private static RoadmapConsole With(bool archived)
    {
        var console = new RoadmapConsole();

        console.Broker.Details[3] = new Wire.RoadmapDetail
        {
            Id = 3,
            Number = 2,
            Title = "Billing export, again",
            Revision = 4,
            ArchivedUtc = archived ? Stamp : string.Empty,
            Items = { new Wire.RoadmapItemDetail { Id = 1, Number = 1, Position = 1, Text = "Add CSV export", ConversationName = "rm2-1" } },
        };

        return console;
    }

    [Fact]
    public async Task A_roadmap_in_the_list_offers_Archive_and_the_archive_page_describes_it_before_a_post_archives_it()
    {
        using var console = With(archived: false);
        using var client = console.CreateClient();

        var roadmap = await client.GetStringAsync(Page("Roadmap", 3), Ct);
        Assert.Contains("/Roadmaps/Archive?project=alpha&amp;id=3", roadmap, StringComparison.Ordinal);
        Assert.DoesNotContain("/Roadmaps/Restore", roadmap, StringComparison.Ordinal);

        var described = await client.GetStringAsync(Page("Archive", 3), Ct);
        Assert.Contains("You can restore it", described, StringComparison.Ordinal);
        Assert.Empty(console.Broker.ArchivedAsked);

        using var response = await PostAsync(client, Page("Archive", 3), new Dictionary<string, string> { ["Revision"] = "4" });
        var body = await response.Content.ReadAsStringAsync(Ct);

        var asked = Assert.Single(console.Broker.ArchivedAsked);
        Assert.Equal(3, asked.Id);
        Assert.Equal(4, asked.Revision);
        Assert.Contains("Archived &#x27;Billing export, again&#x27;", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_archive_says_why_and_offers_the_form_again()
    {
        using var console = With(archived: false);
        console.Broker.Refuse = "The roadmap has changed since you read it.";
        using var client = console.CreateClient();

        using var response = await PostAsync(client, Page("Archive", 3), new Dictionary<string, string> { ["Revision"] = "4" });
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Contains("has changed since you read it", body, StringComparison.Ordinal);
        Assert.Contains("Archive it", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_archived_roadmap_is_read_only_and_offers_Restore_and_Delete()
    {
        using var console = With(archived: true);
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(Page("Roadmap", 3), Ct);

        Assert.Contains("/Roadmaps/Restore?project=alpha&amp;id=3", page, StringComparison.Ordinal);
        Assert.Contains("/Roadmaps/Delete?project=alpha&amp;id=3", page, StringComparison.Ordinal);
        Assert.DoesNotContain("/Roadmaps/Edit?", page, StringComparison.Ordinal);
        Assert.DoesNotContain("/Roadmaps/Check?", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<iframe class=\"item-frame\"", page, StringComparison.Ordinal);
        Assert.Contains("Restore the roadmap to start it", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_list_links_to_the_archived_roadmaps_which_offer_restore_and_delete()
    {
        using var console = With(archived: true);
        console.Broker.ArchivedRoadmaps.Add(new Wire.RoadmapSummary
        {
            Id = 3, Number = 2, Title = "Billing export, again", Revision = 4, LiveItems = 1, ArchivedUtc = Stamp,
        });
        using var client = console.CreateClient();

        var index = await client.GetStringAsync(new Uri($"/Roadmaps?project={RoadmapConsole.Project}", UriKind.Relative), Ct);
        Assert.Contains("Archived roadmaps (1)", index, StringComparison.Ordinal);

        var archived = await client.GetStringAsync(new Uri($"/Roadmaps/Archived?project={RoadmapConsole.Project}", UriKind.Relative), Ct);
        Assert.Contains("Billing export, again", archived, StringComparison.Ordinal);
        Assert.Contains("/Roadmaps/Restore?project=alpha&amp;id=3", archived, StringComparison.Ordinal);
        Assert.Contains("/Roadmaps/Delete?project=alpha&amp;id=3", archived, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Restoring_is_described_then_posted()
    {
        using var console = With(archived: true);
        using var client = console.CreateClient();

        var described = await client.GetStringAsync(Page("Restore", 3), Ct);
        Assert.Contains("exactly as it was", described, StringComparison.Ordinal);
        Assert.Empty(console.Broker.Restored);

        using var response = await PostAsync(client, Page("Restore", 3), new Dictionary<string, string> { ["Revision"] = "4" });

        Assert.Equal([3L], console.Broker.Restored);
    }

    [Fact]
    public async Task Deleting_says_what_goes_and_stays_and_deletes_only_with_the_title_typed_exactly()
    {
        using var console = With(archived: true);
        using var client = console.CreateClient();

        var described = await client.GetStringAsync(Page("Delete", 3), Ct);
        Assert.Contains("Every conversation its items began stays", described, StringComparison.Ordinal);
        Assert.Contains("cannot be undone", described, StringComparison.Ordinal);

        using (var wrong = await PostAsync(
            client, Page("Delete", 3), new Dictionary<string, string> { ["Revision"] = "4", ["Typed"] = "billing export, again" }))
        {
            Assert.Contains("is not the roadmap&#x27;s title", await wrong.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        Assert.Empty(console.Broker.Deleted);

        using var right = await PostAsync(
            client, Page("Delete", 3), new Dictionary<string, string> { ["Revision"] = "4", ["Typed"] = "Billing export, again" });

        var sent = Assert.Single(console.Broker.Deleted);
        Assert.Equal(3, sent.Id);
        Assert.Equal(4, sent.Revision);
        Assert.Equal("Billing export, again", sent.ConfirmTitle);
    }

    [Theory]
    [InlineData("Check")]
    [InlineData("Edit")]
    public async Task An_archived_roadmap_is_neither_checked_nor_edited_and_the_page_says_to_restore_it(string page)
    {
        using var console = With(archived: true);
        using var client = console.CreateClient();

        var shown = await client.GetStringAsync(Page(page, 3), Ct);

        Assert.Contains("Restore it first", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("<form method=\"post\"", shown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_roadmap_in_the_list_is_not_offered_for_deletion()
    {
        using var console = With(archived: false);
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(Page("Delete", 3), Ct);

        Assert.Contains("Archive it first", page, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"Typed\"", page, StringComparison.Ordinal);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, Uri path, Dictionary<string, string> fields)
    {
        using var opening = new HttpRequestMessage(HttpMethod.Get, path);
        using var page = await client.SendAsync(opening, Ct);

        var html = await page.Content.ReadAsStringAsync(Ct);
        var value = Regex.Match(
            html, """name="__RequestVerificationToken"[^>]*value="([^"]+)""", RegexOptions.None, TimeSpan.FromSeconds(2)).Groups[1].Value;

        Assert.NotEmpty(value);

        fields["__RequestVerificationToken"] = value;

        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields) };

        if (page.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            request.Headers.Add("Cookie", string.Join("; ", cookies.Select(c => c.Split(';')[0])));
        }

        return await client.SendAsync(request, Ct);
    }
}
