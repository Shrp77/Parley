using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Grpc.Net.Client;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Parley.Client;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>A page open across an update of the console can still send, and shows an agent another project set to work.</summary>
/// <remarks>
/// The person, exchanges #223 and #225: after an update every send from an open page was refused, because a form's token was tied
/// to the folder the console ran from and an installed tool's folder carries its version. Retry posted the same token again, the
/// page blamed the connection, and each read of the transcript scrolled the unsent message away.
/// </remarks>
[Integration]
public sealed partial class ASendOutlivesAnUpdateOfTheConsoleTests
{
    private const string Orders = "orders@test";
    private static readonly Uri Conversation = new("/Conversations/Detail?project=alpha&id=shared", UriKind.Relative);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("""<div class="work-agent[^>]*id="work-orders@test-\d+".*?</li>""", RegexOptions.Singleline)]
    private static partial Regex WorkingRow();

    [Fact]
    public void A_forms_token_is_tied_to_the_console_and_not_to_the_folder_it_runs_from()
    {
        using var console = new RoadmapConsole();

        var options = console.Services.GetRequiredService<IOptions<DataProtectionOptions>>().Value;

        Assert.Equal("Parley.Web", options.ApplicationDiscriminator);
    }

    [Fact]
    public async Task A_refused_form_can_be_given_a_new_token_and_sent()
    {
        using var console = TwoProjects.One();
        using var client = console.CreateClient();

        using var stale = Words("from another console");
        using var refused = await client.PostAsync(Conversation, stale, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Empty(console.Alpha.Requested);

        using var answer = JsonDocument.Parse(await client.GetStringAsync(new Uri("/?handler=FormToken", UriKind.Relative), Ct));

        Assert.Equal("__RequestVerificationToken", answer.RootElement.GetProperty("name").GetString());

        using var renewed = Words(answer.RootElement.GetProperty("value").GetString()!);
        using var sent = await client.PostAsync(Conversation, renewed, Ct);

        Assert.Equal("all", Assert.Single(sent.Headers.GetValues(Parley.Web.Pages.Conversations.DetailModel.SendHeader)));
        Assert.Single(console.Alpha.Requested);
    }

    [Fact]
    public async Task The_token_is_not_given_to_another_site()
    {
        using var console = TwoProjects.One();
        using var client = console.CreateClient();
        using var asked = new HttpRequestMessage(HttpMethod.Get, "/?handler=FormToken");

        asked.Headers.Add("Sec-Fetch-Site", "cross-site");

        using var answer = await client.SendAsync(asked, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode);
    }

    [Fact]
    public async Task An_agent_at_work_for_another_project_is_shown_working_where_it_owes_an_answer()
    {
        using var console = TwoProjects.Two();
        using var client = console.CreateClient();

        Assert.DoesNotMatch(WorkingRow(), await client.GetStringAsync(Conversation, Ct));

        console.Beta.Registry.Single().TurnRunningSinceUtc = DateTimeOffset.UtcNow.AddMinutes(-3).ToString("O");

        Assert.Contains(">3m</span>", WorkingRow().Match(await client.GetStringAsync(Conversation, Ct)).Value, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_list_of_people_says_it_of_an_agent_that_owes_nothing_here()
    {
        using var console = TwoProjects.Two();
        using var client = console.CreateClient();

        console.Alpha.Edges.Clear();
        console.Alpha.ExportExchanges[0].State = Wire.ExchangeState.Closed;
        Assert.DoesNotContain("working 3m", await client.GetStringAsync(Conversation, Ct), StringComparison.Ordinal);

        console.Beta.Registry.Single().TurnRunningSinceUtc = DateTimeOffset.UtcNow.AddMinutes(-3).ToString("O");

        var page = await client.GetStringAsync(Conversation, Ct);

        Assert.Contains("working 3m", page, StringComparison.Ordinal);
        Assert.DoesNotMatch(WorkingRow(), page);
    }

    [Fact]
    public async Task The_Inbox_says_the_same_of_it_and_notices_when_it_starts()
    {
        using var console = TwoProjects.Two();
        using var client = console.CreateClient();
        var flight = new Uri("/Inbox?view=flight", UriKind.Relative);
        var digest = new Uri("/Inbox?handler=Digest", UriKind.Relative);

        Assert.Contains("No turn is running, and it has not replied.", await client.GetStringAsync(flight, Ct), StringComparison.Ordinal);
        Assert.Contains("orders@test=Idle", await client.GetStringAsync(digest, Ct), StringComparison.Ordinal);

        console.Beta.Registry.Single().TurnRunningSinceUtc = DateTimeOffset.UtcNow.AddMinutes(-3).ToString("O");

        var page = await client.GetStringAsync(flight, Ct);

        Assert.Contains("A turn has been running since", page, StringComparison.Ordinal);
        Assert.DoesNotContain("No turn is running, and it has not replied.", page, StringComparison.Ordinal);
        Assert.Contains("orders@test=Working", await client.GetStringAsync(digest, Ct), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/?handler=AgentTable&tab=agents&project=alpha", "<dd>working 3m</dd>")]
    [InlineData("/?handler=AgentTable", "alpha</a>: ◆ working 3m")]
    [InlineData("/Projects/Agent?project=alpha&agent=orders@test", "◆ working 3m")]
    public async Task A_list_of_a_projects_agents_says_the_same_of_it(string address, string working)
    {
        using var console = TwoProjects.Two();
        using var client = console.CreateClient();
        var page = new Uri(address, UriKind.Relative);

        Assert.DoesNotContain(working, WebUtility.HtmlDecode(await client.GetStringAsync(page, Ct)), StringComparison.Ordinal);

        console.Beta.Registry.Single().TurnRunningSinceUtc = DateTimeOffset.UtcNow.AddMinutes(-3).ToString("O");

        Assert.Contains(working, WebUtility.HtmlDecode(await client.GetStringAsync(page, Ct)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_project_that_does_not_answer_costs_the_conversation_nothing()
    {
        using var console = TwoProjects.Two();
        using var client = console.CreateClient();

        console.Beta.FailsOn = "/parley.v1.Operators/DescribeRegistry";

        var page = await client.GetStringAsync(Conversation, Ct);

        Assert.Contains("id=\"composer\"", page, StringComparison.Ordinal);
        Assert.DoesNotMatch(WorkingRow(), page);
    }

    [Fact]
    public void Both_boxes_send_through_the_one_that_renews_a_token_once()
    {
        var layout = ScriptSource.Code(ScriptSource.Page("src/Parley.Web/Pages/Shared/_Layout.cshtml"), "window.parleyPost =");

        ScriptSource.Once(layout, "if (reply.status !== 400) { return reply; }", "a post is repeated for something other than a refused token");
        ScriptSource.Once(layout, "data.set(token.name, token.value);", "the post sent again carries the token that was refused");

        foreach (var name in new[] { "Inbox", "Conversations/Detail" })
        {
            var page = ScriptSource.Page($"src/Parley.Web/Pages/{name}.cshtml");

            Assert.Contains("window.parleyPost(", page, StringComparison.Ordinal);
            Assert.DoesNotContain("method: \"POST\"", page, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void What_the_page_adds_is_put_back_before_it_decides_where_to_scroll()
    {
        var page = ScriptSource.Page("src/Parley.Web/Pages/Conversations/Detail.cshtml");
        var follow = ScriptSource.Code(page, "function apply(fresh, freshSide, freshWork, freshState)");
        var apply = ScriptSource.Once(follow, "function apply(fresh, freshSide, freshWork, freshState)", "the follow no longer has an apply");
        var back = follow.IndexOf("new CustomEvent(\"parley:followed\")", apply, StringComparison.Ordinal);

        Assert.True(back > 0, "nothing says the transcript was replaced");
        Assert.True(back < follow.IndexOf("tail();", apply, StringComparison.Ordinal), "the page scrolls before the unsent message is back");

        // A picture has no height until it loads, so a new copy of each one moves everything below it after the page has scrolled.
        var placed = ScriptSource.Once(follow, "region.replaceChildren.apply(region, moved(fresh));", "the read is put in some other way");
        Assert.True(
            placed < ScriptSource.Once(follow, "img.replaceWith(drawn.splice(at, 1)[0]);", "pictures already drawn are loaded again"),
            "the pictures go into the read's own document, which loads them again");
    }

    private static MultipartFormDataContent Words(string token) => new()
    {
        { new StringContent(token), "__RequestVerificationToken" },
        { new StringContent("Please look at the worktrees."), "Says" },
        { new StringContent(Orders), "Targets" },
    };

    /// <summary>A console over one project or two, with one agent in each that is the same one.</summary>
    private sealed class TwoProjects : WebApplicationFactory<Program>
    {
        private const string Identity = "0b6f2d6e-5c1c-4b7e-9a51-2f4f6f0c9d11";
        private readonly bool _two;

        private TwoProjects(bool two)
        {
            _two = two;
            Alpha.Seats = true;
            Alpha.Registry.Add(new Wire.RegistryRow
            {
                Name = "human-user@alpha",
                Adapter = "parley-console",
                Tier = Wire.AgentTier.Full,
                Status = Wire.AgentStatus.Active,
            });
            Alpha.Registry.Add(Agent());
            Beta.Registry.Add(Agent());
            Alpha.Conversations.Add(new Wire.ConversationSummary { ConversationId = "shared", HasOpenExchange = true });
            Alpha.ExportMessages.Add(new Wire.Message
            {
                Id = 10,
                ExchangeId = 1,
                Type = Wire.MessageType.Request,
                From = "human-user@alpha",
                To = Orders,
                ResponderModel = "human-user",
                PayloadJson = """{"ask":"Is anybody there?"}""",
                ConversationId = "shared",
                CreatedUtc = "2026-12-14T15:00:36Z",
                DeliveredUtc = "2026-12-14T15:00:40Z",
            });
            Alpha.ExportExchanges.Add(new Wire.ExchangeSnapshot
            {
                ExchangeId = 1,
                State = Wire.ExchangeState.Open,
                OpenedUtc = "2026-12-14T15:00:36Z",
            });
            Alpha.Edges.Add(new Wire.WaitingEdge { Waiter = "human-user@alpha", WaitedOn = Orders, ExchangeId = 1 });
        }

        public RoadmapBroker Alpha { get; } = new();

        public RoadmapBroker Beta { get; } = new();

        public static TwoProjects One() => new(two: false);

        public static TwoProjects Two() => new(two: true);

        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.ConfigureServices(services =>
        {
            services.RemoveAll<BrokerDirectory>();

            ProjectSettings[] projects =
            [
                new(ProjectName.Create("alpha"), "alpha.db", "http://127.0.0.1:5407", null),
                new(ProjectName.Create("beta"), "beta.db", "http://127.0.0.1:5408", null),
            ];

            services.AddSingleton(_ => new BrokerDirectory(
                _two ? projects : projects[..1],
                address => GrpcChannel.ForAddress(
                    address,
                    new GrpcChannelOptions { HttpHandler = address.EndsWith('7') ? Alpha : Beta, DisposeHttpClient = false })));
        });

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);

            if (disposing)
            {
                Alpha.Dispose();
                Beta.Dispose();
            }
        }

        private static Wire.RegistryRow Agent() => new()
        {
            Name = Orders,
            Adapter = "mcp",
            Tier = Wire.AgentTier.Full,
            Status = Wire.AgentStatus.Active,
            Presence = Wire.AgentPresence.Running,
            Connected = true,
            TurnsReported = true,
            Identity = Identity,
        };
    }
}
