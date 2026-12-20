using Microsoft.Data.Sqlite;
using Parley.Core;
using Xunit;

namespace Parley.Store.Tests;

/// <summary>When a folder was first found missing, and a move with the freeze it makes, as storage keeps them (SPEC.md §14).</summary>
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
    public async Task A_move_freezes_the_agent_through_a_start_of_the_broker_and_its_end_lifts_that()
    {
        Assert.Equal(new StoredMove(Orders, Then, Folder), await _folders.BeginAsync(Orders, Folder, Then, Run, Ct));
        Assert.Null(await _folders.BeginAsync(Orders, "D:/elsewhere", Then.AddDays(1), Run, Ct));

        Assert.True((await RowAsync()).KeepFrozen);
        Assert.Empty(await _agents.LapsedAsync(NextRun, Ct));
        Assert.Equal(new StoredMove(Orders, Then, Folder), Assert.Single(await _folders.AllAsync(Ct)));

        Assert.Equal((true, false), await _folders.EndAsync(Orders, NextRun, Ct));
        Assert.Empty(await _folders.AllAsync(Ct));
        Assert.Equal((false, false), await _folders.EndAsync(Orders, NextRun, Ct));

        // No freeze any more: a lapse, in this run as in the next, until the start it owes has been asked for.
        Assert.Equal([Orders], await _agents.LapsedAsync(NextRun, Ct));
        Assert.Equal([Orders], await _agents.LapsedAsync("33333333-3333-3333-3333-333333333333", Ct));
        Assert.Equal(1, await _agents.ClearLapseAsync(Orders, NextRun, Ct));
        Assert.False((await RowAsync()).Frozen);
    }

    [Fact]
    public async Task A_move_or_a_freeze_made_after_one_that_ended_is_not_taken_for_its_lapse()
    {
        _ = await _folders.BeginAsync(Orders, Folder, Then, Run, Ct);
        _ = await _folders.EndAsync(Orders, Run, Ct);

        Assert.False((await _folders.BeginAsync(Orders, Folder, Then.AddDays(1), Run, Ct))?.StaysFrozen);
        Assert.Equal(0, await _agents.ClearLapseAsync(Orders, Run, Ct));
        Assert.Equal((true, false), await _folders.EndAsync(Orders, Run, Ct));

        Assert.Equal(1, await _agents.FreezeAsync(Orders, Then.AddDays(2), Run, cancellationToken: Ct));
        Assert.Equal(0, await _agents.ClearLapseAsync(Orders, Run, Ct));
        Assert.Equal(Then.AddDays(2), (await RowAsync()).FrozenUtc);
    }

    [Theory]
    [InlineData(false, Run)]
    [InlineData(false, NextRun)] // one they did not ask to keep is put off until the start after the move, as they were told
    [InlineData(true, NextRun)]
    public async Task A_freeze_the_person_had_made_before_is_not_the_moves(bool kept, string endedUnder)
    {
        _ = await _agents.FreezeAsync(Orders, Then.AddDays(-1), Run, kept, Ct);

        // Answered by the write itself: a second read could be given up on, with the move written and the broker never told of it.
        Assert.True((await _folders.BeginAsync(Orders, Folder, Then, Run, Ct))?.StaysFrozen);

        Assert.Equal(kept, (await RowAsync()).KeepFrozen);
        Assert.Equal(Then.AddDays(-1), (await RowAsync()).FrozenUtc);

        // Not lapsed while the move stands, whoever made it: the agent would start in a folder being moved.
        Assert.Empty(await _agents.LapsedAsync(NextRun, Ct));

        // Known while it stands, so nobody is told that the agent works again when it does not.
        Assert.True(Assert.Single(await _folders.AllAsync(Ct)).StaysFrozen);
        Assert.Equal((true, true), await _folders.EndAsync(Orders, endedUnder, Ct));
        Assert.True((await RowAsync()).Frozen);
        Assert.Empty(await _agents.LapsedAsync(endedUnder, Ct));
        Assert.Equal(kept ? 0 : 1, (await _agents.LapsedAsync("33333333-3333-3333-3333-333333333333", Ct)).Count);
    }

    [Fact]
    public async Task Unfreezing_cancels_the_move()
    {
        _ = await _folders.BeginAsync(Orders, Folder, Then, Run, Ct);

        Assert.Equal(1, await _agents.UnfreezeAsync(Orders, Ct));
        Assert.Empty(await _folders.AllAsync(Ct));
    }

    [Fact]
    public async Task A_retired_agent_is_not_moved()
    {
        _ = await _agents.RetireAsync(Orders, Ct);

        Assert.Null(await _folders.BeginAsync(Orders, Folder, Then, Run, Ct));
    }

    [Fact]
    public async Task A_rename_carries_both()
    {
        _ = await _folders.MissingAsync(Orders, Folder, Then, Ct);
        _ = await _folders.BeginAsync(Orders, Folder, Then, Run, Ct);

        var renamed = AgentName.Create("shipping@test");
        _ = await _agents.RenameAsync(Orders, renamed, cancellationToken: Ct);

        Assert.Equal(renamed, Assert.Single(await _folders.AllAsync(Ct)).Agent);
        Assert.Equal(Then, await _folders.MissingAsync(renamed, Folder, Then.AddDays(2), Ct));
    }
}
