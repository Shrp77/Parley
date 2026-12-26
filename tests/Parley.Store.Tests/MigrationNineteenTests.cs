using Dapper;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Parley.Store.Tests;

/// <summary>
/// Migration 019 puts why an agent is held in one column (SPEC.md §14). Every way that the old columns could stand together
/// in a schema 18 store must come out as what the person was told: a frozen agent is stopped, a move holds what it held.
/// </summary>
[Integration]
public sealed class MigrationNineteenTests : IDisposable
{
    private const string At = "2026-12-20T09:00:00.000Z";
    private const string Run = "11111111-1111-1111-1111-111111111111";

    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public MigrationNineteenTests()
    {
        _connection.Open();
        SchemaMigrator.Configure(_connection);
        RunUpTo(_connection, 18);
    }

    public void Dispose() => _connection.Dispose();

    [Theory]
    [InlineData(null, null, 0, null, null)] // not frozen
    [InlineData(At, Run, 0, null, "person")] // frozen until the next start, whether or not that start has come
    [InlineData(At, Run, 1, null, "person")] // kept frozen
    [InlineData(At, null, 1, null, "person")]
    [InlineData(At, null, 0, null, "owed")] // a move ended, and the start it owes was not asked for
    [InlineData(At, Run, 1, 1, "move")] // the move's own
    [InlineData(At, Run, 1, 0, "person")] // moved while kept frozen
    [InlineData(At, Run, 0, 0, "person")] // moved while frozen
    public void Each_way_an_agent_could_be_frozen_becomes_one_reason(
        string? frozen, string? run, int keep, int? movingFroze, string? expected)
    {
        _connection.Execute(
            """
            INSERT INTO agents (name, adapter, tier, status, owns, frozen_utc, frozen_run, keep_frozen, moving_utc, moving_from, moving_froze)
            VALUES ('orders@test', 'claude-code', 'full', 'active', 'Orders', @frozen, @run, @keep, @moving, @from, @movingFroze);
            """,
            new { frozen, run, keep, movingFroze, moving = movingFroze is null ? null : At, from = movingFroze is null ? null : "C:/src/orders" });

        Assert.Equal(SchemaMigrator.LatestVersion - 18, SchemaMigrator.Migrate(_connection));

        var row = _connection.QuerySingle<(string? Utc, string? For, string? Run, string? Moving, string? From, string Owns)>(
            "SELECT held_utc, held_for, held_run, moving_utc, moving_from, owns FROM agents;");

        Assert.Equal(
            (frozen, expected, (string?)null, movingFroze is null ? null : At, movingFroze is null ? null : "C:/src/orders", "Orders"),
            (row.Utc, row.For, row.Run, row.Moving, row.From, row.Owns));
        Assert.Empty(StoreShape.Problems(_connection));
    }

    [Theory]
    [InlineData("held_for = 'person'")] // no instant
    [InlineData("held_utc = '2026-12-20T09:00:00.000Z'")] // no reason
    [InlineData("held_utc = 'yesterday', held_for = 'person'")]
    [InlineData("held_utc = '2026-12-20T09:00:00.000Z', held_for = 'frozen'")]
    [InlineData("held_utc = '2026-12-20T09:00:00.000Z', held_for = 'move'")] // no move stands
    [InlineData("held_utc = '2026-12-20T09:00:00.000Z', held_for = 'restart'")] // under no run
    [InlineData("held_utc = '2026-12-20T09:00:00.000Z', held_for = 'restart', held_run = 'short'")]
    [InlineData("held_utc = '2026-12-20T09:00:00.000Z', held_for = 'person', held_run = '11111111-1111-1111-1111-111111111111'")]
    public void Storage_refuses_a_hold_that_says_nothing_whole(string set)
    {
        SchemaMigrator.Migrate(_connection);
        _connection.Execute("INSERT INTO agents (name, adapter, tier, status) VALUES ('orders@test', 'claude-code', 'full', 'active');");

        var refused = Assert.Throws<SqliteException>(() => _connection.Execute($"UPDATE agents SET {set};"));

        Assert.Contains("CHECK", refused.Message, StringComparison.Ordinal);
    }

    private static void RunUpTo(SqliteConnection connection, int version)
    {
        var assembly = typeof(SchemaMigrator).Assembly;

        foreach (var name in assembly.GetManifestResourceNames()
                     .Where(n => n.EndsWith(".sql", StringComparison.Ordinal))
                     .OrderBy(n => n, StringComparer.Ordinal)
                     .Take(version))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            connection.Execute(reader.ReadToEnd());
        }

        connection.Execute(FormattableString.Invariant($"PRAGMA user_version = {version};"));
    }
}
