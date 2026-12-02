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

/// <summary>What the graph's menu and Held-up work offer an agent is decided once, across every project that serves it,
/// whatever the filter chose (feature 044, FR-007, FR-016, FR-019).</summary>
/// <remarks>
/// <para>
/// Lens 1 found the same fault three rounds running on #120: an act offered from one project's row, or from the row the
/// filter picked, while the agent's state is decided across every project. orders serves shop and warehouse as one process
/// and is frozen in warehouse only. Shop's broker would accept a restart, since its own row is free, and the one process
/// would run against the person's freeze (SPEC.md §14); filtered to warehouse, Stop vanished.
/// </para>
/// <para>
/// Each act is read on the drawn page with no filter and filtered to each project, on both surfaces.
/// </para>
/// </remarks>
[Integration]
public sealed class AnAgentsActsAreDecidedAcrossProjectsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Utc(DateTimeOffset at) => at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    /// <summary>orders in shop and warehouse, one identity, frozen in warehouse, owing an exchange in each.</summary>
    private static string Script(TwoProjectConsole console, Wire.AgentPresence presence, bool working = false, string conversation = "returns")
    {
        var now = DateTimeOffset.UtcNow;
        var identity = AgentIdentity.Mint().ToString();

        foreach (var (broker, frozen, exchange) in new[] { (console.Shop, false, 5L), (console.Warehouse, true, 6L) })
        {
            var row = new Wire.RegistryRow
            {
                Name = "orders@pc", Adapter = "claude-code", Tier = Wire.AgentTier.Full, Status = Wire.AgentStatus.Active,
                Presence = presence, Connected = presence == Wire.AgentPresence.Running, TurnsReported = true, Identity = identity,
            };

            if (working && !frozen)
            {
                row.TurnRunningSinceUtc = Utc(now.AddMinutes(-3));
            }
            else
            {
                row.LastTurnEndedUtc = Utc(now.AddHours(-2));
            }

            if (frozen)
            {
                row.FrozenUtc = Utc(now.AddMinutes(-30));
            }

            broker.Registry.Add(row);
            broker.Messages.Add(new Wire.Message
            {
                Id = exchange * 10, ExchangeId = exchange, Type = Wire.MessageType.Request, From = "billing@pc", To = "orders@pc",
                PayloadJson = """{"ask":"Refund the order"}""", ConversationId = conversation, CreatedUtc = Utc(now.AddMinutes(-50)),
                DeliveredUtc = Utc(now.AddMinutes(-49)),
            });
            broker.Edges.Add(new Wire.WaitingEdge { Waiter = "billing@pc", WaitedOn = "orders@pc", ExchangeId = exchange });
        }

        return $"{identity}@pc";
    }

    private static async Task<string> GraphAsync(TwoProjectConsole console, string filter)
    {
        using var client = console.CreateClient();

        return await client.GetStringAsync(new Uri("/Graph" + (filter.Length > 0 ? $"?project={filter}" : ""), UriKind.Relative), Ct);
    }

    private static async Task<string> CardAsync(TwoProjectConsole console, string filter)
    {
        using var client = console.CreateClient();
        var fragment = await client.GetStringAsync(
            new Uri($"/?tab=agents&by=held&handler=HeldUp{(filter.Length > 0 ? $"&scope={filter}" : "")}", UriKind.Relative), Ct);
        var at = fragment.IndexOf("data-held-agent=\"orders@pc\"", StringComparison.Ordinal);
        Assert.True(at >= 0, "No card for orders.");
        var next = fragment.IndexOf("data-held-agent=", at + 20, StringComparison.Ordinal);

        return fragment[at..(next < 0 ? fragment.Length : next)];
    }

    /// <summary>The agent's menu in the picture, found by its key, and the list's entries after the picture.</summary>
    private static (string Menu, string Listed) AgentMenus(string fragment, string key)
    {
        var at = fragment.IndexOf($"data-pg-node=\"a:{key}\"", StringComparison.Ordinal);
        Assert.True(at >= 0, $"No node for {key}.");
        var start = fragment.LastIndexOf("aria-controls=\"", at, StringComparison.Ordinal) + "aria-controls=\"".Length;
        var id = fragment[start..fragment.IndexOf('"', start)];
        var menu = fragment.IndexOf($"<div class=\"pg-menu\" id=\"{id}\"", StringComparison.Ordinal);
        Assert.True(menu >= 0, $"No menu {id}.");
        var listed = fragment.IndexOf("<p class=\"pg-acts\">", StringComparison.Ordinal);
        Assert.True(listed >= 0, "No list after the picture.");

        return (
            fragment[menu..fragment.IndexOf("</ul>", menu, StringComparison.Ordinal)],
            fragment[listed..fragment.IndexOf("</p>", listed, StringComparison.Ordinal)]);
    }

    private static string Act(string project, string action) =>
        $"href=\"/Projects/Act?project={project}&amp;action={action}&amp;subject=orders%40pc\"";

    [Theory]
    [InlineData("")]
    [InlineData("shop")]
    [InlineData("warehouse")]
    public async Task The_graph_offers_an_agent_frozen_in_one_project_no_restart_and_its_stop_where_its_row_is_free(string filter)
    {
        using var console = new TwoProjectConsole();
        var key = Script(console, Wire.AgentPresence.Running);

        var (menu, listed) = AgentMenus(await GraphAsync(console, filter), key);

        foreach (var drawn in new[] { menu, listed })
        {
            Assert.DoesNotContain("action=restart", drawn, StringComparison.Ordinal);
            Assert.DoesNotContain("action=start", drawn, StringComparison.Ordinal);
            Assert.Contains(Act("shop", "stop"), drawn, StringComparison.Ordinal);
            Assert.DoesNotContain(Act("warehouse", "stop"), drawn, StringComparison.Ordinal);
            Assert.Contains(Act("warehouse", "unfreeze"), drawn, StringComparison.Ordinal);
            Assert.Contains(Act("shop", "freeze"), drawn, StringComparison.Ordinal);
        }

        Assert.Contains("Stop after its turn in shop", WebUtility.HtmlDecode(menu), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("shop")]
    [InlineData("warehouse")]
    public async Task The_graph_offers_an_agent_at_work_and_frozen_in_one_project_no_restart_whatever_the_filter(string filter)
    {
        using var console = new TwoProjectConsole();
        var key = Script(console, Wire.AgentPresence.Running, working: true);

        var (menu, listed) = AgentMenus(await GraphAsync(console, filter), key);

        foreach (var drawn in new[] { menu, listed })
        {
            Assert.DoesNotContain("action=restart", drawn, StringComparison.Ordinal);
            Assert.Contains(Act("shop", "stop"), drawn, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("shop")]
    [InlineData("warehouse")]
    public async Task Neither_surface_offers_an_agent_frozen_in_one_project_a_start_in_another(string filter)
    {
        using var console = new TwoProjectConsole();
        var key = Script(console, Wire.AgentPresence.Startable);

        var (menu, listed) = AgentMenus(await GraphAsync(console, filter), key);
        var card = await CardAsync(console, filter);

        foreach (var drawn in new[] { menu, listed, card })
        {
            Assert.DoesNotContain("action=start", drawn, StringComparison.Ordinal);
            Assert.DoesNotContain("action=restart", drawn, StringComparison.Ordinal);
            Assert.DoesNotContain("action=stop", drawn, StringComparison.Ordinal);
            Assert.Contains(Act("warehouse", "unfreeze"), drawn, StringComparison.Ordinal);
        }

        // The card offers what lifts the freeze, never a Freeze.
        Assert.DoesNotContain(Act("shop", "freeze"), card, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "shop")]
    [InlineData("shop", "shop")]
    [InlineData("warehouse", "warehouse")]
    public async Task Its_links_name_the_project_they_open_in_one_the_filter_leaves(string filter, string home)
    {
        using var console = new TwoProjectConsole();
        var key = Script(console, Wire.AgentPresence.Running);

        var (menu, listed) = AgentMenus(await GraphAsync(console, filter), key);
        var said = WebUtility.HtmlDecode(menu);

        Assert.Contains($"<span>Open its page in {home}</span>", said, StringComparison.Ordinal);
        Assert.Contains($"<span>Send it a Request in {home}</span>", said, StringComparison.Ordinal);
        Assert.Contains($"<input type=\"hidden\" name=\"project\" value=\"{home}\" />", said, StringComparison.Ordinal);
        Assert.Contains($"<span>What it is responsible for in {home}</span>", said, StringComparison.Ordinal);
        Assert.Contains($"href=\"/Projects/Agents?project={home}&amp;participant=orders%40pc\"", menu, StringComparison.Ordinal);
        Assert.Contains($"href=\"/Projects/Agent?project={home}&amp;agent=orders%40pc\">Open its page in {home}</a>", listed, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("shop")]
    [InlineData("warehouse")]
    public async Task An_agents_box_and_fold_are_keyed_by_its_identity_and_machine_whatever_the_filter(string filter)
    {
        using var console = new TwoProjectConsole();
        var key = Script(console, Wire.AgentPresence.Running);

        var fragment = await GraphAsync(console, filter);

        Assert.Contains($"data-pg-node=\"a:{key}\"", fragment, StringComparison.Ordinal);
        Assert.Contains($"data-pg-fold=\"{key}\"", fragment, StringComparison.Ordinal);

        // A fold sent back by that key is honoured, whatever the filter.
        using var client = console.CreateClient();
        var folded = await client.GetStringAsync(
            new Uri($"/Graph?fold={Uri.EscapeDataString(key)}{(filter.Length > 0 ? $"&project={filter}" : "")}", UriKind.Relative), Ct);

        Assert.Contains($"data-pg-fold=\"{key}\" aria-expanded=\"false\"", folded, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("shop")]
    public async Task While_a_project_cannot_be_read_neither_surface_offers_start_or_restart_and_each_says_why(string filter)
    {
        // Warehouse's registry cannot be read, so whether orders is frozen there is not known (lens 1, round 4 on #120).
        using var running = new TwoProjectConsole();
        var key = Script(running, Wire.AgentPresence.Running);
        running.Warehouse.FailsOn = "DescribeRegistry";

        using var startable = new TwoProjectConsole();
        var startableKey = Script(startable, Wire.AgentPresence.Startable);
        startable.Warehouse.FailsOn = "DescribeRegistry";

        const string Why = "warehouse could not be read, so a freeze there is not known. See its page";
        var (menu, listed) = AgentMenus(await GraphAsync(running, filter), key);
        var (startMenu, startListed) = AgentMenus(await GraphAsync(startable, filter), startableKey);
        var card = await CardAsync(startable, filter);

        foreach (var drawn in new[] { menu, listed })
        {
            Assert.DoesNotContain("action=restart", drawn, StringComparison.Ordinal);
            Assert.Contains(Act("shop", "stop"), drawn, StringComparison.Ordinal);
            Assert.Contains(Why, WebUtility.HtmlDecode(drawn), StringComparison.Ordinal);
        }

        foreach (var drawn in new[] { startMenu, startListed, card })
        {
            Assert.DoesNotContain("action=start", drawn, StringComparison.Ordinal);
            Assert.Contains(Why, WebUtility.HtmlDecode(drawn), StringComparison.Ordinal);
            Assert.Contains("href=\"/Projects/Agent?project=shop&amp;agent=orders%40pc\"", drawn, StringComparison.Ordinal);
        }

        // Held-up work offers no Restart, so a running agent whose Restart alone was withheld is told nothing there.
        Assert.DoesNotContain("could not be read", WebUtility.HtmlDecode(await CardAsync(running, filter)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("shop")]
    public async Task A_project_the_list_of_projects_left_out_withholds_start_on_both_surfaces_and_each_says_why(string filter)
    {
        // A third project's project.json is broken, so the console lists shop and warehouse only; orders may be frozen there.
        using var console = new TwoProjectConsole { ManifestProblem = "projects holds something that is not a usable project, and it was left out" };
        var key = Script(console, Wire.AgentPresence.Startable);
        console.Warehouse.Registry[0].FrozenUtc = "";

        const string Why = "A project, or more than one, could not be listed, so a freeze there is not known. See its page";
        var (menu, listed) = AgentMenus(await GraphAsync(console, filter), key);
        var card = await CardAsync(console, filter);

        foreach (var drawn in new[] { menu, listed, card })
        {
            Assert.DoesNotContain("action=start", drawn, StringComparison.Ordinal);
            Assert.Contains(Why, WebUtility.HtmlDecode(drawn), StringComparison.Ordinal);
        }

        // Listed in full, the same agent is offered its start.
        using var whole = new TwoProjectConsole();
        var wholeKey = Script(whole, Wire.AgentPresence.Startable);
        whole.Warehouse.Registry[0].FrozenUtc = "";

        Assert.Contains("action=start", AgentMenus(await GraphAsync(whole, filter), wholeKey).Menu, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_project_left_out_of_the_look_that_chose_what_to_read_withholds_start_though_it_is_repaired_by_the_end(bool heldUp)
    {
        // warehouse's project.json is broken when the console looks at its projects and repaired while it reads shop. orders is
        // frozen in warehouse, which was never read: a second look after the reads would find nothing left out and offer a
        // start against that freeze (lens 1, round 6 on #120).
        using var console = new TwoProjectConsole { RepairedDuringRead = true };
        var key = Script(console, Wire.AgentPresence.Startable);

        var drawn = heldUp
            ? await CardAsync(console, "")
            : AgentMenus(await GraphAsync(console, ""), key).Menu;

        Assert.DoesNotContain("action=start", drawn, StringComparison.Ordinal);
        Assert.Contains("A project, or more than one, could not be listed, so a freeze there is not known. See its page", WebUtility.HtmlDecode(drawn), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_read_the_browser_gave_up_on_stops_before_it_asks_the_next_broker()
    {
        // shop's broker accepts and never answers, as a stalled tunnel does. The request is cancelled; the read ends with it
        // rather than going on to warehouse for a page nobody will draw (lens 1 on #120).
        var asked = 0;
        using var hangs = new Hangs();
        using var warehouse = new Counting(new ScriptedExport(), () => Interlocked.Increment(ref asked));
        ProjectSettings[] both =
        [
            new ProjectSettings(ProjectName.Create("shop"), "shop.db", "http://127.0.0.1:5405", null),
            new ProjectSettings(ProjectName.Create("warehouse"), "warehouse.db", "http://127.0.0.1:5406", null),
        ];
        using var directory = new BrokerDirectory(
            both,
            address => GrpcChannel.ForAddress(
                address,
                new GrpcChannelOptions { HttpHandler = address.Contains("5406", StringComparison.Ordinal) ? warehouse : hangs, DisposeHttpClient = false }));
        using var gaveUp = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        gaveUp.CancelAfter(TimeSpan.FromMilliseconds(300));

        var reading = Parley.Web.Pages.WorkReading.ReadAsync(directory, DateTimeOffset.UtcNow, gaveUp.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading.WaitAsync(TimeSpan.FromSeconds(20), Ct));
        Assert.Equal(0, asked);
    }

    [Fact]
    public async Task Held_up_work_names_who_asked_a_question_back_when_the_agent_owes_an_answer_on_its_own_request()
    {
        // orders asked billing (exchange 9); billing asked a question back, so orders owes the next word. "Asked by orders"
        // would name the agent itself; the question waiting is billing's.
        using var console = new TwoProjectConsole();
        var now = DateTimeOffset.UtcNow;
        console.Shop.Registry.Add(new Wire.RegistryRow
        {
            Name = "orders@pc", Adapter = "claude-code", Tier = Wire.AgentTier.Full, Status = Wire.AgentStatus.Active,
            Presence = Wire.AgentPresence.Startable, TurnsReported = true, LastTurnEndedUtc = Utc(now.AddHours(-2)),
        });
        console.Shop.Messages.Add(new Wire.Message
        {
            Id = 90, ExchangeId = 9, Type = Wire.MessageType.Request, From = "orders@pc", To = "billing@pc",
            PayloadJson = """{"ask":"Refund the order"}""", ConversationId = "returns", CreatedUtc = Utc(now.AddMinutes(-60)),
            DeliveredUtc = Utc(now.AddMinutes(-59)),
        });
        console.Shop.Messages.Add(new Wire.Message
        {
            Id = 91, ExchangeId = 9, Type = Wire.MessageType.Clarify, From = "billing@pc", To = "orders@pc",
            PayloadJson = """{"question":"Which order?"}""", ConversationId = "returns", CreatedUtc = Utc(now.AddMinutes(-50)),
            DeliveredUtc = Utc(now.AddMinutes(-49)),
        });
        console.Shop.Edges.Add(new Wire.WaitingEdge { Waiter = "billing@pc", WaitedOn = "orders@pc", ExchangeId = 9 });

        var card = WebUtility.HtmlDecode(await CardAsync(console, ""));

        Assert.Contains("Its own Request; a question back from billing", card, StringComparison.Ordinal);
        Assert.Contains("the question waits for its answer", card, StringComparison.Ordinal);
        Assert.DoesNotContain("Asked by orders", card, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DescribeWaiting", "before what a project's drawn agents owe is read")]
    [InlineData("LocateExchange", "before the next exchange is located")]
    [InlineData("Export", "before the next conversation is exported")]
    public async Task A_read_the_browser_gave_up_on_stops_at_each_step_after_the_registries(string cancelledDuring, string where)
    {
        // The request is cancelled while one call of the read is answered; the read stops at the next step, not only before the
        // next broker. Each scenario is one where nothing but that step's own check would end it: without it, the next call
        // fails as cancelled, is caught as that call's problem, and the read finishes as if it had been asked for.
        _ = where;
        var broker = new ScriptedExport();
        var now = DateTimeOffset.UtcNow;

        broker.Registry.Add(new Wire.RegistryRow
        {
            Name = "orders@pc", Adapter = "claude-code", Tier = Wire.AgentTier.Full, Status = Wire.AgentStatus.Active,
            Presence = Wire.AgentPresence.Running, Connected = true, TurnsReported = true,
            TurnRunningSinceUtc = cancelledDuring == "DescribeWaiting" ? Utc(now.AddMinutes(-3)) : "",
            LastTurnEndedUtc = cancelledDuring == "DescribeWaiting" ? "" : Utc(now.AddHours(-1)),
        });

        if (cancelledDuring != "DescribeWaiting")
        {
            // Two exchanges. Located: neither (so no conversation follows the locates), or each in a conversation of its own
            // (so a second export follows the first).
            foreach (var exchange in new long[] { 1, 2 })
            {
                broker.Edges.Add(new Wire.WaitingEdge { Waiter = "billing@pc", WaitedOn = "orders@pc", ExchangeId = exchange });

                if (cancelledDuring == "Export")
                {
                    broker.Messages.Add(new Wire.Message
                    {
                        Id = exchange * 10, ExchangeId = exchange, Type = Wire.MessageType.Request, From = "billing@pc", To = "orders@pc",
                        PayloadJson = """{"ask":"Refund the order"}""", ConversationId = $"c{exchange}", CreatedUtc = Utc(now.AddMinutes(-exchange)),
                    });
                }
            }
        }

        using var gaveUp = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        using var handler = new CancelOn(broker, "/parley.v1.Operators/" + cancelledDuring, gaveUp);
        using var directory = new BrokerDirectory(
            [new ProjectSettings(ProjectName.Create("shop"), "shop.db", "http://127.0.0.1:5405", null)],
            address => GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = false }));

        var reading = Parley.Web.Pages.WorkReading.ReadAsync(directory, now, gaveUp.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading.WaitAsync(TimeSpan.FromSeconds(20), Ct));
        Assert.True(handler.Cancelled, $"The scenario never reached {cancelledDuring}.");
    }

    [Theory]
    [InlineData("at work", 100, false)]
    [InlineData("not running", 100, false)]
    [InlineData("frozen", 100, false)]
    [InlineData("not running", 31, true)]
    [InlineData("many not running", 100, false)]
    [InlineData("many not running", 31, true)]
    public async Task Another_agents_old_backlog_does_not_starve_a_waiting_agents_newer_exchange_of_its_read(
        string backlogOwner, int backlog, bool conversationEach)
    {
        // "many": each older exchange is owed by an agent of its own, all not running, so taking a few from every agent in
        // turn is not enough; the waiting agent's verdict turns on its read, so it is read first.
        // billing owes the older backlog (one conversation, or one conversation each, past the 30-conversation cap); orders is
        // idle, owes one newer exchange (collected) and waits on stock, so its verdict turns on that exchange being read. Read
        // oldest first, it went unread and orders was drawn a false stall. The bound goes first to the agents whose verdict
        // turns on the read, whatever the backlog's owner is doing (the owner's decision, lens 1 on PR 120).
        var broker = new ScriptedExport();
        var now = DateTimeOffset.UtcNow;
        var many = backlogOwner == "many not running";
        var billing = Row("billing@pc", now, backlogOwner.EndsWith("not running", StringComparison.Ordinal) ? Wire.AgentPresence.Startable : Wire.AgentPresence.Running, working: backlogOwner == "at work");

        if (backlogOwner == "frozen")
        {
            billing.FrozenUtc = Utc(now.AddMinutes(-30));
        }

        broker.Registry.Add(billing);
        broker.Registry.Add(Row("orders@pc", now, Wire.AgentPresence.Running));

        for (var n = 1; n <= backlog; n++)
        {
            var owner = many ? $"a{n}@pc" : "billing@pc";

            if (many)
            {
                broker.Registry.Add(Row(owner, now, Wire.AgentPresence.Startable));
            }

            Owe(broker, n, "inventory@pc", owner, conversationEach ? $"c{n}" : "backlog", now.AddMinutes(-300 + n));
        }

        Owe(broker, backlog + 1, "billing@pc", "orders@pc", "returns", now.AddMinutes(-10));
        broker.Edges.Add(new Wire.WaitingEdge { Waiter = "orders@pc", WaitedOn = "stock@pc", ExchangeId = 900 });

        var inputs = await ReadAsync(broker, now);
        var orders = Assert.Single(Parley.Client.Views.WorkNow.Build(inputs, now).Working, a => a.Name == "orders@pc");

        Assert.Contains(inputs[0].Owed, o => o.Exchange == backlog + 1);
        Assert.Equal(("waiting on stock", false), (orders.Stalled!.Reason, orders.Stalled.Alarm));
        Assert.False(orders.Stalled.Partial);
        Assert.NotNull(inputs[0].Problem);
    }

    [Fact]
    public async Task Two_waiting_agents_are_each_read_round_by_round_so_only_the_long_backlog_is_left_partly_read()
    {
        // orders owes 150 older exchanges, billing owes one newer; both are idle and wait on inventory. Each owner's oldest is
        // read first, then each one's next, so billing's one is read and only orders' long backlog is cut short (lens 1 on PR
        // 120).
        var broker = new ScriptedExport();
        var now = DateTimeOffset.UtcNow;

        broker.Registry.Add(Row("orders@pc", now, Wire.AgentPresence.Running));
        broker.Registry.Add(Row("billing@pc", now, Wire.AgentPresence.Running));

        for (var n = 1; n <= 150; n++)
        {
            Owe(broker, n, "inventory@pc", "orders@pc", "orders-backlog", now.AddMinutes(-300 + n));
        }

        Owe(broker, 151, "inventory@pc", "billing@pc", "returns", now.AddMinutes(-10));
        broker.Edges.Add(new Wire.WaitingEdge { Waiter = "orders@pc", WaitedOn = "inventory@pc", ExchangeId = 900 });
        broker.Edges.Add(new Wire.WaitingEdge { Waiter = "billing@pc", WaitedOn = "inventory@pc", ExchangeId = 901 });

        var inputs = await ReadAsync(broker, now);
        var working = Parley.Client.Views.WorkNow.Build(inputs, now).Working;
        var orders = Assert.Single(working, a => a.Name == "orders@pc").Stalled!;
        var billing = Assert.Single(working, a => a.Name == "billing@pc").Stalled!;

        Assert.Equal(("waiting on inventory", false, false), (billing.Reason, billing.Alarm, billing.Partial));
        Assert.True(orders.Partial);
        Assert.Equal(99, inputs[0].Owed.Count(o => o.Owner.Value == "orders@pc"));

        // Each agent's oldest first: the 99 of orders' read are its 99 oldest.
        Assert.Equal(
            Enumerable.Range(1, 99).Select(n => (long)n),
            inputs[0].Owed.Where(o => o.Owner.Value == "orders@pc").Select(o => o.Exchange).Order());
    }

    [Fact]
    public async Task Within_a_round_the_oldest_exchanges_are_read_first()
    {
        // 101 agents not at work, waiting on nobody, each owe one exchange: one round, cut at 100. The newest is the one left
        // unread, never the oldest (lens 3 on PR 120).
        var broker = new ScriptedExport();
        var now = DateTimeOffset.UtcNow;

        for (var n = 1; n <= 101; n++)
        {
            broker.Registry.Add(Row($"a{n}@pc", now, Wire.AgentPresence.Startable));
            Owe(broker, n, "inventory@pc", $"a{n}@pc", "backlog", now.AddMinutes(-300 + n));
        }

        var read = (await ReadAsync(broker, now))[0].Owed.Select(o => o.Exchange).ToHashSet();

        Assert.Contains(1L, read);
        Assert.DoesNotContain(101L, read);
    }

    [Fact]
    public async Task Agents_at_work_are_read_after_every_agent_not_at_work()
    {
        // 100 agents at work each owe one older exchange, waiting on nobody; stock is not running, waits on nobody and owes one
        // newer. Agents at work come last, so stock's is read and it is not left partly read (lens 3 on PR 120).
        var broker = new ScriptedExport();
        var now = DateTimeOffset.UtcNow;

        for (var n = 1; n <= 100; n++)
        {
            broker.Registry.Add(Row($"w{n}@pc", now, Wire.AgentPresence.Running, working: true));
            Owe(broker, n, "inventory@pc", $"w{n}@pc", "backlog", now.AddMinutes(-300 + n));
        }

        broker.Registry.Add(Row("stock@pc", now, Wire.AgentPresence.Startable));
        Owe(broker, 101, "inventory@pc", "stock@pc", "restock", now.AddMinutes(-10));

        var inputs = await ReadAsync(broker, now);
        var stock = Assert.Single(Parley.Client.Views.WorkNow.Build(inputs, now).Working, a => a.Name == "stock@pc");

        Assert.Contains(inputs[0].Owed, o => o.Exchange == 101);
        Assert.False(stock.Stalled!.Partial);
    }

    [Theory]
    [InlineData("frozen")]
    [InlineData("at work")]
    public async Task An_agent_already_decided_or_at_work_does_not_share_the_first_tier_though_it_waits(string other)
    {
        // billing waits on inventory and owes 150 older exchanges, but is frozen (decided before waiting) or at work; orders is
        // idle, waits on inventory and owes 60 newer. Only orders' verdict turns on the read, so all 60 are read (lens 3 on PR
        // 120). Shared round by round, orders would get 50 and be drawn a false stall.
        var broker = new ScriptedExport();
        var now = DateTimeOffset.UtcNow;
        var billing = Row("billing@pc", now, Wire.AgentPresence.Running, working: other == "at work");

        if (other == "frozen")
        {
            billing.FrozenUtc = Utc(now.AddMinutes(-30));
        }

        broker.Registry.Add(billing);
        broker.Registry.Add(Row("orders@pc", now, Wire.AgentPresence.Running));

        for (var n = 1; n <= 150; n++)
        {
            Owe(broker, n, "inventory@pc", "billing@pc", "backlog", now.AddMinutes(-500 + n));
        }

        for (var n = 1; n <= 60; n++)
        {
            Owe(broker, 1000 + n, "inventory@pc", "orders@pc", "returns", now.AddMinutes(-100 + n));
        }

        broker.Edges.Add(new Wire.WaitingEdge { Waiter = "billing@pc", WaitedOn = "inventory@pc", ExchangeId = 900 });
        broker.Edges.Add(new Wire.WaitingEdge { Waiter = "orders@pc", WaitedOn = "inventory@pc", ExchangeId = 901 });

        var inputs = await ReadAsync(broker, now);
        var orders = Assert.Single(Parley.Client.Views.WorkNow.Build(inputs, now).Working, a => a.Name == "orders@pc").Stalled!;

        Assert.Equal(60, inputs[0].Owed.Count(o => o.Owner.Value == "orders@pc"));
        Assert.Equal(("waiting on inventory", false, false), (orders.Reason, orders.Alarm, orders.Partial));
    }

    [Theory]
    [InlineData(120, 0)]
    [InlineData(98, 2)]
    public async Task An_agent_at_work_whose_owed_work_was_not_all_read_is_never_drawn_holding_nothing(int frozenOwes, int billingRead)
    {
        // stock is frozen and owes an older backlog; billing is at work and has collected 3 exchanges it has not answered. The
        // bound goes to stock first, so billing's are read only in part, or not at all: the graph must not say billing holds
        // nothing or has answered everything, and says that more was not read (lens 1 on PR 120).
        using var console = new TwoProjectConsole();
        var now = DateTimeOffset.UtcNow;
        var stock = Row("stock@pc", now, Wire.AgentPresence.Running);
        stock.FrozenUtc = Utc(now.AddMinutes(-30));
        console.Shop.Registry.Add(stock);
        console.Shop.Registry.Add(Row("billing@pc", now, Wire.AgentPresence.Running, working: true));

        for (var n = 1; n <= frozenOwes; n++)
        {
            Owe(console.Shop, n, "inventory@pc", "stock@pc", "backlog", now.AddMinutes(-500 + n));
        }

        for (var n = 1; n <= 3; n++)
        {
            Owe(console.Shop, 1000 + n, "orders@pc", "billing@pc", "refunds", now.AddMinutes(-20 + n));
        }

        var fragment = WebUtility.HtmlDecode(await GraphAsync(console, ""));
        var billing = fragment[fragment.IndexOf("<h3>billing@pc</h3>", StringComparison.Ordinal)..];
        billing = billing[..billing.IndexOf("<p class=\"pg-acts\">", StringComparison.Ordinal)];

        Assert.DoesNotContain("Nothing it holds", fragment, StringComparison.Ordinal);
        Assert.DoesNotContain("It has answered everything it collected", fragment, StringComparison.Ordinal);
        Assert.DoesNotContain("Holds nothing it has not answered.", billing, StringComparison.Ordinal);

        if (billingRead == 0)
        {
            Assert.Contains("class=\"pg-title\">What it holds</text>", fragment, StringComparison.Ordinal);
            Assert.Contains("could not all be read", fragment, StringComparison.Ordinal);
            Assert.Contains("<li>What it holds could not all be read.</li>", billing, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(billingRead, System.Text.RegularExpressions.Regex.Count(billing, "<li>Holds: "));
            Assert.Contains("class=\"pg-sub\">and more not read</text>", fragment, StringComparison.Ordinal);
            Assert.Contains("<li>And more not read: not all it owes could be read.</li>", billing, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_broker_that_sends_a_name_outside_the_grammar_is_its_projects_problem_and_every_other_project_still_draws()
    {
        // shop's wait-for graph names a waiter that is not an agent's name; warehouse is honest, and stock there is frozen and
        // owes exchange 7. Every page that reads every project still draws warehouse's stall, and says what shop sent,
        // neutralised (lens 2 on PR 120).
        using var console = new TwoProjectConsole();
        var now = DateTimeOffset.UtcNow;
        console.Shop.Registry.Add(Row("orders@pc", now, Wire.AgentPresence.Running));
        console.Shop.Edges.Add(new Wire.WaitingEdge { Waiter = "NOT A NAME" + (char)0x202E, WaitedOn = "orders@pc", ExchangeId = 3 });

        var stock = Row("stock@pc", now, Wire.AgentPresence.Running);
        stock.FrozenUtc = Utc(now.AddMinutes(-30));
        console.Warehouse.Registry.Add(stock);
        Owe(console.Warehouse, 7, "billing@pc", "stock@pc", "restock", now.AddMinutes(-20));

        using var client = console.CreateClient();
        var graph = await client.GetAsync(new Uri("/Graph", UriKind.Relative), Ct);
        var held = await client.GetAsync(new Uri("/?tab=agents&by=held&handler=HeldUp", UriKind.Relative), Ct);
        var count = await client.GetAsync(new Uri("/?tab=agents&handler=HeldCount", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, graph.StatusCode);
        Assert.Equal(HttpStatusCode.OK, held.StatusCode);
        Assert.Equal(HttpStatusCode.OK, count.StatusCode);

        var graphText = await graph.Content.ReadAsStringAsync(Ct);
        var heldText = await held.Content.ReadAsStringAsync(Ct);

        Assert.Contains("data-pg-node=\"a:stock@pc\"", graphText, StringComparison.Ordinal);
        Assert.Contains("data-held-agent=\"stock@pc\"", heldText, StringComparison.Ordinal);
        Assert.Contains("1 held up", WebUtility.HtmlDecode(await count.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);

        foreach (var drawn in new[] { graphText, heldText })
        {
            Assert.Contains("broker sent something that could not be read", WebUtility.HtmlDecode(drawn), StringComparison.Ordinal);
            Assert.DoesNotContain((char)0x202E, drawn);
            Assert.DoesNotContain("&#x202E;", drawn, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData("unreachable")]
    [InlineData("unlisted")]
    public async Task With_a_project_not_read_no_empty_view_claims_everything_is_being_worked_on(string how)
    {
        // shop owes nothing; warehouse's registry cannot be read, or a project the list of projects left out was never read.
        // No sentence on either page may say all is well, since that project's work is not known (lens 1 on PR 120).
        using var console = new TwoProjectConsole();

        if (how == "unreachable")
        {
            console.Warehouse.FailsOn = "DescribeRegistry";
        }
        else
        {
            console.ManifestProblem = "projects/beta/project.json could not be read";
        }

        using var client = console.CreateClient();

        var held = WebUtility.HtmlDecode(await client.GetStringAsync(new Uri("/?tab=agents&by=held&handler=HeldUp", UriKind.Relative), Ct));
        var filtered = WebUtility.HtmlDecode(await client.GetStringAsync(new Uri("/?tab=agents&by=held&handler=HeldUp&q=refund", UriKind.Relative), Ct));
        var graph = WebUtility.HtmlDecode(await GraphAsync(console, ""));

        Assert.Contains("Nothing is held up in what could be read.", held, StringComparison.Ordinal);
        Assert.DoesNotContain("Every exchange an agent owes is being worked on", held, StringComparison.Ordinal);
        Assert.Contains("No held-up work matches these filters in what could be read.", filtered, StringComparison.Ordinal);
        Assert.Contains("In what could be read, nothing is being worked on right now, and no agent owes work.", graph, StringComparison.Ordinal);
        Assert.DoesNotContain(">Nothing is being worked on right now", graph, StringComparison.Ordinal);
        Assert.Contains("In what could be read, no agent is working and none owes work.", graph, StringComparison.Ordinal);
        Assert.DoesNotContain("No agent is working, and none owes work.", graph, StringComparison.Ordinal);

        if (how == "unlisted")
        {
            // Said where the work is shown, without the path: the graph, Held-up work and the Agents tab's grid.
            var table = WebUtility.HtmlDecode(await client.GetStringAsync(new Uri("/?tab=agents&handler=AgentTable", UriKind.Relative), Ct));

            Assert.Contains("A project on this machine, or more than one, could not be listed and was not read.", graph, StringComparison.Ordinal);
            Assert.Contains("A project on this machine, or more than one, could not be listed and was not read.", held, StringComparison.Ordinal);
            Assert.Contains("A project on this machine, or more than one, could not be listed, so its agents are not shown here.", table, StringComparison.Ordinal);
            Assert.DoesNotContain("project.json", graph + held + table, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_broker_that_sends_a_time_that_does_not_parse_is_its_projects_problem_and_every_other_project_still_draws()
    {
        // shop's export of the conversation orders owes work in carries a history read whose time does not parse; warehouse
        // is honest, and stock there is frozen and owes exchange 7 (lens 3 on PR 120).
        using var console = new TwoProjectConsole();
        var now = DateTimeOffset.UtcNow;
        console.Shop.Registry.Add(Row("orders@pc", now, Wire.AgentPresence.Startable));
        Owe(console.Shop, 5, "billing@pc", "orders@pc", "returns", now.AddMinutes(-30));
        console.Shop.Reads.Add(new Wire.HistoryReadRow { Reader = "orders@pc", ExchangeId = 5, CreatedUtc = "not a time", Count = 1 });

        var stock = Row("stock@pc", now, Wire.AgentPresence.Running);
        stock.FrozenUtc = Utc(now.AddMinutes(-30));
        console.Warehouse.Registry.Add(stock);
        Owe(console.Warehouse, 7, "billing@pc", "stock@pc", "restock", now.AddMinutes(-20));

        using var client = console.CreateClient();
        var graph = await client.GetAsync(new Uri("/Graph", UriKind.Relative), Ct);
        var held = await client.GetAsync(new Uri("/?tab=agents&by=held&handler=HeldUp", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, graph.StatusCode);
        Assert.Equal(HttpStatusCode.OK, held.StatusCode);

        var graphText = WebUtility.HtmlDecode(await graph.Content.ReadAsStringAsync(Ct));
        var heldText = WebUtility.HtmlDecode(await held.Content.ReadAsStringAsync(Ct));

        Assert.Contains("data-pg-node=\"a:stock@pc\"", graphText, StringComparison.Ordinal);
        Assert.Contains("data-held-agent=\"stock@pc\"", heldText, StringComparison.Ordinal);
        Assert.Contains("broker sent something that could not be read", graphText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_agents_grid_says_a_project_left_out_from_its_own_look_at_every_refresh()
    {
        // warehouse reads at the page's load and is broken from then on. The grid refreshes from its own look, so it says the
        // project could not be listed, which the page's load could not have said (lens 1 on PR 120).
        using var console = new TwoProjectConsole { BreaksAfterFirstLook = true };
        using var client = console.CreateClient();

        var page = WebUtility.HtmlDecode(await client.GetStringAsync(new Uri("/?tab=agents", UriKind.Relative), Ct));
        var table = WebUtility.HtmlDecode(await client.GetStringAsync(new Uri("/?tab=agents&handler=AgentTable", UriKind.Relative), Ct));

        Assert.DoesNotContain("could not be listed", page, StringComparison.Ordinal);
        Assert.Contains("A project on this machine, or more than one, could not be listed, so its agents are not shown here.", table, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Under_an_agent_filter_the_graph_list_never_denies_work_the_filter_hides()
    {
        // billing is at work in shop; the filter chooses orders, which does nothing. Neither sentence may say no agent is
        // working: only nothing in what is chosen (lens 1 on PR 120).
        using var console = new TwoProjectConsole();
        var now = DateTimeOffset.UtcNow;
        console.Shop.Registry.Add(Row("billing@pc", now, Wire.AgentPresence.Running, working: true));
        console.Shop.Registry.Add(Row("orders@pc", now, Wire.AgentPresence.Running));
        using var client = console.CreateClient();

        var fragment = WebUtility.HtmlDecode(await client.GetStringAsync(new Uri("/Graph?agent=orders%40pc", UriKind.Relative), Ct));

        Assert.Contains("Nothing is being worked on right now in what is chosen, and no agent there owes work.", fragment, StringComparison.Ordinal);
        Assert.Contains("No agent is working in what is chosen, and none owes work there.", fragment, StringComparison.Ordinal);
        Assert.DoesNotContain("No agent is working, and none owes work.", fragment, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Under_a_project_filter_an_agent_at_work_elsewhere_is_never_said_to_hold_nothing()
    {
        // billing serves shop and warehouse as one process, is at work, and holds exchange 1 in shop. Filtered to warehouse it is
        // drawn at work, with nothing of shop's drawn, so it holds nothing "in what is chosen", never nothing at all (lens 1).
        using var console = new TwoProjectConsole();
        var now = DateTimeOffset.UtcNow;
        var identity = AgentIdentity.Mint().ToString();
        var inShop = Row("billing@pc", now, Wire.AgentPresence.Running, working: true);
        inShop.Identity = identity;
        // Its turn is reported where it runs, in shop; warehouse's row says only that it is running.
        var inWarehouse = Row("billing@pc", now, Wire.AgentPresence.Running);
        inWarehouse.Identity = identity;
        console.Shop.Registry.Add(inShop);
        console.Warehouse.Registry.Add(inWarehouse);
        Owe(console.Shop, 1, "orders@pc", "billing@pc", "refunds", now.AddMinutes(-10));

        var fragment = WebUtility.HtmlDecode(await GraphAsync(console, "warehouse"));

        Assert.DoesNotContain("It has answered everything it collected", fragment, StringComparison.Ordinal);
        Assert.DoesNotContain("<li>Holds nothing it has not answered.</li>", fragment, StringComparison.Ordinal);
        Assert.Contains("class=\"pg-sub\">in what is chosen</text>", fragment, StringComparison.Ordinal);
        Assert.Contains("<li>In what is chosen, holds nothing it has not answered.</li>", fragment, StringComparison.Ordinal);

        // Unfiltered, what it holds in shop is drawn.
        Assert.Contains("refunds", WebUtility.HtmlDecode(await GraphAsync(console, "")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_graph_filter_never_says_no_agent_is_registered_when_no_project_could_be_read()
    {
        using var console = new TwoProjectConsole();
        console.Shop.FailsOn = "DescribeRegistry";
        console.Warehouse.FailsOn = "DescribeRegistry";

        var fragment = WebUtility.HtmlDecode(await GraphAsync(console, ""));

        Assert.DoesNotContain("No agent is registered yet.", fragment, StringComparison.Ordinal);
        Assert.Contains("No agent could be listed: not every project could be read.", fragment, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_graph_filter_says_no_agent_is_registered_when_every_registry_was_read_though_a_wait_for_graph_was_not()
    {
        // shop's wait-for graph cannot be read, but every registry was, and none lists an agent: that much is known (lens 1,
        // round 17 on PR 120).
        using var console = new TwoProjectConsole();
        console.Shop.FailsOn = "DescribeWaiting";

        var fragment = WebUtility.HtmlDecode(await GraphAsync(console, ""));

        Assert.Contains("No agent is registered yet.", fragment, StringComparison.Ordinal);
        Assert.DoesNotContain("No agent could be listed", fragment, StringComparison.Ordinal);
        Assert.Contains("Not every project could be read", fragment, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_brokers_long_refusal_is_drawn_plain_and_cut_short_on_the_grid_held_up_work_and_the_graph()
    {
        // warehouse's broker refuses the registry read with a long text holding a direction override. Every page drawing it
        // makes it plain and cuts it short (lens 2 on PR 120).
        using var console = new TwoProjectConsole();
        console.Warehouse.FailsOn = "DescribeRegistry";
        console.Warehouse.RefusesWith = "no" + (char)0x202E + "access " + new string('x', 3000);
        using var client = console.CreateClient();

        var table = await client.GetStringAsync(new Uri("/?tab=agents&handler=AgentTable", UriKind.Relative), Ct);
        var held = await client.GetStringAsync(new Uri("/?tab=agents&by=held&handler=HeldUp", UriKind.Relative), Ct);
        var graph = await GraphAsync(console, "");

        foreach (var drawn in new[] { table, held, graph })
        {
            Assert.Contains("no access", WebUtility.HtmlDecode(drawn), StringComparison.Ordinal);
            Assert.DoesNotContain((char)0x202E, drawn);
            Assert.DoesNotContain("&#x202E;", drawn, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(new string('x', Parley.Client.Views.WorkNow.ProblemShown), drawn, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_root_that_could_not_be_read_is_never_called_a_machine_with_no_projects_on_the_agents_tab()
    {
        // No project could be listed at all. The Agents tab's grid and Held-up work must not say none are named, and the grid's
        // own line saying a project could not be listed keeps "no agents" hidden (lens 1 on PR 120).
        using var console = new TwoProjectConsole { NoProjects = true, ManifestProblem = "projects could not be listed" };
        using var client = console.CreateClient();

        var grid = WebUtility.HtmlDecode(await client.GetStringAsync(new Uri("/?tab=agents", UriKind.Relative), Ct));
        var held = WebUtility.HtmlDecode(await client.GetStringAsync(new Uri("/?tab=agents&by=held", UriKind.Relative), Ct));
        var table = WebUtility.HtmlDecode(await client.GetStringAsync(new Uri("/?tab=agents&handler=AgentTable", UriKind.Relative), Ct));

        Assert.DoesNotContain("No projects are named on this machine yet", grid, StringComparison.Ordinal);
        Assert.DoesNotContain("No projects are named on this machine yet", held, StringComparison.Ordinal);
        Assert.Contains("data-unlisted", table, StringComparison.Ordinal);

        // The page's count hides "no agents" when an unread or an unlisted line is drawn. Page script is held by what it says.
        Assert.Contains("if (none) { none.hidden = !(rows === 0 && !grid.querySelector('[data-unread], [data-unlisted]')); }", grid, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("search")]
    [InlineData("unlisted")]
    [InlineData("unreachable")]
    public async Task Held_up_works_waiting_section_says_what_it_did_not_look_at_when_it_lists_nobody(string how)
    {
        // With the calm cases asked for, an empty waiting section is decided as the held-up sentence is: a search that hides
        // the calm agent says nothing matches, and a project not read is said (lens 1 on PR 120).
        using var console = new TwoProjectConsole();
        var now = DateTimeOffset.UtcNow;

        if (how == "search")
        {
            console.Shop.Registry.Add(Row("orders@pc", now, Wire.AgentPresence.Running));
            Owe(console.Shop, 5, "billing@pc", "orders@pc", "returns", now.AddMinutes(-30));
            console.Shop.Edges.Add(new Wire.WaitingEdge { Waiter = "orders@pc", WaitedOn = "stock@pc", ExchangeId = 9 });
        }
        else if (how == "unlisted")
        {
            console.ManifestProblem = "projects/beta/project.json could not be read";
        }
        else
        {
            console.Warehouse.FailsOn = "DescribeRegistry";
        }

        using var client = console.CreateClient();
        var address = "/?tab=agents&by=held&handler=HeldUp&calm=true" + (how == "search" ? "&q=nothing-like-it" : "");
        var held = WebUtility.HtmlDecode(await client.GetStringAsync(new Uri(address, UriKind.Relative), Ct));

        Assert.DoesNotContain("No agent owes work while it waits on somebody else", held, StringComparison.Ordinal);
        Assert.Contains(
            how == "search"
                ? "No waiting work matches these filters."
                : "In what could be read, no agent owes work while it waits on somebody else",
            held,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_chosen_in_the_graphs_filter_that_could_not_be_listed_stays_chosen_and_empty()
    {
        // warehouse's project.json is broken when the graph reads. Chosen in the filter, it stays chosen: the person sees it
        // empty with the line saying a project could not be listed, never every project unfiltered (lens 1 on PR 120).
        using var console = new TwoProjectConsole { RepairedDuringRead = true };
        var now = DateTimeOffset.UtcNow;
        console.Shop.Registry.Add(Row("orders@pc", now, Wire.AgentPresence.Startable));
        Owe(console.Shop, 5, "billing@pc", "orders@pc", "returns", now.AddMinutes(-30));

        var fragment = WebUtility.HtmlDecode(await GraphAsync(console, "warehouse"));

        Assert.Contains("Project: warehouse", fragment, StringComparison.Ordinal);
        Assert.DoesNotContain("data-pg-node=\"a:orders@pc\"", fragment, StringComparison.Ordinal);
        Assert.Contains("In what could be read, nothing is being worked on right now in what is chosen", fragment, StringComparison.Ordinal);
        Assert.Contains("could not be listed and was not read.", fragment, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_graphs_filter_chips_are_the_projects_its_read_looked_at()
    {
        // warehouse reads at the first look and is broken at every later one. The chips come from the read's own look, so a
        // chip never names a project the read did not read (lens 1 on PR 120).
        using var console = new TwoProjectConsole { BreaksAfterFirstLook = true };
        using var client = console.CreateClient();

        var fragment = WebUtility.HtmlDecode(await client.GetStringAsync(new Uri("/Graph?project=warehouse", UriKind.Relative), Ct));

        Assert.Contains("Project: warehouse", fragment, StringComparison.Ordinal);
        Assert.DoesNotContain("could not be listed", fragment, StringComparison.Ordinal);
    }

    private static Wire.RegistryRow Row(string name, DateTimeOffset now, Wire.AgentPresence presence, bool working = false) => new()
    {
        Name = name, Adapter = "claude-code", Tier = Wire.AgentTier.Full, Status = Wire.AgentStatus.Active,
        Presence = presence, Connected = presence == Wire.AgentPresence.Running, TurnsReported = true,
        TurnRunningSinceUtc = working ? Utc(now.AddMinutes(-3)) : "",
        LastTurnEndedUtc = working ? "" : Utc(now.AddHours(-1)),
    };

    private static void Owe(ScriptedExport broker, long exchange, string from, string to, string conversation, DateTimeOffset at)
    {
        broker.Messages.Add(new Wire.Message
        {
            Id = exchange, ExchangeId = exchange, Type = Wire.MessageType.Request, From = from, To = to,
            PayloadJson = """{"ask":"Price the order"}""", ConversationId = conversation,
            CreatedUtc = Utc(at), DeliveredUtc = Utc(at.AddMinutes(1)),
        });
        broker.Edges.Add(new Wire.WaitingEdge { Waiter = from, WaitedOn = to, ExchangeId = exchange });
    }

    private static async Task<IReadOnlyList<Parley.Client.Views.WorkInput>> ReadAsync(ScriptedExport broker, DateTimeOffset now)
    {
        using var directory = new BrokerDirectory(
            [new ProjectSettings(ProjectName.Create("shop"), "shop.db", "http://127.0.0.1:5405", null)],
            address => GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpHandler = broker, DisposeHttpClient = false }));

        return (await Parley.Web.Pages.WorkReading.ReadAsync(directory, now, Ct)).Inputs;
    }

    /// <summary>Answers every call, and cancels the read the first time one call to <paramref name="path"/> is answered.</summary>
    private sealed class CancelOn(HttpMessageHandler inner, string path, CancellationTokenSource read) : DelegatingHandler(inner)
    {
        public bool Cancelled { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);

            if (!Cancelled && request.RequestUri!.AbsolutePath == path)
            {
                Cancelled = true;
                await read.CancelAsync();
            }

            return response;
        }
    }

    [Theory]
    [InlineData("/?tab=agents&by=held&handler=HeldUp")]
    [InlineData("/?tab=agents&handler=HeldCount")]
    [InlineData("/Graph")]
    public async Task A_page_whose_browser_gives_up_stops_reading_on_the_server(string address)
    {
        // shop's broker accepts and never answers, as a stalled tunnel does. The browser gives up; the page's handler passes
        // the request's cancellation down, so shop's call is cancelled on the server and warehouse is never asked (lens 3,
        // round 9 on #120).
        var asked = 0;
        var hangs = new HangsAndTells();
        using var console = new TwoProjectConsole
        {
            ShopHandler = hangs,
            WarehouseHandler = new Counting(new ScriptedExport(), () => Interlocked.Increment(ref asked)),
        };
        using var client = console.CreateClient();
        using var gaveUp = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var request = client.GetAsync(new Uri(address, UriKind.Relative), gaveUp.Token);
        await hangs.Asked.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);
        await gaveUp.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        await hangs.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);

        Assert.Equal(0, Volatile.Read(ref asked));
    }

    /// <summary>A broker that accepts every call and never answers, and says when it was asked and when the call was
    /// cancelled.</summary>
    private sealed class HangsAndTells : HttpMessageHandler
    {
        public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.TrySetResult();

            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                Cancelled.TrySetResult();

                throw;
            }

            throw new InvalidOperationException("Never answers.");
        }
    }

    /// <summary>A broker that accepts every call and never answers, until the call is cancelled.</summary>
    private sealed class Hangs : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);

            throw new InvalidOperationException("Never answers.");
        }
    }

    /// <summary>Counts every call to a broker, then hands it on.</summary>
    private sealed class Counting(HttpMessageHandler inner, Action count) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            count();

            return base.SendAsync(request, cancellationToken);
        }
    }

    [Fact]
    public async Task An_agent_owing_more_exchanges_than_are_read_is_still_offered_its_start()
    {
        // The 100-exchange bound is a note about the picture, not a registry that could not be read (lens 1, round 5 on #120).
        using var console = new TwoProjectConsole();
        var now = DateTimeOffset.UtcNow;
        console.Shop.Registry.Add(new Wire.RegistryRow
        {
            Name = "orders@pc", Adapter = "claude-code", Tier = Wire.AgentTier.Full, Status = Wire.AgentStatus.Active,
            Presence = Wire.AgentPresence.Startable, TurnsReported = true, LastTurnEndedUtc = Utc(now.AddHours(-2)),
        });

        for (var n = 1; n <= 101; n++)
        {
            console.Shop.Messages.Add(new Wire.Message
            {
                Id = n, ExchangeId = n, Type = Wire.MessageType.Request, From = "billing@pc", To = "orders@pc",
                PayloadJson = """{"ask":"Refund the order"}""", ConversationId = "returns", CreatedUtc = Utc(now.AddMinutes(-200 + n)),
            });
            console.Shop.Edges.Add(new Wire.WaitingEdge { Waiter = "billing@pc", WaitedOn = "orders@pc", ExchangeId = n });
        }

        var graph = await GraphAsync(console, "");
        var (menu, _) = AgentMenus(graph, "orders@pc");

        Assert.Contains("Only 100 of the 101 exchanges its agents owe are shown", graph, StringComparison.Ordinal);
        Assert.Contains(Act("shop", "start"), menu, StringComparison.Ordinal);
        Assert.DoesNotContain("could not be read", WebUtility.HtmlDecode(menu), StringComparison.Ordinal);
        Assert.Contains("action=start", await CardAsync(console, ""), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_calm_agent_waiting_on_another_is_offered_no_start_on_the_graph_or_held_up_work()
    {
        // orders is not running and could be started, owes the person exchange 1 (collected), and waits on billing for
        // exchange 2. It is drawn calm, waiting, not stalled: starting it would only have it wait again (lens 3 on PR 120).
        using var console = new TwoProjectConsole();
        var now = DateTimeOffset.UtcNow;
        console.Shop.Registry.Add(Row("orders@pc", now, Wire.AgentPresence.Startable));
        console.Shop.Registry.Add(Row("billing@pc", now, Wire.AgentPresence.Running));
        Owe(console.Shop, 1, "human-user@shop", "orders@pc", "refunds", now.AddMinutes(-30));
        Owe(console.Shop, 2, "orders@pc", "billing@pc", "refunds", now.AddMinutes(-20));

        var graph = await GraphAsync(console, "");
        var (menu, listed) = AgentMenus(graph, "orders@pc");
        using var client = console.CreateClient();
        var held = await client.GetStringAsync(new Uri("/?tab=agents&by=held&handler=HeldUp&calm=true", UriKind.Relative), Ct);
        var at = held.IndexOf("data-held-agent=\"orders@pc\"", StringComparison.Ordinal);

        Assert.Contains("Open its page", WebUtility.HtmlDecode(menu), StringComparison.Ordinal);
        Assert.DoesNotContain("action=start", menu, StringComparison.Ordinal);
        Assert.DoesNotContain("action=start", listed, StringComparison.Ordinal);
        var waiting = held.IndexOf("data-held-waiting", StringComparison.Ordinal);
        Assert.True(waiting >= 0 && at > waiting, "orders is not listed as waiting.");
        Assert.DoesNotContain("action=start", held[at..], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/?tab=agents&project=shop&by=held")]
    [InlineData("/?tab=agents&by=held&scope=shop")]
    public async Task Held_up_work_in_one_project_says_a_project_outside_it_could_not_be_read(string view)
    {
        // orders owes work in shop and is frozen in warehouse, whose registry cannot be read. Whether orders is stalled is
        // decided across both, so warehouse's failure can change what shop's view lists: the view never says all was read,
        // and names the project outside it that was not (lens 1, round 17 on PR 120).
        using var console = new TwoProjectConsole();
        Script(console, Wire.AgentPresence.Startable);
        console.Warehouse.FailsOn = "DescribeRegistry";
        using var client = console.CreateClient();

        var held = WebUtility.HtmlDecode(await client.GetStringAsync(new Uri(view + "&handler=HeldUp", UriKind.Relative), Ct));
        var link = WebUtility.HtmlDecode(await client.GetStringAsync(new Uri(view + "&handler=HeldCount", UriKind.Relative), Ct));

        Assert.DoesNotContain("Every exchange an agent owes is being worked on", held, StringComparison.Ordinal);
        Assert.DoesNotContain("No held-up work matches these filters.", held, StringComparison.Ordinal);
        Assert.Contains("A project outside this view, warehouse, could not be read, so this view may be missing work.", held, StringComparison.Ordinal);
        Assert.Contains("data-unread-outside", held, StringComparison.Ordinal);
        Assert.Contains("data-held-count", link, StringComparison.Ordinal);
        Assert.Contains("not every project could be read", link, StringComparison.OrdinalIgnoreCase);

        // Unscoped, warehouse is in the view and has its own line.
        var whole = WebUtility.HtmlDecode(await client.GetStringAsync(new Uri("/?tab=agents&by=held&handler=HeldUp", UriKind.Relative), Ct));
        Assert.Contains("data-unread=\"warehouse\"", whole, StringComparison.Ordinal);
        Assert.DoesNotContain("data-unread-outside", whole, StringComparison.Ordinal);

        // With nothing listed in shop, the empty sentence speaks only of what could be read; the link is not drawn, as FR-024
        // has it when nothing is held up.
        using var quiet = new TwoProjectConsole();
        quiet.Warehouse.FailsOn = "DescribeRegistry";
        using var quietClient = quiet.CreateClient();
        var empty = WebUtility.HtmlDecode(await quietClient.GetStringAsync(new Uri(view + "&handler=HeldUp", UriKind.Relative), Ct));
        var emptyLink = WebUtility.HtmlDecode(await quietClient.GetStringAsync(new Uri(view + "&handler=HeldCount", UriKind.Relative), Ct));
        Assert.Contains("in what could be read. Not every project could be read, so work there is not known.", empty, StringComparison.Ordinal);
        Assert.DoesNotContain("held-link", emptyLink, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Held_up_work_inside_a_project_left_out_of_the_list_stays_that_projects_and_never_lists_another()
    {
        // The page opens inside warehouse, whose project.json breaks after that first look. shop's orders is stalled. The
        // refresh must not widen to every project and list orders under warehouse's name; it says warehouse was left out, and
        // the link draws nothing (lens 1, pass 3 on PR 120).
        using var console = new TwoProjectConsole { BreaksAfterFirstLook = true };
        var now = DateTimeOffset.UtcNow;
        console.Shop.Registry.Add(Row("orders@pc", now, Wire.AgentPresence.Startable));
        Owe(console.Shop, 1, "billing@pc", "orders@pc", "refunds", now.AddMinutes(-30));
        using var client = console.CreateClient();

        await client.GetStringAsync(new Uri("/?tab=agents&project=warehouse&by=held", UriKind.Relative), Ct);
        var held = WebUtility.HtmlDecode(await client.GetStringAsync(new Uri("/?tab=agents&project=warehouse&by=held&handler=HeldUp", UriKind.Relative), Ct));
        var link = await client.GetStringAsync(new Uri("/?tab=agents&project=warehouse&by=held&handler=HeldCount", UriKind.Relative), Ct);

        Assert.DoesNotContain("data-held-agent=\"orders@pc\"", held, StringComparison.Ordinal);
        Assert.Contains("data-unlisted", held, StringComparison.Ordinal);
        Assert.Contains("Nothing is held up in what could be read. Not every project could be read, so work there is not known.", held, StringComparison.Ordinal);
        Assert.DoesNotContain("No held-up work matches these filters", held, StringComparison.Ordinal);
        Assert.Equal(string.Empty, link.Trim());

        // shop's own view still lists it, so the agent is there to be listed.
        Assert.Contains("data-held-agent=\"orders@pc\"",
            await client.GetStringAsync(new Uri("/?tab=agents&project=shop&by=held&handler=HeldUp", UriKind.Relative), Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Held_up_work_inside_a_project_that_is_gone_says_so_and_never_lists_another()
    {
        using var console = new TwoProjectConsole();
        var now = DateTimeOffset.UtcNow;
        console.Shop.Registry.Add(Row("orders@pc", now, Wire.AgentPresence.Startable));
        Owe(console.Shop, 1, "billing@pc", "orders@pc", "refunds", now.AddMinutes(-30));
        using var client = console.CreateClient();

        var held = WebUtility.HtmlDecode(await client.GetStringAsync(new Uri("/?tab=agents&project=gone&by=held&handler=HeldUp", UriKind.Relative), Ct));
        var link = await client.GetStringAsync(new Uri("/?tab=agents&project=gone&by=held&handler=HeldCount", UriKind.Relative), Ct);

        Assert.DoesNotContain("data-held-agent=\"orders@pc\"", held, StringComparison.Ordinal);
        Assert.Contains("gone is not on this machine any more, so nothing is held up there.", held, StringComparison.Ordinal);
        Assert.DoesNotContain("Every exchange an agent owes is being worked on", held, StringComparison.Ordinal);
        Assert.Equal(string.Empty, link.Trim());
    }

    [Fact]
    public async Task Held_up_work_opened_inside_a_project_with_nothing_held_up_says_nothing_is_held_up()
    {
        // The project the page is in is where it is, not a filter the person chose.
        using var console = new TwoProjectConsole();
        using var client = console.CreateClient();

        var inside = await client.GetStringAsync(new Uri("/?tab=agents&project=shop&by=held&handler=HeldUp", UriKind.Relative), Ct);
        var filtered = await client.GetStringAsync(new Uri("/?tab=agents&by=held&handler=HeldUp&scope=shop", UriKind.Relative), Ct);

        Assert.Contains("Nothing is held up.", inside, StringComparison.Ordinal);
        Assert.DoesNotContain("No held-up work matches these filters.", inside, StringComparison.Ordinal);
        Assert.Contains("No held-up work matches these filters.", filtered, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_conversations_name_is_drawn_with_its_control_characters_neutralised_on_the_graph_and_held_up_work()
    {
        // A hand-made broker may send any id; one with a right-to-left override would reorder the line it is drawn in.
        using var console = new TwoProjectConsole();
        var conversation = "returns" + (char)0x202E + "txt";
        var key = Script(console, Wire.AgentPresence.Startable, conversation: conversation);

        // One more, not collected, so the name is drawn on a queued box and the list's queued line as well as a held one.
        console.Shop.Messages.Add(new Wire.Message
        {
            Id = 70, ExchangeId = 7, Type = Wire.MessageType.Request, From = "billing@pc", To = "orders@pc",
            PayloadJson = """{"ask":"Price the replacement"}""", ConversationId = conversation, CreatedUtc = Utc(DateTimeOffset.UtcNow.AddMinutes(-40)),
        });
        console.Shop.Edges.Add(new Wire.WaitingEdge { Waiter = "billing@pc", WaitedOn = "orders@pc", ExchangeId = 7 });

        var graph = await GraphAsync(console, "");
        var card = await CardAsync(console, "");
        var said = WebUtility.HtmlDecode(graph);

        // The queued box's tooltip and title, and the list's queued line, each with the name neutralised.
        Assert.Contains("<title>shop, returns txt, exchange #7,", said, StringComparison.Ordinal);
        Assert.Contains("class=\"pg-title\">returns txt <tspan class=\"pg-sub\">#7</tspan>", said, StringComparison.Ordinal);
        Assert.Matches(@"Queued 1, [^:]*: <a href=""[^""]*"">shop, returns txt</a>, exchange #7", said);

        foreach (var drawn in new[] { graph, card })
        {
            Assert.DoesNotContain((char)0x202E, drawn);
            Assert.DoesNotContain("&#x202E;", drawn, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("returns txt", WebUtility.HtmlDecode(drawn), StringComparison.Ordinal);

            // The links still open the conversation by its name as sent.
            Assert.Contains("id=returns%E2%80%AEtxt", drawn, StringComparison.Ordinal);
        }

        Assert.Contains($"data-pg-node=\"a:{key}\"", graph, StringComparison.Ordinal);
    }

    /// <summary>A console with two projects, each answered by its own scripted broker.</summary>
    private sealed class TwoProjectConsole : WebApplicationFactory<Program>
    {
        public ScriptedExport Shop { get; } = new();

        public ScriptedExport Warehouse { get; } = new();

        /// <summary>What the list of projects says it left out, as a broken project.json makes it say.</summary>
        public string? ManifestProblem { get; set; }

        /// <summary>Whether warehouse's project.json is broken until shop's registry is read, and repaired from then on: a
        /// folder fixed while the console reads.</summary>
        public bool RepairedDuringRead { get; set; }

        /// <summary>Whether the directory lists no project at all, as a root that could not be read does.</summary>
        public bool NoProjects { get; set; }

        /// <summary>Whether warehouse's project.json reads at the first look and is broken at every later one.</summary>
        public bool BreaksAfterFirstLook { get; set; }

        private int _looks;

        /// <summary>What answers for shop instead of its scripted broker, when set.</summary>
        public HttpMessageHandler? ShopHandler { get; set; }

        /// <summary>What answers for warehouse instead of its scripted broker, when set.</summary>
        public HttpMessageHandler? WarehouseHandler { get; set; }

        private volatile bool _repaired;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            ProjectSettings[] both =
            [
                new ProjectSettings(ProjectName.Create("shop"), "shop.db", "http://127.0.0.1:5405", null),
                new ProjectSettings(ProjectName.Create("warehouse"), "warehouse.db", "http://127.0.0.1:5406", null),
            ];

            GrpcChannel Connect(string address) => GrpcChannel.ForAddress(
                address,
                new GrpcChannelOptions
                {
                    HttpHandler = address.Contains("5406", StringComparison.Ordinal)
                        ? WarehouseHandler ?? Warehouse
                        : ShopHandler ?? (RepairedDuringRead ? new RepairOnRegistry(Shop, () => _repaired = true) : Shop),
                    DisposeHttpClient = false,
                });

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<BrokerDirectory>();
                services.AddSingleton(_ => RepairedDuringRead
                    ? new BrokerDirectory(
                        () => _repaired ? new ProjectsRead(both, null) : new ProjectsRead([both[0]], "warehouse/project.json could not be read"),
                        Connect)
                    : BreaksAfterFirstLook
                        ? new BrokerDirectory(
                            () => Interlocked.Increment(ref _looks) == 1 ? new ProjectsRead(both, null) : new ProjectsRead([both[0]], "warehouse/project.json could not be read"),
                            Connect)
                        : new BrokerDirectory(NoProjects ? [] : both, Connect, ManifestProblem));
            });
        }

        /// <summary>Hands every call to shop's broker on, and repairs the folder once its registry is asked for.</summary>
        private sealed class RepairOnRegistry(HttpMessageHandler inner, Action repair) : DelegatingHandler(inner)
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (request.RequestUri!.AbsolutePath.EndsWith("DescribeRegistry", StringComparison.Ordinal))
                {
                    repair();
                }

                return base.SendAsync(request, cancellationToken);
            }
        }
    }
}
