using Parley.Client.Views;
using Grpc.Core;
using Grpc.Net.Client;
using Parley.Configuration;
using Parley.Core;
using Terminal.Gui.Input;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Terminal.Tests;

/// <summary>A move of an agent's repository on the terminal (SPEC.md §14, feature 067): what its row and the lines above say, and its steps.</summary>
[Integration]
public sealed class MovingARepositoryTests
{
    private const string Agent = "billing@test";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AgentRecord Record(MoveStep step) => new(
        AgentName.Create(Agent), "mcp", AgentTier.Full, "C:/src/billing", null, null, false, AgentStatus.Active,
        Presence: AgentPresence.Startable,
        Turns: new TurnStanding(true, null, DateTimeOffset.UtcNow.AddHours(-1), true, 0, SetupRight: true),
        FrozenUtc: DateTimeOffset.UtcNow,
        Move: new AgentMove(DateTimeOffset.UtcNow, "C:/src/billing", step, null));

    private static RepositoryMove Move(AgentRecord row) =>
        Assert.Single(RepositoryMove.Every([("alpha", [row], [new WaitingEdge(AgentName.Create("orders@test"), row.Name, 1)])], []));

    private static List<string> Drawn(AgentsRegion region, AgentRecord row)
    {
        region.Moves = [Move(row)];
        region.Show([row], NodeCatalogue.Empty, null, "alpha");

        return [.. Tests.Drawn.Rows(region.List).Select(line => line.TrimEnd())];
    }

    [Fact]
    public void Its_row_always_says_whether_the_folder_may_be_moved_and_the_line_above_only_when_the_person_has_something_to_do()
    {
        var region = new AgentsRegion();

        Assert.Equal(
            ["moving", $"  {Agent}  — don’t move its folder yet: waiting for it to stop · owes 1"], Drawn(region, Record(MoveStep.Stopping)));
        Assert.Equal(
            [
                "It is safe to move billing’s folder now. Steps of the move (Alt+l)",
                "moving",
                $"  {Agent}  — safe to move its folder now · owes 1",
            ],
            Drawn(region, Record(MoveStep.Safe)));
        Assert.Equal(Agent, region.Selected?.Name);
        Assert.NotNull(region.SelectedMove);
    }

    [Fact]
    public void The_steps_offer_the_command_only_once_the_folder_may_be_moved_and_nothing_but_close_once_it_is_over()
    {
        using var driving = Driving.Open(94, 40);
        var view = new MoveView(Move(Record(MoveStep.Stopping)));
        var token = Prompting.Open(driving.App, view);

        Assert.Equal("  DON’T MOVE THE FOLDER YET", view.Shown[0]);
        Assert.DoesNotContain("Copy the command", driving.Text(), StringComparison.Ordinal);
        Assert.DoesNotContain(view.Shown, line => line.Contains(Moves.Command, StringComparison.Ordinal));
        Assert.Contains("Cancel the move", driving.Text(), StringComparison.Ordinal);

        view.Follow(Move(Record(MoveStep.Safe)));
        driving.App.LayoutAndDraw(true);

        Assert.Equal("  IT IS SAFE TO MOVE THE FOLDER NOW", view.Shown[0]);
        Assert.Contains("       parley enroll .", view.Shown);
        Assert.Contains("Copy the command", driving.Text(), StringComparison.Ordinal);

        view.End(Moves.Over("billing"));
        driving.App.LayoutAndDraw(true);

        Assert.Equal(["  This move is over. billing’s folder is where it was."], view.Shown);
        Assert.DoesNotContain("Cancel the move", driving.Text(), StringComparison.Ordinal);
        Assert.Contains("Close", driving.Text(), StringComparison.Ordinal);

        Prompting.Close(driving.App, token);
    }

    [Fact]
    public async Task The_key_every_line_names_asks_which_when_there_are_two()
    {
        await using var seated = await Seated.OpenAsync(Ct);

        await Walking.GoAsync(seated.Shell, Viewing.Project);
        seated.Focus<AgentsRegion>();

        Assert.DoesNotContain(seated.Shell.Actions(), action => action.Label == MoveView.Heading);

        var moving = Record(MoveStep.Safe);
        var held = moving with
        {
            Name = AgentName.Create("orders@test"),
            Move = null,
            FrozenUtc = null,
            Turns = new TurnStanding(
                true, null, DateTimeOffset.UtcNow, true, 0, Setup: SetupProblem.Create(SetupProblemKind.OldFormat, "C:/src/orders/.mcp.json")),
        };

        Drawn(seated.Shell.Agents, moving);
        Assert.Contains(seated.Shell.Actions(), action => action.Label == MoveView.Heading);

        seated.Session.Press(Key.L.WithAlt);
        Assert.IsType<MoveView>(seated.Session.App.TopRunnableView);
        seated.Session.Escape();
        Assert.Null(seated.Shell.MoveShown);

        seated.Shell.Agents.Holds = SetupHolds.From([("alpha", [held], [])]);
        seated.Session.Press(Key.L.WithAlt);

        var which = Assert.IsType<ChoiceDialog>(seated.Session.App.TopRunnableView);
        Assert.Equal(2, which.Choices.Source!.Count);
        seated.Session.Enter();
        Assert.IsType<MoveView>(seated.Session.App.TopRunnableView);
        seated.Session.Escape();
    }

    [Fact]
    public async Task A_row_offers_the_move_only_where_its_broker_could_say_the_folder_is_free_and_a_moving_one_offers_its_steps()
    {
        await using var seated = await Seated.OpenAsync(Ct);

        await Walking.GoAsync(seated.Shell, Viewing.Project);
        seated.Focus<AgentsRegion>();

        Drawn(seated.Shell.Agents, Record(MoveStep.Stopping));
        var offered = Menu(seated);

        Assert.Contains(MoveView.Heading, offered);
        Assert.DoesNotContain(Moves.Act, offered);
        Assert.DoesNotContain(offered, label => label.Contains("reeze", StringComparison.Ordinal));

        var still = Record(MoveStep.Stopping) with { Move = null, FrozenUtc = null };
        seated.Shell.Agents.Moves = [];
        seated.Shell.Agents.Show([still], NodeCatalogue.Empty, null, "alpha");
        Assert.Contains(Moves.Act, Menu(seated));

        seated.Shell.Agents.Show([still with { Presence = AgentPresence.Stranded }], NodeCatalogue.Empty, null, "alpha");
        Assert.DoesNotContain(Moves.Act, Menu(seated));
    }

    [Fact]
    public async Task A_row_offers_to_start_an_agent_this_machine_can_start_and_not_while_it_is_being_moved()
    {
        // Review, lens 3 run 1 on 7271a279: only an agent in this machine's registry is offered a start, which no test of a move had.
        using var machine = Catalogued.Offering("billing");
        await using var seated = await Seated.OpenAsync(Ct);
        var moving = Record(MoveStep.Safe) with { Name = AgentName.Create("billing@" + NodeCatalogue.Machine) };
        var start = "Start " + moving.Name.Value;

        await Walking.GoAsync(seated.Shell, Viewing.Project);
        seated.Focus<AgentsRegion>();

        seated.Shell.Agents.Moves = [];
        seated.Shell.Agents.Show([moving with { Move = null, FrozenUtc = null }], machine.Catalogue, null, "alpha");
        Assert.Contains(start, Menu(seated, moving.Name.Value));

        seated.Shell.Agents.Moves = [Move(moving)];
        seated.Shell.Agents.Show([moving], machine.Catalogue, null, "alpha");
        Assert.DoesNotContain(start, Menu(seated, moving.Name.Value));
    }

    [Fact]
    public async Task A_row_offers_what_the_steps_of_a_move_send_the_person_there_for_and_nothing_that_starts_the_agent_again()
    {
        // Review, lens 3 run 3 on 1012f55b: a process a node that is gone left running had no Kill once the move stood, and a project the
        // move had not reached offered to restart the agent in the folder.
        await using var seated = await Seated.OpenAsync(Ct);
        var left = Record(MoveStep.LeftRunning) with { Presence = AgentPresence.Running, Unsupervised = true };
        var running = Record(MoveStep.Stopping) with { Presence = AgentPresence.Running };

        await Walking.GoAsync(seated.Shell, Viewing.Project);
        seated.Focus<AgentsRegion>();

        seated.Shell.Agents.Moves = [Move(left)];
        seated.Shell.Agents.Show([left], NodeCatalogue.Empty, null, "alpha");
        Assert.Contains("Kill process of " + Agent, Menu(seated));

        seated.Shell.Agents.Moves = [Move(running)];
        seated.Shell.Agents.Show([running with { Move = null, FrozenUtc = null }], NodeCatalogue.Empty, null, "alpha");
        var offered = Menu(seated);

        Assert.Contains("Steps of the move", offered);
        Assert.DoesNotContain(offered, act => act.StartsWith("Restart ", StringComparison.Ordinal) || act.StartsWith("Kill ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_move_is_started_from_the_row_followed_to_its_end_and_said_to_be_done()
    {
        await using var seated = await Seated.OpenAsync(Ct);
        using var channel = GrpcChannel.ForAddress(seated.Address);
        var node = new Wire.Nodes.NodesClient(channel);
        using var joined = await JoinAsync(node);

        await StartAsync(seated);

        var steps = Assert.IsType<MoveView>(seated.Session.App.TopRunnableView);
        Assert.Equal("  DON’T MOVE THE FOLDER YET", steps.Shown[0]);

        await PlaceAsync(node, 2, "C:/src/billing", await AskedAsync(joined));

        // A few seconds after the node joined: a session may only have been on its way back.
        for (var tries = 0; steps.Shown[0] != "  IT IS SAFE TO MOVE THE FOLDER NOW" && tries < 150; tries++)
        {
            await Task.Delay(100, Ct);
            await ReadAsync(seated);
        }

        Assert.Equal("  IT IS SAFE TO MOVE THE FOLDER NOW", steps.Shown[0]);

        seated.Session.Press(Key.C.WithAlt);
        Assert.Equal(Moves.Command, Assert.Single(seated.Session.Copied));

        await PlaceAsync(node, 3, "D:/work/billing");
        await ReadAsync(seated);
        Assert.True(steps.Ended);
        Assert.Contains("billing works from D:/work/billing now", string.Join(' ', steps.Shown), StringComparison.Ordinal);
        Assert.StartsWith("The move is done.", seated.Shell.Said, StringComparison.Ordinal);

        seated.Session.Escape();
        Assert.Null(seated.Shell.MoveShown);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancelling_from_the_steps_lifts_the_stop_the_move_made_and_no_other(bool frozenBefore)
    {
        await using var seated = await Seated.OpenAsync(Ct);
        using var channel = GrpcChannel.ForAddress(seated.Address);
        var node = new Wire.Nodes.NodesClient(channel);
        using var joined = await JoinAsync(node);

        if (frozenBefore)
        {
            _ = await seated.Operators.FreezeAsync(AgentName.Create(Agent), keepFrozen: false, Ct);
        }

        await StartAsync(seated);
        Assert.NotNull((await RowAsync(seated)).Move);

        await seated.Session.PressThenSettleAsync(Key.X.WithAlt, () => seated.Shell.Settled);

        Assert.Null(seated.Shell.MoveShown);
        Assert.Null((await RowAsync(seated)).Move);
        Assert.Equal(frozenBefore, (await RowAsync(seated)).Frozen);
        Assert.Contains(frozenBefore ? "and it is still frozen there." : "billing can start again.", seated.Shell.Said, StringComparison.Ordinal);
    }

    private static async Task<AgentRecord> RowAsync(Seated seated) =>
        (await seated.Operators.RegistryAsync(Ct)).Single(row => row.Name.Value == Agent);

    private static async Task ReadAsync(Seated seated)
    {
        await seated.Shell.RefreshAsync(Ct);
        await seated.Shell.Settled;
    }

    /// <summary>Chooses the move on the agent's row, checks that the first choice leaves it alone, and starts it.</summary>
    private static async Task StartAsync(Seated seated)
    {
        await ReadAsync(seated);
        await Walking.GoAsync(seated.Shell, Viewing.Project);
        seated.Focus<AgentsRegion>();
        seated.Session.Row(seated.Shell.Agents.List, Agent);
        seated.Session.Enter();

        var menu = Assert.IsType<ChoiceDialog>(seated.Session.App.TopRunnableView);
        seated.Session.Row(menu.Choices, Moves.Act);
        await seated.Session.PressThenSettleAsync(Key.Enter, () => seated.Shell.Settled);

        var describing = Assert.IsType<ChoiceDialog>(seated.Session.App.TopRunnableView);
        Assert.Equal(Moves.Leave, describing.Chosen);
        Assert.Contains("Parley does not move the folder: you do.", describing.Described, StringComparison.Ordinal);
        seated.Session.Row(describing.Choices, Moves.Start);
        await seated.Session.PressThenSettleAsync(Key.Enter, () => seated.Shell.Settled);
    }

    private static async Task<AsyncServerStreamingCall<Wire.NodeCommand>> JoinAsync(Wire.Nodes.NodesClient node)
    {
        var joined = node.Join(
            new Wire.JoinRequest
            {
                ProtocolVersion = ProtocolVersion.Current, Machine = "test", Facts = new Wire.NodeFacts { Os = "test-os" },
                ReportsTurns = true, StartableRoles = { "billing" },
            },
            cancellationToken: Ct);

        Assert.True(await joined.ResponseStream.MoveNext(Ct));
        await PlaceAsync(node, 1, "C:/src/billing");

        return joined;
    }

    private static async Task PlaceAsync(Wire.Nodes.NodesClient node, long sequence, string folder, string answers = "") =>
        _ = await node.ReportPlacesAsync(
            new Wire.PlacesReport
            {
                Machine = "test", Sequence = sequence, Answers = answers, Places = { new Wire.AgentPlace { Agent = Agent, Folder = folder } },
            },
            cancellationToken: Ct);

    /// <summary>The broker's question to the node, which it must answer before the folder can be called free.</summary>
    private static async Task<string> AskedAsync(AsyncServerStreamingCall<Wire.NodeCommand> joined)
    {
        while (await joined.ResponseStream.MoveNext(Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct))
        {
            if (joined.ResponseStream.Current is { CommandCase: Wire.NodeCommand.CommandOneofCase.Places } asked)
            {
                return asked.Places.Token;
            }
        }

        throw new InvalidOperationException("The node was never asked where its agents are.");
    }

    private static List<string> Menu(Seated seated, string agent = Agent)
    {
        seated.Session.Row(seated.Shell.Agents.List, agent);
        seated.Session.Enter();

        var menu = Assert.IsType<ChoiceDialog>(seated.Session.App.TopRunnableView);
        List<string> offered = [.. menu.Choices.Source!.ToList().Cast<object?>().Select(choice => choice?.ToString() ?? string.Empty)];
        seated.Session.Escape();

        return offered;
    }
}
