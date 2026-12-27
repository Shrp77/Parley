using Microsoft.Data.Sqlite;
using Parley.Core;
using Xunit;

namespace Parley.Store.Tests;

/// <summary>When a folder was first found missing, and a move with the hold it makes, as storage keeps them (SPEC.md §14).</summary>
[Unit]
public sealed class MovedFolderTests : IDisposable
{
    private const string Run = "11111111-1111-1111-1111-111111111111";
    private const string NextRun = "22222222-2222-2222-2222-222222222222";
    private const string Folder = "C:/src/orders";

    private static readonly DateTimeOffset Then = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly AgentName Orders = AgentName.Create("orders@test");

    private readonly SqliteConnection _connection = ParleyDatabase.OpenInMemory();
    private readonly AgentRepository _agents;
    private readonly MovedFolderRepository _folders;

    public MovedFolderTests()
    {
        _agents = new AgentRepository(_connection);
        _folders = new MovedFolderRepository(_connection);
        _agents.UpsertAsync(new AgentRecord(Orders, "mcp", AgentTier.Pull, Folder, null, null, false, AgentStatus.Active), Ct).GetAwaiter().GetResult();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _connection.Dispose();

    private async Task<AgentRecord> RowAsync() => (await _agents.GetAllAsync(Ct)).Single(row => row.Name == Orders);

    [Fact]
    public async Task The_first_time_a_folder_was_missing_is_kept_until_it_is_found_or_another_is_looked_for()
    {
        Assert.Equal(Then, await _folders.MissingAsync(Orders, Folder, Then, Ct));
        Assert.Equal(Then, await _folders.MissingAsync(Orders, Folder, Then.AddDays(20), Ct));
        Assert.Equal(Then.AddDays(21), await _folders.MissingAsync(Orders, "D:/work/orders", Then.AddDays(21), Ct));

        Assert.Equal(1, await _folders.FoundAsync(Orders, Ct));
        Assert.Equal(Then.AddDays(30), await _folders.MissingAsync(Orders, Folder, Then.AddDays(30), Ct));
        Assert.Null(await _folders.MissingAsync(AgentName.Create("nobody@test"), Folder, Then, Ct));
    }

    [Fact]
    public async Task A_move_holds_the_agent_through_a_start_of_the_broker_and_its_end_lifts_that()
    {
        Assert.Equal(new StoredMove(Orders, Then, Folder), await _folders.BeginAsync(Orders, Folder, Then, Ct));
        Assert.Null(await _folders.BeginAsync(Orders, "D:/elsewhere", Then.AddDays(1), Ct));

        Assert.Equal(HoldReason.Move, (await RowAsync()).HeldFor);
        Assert.Empty(await _agents.OwedAsync(NextRun, Ct));
        Assert.Equal(new StoredMove(Orders, Then, Folder), Assert.Single(await _folders.AllAsync(Ct)));

        Assert.Equal((true, false), await _folders.EndAsync(Orders, Ct));
        Assert.Empty(await _folders.AllAsync(Ct));
        Assert.Equal((false, false), await _folders.EndAsync(Orders, Ct));

        // No hold any more: only owed, in this run as in the next, until the start it owes has been asked for.
        Assert.Equal([Orders], await _agents.OwedAsync(NextRun, Ct));
        Assert.Equal([Orders], await _agents.OwedAsync("33333333-3333-3333-3333-333333333333", Ct));
        Assert.Equal(1, await _agents.ClearOwedAsync(Orders, NextRun, Ct));
        Assert.False((await RowAsync()).Held);
    }

    [Fact]
    public async Task A_move_or_a_stop_made_after_one_that_ended_is_not_taken_for_the_start_it_owes()
    {
        _ = await _folders.BeginAsync(Orders, Folder, Then, Ct);
        _ = await _folders.EndAsync(Orders, Ct);

        Assert.False((await _folders.BeginAsync(Orders, Folder, Then.AddDays(1), Ct))?.StaysStopped);
        Assert.Equal(0, await _agents.ClearOwedAsync(Orders, Run, Ct));
        Assert.Equal((true, false), await _folders.EndAsync(Orders, Ct));

        Assert.Equal(1, await _agents.StopAsync(Orders, Then.AddDays(2), Ct));
        Assert.Equal(0, await _agents.ClearOwedAsync(Orders, Run, Ct));
        Assert.Equal(Then.AddDays(2), (await RowAsync()).HeldUtc);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_stop_by_the_person_before_or_during_the_move_is_not_the_moves(bool during)
    {
        if (!during)
        {
            _ = await _agents.StopAsync(Orders, Then.AddDays(-1), Ct);
        }

        // Answered by the write itself: a second read could be given up on, with the move written and the broker never told of it.
        Assert.Equal(!during, (await _folders.BeginAsync(Orders, Folder, Then, Ct))?.StaysStopped);

        if (during)
        {
            Assert.Equal(1, await _agents.StopAsync(Orders, Then.AddDays(-1), Ct));
        }

        Assert.Equal(Then.AddDays(-1), (await RowAsync()).HeldUtc);

        // Known while it stands, so nobody is told that the agent works again when it does not.
        Assert.True(Assert.Single(await _folders.AllAsync(Ct)).StaysStopped);
        Assert.Equal((true, true), await _folders.EndAsync(Orders, Ct));
        Assert.True((await RowAsync()).Stopped);
        Assert.Empty(await _agents.OwedAsync(NextRun, Ct));
    }

    [Fact]
    public async Task A_stop_lifted_during_a_move_leaves_the_moves_own_hold()
    {
        _ = await _agents.StopAsync(Orders, Then.AddDays(-1), Ct);
        _ = await _folders.BeginAsync(Orders, Folder, Then, Ct);

        Assert.Equal(1, await _agents.LiftAsync(Orders, HoldReason.Person, Ct));
        Assert.Equal(HoldReason.Move, (await RowAsync()).HeldFor);
        Assert.False(Assert.Single(await _folders.AllAsync(Ct)).StaysStopped);

        // The move's end alone ends the move's hold.
        Assert.Equal(0, await _agents.LiftAsync(Orders, HoldReason.Move, Ct));
        Assert.Equal((true, false), await _folders.EndAsync(Orders, Ct));
    }

    [Fact]
    public async Task A_move_takes_a_safe_restarts_hold_over_and_the_next_run_does_not_end_it()
    {
        _ = await _agents.HoldForRestartAsync(Orders, Then.AddMinutes(-1), Run, Ct);

        Assert.False((await _folders.BeginAsync(Orders, Folder, Then, Ct))?.StaysStopped);
        Assert.Equal(0, await _agents.LiftAsync(Orders, HoldReason.Restart, Ct));
        Assert.Empty(await _agents.OwedAsync(NextRun, Ct));
        Assert.Equal(HoldReason.Move, (await RowAsync()).HeldFor);
    }

    [Fact]
    public async Task A_retired_agent_is_not_moved()
    {
        _ = await _agents.RetireAsync(Orders, Ct);

        Assert.Null(await _folders.BeginAsync(Orders, Folder, Then, Ct));
    }

    [Fact]
    public async Task A_rename_carries_both()
    {
        _ = await _folders.MissingAsync(Orders, Folder, Then, Ct);
        _ = await _folders.BeginAsync(Orders, Folder, Then, Ct);

        var renamed = AgentName.Create("shipping@test");
        _ = await _agents.RenameAsync(Orders, renamed, cancellationToken: Ct);

        Assert.Equal(renamed, Assert.Single(await _folders.AllAsync(Ct)).Agent);
        Assert.Equal(Then, await _folders.MissingAsync(renamed, Folder, Then.AddDays(2), Ct));
    }
}
