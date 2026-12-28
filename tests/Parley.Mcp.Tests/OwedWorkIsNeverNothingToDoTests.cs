using Xunit;

namespace Parley.Mcp.Tests;

/// <summary>That an inbox with no message still names what the agent owes a word on (SPEC.md §10.1).</summary>
/// <remarks>
/// An agent woken twice by the person found no message both times, said there was nothing to do, and left them waiting on four
/// exchanges whose messages it had collected earlier.
/// </remarks>
[Integration]
public sealed class OwedWorkIsNeverNothingToDoTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task An_empty_inbox_names_the_request_collected_and_not_answered_until_its_Result()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fixture = new ServerFixture(T0);
        var (_, orders) = await fixture.LaunchAsync("orders@test", ct);
        var (_, billing) = await fixture.LaunchAsync("billing@test", ct);

        var sent = await orders.RequestAsync("billing@test", "Does an invoice carry the rate at time of sale?", cancellationToken: ct);
        var exchange = sent["exchange_id"]!.GetValue<long>();

        // The collection that carries it lists it as a message, and not a second time.
        var first = await billing.InboxAsync(cancellationToken: ct);
        Assert.Single(first["messages"]!.AsArray());
        Assert.Null(first["still_owed"]);

        // Every later one names it, however often it is asked.
        for (var again = 0; again < 2; again++)
        {
            var empty = await billing.InboxAsync(cancellationToken: ct);
            Assert.Empty(empty["messages"]!.AsArray());

            var owed = Assert.Single(empty["still_owed"]!.AsArray())!;
            Assert.Equal(exchange, owed["exchange_id"]!.GetValue<long>());
            Assert.Equal(sent["conversation_id"]!.GetValue<string>(), owed["conversation_id"]!.GetValue<string>());
            Assert.Equal("orders@test", owed["waiting_on_you"]!.GetValue<string>());
            Assert.Equal("their request to you", owed["what"]!.GetValue<string>());
            Assert.Contains(
                "does not mean there is nothing to do", empty["still_owed_note"]!.GetValue<string>(), StringComparison.Ordinal);
            Assert.Contains("still runs, leave it open", empty["still_owed_note"]!.GetValue<string>(), StringComparison.Ordinal);
        }

        _ = await billing.ResultAsync(exchange, "answered", "Yes, at the time of sale.", cancellationToken: ct);

        Assert.Null((await billing.InboxAsync(cancellationToken: ct))["still_owed"]);
    }

    [Fact]
    public async Task More_than_a_collection_lists_are_counted()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fixture = new ServerFixture(T0);
        var (_, orders) = await fixture.LaunchAsync("orders@test", ct);
        var (_, billing) = await fixture.LaunchAsync("billing@test", ct);

        for (var i = 0; i < 52; i++)
        {
            _ = await orders.RequestAsync("billing@test", $"Question {i}?", cancellationToken: ct);
        }

        _ = await billing.InboxAsync(cancellationToken: ct);
        var empty = await billing.InboxAsync(cancellationToken: ct);

        Assert.Empty(empty["messages"]!.AsArray());
        Assert.Equal(50, empty["still_owed"]!.AsArray().Count);
        Assert.Equal(2, empty["still_owed_not_listed"]!.GetValue<int>());
    }
}
