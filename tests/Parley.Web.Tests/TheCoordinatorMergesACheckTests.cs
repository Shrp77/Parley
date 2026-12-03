using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>
/// The project's coordinator on the web console: named on an agent's page, offered on a roadmap check, picked first on
/// the Merge page, and Merge now (SPEC.md §5.7, feature 046).
/// </summary>
/// <remarks>
/// Every GET is shown to send nothing, and every act is read off what the broker was asked, never off what the page says.
/// </remarks>
[Integration]
public sealed class TheCoordinatorMergesACheckTests
{
    private const string Check = "roadmap-1-check-20261203-1016";

    private static readonly Uri CheckPage = new($"/Roadmaps/Check?project={RoadmapConsole.Project}&id=1", UriKind.Relative);

    private static readonly Uri MergePage =
        new($"/Roadmaps/Merge?project={RoadmapConsole.Project}&id=1&from={Check}", UriKind.Relative);

    private static readonly Uri OrdersPage =
        new($"/Projects/Agent?project={RoadmapConsole.Project}&agent=orders@test", UriKind.Relative);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Person => "human-user@" + RoadmapConsole.Project;

    private static RoadmapConsole Console(string coordinator = "")
    {
        var console = new RoadmapConsole();
        var detail = new Wire.RoadmapDetail { Id = 1, Number = 1, Title = "Billing export", Revision = 1 };

        detail.Items.Add(new Wire.RoadmapItemDetail
        {
            Id = 1, Number = 1, Position = 1, Text = "Add CSV export", IntendedAgent = "billing@test", ConversationName = "rm1-1",
            Facts = new Wire.ItemFacts { ConversationExists = false },
        });
        console.Broker.Details[1] = detail;
        console.Broker.Roadmaps.Add(new Wire.RoadmapSummary { Id = 1, Number = 1, Title = "Billing export", Revision = 1, LiveItems = 1 });
        console.Broker.Seats = true;
        console.Broker.Coordinator = coordinator;

        foreach (var (name, adapter) in new[]
        {
            ("billing@test", "claude-code"), ("orders@test", "claude-code"),
            (Person, "parley-console"), ("parley-facilitator@" + RoadmapConsole.Project, "parley-facilitator"),
        })
        {
            console.Broker.Registry.Add(new Wire.RegistryRow
            {
                Name = name, Adapter = adapter, Tier = Wire.AgentTier.Full, Status = Wire.AgentStatus.Active,
            });
        }

        console.Broker.ExportMessages.Add(new Wire.Message
        {
            Id = 11, ExchangeId = 11, Type = Wire.MessageType.Result, From = "billing@test", To = Person, ResponderModel = "test",
            PayloadJson = "{\"outcomes\":[{\"id\":\"request\",\"outcome\":\"answered\",\"text\":\"Item 1 is done.\"}]}",
            ConversationId = Check, CreatedUtc = "2026-12-03T10:17:00Z",
        });
        console.Broker.Conversations.Add(new Wire.ConversationSummary
        {
            ConversationId = Check, Messages = 1, FirstActivityUtc = "2026-12-03T10:16:00Z", LastActivityUtc = "2026-12-03T10:17:00Z",
        });

        return console;
    }

    private static string TokenIn(string html) =>
        Regex.Match(html, """name="__RequestVerificationToken"[^>]*value="([^"]+)""", RegexOptions.None, TimeSpan.FromSeconds(2)).Groups[1].Value;

    [Fact]
    public async Task The_check_page_says_the_coordinator_merges_shows_its_words_and_records_nothing_on_a_GET()
    {
        using var console = Console(coordinator: "orders@test");
        using var client = console.CreateClient();

        var page = WebUtility.HtmlDecode(await client.GetStringAsync(CheckPage, Ct));

        Assert.Contains("Send the answers to orders@test to merge", page, StringComparison.Ordinal);
        Assert.Matches(new Regex("""name="Merge" value="true" checked""", RegexOptions.None, TimeSpan.FromSeconds(2)), page);
        Assert.Contains("Roadmap merge: \"Billing export\"", page, StringComparison.Ordinal);
        Assert.Empty(console.Broker.ChecksBegun);
        Assert.Empty(console.Broker.Requested);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Sending_records_the_check_after_its_Requests_with_the_merge_as_the_person_left_it(bool merge)
    {
        using var console = Console(coordinator: "orders@test");
        using var client = console.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var token = TokenIn(await client.GetStringAsync(CheckPage, Ct));
        var form = new Dictionary<string, string> { ["__RequestVerificationToken"] = token, ["Says"] = "How does it stand?" };

        if (merge)
        {
            form["Merge"] = "true";
        }

        using var posted = await client.PostAsync(CheckPage, new FormUrlEncodedContent(form), Ct);

        Assert.Equal(HttpStatusCode.Redirect, posted.StatusCode);
        Assert.NotEmpty(console.Broker.Requested);

        var begun = Assert.Single(console.Broker.ChecksBegun);

        Assert.Equal(1, begun.RoadmapId);
        Assert.Equal(console.Broker.Requested[0].ConversationId, begun.ConversationId);
        Assert.Equal(merge, begun.Merge);

        if (merge)
        {
            Assert.Contains($"conversation_id: \"{begun.ConversationId}\"", begun.Opening, StringComparison.Ordinal);
            Assert.EndsWith("The answers:\n\n", begun.Opening, StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(begun.Opening);
        }
    }

    [Fact]
    public async Task With_no_coordinator_the_check_page_says_so_and_never_records_a_merge()
    {
        using var console = Console();
        using var client = console.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var html = await client.GetStringAsync(CheckPage, Ct);

        Assert.Contains("has no coordinator", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"Merge\"", html, StringComparison.Ordinal);

        using var posted = await client.PostAsync(
            CheckPage,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = TokenIn(html), ["Says"] = "How does it stand?", ["Merge"] = "true",
            }),
            Ct);

        Assert.False(Assert.Single(console.Broker.ChecksBegun).Merge);
    }

    [Fact]
    public async Task The_merge_page_picks_the_coordinator_first_and_says_how_the_check_stands()
    {
        using var console = Console(coordinator: "orders@test");
        console.Broker.Checks[Check] = new Wire.RoadmapCheckReply
        {
            Found = true, RoadmapId = 1, Merge = true, Asked = { "billing@test", "orders@test" }, WaitingOn = { "orders@test" },
        };

        using var client = console.CreateClient();

        var page = WebUtility.HtmlDecode(await client.GetStringAsync(MergePage, Ct));

        Assert.Matches(new Regex("""name="Merger" value="orders@test" checked""", RegexOptions.None, TimeSpan.FromSeconds(2)), page);
        Assert.Contains("Waiting on orders@test.", page, StringComparison.Ordinal);
        Assert.Contains("Send orders@test the answers now", page, StringComparison.Ordinal);
        Assert.Empty(console.Broker.MergedNow);
    }

    [Fact]
    public async Task Merge_now_asks_the_broker_and_opens_the_conversation()
    {
        using var console = Console(coordinator: "orders@test");
        console.Broker.Checks[Check] = new Wire.RoadmapCheckReply { Found = true, RoadmapId = 1, Merge = true, WaitingOn = { "orders@test" } };

        using var client = console.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var token = TokenIn(await client.GetStringAsync(MergePage, Ct));

        using var posted = await client.PostAsync(
            new Uri(MergePage + "&handler=Now", UriKind.Relative),
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }),
            Ct);

        Assert.Equal(HttpStatusCode.Redirect, posted.StatusCode);
        Assert.Equal([Check], console.Broker.MergedNow);
        Assert.Empty(console.Broker.Requested);
    }

    [Fact]
    public async Task A_merged_check_offers_no_merge_now_and_the_roadmap_page_says_it_merged()
    {
        using var console = Console(coordinator: "orders@test");
        console.Broker.Checks[Check] = new Wire.RoadmapCheckReply { Found = true, RoadmapId = 1, Merge = true, MergedExchange = 40 };

        using var client = console.CreateClient();

        var merge = WebUtility.HtmlDecode(await client.GetStringAsync(MergePage, Ct));
        var roadmap = WebUtility.HtmlDecode(await client.GetStringAsync(
            new Uri($"/Roadmaps/Roadmap?project={RoadmapConsole.Project}&id=1", UriKind.Relative), Ct));

        Assert.DoesNotContain("the answers now", merge, StringComparison.Ordinal);
        Assert.Contains("exchange #40", roadmap, StringComparison.Ordinal);

        // Merging by hand, with any agent, stays offered.
        Assert.Contains($"from={Check}", roadmap, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_check_that_could_not_merge_says_why_on_the_roadmap_page()
    {
        using var console = Console();
        console.Broker.Checks[Check] = new Wire.RoadmapCheckReply { Found = true, RoadmapId = 1, Merge = true, Problem = "no_coordinator" };

        using var client = console.CreateClient();

        var roadmap = WebUtility.HtmlDecode(await client.GetStringAsync(
            new Uri($"/Roadmaps/Roadmap?project={RoadmapConsole.Project}&id=1", UriKind.Relative), Ct));

        Assert.Contains("Ready to merge by hand. The project has no coordinator", roadmap, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "Make coordinator", "action=coordinate")]
    [InlineData("orders@test", "Stop coordinating", "action=uncoordinate")]
    public async Task The_agent_page_offers_naming_or_clearing_it_and_says_it_coordinates(string coordinator, string offered, string link)
    {
        using var console = Console(coordinator);
        using var client = console.CreateClient();

        var page = WebUtility.HtmlDecode(await client.GetStringAsync(OrdersPage, Ct));

        Assert.Contains(offered, page, StringComparison.Ordinal);
        Assert.Contains(link + "&subject=orders@test", page, StringComparison.Ordinal);
        Assert.Equal(coordinator.Length > 0, page.Contains("data-coordinator", StringComparison.Ordinal));
        Assert.Empty(console.Broker.CoordinatorsSet);
    }

    [Fact]
    public async Task Parley_and_the_person_are_never_offered_as_coordinator()
    {
        using var console = Console();
        using var client = console.CreateClient();

        foreach (var who in new[] { "parley-facilitator@" + RoadmapConsole.Project, Person })
        {
            var page = await client.GetStringAsync(
                new Uri($"/Projects/Agent?project={RoadmapConsole.Project}&agent={who}", UriKind.Relative), Ct);

            Assert.DoesNotContain("action=coordinate", page, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Naming_it_is_described_on_the_GET_and_done_only_on_the_POST()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var act = new Uri($"/Projects/Act?project={RoadmapConsole.Project}&action=coordinate&subject=orders@test", UriKind.Relative);
        var html = await client.GetStringAsync(act, Ct);

        Assert.Contains("becomes the coordinator of", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        Assert.Empty(console.Broker.CoordinatorsSet);

        using var posted = await client.PostAsync(
            act, new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = TokenIn(html) }), Ct);

        Assert.Equal("orders@test", Assert.Single(console.Broker.CoordinatorsSet).Agent);
        Assert.Contains("is the coordinator now", WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Clearing_it_clears_only_the_agent_the_page_named()
    {
        using var console = Console(coordinator: "billing@test");
        using var client = console.CreateClient();

        var act = new Uri($"/Projects/Act?project={RoadmapConsole.Project}&action=uncoordinate&subject=orders@test", UriKind.Relative);

        using var posted = await client.PostAsync(
            act,
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = TokenIn(await client.GetStringAsync(act, Ct)) }),
            Ct);

        Assert.Empty(console.Broker.CoordinatorsSet);
        Assert.Equal("billing@test", console.Broker.Coordinator);
        Assert.Contains("is not the coordinator", WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
    }
}
