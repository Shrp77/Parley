using Dapper;
using Microsoft.Data.Sqlite;
using Parley.Core;
using Parley.Store;
using Xunit;

namespace Parley.Broker.Tests;

/// <summary>The person's own search of one project (SPEC.md §10.2 <c>find()</c>, feature 084).</summary>
/// <remarks>
/// What matters most: a number finds any exchange with how it stands, a read that ran out of time says how far it came and
/// goes on from there, and nothing at all is written.
/// </remarks>
[Integration]
public sealed class FindingForThePersonTests : IDisposable
{
    private static readonly AgentName Orders = AgentName.Create("orders@test");
    private static readonly AgentName Billing = AgentName.Create("billing@test");
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly Broker _broker;
    private readonly OperatorConsole _console;

    public FindingForThePersonTests()
    {
        _connection = ParleyDatabase.OpenInMemory();
        Requests.Register(_connection, Orders, Billing);
        _broker = new Broker(_connection, BrokerOptions.Default);
        _console = new OperatorConsole(_connection);
        _broker.StartAsync(Orders, T0, Ct).GetAwaiter().GetResult();
    }

    public void Dispose() => _connection.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<Exchange> OpenAsync(string text, int minute = 1, string? conversation = null)
    {
        var sent = await _broker.RequestAsync(
            Orders, Billing, Requests.Model, Requests.Request(text), T0.AddMinutes(minute), conversationId: conversation, cancellationToken: Ct);
        Assert.True(sent.Succeeded, $"expected admission, got {sent.Rejection}");

        return sent.Exchange!;
    }

    private Task<FindPage> Words(params string[] words) => _console.FindAsync(FindAsk.For(words), Ct);

    [Fact]
    public async Task A_number_finds_the_exchange_with_its_first_words_and_its_last_time()
    {
        var id = (await OpenAsync("add the unit price")).Id;
        await _broker.ClarifyAsync(id, Billing, Requests.Model, Requests.Clarify("which column"), T0.AddMinutes(9), Ct);

        var line = Assert.Single((await _console.FindAsync(FindAsk.Exchange(id), Ct)).Lines);

        Assert.Equal((id, Orders, Billing), (line.ExchangeId, line.From, line.To));
        Assert.Equal("add the unit price", line.Snippet);
        Assert.Equal(T0.AddMinutes(9), line.AtUtc);
        Assert.Equal((ExchangeState.Open, false, false), (line.State, line.WaitsOnPerson, line.Archived));
    }

    [Fact]
    public async Task A_closed_exchange_says_how_it_ended_and_an_archived_conversation_that_it_is()
    {
        var id = (await OpenAsync("add the unit price")).Id;
        Assert.True((await _broker.ResultAsync(id, Billing, Requests.Model, Requests.Result(), T0.AddMinutes(2), Ct)).Succeeded);
        await _connection.ExecuteAsync("UPDATE conversations SET archived_utc = @At;", new { At = T0.AddMinutes(3).ToString("O") });

        var line = Assert.Single((await _console.FindAsync(FindAsk.Exchange(id), Ct)).Lines);

        Assert.Equal((ExchangeState.Closed, ExchangeOutcome.Complete, true), (line.State, line.Outcome, line.Archived));
    }

    [Theory]
    [InlineData(9351)]
    [InlineData(-1)]
    [InlineData(long.MaxValue)]
    public async Task A_number_no_exchange_has_finds_nothing(long number)
    {
        await OpenAsync("add the unit price");

        Assert.Equal(FindPage.Nothing, await _console.FindAsync(FindAsk.Exchange(number), Ct));
    }

    [Fact]
    public async Task An_exchange_whose_messages_were_pruned_is_still_found()
    {
        var id = (await OpenAsync("add the unit price")).Id;
        await _connection.ExecuteAsync("PRAGMA foreign_keys = OFF; DELETE FROM messages;");

        var line = Assert.Single((await _console.FindAsync(FindAsk.Exchange(id), Ct)).Lines);

        Assert.Equal((0L, string.Empty, Orders, Billing), (line.MessageId, line.Snippet, line.From, line.To));
    }

    [Fact]
    public async Task Words_find_messages_that_have_them_all_the_newest_first()
    {
        await OpenAsync("the Rounding of the discount", 1);
        await OpenAsync("rounding only", 3);
        await OpenAsync("discount, then rounding", 5);

        var page = await Words("ROUNDING", "discount");

        Assert.Equal(["discount, then rounding", "the Rounding of the discount"], page.Lines.Select(line => line.Snippet));
        Assert.Equal((0L, (DateTimeOffset?)null), (page.NextBefore, page.ReadBackToUtc));
    }

    [Fact]
    public async Task Words_find_conversations_by_name_and_only_on_the_first_page()
    {
        await OpenAsync("anything", 1, "price-Rounding");

        var found = Assert.Single((await Words("rounding", "price")).Conversations);

        Assert.Equal(("price-Rounding", true, false), (found.Id, found.HasOpenExchange, found.WaitsOnPerson));
        Assert.Equal([Billing, Orders], found.Participants);
        Assert.Empty((await _console.FindAsync(FindAsk.For(["rounding"], before: 99), Ct)).Conversations);
    }

    [Fact]
    public async Task A_read_that_ran_out_of_time_says_how_far_it_came_and_the_next_goes_on_from_there()
    {
        await OpenAsync("the voucher", 1);

        for (var i = 0; i < FindLimits.Run + 5; i++)
        {
            await OpenAsync($"nothing {i}", 2 + (i * 2));
        }

        var find = new FindRepository(_connection);
        var first = await find.MessagesAsync(["voucher"], 0, TimeSpan.Zero, Ct);

        Assert.Empty(first.Found);
        Assert.True(first.NextBefore > 1);
        Assert.Equal(T0.AddMinutes(2 + (5 * 2)), first.ReadBackToUtc);

        var second = await find.MessagesAsync(["voucher"], first.NextBefore, TimeSpan.Zero, Ct);

        Assert.Equal("the voucher", Assert.Single(second.Found).Snippet);
        Assert.Equal((0L, (DateTimeOffset?)null), (second.NextBefore, second.ReadBackToUtc));
    }

    [Fact]
    public async Task A_full_page_goes_on_after_its_last_match_and_misses_none()
    {
        for (var i = 0; i < (FindLimits.PageLines * 2) + 3; i++)
        {
            await OpenAsync($"voucher {i}", 1 + (i * 2));
        }

        var seen = new List<string>();
        var before = 0L;

        do
        {
            var page = await _console.FindAsync(FindAsk.For(["voucher"], before), Ct);
            seen.AddRange(page.Lines.Select(line => line.Snippet));
            before = page.NextBefore;
        }
        while (before != 0);

        Assert.Equal((FindLimits.PageLines * 2) + 3, seen.Distinct().Count());
        Assert.Equal(seen.Distinct().Count(), seen.Count);
    }

    [Fact]
    public async Task What_waits_on_the_person_is_said_from_the_exchange()
    {
        var person = PersonSeat.On(ProjectName.Create("alpha"));
        Requests.Register(_connection, person, PersonSeat.Adapter);
        var sent = await _broker.RequestAsync(Orders, person, Requests.Model, Requests.Request("merge it please"), T0.AddMinutes(1), cancellationToken: Ct);
        Assert.True(sent.Succeeded, $"expected admission, got {sent.Rejection}");

        Assert.True(Assert.Single((await _console.FindAsync(FindAsk.Exchange(sent.Exchange!.Id), Ct)).Lines).WaitsOnPerson);
        Assert.True(Assert.Single((await Words("merge")).Lines).WaitsOnPerson);
    }

    [Fact]
    public async Task A_snippet_is_one_line_with_nothing_that_hides_or_turns_text()
    {
        await OpenAsync("first\nvoucher \u202E turned \u0007 bell");

        Assert.Equal("first voucher   turned   bell", Assert.Single((await Words("voucher")).Lines).Snippet);
    }

    [Fact]
    public async Task A_snippet_says_with_dots_that_the_text_goes_on_and_stays_within_its_bound()
    {
        await OpenAsync(new string('a', 400) + " voucher " + new string('b', 400));

        var middle = Assert.Single((await Words("voucher")).Lines).Snippet;
        var first = Assert.Single((await Words("aaaa")).Lines).Snippet;

        Assert.StartsWith("… a", middle, StringComparison.Ordinal);
        Assert.EndsWith("b …", middle, StringComparison.Ordinal);
        Assert.Contains("voucher", middle, StringComparison.Ordinal);
        Assert.StartsWith("aaa", first, StringComparison.Ordinal);
        Assert.All([middle, first], text => Assert.InRange(text.Length, 200, HistoryLimits.SnippetCharacters));
    }

    [Fact]
    public async Task Words_are_never_operators()
    {
        await OpenAsync("fifty percent");

        Assert.Empty((await Words("%")).Lines);
        Assert.Empty((await Words("fifty*")).Lines);
        Assert.Empty((await Words("' OR 1=1 --")).Lines);
    }

    [Fact]
    public async Task Finding_writes_nothing()
    {
        var id = (await OpenAsync("the voucher")).Id;
        var before = await _connection.ExecuteScalarAsync<long>("SELECT total_changes();");

        await _console.FindAsync(FindAsk.Exchange(id), Ct);
        await Words("voucher");

        Assert.Equal(before, await _connection.ExecuteScalarAsync<long>("SELECT total_changes();"));
        Assert.Single((await _broker.DrainInboxAsync(Billing, T0.AddMinutes(7), cancellationToken: Ct)).Messages);
    }

    [Theory]
    [InlineData()]
    [InlineData("a", "b", "c", "d", "e", "f", "g", "h", "i")]
    [InlineData("zero\u200Bwidth")]
    [InlineData("")]
    public async Task An_ask_with_no_words_too_many_or_hidden_signs_is_refused(params string[] words) =>
        await Assert.ThrowsAsync<ArgumentException>(() => Words(words));

    [Fact]
    public async Task A_search_nobody_waits_for_any_more_stops()
    {
        await OpenAsync("the voucher");
        using var gone = new CancellationTokenSource();
        await gone.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _console.FindAsync(FindAsk.For(["voucher"]), gone.Token));
    }
}
