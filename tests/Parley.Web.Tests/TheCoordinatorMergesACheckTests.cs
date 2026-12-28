using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>
/// The project's coordinator on the web console: named on an agent's page or in the Coordinator column of the project's Agents grid, offered on a roadmap check, picked first on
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

        var page = await client.GetStringAsync(MergePage, Ct);
        var token = TokenIn(page);

        // The address the button itself posts to: it once named neither the project nor the check, and the press did nothing.
        var form = Regex.Match(page, "<form[^>]*class=\"check-merge\"[^>]*>", RegexOptions.None, TimeSpan.FromSeconds(2)).Value;
        var action = WebUtility.HtmlDecode(Regex.Match(form, "action=\"([^\"]*)\"", RegexOptions.None, TimeSpan.FromSeconds(2)).Groups[1].Value);

        using var posted = await client.PostAsync(
            new Uri(action, UriKind.Relative),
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
    public async Task The_page_that_refuses_merge_now_does_not_send_its_own_message_to_that_button()
    {
        // As the conversation's message box (exchange 428): a form with no address is given the one the page was asked for.
        using var console = Console(coordinator: "orders@test");
        console.Broker.Checks[Check] = new Wire.RoadmapCheckReply { Found = true, RoadmapId = 1, Merge = true, MergedExchange = 40 };

        using var client = console.CreateClient();
        var token = TokenIn(await client.GetStringAsync(MergePage, Ct));

        using var posted = await client.PostAsync(
            new Uri(MergePage + "&handler=Now", UriKind.Relative),
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }),
            Ct);
        var form = Regex.Match(
            await posted.Content.ReadAsStringAsync(Ct), "<form[^>]*class=\"move-form\"[^>]*>", RegexOptions.None, TimeSpan.FromSeconds(2)).Value;

        Assert.Contains($"from={Check}", form, StringComparison.Ordinal);
        Assert.DoesNotContain("handler", form, StringComparison.OrdinalIgnoreCase);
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
    public async Task A_conversation_named_like_a_check_that_the_broker_never_recorded_is_said_as_that_after_the_real_ones()
    {
        using var console = Console(coordinator: "orders@test");
        console.Broker.Checks[Check] = new Wire.RoadmapCheckReply { Found = true, RoadmapId = 1, Merge = true, MergedExchange = 40 };

        // An agent can open a conversation under any free name, including one shaped like a check.
        console.Broker.Conversations.Insert(0, new Wire.ConversationSummary
        {
            ConversationId = "roadmap-1-check-20261203-2359", Messages = 1,
            FirstActivityUtc = "2026-12-03T23:59:00Z", LastActivityUtc = "2026-12-03T23:59:00Z",
        });

        using var client = console.CreateClient();

        var roadmap = WebUtility.HtmlDecode(await client.GetStringAsync(
            new Uri($"/Roadmaps/Roadmap?project={RoadmapConsole.Project}&id=1", UriKind.Relative), Ct));

        var real = roadmap.IndexOf("exchange #40", StringComparison.Ordinal);
        var named = roadmap.IndexOf("Not recorded as a check of yours", StringComparison.Ordinal);

        Assert.True(real >= 0, "the recorded check was not listed");
        Assert.True(named > real, "the unrecorded conversation was not listed after the recorded check");
    }

    [Fact]
    public async Task The_merge_page_never_quotes_the_coordinators_answer_to_a_merge_and_says_the_merge_still_goes()
    {
        using var console = Console(coordinator: "orders@test");
        console.Broker.Checks[Check] = new Wire.RoadmapCheckReply { Found = true, RoadmapId = 1, Merge = true, WaitingOn = { "orders@test" } };

        // A merge Request to orders in the check's conversation, and orders' Result to it.
        console.Broker.ExportMessages.Add(new Wire.Message
        {
            Id = 20, ExchangeId = 20, Type = Wire.MessageType.Request, From = Person, To = "orders@test", ResponderModel = "parley:merge",
            PayloadJson = "{\"ask\":\"Roadmap merge\"}", ConversationId = Check, CreatedUtc = "2026-12-03T10:18:00Z",
        });
        console.Broker.ExportMessages.Add(new Wire.Message
        {
            Id = 21, ExchangeId = 20, Type = Wire.MessageType.Result, From = "orders@test", To = Person, ResponderModel = "test",
            PayloadJson = "{\"outcomes\":[{\"id\":\"request\",\"outcome\":\"done\",\"text\":\"Proposed the revision.\"}]}",
            ConversationId = Check, CreatedUtc = "2026-12-03T10:19:00Z",
        });

        using var client = console.CreateClient();

        var page = WebUtility.HtmlDecode(await client.GetStringAsync(MergePage, Ct));

        Assert.Contains("> Item 1 is done.", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Proposed the revision.", page, StringComparison.Ordinal);
        Assert.Contains("data-merge-still-goes", page, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("retire")]
    [InlineData("purge")]
    public async Task Retiring_or_purging_the_coordinator_says_it_clears_it(string action)
    {
        using var console = Console(coordinator: "orders@test");
        using var client = console.CreateClient();

        var coordinating = WebUtility.HtmlDecode(await client.GetStringAsync(
            new Uri($"/Projects/Act?project={RoadmapConsole.Project}&action={action}&subject=orders@test", UriKind.Relative), Ct));
        var other = await client.GetStringAsync(
            new Uri($"/Projects/Act?project={RoadmapConsole.Project}&action={action}&subject=billing@test", UriKind.Relative), Ct);

        Assert.Contains("is this project's coordinator", coordinating, StringComparison.Ordinal);
        Assert.DoesNotContain("data-coordinating", other, StringComparison.Ordinal);
    }

    [Fact]
    public async Task All_Agents_marks_the_coordinator_in_the_project_it_coordinates()
    {
        using var console = Console(coordinator: "orders@test");
        using var client = console.CreateClient();

        var table = await client.GetStringAsync(new Uri("/?tab=agents&handler=AgentTable", UriKind.Relative), Ct);

        var orders = table.IndexOf("data-agent=\"orders@test\"", StringComparison.Ordinal);
        var billing = table.IndexOf("data-agent=\"billing@test\"", StringComparison.Ordinal);

        Assert.True(orders >= 0 && billing >= 0, "the table did not list both agents");
        Assert.Single(Regex.Matches(table, "data-coordinator", RegexOptions.None, TimeSpan.FromSeconds(2)));

        var mark = table.IndexOf("data-coordinator", StringComparison.Ordinal);
        Assert.True(orders < billing ? mark > orders && mark < billing : mark > orders, "the mark is not on orders' row");
    }

    private static readonly Uri ProjectAgents = new($"/?tab=agents&project={RoadmapConsole.Project}", UriKind.Relative);

    private static readonly Uri ProjectAgentTable =
        new($"/?tab=agents&project={RoadmapConsole.Project}&handler=AgentTable", UriKind.Relative);

    private static readonly Uri CoordinatorPost = new("/?handler=Coordinator", UriKind.Relative);

    [Fact]
    public async Task The_projects_Agents_grid_has_a_Coordinator_column_that_names_or_clears_with_one_click()
    {
        using var console = Console(coordinator: "orders@test");
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(ProjectAgents, Ct);
        var table = await client.GetStringAsync(ProjectAgentTable, Ct);

        Assert.Contains(">Coordinator</span>", page, StringComparison.Ordinal);
        Assert.Contains("id=\"coordinator-pick\"", page, StringComparison.Ordinal);
        Assert.Contains($"name=\"CoordinatorProject\" value=\"{RoadmapConsole.Project}\"", page, StringComparison.Ordinal);

        // Each cell says which way it goes: the coordinator's row clears, every other agent's row names.
        Assert.Contains("form=\"coordinator-pick\" name=\"Uncoordinate\" value=\"orders@test\"", table, StringComparison.Ordinal);
        Assert.Contains("form=\"coordinator-pick\" name=\"Coordinate\" value=\"billing@test\"", table, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"Coordinate\" value=\"orders@test\"", table, StringComparison.Ordinal);
        Assert.Empty(console.Broker.CoordinatorsSet);
    }

    [Fact]
    public async Task All_Agents_has_no_Coordinator_column_because_a_coordinator_is_one_projects()
    {
        using var console = Console(coordinator: "orders@test");
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri("/?tab=agents", UriKind.Relative), Ct);
        var table = await client.GetStringAsync(new Uri("/?tab=agents&handler=AgentTable", UriKind.Relative), Ct);

        Assert.DoesNotContain("coordinator-pick", page, StringComparison.Ordinal);
        Assert.DoesNotContain("coordinator-pick", table, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_click_in_the_Coordinator_column_names_the_agent_and_returns_to_the_projects_Agents()
    {
        using var console = Console(coordinator: "orders@test");
        using var client = console.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var posted = await client.PostAsync(
            CoordinatorPost,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = TokenIn(await client.GetStringAsync(ProjectAgents, Ct)),
                ["CoordinatorProject"] = RoadmapConsole.Project,
                ["Coordinate"] = "billing@test",
            }),
            Ct);

        Assert.Equal(HttpStatusCode.Redirect, posted.StatusCode);
        Assert.Contains($"project={RoadmapConsole.Project}", posted.Headers.Location?.OriginalString, StringComparison.Ordinal);
        Assert.Equal("billing@test", Assert.Single(console.Broker.CoordinatorsSet).Agent);
    }

    [Fact]
    public async Task A_click_on_a_check_drawn_before_somebody_else_was_named_unnames_nobody()
    {
        using var console = Console(coordinator: "billing@test");
        using var client = console.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var posted = await client.PostAsync(
            CoordinatorPost,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = TokenIn(await client.GetStringAsync(ProjectAgents, Ct)),
                ["CoordinatorProject"] = RoadmapConsole.Project,
                ["Uncoordinate"] = "orders@test",
            }),
            Ct);

        Assert.Equal(HttpStatusCode.Redirect, posted.StatusCode);
        Assert.Empty(console.Broker.CoordinatorsSet);
        Assert.Equal("billing@test", console.Broker.Coordinator);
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
