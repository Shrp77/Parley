using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>The console says who is stopping and who is stopped, where it matters (feature 079, US3).</summary>
[Integration]
public sealed partial class StopNoticesTests
{
    private const string Orders = "orders@test";
    private const string Billing = "billing@test";
    private const string Person = "human-user@" + RoadmapConsole.Project;
    private const string Talk = "/Conversations/Detail?project=" + RoadmapConsole.Project + "&id=refunds";
    private const string List = "/?tab=agents&handler=AgentTable";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string At(int minutes) => DateTimeOffset.UtcNow.AddMinutes(minutes).ToString("O", CultureInfo.InvariantCulture);

    private static Wire.RegistryRow Row(string name, bool works = false, bool stopped = true, int waits = 0) => new()
    {
        Name = name,
        Adapter = "claude-code",
        Tier = Wire.AgentTier.Full,
        Status = Wire.AgentStatus.Active,
        Presence = stopped && !works ? Wire.AgentPresence.Startable : Wire.AgentPresence.Running,
        TurnsReported = true,
        TurnRunningSinceUtc = works ? At(-12) : string.Empty,
        LastTurnEndedUtc = works ? string.Empty : At(-10),
        HeldUtc = stopped ? At(-1) : string.Empty,
        HeldFor = stopped ? Wire.HoldReason.Person : Wire.HoldReason.Unspecified,
        MessagesWaiting = waits,
    };

    private static RoadmapConsole With(params Wire.RegistryRow[] rows)
    {
        var console = new RoadmapConsole();
        console.Broker.Registry.AddRange(rows);

        return console;
    }

    /// <summary>A conversation in which the person wrote to orders, which has not collected it.</summary>
    private static RoadmapConsole Written(params Wire.RegistryRow[] rows)
    {
        var console = With(rows);

        console.Broker.ExportMessages.Add(new Wire.Message
        {
            Id = 1, ExchangeId = 1, Type = Wire.MessageType.Request, From = Person, To = Orders, ConversationId = "refunds",
            PayloadJson = """{"ask":"Pay refunds as store credit."}""", CreatedUtc = At(-20),
        });
        console.Broker.ExportExchanges.Add(new Wire.ExchangeSnapshot { ExchangeId = 1, State = Wire.ExchangeState.Open, OpenedUtc = At(-20) });
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = Person, WaitedOn = Orders, ExchangeId = 1 });

        return console;
    }

    private static HttpClient Browser(RoadmapConsole console) =>
        console.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static async Task<string> GetAsync(HttpClient client, string path) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(new Uri(path, UriKind.Relative), Ct));

    [Fact]
    public async Task Letting_them_carry_on_from_a_projects_page_says_which_project()
    {
        // Without it another repository's agent of the same name lost its stop too (review, round 2 lens 2 on 4ab24880).
        using var console = With(Row(Orders, works: true));
        using var client = Browser(console);

        var page = await GetAsync(client, "/?tab=agents&project=" + RoadmapConsole.Project);
        var form = page[page.IndexOf("id=\"act-carry\"", StringComparison.Ordinal)..];

        Assert.Contains($"name=\"within\" value=\"{RoadmapConsole.Project}\"", form[..form.IndexOf("</form>", StringComparison.Ordinal)], StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_agents_list_says_who_is_stopped_and_ticks_them()
    {
        using var console = With(Row(Orders, waits: 2), Row(Billing, waits: 1), Row("returns@test", stopped: false));
        using var client = Browser(console);

        var said = await GetAsync(client, List);

        // Stopped as asked is no trouble, so its mark is not drawn in the alarm's color.
        Assert.DoesNotContain("state-stopped", said, StringComparison.Ordinal);

        Assert.Contains("data-stop-notice=\"stopped\"", said, StringComparison.Ordinal);
        Assert.Contains("2 agents are stopped", said, StringComparison.Ordinal);
        Assert.Contains("billing and orders. 3 messages wait for them.", said, StringComparison.Ordinal);
        Assert.Contains("href=\"/?tab=agents&tick=stopped\" data-tick-stopped=\"2\"", said, StringComparison.Ordinal);

        // What Tick them ticks, which the script reads from the rows.
        Assert.Equal(["billing@test", "orders@test"], AtRest().Matches(said).Select(found => found.Groups[1].Value).Order(StringComparer.Ordinal));

        // With no script the page draws it itself, once.
        var drawn = await GetAsync(client, "/?tab=agents&drawn=true");

        Assert.Single(Regex.Matches(drawn, "data-stop-notice=\"stopped\""));
        Assert.DoesNotContain("<template data-stops>", drawn, StringComparison.Ordinal);
    }

    [Fact]
    public async Task While_one_still_works_the_list_says_only_that_and_offers_both_ways()
    {
        using var console = With(Row(Orders, works: true), Row(Billing, waits: 1));
        using var client = Browser(console);

        var said = await GetAsync(client, List);

        Assert.Contains("Stopping 1 agent", said, StringComparison.Ordinal);
        Assert.Contains("orders has worked for 12 minutes. It stops when its turn ends.", said, StringComparison.Ordinal);
        Assert.DoesNotContain("data-stop-notice=\"stopped\"", said, StringComparison.Ordinal);

        // Stop now asks, about cutting off, and comes back to the list and not to its fragment.
        var ask = Now().Match(said).Groups[1].Value;

        Assert.Equal("/Projects/ActMany?act=stop&agent=orders@test&cut=true&back=%2F%3Ftab%3Dagents", ask);

        // Let it carry on is for those named, in the form that stands outside what is refreshed.
        Assert.Contains("<input type=\"hidden\" name=\"agent\" value=\"orders@test\" form=\"act-carry\"", said, StringComparison.Ordinal);
        Assert.Matches("<button type=\"submit\" form=\"act-carry\" data-act=\"carry-on\"[^>]*>Let it carry on</button>", said);
        Assert.Matches("<form id=\"act-carry\" method=\"post\"[^>]*action=\"/Projects/ActMany\\?handler=CarryOn\"", await GetAsync(client, "/?tab=agents"));
        Assert.DoesNotContain("__RequestVerificationToken", said, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task Another_page_says_it_only_while_messages_wait(int waits, bool says)
    {
        using var console = With(Row(Orders, waits: waits), Row(Billing, works: true));
        using var client = Browser(console);

        foreach (var path in new[] { "/Inbox", "/?handler=RunnerBanners", "/?tab=agents&by=held&handler=RunnerBanners" })
        {
            var page = await GetAsync(client, path);

            Assert.Equal(says, page.Contains("1 agent is stopped", StringComparison.Ordinal));
            Assert.Equal(says, page.Contains("href=\"/?tab=agents&tick=stopped\"", StringComparison.Ordinal));
            Assert.DoesNotContain("Stopping", page, StringComparison.Ordinal);
        }

        // The list says it itself, so the frame does not say it there as well.
        Assert.DoesNotContain("data-stop-notice", await GetAsync(client, "/?tab=agents&handler=RunnerBanners"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_conversation_speaks_only_of_its_own_agents_and_starts_them_beside_the_message_box()
    {
        using var console = Written(Row(Orders, waits: 1), Row(Billing, waits: 1));
        using var client = Browser(console);

        var page = await GetAsync(client, Talk);

        Assert.DoesNotContain("data-stop-notice", page, StringComparison.Ordinal);
        Assert.Contains("<b>orders is stopped.</b> Messages wait until you start it.", page, StringComparison.Ordinal);
        Assert.Contains("name=\"agent\" value=\"orders@test\" form=\"act-start\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("value=\"billing@test\" form=\"act-start\"", page, StringComparison.Ordinal);
        Assert.Matches("<strong>.*orders.*</strong> is stopped, so this waits</span>", page);

        // Said by its own bar, so not counted again in the one that says who is not working.
        Assert.DoesNotContain("data-work-bar=\"all\"", page, StringComparison.Ordinal);

        // Outside what a follow replaces, or its token would change the region's digest at every read.
        Assert.DoesNotContain("__RequestVerificationToken", await GetAsync(client, Talk + "&handler=Follow"), StringComparison.Ordinal);

        var form = StartForm().Match(page);
        using var fields = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["agent"] = Orders,
            ["back"] = Talk,
            ["__RequestVerificationToken"] = Token().Match(form.Value).Groups[1].Value,
        });
        using var done = await client.PostAsync(new Uri(form.Groups[1].Value, UriKind.Relative), fields, Ct);

        Assert.Equal(Talk, done.Headers.Location?.ToString());
        Assert.Equal(Orders, Assert.Single(console.Broker.Started).Agent);

        var after = await GetAsync(client, Talk);

        Assert.Single(Regex.Matches(after, "data-act-done"));
        Assert.InRange(
            after.IndexOf("data-act-done", StringComparison.Ordinal),
            after.IndexOf("id=\"composer\"", StringComparison.Ordinal),
            after.IndexOf("id=\"followed-work\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_conversation_whose_agent_still_works_says_nothing_is_stopped()
    {
        using var console = Written(Row(Orders, works: true));
        using var client = Browser(console);

        Assert.DoesNotContain("data-stop-bar", await GetAsync(client, Talk), StringComparison.Ordinal);
    }

    [GeneratedRegex("value=\"([^\"]+)\" form=\"agent-pick\"[^>]* data-at-rest=\"true\"")]
    private static partial Regex AtRest();

    [GeneratedRegex("href=\"([^\"]+)\" data-act-ask data-keep=\"now\"")]
    private static partial Regex Now();

    [GeneratedRegex("<form method=\"post\" id=\"act-start\"[^>]*action=\"([^\"]+)\".*?</form>", RegexOptions.Singleline)]
    private static partial Regex StartForm();

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex Token();
}
