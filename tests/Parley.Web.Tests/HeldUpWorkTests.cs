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
    /// works and owes exchange 8. In warehouse, stock is stopped and owes exchange 7.</summary>
    private static void Script(TwoProjectConsole console)
    {
        var now = DateTimeOffset.UtcNow;

        console.Shop.Registry.Add(Row("orders@pc", Wire.AgentPresence.Startable, now));
        console.Shop.Registry.Add(Row("billing@pc", Wire.AgentPresence.Running, now, working: true));
        Owes(console.Shop, 51, 5, "human-user@shop", "orders@pc", "returns", "Refund order 1042 to store credit", now.AddMinutes(-50), delivered: true);
        Owes(console.Shop, 61, 6, "billing@pc", "orders@pc", "basket-tax", "Show the tax on its own line?", now.AddDays(-3), delivered: false);
        Owes(console.Shop, 81, 8, "orders@pc", "billing@pc", "refunds", "Check the refund total", now.AddMinutes(-5), delivered: true);

        var stock = Row("stock@pc", Wire.AgentPresence.Running, now);
        stock.HeldUtc = Utc(now.AddMinutes(-30));
        stock.HeldFor = Wire.HoldReason.Person;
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
        Assert.Contains("stopped by you — owes 1 exchange, not being worked on", said, StringComparison.Ordinal);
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
    public async Task Each_line_offers_open_move_and_close_and_each_agent_start_as_links_only()
    {
        using var console = new TwoProjectConsole();
        Script(console);

        var fragment = await HeldUpAsync(console);
        var orders = CardOf(fragment, "orders@pc");
        var stock = CardOf(fragment, "stock@pc");

        Assert.Contains("href=\"/Conversations/Detail?project=shop&amp;id=returns#m51\"", orders, StringComparison.Ordinal);
        Assert.Contains("href=\"/Conversations/Move?project=shop&amp;id=returns&amp;x=5\"", orders, StringComparison.Ordinal);
        Assert.Contains("href=\"/Projects/Act?project=shop&amp;action=forceconclude&amp;subject=returns\"", orders, StringComparison.Ordinal);
        Assert.Contains("href=\"/Projects/ActMany?act=start&amp;agent=orders@pc&amp;within=shop&amp;back=%2FProjects%2FAgent", orders, StringComparison.Ordinal);

        // Stopped by the person: the one act that ends a stop is Start.
        Assert.Contains("stopped by you — owes", WebUtility.HtmlDecode(stock), StringComparison.Ordinal);
        Assert.Contains("href=\"/Projects/ActMany?act=start&amp;agent=stock@pc&amp;within=warehouse&amp;", stock, StringComparison.Ordinal);
        Assert.DoesNotContain("act=stop", stock, StringComparison.Ordinal);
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

    [Theory]
    [InlineData("")]
    [InlineData("&scope=shop")]
    public async Task An_agent_stopped_in_one_project_is_offered_the_start_that_ends_it_in_all_of_them(string query)
    {
        // orders serves shop and warehouse as one process, owes work in shop, where its row is startable, and is stopped in
        // warehouse. The start names no project's row: it goes to the page that ends the stop wherever it stands (SPEC.md §14).
        using var console = new TwoProjectConsole();
        var now = DateTimeOffset.UtcNow;
        var identity = AgentIdentity.Mint().ToString();
        var here = Row("orders@pc", Wire.AgentPresence.Startable, now);
        here.Identity = identity;
        var there = Row("orders@pc", Wire.AgentPresence.Startable, now);
        there.Identity = identity;
        there.HeldUtc = Utc(now.AddMinutes(-30));
        there.HeldFor = Wire.HoldReason.Person;
        console.Shop.Registry.Add(here);
        console.Warehouse.Registry.Add(there);
        Owes(console.Shop, 51, 5, "billing@pc", "orders@pc", "returns", "Refund order 1042 to store credit", now.AddMinutes(-50), delivered: true);

        var orders = CardOf(await HeldUpAsync(console, query), "orders@pc");

        Assert.Contains("stopped by you — owes 1 exchange, not being worked on", WebUtility.HtmlDecode(orders), StringComparison.Ordinal);
        Assert.Contains("href=\"/Projects/ActMany?act=start&amp;agent=orders@pc&amp;within=", orders, StringComparison.Ordinal);
        Assert.DoesNotContain("/Projects/Act?project=warehouse", orders, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_older_answer_to_held_up_work_that_lands_after_a_newer_one_is_dropped()
    {
        // Flipping the switch twice quickly asks twice; each read is numbered, as the graph's are, and only the latest is drawn.
        using var console = new TwoProjectConsole();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri("/?tab=agents&by=held", UriKind.Relative), Ct);

        Assert.Contains("var mine = ++heldAsked;", page, StringComparison.Ordinal);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Count(page, @"if \(mine !== heldAsked\) \{ return; \}"));
        Assert.True(
            page.IndexOf("if (mine !== heldAsked) { return; }", StringComparison.Ordinal)
                < page.IndexOf("view.replaceChildren(parse(text));", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_timer_starts_no_read_while_one_is_under_way_and_a_change_the_person_makes_cancels_it()
    {
        // One project's broker that never answers makes a read longer than two ticks; a newer read every tick dropped every
        // answer and piled reads up on the server (lens 1 on #120). The page's script is held as the repository holds others:
        // by what it says.
        using var console = new TwoProjectConsole();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri("/?tab=agents&by=held", UriKind.Relative), Ct);

        // The view: the timer skips while a read is under way; the switch replaces it and cancels it with the request.
        Assert.Contains("if (heldInFlight) { if (!replace) { return; } heldInFlight.abort(); }", page, StringComparison.Ordinal);
        Assert.Contains("var stop = new AbortController();\n                heldInFlight = stop;", page.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("credentials: 'same-origin', signal: stop.signal })", page, StringComparison.Ordinal);
        Assert.Contains(".then(function () { if (heldInFlight === stop) { heldInFlight = null; } });", page, StringComparison.Ordinal);
        Assert.Contains("setInterval(function () { heldRefresh(false); }, 15000);", page, StringComparison.Ordinal);
        Assert.DoesNotContain("setInterval(heldRefresh, 15000);", page, StringComparison.Ordinal);
        Assert.Matches(@"localStorage\.removeItem\(calmKey\); \} \} catch \(e\) \{ \}\s*heldRefresh\(true\);", page);

        // The graph panel, on every page: the same rule for its timer, and a panel closed cancels its read.
        Assert.Contains("if (inFlight) { if (tick === true) { return; } inFlight.abort(); }", page, StringComparison.Ordinal);
        Assert.Contains("var stop = new AbortController();\n                    inFlight = stop;", page.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains(".then(function () { if (inFlight === stop) { inFlight = null; } });", page, StringComparison.Ordinal);

        // An older answer, or an older failure, is dropped: both the answer and the catch ask whether theirs is the newest.
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Count(page, @"if \(mine !== asked\) \{ return; \}"));
        Assert.Matches(@"\.catch\(function \(\) \{\s*if \(mine !== asked\) \{ return; \}", page);

        // A fold, a chip taken off and the filter's boxes are the person's changes: each asks afresh, replacing a read under
        // way, and only the timer asks as a tick.
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Count(page, @"save\(\); read\(\);"));
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(page, @"read\(true\)"));
        Assert.Matches(@"state\.folded = state\.folded\.slice\(-50\); \}\s*save\(\); read\(\);", page);
        Assert.Matches(@"return n !== drop\.value; \}\);\s*save\(\); read\(\);", page);
        Assert.Matches(@"state\.agents = ticked\(""agent""\);\s*save\(\); read\(\);", page);
        Assert.Contains("setInterval(function () { read(true); }, 15000);", page, StringComparison.Ordinal);
        Assert.DoesNotContain("setInterval(read, 15000);", page, StringComparison.Ordinal);
        Assert.Contains("if (!state.open && inFlight) { inFlight.abort(); inFlight = null; }", page, StringComparison.Ordinal);
        Assert.Contains("\"Accept\": \"text/html\" }, signal: stop.signal })", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task By_state_reads_how_many_are_held_up_once_at_a_time()
    {
        using var console = new TwoProjectConsole();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri("/?tab=agents", UriKind.Relative), Ct);

        Assert.Contains("if (heldLinkInFlight) { return; }\n                    heldLinkInFlight = true;", page.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains(".then(function () { heldLinkInFlight = false; });", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_headline_counts_what_each_card_says_is_owed_not_only_the_lines_a_search_leaves()
    {
        // orders owes exchanges 5 and 6; a search for "basket" leaves one line on its card, which still says it owes 2.
        using var console = new TwoProjectConsole();
        Script(console);

        var fragment = WebUtility.HtmlDecode(await HeldUpAsync(console, "&q=basket"));

        Assert.Contains("owes 2 exchanges", fragment, StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(fragment, "data-held-exchange="));
        Assert.Contains("1 agent is holding up 2 exchanges that nothing is", fragment, StringComparison.Ordinal);
        Assert.Contains("data-held-owes=\"2\"", fragment, StringComparison.Ordinal);

        // The tally the page draws beside the toggle sums the same attribute, never the listed lines.
        using var client = console.CreateClient();
        var page = await client.GetStringAsync(new Uri("/?tab=agents&by=held", UriKind.Relative), Ct);

        Assert.Contains(
            "var lines = Array.prototype.reduce.call(stalls, function (sum, card) { return sum + (parseInt(card.getAttribute('data-held-owes'), 10) || 0); }, 0);",
            page,
            StringComparison.Ordinal);
        Assert.DoesNotContain("querySelectorAll('.held-alarm [data-held-exchange]').length", page, StringComparison.Ordinal);

        // Only the alarmed cards count as held up; the calm ones are counted apart, as waiting.
        Assert.Contains("var stalls = grid.querySelectorAll('.held-alarm[data-held-agent]');", page, StringComparison.Ordinal);
        Assert.Contains("var calmAgents = grid.querySelectorAll('.held-calm[data-held-agent]').length;", page, StringComparison.Ordinal);
        Assert.Contains("if (calmAgents > 0) { said += (said ? ' · ' : '') + calmAgents + ' waiting'; }", page, StringComparison.Ordinal);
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
    public async Task The_search_matches_a_conversation_or_a_project_as_well_as_an_ask()
    {
        using var console = new TwoProjectConsole();
        Script(console);

        var conversation = await HeldUpAsync(console, "&q=basket");
        Assert.Contains("data-held-exchange=\"shop:6\"", conversation, StringComparison.Ordinal);
        Assert.DoesNotContain("data-held-exchange=\"shop:5\"", conversation, StringComparison.Ordinal);
        Assert.DoesNotContain("data-held-agent=\"stock@pc\"", conversation, StringComparison.Ordinal);

        var project = await HeldUpAsync(console, "&q=wareh");
        Assert.Contains("data-held-exchange=\"warehouse:7\"", project, StringComparison.Ordinal);
        Assert.DoesNotContain("data-held-agent=\"orders@pc\"", project, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_project_filter_leaves_out_an_agent_that_owes_nothing_there_though_it_serves_it()
    {
        using var console = new TwoProjectConsole();
        Script(console);

        // orders serves warehouse too, as the same checkout, and owes nothing there.
        var identity = AgentIdentity.Mint().ToString();
        console.Shop.Registry.Single(r => r.Name == "orders@pc").Identity = identity;
        var there = Row("orders@pc", Wire.AgentPresence.Startable, DateTimeOffset.UtcNow);
        there.Identity = identity;
        console.Warehouse.Registry.Add(there);

        var warehouse = await HeldUpAsync(console, "&scope=warehouse");
        Assert.Contains("data-held-agent=\"stock@pc\"", warehouse, StringComparison.Ordinal);
        Assert.DoesNotContain("data-held-agent=\"orders@pc\"", warehouse, StringComparison.Ordinal);
        Assert.DoesNotContain("not listed here", warehouse, StringComparison.Ordinal);

        using var client = console.CreateClient();
        var count = await client.GetStringAsync(new Uri("/?tab=agents&scope=warehouse&handler=HeldCount", UriKind.Relative), Ct);
        Assert.Contains("data-held-count=\"1\"", count, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Work_owed_that_could_not_be_listed_is_counted_as_not_listed()
    {
        using var console = new TwoProjectConsole();
        Script(console);

        // Exchange 9 waits on orders, but no message on it is addressed to orders, so there is nothing to list.
        console.Shop.Messages.Add(new Wire.Message
        {
            Id = 91, ExchangeId = 9, Type = Wire.MessageType.Request, From = "orders@pc", To = "billing@pc",
            PayloadJson = """{"ask":"x"}""", ConversationId = "returns", CreatedUtc = Utc(DateTimeOffset.UtcNow.AddMinutes(-9)),
        });
        console.Shop.Edges.Add(new Wire.WaitingEdge { Waiter = "billing@pc", WaitedOn = "orders@pc", ExchangeId = 9 });

        var orders = WebUtility.HtmlDecode(CardOf(await HeldUpAsync(console), "orders@pc"));

        Assert.Contains("1 more exchange it owes is not listed here.", orders, StringComparison.Ordinal);
        Assert.DoesNotContain("not listed here", WebUtility.HtmlDecode(CardOf(await HeldUpAsync(console), "stock@pc")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_filter_names_only_its_own_project_that_could_not_be_read()
    {
        using var console = new TwoProjectConsole();
        Script(console);
        console.Warehouse.FailsOn = "DescribeRegistry";

        Assert.DoesNotContain("data-unread=\"warehouse\"", await HeldUpAsync(console, "&scope=shop"), StringComparison.Ordinal);
        Assert.Contains("data-unread=\"warehouse\"", await HeldUpAsync(console, "&scope=warehouse"), StringComparison.Ordinal);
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
    public async Task What_a_broker_says_when_it_refuses_a_read_is_drawn_with_its_control_characters_neutralised()
    {
        using var console = new TwoProjectConsole();
        Script(console);
        console.Warehouse.FailsOn = "DescribeRegistry";
        console.Warehouse.RefusesWith = "store " + (char)0x202E + "locked" + (char)0x1B + "[31m";

        var said = WebUtility.HtmlDecode(await HeldUpAsync(console));

        Assert.Contains("This project's broker refused the read: store  locked [31m", said, StringComparison.Ordinal);
        Assert.DoesNotContain(((char)0x202E).ToString(), said, StringComparison.Ordinal);
        Assert.DoesNotContain(((char)0x1B).ToString(), said, StringComparison.Ordinal);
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

    [Fact]
    public async Task The_persons_own_request_offers_close_without_answering_and_an_agents_does_not()
    {
        using var console = new TwoProjectConsole();
        Script(console);

        var fragment = await HeldUpAsync(console);
        var orders = CardOf(fragment, "orders@pc");

        // Exchange 5 is the person's: it offers the Inbox's Close, named for its exchange. Exchange 6 is billing's, which
        // close_request refuses (SPEC.md §10.2), so it is not offered there.
        var mine = LineOf(orders, "shop:5");
        Assert.Contains("data-held-close data-project=\"shop\" data-exchange=\"5\"", mine, StringComparison.Ordinal);
        Assert.Contains("Close without answering<span class=\"visually-hidden\">: returns, exchange #5</span>", mine, StringComparison.Ordinal);
        Assert.DoesNotContain("data-held-close", LineOf(orders, "shop:6"), StringComparison.Ordinal);

        // A button that submits the page's form: the refreshed region still holds no form and no token.
        Assert.Contains("<button type=\"button\"", mine, StringComparison.Ordinal);
        Assert.DoesNotContain("<form", fragment, StringComparison.Ordinal);
        Assert.DoesNotContain("__RequestVerificationToken", fragment, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Close_without_answering_submits_the_inboxs_own_close_form()
    {
        using var console = new TwoProjectConsole();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri("/?tab=agents&by=held", UriKind.Relative), Ct);
        var form = System.Text.RegularExpressions.Regex.Match(
            page, "<form[^>]*id=\"held-close\"[^>]*>.*?</form>", System.Text.RegularExpressions.RegexOptions.Singleline, TimeSpan.FromSeconds(2)).Value;

        Assert.NotEmpty(form);
        Assert.Contains("action=\"/Inbox?view=closed&amp;handler=Close\"", form, StringComparison.Ordinal);
        Assert.Contains("method=\"post\"", form, StringComparison.Ordinal);
        Assert.Contains("name=\"__RequestVerificationToken\"", form, StringComparison.Ordinal);
        Assert.Contains("name=\"For\"", form, StringComparison.Ordinal);
        Assert.Contains("name=\"Exchange\"", form, StringComparison.Ordinal);

        // The fields are the ones the Inbox's Close reads from the form, so nothing new acts here.
        var inbox = typeof(Parley.Web.Pages.InboxModel);
        Assert.NotNull(inbox.GetMethod("OnPostCloseAsync"));

        foreach (var field in new[] { "For", "Exchange" })
        {
            var property = inbox.GetProperty(field);
            Assert.NotNull(property);
            Assert.NotNull(property.GetCustomAttributes(typeof(Microsoft.AspNetCore.Mvc.FromFormAttribute), inherit: true).SingleOrDefault());
        }
    }

    /// <summary>The calm case: inventory is open outside Parley and owes exchange 9, the person's.</summary>
    private static void ScriptCalm(TwoProjectConsole console)
    {
        var now = DateTimeOffset.UtcNow;
        var outside = Row("inventory@pc", Wire.AgentPresence.Running, now);
        outside.OpenOutside = true;
        outside.TurnsReported = false;
        console.Shop.Registry.Add(outside);
        Owes(console.Shop, 91, 9, "human-user@shop", "inventory@pc", "stock-count", "Count the returns shelf", now.AddHours(-1), delivered: true);
    }

    [Fact]
    public async Task Work_that_is_waiting_is_listed_only_with_the_switch_on_and_drawn_as_calm()
    {
        using var console = new TwoProjectConsole();
        Script(console);
        ScriptCalm(console);

        var off = await HeldUpAsync(console);
        Assert.DoesNotContain("data-held-agent=\"inventory@pc\"", off, StringComparison.Ordinal);
        Assert.DoesNotContain("data-held-waiting", off, StringComparison.Ordinal);

        var on = await HeldUpAsync(console, "&calm=true");
        var said = WebUtility.HtmlDecode(on);

        // Listed under its own heading, after every stall, edged calm, and never called stalled or counted as held up.
        var waiting = on.IndexOf("data-held-waiting", StringComparison.Ordinal);
        Assert.True(waiting > on.IndexOf("data-held-agent=\"stock@pc\"", StringComparison.Ordinal));
        Assert.True(on.IndexOf("data-held-agent=\"inventory@pc\"", StringComparison.Ordinal) > waiting);
        Assert.Contains("Waiting, not stalled", said, StringComparison.Ordinal);
        Assert.Contains("class=\"view-card held-agent held-calm\" aria-labelledby=\"held-a2\" data-held-agent=\"inventory@pc\"", on, StringComparison.Ordinal);

        var calm = WebUtility.HtmlDecode(CardOf(on, "inventory@pc"));
        Assert.Contains("open outside Parley, Parley cannot tell whether it is working — owes 1 exchange", calm, StringComparison.Ordinal);
        Assert.DoesNotContain("not being worked on", calm, StringComparison.Ordinal);
        Assert.DoesNotContain("stopped", calm, StringComparison.Ordinal);
        Assert.Contains("2 agents are holding up 3 exchanges", said, StringComparison.Ordinal);

        // Its lines offer what any line offers, and the person's own Request its Close.
        Assert.Contains("data-held-close data-project=\"shop\" data-exchange=\"9\"", calm, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_switch_on_with_nothing_waiting_says_so_and_nothing_held_up_still_says_so()
    {
        using var console = new TwoProjectConsole();
        console.Shop.Registry.Add(Row("orders@pc", Wire.AgentPresence.Startable, DateTimeOffset.UtcNow));

        var on = await HeldUpAsync(console, "&calm=true");

        Assert.Contains("Nothing is held up.", on, StringComparison.Ordinal);
        Assert.Contains("data-held-waiting-none", on, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_held_up_view_draws_its_switch_off_and_the_page_remembers_it_in_this_browser()
    {
        using var console = new TwoProjectConsole();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri("/?tab=agents&by=held", UriKind.Relative), Ct);

        // Off as drawn, a labelled switch the note describes; the page's script turns it on from storage.
        Assert.Contains("<input type=\"checkbox\" role=\"switch\" id=\"held-calm\" data-held-calm aria-describedby=\"held-calm-note\" />", page, StringComparison.Ordinal);
        Assert.Contains("<label class=\"switch\" for=\"held-calm\">", page, StringComparison.Ordinal);
        Assert.Contains("id=\"held-calm-note\"", page, StringComparison.Ordinal);
        Assert.Contains("localStorage.getItem(calmKey) === 'on'", page, StringComparison.Ordinal);
        Assert.Contains("if (calm.checked) { q.set('calm', 'true'); }", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task By_state_links_to_held_up_work_with_how_many_agents_are_holding_it_up()
    {
        using var console = new TwoProjectConsole();
        Script(console);
        ScriptCalm(console);
        using var client = console.CreateClient();

        var link = await client.GetStringAsync(new Uri("/?tab=agents&handler=HeldCount", UriKind.Relative), Ct);

        // orders and stock; inventory is waiting, which is not held up.
        Assert.Contains("<a class=\"held-link\" href=\"/?tab=agents&amp;by=held\" data-held-count=\"2\">", link, StringComparison.Ordinal);
        Assert.Contains("2 held up<span class=\"visually-hidden\">: 2 agents are holding up work. Open Held-up work.</span>", link, StringComparison.Ordinal);

        // The same project and search as the view it opens.
        var scoped = await client.GetStringAsync(new Uri("/?tab=agents&scope=warehouse&q=stock&handler=HeldCount", UriKind.Relative), Ct);
        Assert.Contains("href=\"/?tab=agents&amp;by=held&amp;scope=warehouse&amp;q=stock\" data-held-count=\"1\"", scoped, StringComparison.Ordinal);

        // Inside a project's agents page, the link stays in that project.
        var inside = await client.GetStringAsync(new Uri("/?tab=agents&project=warehouse&handler=HeldCount", UriKind.Relative), Ct);
        Assert.Contains("href=\"/?tab=agents&amp;project=warehouse&amp;by=held\" data-held-count=\"1\"", inside, StringComparison.Ordinal);

        // The slot is on By state only.
        const string Slot = "<span class=\"held-link-slot\" data-held-link></span>";
        Assert.Contains(Slot, await client.GetStringAsync(new Uri("/?tab=agents", UriKind.Relative), Ct), StringComparison.Ordinal);
        Assert.DoesNotContain(Slot, await client.GetStringAsync(new Uri("/?tab=agents&by=name", UriKind.Relative), Ct), StringComparison.Ordinal);
        Assert.DoesNotContain(Slot, await client.GetStringAsync(new Uri("/?tab=agents&by=held", UriKind.Relative), Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task By_state_draws_nothing_when_nothing_is_held_up()
    {
        using var console = new TwoProjectConsole();
        console.Shop.Registry.Add(Row("orders@pc", Wire.AgentPresence.Startable, DateTimeOffset.UtcNow));
        ScriptCalm(console);
        using var client = console.CreateClient();

        var link = await client.GetStringAsync(new Uri("/?tab=agents&handler=HeldCount", UriKind.Relative), Ct);

        Assert.Empty(link);
    }

    /// <summary>One line of a card, from its opening tag to the next line or the end.</summary>
    private static string LineOf(string card, string exchange)
    {
        var at = card.IndexOf($"data-held-exchange=\"{exchange}\"", StringComparison.Ordinal);
        Assert.True(at >= 0, $"No line for {exchange}.");
        var next = card.IndexOf("data-held-exchange=", at + 20, StringComparison.Ordinal);

        return card[at..(next < 0 ? card.Length : next)];
    }

    // Feature 049: the banner saying Claude cannot take turns on a machine, as the pages draw it. The home page does not wait
    // for brokers, so its frame draws only what was last read; its own handler is what shows a sign-out there.

    /// <summary>In shop, orders is running, signed out, and owes exchange 5 to the person.</summary>
    private static void SignedOut(TwoProjectConsole console)
    {
        var now = DateTimeOffset.UtcNow;

        console.Shop.Registry.Add(new Wire.RegistryRow
        {
            Name = "orders@pc", Adapter = "claude-code", Tier = Wire.AgentTier.Full, Status = Wire.AgentStatus.Active,
            Presence = Wire.AgentPresence.Running, Connected = true, TurnsReported = true, LastTurnEndedUtc = Utc(now.AddHours(-1)),
            RunnerProblem = new Wire.RunnerProblem
            {
                Kind = Wire.RunnerProblemKind.SignedOut, Message = "OAuth token has expired", SinceUtc = Utc(now.AddMinutes(-10)),
            },
        });
        console.Shop.Messages.Add(new Wire.Message
        {
            Id = 51, ExchangeId = 5, Type = Wire.MessageType.Request, From = "human-user@shop", To = "orders@pc",
            PayloadJson = """{"ask":"Refund order 1042"}""", ConversationId = "returns", CreatedUtc = Utc(now.AddMinutes(-30)),
        });
        console.Shop.Edges.Add(new Wire.WaitingEdge { Waiter = "human-user@shop", WaitedOn = "orders@pc", ExchangeId = 5 });
    }

    [Fact]
    public async Task The_home_page_asks_for_the_banner_itself_and_it_names_the_machine_and_who_cannot_work()
    {
        using var console = new TwoProjectConsole();
        SignedOut(console);
        using var client = console.CreateClient();

        var region = WebUtility.HtmlDecode(
            await client.GetStringAsync(new Uri("/?handler=RunnerBanners", UriKind.Relative), Ct));

        Assert.Contains("id=\"runner-SignedOut@pc\"", region, StringComparison.Ordinal);
        Assert.Contains("Claude is signed out on pc", region, StringComparison.Ordinal);
        Assert.Contains("orders can't take a turn", region, StringComparison.Ordinal);
        // Each word of the command keeps together, so what is copied is the text without the markup.
        Assert.Contains("claude /login", System.Text.RegularExpressions.Regex.Replace(region, "<[^>]+>", string.Empty), StringComparison.Ordinal);

        // And the page itself has the place it goes, and the script that asks for it.
        var page = await client.GetStringAsync(new Uri("/", UriKind.Relative), Ct);

        Assert.Contains("data-runner-banners", page, StringComparison.Ordinal);
        Assert.Contains("'RunnerBanners'", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_page_that_waits_for_brokers_draws_the_banner_and_the_held_card_links_to_it()
    {
        using var console = new TwoProjectConsole();
        SignedOut(console);
        using var client = console.CreateClient();

        var inbox = WebUtility.HtmlDecode(await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct));

        Assert.Contains("Claude is signed out on pc", inbox, StringComparison.Ordinal);

        var held = WebUtility.HtmlDecode(
            await client.GetStringAsync(new Uri("/?tab=agents&by=held&handler=HeldUp", UriKind.Relative), Ct));

        Assert.Contains("href=\"#runner-SignedOut@pc\"", held, StringComparison.Ordinal);
        Assert.Contains("data-runner-open=\"SignedOut@pc\"", held, StringComparison.Ordinal);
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
