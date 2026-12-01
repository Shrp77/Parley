using System.Globalization;
using System.Net;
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

/// <summary>All Agents' Held-up work lists every agent holding up work, across every project, with each exchange it owes and
/// links to the pages that act on it (feature 044).</summary>
/// <remarks>
/// <para>
/// The owner, exchange #71: "It's possible some of the work has been OBE (Overcome By Events)". So each piece says enough to
/// judge it (where it is, who asked, what, how long ago) and offers what the console already has, each behind its page's
/// confirmation: open it, move it, close its conversation, or start the agent.
/// </para>
/// <para>
/// Stalled is the graph's rule, never a second copy: an agent at work is not listed whatever it owes.
/// </para>
/// </remarks>
[Integration]
public sealed class HeldUpWorkTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Utc(DateTimeOffset at) => at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static Wire.RegistryRow Row(string name, Wire.AgentPresence presence, DateTimeOffset now, bool working = false)
    {
        var row = new Wire.RegistryRow
        {
            Name = name, Adapter = "claude-code", Tier = Wire.AgentTier.Full, Status = Wire.AgentStatus.Active,
            Presence = presence, Connected = presence == Wire.AgentPresence.Running, TurnsReported = true,
        };

        if (working)
        {
            row.TurnRunningSinceUtc = Utc(now.AddMinutes(-3));
        }
        else
        {
            row.LastTurnEndedUtc = Utc(now.AddHours(-2));
        }

        return row;
    }

    private static void Owes(
        ScriptedExport broker, long id, long exchange, string from, string to, string conversation, string ask, DateTimeOffset at, bool delivered)
    {
        broker.Messages.Add(new Wire.Message
        {
            Id = id, ExchangeId = exchange, Type = Wire.MessageType.Request, From = from, To = to,
            PayloadJson = System.Text.Json.JsonSerializer.Serialize(new { ask }), ConversationId = conversation, CreatedUtc = Utc(at),
            DeliveredUtc = delivered ? Utc(at.AddMinutes(1)) : "",
        });
        broker.Edges.Add(new Wire.WaitingEdge { Waiter = from, WaitedOn = to, ExchangeId = exchange });
    }

    /// <summary>In shop, orders is not running and owes exchange 5 (the person's, collected) and 6 (billing's, not); billing
    /// works and owes exchange 8. In warehouse, stock is frozen and owes exchange 7.</summary>
    private static void Script(TwoProjectConsole console)
    {
        var now = DateTimeOffset.UtcNow;

        console.Shop.Registry.Add(Row("orders@pc", Wire.AgentPresence.Startable, now));
        console.Shop.Registry.Add(Row("billing@pc", Wire.AgentPresence.Running, now, working: true));
        Owes(console.Shop, 51, 5, "human-user@shop", "orders@pc", "returns", "Refund order 1042 to store credit", now.AddMinutes(-50), delivered: true);
        Owes(console.Shop, 61, 6, "billing@pc", "orders@pc", "basket-tax", "Show the tax on its own line?", now.AddDays(-3), delivered: false);
        Owes(console.Shop, 81, 8, "orders@pc", "billing@pc", "refunds", "Check the refund total", now.AddMinutes(-5), delivered: true);

        var stock = Row("stock@pc", Wire.AgentPresence.Running, now);
        stock.FrozenUtc = Utc(now.AddMinutes(-30));
        console.Warehouse.Registry.Add(stock);
        Owes(console.Warehouse, 71, 7, "human-user@warehouse", "stock@pc", "price-feed", "Find out why the feed was late", now.AddHours(-5), delivered: false);
    }

    private static async Task<string> HeldUpAsync(TwoProjectConsole console, string query = "")
    {
        using var client = console.CreateClient();

        return await client.GetStringAsync(new Uri($"/?tab=agents&by=held&handler=HeldUp{query}", UriKind.Relative), Ct);
    }

    /// <summary>One agent's card, from its opening tag to the next card or the end.</summary>
    private static string CardOf(string fragment, string agent)
    {
        var at = fragment.IndexOf($"data-held-agent=\"{agent}\"", StringComparison.Ordinal);
        Assert.True(at >= 0, $"No card for {agent}.");
        var next = fragment.IndexOf("data-held-agent=", at + 20, StringComparison.Ordinal);

        return fragment[at..(next < 0 ? fragment.Length : next)];
    }

    [Fact]
    public async Task Every_stalled_agent_in_every_project_is_listed_and_an_agent_at_work_is_not()
    {
        using var console = new TwoProjectConsole();
        Script(console);

        var fragment = await HeldUpAsync(console);

        Assert.Contains("data-held-agent=\"orders@pc\"", fragment, StringComparison.Ordinal);
        Assert.Contains("data-held-agent=\"stock@pc\"", fragment, StringComparison.Ordinal);
        Assert.DoesNotContain("data-held-agent=\"billing@pc\"", fragment, StringComparison.Ordinal);
        Assert.DoesNotContain("Check the refund total", fragment, StringComparison.Ordinal);

        // Why nothing is doing it, in the graph's words.
        var said = WebUtility.HtmlDecode(fragment);
        Assert.Contains("not running — owes 2 exchanges, not being worked on", said, StringComparison.Ordinal);
        Assert.Contains("frozen — owes 1 exchange, not being worked on", said, StringComparison.Ordinal);
        Assert.Contains("2 agents are holding up 3 exchanges", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_line_names_its_project_conversation_exchange_asker_ask_and_wait()
    {
        using var console = new TwoProjectConsole();
        Script(console);

        var orders = WebUtility.HtmlDecode(CardOf(await HeldUpAsync(console), "orders@pc"));

        // Oldest first: billing's from three days ago, then the person's.
        var older = orders.IndexOf("data-held-exchange=\"shop:6\"", StringComparison.Ordinal);
        var newer = orders.IndexOf("data-held-exchange=\"shop:5\"", StringComparison.Ordinal);
        Assert.True(older >= 0 && newer > older);

        Assert.Contains("<span class=\"held-project\">shop</span> <strong class=\"held-conversation\">returns</strong> <span class=\"held-x\">exchange #5</span>", orders, StringComparison.Ordinal);
        Assert.Contains("Refund order 1042 to store credit", orders, StringComparison.Ordinal);
        Assert.Contains("Asked by you · waiting 50 minutes", orders, StringComparison.Ordinal);
        Assert.Contains("collected, not answered", orders, StringComparison.Ordinal);
        Assert.Contains("Asked by billing · waiting 3 days", orders, StringComparison.Ordinal);
        Assert.Contains("not collected yet", orders, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_line_offers_open_move_and_close_and_each_agent_start_or_unfreeze_as_links_only()
    {
        using var console = new TwoProjectConsole();
        Script(console);

        var fragment = await HeldUpAsync(console);
        var orders = CardOf(fragment, "orders@pc");
        var stock = CardOf(fragment, "stock@pc");

        Assert.Contains("href=\"/Conversations/Detail?project=shop&amp;id=returns#m51\"", orders, StringComparison.Ordinal);
        Assert.Contains("href=\"/Conversations/Move?project=shop&amp;id=returns&amp;x=5\"", orders, StringComparison.Ordinal);
        Assert.Contains("href=\"/Projects/Act?project=shop&amp;action=forceconclude&amp;subject=returns\"", orders, StringComparison.Ordinal);
        Assert.Contains("href=\"/Projects/Act?project=shop&amp;action=start&amp;subject=orders%40pc\"", orders, StringComparison.Ordinal);

        // Frozen: Unfreeze in its project, never Start, which the broker refuses for a frozen agent.
        Assert.Contains("href=\"/Projects/Act?project=warehouse&amp;action=unfreeze&amp;subject=stock%40pc\"", stock, StringComparison.Ordinal);
        Assert.DoesNotContain("action=start", stock, StringComparison.Ordinal);
        Assert.Contains("href=\"/Projects/Act?project=warehouse&amp;action=forceconclude&amp;subject=price-feed\"", stock, StringComparison.Ordinal);

        // Each link is named for its exchange to a screen reader, so a list of links is not "Open, Open".
        Assert.Contains("Open at this exchange<span class=\"visually-hidden\">: returns, exchange #5</span>", orders, StringComparison.Ordinal);

        // Nothing here acts: no form, no destructive verb.
        Assert.DoesNotContain("<form", fragment, StringComparison.Ordinal);

        foreach (var forbidden in new[] { "action=retire", "action=purge", "action=kill", "action=destroy" })
        {
            Assert.DoesNotContain(forbidden, fragment, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task What_an_agent_asked_is_drawn_as_text_with_its_control_characters_neutralised()
    {
        using var console = new TwoProjectConsole();
        var now = DateTimeOffset.UtcNow;
        console.Shop.Registry.Add(Row("orders@pc", Wire.AgentPresence.Startable, now));
        Owes(console.Shop, 51, 5, "billing@pc", "orders@pc", "returns", "<b>bold</b> " + (char)0x202E + "reversed", now.AddMinutes(-5), delivered: false);

        var fragment = await HeldUpAsync(console);

        Assert.DoesNotContain("<b>bold</b>", fragment, StringComparison.Ordinal);
        Assert.Contains("&lt;b&gt;bold&lt;/b&gt;", fragment, StringComparison.Ordinal);
        Assert.DoesNotContain(((char)0x202E).ToString(), WebUtility.HtmlDecode(fragment), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_project_filter_narrows_what_is_listed_and_the_search_matches_the_ask()
    {
        using var console = new TwoProjectConsole();
        Script(console);

        var warehouse = await HeldUpAsync(console, "&scope=warehouse");
        Assert.Contains("data-held-agent=\"stock@pc\"", warehouse, StringComparison.Ordinal);
        Assert.DoesNotContain("data-held-agent=\"orders@pc\"", warehouse, StringComparison.Ordinal);

        var searched = await HeldUpAsync(console, "&q=tax");
        Assert.Contains("data-held-exchange=\"shop:6\"", searched, StringComparison.Ordinal);
        Assert.DoesNotContain("data-held-exchange=\"shop:5\"", searched, StringComparison.Ordinal);
        Assert.DoesNotContain("data-held-agent=\"stock@pc\"", searched, StringComparison.Ordinal);

        Assert.Contains("No held-up work matches these filters.", await HeldUpAsync(console, "&q=nothing-matches-this"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_held_up_is_said_in_a_sentence()
    {
        using var console = new TwoProjectConsole();
        console.Shop.Registry.Add(Row("orders@pc", Wire.AgentPresence.Startable, DateTimeOffset.UtcNow));

        var fragment = await HeldUpAsync(console);

        Assert.Contains("Nothing is held up.", fragment, StringComparison.Ordinal);
        Assert.DoesNotContain("data-held-agent", fragment, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_that_cannot_be_read_is_named_and_the_others_are_listed()
    {
        using var console = new TwoProjectConsole();
        Script(console);
        console.Warehouse.FailsOn = "DescribeRegistry";

        var fragment = await HeldUpAsync(console);

        Assert.Contains("data-unread=\"warehouse\"", fragment, StringComparison.Ordinal);
        Assert.Contains("its agents could not be read.", fragment, StringComparison.Ordinal);
        Assert.Contains("data-held-agent=\"orders@pc\"", fragment, StringComparison.Ordinal);
        Assert.DoesNotContain("data-held-agent=\"stock@pc\"", fragment, StringComparison.Ordinal);
    }

    [Fact]
    public async Task All_agents_offers_held_up_work_as_a_third_way_to_list_them()
    {
        using var console = new TwoProjectConsole();
        using var client = console.CreateClient();

        var grid = await client.GetStringAsync(new Uri("/?tab=agents", UriKind.Relative), Ct);
        Assert.Contains("href=\"/?tab=agents&amp;by=held\"", grid, StringComparison.Ordinal);
        Assert.Contains(">Held-up work</a>", grid, StringComparison.Ordinal);

        var held = await client.GetStringAsync(new Uri("/?tab=agents&by=held", UriKind.Relative), Ct);
        Assert.Contains("data-load=\"held\"", held, StringComparison.Ordinal);
        Assert.DoesNotContain("data-load=\"agents\"", held, StringComparison.Ordinal);
        Assert.Contains("href=\"/?tab=agents&amp;by=held\" aria-current=\"page\"", held, StringComparison.Ordinal);
    }

    private sealed class TwoProjectConsole : WebApplicationFactory<Program>
    {
        public ScriptedExport Shop { get; } = new();

        public ScriptedExport Warehouse { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<BrokerDirectory>();
                services.AddSingleton(_ => new BrokerDirectory(
                    [
                        new ProjectSettings(ProjectName.Create("shop"), "shop.db", "http://127.0.0.1:5405", null),
                        new ProjectSettings(ProjectName.Create("warehouse"), "warehouse.db", "http://127.0.0.1:5406", null),
                    ],
                    address => GrpcChannel.ForAddress(
                        address,
                        new GrpcChannelOptions
                        {
                            HttpHandler = address.Contains("5406", StringComparison.Ordinal) ? Warehouse : Shop,
                            DisposeHttpClient = false,
                        })));
            });
        }
    }
}
