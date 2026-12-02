using System.Globalization;
using System.Text.RegularExpressions;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>Every node of the graph opens a menu of links to pages that already do each thing, and the graph draws an agent
/// that owes work nothing is doing (feature 044).</summary>
/// <remarks>
/// <para>
/// The owner's approval, exchange #71: an entry is a door, never the act. Destructive acts keep the confirmation of the page
/// they lead to, Retire, Purge and Kill stay on the agent's page, and nothing in a menu posts.
/// </para>
/// <para>
/// The owner opened the graph on a stall and saw it empty; a stalled agent is now drawn first, with what it owes.
/// </para>
/// </remarks>
[Integration]
public sealed partial class TheGraphsMenusTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Utc(DateTimeOffset at) => at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static Wire.RegistryRow Row(string name, Wire.AgentPresence presence) => new()
    {
        Name = name, Adapter = "claude-code", Tier = Wire.AgentTier.Full, Status = Wire.AgentStatus.Active,
        Presence = presence, Connected = presence == Wire.AgentPresence.Running, TurnsReported = true,
    };

    /// <summary>billing works; orders is not running and owes exchanges 5 (collected) and 6; stock is frozen, running, and
    /// owes exchange 7; idle owes nothing.</summary>
    private static void Script(ScriptedExport broker)
    {
        var now = DateTimeOffset.UtcNow;

        var billing = Row("billing@pc", Wire.AgentPresence.Running);
        billing.TurnRunningSinceUtc = Utc(now.AddMinutes(-3));
        billing.BackgroundTasks = 1;
        billing.RunningTasks.Add(new Wire.BackgroundTaskRow { Id = "a1", Kind = Wire.TaskKind.Agent, Name = "Checking VAT" });
        broker.Registry.Add(billing);

        var orders = Row("orders@pc", Wire.AgentPresence.Startable);
        orders.LastTurnEndedUtc = Utc(now.AddHours(-2));
        broker.Registry.Add(orders);

        var stock = Row("stock@pc", Wire.AgentPresence.Running);
        stock.LastTurnEndedUtc = Utc(now.AddHours(-1));
        stock.FrozenUtc = Utc(now.AddMinutes(-30));
        broker.Registry.Add(stock);

        var idle = Row("idle@pc", Wire.AgentPresence.Running);
        idle.LastTurnEndedUtc = Utc(now.AddHours(-1));
        broker.Registry.Add(idle);

        Message(broker, 11, 5, "orders@pc", "returns", "Refund the returned order", now.AddMinutes(-50), delivered: true);
        Message(broker, 12, 6, "orders@pc", "returns", "Price the replacement", now.AddMinutes(-40), delivered: false);
        Message(broker, 13, 7, "stock@pc", "restock", "Count the shelf", now.AddMinutes(-20), delivered: false);
        broker.Edges.Add(new Wire.WaitingEdge { Waiter = "billing@pc", WaitedOn = "orders@pc", ExchangeId = 5 });
        broker.Edges.Add(new Wire.WaitingEdge { Waiter = "billing@pc", WaitedOn = "orders@pc", ExchangeId = 6 });
        broker.Edges.Add(new Wire.WaitingEdge { Waiter = "billing@pc", WaitedOn = "stock@pc", ExchangeId = 7 });
    }

    private static void Message(ScriptedExport broker, long id, long exchange, string to, string conversation, string ask, DateTimeOffset at, bool delivered) =>
        broker.Messages.Add(new Wire.Message
        {
            Id = id, ExchangeId = exchange, Type = Wire.MessageType.Request, From = "billing@pc", To = to,
            PayloadJson = $$"""{"ask":"{{ask}}"}""", ConversationId = conversation, CreatedUtc = Utc(at),
            DeliveredUtc = delivered ? Utc(at.AddMinutes(1)) : "",
        });

    private static async Task<string> GraphAsync()
    {
        using var console = new TranscriptConsole();
        Script(console.Broker);
        using var client = console.CreateClient();

        return await client.GetStringAsync(new Uri("/Graph", UriKind.Relative), Ct);
    }

    /// <summary>The menu a node opens: from its node's <c>aria-controls</c> to the end of its <c>div</c>.</summary>
    private static string MenuOf(string fragment, string node)
    {
        var at = fragment.IndexOf($"data-pg-node=\"{node}\"", StringComparison.Ordinal);
        Assert.True(at >= 0, $"No node {node}.");
        var start = fragment.LastIndexOf("aria-controls=\"", at, StringComparison.Ordinal) + "aria-controls=\"".Length;
        var id = fragment[start..fragment.IndexOf('"', start)];
        var menu = fragment.IndexOf($"<div class=\"pg-menu\" id=\"{id}\"", StringComparison.Ordinal);
        Assert.True(menu >= 0, $"No menu {id}.");

        return fragment[menu..fragment.IndexOf("</ul>", menu, StringComparison.Ordinal)];
    }

    private static List<string> Entries(string menu) =>
        [.. EntryLabel().Matches(menu).Select(m => m.Groups[1].Value)];

    [GeneratedRegex("""<span class="icon" aria-hidden="true">[a-z_]+</span><span>([^<]+)</span>""")]
    private static partial Regex EntryLabel();

    [Fact]
    public async Task An_agent_parley_cannot_see_or_one_waiting_on_somebody_is_drawn_calm_and_never_counted_stalled()
    {
        using var console = new TranscriptConsole();
        var now = DateTimeOffset.UtcNow;

        // Frozen and open outside Parley: whether it is working is not known, so it is never drawn as a stall (SPEC.md §11.6).
        var outside = Row("outside@pc", Wire.AgentPresence.Running);
        outside.OpenOutside = true;
        outside.TurnsReported = false;
        outside.FrozenUtc = Utc(now.AddMinutes(-30));
        console.Broker.Registry.Add(outside);

        // Idle and waiting on billing for the exchange it is answering: doing what it should.
        var waits = Row("waits@pc", Wire.AgentPresence.Running);
        waits.LastTurnEndedUtc = Utc(now.AddHours(-1));
        console.Broker.Registry.Add(waits);

        var billing = Row("billing@pc", Wire.AgentPresence.Running);
        billing.TurnRunningSinceUtc = Utc(now.AddMinutes(-3));
        console.Broker.Registry.Add(billing);
        Message(console.Broker, 11, 5, "outside@pc", "returns", "Refund the returned order", now.AddMinutes(-50), delivered: true);
        Message(console.Broker, 12, 6, "waits@pc", "restock", "Count the shelf", now.AddMinutes(-40), delivered: true);
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = "billing@pc", WaitedOn = "outside@pc", ExchangeId = 5 });
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = "billing@pc", WaitedOn = "waits@pc", ExchangeId = 6 });
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = "waits@pc", WaitedOn = "billing@pc", ExchangeId = 7 });

        using var client = console.CreateClient();
        var fragment = WebUtility(await client.GetStringAsync(new Uri("/Graph", UriKind.Relative), Ct));

        Assert.DoesNotContain("pg-stalled", fragment, StringComparison.Ordinal);
        Assert.Contains("class=\"pg-node pg-agent pg-frozen pg-owing\"", fragment, StringComparison.Ordinal);
        Assert.Contains("class=\"pg-node pg-agent pg-owing\"", fragment, StringComparison.Ordinal);
        Assert.DoesNotContain("stalled", fragment[..fragment.IndexOf("data-pg-node=\"a:", StringComparison.Ordinal)], StringComparison.Ordinal);
        Assert.Contains("2 waiting", fragment, StringComparison.Ordinal);
        Assert.DoesNotContain("NOT BEING WORKED ON", fragment, StringComparison.Ordinal);
        Assert.Contains("frozen, open outside Parley, Parley cannot tell whether it is working", fragment, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stalled_agent_is_drawn_first_and_plainly_with_what_it_owes()
    {
        var fragment = await GraphAsync();

        // Stalled before working: orders and stock come before billing in the picture.
        var orders = fragment.IndexOf("data-pg-node=\"a:orders@pc\"", StringComparison.Ordinal);
        var stock = fragment.IndexOf("data-pg-node=\"a:stock@pc\"", StringComparison.Ordinal);
        var billing = fragment.IndexOf("data-pg-node=\"a:billing@pc\"", StringComparison.Ordinal);
        Assert.True(orders >= 0 && stock >= 0 && billing > Math.Max(orders, stock));

        Assert.Contains("class=\"pg-node pg-agent pg-stalled\"", fragment, StringComparison.Ordinal);
        Assert.Contains("class=\"pg-node pg-agent pg-frozen pg-stalled\"", fragment, StringComparison.Ordinal);
        Assert.Contains(">OWES 2 · NOT BEING WORKED ON</text>", WebUtility(fragment), StringComparison.Ordinal);
        Assert.Contains(">OWES 1 · NOT BEING WORKED ON</text>", WebUtility(fragment), StringComparison.Ordinal);
        Assert.Contains("HELD · alpha", WebUtility(fragment), StringComparison.Ordinal);
        Assert.Contains("Refund the returned order", fragment, StringComparison.Ordinal);
        Assert.Contains("Price the replacement", fragment, StringComparison.Ordinal);

        // The root counts them, the list says the same, and the agent owing nothing is still hidden.
        Assert.Contains("2 stalled · 1 agent working · 1 hidden", WebUtility(fragment), StringComparison.Ordinal);
        Assert.Contains("<p>■ not running — owes 2 exchanges, not being worked on</p>", WebUtility(fragment), StringComparison.Ordinal);
        Assert.Contains("<p>■ frozen — owes 1 exchange, not being worked on</p>", WebUtility(fragment), StringComparison.Ordinal);
        Assert.DoesNotContain("a:idle@pc", fragment, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agents_menu_offers_its_page_a_request_and_its_doors_and_never_retire_purge_or_kill()
    {
        var fragment = await GraphAsync();
        var menu = MenuOf(fragment, "a:billing@pc");

        Assert.Equal(
            ["Open its page", "Send it a Request", "Stop after its turn", "Restart after its turn", "Freeze in alpha", "What it is responsible for", "Its conversations"],
            Entries(menu));
        Assert.Contains("href=\"/Projects/Agent?project=alpha&amp;agent=billing%40pc\"", menu, StringComparison.Ordinal);
        Assert.Contains("href=\"/Projects/Act?project=alpha&amp;action=stop&amp;subject=billing%40pc\"", menu, StringComparison.Ordinal);
        Assert.Contains("href=\"/Projects/Act?project=alpha&amp;action=restart&amp;subject=billing%40pc\"", menu, StringComparison.Ordinal);
        Assert.Contains("href=\"/Projects/Act?project=alpha&amp;action=freeze&amp;subject=billing%40pc\"", menu, StringComparison.Ordinal);
        Assert.Contains("href=\"/Projects/Ownership?project=alpha#agent-billing%40pc\"", menu, StringComparison.Ordinal);
        Assert.Contains("href=\"/Projects/Agents?project=alpha&amp;participant=billing%40pc\"", menu, StringComparison.Ordinal);

        // The Request names a conversation and opens it with the agent ticked, with a GET: nothing is sent from here.
        Assert.Contains("<form method=\"get\" action=\"/Conversations/Detail\" class=\"pg-ask-form\">", menu, StringComparison.Ordinal);
        Assert.Contains("<input type=\"hidden\" name=\"With\" value=\"billing@pc\" />", menu, StringComparison.Ordinal);

        foreach (var forbidden in new[] { "action=retire", "action=purge", "action=kill", "action=reinstate" })
        {
            Assert.DoesNotContain(forbidden, fragment, StringComparison.Ordinal);
        }

        // Nothing in the graph posts.
        Assert.DoesNotMatch("(?i)<form[^>]*method=\"post\"", fragment);
    }

    [Fact]
    public async Task Stop_and_restart_are_offered_only_where_the_agents_page_offers_them()
    {
        var fragment = await GraphAsync();

        // Frozen: Unfreeze, and neither Stop nor Restart, as its page.
        var stock = MenuOf(fragment, "a:stock@pc");
        Assert.Equal(["Open its page", "Send it a Request", "Unfreeze in alpha", "What it is responsible for", "Its conversations"], Entries(stock));
        Assert.Contains("action=unfreeze&amp;subject=stock%40pc", stock, StringComparison.Ordinal);

        // Not running: nothing to stop.
        var orders = MenuOf(fragment, "a:orders@pc");
        Assert.DoesNotContain("action=stop", orders, StringComparison.Ordinal);
        Assert.DoesNotContain("action=restart", orders, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stalled_agent_that_can_be_started_is_offered_start_and_no_other_agent_is()
    {
        // The owner, exchange #71: Start on a stalled agent's menu only, as a door to the Start page and its confirmation.
        var fragment = await GraphAsync();

        var orders = MenuOf(fragment, "a:orders@pc");
        Assert.Equal(["Open its page", "Send it a Request", "Start it", "Freeze in alpha", "What it is responsible for", "Its conversations"], Entries(orders));
        Assert.Contains("href=\"/Projects/Act?project=alpha&amp;action=start&amp;subject=orders%40pc\"", orders, StringComparison.Ordinal);

        // At work, or frozen (the broker refuses its start): no Start.
        Assert.DoesNotContain("action=start", MenuOf(fragment, "a:billing@pc"), StringComparison.Ordinal);
        Assert.DoesNotContain("action=start", MenuOf(fragment, "a:stock@pc"), StringComparison.Ordinal);

        // The list after the picture offers it too, as a link.
        Assert.Contains("href=\"/Projects/Act?project=alpha&amp;action=start&amp;subject=orders%40pc\">Start it</a>", fragment, StringComparison.Ordinal);
    }

    [Fact]
    public void Start_is_for_a_stalled_agent_only_whatever_its_row_says()
    {
        var post = new Parley.Client.Views.AgentPost("alpha", "orders@pc", Frozen: false);
        var at = new Parley.Client.Views.ActIn("alpha", "orders@pc");
        var offers = new Parley.Client.Views.AgentOffers(at, at, null, null, Frozen: false, Projects: 1, Unread: []);
        var now = new Parley.Client.Views.AgentNow("idle", 1);
        var stall = new Parley.Client.Views.AgentStall(1, "not running", "■", Alarm: true);

        Parley.Client.Views.WorkingAgent Agent(Parley.Client.Views.AgentOffers offered, Parley.Client.Views.AgentStall? stalled) =>
            new("orders@pc", now, [], [], 0, [post], offered, "orders@pc", Stalled: stalled);

        Assert.Null(Parley.Web.Pages.GraphMenus.Start(Agent(offers, null)));
        Assert.Equal("/Projects/Act?project=alpha&action=start&subject=orders%40pc", Parley.Web.Pages.GraphMenus.Start(Agent(offers, stall))?.Href);
        Assert.Null(Parley.Web.Pages.GraphMenus.Start(Agent(offers with { Start = null }, stall)));

        // A task named in a project the agent's rows do not list opens the agent's own page, in its home.
        Assert.Equal(
            "/Projects/Agent?project=alpha&agent=orders%40pc",
            Parley.Web.Pages.GraphMenus.TaskPage(Agent(offers, null) with { TasksProject = "gone" }));
        Assert.Equal(
            Parley.Web.Pages.GraphMenus.AgentPage(Agent(offers, null)),
            Parley.Web.Pages.GraphMenus.TaskPage(Agent(offers, null) with { TasksProject = "gone" }));
    }

    [Fact]
    public async Task A_piece_of_works_menu_opens_it_at_its_request_moves_it_and_spins_off_from_it()
    {
        var fragment = await GraphAsync();
        var menu = MenuOf(fragment, "x:alpha:6");

        Assert.Equal(["Open at this exchange", "Move to another conversation", "Spin off a new conversation"], Entries(menu));
        Assert.Contains("href=\"/Conversations/Detail?project=alpha&amp;id=returns#m12\"", menu, StringComparison.Ordinal);
        Assert.Contains("href=\"/Conversations/Move?project=alpha&amp;id=returns&amp;x=6\"", menu, StringComparison.Ordinal);
        Assert.Contains("href=\"/Conversations/SpinOff?project=alpha&amp;id=returns&amp;from=12\"", menu, StringComparison.Ordinal);

        // Held work has the same menu.
        Assert.Contains("href=\"/Conversations/Move?project=alpha&amp;id=returns&amp;x=5\"", MenuOf(fragment, "x:alpha:5"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_tasks_menu_opens_the_agent_and_parleys_opens_the_inbox_and_health()
    {
        var fragment = await GraphAsync();

        Assert.Equal(["Open the agent"], Entries(MenuOf(fragment, "t:billing@pc:0")));
        Assert.Equal(["Inbox", "Health"], Entries(MenuOf(fragment, "root")));
        Assert.Contains("href=\"/Projects/Health?project=alpha\"", MenuOf(fragment, "root"), StringComparison.Ordinal);
        Assert.Contains("href=\"/Inbox\"", MenuOf(fragment, "root"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_node_is_a_button_that_says_what_it_is_and_controls_a_named_hidden_menu()
    {
        var fragment = await GraphAsync();

        Assert.Contains("<svg class=\"pg-svg\" viewBox=", fragment, StringComparison.Ordinal);
        Assert.Contains("role=\"group\"", fragment, StringComparison.Ordinal);
        Assert.Contains(
            "<g class=\"pg-hit\" role=\"button\" tabindex=\"0\" aria-haspopup=\"dialog\" aria-expanded=\"false\" aria-controls=\"pg-m-",
            fragment,
            StringComparison.Ordinal);

        var nodes = Regex.Matches(fragment, "aria-controls=\"(pg-m-[0-9]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(nodes);

        foreach (var id in nodes)
        {
            Assert.Contains($"<div class=\"pg-menu\" id=\"{id}\" role=\"dialog\" aria-labelledby=\"{id}-h\" tabindex=\"-1\" data-pg-menu hidden>", fragment, StringComparison.Ordinal);
            Assert.Contains($"<h3 id=\"{id}-h\">", fragment, StringComparison.Ordinal);
        }
    }

    private static string WebUtility(string html) => System.Net.WebUtility.HtmlDecode(html);
}
