using Dapper;
using Microsoft.Data.Sqlite;
using Parley.Core;
using Xunit;

namespace Parley.Store.Tests;

/// <summary>
/// Migration 015 makes the person a participant of every conversation holding a file they placed, which schema 14 had left
/// joined to nobody (SPEC.md §5.0).
/// </summary>
[Integration]
public sealed class MigrationFifteenTests : IDisposable
{
    private static readonly AgentName Person = PersonSeat.On(ProjectName.Create("test"));
    private static readonly AgentName Billing = AgentName.Create("billing@test");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection = ParleyDatabase.OpenInMemory();

    // Undoes what the later migrations made, newest first.
    private const string BackToFourteen = """
        ALTER TABLE agents DROP COLUMN held_run;
        ALTER TABLE agents DROP COLUMN held_for;
        ALTER TABLE agents DROP COLUMN held_utc;
        ALTER TABLE agents ADD COLUMN frozen_utc TEXT;
        ALTER TABLE agents ADD COLUMN frozen_run TEXT;
        ALTER TABLE agents ADD COLUMN keep_frozen INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE agents ADD COLUMN moving_froze INTEGER;
        DROP TRIGGER tr_a_closed_exchange_holds_no_steps;
        DROP TABLE held_steps;
        DROP TABLE step_notes;
        PRAGMA user_version = 14;
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _connection.Dispose();

    [Fact]
    public async Task The_upgrade_puts_the_person_in_every_conversation_holding_their_file_and_nobody_else_anywhere()
    {
        await new AgentRepository(_connection).UpsertAsync(
            new AgentRecord(Person, PersonSeat.Adapter, AgentTier.Pull, null, null, null, false, AgentStatus.Active), Ct);
        Work.Register(_connection, Billing);

        foreach (var id in new[] { "handoff", "theirs" })
        {
            _connection.Execute(
                "INSERT INTO conversations (id, state, opened_utc) VALUES (@Id, 'OPEN', @When);",
                new { Id = id, When = ExchangeRow.FormatTimestamp(Now) });
        }

        // As schema 14 left it: the store records both files and joins nobody; the broker joined only an agent placer.
        await PlaceAsync("handoff", "spec.md", null);
        await PlaceAsync("handoff", "notes.md", null);
        await PlaceAsync("handoff", "reply.md", Billing);
        await PlaceAsync("theirs", "rates.md", Billing);
        Assert.Empty(Participants("handoff"));

        _connection.Execute(BackToFourteen);
        Assert.Equal(SchemaMigrator.LatestVersion - 14, SchemaMigrator.Migrate(_connection));
        Assert.Equal(SchemaMigrator.LatestVersion, SchemaMigrator.GetUserVersion(_connection));

        Assert.Equal([Person.Value], Participants("handoff"));
        Assert.Empty(Participants("theirs"));
        Assert.Equal(
            ExchangeRow.FormatTimestamp(Now),
            _connection.ExecuteScalar<string>(
                "SELECT joined_utc FROM conversation_participants WHERE conversation_id = 'handoff';"));
        Assert.Equal(0L, _connection.ExecuteScalar<long>("SELECT count(*) FROM pragma_foreign_key_check;"));
    }

    [Fact]
    public async Task A_store_with_no_person_seat_upgrades_and_adds_nobody()
    {
        Work.Register(_connection, Billing);
        _connection.Execute(
            "INSERT INTO conversations (id, state, opened_utc) VALUES ('handoff', 'OPEN', @When);",
            new { When = ExchangeRow.FormatTimestamp(Now) });
        await PlaceAsync("handoff", "spec.md", null);

        _connection.Execute(BackToFourteen);

        Assert.Equal(SchemaMigrator.LatestVersion - 14, SchemaMigrator.Migrate(_connection));
        Assert.Equal(SchemaMigrator.LatestVersion, SchemaMigrator.GetUserVersion(_connection));
        Assert.Empty(Participants("handoff"));
    }

    private Task<PlaceResult> PlaceAsync(string conversation, string name, AgentName? placer) =>
        new SharedFileRepository(_connection).PlaceAsync(
            conversation,
            SharedFileName.Create(name),
            ContentHash.Of(System.Text.Encoding.UTF8.GetBytes(name)),
            name.Length,
            placer,
            modifiedTicks: 1,
            Now,
            takenOnDisk: _ => false,
            cancellationToken: Ct);

    private List<string> Participants(string conversation) =>
        [.. _connection.Query<string>(
            "SELECT agent FROM conversation_participants WHERE conversation_id = @Conversation ORDER BY agent;",
            new { Conversation = conversation })];
}
