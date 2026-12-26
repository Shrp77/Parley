using Microsoft.Data.Sqlite;
using Parley.Core;
using Xunit;

namespace Parley.Store.Tests;

/// <summary>
/// Why an agent is held, as one reading of its row (SPEC.md §14): the person's stop, which only the person ends, and the safe
/// restart's hold, which the broker's next run ends.
/// </summary>
/// <remarks>
/// Read back through a second repository rather than trusting a return value: a method that reported a stop and wrote nothing is the
/// failure this guards against.
/// </remarks>
[Integration]
public sealed class AgentHoldTests : IDisposable
{
    private const string Run = "11111111-1111-1111-1111-111111111111";
    private const string NextRun = "22222222-2222-2222-2222-222222222222";

    private static readonly DateTimeOffset Then = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly AgentName Orders = AgentName.Create("orders@test");
    private static readonly AgentName Billing = AgentName.Create("billing@test");

    private readonly SqliteConnection _connection = ParleyDatabase.OpenInMemory();
    private readonly AgentRepository _agents;

    public AgentHoldTests()
    {
        _agents = new AgentRepository(_connection);

        Execute("""
            INSERT INTO nodes (machine, connected, first_seen_utc)
            VALUES ('test', 1, '2026-01-01T00:00:00+00:00') ON CONFLICT DO NOTHING;
            INSERT INTO agents (name, adapter, tier, status) VALUES
                ('orders@test','test','full','active'),
                ('billing@test','test','full','active');
            """);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _connection.Dispose();

    private void Execute(string sql)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        _ = command.ExecuteNonQuery();
    }

    private async Task<AgentRecord> RowAsync(AgentName name) =>
        (await new AgentRepository(_connection).GetAllAsync(Ct)).Single(a => a.Name == name);

    [Fact]
    public async Task A_new_store_holds_nobody()
    {
        Assert.All(await _agents.GetAllAsync(Ct), agent => Assert.False(agent.Held || agent.Stopped));
    }

    [Fact]
    public async Task A_stop_is_read_back_with_its_instant_and_a_second_one_changes_nothing()
    {
        Assert.Equal(1, await _agents.StopAsync(Orders, Then, Ct));
        Assert.Equal(0, await _agents.StopAsync(Orders, Then.AddHours(1), Ct));

        var orders = await RowAsync(Orders);

        Assert.True(orders.Stopped);
        Assert.Equal(Then, orders.HeldUtc);
        Assert.Equal(AgentStatus.Active, orders.Status);
        Assert.False((await RowAsync(Billing)).Held);
    }

    [Fact]
    public async Task A_stop_outlasts_every_run_of_the_broker()
    {
        _ = await _agents.StopAsync(Orders, Then, Ct);

        Assert.Empty(await _agents.OwedAsync(NextRun, Ct));
        Assert.Equal(0, await _agents.ClearOwedAsync(Orders, NextRun, Ct));
        Assert.True((await RowAsync(Orders)).Stopped);
    }

    [Fact]
    public async Task A_lifted_stop_is_no_hold_and_owes_a_start_until_that_has_been_asked_for()
    {
        _ = await _agents.StopAsync(Orders, Then, Ct);

        Assert.Equal(1, await _agents.LiftAsync(Orders, HoldReason.Person, Ct));
        Assert.Equal(0, await _agents.LiftAsync(Orders, HoldReason.Person, Ct));
        Assert.False((await RowAsync(Orders)).Held);

        // In this run and in the next: a broker that ends in between still owes it.
        Assert.Equal([Orders], await _agents.OwedAsync(Run, Ct));
        Assert.Equal([Orders], await _agents.OwedAsync(NextRun, Ct));
        Assert.Equal(1, await _agents.ClearOwedAsync(Orders, Run, Ct));
        Assert.Empty(await _agents.OwedAsync(NextRun, Ct));
        Assert.Null((await RowAsync(Orders)).HeldUtc);
    }

    [Fact]
    public async Task Retiring_keeps_the_stop_so_a_reinstated_agent_is_still_stopped()
    {
        _ = await _agents.StopAsync(Orders, Then, Ct);
        _ = await _agents.RetireAsync(Orders, Ct);
        _ = await _agents.ReinstateAsync(Orders, Ct);

        Assert.True((await RowAsync(Orders)).Stopped);
    }

    [Fact]
    public async Task A_rename_carries_the_stop()
    {
        var shipping = AgentName.Create("shipping@test");
        _ = await _agents.StopAsync(Orders, Then, Ct);
        _ = await _agents.RenameAsync(Orders, shipping, cancellationToken: Ct);

        Assert.True((await RowAsync(shipping)).Stopped);
    }

    [Fact]
    public async Task The_person_seat_and_the_facilitator_cannot_be_held()
    {
        Execute($"""
            INSERT INTO agents (name, adapter, tier, status) VALUES
                ('{PersonSeat.Role}@proj','{PersonSeat.Adapter}','full','active'),
                ('{Facilitation.Role}@proj','{Facilitation.Adapter}','full','active');
            """);

        foreach (var name in new[] { AgentName.Create($"{PersonSeat.Role}@proj"), AgentName.Create($"{Facilitation.Role}@proj") })
        {
            Assert.Equal(0, await _agents.StopAsync(name, Then, Ct));
            Assert.Equal(0, await _agents.HoldForRestartAsync(name, Then, Run, Ct));
        }
    }

    [Fact]
    public async Task A_restarts_hold_is_over_in_the_next_run_and_is_never_the_persons_stop()
    {
        Assert.Equal(1, await _agents.HoldForRestartAsync(Orders, Then, Run, Ct));
        Assert.Equal(0, await _agents.HoldForRestartAsync(Orders, Then.AddHours(1), Run, Ct));

        var held = await RowAsync(Orders);

        Assert.True(held.Held);
        Assert.False(held.Stopped);
        Assert.Equal(HoldReason.Restart, held.HeldFor);
        Assert.Empty(await _agents.OwedAsync(Run, Ct));
        Assert.Equal(0, await _agents.ClearOwedAsync(Orders, Run, Ct));

        Assert.Equal([Orders], await _agents.OwedAsync(NextRun, Ct));
        Assert.Equal(1, await _agents.ClearOwedAsync(Orders, NextRun, Ct));
        Assert.False((await RowAsync(Orders)).Held);
    }

    [Fact]
    public async Task A_restart_neither_takes_the_persons_stop_over_nor_lifts_it()
    {
        _ = await _agents.StopAsync(Orders, Then, Ct);

        Assert.Equal(0, await _agents.HoldForRestartAsync(Orders, Then.AddHours(1), Run, Ct));
        Assert.Equal(0, await _agents.LiftAsync(Orders, HoldReason.Restart, Ct));

        var row = await RowAsync(Orders);

        Assert.True(row.Stopped);
        Assert.Equal(Then, row.HeldUtc);
    }

    [Fact]
    public async Task A_stop_takes_a_restarts_hold_over_and_the_next_run_does_not_end_it()
    {
        _ = await _agents.HoldForRestartAsync(Orders, Then, Run, Ct);

        Assert.Equal(1, await _agents.StopAsync(Orders, Then.AddHours(1), Ct));
        Assert.Empty(await _agents.OwedAsync(NextRun, Ct));
        Assert.True((await RowAsync(Orders)).Stopped);
    }

    [Fact]
    public async Task A_hold_made_over_one_that_is_over_is_not_taken_for_its_debt()
    {
        _ = await _agents.HoldForRestartAsync(Orders, Then, Run, Ct);
        _ = await _agents.StopAsync(Billing, Then, Ct);
        _ = await _agents.LiftAsync(Billing, HoldReason.Person, Ct);

        Assert.Equal(1, await _agents.HoldForRestartAsync(Orders, Then.AddHours(1), NextRun, Ct));
        Assert.Equal(1, await _agents.StopAsync(Billing, Then.AddHours(1), Ct));

        Assert.Empty(await _agents.OwedAsync(NextRun, Ct));
        Assert.Equal(0, await _agents.ClearOwedAsync(Orders, NextRun, Ct));
        Assert.Equal(0, await _agents.ClearOwedAsync(Billing, NextRun, Ct));
        Assert.Equal(Then.AddHours(1), (await RowAsync(Orders)).HeldUtc);
        Assert.True((await RowAsync(Billing)).Stopped);
    }
}
