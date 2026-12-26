using Dapper;
using Microsoft.Data.Sqlite;
using Parley.Core;
using Xunit;

namespace Parley.Store.Tests;

/// <summary>
/// That a project's coordinator and its roadmap checks are held by storage (SPEC.md §5.7, §9.2, migration 012).
/// </summary>
/// <remarks>
/// Each constraint is reached by a raw statement that skips the repository, because a constraint the repository's own
/// checks happen to satisfy proves nothing about the next writer.
/// </remarks>
[Integration]
public sealed class ProjectCoordinatorSchemaTests : IDisposable
{
    private static readonly DateTimeOffset Then = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;

    public ProjectCoordinatorSchemaTests()
    {
        _connection = ParleyDatabase.OpenInMemory();

        Execute("""
            INSERT INTO nodes (machine, connected, first_seen_utc)
            VALUES ('test', 1, '2026-01-01T00:00:00+00:00') ON CONFLICT DO NOTHING;
            INSERT INTO agents (name, adapter, tier, status) VALUES
                ('orders@test','test','full','active'),
                ('billing@test','test','full','active'),
                ('human-user@test','parley-console','full','active'),
                ('parley-facilitator@test','parley-facilitator','full','active');
            INSERT INTO conversations (id, state, opened_utc) VALUES ('roadmap-1-check-1', 'OPEN', '2026-12-03T12:00:00Z');
            INSERT INTO roadmaps (id, number, title, origin, created_utc, updated_utc)
            VALUES (1, 1, 'Release', 'proposed', '2026-12-03T12:00:00Z', '2026-12-03T12:00:00Z');
            """);
    }

    public void Dispose() => _connection.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private void Execute(string sql)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        _ = command.ExecuteNonQuery();
    }

    private long Count(string sql) => _connection.ExecuteScalar<long>(sql);

    private long Ask(string requester, string receiver, string state = "OPEN")
    {
        var pair = string.CompareOrdinal(requester, receiver) < 0
            ? requester + (char)31 + receiver
            : receiver + (char)31 + requester;

        return _connection.ExecuteScalar<long>(
            """
            INSERT INTO exchanges (pair_key, requester, receiver, owed_by, state, uncollected_flag_ms, stalled_flag_ms,
                                   opened_utc, closed_utc, outcome, request_hash, conversation_id)
            VALUES (@Pair, @Requester, @Receiver, @Receiver, @State, 1000, 1000, '2026-12-03T12:00:00Z',
                    CASE WHEN @State = 'CLOSED' THEN '2026-12-03T12:01:00Z' END,
                    CASE WHEN @State = 'CLOSED' THEN 'closed' END,
                    'h' || abs(random()), 'roadmap-1-check-1')
            RETURNING id;
            """,
            new { Pair = pair, Requester = requester, Receiver = receiver, State = state });
    }

    [Theory]
    [InlineData("human-user@test")]
    [InlineData("parley-facilitator@test")]
    public void Storage_refuses_the_person_or_Parley_as_coordinator(string agent)
    {
        Assert.Throws<SqliteException>(() =>
            Execute($"INSERT INTO coordinator (id, agent, named_utc) VALUES (1, '{agent}', '2026-12-03T12:00:00Z');"));

        Execute("INSERT INTO coordinator (id, agent, named_utc) VALUES (1, 'orders@test', '2026-12-03T12:00:00Z');");

        Assert.Throws<SqliteException>(() => Execute($"UPDATE coordinator SET agent = '{agent}';"));
        Assert.Equal("orders@test", _connection.ExecuteScalar<string>("SELECT agent FROM coordinator;"));
    }

    [Fact]
    public void Storage_refuses_a_retired_agent_as_coordinator()
    {
        Execute("UPDATE agents SET status = 'retired' WHERE name = 'orders@test';");

        Assert.Throws<SqliteException>(() =>
            Execute("INSERT INTO coordinator (id, agent, named_utc) VALUES (1, 'orders@test', '2026-12-03T12:00:00Z');"));
    }

    [Fact]
    public void Storage_holds_one_coordinator_at_most()
    {
        Execute("INSERT INTO coordinator (id, agent, named_utc) VALUES (1, 'orders@test', '2026-12-03T12:00:00Z');");

        Assert.Throws<SqliteException>(() =>
            Execute("INSERT INTO coordinator (id, agent, named_utc) VALUES (2, 'billing@test', '2026-12-03T12:00:00Z');"));
        Assert.Throws<SqliteException>(() =>
            Execute("INSERT INTO coordinator (id, agent, named_utc) VALUES (1, 'billing@test', '2026-12-03T12:00:00Z');"));
    }

    [Fact]
    public void Retiring_the_coordinator_clears_it_and_reinstating_does_not_restore_it()
    {
        Execute("INSERT INTO coordinator (id, agent, named_utc) VALUES (1, 'orders@test', '2026-12-03T12:00:00Z');");

        Execute("UPDATE agents SET status = 'retired' WHERE name = 'orders@test';");
        Assert.Equal(0, Count("SELECT count(*) FROM coordinator;"));

        Execute("UPDATE agents SET status = 'active' WHERE name = 'orders@test';");
        Assert.Equal(0, Count("SELECT count(*) FROM coordinator;"));
    }

    [Fact]
    public async Task Purging_the_coordinator_takes_the_row()
    {
        Execute("INSERT INTO coordinator (id, agent, named_utc) VALUES (1, 'orders@test', '2026-12-03T12:00:00Z');");

        _ = await new AgentRepository(_connection).PurgeAsync(AgentName.Create("orders@test"), Then, cancellationToken: Ct);

        Assert.Equal(0, Count("SELECT count(*) FROM coordinator;"));
    }

    [Fact]
    public async Task Renaming_the_coordinator_keeps_it_coordinator()
    {
        Execute("INSERT INTO coordinator (id, agent, named_utc) VALUES (1, 'orders@test', '2026-12-03T12:00:00Z');");

        Assert.True(await new AgentRepository(_connection).RenameAsync(
            AgentName.Create("orders@test"), AgentName.Create("shop@test"), cancellationToken: Ct));

        Assert.Equal("shop@test", _connection.ExecuteScalar<string>("SELECT agent FROM coordinator;"));
    }

    [Fact]
    public async Task The_repository_says_why_it_refuses_and_replaces_one_with_another()
    {
        var coordinators = new CoordinatorRepository(_connection);

        Assert.Equal(CoordinatorRefusal.Person, await coordinators.SetAsync(AgentName.Create("human-user@test"), Then, cancellationToken: Ct));
        Assert.Equal(CoordinatorRefusal.Facilitator, await coordinators.SetAsync(AgentName.Create("parley-facilitator@test"), Then, cancellationToken: Ct));
        Assert.Equal(CoordinatorRefusal.NotRegistered, await coordinators.SetAsync(AgentName.Create("nobody@test"), Then, cancellationToken: Ct));

        Assert.Equal(CoordinatorRefusal.None, await coordinators.SetAsync(AgentName.Create("orders@test"), Then, cancellationToken: Ct));
        Assert.Equal(CoordinatorRefusal.None, await coordinators.SetAsync(AgentName.Create("billing@test"), Then, cancellationToken: Ct));
        Assert.Equal(AgentName.Create("billing@test"), await coordinators.GetAsync(cancellationToken: Ct));

        Assert.True(await coordinators.ClearAsync(cancellationToken: Ct));
        Assert.Null(await coordinators.GetAsync(cancellationToken: Ct));
        Assert.False(await coordinators.ClearAsync(cancellationToken: Ct));
    }

    [Fact]
    public void Storage_merges_a_check_once()
    {
        Execute("""
            INSERT INTO roadmap_checks (conversation_id, roadmap_id, merge, opening, created_utc)
            VALUES ('roadmap-1-check-1', 1, 1, 'Merge these.', '2026-12-03T12:00:00Z');
            UPDATE roadmap_checks SET merged_exchange = 7;
            """);

        Assert.Throws<SqliteException>(() => Execute("UPDATE roadmap_checks SET merged_exchange = 8;"));
        Assert.Throws<SqliteException>(() => Execute("UPDATE roadmap_checks SET merged_exchange = NULL;"));
        Assert.Equal(7, Count("SELECT merged_exchange FROM roadmap_checks;"));
    }

    [Fact]
    public void Storage_keeps_what_the_person_sent()
    {
        Execute("""
            INSERT INTO roadmap_checks (conversation_id, roadmap_id, merge, opening, created_utc)
            VALUES ('roadmap-1-check-1', 1, 1, 'Merge these.', '2026-12-03T12:00:00Z');
            """);

        Assert.Throws<SqliteException>(() => Execute("UPDATE roadmap_checks SET opening = 'Do something else.';"));
        Assert.Throws<SqliteException>(() => Execute("UPDATE roadmap_checks SET merge = 0, opening = NULL;"));
    }

    [Theory]
    [InlineData(1, "NULL")]
    [InlineData(0, "'words'")]
    public void Storage_holds_the_merge_and_its_words_together(int merge, string opening)
    {
        Assert.Throws<SqliteException>(() => Execute($"""
            INSERT INTO roadmap_checks (conversation_id, roadmap_id, merge, opening, created_utc)
            VALUES ('roadmap-1-check-1', 1, {merge}, {opening}, '2026-12-03T12:00:00Z');
            """));
    }

    [Fact]
    public void Storage_refuses_a_problem_that_is_not_one_of_its_words()
    {
        Assert.Throws<SqliteException>(() => Execute("""
            INSERT INTO roadmap_checks (conversation_id, roadmap_id, merge, opening, merge_problem, created_utc)
            VALUES ('roadmap-1-check-1', 1, 1, 'Merge these.', 'other', '2026-12-03T12:00:00Z');
            """));
    }

    [Fact]
    public void Storage_asks_only_with_the_persons_Requests()
    {
        Execute("""
            INSERT INTO roadmap_checks (conversation_id, roadmap_id, merge, opening, created_utc)
            VALUES ('roadmap-1-check-1', 1, 1, 'Merge these.', '2026-12-03T12:00:00Z');
            """);

        var agents = Ask("orders@test", "billing@test");
        var persons = Ask("human-user@test", "billing@test");

        Assert.Throws<SqliteException>(() =>
            Execute($"INSERT INTO roadmap_check_asked (exchange_id, conversation_id) VALUES ({agents}, 'roadmap-1-check-1');"));

        Execute($"INSERT INTO roadmap_check_asked (exchange_id, conversation_id) VALUES ({persons}, 'roadmap-1-check-1');");
        Assert.Equal(1, Count("SELECT count(*) FROM roadmap_check_asked;"));
    }

    [Fact]
    public async Task A_check_records_the_persons_Requests_and_waits_on_the_open_ones_of_active_agents()
    {
        var checks = new RoadmapCheckRepository(_connection);
        var person = AgentName.Create("human-user@test");

        _ = Ask("human-user@test", "orders@test");
        _ = Ask("human-user@test", "billing@test", "CLOSED");
        _ = Ask("orders@test", "billing@test");

        using (var transaction = _connection.BeginTransaction())
        {
            Assert.Equal(CheckRecordRefusal.Opening, await checks.RecordAsync("roadmap-1-check-1", 1, true, null, person, Then, transaction, Ct));
            Assert.Equal(CheckRecordRefusal.NoSuchRoadmap, await checks.RecordAsync("roadmap-1-check-1", 9, true, "Merge.", person, Then, transaction, Ct));
            Assert.Equal(CheckRecordRefusal.None, await checks.RecordAsync("roadmap-1-check-1", 1, true, "Merge.", person, Then, transaction, Ct));
            Assert.Equal(CheckRecordRefusal.AlreadyRecorded, await checks.RecordAsync("roadmap-1-check-1", 1, true, "Merge.", person, Then, transaction, Ct));

            Assert.Empty(await checks.DueAsync(null, transaction, Ct));
            transaction.Commit();
        }

        var check = await checks.GetAsync("roadmap-1-check-1", cancellationToken: Ct);

        Assert.NotNull(check);
        Assert.Equal(["billing@test", "orders@test"], check!.Asked.Select(a => a.Value));
        Assert.Equal(["orders@test"], check.WaitingOn.Select(a => a.Value));
        Assert.False(check.Due);

        // Retiring the agent waited on ends the wait, as closing its Request would.
        Execute("UPDATE agents SET status = 'retired' WHERE name = 'orders@test';");

        using var then = _connection.BeginTransaction();

        Assert.Equal(["roadmap-1-check-1"], await checks.DueAsync(null, then, Ct));
        Assert.True((await checks.GetAsync("roadmap-1-check-1", then, Ct))!.Due);
    }

    [Fact]
    public async Task A_destroyed_conversation_takes_its_check()
    {
        var checks = new RoadmapCheckRepository(_connection);
        _ = Ask("human-user@test", "orders@test");

        using (var transaction = _connection.BeginTransaction())
        {
            _ = await checks.RecordAsync("roadmap-1-check-1", 1, false, null, AgentName.Create("human-user@test"), Then, transaction, Ct);
            transaction.Commit();
        }

        _ = await new AgentRepository(_connection).PurgeAsync(AgentName.Create("orders@test"), Then, cancellationToken: Ct);

        Assert.Equal(0, Count("SELECT count(*) FROM roadmap_checks;"));
        Assert.Equal(0, Count("SELECT count(*) FROM roadmap_check_asked;"));
    }

    [Fact]
    public void A_schema_eleven_store_upgrades_and_keeps_every_row()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("parley-coordinator-migration").FullName, "parley.db");

        using var connection = ParleyDatabase.Open(path);
        SchemaMigrator.Migrate(connection);

        connection.Execute("ALTER TABLE agents DROP COLUMN folder_missing_path; ALTER TABLE agents DROP COLUMN folder_missing_utc; ALTER TABLE agents DROP COLUMN held_run; ALTER TABLE agents DROP COLUMN held_for; ALTER TABLE agents DROP COLUMN held_utc; ALTER TABLE agents ADD COLUMN frozen_utc TEXT; ALTER TABLE agents ADD COLUMN frozen_run TEXT; ALTER TABLE agents ADD COLUMN keep_frozen INTEGER NOT NULL DEFAULT 0; ALTER TABLE agents DROP COLUMN moving_from;ALTER TABLE agents DROP COLUMN moving_utc; DROP TRIGGER tr_a_deleted_roadmap_is_not_reused; DROP TABLE deleted_roadmaps; ALTER TABLE roadmaps DROP COLUMN archived_utc; DROP TABLE roadmap_check_asked; DROP TABLE roadmap_checks; DROP TRIGGER tr_a_retired_agent_coordinates_nothing; DROP TABLE coordinator; DROP TRIGGER tr_a_closed_exchange_holds_no_steps; DROP TABLE held_steps; DROP TABLE step_notes; PRAGMA user_version = 11;");
        connection.Execute("INSERT INTO conversations (id, state, opened_utc) VALUES ('kept', 'OPEN', '2026-12-03T09:00:00Z');");

        Assert.Equal(SchemaMigrator.LatestVersion - 11, SchemaMigrator.Migrate(connection));
        Assert.Equal(SchemaMigrator.LatestVersion, SchemaMigrator.GetUserVersion(connection));
        Assert.Equal(1, connection.ExecuteScalar<long>("SELECT COUNT(*) FROM conversations WHERE id = 'kept';"));
        Assert.Empty(StoreShape.Problems(connection));
    }
}
