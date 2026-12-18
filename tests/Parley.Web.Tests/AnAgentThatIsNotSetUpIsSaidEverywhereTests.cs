using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Parley.Client;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>That every page a person looks at says why an agent that is not set up does nothing, and what fixes it (feature 065).</summary>
/// <remarks>The case it is for: an agent red in the graph for two days, each Start saying it had asked.</remarks>
[Integration]
public sealed partial class AnAgentThatIsNotSetUpIsSaidEverywhereTests
{
    private const string Reason = "its setup is out of date";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Utc(DateTimeOffset at) => at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static Wire.SetupProblem Old => new()
    {
        Kind = Wire.SetupProblemKind.OldFormat, Path = "C:/src/<b>billing</b>/.mcp.json", SinceUtc = Utc(DateTimeOffset.UtcNow.AddDays(-2)),
    };

    private static Wire.RegistryRow Billing(Wire.SetupProblem? setup) => new()
    {
        Name = "billing@devbox", Adapter = "mcp", Tier = Wire.AgentTier.Full, Status = Wire.AgentStatus.Active,
        Presence = Wire.AgentPresence.Startable, TurnsReported = true, LastTurnEndedUtc = Utc(DateTimeOffset.UtcNow.AddHours(-2)),
        SetupProblem = setup,
    };

    private static void Script(OneConsole console, Wire.SetupProblem? setup)
    {
        console.Shop.Registry.Add(Billing(setup));

        for (var id = 1; id <= 2; id++)
        {
            console.Shop.Messages.Add(new Wire.Message
            {
                Id = id, ExchangeId = id, Type = Wire.MessageType.Request, From = "human-user@shop", To = "billing@devbox",
                PayloadJson = """{"ask":"Any news on the rounding fix?"}""", ConversationId = "invoice-rounding",
                CreatedUtc = Utc(DateTimeOffset.UtcNow.AddHours(-id)),
            });
            console.Shop.Exchanges.Add(new Wire.ExchangeSnapshot
            {
                ExchangeId = id, State = Wire.ExchangeState.Open, OpenedUtc = Utc(DateTimeOffset.UtcNow.AddHours(-id)),
            });
            console.Shop.Edges.Add(new Wire.WaitingEdge { Waiter = "human-user@shop", WaitedOn = "billing@devbox", ExchangeId = id });
        }
    }

    private static async Task<string> GetAsync(HttpClient client, string page) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(new Uri(page, UriKind.Relative), Ct));

    [Fact]
    public async Task The_banner_gives_the_reason_the_command_and_what_waits()
    {
        using var console = new OneConsole();
        Script(console, Old);
        using var client = console.CreateClient();

        var raw = await client.GetStringAsync(new Uri("/Projects/Agent?project=shop&agent=billing@devbox", UriKind.Relative), Ct);
        var page = WebUtility.HtmlDecode(raw);

        Assert.Contains("billing’s setup is out of date on devbox", page, StringComparison.Ordinal);
        Assert.Contains("2 messages are waiting for it. Nothing is lost.", page, StringComparison.Ordinal);
        Assert.Contains("id=\"runner-OldFormat@devbox\"", page, StringComparison.Ordinal);
        Assert.Equal("parley repair billing", Tags().Replace(Command().Match(raw).Groups[1].Value, string.Empty));

        // A folder's name is somebody else's text, so it is never markup.
        Assert.DoesNotContain("<b>billing</b>", raw, StringComparison.Ordinal);

        // And the page's own State says why, with the way to the steps.
        Assert.Contains($"{Reason} · owes 2", page, StringComparison.Ordinal);
        Assert.Contains("data-runner-open=\"OldFormat@devbox\"", page, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/?tab=agents&by=held&handler=HeldUp")]
    [InlineData("/?tab=agents&handler=AgentTable")]
    [InlineData("/Graph")]
    public async Task Held_up_work_the_agents_list_and_the_graph_say_why_and_offer_what_to_do_instead_of_a_start(string page)
    {
        using var console = new OneConsole();
        Script(console, Old);
        using var client = console.CreateClient();

        var said = await GetAsync(client, page);

        Assert.Contains(Reason, said, StringComparison.Ordinal);
        Assert.Contains("data-runner-open=\"OldFormat@devbox\"", said, StringComparison.Ordinal);
        Assert.DoesNotContain("action=start", said, StringComparison.Ordinal);

        // The same agent set up is offered its start, so what is missing above is missing for this reason.
        console.Shop.Registry.Clear();
        console.Shop.Registry.Add(Billing(null));
        said = await GetAsync(client, page);
        Assert.DoesNotContain(Reason, said, StringComparison.Ordinal);
        Assert.DoesNotContain("data-runner-open", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_graphs_menu_puts_the_command_first()
    {
        using var console = new OneConsole();
        Script(console, Old);
        using var client = console.CreateClient();

        var said = await GetAsync(client, "/Graph");

        Assert.Contains("OWES 2 · SEE WHAT TO DO", said, StringComparison.Ordinal);
        Assert.Contains("Run this on devbox. It puts the setup right and starts billing.", said, StringComparison.Ordinal);
        Assert.Contains("See all the steps", said, StringComparison.Ordinal);
        Assert.Contains("owes 2 exchanges, not being worked on", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_start_that_its_setup_stops_is_answered_with_the_steps()
    {
        using var console = new OneConsole();
        Script(console, Old);
        console.Shop.NotSetUp = Old;
        using var client = console.CreateClient();

        var said = await PostAsync(client, "/Projects/Act?project=shop&action=start&subject=billing@devbox");

        Assert.Single(console.Shop.Started);
        Assert.Contains("billing was not started: its setup is out of date.", said, StringComparison.Ordinal);
        Assert.Contains("Parley read the file again just now, and it is still the old one. No turn was used, and nothing billing owes has changed.", said, StringComparison.Ordinal);
        Assert.Contains("data-setup-answer=\"OldFormat@devbox\"", said, StringComparison.Ordinal);
        Assert.Contains("keeps all 2 until billing answers them", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Start_everything_asks_for_it_and_says_why_it_did_not_start()
    {
        using var console = new OneConsole();
        Script(console, Old);
        console.Shop.NotSetUp = Old;
        using var client = console.CreateClient();

        Assert.Contains("billing@devbox starts once its setup is fixed (2 waiting).", await GetAsync(client, "/StartHeld"), StringComparison.Ordinal);

        // No button while nothing else can start; a press made from a page drawn earlier still reads it again.
        var token = await TokenAsync(client, "/Projects/Act?project=shop&action=start&subject=billing@devbox");
        using var answer = await client.PostAsync(
            new Uri("/StartHeld", UriKind.Relative), new FormUrlEncodedContent([new("__RequestVerificationToken", token)]), Ct);
        var said = WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync(Ct));

        Assert.Contains("It was not started: its setup is out of date.", said, StringComparison.Ordinal);
        Assert.Contains("data-runner-open=\"OldFormat@devbox\"", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_conversation_says_it_of_messages_it_never_collected()
    {
        using var console = new OneConsole();
        Script(console, Old);
        using var client = console.CreateClient();

        var said = await GetAsync(client, "/Conversations/Detail?project=shop&id=invoice-rounding");

        Assert.Contains("billing@devbox is not working: its setup is out of date.", said, StringComparison.Ordinal);
        Assert.Contains("It has not collected your 2 messages yet. They are kept.", said, StringComparison.Ordinal);
        Assert.DoesNotContain("aria-label=\"Start it: billing@devbox\"", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_move_nobody_committed_is_a_note_on_its_page_and_no_banner()
    {
        using var console = new OneConsole();
        var row = Billing(null);
        row.UncommittedMove = true;
        row.Workspace = "C:/src/billing";
        console.Shop.Registry.Add(row);
        using var client = console.CreateClient();

        var said = await GetAsync(client, "/Projects/Agent?project=shop&agent=billing@devbox");

        Assert.Contains("billing’s new .mcp.json is not committed.", said, StringComparison.Ordinal);
        Assert.DoesNotContain("data-runner-banner=", said, StringComparison.Ordinal);
    }

    private static async Task<string> TokenAsync(HttpClient client, string page) =>
        Token().Match(await client.GetStringAsync(new Uri(page, UriKind.Relative), Ct)).Groups[1].Value;

    private static async Task<string> PostAsync(HttpClient client, string page)
    {
        using var answer = await client.PostAsync(
            new Uri(page, UriKind.Relative), new FormUrlEncodedContent([new("__RequestVerificationToken", await TokenAsync(client, page))]), Ct);

        return WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync(Ct));
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    [GeneratedRegex("data-runner-command>(.*?)</code>")]
    private static partial Regex Command();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();

    private sealed class OneConsole : WebApplicationFactory<Program>
    {
        public ScriptedExport Shop { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder) =>
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<BrokerDirectory>();
                services.AddSingleton(_ => new BrokerDirectory(
                    [new ProjectSettings(ProjectName.Create("shop"), "shop.db", "http://127.0.0.1:5405", null)],
                    address => GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpHandler = Shop, DisposeHttpClient = false })));
            });
    }
}
