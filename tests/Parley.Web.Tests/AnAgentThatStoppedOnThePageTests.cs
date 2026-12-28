using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>A conversation says when an agent read the person's message and stopped, and starts it in one press (feature 059).</summary>
/// <remarks>The person, exchange #225: the page said their message was read, and nothing said that nobody was working on it.</remarks>
[Integration]
public sealed partial class AnAgentThatStoppedOnThePageTests
{
    private const string Orders = "orders@server-b";
    private const string Person = "human-user@" + RoadmapConsole.Project;
    private const string Page = "/Conversations/Detail?project=" + RoadmapConsole.Project + "&id=refunds";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("""name="__RequestVerificationToken"[^>]*value="([^"]+)""")]
    private static partial Regex Token();

    [GeneratedRegex("""<div class="work-agent work-rest" id="work-orders@server-b-1".*?</li>""", RegexOptions.Singleline)]
    private static partial Regex Notice();

    private static string Utc(DateTimeOffset at) => at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static RoadmapConsole Stopped(Wire.AgentPresence presence = Wire.AgentPresence.Running, int refused = 0)
    {
        var console = new RoadmapConsole();
        var now = DateTimeOffset.UtcNow;

        console.Broker.ExportMessages.Add(new Wire.Message
        {
            Id = 1, ExchangeId = 1, Type = Wire.MessageType.Request, From = Person, To = Orders, ConversationId = "refunds",
            PayloadJson = """{"ask":"Pay refunds as store credit."}""",
            CreatedUtc = Utc(now.AddMinutes(-20)), DeliveredUtc = Utc(now.AddMinutes(-19)),
        });
        console.Broker.ExportExchanges.Add(new Wire.ExchangeSnapshot
        {
            ExchangeId = 1, State = Wire.ExchangeState.Open, OpenedUtc = Utc(now.AddMinutes(-20)),
        });
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = Person, WaitedOn = Orders, ExchangeId = 1 });
        console.Broker.Registry.Add(new Wire.RegistryRow
        {
            Name = Orders, Adapter = "claude-code", Tier = Wire.AgentTier.Full, Status = Wire.AgentStatus.Active, Presence = presence,
            TurnsReported = true, LastTurnEndedUtc = Utc(now.AddMinutes(-10)), LastTurnPermissionDenials = refused,
        });

        return console;
    }

    private static async Task<string> NoticeAsync(HttpClient client) =>
        WebUtility.HtmlDecode(Notice().Match(await client.GetStringAsync(new Uri(Page + "&handler=Follow", UriKind.Relative), Ct)).Value);

    private static async Task<HttpResponseMessage> StartAsync(HttpClient client, bool followed = true, string button = "agent")
    {
        var page = await client.GetStringAsync(new Uri(Page, UriKind.Relative), Ct);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token().Match(page).Groups[1].Value,
            [button] = Orders,
            ["followed"] = followed ? "true" : "false",
        });

        return await client.PostAsync(new Uri(Page + "&handler=Start", UriKind.Relative), form, Ct);
    }

    [Fact]
    public async Task It_is_said_in_its_request_with_a_button_that_works_with_no_script()
    {
        using var console = Stopped();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri(Page, UriKind.Relative), Ct);
        var notice = Notice().Match(page);

        Assert.InRange(notice.Index, page.IndexOf("<li id=\"m1\"", StringComparison.Ordinal), page.IndexOf("</ol>", StringComparison.Ordinal));
        Assert.Contains(">orders has stopped, and still has work to do here.</p>", notice.Value, StringComparison.Ordinal);
        Assert.Contains("and still owes you an answer.</p>", notice.Value, StringComparison.Ordinal);
        Assert.Matches("""<button type="submit" form="start-agent" name="agent" value="orders@server-b" data-start\s+class="tonal" """, notice.Value);
        Assert.Matches("""<form method="post" id="start-agent"[^>]*handler=Start""", page);

        // Outside what a follow replaces, or its token would change the region's digest at every read.
        Assert.DoesNotContain("__RequestVerificationToken", await client.GetStringAsync(new Uri(Page + "&handler=Follow", UriKind.Relative), Ct), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_press_asks_for_one_start_and_says_it_is_starting(bool followed)
    {
        using var console = Stopped();
        using var client = console.CreateClient();

        using (var first = await StartAsync(client, followed))
        {
            Assert.Equal(followed ? HttpStatusCode.NoContent : HttpStatusCode.OK, first.StatusCode);
        }

        using var second = await StartAsync(client, followed);

        Assert.Equal(Orders, Assert.Single(console.Broker.Started).Agent);

        var notice = await NoticeAsync(client);

        Assert.Contains(">orders is not working yet.", notice, StringComparison.Ordinal);
        Assert.Contains("It shows as working here once it begins.", notice, StringComparison.Ordinal);
        Assert.Contains("data-start aria-disabled=\"true\"", notice, StringComparison.Ordinal);
        Assert.DoesNotContain("type=\"submit\"", notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_that_waits_for_memory_says_so_and_is_let_through_in_one_press()
    {
        using var console = Stopped(Wire.AgentPresence.Startable);
        console.Broker.Registry[0].MemoryWait = new Wire.MemoryWait
        {
            SinceUtc = Utc(DateTimeOffset.UtcNow.AddMinutes(-3)), FreeBytes = 2L << 30, NeedsBytes = 8L << 30,
        };
        using var client = console.CreateClient();
        var notice = await NoticeAsync(client);

        Assert.Matches(">orders is waiting for memory since [^<]+</p>", notice);
        Assert.Contains("2.0 GB is left for new work and it needs 8.0 GB.", notice, StringComparison.Ordinal);
        Assert.Contains(">Start anyway</button>", notice, StringComparison.Ordinal);
        Assert.DoesNotContain("not working", notice, StringComparison.Ordinal);

        // The agent's own page, the Inbox and the list say the same, and the page that asks says what it comes to.
        var page = WebUtility.HtmlDecode(await client.GetStringAsync(
            new Uri($"/Projects/Agent?project={RoadmapConsole.Project}&agent={Orders}", UriKind.Relative), Ct));
        Assert.Contains("waiting for memory since", page, StringComparison.Ordinal);
        Assert.Contains("action=start-anyway", page, StringComparison.Ordinal);
        Assert.DoesNotContain("data-act=\"start\"", page, StringComparison.Ordinal);
        Assert.Contains("short of memory", WebUtility.HtmlDecode(await client.GetStringAsync(
            new Uri($"/Projects/Act?project={RoadmapConsole.Project}&action=start-anyway&subject={Orders}", UriKind.Relative), Ct)), StringComparison.Ordinal);

        // Nothing of it runs, so a stop is said as what it is.
        Assert.Contains("This takes that start back.", WebUtility.HtmlDecode(await client.GetStringAsync(
            new Uri($"/Projects/ActMany?act=stop&agent={Orders}&within={RoadmapConsole.Project}", UriKind.Relative), Ct)), StringComparison.Ordinal);

        // Start it, on a page drawn before it waited, does not overrule the wait.
        Assert.Contains("name=\"anyway\"", notice, StringComparison.Ordinal);
        using (await StartAsync(client))
        {
            Assert.Empty(console.Broker.Started);
        }

        using var reply = await StartAsync(client, button: "anyway");

        Assert.True(Assert.Single(console.Broker.Started).Anyway);

        // Gone on: it is starting, and never said to have failed.
        console.Broker.Registry[0].MemoryWait = null;
        Assert.Contains(">orders is not working yet.", await NoticeAsync(client), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_start_the_broker_does_not_take_says_so_and_can_be_asked_again()
    {
        using var console = Stopped();
        console.Broker.StartAccepted = false;
        using var client = console.CreateClient();

        using var reply = await StartAsync(client);
        var notice = await NoticeAsync(client);

        Assert.Contains(">orders has stopped, and still has work to do here.", notice, StringComparison.Ordinal);
        Assert.Contains("did not work.", notice, StringComparison.Ordinal);
        Assert.Contains(">Start it</button>", notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_start_that_ran_and_left_the_work_says_so_and_is_offered_again_at_once()
    {
        using var console = Stopped();
        using var client = console.CreateClient();

        using var first = await StartAsync(client);

        // Its turn began and ended, and it answered nothing: the end the node reports is after the press.
        console.Broker.Registry[0].LastTurnEndedUtc = Utc(DateTimeOffset.UtcNow.AddSeconds(1));
        await Task.Delay(1100, Ct);

        var notice = string.Empty;

        // Not said for the few seconds an agent is given between two turns.
        for (var tries = 0; tries < 30 && !notice.Contains("without finishing this.", StringComparison.Ordinal); tries++)
        {
            await Task.Delay(500, Ct);
            notice = Notice().Match(await client.GetStringAsync(new Uri(Page, UriKind.Relative), Ct)).Value;
        }

        Assert.Matches(">orders started at [^<]+, but stopped at [^<]+ without finishing this.</p>", notice);
        Assert.Contains(">Start it again</button>", notice, StringComparison.Ordinal);

        using var second = await StartAsync(client);

        Assert.Equal(2, console.Broker.Started.Count);
    }

    [Fact]
    public async Task A_start_whose_answer_never_came_is_not_offered_again_at_once()
    {
        using var console = Stopped();
        console.Broker.StartAnswerLost = true;
        using var client = console.CreateClient();

        using var first = await StartAsync(client);
        using var second = await StartAsync(client);

        _ = Assert.Single(console.Broker.Started);
        Assert.Contains(">orders is not working yet.", await NoticeAsync(client), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_page_drawn_before_the_person_stopped_the_agent_starts_nothing()
    {
        using var console = Stopped();
        using var client = console.CreateClient();

        Assert.Contains(">Start it</button>", await NoticeAsync(client), StringComparison.Ordinal);

        console.Broker.Registry[0].HeldUtc = Utc(DateTimeOffset.UtcNow);
        console.Broker.Registry[0].HeldFor = Wire.HoldReason.Person;

        using var reply = await StartAsync(client);
        var page = await client.GetStringAsync(new Uri(Page, UriKind.Relative), Ct);

        Assert.Empty(console.Broker.Started);
        Assert.Contains(" is stopped, so this waits</span>", page, StringComparison.Ordinal);
        Assert.DoesNotContain("form=\"start-agent\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_machine_that_is_gone_has_no_button_and_a_refused_permission_a_quieter_one()
    {
        using var gone = Stopped(Wire.AgentPresence.Stranded);
        using var refused = Stopped(refused: 2);
        using var one = gone.CreateClient();
        using var two = refused.CreateClient();

        Assert.DoesNotContain("<button", await NoticeAsync(one), StringComparison.Ordinal);

        var notice = await NoticeAsync(two);

        Assert.Contains("2 permissions were refused.", notice, StringComparison.Ordinal);
        Assert.Contains("class=\"quiet\"", notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_newest_message_the_page_follows_is_one_the_filter_shows()
    {
        using var console = Stopped();
        using var client = console.CreateClient();

        Assert.Contains("= region.querySelectorAll(\"li.turn:not(.filtered-out)\")", await client.GetStringAsync(new Uri(Page, UriKind.Relative), Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_agent_working_takes_the_notices_place()
    {
        using var console = Stopped();
        using var client = console.CreateClient();

        console.Broker.Registry[0].TurnRunningSinceUtc = Utc(DateTimeOffset.UtcNow);

        var follow = await client.GetStringAsync(new Uri(Page + "&handler=Follow", UriKind.Relative), Ct);

        Assert.DoesNotMatch(Notice(), follow);
        Assert.Contains("id=\"work-orders@server-b-1\" data-work", follow, StringComparison.Ordinal);
        Assert.Contains("is working on this", follow, StringComparison.Ordinal);
    }
}
