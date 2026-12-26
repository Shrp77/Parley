using Dapper;
using Microsoft.Data.Sqlite;
using Parley.Client;
using Parley.Client.Seating;
using Parley.Core;
using Parley.Store;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// That the steps held under a Request to the person reach the surfaces' own client over the wire, whole and in both kinds of
/// export, and stand on what the lists draw (SPEC.md §5.3).
/// </summary>
/// <remarks>
/// The broker, the wire and the drawing are each held where they are. Only this holds the client's mapping between them,
/// without which every surface would show none.
/// </remarks>
[Integration]
public sealed class HeldStepsThroughTheClientTests : IAsyncDisposable
{
    private const string Here = "spring-prices";

    private static readonly AgentName Billing = AgentName.Create("billing@test");
    private static readonly AgentName Person = AgentName.Create("human-user@test");
    private static readonly DateTimeOffset T0 = new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection = ParleyDatabase.OpenInMemory();
    private readonly Parley.Broker.Broker _broker;
    private readonly LoopbackOperator _operator;

    public HeldStepsThroughTheClientTests()
    {
        _connection.Execute(
            """
            INSERT INTO nodes (machine, connected, first_seen_utc) VALUES ('test', 1, '2026-01-01T00:00:00+00:00')
                ON CONFLICT DO NOTHING;
            INSERT INTO agents (name, adapter, tier, status) VALUES ('billing@test', 'test', 'full', 'active');
            INSERT INTO agents (name, adapter, tier, status) VALUES ('human-user@test', 'parley-console', 'full', 'active')
                ON CONFLICT DO NOTHING;
            """);

        _broker = new Parley.Broker.Broker(_connection, Parley.Broker.BrokerOptions.Default);
        _operator = LoopbackOperator.Start(_connection);
    }

    public async ValueTask DisposeAsync()
    {
        await _operator.DisposeAsync();
        _connection.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_steps_reach_the_whole_export_the_summary_and_the_inbox()
    {
        string[] steps = ["Merge 152", "Merge https://example.com/acme/billing/pull/155", "Turn on the prices"];

        await _broker.StartAsync(Person, T0, Ct);

        var asked = (await _broker.RequestAsync(
            Person, Billing, "human:human-user", """{"ask":"Turn on the spring prices"}""", T0, Here, Ct)).Exchange!.Id;
        var said = await _broker.ResultAsync(
            asked, Billing, "model-a", $$"""{"outcomes":[{"id":"{{PayloadShape.WholeRequest}}","outcome":"done","text":"ready"}]}""",
            T0.AddMinutes(1), Ct, todos: steps, todosInOrder: true);
        var first = said.Todos[0].ExchangeId;

        var client = new BrokerClient(_operator.Operators);

        Assert.Equal(steps[1..], (await client.ExportAsync(Here, Ct)).Exchanges.Single(e => e.ExchangeId == first).HeldSteps);

        var summary = await client.ExportAsync(Here, Ct, latestOnly: true);
        var waiting = Assert.Single(WaitingOnYou.From(summary, await client.WaitingAsync(Ct), Person));

        Assert.Equal(steps[1..], Assert.Single(waiting.Questions).HeldSteps);

        // And on the Inbox's own read, which carries them from the question to the item it lists.
        Assert.Equal(steps[1..], Assert.Single(await WaitingOnThePerson.ReadAsync(client, Person, Ct)).HeldSteps);
    }
}
