using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>What an agent is working on is said inside the Request it is for, and above the message box (feature 076).</summary>
[Integration]
public sealed partial class AnAgentAtWorkOnThePageTests
{
    private const string Orders = "orders@test";
    private const string Billing = "billing@test";
    private const string Person = "human-user@" + TranscriptConsole.Project;
    private const string Page = "/Conversations/Detail?project=" + TranscriptConsole.Project + "&id=shared";

    private static readonly Uri PageUri = new(Page, UriKind.Relative);
    private static readonly Uri OnlyWorkUri = new(Page + "&working=true", UriKind.Relative);
    private static readonly Uri FollowUri = new(Page + "&handler=Follow", UriKind.Relative);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("data-seen=\"([^\"]+)\"")]
    private static partial Regex SeenDigest();

    [GeneratedRegex("""<li id="m(\d+)" data-agent=.*?</li>\s*(?=<li id|<li class|</ol>)""", RegexOptions.Singleline)]
    private static partial Regex Entries();

    [GeneratedRegex("""<div class="work-strip">.*""", RegexOptions.Singleline)]
    private static partial Regex StripOf();

    [GeneratedRegex("""<div class="work-bar" data-work-bar="(all|working)"( hidden="hidden")?>(.*?</a>)\s*</div>""", RegexOptions.Singleline)]
    private static partial Regex Bars();

    [GeneratedRegex("<svg.*?</svg>|<[^>]+>", RegexOptions.Singleline)]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>What a reader reads: no markup, one space where there was any white space.</summary>
    private static string Read(string html) => Spaces().Replace(WebUtility.HtmlDecode(Tags().Replace(html, " ")), " ").Trim();

    /// <summary>The strip in an entry, or empty when it has none.</summary>
    private static string Strip(string page, long entry) =>
        StripOf().Match(Entries().Matches(page).Single(m => m.Groups[1].Value == entry.ToString(CultureInfo.InvariantCulture)).Value).Value;

    private static (string Words, bool Hidden) Bar(string page, string which)
    {
        var bar = Bars().Matches(page).Single(m => m.Groups[1].Value == which);

        return (Read(bar.Groups[3].Value), bar.Groups[2].Success);
    }

    private static string BarMarkup(string page, string which) =>
        Bars().Matches(page).Single(m => m.Groups[1].Value == which).Groups[3].Value;

    /// <summary>The entries the filter keeps.</summary>
    private static IEnumerable<string> WorkedOn(string page) => Entries().Matches(page)
        .Where(m => m.Value[..m.Value.IndexOf('>', StringComparison.Ordinal)].Contains(" worked-on", StringComparison.Ordinal))
        .Select(m => m.Groups[1].Value);

    private static void Ask(TranscriptConsole console, long id, string from, string to, bool read = true)
    {
        console.Broker.Request(id, from, to, $"Ask {id}");
        console.Broker.Messages[^1].DeliveredUtc = read ? "2026-09-16T10:01:00Z" : string.Empty;
    }

    private static Wire.RegistryRow Row(string name, bool turn = true, int helpers = 0, params Wire.BackgroundTaskRow[] tasks)
    {
        var row = new Wire.RegistryRow
        {
            Name = name,
            Adapter = "claude-code",
            Status = Wire.AgentStatus.Active,
            Presence = Wire.AgentPresence.Running,
            TurnsReported = true,
            BackgroundTasks = helpers,
            TurnRunningSinceUtc = turn
                ? DateTimeOffset.UtcNow.AddMinutes(-3).AddSeconds(-5).ToString("O", CultureInfo.InvariantCulture)
                : string.Empty,
            LastTurnEndedUtc = turn ? string.Empty : DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O", CultureInfo.InvariantCulture),
        };

        row.RunningTasks.AddRange(tasks);

        return row;
    }

    private static TranscriptConsole Asked(Wire.RegistryRow row)
    {
        var console = new TranscriptConsole();

        Ask(console, 1, Person, Orders);
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = Person, WaitedOn = Orders, ExchangeId = 1 });
        console.Broker.Registry.Add(row);

        return console;
    }

    [Fact]
    public async Task A_running_turn_is_said_in_the_request_with_for_how_long()
    {
        using var console = Asked(Row(Orders));
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);

        Assert.Equal("OR orders is working on this for 3m", Read(Strip(page, 1)));
        Assert.DoesNotContain("<details", Strip(page, 1), StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"turn working", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Helpers_alone_are_work_and_a_list_that_opens_without_a_script_says_what_each_does()
    {
        using var console = Asked(Row(
            Orders,
            turn: false,
            helpers: 3,
            new Wire.BackgroundTaskRow { Id = "a", Kind = Wire.TaskKind.Agent, Name = "Update <b>product</b> page prices" },
            new Wire.BackgroundTaskRow { Id = "b", Kind = Wire.TaskKind.Command, Name = "Run checkout price tests" }));
        using var client = console.CreateClient();

        var strip = Strip(await client.GetStringAsync(PageUri, Ct), 1);

        Assert.Equal(
            "OR orders is working on this 3 helpers Update <b>product</b> page prices helper Run checkout price tests command Background task",
            Read(strip));
        Assert.Matches("""<details>\s*<summary class="work-row">""", strip);

        // A helper's words are its agent's own (FR-004).
        Assert.DoesNotContain("<b>product", strip, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_long_list_of_helpers_stops_and_leads_to_the_agents_page()
    {
        using var console = Asked(Row(Orders, helpers: 21));
        using var client = console.CreateClient();

        var strip = Strip(await client.GetStringAsync(PageUri, Ct), 1);

        Assert.Equal(20, Regex.Count(strip, ">Background task<"));
        Assert.Contains($"href=\"/Projects/Agent?project={TranscriptConsole.Project}&amp;agent=orders%40test#background-work\">All 21 of them, on orders", strip, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_that_holds_two_is_said_on_the_newest_which_links_to_the_other()
    {
        using var console = Asked(Row(Orders));
        Ask(console, 2, Person, Orders);
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);

        Assert.Empty(Strip(page, 1));
        Assert.EndsWith("It also holds exchange #1 , above. Parley can’t tell which one it is on.", Read(Strip(page, 2)), StringComparison.Ordinal);
        Assert.Contains("<a href=\"#m1\" target=\"_self\">#1</a>", Strip(page, 2), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_agents_of_one_role_are_named_in_full()
    {
        using var console = Asked(Row(Orders));
        Ask(console, 2, Person, "orders@other");
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);

        Assert.Contains("data-name=\"orders@test\"", Strip(page, 1), StringComparison.Ordinal);
        Assert.Contains("orders@test", Bar(page, "all").Words.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_result_takes_the_strip_away_though_the_turn_still_runs()
    {
        using var console = Asked(Row(Orders));
        using var client = console.CreateClient();

        Assert.Contains("work-strip", await client.GetStringAsync(FollowUri, Ct), StringComparison.Ordinal);

        console.Broker.Exchanges[0].State = Wire.ExchangeState.Closed;
        console.Broker.Exchanges[0].Outcome = Wire.ExchangeOutcome.Complete;

        var after = await client.GetStringAsync(FollowUri, Ct);

        Assert.DoesNotContain("work-strip", after, StringComparison.Ordinal);
        Assert.DoesNotContain("data-work-bar=\"all\"", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agent_that_takes_back_its_own_request_is_still_at_work_on_the_persons()
    {
        using var console = Asked(Row(Orders));
        Ask(console, 2, Orders, Person);
        console.Broker.Stored(3, Orders, Person, Wire.MessageType.Clarify, """{"text":"PR 152 is merged."}""");
        console.Broker.Messages[^1].ExchangeId = 2;
        console.Broker.Exchanges.RemoveAt(2);

        var taken = console.Broker.Exchanges[1];
        taken.State = Wire.ExchangeState.Closed;
        taken.Outcome = Wire.ExchangeOutcome.Withdrawn;
        taken.ClosedUtc = console.Broker.Messages[^1].CreatedUtc;
        taken.Requester = Orders;

        using var client = console.CreateClient();

        var page = await client.GetStringAsync(OnlyWorkUri, Ct);
        var withdrawn = Entries().Matches(page).Single(m => m.Groups[1].Value == "2").Value;

        // SPEC.md §5.6 and §11.6: what it withdrew is closed, so neither the strip, the bar nor the filter has it.
        Assert.StartsWith("OR orders is working on this", Read(Strip(page, 1)), StringComparison.Ordinal);
        Assert.StartsWith("1 agent is working : orders ", Bar(page, "all").Words, StringComparison.Ordinal);
        Assert.Equal(["1"], WorkedOn(page));
        Assert.DoesNotContain("work-strip", withdrawn, StringComparison.Ordinal);

        // And it still says why, with the reason's own address at its top.
        Assert.Contains("Withdrawn by orders", Read(withdrawn), StringComparison.Ordinal);
        Assert.Contains("PR 152 is merged.", Read(withdrawn), StringComparison.Ordinal);
        Assert.Contains("<span class=\"also-at\" id=\"m3\"></span>", withdrawn, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agent_that_does_nothing_or_whose_turns_nobody_reports_is_not_claimed_to_be_working()
    {
        using var idle = Asked(Row(Orders, turn: false));
        var unknown = Row(Orders, turn: false);
        unknown.TurnsReported = false;
        using var unreported = Asked(unknown);
        using var one = idle.CreateClient();
        using var two = unreported.CreateClient();

        Assert.DoesNotContain("is working on this", await one.GetStringAsync(PageUri, Ct), StringComparison.Ordinal);
        Assert.DoesNotContain("is working on this", await two.GetStringAsync(PageUri, Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_bar_names_who_is_at_work_and_its_link_shows_only_that_with_the_latest_reply()
    {
        using var console = Asked(Row(Orders));
        Ask(console, 2, Orders, Billing);
        Ask(console, 3, Person, "inventory@test", read: false);
        console.Broker.Registry.Add(Row(Billing, turn: false, helpers: 1));

        foreach (var (id, words) in new[] { (4, "Started."), (5, "Half done.") })
        {
            console.Broker.Stored(id, Orders, Person, Wire.MessageType.Clarify, $$"""{"text":"{{words}}"}""");
            console.Broker.Messages[^1].ExchangeId = 1;
        }

        using var client = console.CreateClient();
        var all = await client.GetStringAsync(PageUri, Ct);

        Assert.Equal(("2 agents are working : orders , billing Show only the requests being worked on or stopped", false), Bar(all, "all"));
        Assert.True(Bar(all, "working").Hidden);
        Assert.Contains($"href=\"{WebUtility.HtmlEncode(Page)}&amp;working=true\"", all, StringComparison.Ordinal);
        Assert.Contains("<div class=\"conversation\">", all, StringComparison.Ordinal);

        var only = await client.GetStringAsync(OnlyWorkUri, Ct);

        Assert.Equal(["1", "2", "5"], WorkedOn(only));
        Assert.Contains("<div class=\"conversation only-worked\">", only, StringComparison.Ordinal);
        Assert.Contains("<li class=\"day worked-on\">", only, StringComparison.Ordinal);
        Assert.True(Bar(only, "all").Hidden);
        Assert.Equal(("Showing only requests being worked on or stopped Show everything", false), Bar(only, "working"));

        // Asking which are still open leaves the choice as it is, with no script too.
        Assert.Matches("""<form method="post" id="still-open"[^>]*working=true""", only);
        Assert.DoesNotMatch("""<form method="post" id="still-open"[^>]*working=true""", all);

        // What a following page asks for keeps the choice, or its first read would undo it.
        Assert.Contains("&amp;working=true&amp;handler=Follow\"", only, StringComparison.Ordinal);
        Assert.Contains("only-worked", await client.GetStringAsync(new Uri(Page + "&working=true&handler=Follow", UriKind.Relative), Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_bar_names_an_agent_that_stopped_and_its_link_keeps_the_request_it_owes_a_word_on()
    {
        using var console = Asked(Row(Orders, turn: false));
        Ask(console, 2, Billing, "inventory@test", read: false);
        using var client = console.CreateClient();
        var all = await client.GetStringAsync(PageUri, Ct);

        Assert.Contains("orders has stopped, and still has work to do here.", Read(Strip(all, 1)), StringComparison.Ordinal);
        Assert.Equal(("1 agent is not working : orders Show only the requests being worked on or stopped", false), Bar(all, "all"));
        Assert.DoesNotContain("busy-dots", BarMarkup(all, "all"), StringComparison.Ordinal);
        Assert.Contains("class=\"nw-icon\"", BarMarkup(all, "all"), StringComparison.Ordinal);

        var only = await client.GetStringAsync(OnlyWorkUri, Ct);

        Assert.Equal(["1"], WorkedOn(only));
        Assert.Equal(("Showing only requests being worked on or stopped Show everything", false), Bar(only, "working"));
        Assert.DoesNotContain("busy-dots", BarMarkup(only, "working"), StringComparison.Ordinal);
        Assert.Matches("""<p class="nothing-shown" id="nothing-shown" hidden="hidden">""", only);
    }

    [Fact]
    public async Task Some_at_work_and_some_stopped_are_two_lines_of_one_bar()
    {
        using var console = Asked(Row(Orders, turn: false));
        Ask(console, 2, Person, Billing);
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = Person, WaitedOn = Billing, ExchangeId = 2 });
        console.Broker.Registry.Add(Row(Billing));
        using var client = console.CreateClient();
        var all = await client.GetStringAsync(PageUri, Ct);

        Assert.Equal(
            "1 agent is working : billing 1 agent is not working : orders Show only the requests being worked on or stopped",
            Bar(all, "all").Words);
        Assert.Equal(2, Regex.Count(BarMarkup(all, "all"), "<p "));

        // What a narrow bar leaves out of sight is never the count, nor whether they work.
        Assert.Contains("<b>1 <span class=\"work-more\">agent is </span>not working</b>", BarMarkup(all, "all"), StringComparison.Ordinal);
        Assert.Equal(["1", "2"], WorkedOn(all));
    }

    [Fact]
    public async Task With_the_filter_on_and_no_strip_anywhere_the_page_says_so_and_offers_everything()
    {
        using var console = Asked(Row(Orders, turn: false));
        console.Broker.Exchanges[0].State = Wire.ExchangeState.Closed;
        using var client = console.CreateClient();

        var only = await client.GetStringAsync(OnlyWorkUri, Ct);

        // Known, because an agent whose turns nobody reports may be at work (SPEC.md §11.6).
        Assert.Equal(("No request here is known to be worked on or stopped Show everything", false), Bar(only, "working"));
        Assert.Matches("""<p class="nothing-shown" id="nothing-shown">Nothing here matches""", only);
        Assert.Matches("""<p class="nothing-shown" id="nothing-shown" hidden="hidden">""", await client.GetStringAsync(PageUri, Ct));
    }

    [Fact]
    public async Task What_a_framed_page_follows_is_drawn_as_the_frame_was()
    {
        using var console = Asked(Row(Orders, turn: false, helpers: 1));

        // Two agents, because a page opened on a conversation with one ticks it, and a follow does not.
        Ask(console, 2, Orders, Billing, read: false);
        using var client = console.CreateClient();

        async Task<string> AskedForAsAsync(string path, string kind)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
            request.Headers.Add("Sec-Fetch-Dest", kind);
            using var response = await client.SendAsync(request, Ct);

            return await response.EnsureSuccessStatusCode().Content.ReadAsStringAsync(Ct);
        }

        var framed = await AskedForAsAsync(Page + "&embed=1", "iframe");
        var follow = WebUtility.HtmlDecode(Regex.Match(framed, "data-follow=\"([^\"]+)\"").Groups[1].Value);

        // A browser says "empty" for what a script fetches.
        var followed = await AskedForAsAsync(follow, "empty");

        Assert.Contains("&amp;working=true&amp;embed=1\"", BarMarkup(framed, "all"), StringComparison.Ordinal);
        Assert.Contains("&amp;working=true&amp;embed=1\"", BarMarkup(followed, "all"), StringComparison.Ordinal);
        Assert.Equal(SeenDigest().Match(framed).Groups[1].Value, SeenDigest().Match(followed).Groups[1].Value);

        // Only a frame, and what it follows, drops the console's own frame: never a link the person opens.
        Assert.DoesNotContain("embed=1", BarMarkup(await AskedForAsAsync(follow, "document"), "all"), StringComparison.Ordinal);
        Assert.DoesNotContain("embed=1", BarMarkup(await AskedForAsAsync(Page + "&embed=1", "empty"), "all"), StringComparison.Ordinal);

        // Two handlers, one of them empty, read as Follow once joined, and the whole page is drawn.
        Assert.DoesNotContain("embed=1", BarMarkup(await AskedForAsAsync(Page + "&embed=1&handler=&handler=Follow", "empty"), "all"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("&working=true", "true")]
    [InlineData("&Working=TRUE", "true")]
    [InlineData("&working=false", "false")]
    [InlineData("&working=1", "false")]
    [InlineData("", "false")]
    public async Task The_script_is_told_how_the_server_read_the_address(string query, string shown)
    {
        using var console = Asked(Row(Orders));
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri(Page + query, UriKind.Relative), Ct);

        Assert.Contains($"data-working=\"{shown}\"", page, StringComparison.Ordinal);
        Assert.Equal(shown == "true", page.Contains("<div class=\"conversation only-worked\">", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_bar_is_the_message_boxs_first_row_and_holds_every_name_in_its_words_and_its_title()
    {
        using var console = new TranscriptConsole();

        for (var i = 1; i <= 7; i++)
        {
            Ask(console, i, Person, $"agent{i}@test");
            console.Broker.Registry.Add(Row($"agent{i}@test"));
        }

        using var client = console.CreateClient();
        var page = await client.GetStringAsync(PageUri, Ct);

        // Written whole and cut only by the style, so a screen reader has every name.
        Assert.StartsWith("7 agents are working : agent1 , agent2 , agent3 , agent4 , agent5 , agent6 , agent7 Show", Bar(page, "all").Words, StringComparison.Ordinal);
        Assert.Contains("<p title=\"7 agents are working: agent1, agent2, agent3, agent4, agent5, agent6, agent7\">", BarMarkup(page, "all"), StringComparison.Ordinal);
        Assert.InRange(
            page.IndexOf("id=\"followed-work\"", StringComparison.Ordinal),
            page.IndexOf("id=\"composer\"", StringComparison.Ordinal),
            page.IndexOf("class=\"composer-bar\"", StringComparison.Ordinal));
    }

    [Fact]
    public void The_bars_words_take_two_lines_at_most()
    {
        // Measured in a headless browser with 1, 4 and 20 agents at 1280, 800 and 390 pixels, and at 200% text (2026-12-25); held here by
        // the rules themselves, since this suite lays nothing out.
        var css = File.ReadAllText(ScriptSource.RepositoryPath("src/Parley.Web/Brand/components.css"));

        Assert.Matches(@"\.work-lines p > span:last-child \{[^}]*overflow: hidden;[^}]*-webkit-line-clamp: 2;", css);
        Assert.Matches(@"\.work-lines p:not\(:only-child\) > span:last-child \{[^}]*white-space: nowrap;[^}]*text-overflow: ellipsis;", css);
    }

    [Fact]
    public void In_a_low_window_the_bar_takes_no_room_and_the_way_back_stays()
    {
        // Measured in a headless browser at 844x390, 740x360, 667x375 and 320x568 (2026-12-26): with the bar the message box reached
        // the top bar, and no message was left in view. Under 600px only, so a phone held upright keeps its bar.
        var css = File.ReadAllText(ScriptSource.RepositoryPath("src/Parley.Web/Brand/components.css")).ReplaceLineEndings("\n");
        var low = css[css.IndexOf("@media (max-height: 37.49rem) {\n    .work-bar", StringComparison.Ordinal)..];
        low = low[..low.IndexOf("\n}\n", StringComparison.Ordinal)];

        Assert.Contains(".work-bar[data-work-bar=\"all\"] { display: none; }", low, StringComparison.Ordinal);
        Assert.Contains(".composer:has([data-work-bar=\"working\"]:not([hidden])) textarea { min-height: 0; max-height: 3.25rem; }", low, StringComparison.Ordinal);
        Assert.DoesNotMatch("""\[data-work-bar="working"\][^{]*\{[^}]*display: none""", low);
    }

    [Fact]
    public async Task A_change_in_who_is_at_work_moves_the_digest_and_nothing_else_does()
    {
        using var console = Asked(Row(Orders));
        using var client = console.CreateClient();

        async Task<string> SeenAsync() => SeenDigest().Match(await client.GetStringAsync(FollowUri, Ct)).Groups[1].Value;

        // Compared twice, because a minute can turn between two reads and move the digest honestly.
        var first = await SeenAsync();
        var second = await SeenAsync();
        var third = await SeenAsync();

        Assert.True(first == second || second == third, "the digest moved between reads moments apart");

        console.Broker.Registry[0].BackgroundTasks = 1;

        Assert.NotEqual(third, await SeenAsync());
    }

    [Fact]
    public async Task A_message_is_formatted_on_the_page_and_cannot_carry_markup()
    {
        using var console = new TranscriptConsole();

        console.Broker.Request(
            1,
            Orders,
            Person,
            "**Bold** <script>alert(1)</script> [x](javascript:alert(2)) ![p](https://example.com/p.png)");

        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);

        Assert.Contains("<strong>Bold</strong>", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>alert(1)", page, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;alert(1)", page, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript:alert(2)\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<img src=\"https://example.com/p.png", page, StringComparison.Ordinal);
    }
}
