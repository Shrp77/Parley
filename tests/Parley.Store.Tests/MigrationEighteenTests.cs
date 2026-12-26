using Dapper;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Parley.Store.Tests;

/// <summary>
/// Migration 018 adds the steps a Result hands over in order and holds (SPEC.md §5.3, §9.2). It touches no row of another
/// table, and storage itself refuses a held step anywhere but under an open Request from an agent to the person.
/// </summary>
[Integration]
public sealed class MigrationEighteenTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public MigrationEighteenTests()
    {
        _connection.Open();
        SchemaMigrator.Configure(_connection);
        RunUpTo(_connection, 17);
        _connection.Execute(Fixture);
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public void The_upgrade_keeps_every_row_and_gives_the_shape_of_a_new_store()
    {
        var before = Snapshot();

        Assert.Equal(SchemaMigrator.LatestVersion - 17, SchemaMigrator.Migrate(_connection));

        Assert.Equal(SchemaMigrator.LatestVersion, SchemaMigrator.GetUserVersion(_connection));
        Assert.Equal(before, Snapshot());
        Assert.Equal(0L, _connection.ExecuteScalar<long>("SELECT count(*) FROM pragma_foreign_key_check;"));
        Assert.Empty(StoreShape.Problems(_connection));
    }

    [Fact]
    public void An_upgrade_that_fails_part_way_leaves_the_store_at_seventeen()
    {
        // The name the second table wants, taken: the first is created and then the migration fails.
        _connection.Execute("CREATE TABLE step_notes (id INTEGER);");
        var before = Snapshot();

        Assert.ThrowsAny<Exception>(() => SchemaMigrator.Migrate(_connection));

        Assert.Equal(17, SchemaMigrator.GetUserVersion(_connection));
        Assert.Equal(before, Snapshot());
        Assert.Equal(0L, _connection.ExecuteScalar<long>("SELECT count(*) FROM sqlite_schema WHERE name = 'held_steps';"));
    }

    [Fact]
    public void A_closed_exchange_holds_no_steps()
    {
        SchemaMigrator.Migrate(_connection);
        Hold(1);

        var refused = Assert.Throws<SqliteException>(Close);
        Assert.Contains("a closed exchange holds no steps", refused.Message, StringComparison.Ordinal);

        // Anything else about it may still change, and it closes once they are taken.
        _connection.Execute("UPDATE exchanges SET state = 'OPEN', version = version + 1 WHERE id = 1;");
        _connection.Execute("DELETE FROM held_steps;");
        Close();

        // Nor can one be put under it afterwards.
        Assert.Throws<SqliteException>(() => Hold(1));
    }

    [Theory]
    [InlineData(2)] // between two agents
    [InlineData(3)] // the person's own Request
    [InlineData(4)] // Parley's question to the person
    [InlineData(99)] // none
    public void A_step_is_held_only_under_an_agents_open_request_to_the_person(long exchange)
    {
        SchemaMigrator.Migrate(_connection);

        var refused = Assert.Throws<SqliteException>(() => Hold(exchange));

        Assert.Contains("a step is held only under an agent's open request to the person", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("UPDATE held_steps SET line = 'another';")]
    [InlineData("UPDATE held_steps SET exchange_id = 2;")]
    public void A_held_step_is_never_changed(string change)
    {
        SchemaMigrator.Migrate(_connection);
        Hold(1);

        Assert.Throws<SqliteException>(() => _connection.Execute(change));
    }

    [Theory]
    [InlineData(1, "", null)]
    [InlineData(0, "a step", null)]
    [InlineData(2, "a step", 7L)]
    public void A_note_holds_a_line_and_names_an_exchange_on_the_first_alone(long position, string line, long? opened)
    {
        SchemaMigrator.Migrate(_connection);

        Assert.Throws<SqliteException>(() => _connection.Execute(
            "INSERT INTO step_notes (message_id, position, line, opened_exchange) VALUES (1, @position, @line, @opened);",
            new { position, line, opened }));
    }

    [Fact]
    public void A_note_goes_with_its_message()
    {
        SchemaMigrator.Migrate(_connection);
        _connection.Execute("INSERT INTO step_notes (message_id, position, line, opened_exchange) VALUES (1, 1, 'a step', 7);");

        _connection.Execute("DELETE FROM messages WHERE id = 1;");

        Assert.Equal(0L, _connection.ExecuteScalar<long>("SELECT count(*) FROM step_notes;"));
    }

    private void Hold(long exchange) => _connection.Execute(
        "INSERT INTO held_steps (exchange_id, position, line, result_exchange) VALUES (@exchange, 1, 'a step', 3);", new { exchange });

    private void Close() => _connection.Execute(
        """
        INSERT OR IGNORE INTO messages (id, exchange_id, type, from_agent, to_agent, responder_model, payload_json, content_hash,
                                        conversation_id, created_utc)
        VALUES (50, 1, 'result', 'human-user@test', 'orders@test', 'claude-opus-5',
                '{"outcomes":[{"id":"request","outcome":"done"}]}', printf('%064d', 50), 'work', '2026-12-01T09:05:00.0000000+00:00');
        UPDATE exchanges SET state = 'CLOSED', closed_utc = '2026-12-01T09:05:00.0000000+00:00', outcome = 'complete' WHERE id = 1;
        """);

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
            Rows("SELECT * FROM conversations ORDER BY id;"),
            // Without what 019 does to these rows (MigrationNineteenTests).
            Rows("SELECT name, adapter, tier, status, machine, workspace, identity, owns, connected, asked_utc FROM agents ORDER BY name;"),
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

    // An agent's to-do for the person, a Request between agents, the person's own, and one of Parley's to the person.
    private const string Fixture =
        """
        INSERT INTO agents (name, adapter, tier, status) VALUES
          ('human-user@test', 'parley-console', 'pull', 'active'),
          ('orders@test', 'claude-code', 'full', 'active'),
          ('billing@test', 'claude-code', 'full', 'active'),
          ('parley-facilitator@test', 'parley-facilitator', 'pull', 'active');
        INSERT INTO conversations (id, state, opened_utc) VALUES ('work', 'OPEN', '2026-12-01T09:00:00.0000000+00:00');

        INSERT INTO exchanges (id, pair_key, requester, receiver, owed_by, state, request_group, uncollected_flag_ms,
                               stalled_flag_ms, opened_utc, request_hash, conversation_id)
        SELECT id, min(requester, receiver) || char(31) || max(requester, receiver), requester, receiver, receiver, 'OPEN',
               request_group, 1000, 2000, '2026-12-01T09:00:00.0000000+00:00', 'h' || id, 'work'
          FROM (SELECT 1 AS id, 'orders@test' AS requester, 'human-user@test' AS receiver, 'todo-3' AS request_group
                UNION ALL SELECT 2, 'orders@test', 'billing@test', NULL
                UNION ALL SELECT 3, 'human-user@test', 'orders@test', NULL
                UNION ALL SELECT 4, 'parley-facilitator@test', 'human-user@test', NULL);

        INSERT INTO messages (id, exchange_id, type, from_agent, to_agent, responder_model, payload_json, content_hash,
                              conversation_id, created_utc)
        SELECT id, id, 'request', requester, receiver, 'claude-opus-5', json_object('ask', 'ask ' || id),
               printf('%064d', id), 'work', opened_utc
          FROM exchanges;
        """;
}
