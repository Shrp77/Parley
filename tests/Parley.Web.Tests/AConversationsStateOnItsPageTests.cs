using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Parley.Client.Views;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>A conversation's page says its state in the top bar, on each Request, and at its end (feature 080).</summary>
[Integration]
public sealed partial class AConversationsStateOnItsPageTests
{
    private const string Orders = "orders@test";
    private const string Person = "human-user@" + TranscriptConsole.Project;
    private const string Page = "/Conversations/Detail?project=" + TranscriptConsole.Project + "&id=shared";
    private const string Detail = "src/Parley.Web/Pages/Conversations/Detail.cshtml";

    private static readonly DateTimeOffset Began = DateTimeOffset.UtcNow.AddMinutes(-20);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("<svg.*?</svg>|<[^>]+>", RegexOptions.Singleline)]
    private static partial Regex Markup();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex("""id="(work-[^"]+)" data-work="([^"]+)""")]
    private static partial Regex Rows();

    [GeneratedRegex("data-seen=\"([^\"]+)\"")]
    private static partial Regex Seen();

    private static string Read(string html) => Spaces().Replace(WebUtility.HtmlDecode(Markup().Replace(html, " ")), " ").Trim();

    private static string Stamp(DateTimeOffset at) => at.ToString("O", CultureInfo.InvariantCulture);

    private static Wire.LinkedWork Work(string link, bool stopped = false) =>
        new() { Link = link, BeganUtc = Stamp(Began), StoppedUtc = stopped ? Stamp(Began.AddMinutes(5)) : string.Empty };

    private static Wire.RegistryRow Row(bool turn = false, params Wire.LinkedWork[] work)
    {
        var row = new Wire.RegistryRow
        {
            Name = Orders,
            Adapter = "claude-code",
            Status = Wire.AgentStatus.Active,
            Presence = Wire.AgentPresence.Running,
            TurnsReported = true,
            TurnRunningSinceUtc = turn ? Stamp(Began) : string.Empty,
            LastTurnEndedUtc = Stamp(Began.AddMinutes(-1)),
        };

        row.LinkedWork.AddRange(work);

        return row;
    }

    /// <summary>A console with this many Requests to orders, all read, open or closed.</summary>
    private static TranscriptConsole Asked(Wire.RegistryRow row, bool closed = false, int requests = 1)
    {
        var console = new TranscriptConsole();

        for (var id = 1; id <= requests; id++)
        {
            console.Broker.Request(id, Person, Orders, $"Ask {id}");
            console.Broker.Messages[^1].DeliveredUtc = "2026-09-16T10:01:00Z";
            console.Broker.Exchanges[^1].State = closed ? Wire.ExchangeState.Closed : Wire.ExchangeState.Open;
        }

        console.Broker.Registry.Add(row);

        return console;
    }

    private static async Task<string> GetAsync(TranscriptConsole console, string more = "")
    {
        using var client = console.CreateClient();

        return await client.GetStringAsync(new Uri(Page + more, UriKind.Relative), Ct);
    }

    private static string Header(string page) =>
        page[page.IndexOf("<header", StringComparison.Ordinal)..page.IndexOf("</header>", StringComparison.Ordinal)];

    [Fact]
    public async Task The_top_bar_has_the_lists_tags_and_a_phones_name_shows_only_what_is_worked_on()
    {
        using var console = Asked(Row(turn: true));
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = Orders, WaitedOn = Person, ExchangeId = 1 });

        var header = Header(await GetAsync(console));

        Assert.Matches("""title="Working: orders">\s*<span class="busy-dots" aria-hidden="true">""", header);
        Assert.Contains("title=\"Waiting on you\"", header, StringComparison.Ordinal);
        Assert.Matches("""<a class="where-show" data-work-bar="all" data-work-show="true" href="[^"]*working=true[^"]*"><span class="visually-hidden">Show only the requests being worked on or stopped</span></a>""", header);

        // Gone while only those are shown, as the bar it stands for is.
        Assert.Matches("<a class=\"where-show\"[^>]* hidden=\"hidden\">", Header(await GetAsync(console, "&working=true")));

        using var open = Asked(Row(), closed: false);
        open.Broker.Registry.Clear();

        Assert.Contains("title=\"Open\"", Header(await GetAsync(open)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_phones_name_is_the_target_and_leaves_Waiting_on_you_to_its_button()
    {
        var css = ScriptSource.Styles();
        var phone = css[css.IndexOf("header.in-conversation { container: topbar", StringComparison.Ordinal)..];

        Assert.Contains(".where-show { display: none; }", css, StringComparison.Ordinal);
        Assert.Contains(".where-state .state-tag.you { display: none; }", phone, StringComparison.Ordinal);
        Assert.Contains("header.in-conversation .where { position: relative; align-self: stretch; }", phone, StringComparison.Ordinal);
        Assert.Contains(".where-show:not([hidden]) { position: absolute; inset: 0; display: block;", phone, StringComparison.Ordinal);

        // On a page for no conversation there is no place for a state at all.
        using var console = new TranscriptConsole();
        using var client = console.CreateClient();

        Assert.DoesNotContain(
            "conversation-state",
            await client.GetStringAsync(new Uri($"/Projects/Agents?project={TranscriptConsole.Project}", UriKind.Relative), Ct),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_state_follows_with_the_conversation()
    {
        using var console = Asked(Row(turn: true));

        var before = await GetAsync(console, "&handler=Follow");

        Assert.Contains("id=\"conversation-state\"", before, StringComparison.Ordinal);
        Assert.Contains("title=\"Working: orders\"", before, StringComparison.Ordinal);

        // The digest is over the state too, so a change in it alone is drawn.
        Assert.Contains(
            "(await Html.PartialAsync(\"_ConversationState\", Model)).WriteTo(written, HtmlEncoder.Default);",
            ScriptSource.Page("src/Parley.Web/Pages/Conversations/_Followed.cshtml"),
            StringComparison.Ordinal);

        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = Orders, WaitedOn = Person, ExchangeId = 1 });

        var after = await GetAsync(console, "&handler=Follow");

        Assert.Contains("title=\"Waiting on you\"", after, StringComparison.Ordinal);
        Assert.NotEqual(Seen().Match(before).Groups[1].Value, Seen().Match(after).Groups[1].Value);

        var script = ScriptSource.Code(ScriptSource.Page(Detail), "function apply(fresh, freshSide, freshWork, freshState)");

        ScriptSource.Once(script, "if (state && freshState) { state.replaceChildren.apply(state, moved(freshState)); }", "the top bar keeps the state it was drawn with");
        ScriptSource.Once(script, "parsed.getElementById(\"conversation-state\")", "the state read is not handed on");
        ScriptSource.Once(ScriptSource.Body(script, "focusHeld"), "if (state && state.contains(at)) {", "the keyboard loses its place on the name");
    }

    [Fact]
    public async Task An_agent_at_work_on_two_requests_has_a_row_of_its_own_on_each()
    {
        using var console = Asked(Row(work: [Work("exchange #1"), Work("exchange #2")]), requests: 2);

        var rows = Rows().Matches(await GetAsync(console)).Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToList();

        Assert.Equal([("work-orders@test-1", Orders), ("work-orders@test-2", Orders)], rows.Order());

        // The script finds an agent by its name, and the row that says it stopped first: Start it is there.
        var script = ScriptSource.Code(ScriptSource.Page(Detail), "function rowOf(agent)");
        var find = ScriptSource.Body(script, "rowOf");

        ScriptSource.Once(find, "return row.getAttribute(\"data-work\") === agent;", "a row is found by something other than its agent");
        ScriptSource.Once(find, "return row.querySelector(\".nw-head\"); })[0] || rows[0] || null;", "the row with Start it is not found first");
    }

    [Fact]
    public async Task Work_on_a_closed_request_is_still_said_on_it()
    {
        using var console = Asked(Row(work: Work("exchange #1")), closed: true);

        var page = await GetAsync(console);

        Assert.Contains("orders is still working on this", Read(page), StringComparison.Ordinal);
        Assert.Contains("title=\"Working: orders\"", Header(page), StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"end-line\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Work_for_the_conversation_alone_is_said_in_the_bar_with_nothing_to_show()
    {
        var row = Row(work: Work("conversation:shared"));
        row.BackgroundTasks = 1;
        row.RunningTasks.Add(new Wire.BackgroundTaskRow { Id = "a", Kind = Wire.TaskKind.Agent, Name = "Making <b>small</b> copies", Link = "conversation:shared" });

        using var console = Asked(row, closed: true);

        var page = await GetAsync(console);
        var bar = page[page.IndexOf("<div class=\"work-bar\" data-work-bar=\"all\"", StringComparison.Ordinal)..page.IndexOf("<div class=\"work-bar\" data-work-bar=\"working\"", StringComparison.Ordinal)];

        // What it does is its own words, drawn as text.
        Assert.Contains("orders (Making <b>small</b> copies)", Read(bar), StringComparison.Ordinal);
        Assert.DoesNotContain("<b>small", bar, StringComparison.Ordinal);

        // No request is worked on, so nothing offers to show only those.
        Assert.DoesNotContain("data-work-show=\"true\"", page, StringComparison.Ordinal);
        Assert.Contains("title=\"Working: orders\"", Header(page), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_that_stopped_and_sent_nothing_is_a_quiet_line_on_its_request()
    {
        using var console = Asked(Row(work: Work("exchange #1", stopped: true)), closed: true);

        var page = await GetAsync(console);
        var line = Read(Regex.Match(page, "<p class=\"stopped-line\">.*?</p>", RegexOptions.Singleline, TimeSpan.FromSeconds(2)).Value);

        Assert.StartsWith("orders stopped working ", line, StringComparison.Ordinal);
        Assert.EndsWith("Nothing is open here now.", line, StringComparison.Ordinal);

        // Inside the Request, and the end is after every message.
        Assert.InRange(page.IndexOf("class=\"stopped-line\"", StringComparison.Ordinal), page.IndexOf("<li id=\"m1\"", StringComparison.Ordinal), page.IndexOf("class=\"end-line\"", StringComparison.Ordinal));
        Assert.Contains($"<li class=\"end-line\">{StoppedWork.Finished}</li>", page, StringComparison.Ordinal);

        // Neither is a live region, and neither is a tag.
        Assert.DoesNotMatch("""class="(stopped|end)-line"[^>]*(role|aria-live)""", page);
        Assert.DoesNotContain("state-tag", Header(page), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Agents_that_could_not_be_read_are_said_to_be_unread_and_nothing_is_said_to_be_finished()
    {
        using var console = Asked(Row(turn: true), closed: true);
        console.Broker.FailsOn = "/DescribeRegistry";

        var page = await GetAsync(console);
        var end = Read(Regex.Match(page, "<li class=\"end-line\">.*?</li>", RegexOptions.Singleline, TimeSpan.FromSeconds(2)).Value);

        Assert.StartsWith("What the agents are doing could not be read, so nothing here says who is working: ", end, StringComparison.Ordinal);
        Assert.DoesNotContain(StoppedWork.Finished, page, StringComparison.Ordinal);
        Assert.DoesNotContain("Working:", Header(page), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_filter_that_leaves_nothing_reads_as_whole_words()
    {
        using var console = Asked(Row(), closed: true);

        // Its middle words are out of sight in a narrow bar, and take their space with them.
        Assert.Contains("No request <span class=\"work-more\">here is </span>known to be", await GetAsync(console, "&working=true"), StringComparison.Ordinal);
    }
}
