using Dapper;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Parley.Store.Tests;

/// <summary>
/// Migration 017 lets an exchange close <c>withdrawn</c> (SPEC.md §5.6). A CHECK cannot be altered, so it rebuilds
/// <c>exchanges</c>, which other tables reference by key: every row and id must survive, with every outcome a schema 16
/// store holds, and no child row may be lost to a cascade or left pointing at nothing.
/// </summary>
[Integration]
public sealed class MigrationSeventeenTests : IDisposable
{
    private const string At = "2026-12-01T09:00:00.0000000+00:00";
    private const string Later = "2026-12-01T09:05:00.0000000+00:00";

    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public MigrationSeventeenTests()
    {
        _connection.Open();
        SchemaMigrator.Configure(_connection);
        RunUpTo(_connection, 16);
        _connection.Execute(Fixture);
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public void The_upgrade_keeps_every_exchange_and_everything_that_names_one()
    {
        var before = Snapshot();

        Assert.Equal(SchemaMigrator.LatestVersion - 16, SchemaMigrator.Migrate(_connection));

        Assert.Equal(SchemaMigrator.LatestVersion, SchemaMigrator.GetUserVersion(_connection));
        Assert.Equal(before, Snapshot());
        Assert.Equal(0L, _connection.ExecuteScalar<long>("SELECT count(*) FROM pragma_foreign_key_check;"));
        Assert.Equal(1L, _connection.ExecuteScalar<long>("PRAGMA foreign_keys;"));
        Assert.Empty(StoreShape.Problems(_connection));
    }

    [Fact]
    public void The_store_upgraded_holds_an_exchange_of_every_outcome_there_was()
    {
        // What the first test compares is only worth as much as what the fixture holds.
        Assert.Equal(
            ["accepted", "blocked", "closed", "complete", "settled"],
            _connection.Query<string>("SELECT DISTINCT outcome FROM exchanges WHERE outcome IS NOT NULL ORDER BY outcome;"));
    }

    [Fact]
    public void An_id_a_purge_removed_is_not_given_again_after_the_upgrade()
    {
        // The counter is past every surviving id, as after a purge of the newest exchanges.
        _connection.Execute("UPDATE sqlite_sequence SET seq = 500 WHERE name = 'exchanges';");

        SchemaMigrator.Migrate(_connection);

        Assert.Equal(500L, _connection.ExecuteScalar<long>("SELECT seq FROM sqlite_sequence WHERE name = 'exchanges';"));
        Assert.Equal(
            0L,
            _connection.ExecuteScalar<long>("SELECT count(*) FROM sqlite_sequence WHERE name GLOB 'exchanges_*';"));
    }

    [Fact]
    public void After_the_upgrade_an_exchange_may_close_withdrawn()
    {
        SchemaMigrator.Migrate(_connection);

        // Exchange 1: orders asked the person, who has not replied, and orders wrote why it no longer matters.
        _connection.Execute(
            """
            INSERT INTO messages (exchange_id, type, from_agent, to_agent, responder_model, payload_json, content_hash,
                                  conversation_id, created_utc)
            VALUES (1, 'clarify', 'orders@test', 'human-user@test', 'claude-opus-5', '{"text":"it is merged"}',
                    printf('%064d', 901), 'work', @Later);
            UPDATE exchanges SET state = 'CLOSED', closed_utc = @Later, outcome = 'withdrawn' WHERE id = 1;
            """,
            new { Later });

        Assert.Equal("withdrawn", _connection.ExecuteScalar<string>("SELECT outcome FROM exchanges WHERE id = 1;"));
    }

    [Fact]
    public void A_store_with_a_row_pointing_at_nothing_is_left_at_sixteen_with_its_keys_checked_again()
    {
        // A message naming an exchange that does not exist, as a store edited by hand might hold. The check at the end of
        // the rebuild refuses the migration, after the table was dropped and renamed, and the store is left as it was.
        _connection.Execute("PRAGMA foreign_keys = OFF;");
        _connection.Execute(
            """
            INSERT INTO messages (exchange_id, type, from_agent, to_agent, responder_model, payload_json, content_hash,
                                  conversation_id, created_utc)
            VALUES (999, 'request', 'orders@test', 'billing@test', 'claude-opus-5', '{"ask":"lost"}',
                    printf('%064d', 999), 'work', @At);
            """,
            new { At });
        _connection.Execute("PRAGMA foreign_keys = ON;");
        var before = Snapshot();

        Assert.ThrowsAny<Exception>(() => SchemaMigrator.Migrate(_connection));

        Assert.Equal(16, SchemaMigrator.GetUserVersion(_connection));
        Assert.Equal(before, Snapshot());
        Assert.Equal(1L, _connection.ExecuteScalar<long>("PRAGMA foreign_keys;"));
        Assert.Equal(
            0L,
            _connection.ExecuteScalar<long>("SELECT count(*) FROM sqlite_schema WHERE name GLOB 'exchanges_*';"));
    }

    private string Snapshot()
    {
        string Rows(string sql) => string.Join(
            "\n",
            _connection.Query(sql).Select(row => string.Join(
                "|",
                ((IDictionary<string, object?>)row).Select(pair => $"{pair.Key}={pair.Value}"))));

        return string.Join(
            "\n--\n",
            Rows("SELECT * FROM exchanges ORDER BY id;"),
            Rows("SELECT * FROM messages ORDER BY id;"),
            Rows("SELECT * FROM result_items ORDER BY message_id, item;"),
            Rows("SELECT * FROM conversation_participants ORDER BY conversation_id, agent;"),
            Rows("SELECT * FROM conversation_cycles ORDER BY exchange_id;"),
            Rows("SELECT * FROM ownership_questions ORDER BY id;"),
            Rows("SELECT * FROM roadmap_checks ORDER BY conversation_id;"),
            Rows("SELECT * FROM roadmap_check_asked ORDER BY exchange_id;"),
            Rows("SELECT name, seq FROM sqlite_sequence ORDER BY name;"));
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

    // One of every kind of exchange a schema 16 store holds: open, complete, blocked, closed, settled, accepted and a
    // to-do, with the messages, result items and participants that name them.
    private const string Fixture =
        """
        INSERT INTO agents (name, adapter, tier, status) VALUES
          ('human-user@test', 'parley-console', 'pull', 'active'),
          ('orders@test', 'claude-code', 'full', 'active'),
          ('billing@test', 'claude-code', 'full', 'active'),
          ('parley-facilitator@test', 'parley-facilitator', 'pull', 'active');
        INSERT INTO conversations (id, state, opened_utc) VALUES ('work', 'OPEN', '2026-12-01T09:00:00.0000000+00:00');
        INSERT INTO conversation_participants (conversation_id, agent, joined_utc) VALUES
          ('work', 'orders@test', '2026-12-01T09:00:00.0000000+00:00'),
          ('work', 'billing@test', '2026-12-01T09:00:00.0000000+00:00');

        INSERT INTO exchanges (id, pair_key, requester, receiver, owed_by, state, request_group, uncollected_flag_ms,
                               stalled_flag_ms, opened_utc, delivered_utc, closed_utc, request_hash, outcome, settled_by,
                               conversation_id)
        VALUES
          (1, 'human-user@test' || char(31) || 'orders@test', 'orders@test', 'human-user@test', 'human-user@test',
           'OPEN', NULL, 1000, 2000, '2026-12-01T09:00:00.0000000+00:00', NULL, NULL, 'h1', NULL, NULL, 'work'),
          (2, 'billing@test' || char(31) || 'orders@test', 'orders@test', 'billing@test', 'billing@test',
           'CLOSED', NULL, 1000, 2000, '2026-12-01T09:00:00.0000000+00:00', '2026-12-01T09:01:00.0000000+00:00',
           '2026-12-01T09:02:00.0000000+00:00', 'h2', 'complete', NULL, 'work'),
          (3, 'billing@test' || char(31) || 'orders@test', 'billing@test', 'orders@test', 'orders@test',
           'CLOSED', NULL, 1000, 2000, '2026-12-01T09:00:00.0000000+00:00', NULL,
           '2026-12-01T09:03:00.0000000+00:00', 'h3', 'blocked', NULL, 'work'),
          (4, 'billing@test' || char(31) || 'orders@test', 'orders@test', 'billing@test', 'billing@test',
           'CLOSED', NULL, 1000, 2000, '2026-12-01T09:00:00.0000000+00:00', NULL,
           '2026-12-01T09:04:00.0000000+00:00', 'h4', 'closed', NULL, 'work'),
          (6, 'human-user@test' || char(31) || 'orders@test', 'human-user@test', 'orders@test', 'orders@test',
           'OPEN', NULL, 1000, 2000, '2026-12-01T09:00:00.0000000+00:00', NULL, NULL, 'h6', NULL, NULL, 'work'),
          (5, 'human-user@test' || char(31) || 'orders@test', 'orders@test', 'human-user@test', 'human-user@test',
           'CLOSED', NULL, 1000, 2000, '2026-12-01T09:00:00.0000000+00:00', NULL,
           '2026-12-01T09:05:00.0000000+00:00', 'h5', 'settled', 6, 'work'),
          (7, 'human-user@test' || char(31) || 'orders@test', 'orders@test', 'human-user@test', 'human-user@test',
           'OPEN', 'todo-2', 1000, 2000, '2026-12-01T09:00:00.0000000+00:00', NULL, NULL, 'h7', NULL, NULL, 'work'),
          (8, 'orders@test' || char(31) || 'parley-facilitator@test', 'parley-facilitator@test', 'orders@test', 'orders@test',
           'OPEN', NULL, 1000, 2000, '2026-12-01T09:00:00.0000000+00:00', NULL, NULL, 'h8', NULL, NULL, 'work'),
          (9, 'human-user@test' || char(31) || 'orders@test', 'orders@test', 'human-user@test', 'orders@test',
           'CLOSED', NULL, 1000, 2000, '2026-12-01T09:00:00.0000000+00:00', NULL,
           '2026-12-01T09:06:00.0000000+00:00', 'h9', 'accepted', NULL, 'work');

        INSERT INTO messages (id, exchange_id, type, from_agent, to_agent, responder_model, payload_json, content_hash,
                              conversation_id, created_utc)
        SELECT e.id, e.id, 'request', e.requester, e.receiver, 'claude-opus-5', json_object('ask', 'ask ' || e.id),
               printf('%064d', e.id), 'work', e.opened_utc
          FROM exchanges AS e;

        INSERT INTO messages (id, exchange_id, type, from_agent, to_agent, responder_model, payload_json, content_hash,
                              conversation_id, created_utc)
        VALUES (20, 2, 'result', 'billing@test', 'orders@test', 'claude-opus-5',
                '{"outcomes":[{"id":"request","outcome":"done","text":"ok"}]}', printf('%064d', 20), 'work',
                '2026-12-01T09:02:00.0000000+00:00'),
               (21, 9, 'clarify', 'orders@test', 'human-user@test', 'claude-opus-5', '{"text":"thanks"}',
                printf('%064d', 21), 'work', '2026-12-01T09:06:00.0000000+00:00');
        -- The result's items are written by the store's own trigger.

        -- Rows in other tables that point at exchanges, each behind a trigger 017 drops and makes again.
        INSERT INTO conversation_cycles (exchange_id, conversation_id, path, recorded_utc)
        VALUES (2, 'work', 'orders@test > billing@test > orders@test', '2026-12-01T09:02:00.0000000+00:00');
        INSERT INTO ownership_questions (agent, conversation_id, exchange_id, state, asked_utc)
        VALUES ('orders@test', 'work', 8, 'asked', '2026-12-01T09:00:00.0000000+00:00');
        INSERT INTO roadmaps (id, number, title, origin, created_utc, updated_utc)
        VALUES (1, 1, 'Spring prices', 'edited', '2026-12-01T09:00:00.0000000+00:00', '2026-12-01T09:00:00.0000000+00:00');
        INSERT INTO roadmap_checks (conversation_id, roadmap_id, merge, created_utc)
        VALUES ('work', 1, 0, '2026-12-01T09:00:00.0000000+00:00');
        INSERT INTO roadmap_check_asked (exchange_id, conversation_id) VALUES (6, 'work');
        """;
}
