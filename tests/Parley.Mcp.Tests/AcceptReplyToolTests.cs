using System.ComponentModel;
using System.Reflection;
using System.Text.Json.Nodes;
using Dapper;
using Parley.Broker;
using Parley.Core;
using Xunit;

namespace Parley.Mcp.Tests;

/// <summary>
/// <c>accept_reply</c> on <c>parley_clarify</c> (SPEC.md §5.6): an agent closing its own request to the person with a
/// closing note once their reply finished it, through the agent's own tool, with refusals it can act on.
/// </summary>
[Integration]
public sealed class AcceptReplyToolTests
{
    private const string Conversation = "release-141";

    private static readonly DateTimeOffset T0 = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
    private static readonly AgentName Person = AgentName.Create("human-user@test");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<long> AsksThePersonAsync(ParleyTools tools, string ask) =>
        (long)(await tools.RequestAsync(Person.Value, ask, Conversation, cancellationToken: Ct))["exchange_id"]!;

    // The person's reply is seeded behind the wire: an agent's adapter may not attach as the person (§12.3).
    private static async Task PersonRepliesAsync(ServerFixture fixture, long exchange, string text, int minute)
    {
        var broker = new Broker.Broker(fixture.Connection, BrokerOptions.Default);

        broker.ServeFrom(T0);

        var said = await broker.ClarifyAsync(
            exchange, Person, "human:human-user", new JsonObject { ["text"] = text }.ToJsonString(), T0.AddMinutes(minute), Ct);

        Assert.True(said.Succeeded, $"refused: {said.Error}");
    }

    [Fact]
    public async Task The_closing_note_closes_the_request_and_says_nothing_went_back()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, orders) = await fixture.LaunchAsync("orders@test", Ct);

        var asked = await AsksThePersonAsync(orders, "Merge PR 141");
        await PersonRepliesAsync(fixture, asked, "141 merged", 5);

        var said = await orders.ClarifyAsync(asked, "Thanks, that's what I needed.", accept_reply: true, cancellationToken: Ct);

        Assert.True((bool)said["ok"]!, said.ToJsonString());
        Assert.Equal("closed", (string?)said["exchange"]);
        Assert.Null(said["turn_is_now_with"]);
        Assert.Equal("accepted", fixture.Connection.ExecuteScalar<string>(
            "SELECT outcome FROM exchanges WHERE id = @X;", new { X = asked }));

        // A closing note sent again, as after a lost reply, is told it is already closed, not that a Result was sent.
        var again = await orders.ClarifyAsync(asked, "Thanks, that's what I needed.", accept_reply: true, cancellationToken: Ct);

        Assert.False((bool)again["ok"]!);
        Assert.Equal($"Exchange #{asked} is already closed. Nothing more is owed on it. "
            + "If you ended it and had put steps in order, parley_read_exchange lists those that were not handed over.", (string?)again["why"]);
    }

    [Fact]
    public async Task Before_the_person_replies_it_is_refused_with_what_to_do()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, orders) = await fixture.LaunchAsync("orders@test", Ct);

        var asked = await AsksThePersonAsync(orders, "Merge PR 141");

        var said = await orders.ClarifyAsync(asked, "Thanks.", accept_reply: true, cancellationToken: Ct);

        Assert.False((bool)said["ok"]!);
        Assert.Contains($"Exchange #{asked} is waiting on the person, not you.", (string?)said["why"], StringComparison.Ordinal);

        // Each ending's refusal names the other, because an exchange that refuses one for the turn allows the other.
        Assert.Contains("take it back with withdraw", (string?)said["why"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task On_a_request_from_another_agent_it_is_refused_naming_the_result()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, orders) = await fixture.LaunchAsync("orders@test", Ct);
        var (_, billing) = await fixture.LaunchAsync("billing@test", Ct);

        var fromOrders = (long)(await orders.RequestAsync("billing@test", "Gross or net?", cancellationToken: Ct))["exchange_id"]!;
        _ = await billing.InboxAsync(cancellationToken: Ct);

        var said = await billing.ClarifyAsync(fromOrders, "Net.", accept_reply: true, cancellationToken: Ct);

        Assert.False((bool)said["ok"]!);
        Assert.Contains("parley_result", (string?)said["why"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_result_on_its_own_request_points_to_the_closing_note_and_reads_nothing()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, orders) = await fixture.LaunchAsync("orders@test", Ct);

        var asked = await AsksThePersonAsync(orders, "Merge PR 141");
        const string Words = "You sent that request, so its receiver sends the Result. If you sent it to the person, close it "
            + "with parley_clarify: accept_reply if their reply finished it, or withdraw if they have not replied and it is done "
            + "or no longer matters. Otherwise use parley_clarify to answer what they asked.";

        // The same words before and after their reply: true in every case, without reading the exchange.
        var early = await orders.ResultAsync(asked, "done", "Merged.", cancellationToken: Ct);

        Assert.False((bool)early["ok"]!);
        Assert.Equal(Words, (string?)early["why"]);

        await PersonRepliesAsync(fixture, asked, "141 merged", 5);

        var said = await orders.ResultAsync(asked, "done", "Merged.", cancellationToken: Ct);

        Assert.False((bool)said["ok"]!);
        Assert.Equal(Words, (string?)said["why"]);

        // Gate round 4: a read on the agent's behalf would show the person "Read by orders" for a read it never made.
        Assert.Equal(0L, fixture.Connection.ExecuteScalar<long>("SELECT count(*) FROM history_reads;"));
    }

    [Fact]
    public async Task With_settles_it_is_refused()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, orders) = await fixture.LaunchAsync("orders@test", Ct);

        var other = await AsksThePersonAsync(orders, "Which schema?");
        var asked = await AsksThePersonAsync(orders, "Merge PR 141");
        await PersonRepliesAsync(fixture, asked, "141 merged", 5);

        var said = await orders.ClarifyAsync(asked, "Thanks.", settles: [other], accept_reply: true, cancellationToken: Ct);

        Assert.False((bool)said["ok"]!);
        Assert.Contains("settles only works when you reply to a request the person sent you.", (string?)said["why"], StringComparison.Ordinal);
    }

    [Fact]
    public void The_tool_says_when_to_use_it()
    {
        var method = typeof(ParleyTools).GetMethod(nameof(ParleyTools.ClarifyAsync))!;
        var description = method.GetCustomAttribute<DescriptionAttribute>()!.Description;
        var argument = method.GetParameters().Single(p => p.Name == "accept_reply").GetCustomAttribute<DescriptionAttribute>()!;

        Assert.Contains("accept_reply", description, StringComparison.Ordinal);
        Assert.Contains("nothing to do", description, StringComparison.Ordinal);
        Assert.Contains("Not with settles", argument.Description, StringComparison.Ordinal);
    }
}
