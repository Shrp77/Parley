using Xunit;
using Wire = Parley.Transport;

namespace Parley.Server.Tests;

/// <summary>
/// A roadmap archived, restored and deleted by the person, end to end over a real socket (SPEC.md §5.7).
/// </summary>
[Integration]
public sealed class RoadmapArchiveOverTheWireTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Wire.RoadmapContent Plan(string title) => new()
    {
        Title = title,
        Items = { new Wire.RoadmapItemDraft { Text = "Add CSV export", IntendedAgent = "billing@test" } },
    };

    private static async Task<long> ConfirmedAsync(LoopbackBroker broker, AttachedClient agent, string title)
    {
        var proposed = await agent.Client.ProposeRoadmapAsync(
            new Wire.ProposeRoadmapRequest { Agent = agent.Name, Content = Plan(title) }, cancellationToken: Ct);
        Assert.Empty(proposed.Problem);

        var change = await broker.ConnectAsOperator().ConfirmProposalAsync(
            new Wire.ConfirmProposalRequest { Id = proposed.ProposalId, Content = Plan(title) }, cancellationToken: Ct);
        Assert.True(change.Done, change.Problem);

        return change.RoadmapId;
    }

    [Fact]
    public async Task The_person_archives_restores_and_deletes_a_roadmap_and_its_number_is_not_given_again()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var orders = await AttachedClient.AttachAsync(broker, "orders@test", cancellationToken: Ct);
        await using var billing = await AttachedClient.AttachAsync(broker, "billing@test", cancellationToken: Ct);
        var operators = broker.ConnectAsOperator();

        var kept = await ConfirmedAsync(broker, orders, "Billing export");
        var mistake = await ConfirmedAsync(broker, orders, "Billing export, again");

        var archived = await operators.ArchiveRoadmapAsync(
            new Wire.RoadmapRevisionRequest { Id = mistake, Revision = 1 }, cancellationToken: Ct);
        Assert.True(archived.Done, archived.Problem);

        Assert.Equal([kept], (await operators.RoadmapsAsync(new Wire.Empty(), cancellationToken: Ct)).Roadmaps.Select(r => r.Id));
        var listed = Assert.Single((await operators.ArchivedRoadmapsAsync(new Wire.Empty(), cancellationToken: Ct)).Roadmaps);
        Assert.Equal(mistake, listed.Id);
        Assert.NotEmpty(listed.ArchivedUtc);
        Assert.NotEmpty((await operators.RoadmapAsync(new Wire.RoadmapRequest { Id = mistake }, cancellationToken: Ct)).Roadmap.ArchivedUtc);

        var edit = await operators.EditRoadmapAsync(
            new Wire.EditRoadmapRequest { Id = mistake, Revision = 1, Content = Plan("Renamed") }, cancellationToken: Ct);
        Assert.False(edit.Done);
        Assert.Contains("Restore it first", edit.Problem, StringComparison.Ordinal);

        var restored = await operators.RestoreRoadmapAsync(new Wire.RoadmapRequest { Id = mistake }, cancellationToken: Ct);
        Assert.True(restored.Done, restored.Problem);
        Assert.Empty((await operators.ArchivedRoadmapsAsync(new Wire.Empty(), cancellationToken: Ct)).Roadmaps);

        Assert.True((await operators.ArchiveRoadmapAsync(
            new Wire.RoadmapRevisionRequest { Id = mistake, Revision = 1 }, cancellationToken: Ct)).Done);

        var wrongTitle = await operators.DeleteRoadmapAsync(
            new Wire.DeleteRoadmapRequest { Id = mistake, Revision = 1, ConfirmTitle = "Billing export" }, cancellationToken: Ct);
        Assert.False(wrongTitle.Done);

        var deleted = await operators.DeleteRoadmapAsync(
            new Wire.DeleteRoadmapRequest { Id = mistake, Revision = 1, ConfirmTitle = "Billing export, again" }, cancellationToken: Ct);
        Assert.True(deleted.Done, deleted.Problem);
        Assert.Null((await operators.RoadmapAsync(new Wire.RoadmapRequest { Id = mistake }, cancellationToken: Ct)).Roadmap);

        var third = await ConfirmedAsync(broker, orders, "Third");
        Assert.Equal(3, (await operators.RoadmapAsync(new Wire.RoadmapRequest { Id = third }, cancellationToken: Ct)).Roadmap.Number);
    }
}
