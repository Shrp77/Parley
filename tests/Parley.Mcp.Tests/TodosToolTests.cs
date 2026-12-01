using System.Text.Json.Nodes;
using Dapper;
using Parley.Broker;
using Parley.Core;
using Xunit;

namespace Parley.Mcp.Tests;

/// <summary>
/// What an agent sends and learns when its Result hands the person things to do (SPEC.md §5.3): <c>todos</c> on
/// <c>parley_result</c>, the reply naming each, and the person's done arriving in its inbox.
/// </summary>
/// <remarks>
/// Through the agent's own tool and the real server, because what matters is what a model sends and reads. The person's
/// side is played behind the wire, through a broker over the fixture's store, as <see cref="SettlesToolTests"/> does.
/// </remarks>
[Integration]
public sealed class TodosToolTests
{
    private const string Conversation = "invoice-rounding";

    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly AgentName Person = AgentName.Create("human-user@test");
    private static readonly AgentName Billing = AgentName.Create("billing@test");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Broker.Broker Behind(ServerFixture fixture)
    {
        var broker = new Broker.Broker(fixture.Connection, BrokerOptions.Default);

        broker.ServeFrom(T0);

        return broker;
    }

    private static async Task<long> PersonAsksAsync(ServerFixture fixture, string ask)
    {
        var sent = await Behind(fixture).RequestAsync(
            Person, Billing, "human:human-user", new JsonObject { ["ask"] = ask }.ToJsonString(), T0.AddMinutes(1), Conversation, Ct);

        Assert.True(sent.Exchange is not null, $"refused: {sent.Admission.Rejection}");

        return sent.Exchange!.Id;
    }

    [Fact]
    public async Task A_result_with_todos_names_each_and_the_persons_done_comes_back_with_the_todo_attached()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, billing) = await fixture.LaunchAsync(Billing.Value, Ct);

        var asked = await PersonAsksAsync(fixture, "Fix the invoice rounding.");
        _ = await billing.InboxAsync(cancellationToken: Ct);

        var said = await billing.ResultAsync(
            asked, "done", "Fixed in billing PR #152.", todos: ["Merge billing PR #152"], cancellationToken: Ct);

        Assert.True((bool)said["ok"]!, said.ToJsonString());
        var todo = Assert.Single(said["todos_for_the_person"]!.AsArray())!;
        Assert.Equal("Merge billing PR #152", (string?)todo["todo"]);
        Assert.Null(todo["already_open"]);
        Assert.Contains("mark one done", (string?)said["todos_note"], StringComparison.Ordinal);

        var todoExchange = (long)todo["exchange_id"]!;
        var done = await Behind(fixture).ResultAsync(
            todoExchange, Person, "human:human-user",
            new JsonObject
            {
                ["outcomes"] = new JsonArray(new JsonObject { ["id"] = PayloadShape.WholeRequest, ["outcome"] = "done", ["text"] = ResultTodos.DoneWords })
            }.ToJsonString(),
            T0.AddMinutes(5), Ct);

        Assert.True(done.Succeeded, $"refused: {done.Error}");

        var back = Assert.Single(
            (await billing.InboxAsync(cancellationToken: Ct))["messages"]!.AsArray(),
            m => (long)m!["exchange_id"]! == todoExchange)!;

        Assert.Equal("result", (string?)back["type"]);
        Assert.Contains("Merge billing PR #152", (string?)back["message"], StringComparison.Ordinal);
        Assert.Null(back["your_request_to_the_role"]);
    }

    [Fact]
    public async Task A_bad_todo_is_refused_before_anything_is_sent_and_the_request_stays_open()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, billing) = await fixture.LaunchAsync(Billing.Value, Ct);

        var asked = await PersonAsksAsync(fixture, "Fix the invoice rounding.");
        _ = await billing.InboxAsync(cancellationToken: Ct);

        var said = await billing.ResultAsync(
            asked, "done", "Fixed.", todos: ["Merge billing PR #152", "Merge it\nand deploy"], cancellationToken: Ct);

        Assert.False((bool)said["ok"]!);
        Assert.Equal("malformed", (string?)said["refused"]);
        Assert.Contains("To-do 2", (string?)said["why"], StringComparison.Ordinal);

        // Still open, so the agent can send it again with the line put right.
        var again = await billing.ResultAsync(asked, "done", "Fixed.", todos: ["Merge billing PR #152"], cancellationToken: Ct);

        Assert.True((bool)again["ok"]!, again.ToJsonString());
    }

    [Fact]
    public async Task A_todo_that_cannot_be_opened_is_named_with_why_and_the_result_is_still_sent()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, billing) = await fixture.LaunchAsync(Billing.Value, Ct);

        var asked = await PersonAsksAsync(fixture, "Fix the invoice rounding.");
        _ = await billing.InboxAsync(cancellationToken: Ct);

        // Retired while its session runs, which retiring does not end.
        fixture.Connection.Execute("UPDATE agents SET status = 'retired' WHERE name = @N;", new { N = Billing.Value });

        var said = await billing.ResultAsync(asked, "done", "Fixed.", todos: ["Merge billing PR #152"], cancellationToken: Ct);

        Assert.True((bool)said["ok"]!, said.ToJsonString());
        var todo = Assert.Single(said["todos_for_the_person"]!.AsArray())!;
        Assert.Equal("you_are_retired", (string?)todo["not_opened"]);
        Assert.Null(todo["exchange_id"]);
        Assert.Contains("not_opened", (string?)said["todos_note"], StringComparison.Ordinal);
    }
}
