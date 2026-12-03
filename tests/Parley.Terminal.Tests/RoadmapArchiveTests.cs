using Grpc.Net.Client;
using Microsoft.Data.Sqlite;
using Parley.Cli.Tests;
using Parley.Client;
using Parley.Client.Views;
using Parley.Core;
using Parley.Store;
using Terminal.Gui.Input;
using Xunit;

namespace Parley.Terminal.Tests;

/// <summary>
/// A person archives a roadmap from its view, finds it under Archived roadmaps, restores it, and deletes it behind its
/// title typed (SPEC.md §5.7, feature 048).
/// </summary>
/// <remarks>Over a real socket, because what is asserted is what the broker holds after the person acted.</remarks>
[Integration]
[Slow]
public sealed class RoadmapArchiveTests : IAsyncDisposable
{
    private static readonly AgentName Orders = AgentName.Create("orders@test");
    private static readonly AgentName Billing = AgentName.Create("billing@test");
    private static readonly DateTimeOffset T0 = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly LoopbackOperator _broker;

    public RoadmapArchiveTests()
    {
        _connection = ParleyDatabase.OpenInMemory();

        var agents = new AgentRepository(_connection);

        foreach (var name in new[] { Orders, Billing })
        {
            agents.UpsertAsync(
                new AgentRecord(name, "mcp", AgentTier.Pull, null, null, null, false, AgentStatus.Active),
                TestContext.Current.CancellationToken).GetAwaiter().GetResult();
        }

        _broker = LoopbackOperator.Start(_connection);
    }

    public async ValueTask DisposeAsync()
    {
        await _broker.DisposeAsync();

        _connection.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private BrokerClient Client => new(_broker.Operators);

    private BrokerDirectory Directory() =>
        new(
            [new ProjectSettings(Walking.Alpha, "unused.db", _broker.Address, null)],
            _ => GrpcChannel.ForAddress(_broker.Address));

    private async Task<long> ConfirmedAsync(string title = "Billing export")
    {
        var repository = new RoadmapRepository(_connection);

        var (id, problem) = await repository.ProposeAsync(
            Orders,
            null,
            null,
            new RoadmapContent(title, [new RoadmapItemDraft(null, "Add CSV export", Billing, [])]),
            T0,
            cancellationToken: Ct);

        Assert.Null(problem);

        var proposal = await repository.GetProposalAsync(id!.Value, Ct);

        return (await repository.ConfirmAsync(proposal!.Id, proposal.Content, null, T0, cancellationToken: Ct)).RoadmapId!.Value;
    }

    private async Task<Shell> OpenAsync(Driving.Session driving, BrokerDirectory directory)
    {
        var shell = new Shell(directory) { MailEvery = null, FollowEvery = null };

        driving.Show(shell);
        await shell.RefreshAsync(Ct);
        await shell.Settled;
        await Walking.GoAsync(shell, Viewing.Project);
        await shell.Settled;

        return shell;
    }

    private static async Task ReselectAsync(Shell shell)
    {
        await shell.Global().Single(a => a.Label == Proposing.Title).Run();
        await shell.Settled;
    }

    /// <summary>Opens Archived roadmaps (F7) and the first one listed.</summary>
    private static async Task<ChoiceDialog> ArchivedAsync(Driving.Session driving, Shell shell, string title)
    {
        await shell.Global().Single(a => a.Label == Shell.ArchivedRoadmapsTitle).Run();
        await shell.Settled;

        var listing = (ChoiceDialog)driving.Find(Archiving.ListTitle);

        driving.Row(listing.Choices, title);
        await driving.PressThenSettleAsync(Key.Enter, () => shell.Settled);

        return (ChoiceDialog)driving.Find(Archiving.ShowTitle);
    }

    private async Task ArchiveDirectlyAsync(long roadmap)
    {
        var read = (await Client.RoadmapAsync(roadmap, Ct))!;

        Assert.True((await Client.ArchiveRoadmapAsync(roadmap, read.Revision, Ct)).Done);
    }

    [Fact]
    public async Task Archive_in_a_roadmaps_view_takes_it_out_of_the_pane_once_chosen()
    {
        using var driving = Driving.Open(width: 140, height: 40);
        using var directory = Directory();
        using var shell = await OpenAsync(driving, directory);

        await ConfirmedAsync();
        await ReselectAsync(shell);

        shell.Focus(shell.Panes.ToList().IndexOf(shell.Plans));
        Assert.True(shell.Plans.OpenSelected());
        await shell.Settled;

        Assert.IsType<PlanView>(driving.App.TopRunnableView).Archive();

        var asking = (ChoiceDialog)driving.Find(Archiving.ArchiveTitle);

        Assert.Contains("can restore it", asking.Described, StringComparison.Ordinal);

        driving.Row(asking.Choices, Archiving.ArchiveIt);
        await driving.PressThenSettleAsync(Key.Enter, () => shell.Settled);

        Assert.Empty(await Client.RoadmapsAsync(Ct));
        Assert.Single(await Client.ArchivedRoadmapsAsync(Ct));
        Assert.DoesNotContain(shell.Plans, shell.Panes);
        Assert.StartsWith("Archived #1 Billing export", shell.Said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Keeping_it_archives_nothing()
    {
        using var driving = Driving.Open(width: 140, height: 40);
        using var directory = Directory();
        using var shell = await OpenAsync(driving, directory);

        await ConfirmedAsync();
        await ReselectAsync(shell);

        shell.Focus(shell.Panes.ToList().IndexOf(shell.Plans));
        Assert.True(shell.Plans.OpenSelected());
        await shell.Settled;

        Assert.IsType<PlanView>(driving.App.TopRunnableView).Archive();

        var asking = (ChoiceDialog)driving.Find(Archiving.ArchiveTitle);

        driving.Row(asking.Choices, Archiving.Keep);
        await driving.PressThenSettleAsync(Key.Enter, () => shell.Settled);

        Assert.Single(await Client.RoadmapsAsync(Ct));
        Assert.Equal(Archiving.Kept, shell.Said);
    }

    [Fact]
    public async Task An_archived_roadmap_is_shown_read_only_and_restored_from_the_archived_list()
    {
        using var driving = Driving.Open(width: 140, height: 40);
        using var directory = Directory();
        using var shell = await OpenAsync(driving, directory);

        var roadmap = await ConfirmedAsync();
        await ArchiveDirectlyAsync(roadmap);
        await ReselectAsync(shell);

        var showing = await ArchivedAsync(driving, shell, "Billing export");

        Assert.Contains("(archived)", showing.Described, StringComparison.Ordinal);
        Assert.Contains("Read-only", showing.Described, StringComparison.Ordinal);
        Assert.Contains("1. [", showing.Described, StringComparison.Ordinal);

        driving.Row(showing.Choices, Archiving.Restore);
        await driving.PressThenSettleAsync(Key.Enter, () => shell.Settled);

        Assert.Single(await Client.RoadmapsAsync(Ct));
        Assert.Empty(await Client.ArchivedRoadmapsAsync(Ct));
        Assert.Contains(shell.Plans, shell.Panes);
    }

    [Fact]
    public async Task With_nothing_archived_the_list_says_so()
    {
        using var driving = Driving.Open(width: 140, height: 40);
        using var directory = Directory();
        using var shell = await OpenAsync(driving, directory);

        await shell.Global().Single(a => a.Label == Shell.ArchivedRoadmapsTitle).Run();
        await shell.Settled;

        Assert.Equal(Archiving.NoneArchived, shell.Said);
    }

    [Fact]
    public async Task Delete_describes_what_stays_and_deletes_only_with_the_title_typed()
    {
        using var driving = Driving.Open(width: 140, height: 40);
        using var directory = Directory();
        using var shell = await OpenAsync(driving, directory);

        var roadmap = await ConfirmedAsync();
        await ArchiveDirectlyAsync(roadmap);
        await ReselectAsync(shell);

        // A wrong title deletes nothing.
        var showing = await ArchivedAsync(driving, shell, "Billing export");
        driving.Row(showing.Choices, Archiving.Delete);
        await driving.PressThenSettleAsync(Key.Enter, () => shell.Settled);

        var deleting = (ChoiceDialog)driving.Find(RoadmapDeleting.Title);

        Assert.Contains("cannot be undone", deleting.Described, StringComparison.Ordinal);
        Assert.Contains("stays as it is", deleting.Described, StringComparison.Ordinal);

        driving.Row(deleting.Choices, RoadmapDeleting.Delete);
        driving.Enter();

        var typing = (TextDialog)driving.Find(RoadmapDeleting.Title);

        driving.Type("billing export");
        typing.Finish(taken: true);
        await shell.Settled;

        Assert.Equal(RoadmapDeleting.WrongTitle, shell.Said);
        Assert.Single(await Client.ArchivedRoadmapsAsync(Ct));

        // The title typed exactly deletes it.
        showing = await ArchivedAsync(driving, shell, "Billing export");
        driving.Row(showing.Choices, Archiving.Delete);
        await driving.PressThenSettleAsync(Key.Enter, () => shell.Settled);

        deleting = (ChoiceDialog)driving.Find(RoadmapDeleting.Title);
        driving.Row(deleting.Choices, RoadmapDeleting.Delete);
        driving.Enter();

        typing = (TextDialog)driving.Find(RoadmapDeleting.Title);

        driving.Type("Billing export");
        typing.Finish(taken: true);
        await shell.Settled;

        Assert.StartsWith("Deleted #1 Billing export", shell.Said, StringComparison.Ordinal);
        Assert.Empty(await Client.ArchivedRoadmapsAsync(Ct));
        Assert.Null(await Client.RoadmapAsync(roadmap, Ct));
    }

    [Fact]
    public async Task A_roadmap_archived_while_its_view_was_open_is_refused_before_anything_is_sent()
    {
        // The broker refuses to record a check of an archived roadmap only once its Requests have gone, so the surface
        // must refuse first. Must fail against merging, opening the editor or asking on the roadmap the view read.
        using var driving = Driving.Open(width: 140, height: 40);
        using var directory = Directory();
        using var shell = await OpenAsync(driving, directory);

        long[] roadmaps = [await ConfirmedAsync("First"), await ConfirmedAsync("Second"), await ConfirmedAsync("Third")];
        await ReselectAsync(shell);

        // Merge: unrefused, a roadmap nobody was asked about says so; refused, it says to restore it.
        var view = await ViewThenArchiveAsync(driving, shell, 0, roadmaps[0]);
        view.Merge();
        await shell.Settled;

        Assert.Equal(Archiving.RestoreFirst, shell.Said);

        // Edit: the editor never opens.
        view = await ViewThenArchiveAsync(driving, shell, 1, roadmaps[1]);
        view.Edit();
        await shell.Settled;

        Assert.False(driving.Has(Revising.Title));

        // Ask: nobody is asked, and nothing is offered to send.
        view = await ViewThenArchiveAsync(driving, shell, 2, roadmaps[2]);
        view.Ask();
        await shell.Settled;

        Assert.IsNotType<ChoiceDialog>(driving.App.TopRunnableView);
        Assert.Equal(0L, Exchanges());
    }

    /// <summary>Opens a roadmap's view from the pane, then archives it behind the view's back.</summary>
    private async Task<PlanView> ViewThenArchiveAsync(Driving.Session driving, Shell shell, int row, long roadmap)
    {
        shell.Focus(shell.Panes.ToList().IndexOf(shell.Plans));
        shell.Plans.List.SelectedItem = row;
        Assert.True(shell.Plans.OpenSelected());
        await shell.Settled;

        var view = Assert.IsType<PlanView>(driving.App.TopRunnableView);

        await ArchiveDirectlyAsync(roadmap);

        return view;
    }

    private long Exchanges()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM exchanges;";

        return (long)command.ExecuteScalar()!;
    }
}
