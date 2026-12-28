using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>Waiting on you's rows name their item and show the start of what it says under the line, cut to fit, and an open
/// row's line stays in sight while it is read.</summary>
/// <remarks>
/// <b>The owner, 2026-11-13:</b> "remove the Message column - it ALWAYS overflows and doesn't really help", and keep the
/// row's line visible while the entry's contents scroll, so it is clear who the person is writing to and the row can be
/// closed without scrolling back. <b>Then, exchange #152:</b> the approved grid gives the words a line of their own under the
/// row, cut to its width, instead of a column, so they never overflow one.
/// </remarks>
[Integration]
public sealed class TheInboxRowsLineStaysInSightTests
{
    private const string Orders = "orders@test";
    private const string Person = "human-user@" + RoadmapConsole.Project;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Waiting_names_each_item_and_says_the_start_of_it_on_a_line_of_its_own()
    {
        using var console = new RoadmapConsole();

        console.Broker.Seats = true;
        console.Broker.Registry.Add(new Wire.RegistryRow
        {
            Name = Person,
            Adapter = "parley-console",
            Tier = Wire.AgentTier.Full,
            Status = Wire.AgentStatus.Active,
        });
        console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = "shared", HasOpenExchange = true });
        console.Broker.ExportMessages.Add(new Wire.Message
        {
            Id = 1,
            ExchangeId = 1,
            Type = Wire.MessageType.Request,
            From = Orders,
            To = Person,
            ResponderModel = "test",
            PayloadJson = "{\"ask\":" + JsonSerializer.Serialize("Which schema do we keep?") + "}",
            ConversationId = "shared",
            CreatedUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
        });
        console.Broker.ExportExchanges.Add(new Wire.ExchangeSnapshot
        {
            ExchangeId = 1,
            State = Wire.ExchangeState.Open,
            OpenedUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
        });
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = Orders, WaitedOn = Person, ExchangeId = 1 });

        using var client = console.CreateClient();
        var page = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

        var head = Regex.Match(page, "<div class=\"dgrid-head\" role=\"row\">(.*?)</div>", RegexOptions.Singleline, TimeSpan.FromSeconds(2)).Groups[1].Value;
        var columns = Regex.Matches(head, "<span role=\"columnheader\" class=\"[^\"]*\">([^<]*)</span>", RegexOptions.None, TimeSpan.FromSeconds(2))
            .Select(match => match.Groups[1].Value)
            .ToList();

        Assert.Equal(["Item", "From", "Conversation", "Received", "Status", "Reply"], columns);

        var line = Regex.Match(page, "<summary class=\"dgrid-line\">(.*?)</summary>", RegexOptions.Singleline, TimeSpan.FromSeconds(2)).Groups[1].Value;

        // A cell under each heading, and one more: the line under the row, which has no heading of its own.
        Assert.Equal(columns.Count + 1, Regex.Matches(line, "<span role=\"cell\"", RegexOptions.None, TimeSpan.FromSeconds(2)).Count);
        Assert.Contains("<span role=\"cell\" class=\"ig-item\">#1</span>", line, StringComparison.Ordinal);
        Assert.Contains("<span role=\"cell\" class=\"ig-says\">Which schema do we keep?</span>", line, StringComparison.Ordinal);
    }

    [Fact]
    public void In_flight_and_closed_have_no_last_said_column_and_a_row_and_its_columns_agree()
    {
        var rows = ScriptSource.Page("src/Parley.Web/Pages/_InboxRows.cshtml");

        Assert.DoesNotContain("Last said", rows, StringComparison.Ordinal);
        Assert.DoesNotContain("Preview(", rows, StringComparison.Ordinal);
        Assert.DoesNotContain("Preview(", ScriptSource.Page("src/Parley.Web/Pages/Inbox.cshtml"), StringComparison.Ordinal);

        // As many columns as headers, or every cell after the gap lands under the wrong heading.
        var cols = Regex.Match(rows, "--cols: ([^;]*);", RegexOptions.None, TimeSpan.FromSeconds(2)).Groups[1].Value;
        var tracks = Regex.Matches(cols, @"minmax\([^)]*\)|\d+(?:\.\d+)?rem", RegexOptions.None, TimeSpan.FromSeconds(2)).Count;

        // Six, and a seventh that only In flight has: the button that asks the agent to look (its track and its header are both
        // conditional on the view, so the two counts move together).
        Assert.Equal(7, tracks);
        Assert.Equal(7, Regex.Matches(rows, "role=\"columnheader\"", RegexOptions.None, TimeSpan.FromSeconds(2)).Count);
    }

    [Fact]
    public void An_open_rows_line_sticks_under_the_header_on_an_opaque_background()
    {
        var layout = ScriptSource.Page("src/Parley.Web/Pages/Shared/_Layout.cshtml");

        Assert.Contains(
            "details.dgrid-row[open] > summary { position: sticky; top: var(--dgrid-head-h); z-index: 1;",
            layout,
            StringComparison.Ordinal);

        // A translucent background let the words scrolling under the line show through it. The card's own colour is
        // translucent, so the page's solid one goes under it, for a row that is ticked as well.
        const string solid = ", transparent) 0 0), linear-gradient(var(--card) 0 0), var(--page);";
        const string shade = "background: linear-gradient(color-mix(in srgb, ";

        Assert.Matches(
            @"details\.dgrid-row\[open\] > summary, details\.dgrid-row\[open\] > summary:hover \{\s*"
                + Regex.Escape(shade + "var(--md-sys-color-on-surface) var(--md-sys-state-hover)" + solid),
            layout);
        Assert.Contains(
            "details.dgrid-row.picked[open] > summary { " + shade + "var(--md-sys-color-primary) 8%" + solid,
            layout,
            StringComparison.Ordinal);
        Assert.DoesNotContain("details.dgrid-row[open] > summary { background: color-mix(", layout, StringComparison.Ordinal);
        Assert.Contains("--page: var(--md-sys-color-surface);", layout, StringComparison.Ordinal);
        Assert.Empty(Regex.Matches(layout, "--md-sys-color-surface: (?!#[0-9a-f]{6};)", RegexOptions.None, TimeSpan.FromSeconds(2)));

        ScriptSource.Once(
            ScriptSource.Code(layout, "--dgrid-head-h"),
            "if (head) { grid.style.setProperty(\"--dgrid-head-h\", head.offsetHeight + \"px\"); }",
            "the header is no longer measured, so the line sticks at a guessed height");
    }
}
