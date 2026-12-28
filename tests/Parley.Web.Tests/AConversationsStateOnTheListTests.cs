using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>The conversations list says the state of each conversation in tags, each in its own place (feature 080).</summary>
[Integration]
public sealed partial class AConversationsStateOnTheListTests
{
    private const string Orders = "orders@test";
    private const string Billing = "billing@test";
    private const string Person = "human-user@" + RoadmapConsole.Project;
    private const string Everything = "&showArchived=true&showAgentOnly=true";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("<svg.*?</svg>|<[^>]+>", RegexOptions.Singleline)]
    private static partial Regex Markup();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex("""<span class="row-state">(?<tags>.*?)</span>\s*<span class="num">""", RegexOptions.Singleline)]
    private static partial Regex State();

    private static string Read(string html) => Spaces().Replace(WebUtility.HtmlDecode(Markup().Replace(html, " ")), " ").Trim();

    private static string Stamp(DateTimeOffset at) => at.ToString("O", CultureInfo.InvariantCulture);

    private static Wire.ConversationSummary Talk(string id, string[]? working = null, bool waits = false, bool open = false, bool archived = false)
    {
        var talk = new Wire.ConversationSummary
        {
            ConversationId = id,
            Messages = 4,
            HasOpenExchange = open,
            WaitsOnPerson = waits,
            Archived = archived,
            Closed = !open,
            FirstActivityUtc = "2026-01-05T12:00:00Z",
            LastActivityUtc = "2026-01-05T12:00:00Z",
        };

        talk.Participants.AddRange([Person, Orders, Billing]);
        talk.Working.AddRange(working ?? []);

        return talk;
    }

    private static RoadmapConsole Listed(params Wire.ConversationSummary[] talks)
    {
        var console = new RoadmapConsole();
        console.Broker.Conversations.AddRange(talks);

        return console;
    }

    private static async Task<string> ListAsync(RoadmapConsole console, string more = Everything)
    {
        using var client = console.CreateClient();

        return await client.GetStringAsync(new Uri($"/Projects/Agents?project={RoadmapConsole.Project}{more}", UriKind.Relative), Ct);
    }

    /// <summary>A conversation's row, its opened part included.</summary>
    private static string Row(string page, string id) =>
        page.Split("<details class=\"grid-row\"")[1..].Single(row => row.Contains($"aria-label=\"Tick {id}\"", StringComparison.Ordinal)).Split("</details>")[0];

    private static string Tags(string row) => State().Match(row).Groups["tags"].Value;

    [Fact]
    public async Task Each_row_has_the_tags_of_its_conversation_in_the_column_headed_State()
    {
        using var console = Listed(
            Talk("prices", working: [Orders], waits: true, open: true),
            Talk("refunds", waits: true, open: true),
            Talk("stock", open: true),
            Talk("returns"));

        var page = await ListAsync(console);

        Assert.Contains("<span role=\"columnheader\" class=\"head-state\">State</span>", page, StringComparison.Ordinal);
        Assert.Equal("Working: orders Waiting on you", Read(Tags(Row(page, "prices"))));
        Assert.Equal("Waiting on you", Read(Tags(Row(page, "refunds"))));
        Assert.Equal("Open", Read(Tags(Row(page, "stock"))));
        Assert.Empty(Read(Tags(Row(page, "returns"))));
        Assert.DoesNotContain("still open", Read(page), StringComparison.Ordinal);

        // The dots and the icons only help the eye: the words say it, whole in the title where they are cut.
        Assert.Matches("""<span class="state-tag busy" title="Working: orders">\s*<span class="busy-dots" aria-hidden="true">""", Row(page, "prices"));
        Assert.DoesNotMatch("<svg(?![^>]*aria-hidden=\"true\")", Tags(Row(page, "prices")));

        // Only a row with nothing to say there has its name in the middle.
        Assert.Contains("<summary class=\"no-state no-item\">", Row(page, "returns"), StringComparison.Ordinal);
        Assert.DoesNotContain("no-state", Row(page, "stock"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_being_worked_on_has_no_Archive_and_keeps_its_place()
    {
        using var console = Listed(Talk("prices", working: [Orders], open: true), Talk("stock", open: true), Talk("filed", working: [Orders], archived: true));

        var page = await ListAsync(console);

        Assert.Contains("<span class=\"row-act\"></span>", Row(page, "prices"), StringComparison.Ordinal);
        Assert.DoesNotContain("handler=Archive", Row(page, "prices"), StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Archive stock\" title=\"Archive\"><span class=\"word\">Archive</span>", Row(page, "stock"), StringComparison.Ordinal);

        // Bringing one back is offered whatever is at work on it.
        Assert.Contains("aria-label=\"Bring back filed\"", Row(page, "filed"), StringComparison.Ordinal);
        Assert.Equal("Working: orders archived", Read(Tags(Row(page, "filed"))));
        Assert.Contains("title=\"Files every conversation with no tag", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_a_phone_has_no_room_for_is_said_in_the_opened_row()
    {
        var between = Talk("prices", open: true);
        between.Participants.Clear();
        between.Participants.AddRange([Orders, Billing]);

        var today = Talk("stock", open: true);
        today.Messages = 1;
        today.LastActivityUtc = Stamp(DateTimeOffset.UtcNow);

        using var console = Listed(between, today);

        var page = await ListAsync(console);

        Assert.Matches("^4 messages, last active 5 Jan 2026[^.]*\\. Between orders.* and billing.*\\.$", Read(Regex.Match(Row(page, "prices"), "<p class=\"between row-more\">.*?</p>", RegexOptions.Singleline, TimeSpan.FromSeconds(2)).Value));
        Assert.Contains("<p class=\"between row-more\">1 message, last active ", Row(page, "stock"), StringComparison.Ordinal);

        // A phone's time: the clock for today, the day for any other, and the whole of it in the title.
        Assert.Matches("""<span class="short">\d{1,2}[:.]\d\d[^<]*</span>""", Row(page, "stock"));
        Assert.Matches("""<span class="when" title="[^"]*2026[^"]*"><span class="long">[^<]*2026[^<]*</span><span class="short">5 Jan[^<:]*</span>""", Row(page, "prices"));
    }

    [Fact]
    public async Task Only_those_being_worked_on_is_a_switch_a_chip_and_its_own_words_when_there_are_none()
    {
        using var console = Listed(Talk("prices", working: [Orders], open: true));

        var all = await ListAsync(console, string.Empty);

        Assert.Contains("<input type=\"checkbox\" name=\"onlyWorkedOn\" value=\"true\" /> <span>Only those being worked on</span>", all, StringComparison.Ordinal);

        var only = await ListAsync(console, "&onlyWorkedOn=true");

        Assert.Contains("name=\"onlyWorkedOn\" value=\"true\" checked=\"checked\"", only, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Count(only, "Only those being worked on", RegexOptions.None, TimeSpan.FromSeconds(2)));

        console.Broker.Conversations.Clear();

        Assert.Contains(
            $"No conversation that matches in {RoadmapConsole.Project} is being worked on.",
            Read(await ListAsync(console, "&onlyWorkedOn=true")),
            StringComparison.Ordinal);
    }
}
