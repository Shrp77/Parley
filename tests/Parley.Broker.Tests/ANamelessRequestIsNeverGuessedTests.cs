using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Data.Sqlite;
using Parley.Core;
using Parley.Store;
using Xunit;

namespace Parley.Broker.Tests;

/// <summary>
/// That a Request naming no conversation is not filed under the one its sender happens to hold a request in, when the
/// sender takes part in others (SPEC.md §5.0, the person's report in exchange #387).
/// </summary>
[Integration]
public sealed class ANamelessRequestIsNeverGuessedTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly AgentName Orders = AgentName.Create("orders@test");
    private static readonly AgentName Billing = AgentName.Create("billing@test");
    private static readonly AgentName Inventory = AgentName.Create("inventory@test");

    private readonly SqliteConnection _connection = ParleyDatabase.OpenInMemory();
    private readonly Broker _broker;

    public ANamelessRequestIsNeverGuessedTests()
    {
        _connection.Execute(
            """
            INSERT INTO nodes (machine, connected, first_seen_utc) VALUES ('test', 1, '2026-12-25T00:00:00.0000000Z');
            INSERT INTO agents (name, adapter, tier, status) VALUES
                ('orders@test', 'claude-code', 'full', 'active'),
                ('billing@test', 'claude-code', 'full', 'active'),
                ('inventory@test', 'claude-code', 'full', 'active');
            """);
        _broker = new Broker(_connection, BrokerOptions.Default);
        _broker.ServeFrom(T0);
    }

    public void Dispose() => _connection.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_follow_up_to_an_answer_does_not_land_in_the_conversation_of_an_older_request()
    {
        // orders asks in refunds and is answered there. It also holds a request in prices, not answered yet.
        var asked = await Ask(Orders, Billing, "refunds");
        Assert.True((await Ask(Inventory, Orders, "prices")).Succeeded);
        Assert.True((await _broker.ResultAsync(
            asked.Exchange!.Id, Billing, Requests.Model, Requests.Result(), T0.AddMinutes(1), Ct)).Succeeded);

        var followUp = await Ask(Orders, Billing, null);

        Assert.False(followUp.Succeeded);
        Assert.Equal(2, _connection.ExecuteScalar<int>("SELECT count(*) FROM exchanges;"));

        // The refusal names the conversation orders asked in as well as what it holds, though nothing is open there now.
        Assert.Equal(["prices", "refunds"], followUp.Admission.Assignable);

        var named = await Ask(Orders, Billing, "refunds");

        Assert.True(named.Succeeded);
        Assert.Equal("refunds", LandedIn(named));
    }

    [Fact]
    public async Task A_refusal_still_lists_where_the_answer_came_after_the_agent_has_written_elsewhere()
    {
        var asked = await Ask(Orders, Billing, "refunds");
        var held = await Ask(Inventory, Orders, "prices");
        Assert.True((await _broker.ResultAsync(
            asked.Exchange!.Id, Billing, Requests.Model, Requests.Result(), T0.AddMinutes(1), Ct)).Succeeded);
        Assert.True((await _broker.ClarifyAsync(
            held.Exchange!.Id, Orders, Requests.Model, Requests.Clarify("From which day?"), T0.AddMinutes(2), Ct)).Succeeded);

        var followUp = await Ask(Orders, Billing, null);

        Assert.False(followUp.Succeeded);
        Assert.Equal(["prices", "refunds"], followUp.Admission.Assignable);
    }

    [Fact]
    public async Task A_conversation_being_polled_to_close_still_makes_an_agent_name_one()
    {
        var asked = await Ask(Orders, Billing, "refunds");
        Assert.True((await Ask(Inventory, Orders, "prices")).Succeeded);
        Assert.True((await _broker.ConcludeAsync("refunds", Billing, finished: true, T0.AddMinutes(1), Ct)).Succeeded);
        Assert.True((await _broker.ConcludeAsync("refunds", Orders, finished: false, T0.AddMinutes(2), Ct)).Succeeded);
        Assert.True((await _broker.ResultAsync(
            asked.Exchange!.Id, Billing, Requests.Model, Requests.Result(), T0.AddMinutes(3), Ct)).Succeeded);
        Assert.Equal("CLOSING", _connection.ExecuteScalar<string>("SELECT state FROM conversations WHERE id = 'refunds';"));

        var followUp = await Ask(Orders, Billing, null);

        Assert.False(followUp.Succeeded);
        Assert.Equal(["prices", "refunds"], followUp.Admission.Assignable);
    }

    [Fact]
    public async Task Work_with_another_agent_in_Parleys_conversation_makes_an_agent_name_one()
    {
        var parley = await new AgentRepository(_connection).EnsureFacilitatorAsync(ProjectName.Create("test"), cancellationToken: Ct);
        var question = (await new Facilitator(_connection, BrokerOptions.Default).AskAsync(parley, Orders, T0, Ct)).Exchange;
        var shared = _connection.ExecuteScalar<string>(
            "SELECT conversation_id FROM exchanges WHERE id = @Id;", new { Id = question });
        Assert.True((await Ask(Orders, Billing, shared)).Succeeded);
        Assert.True((await Ask(Inventory, Orders, "prices")).Succeeded);

        var sent = await Ask(Orders, Inventory, null);

        Assert.False(sent.Succeeded);
        Assert.Contains(shared, sent.Admission.Assignable);
    }

    [Fact]
    public async Task A_closed_conversation_does_not_make_an_agent_name_one()
    {
        var asked = await Ask(Orders, Billing, "refunds");
        Assert.True((await Ask(Inventory, Orders, "prices")).Succeeded);
        Assert.True((await _broker.ResultAsync(
            asked.Exchange!.Id, Billing, Requests.Model, Requests.Result(), T0.AddMinutes(1), Ct)).Succeeded);
        _connection.Execute(
            "UPDATE conversations SET state = 'CLOSED', closed_utc = '2026-12-25T13:00:00.0000000Z', closed_by = 'person' WHERE id = 'refunds';");

        var sent = await Ask(Orders, Billing, null);

        Assert.True(sent.Succeeded);
        Assert.Equal("prices", LandedIn(sent));
    }

    [Fact]
    public async Task Parleys_own_question_does_not_make_an_agent_name_a_conversation()
    {
        var parley = await new AgentRepository(_connection).EnsureFacilitatorAsync(ProjectName.Create("test"), cancellationToken: Ct);
        Assert.NotNull((await new Facilitator(_connection, BrokerOptions.Default).AskAsync(parley, Orders, T0, Ct)).Exchange);
        Assert.True((await Ask(Inventory, Orders, "prices")).Succeeded);

        var sent = await Ask(Orders, Billing, null);

        Assert.True(sent.Succeeded);
        Assert.Equal("prices", LandedIn(sent));
    }

    [Fact]
    public async Task An_agent_in_one_conversation_only_may_still_leave_the_name_out()
    {
        Assert.True((await Ask(Billing, Orders, "prices")).Succeeded);

        var sent = await Ask(Orders, Billing, null);

        Assert.True(sent.Succeeded);
        Assert.Equal("prices", LandedIn(sent));
    }

    [Fact]
    public async Task A_request_the_agent_has_not_collected_does_not_decide_where_its_words_go()
    {
        Assert.True((await Send(Inventory, Orders, "prices")).Succeeded);

        var before = await Send(Orders, Billing, null);

        Assert.True(before.Succeeded);
        Assert.NotEqual("prices", LandedIn(before));

        // Once orders has read it, orders is in the middle of it and takes part in both.
        await _broker.DrainInboxAsync(Orders, T0, cancellationToken: Ct);

        Assert.False((await Send(Orders, Inventory, null)).Succeeded);
    }

    private string? LandedIn(RequestOutcome sent) => _connection.ExecuteScalar<string>(
        "SELECT conversation_id FROM exchanges WHERE id = @Id;", new { Id = sent.Exchange!.Id });

    // Sends a Request, which its receiver then collects.
    private async Task<RequestOutcome> Ask(AgentName from, AgentName to, string? conversation)
    {
        var sent = await Send(from, to, conversation);

        if (sent.Succeeded)
        {
            await _broker.DrainInboxAsync(to, T0, cancellationToken: Ct);
        }

        return sent;
    }

    private Task<RequestOutcome> Send(AgentName from, AgentName to, string? conversation) =>
        _broker.RequestAsync(from, to, Requests.Model, new JsonObject { ["ask"] = "Anything." }.ToJsonString(), T0, conversation, Ct);
}
