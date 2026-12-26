using Microsoft.Data.Sqlite;
using Parley.Core;
using Xunit;

namespace Parley.Store.Tests;

/// <summary>
/// That a person archives, restores and deletes a roadmap, and that deleting keeps every conversation and never gives a
/// number out again (SPEC.md §5.7, migration 013).
/// </summary>
[Integration]
public sealed class RoadmapArchiveStoreTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    private readonly FacilitatorStore _store = new();

    public void Dispose() => _store.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private RoadmapRepository Repository => new(_store.Connection);

    private static AgentName Orders => AgentName.Create("orders@test");

    private static AgentName Billing => AgentName.Create("billing@test");

    private static RoadmapContent Content(string title, params string[] items) =>
        new(title, [.. items.Select(i => new RoadmapItemDraft(null, i, Billing, []))]);

    private async Task<long> ConfirmedAsync(string title)
    {
        var (id, problem) = await Repository.ProposeAsync(
            Orders, null, null, Content(title, "Add CSV export", "Document the column"), Now, cancellationToken: Ct);

        Assert.Null(problem);

        var proposal = await Repository.GetProposalAsync(id!.Value, Ct);
        var change = await Repository.ConfirmAsync(id.Value, proposal!.Content, null, Now, cancellationToken: Ct);

        Assert.True(change.Done, change.Problem);

        return change.RoadmapId!.Value;
    }

    private async Task<int> RevisionAsync(long roadmap) => (await Repository.GetAsync(roadmap, Ct))!.Revision;

    [Fact]
    public async Task Archiving_takes_a_roadmap_out_of_the_list_and_into_the_archived_list()
    {
        var kept = await ConfirmedAsync("Billing export");
        var mistake = await ConfirmedAsync("Billing export, again");

        var change = await Repository.ArchiveAsync(mistake, await RevisionAsync(mistake), Now.AddMinutes(1), cancellationToken: Ct);

        Assert.True(change.Done, change.Problem);
        Assert.Equal([kept], (await Repository.ListAsync(Ct)).Select(r => r.Id));

        var archived = Assert.Single(await Repository.ListArchivedAsync(Ct));
        Assert.Equal(mistake, archived.Id);
        Assert.Equal(Now.AddMinutes(1), archived.ArchivedUtc);
        Assert.True((await Repository.GetAsync(mistake, Ct))!.Archived);
    }

    [Fact]
    public async Task Restoring_brings_it_back_exactly_as_it_was()
    {
        var roadmap = await ConfirmedAsync("Billing export");
        var before = await Repository.GetAsync(roadmap, Ct);

        Assert.True((await Repository.ArchiveAsync(roadmap, before!.Revision, Now, cancellationToken: Ct)).Done);
        var restored = await Repository.RestoreAsync(roadmap, cancellationToken: Ct);

        Assert.True(restored.Done, restored.Problem);

        var after = await Repository.GetAsync(roadmap, Ct);

        Assert.Null(after!.ArchivedUtc);
        Assert.Equal(before.Revision, after.Revision);
        Assert.Equal(before.Title, after.Title);
        Assert.Equal(
            before.Items.Select(i => (i.Number, i.Position, i.Text, i.ConversationName, i.RemovedRevision)),
            after.Items.Select(i => (i.Number, i.Position, i.Text, i.ConversationName, i.RemovedRevision)));
        Assert.Equal([roadmap], (await Repository.ListAsync(Ct)).Select(r => r.Id));
    }

    [Fact]
    public async Task Archiving_twice_restoring_one_in_the_list_and_a_moved_revision_are_each_refused()
    {
        var roadmap = await ConfirmedAsync("Billing export");
        var revision = await RevisionAsync(roadmap);

        Assert.Contains("not archived", (await Repository.RestoreAsync(roadmap, cancellationToken: Ct)).Problem, StringComparison.Ordinal);
        Assert.Contains("has changed", (await Repository.ArchiveAsync(roadmap, revision + 1, Now, cancellationToken: Ct)).Problem, StringComparison.Ordinal);

        Assert.True((await Repository.ArchiveAsync(roadmap, revision, Now, cancellationToken: Ct)).Done);
        Assert.Contains("already archived", (await Repository.ArchiveAsync(roadmap, revision, Now, cancellationToken: Ct)).Problem, StringComparison.Ordinal);
        Assert.Contains("no such", (await Repository.ArchiveAsync(999, 1, Now, cancellationToken: Ct)).Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_archived_roadmap_is_not_edited_revised_or_checked()
    {
        var roadmap = await ConfirmedAsync("Billing export");
        var revision = await RevisionAsync(roadmap);
        Assert.True((await Repository.ArchiveAsync(roadmap, revision, Now, cancellationToken: Ct)).Done);

        var edit = await Repository.EditAsync(roadmap, revision, Content("Billing export", "Only item"), Now, cancellationToken: Ct);
        Assert.False(edit.Done);
        Assert.Contains("Restore it first", edit.Problem, StringComparison.Ordinal);

        var (proposal, _) = await Repository.ProposeAsync(
            Orders, null, "Billing export", Content("Billing export", "Only item"), Now, cancellationToken: Ct);
        var revise = await Repository.ConfirmAsync(
            proposal!.Value, Content("Billing export", "Only item"), roadmap, Now, cancellationToken: Ct, expectedRevision: revision);
        Assert.False(revise.Done);
        Assert.Contains("Restore it first", revise.Problem, StringComparison.Ordinal);
        Assert.Equal(ProposalState.Waiting, (await Repository.GetProposalAsync(proposal.Value, Ct))!.State);

        _store.Execute($"INSERT INTO conversations (id, state, opened_utc) VALUES ('check-1', 'OPEN', '{FacilitatorStore.Stamp}');");
        using var transaction = _store.Connection.BeginTransaction();
        var refusal = await new RoadmapCheckRepository(_store.Connection).RecordAsync(
            "check-1", roadmap, false, null, AgentName.Create("human-user@test"), Now, transaction, Ct);
        Assert.Equal(CheckRecordRefusal.RoadmapArchived, refusal);
    }

    [Fact]
    public async Task Deleting_keeps_every_conversation_its_items_began_and_removes_its_checks()
    {
        var roadmap = await ConfirmedAsync("Billing export");
        _store.Execute($"""
            INSERT INTO conversations (id, state, opened_utc) VALUES ('rm1-1', 'OPEN', '{FacilitatorStore.Stamp}');
            INSERT INTO conversations (id, state, opened_utc) VALUES ('check-1', 'OPEN', '{FacilitatorStore.Stamp}');
            INSERT INTO roadmap_checks (conversation_id, roadmap_id, merge, created_utc)
            VALUES ('check-1', {roadmap}, 0, '{FacilitatorStore.Stamp}');
            """);

        var revision = await RevisionAsync(roadmap);
        Assert.True((await Repository.ArchiveAsync(roadmap, revision, Now, cancellationToken: Ct)).Done);

        var deleted = await Repository.DeleteAsync(roadmap, revision, "Billing export", Now, cancellationToken: Ct);

        Assert.True(deleted.Done, deleted.Problem);
        Assert.Null(await Repository.GetAsync(roadmap, Ct));
        Assert.Equal(0L, _store.Count("SELECT count(*) FROM roadmap_items;"));
        Assert.Equal(0L, _store.Count("SELECT count(*) FROM roadmap_item_conversations;"));
        Assert.Equal(0L, _store.Count("SELECT count(*) FROM roadmap_checks;"));
        Assert.Equal(2L, _store.Count("SELECT count(*) FROM conversations WHERE id IN ('rm1-1', 'check-1');"));
        Assert.Empty(await Repository.ListArchivedAsync(Ct));
    }

    [Fact]
    public async Task Deleting_is_refused_unless_archived_at_the_revision_read_with_the_title_typed()
    {
        var roadmap = await ConfirmedAsync("Billing export");
        var revision = await RevisionAsync(roadmap);

        Assert.Contains("Archive it first", (await Repository.DeleteAsync(roadmap, revision, "Billing export", Now, cancellationToken: Ct)).Problem, StringComparison.Ordinal);

        Assert.True((await Repository.ArchiveAsync(roadmap, revision, Now, cancellationToken: Ct)).Done);

        Assert.Contains("title typed", (await Repository.DeleteAsync(roadmap, revision, "billing export", Now, cancellationToken: Ct)).Problem, StringComparison.Ordinal);
        Assert.Contains("title typed", (await Repository.DeleteAsync(roadmap, revision, "Billing export ", Now, cancellationToken: Ct)).Problem, StringComparison.Ordinal);
        Assert.Contains("has changed", (await Repository.DeleteAsync(roadmap, revision + 1, "Billing export", Now, cancellationToken: Ct)).Problem, StringComparison.Ordinal);
        Assert.NotNull(await Repository.GetAsync(roadmap, Ct));
    }

    [Fact]
    public async Task A_deleted_roadmaps_number_is_never_given_out_again()
    {
        _ = await ConfirmedAsync("Billing export");
        var newest = await ConfirmedAsync("Billing export, again");
        var revision = await RevisionAsync(newest);

        Assert.True((await Repository.ArchiveAsync(newest, revision, Now, cancellationToken: Ct)).Done);
        Assert.True((await Repository.DeleteAsync(newest, revision, "Billing export, again", Now, cancellationToken: Ct)).Done);

        var next = await Repository.GetAsync(await ConfirmedAsync("Third"), Ct);

        Assert.Equal(3, next!.Number);
        Assert.Equal(["rm3-1", "rm3-2"], next.Items.Select(i => i.ConversationName));
    }

    [Fact]
    public async Task A_deleted_roadmaps_identifier_is_never_given_out_again_so_a_stale_edit_lands_on_nothing()
    {
        _ = await ConfirmedAsync("Billing export");
        var newest = await ConfirmedAsync("Billing export, again");
        var revision = await RevisionAsync(newest);

        Assert.True((await Repository.ArchiveAsync(newest, revision, Now, cancellationToken: Ct)).Done);
        Assert.True((await Repository.DeleteAsync(newest, revision, "Billing export, again", Now, cancellationToken: Ct)).Done);

        var next = await ConfirmedAsync("Third");

        Assert.NotEqual(newest, next);

        // A page still holding the deleted roadmap at revision 1 posts its edit: nothing is there to change.
        var stale = await Repository.EditAsync(newest, revision, Content("Billing export, again", "Only item"), Now, cancellationToken: Ct);

        Assert.False(stale.Done);
        Assert.Equal("Third", (await Repository.GetAsync(next, Ct))!.Title);
    }

    [Fact]
    public async Task Storage_refuses_a_roadmap_at_a_deleted_identifier()
    {
        var roadmap = await ConfirmedAsync("Billing export");
        var revision = await RevisionAsync(roadmap);
        Assert.True((await Repository.ArchiveAsync(roadmap, revision, Now, cancellationToken: Ct)).Done);
        Assert.True((await Repository.DeleteAsync(roadmap, revision, "Billing export", Now, cancellationToken: Ct)).Done);

        var refused = Assert.Throws<SqliteException>(() => _store.Execute($"""
            INSERT INTO roadmaps (id, number, title, origin, created_utc, updated_utc)
            VALUES ({roadmap}, 7, 'Again', 'proposed', '{FacilitatorStore.Stamp}', '{FacilitatorStore.Stamp}');
            """));

        Assert.Contains("never used again", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Storage_refuses_a_roadmap_at_a_deleted_number()
    {
        var roadmap = await ConfirmedAsync("Billing export");
        var revision = await RevisionAsync(roadmap);
        Assert.True((await Repository.ArchiveAsync(roadmap, revision, Now, cancellationToken: Ct)).Done);
        Assert.True((await Repository.DeleteAsync(roadmap, revision, "Billing export", Now, cancellationToken: Ct)).Done);

        var refused = Assert.Throws<SqliteException>(() => _store.Execute($"""
            INSERT INTO roadmaps (number, title, origin, created_utc, updated_utc)
            VALUES (1, 'Again', 'proposed', '{FacilitatorStore.Stamp}', '{FacilitatorStore.Stamp}');
            """));

        Assert.Contains("never used again", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_schema_twelve_store_upgrades_and_keeps_every_roadmap_in_the_list()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("parley-roadmap-archive-migration").FullName, "parley.db");

        using var connection = ParleyDatabase.Open(path);
        SchemaMigrator.Migrate(connection);

        using (var command = connection.CreateCommand())
        {
            command.CommandText = $"""
                ALTER TABLE agents DROP COLUMN held_run;
                ALTER TABLE agents DROP COLUMN held_for;
                ALTER TABLE agents DROP COLUMN held_utc;
                ALTER TABLE agents ADD COLUMN frozen_utc TEXT;
                ALTER TABLE agents ADD COLUMN frozen_run TEXT;
                ALTER TABLE agents ADD COLUMN keep_frozen INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE agents DROP COLUMN folder_missing_path;
                ALTER TABLE agents DROP COLUMN folder_missing_utc;
                ALTER TABLE agents DROP COLUMN moving_from;
                ALTER TABLE agents DROP COLUMN moving_utc;
                DROP TRIGGER tr_a_deleted_roadmap_is_not_reused;
                DROP TABLE deleted_roadmaps;
                ALTER TABLE roadmaps DROP COLUMN archived_utc;
                DROP TRIGGER tr_a_closed_exchange_holds_no_steps;
                DROP TABLE held_steps;
                DROP TABLE step_notes;
                PRAGMA user_version = 12;
                INSERT INTO roadmaps (number, title, origin, created_utc, updated_utc)
                VALUES (1, 'Kept', 'proposed', '{FacilitatorStore.Stamp}', '{FacilitatorStore.Stamp}');
                """;
            _ = command.ExecuteNonQuery();
        }

        Assert.Equal(SchemaMigrator.LatestVersion - 12, SchemaMigrator.Migrate(connection));
        Assert.Equal(SchemaMigrator.LatestVersion, SchemaMigrator.GetUserVersion(connection));

        using (var read = connection.CreateCommand())
        {
            read.CommandText = "SELECT count(*) FROM roadmaps WHERE title = 'Kept' AND archived_utc IS NULL;";
            Assert.Equal(1L, (long)read.ExecuteScalar()!);
        }

        Assert.Empty(StoreShape.Problems(connection));
    }
}
