using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>
/// The person is told, on the conversation page, which agents read an exchange and what the project's agents searched the
/// history for (SPEC.md §5.8).
/// </summary>
/// <remarks>
/// The page draws what the export carries, which only the operator reads, so this is the person's view and no agent's. A
/// read is named in the details of the exchange's first message (SPEC.md §5.8) and never in a reply's; a search, which belongs to no exchange,
/// is listed beside the conversation with its words and the number of matches.
/// </remarks>
[Integration]
public sealed class HistoryReadsAreShownTests
{
    private const string Orders = "orders@test";
    private const string Person = "human-user@" + TranscriptConsole.Project;

    private static readonly Uri PageUri = new(
        $"/Conversations/Detail?project={TranscriptConsole.Project}&id=shared", UriKind.Relative);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TranscriptConsole Asked()
    {
        var console = new TranscriptConsole();

        console.Broker.Request(1, Person, Orders, "Gross or net?");
        console.Broker.Reads.Add(new Wire.HistoryReadRow
        {
            Reader = "inventory@test",
            ExchangeId = 1,
            CreatedUtc = "2026-11-17T09:30:00.0000000+00:00",
        });
        console.Broker.Reads.Add(new Wire.HistoryReadRow
        {
            Reader = "billing@test",
            Words = "price gross",
            Matches = 2,
            CreatedUtc = "2026-11-17T09:31:00.0000000+00:00",
        });

        return console;
    }

    [Fact]
    public async Task The_exchange_says_who_read_it()
    {
        using var console = Asked();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);

        Assert.Contains("Read by inventory@test at ", page, StringComparison.Ordinal);
        Assert.Equal(1, page.Split("Read by inventory@test").Length - 1);
    }

    [Fact]
    public async Task A_search_is_listed_with_its_words_and_how_many_matched()
    {
        using var console = Asked();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);

        Assert.Contains("Searched the history", page, StringComparison.Ordinal);
        Assert.Contains("billing@test: 1 search, newest ", page, StringComparison.Ordinal);
        Assert.Contains("price gross", page, StringComparison.Ordinal);
        Assert.Contains("(2 matches)", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task How_often_an_agent_read_and_searched_is_shown_and_a_read_is_not_listed_as_a_search()
    {
        // SPEC.md §5.8: each reader "and how often", and for each agent that searched "how many searches it has made". The
        // count the broker sends was dropped on the way to the page with every test passing, and so was the difference
        // between a read of an exchange and a search: inventory, which only read, was listed as having searched for nothing.
        using var console = new TranscriptConsole();
        console.Broker.Request(1, Person, Orders, "Gross or net?");
        console.Broker.Reads.Add(new Wire.HistoryReadRow
        {
            Reader = "inventory@test",
            ExchangeId = 1,
            CreatedUtc = "2026-11-17T09:30:00.0000000+00:00",
            Count = 3,
        });
        console.Broker.Reads.Add(new Wire.HistoryReadRow
        {
            Reader = "billing@test",
            Words = "price gross",
            Matches = 2,
            CreatedUtc = "2026-11-17T09:31:00.0000000+00:00",
            Count = 4,
        });
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);

        Assert.Matches("Read by inventory@test at [^<(]*\\(3 times\\)", page);
        Assert.Contains("billing@test: 4 searches, newest ", page, StringComparison.Ordinal);
        Assert.DoesNotContain("inventory@test: ", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_no_reads_neither_is_drawn()
    {
        using var console = new TranscriptConsole();
        console.Broker.Request(1, Person, Orders, "Gross or net?");
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);

        Assert.DoesNotContain("class=\"history-read\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Searched the history", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Words_an_agent_searched_for_are_drawn_as_text_and_never_as_markup()
    {
        using var console = new TranscriptConsole();
        console.Broker.Request(1, Person, Orders, "Gross or net?");
        console.Broker.Reads.Add(new Wire.HistoryReadRow
        {
            Reader = "billing@test",
            Words = "<script>alert(1)</script>",
            Matches = 0,
            CreatedUtc = "2026-11-17T09:31:00.0000000+00:00",
        });
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);

        Assert.DoesNotContain("<script>alert(1)", page, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", page, StringComparison.Ordinal);
    }
}
