using Parley.Client;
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
        HeldUtc: DateTimeOffset.UtcNow,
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
            ["moving", $"  [ ] {Agent}  — don’t move its folder yet: waiting for it to stop · owes 1"], Drawn(region, Record(MoveStep.Stopping)));
        Assert.Equal(
            [
                "It is safe to move billing’s folder now. Steps of the move (Alt+l)",
                "moving",
                $"  [ ] {Agent}  — safe to move its folder now · owes 1",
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

        Assert.Equal(["  The move of billing’s repository is over."], view.Shown);
        Assert.DoesNotContain("Cancel the move", driving.Text(), StringComparison.Ordinal);
        Assert.Contains("Close", driving.Text(), StringComparison.Ordinal);

        Prompting.Close(driving.App, token);
    }

    [Fact]
    public async Task While_the_broker_of_the_project_in_view_is_down_no_folder_is_said_to_be_safe()
    {
        // Review, lens 1 run 12 on 82d80ecc: the read on a timer gave up there, so "safe" stood while another project could start the agent.
        var (here, there) = (new Registry(), new Registry());
        here.Reply = there.Reply = Safe("billing@test");
        using var driving = Driving.Open(120, 40);
        using var directory = new BrokerDirectory(
            [
                new ProjectSettings(ProjectName.Create("alpha"), string.Empty, "http://127.0.0.1:1", null),
                new ProjectSettings(ProjectName.Create("beta"), string.Empty, "http://127.0.0.1:2", null),
            ],
            address => GrpcChannel.ForAddress(
                address, new GrpcChannelOptions { HttpHandler = address.EndsWith('1') ? here : there, DisposeHttpClient = false }));
        using var shell = new Shell(directory) { MailEvery = null, FollowEvery = null };

        driving.Show(shell);
        await Walking.GoAsync(shell, Viewing.Project);
        await AgentsOnceAsync(shell);
        Assert.Contains(Tests.Drawn.Rows(shell.Agents.List), row => row.Contains("safe to move its folder now", StringComparison.Ordinal));

        here.Reply = null;
        await AgentsOnceAsync(shell);

        var rows = Tests.Drawn.Rows(shell.Agents.List).ToList();
        Assert.Contains(rows, row => row.Contains("billing@test", StringComparison.Ordinal) && row.Contains("alpha can’t be read just now", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, row => row.Contains("afe to move", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Open_steps_follow_a_move_whose_agent_another_project_names_otherwise_or_that_was_renamed()
    {
        // Review, lens 3 runs 11 and 12 on 82d80ecc: matched by name, the steps said that a move still standing was over.
        var (here, there) = (new Registry { Reply = Safe("accounts@test") }, new Registry { Reply = Safe("billing@test") });
        using var driving = Driving.Open(120, 40);
        using var directory = new BrokerDirectory(
            [
                new ProjectSettings(ProjectName.Create("alpha"), string.Empty, "http://127.0.0.1:1", null),
                new ProjectSettings(ProjectName.Create("beta"), string.Empty, "http://127.0.0.1:2", null),
            ],
            address => GrpcChannel.ForAddress(
                address, new GrpcChannelOptions { HttpHandler = address.EndsWith('1') ? here : there, DisposeHttpClient = false }));
        using var shell = new Shell(directory) { MailEvery = null, FollowEvery = null };

        driving.Show(shell);
        await Walking.GoAsync(shell, Viewing.Project);
        await AgentsOnceAsync(shell);
        driving.Press(Key.L.WithAlt);
        var steps = Assert.IsType<MoveView>(driving.App.TopRunnableView);

        here.Reply = null;
        await AgentsOnceAsync(shell);
        Assert.False(steps.Ended);
        Assert.Equal("  DON’T MOVE THE FOLDER YET", steps.Shown[0]);

        here.Reply = there.Reply = Safe("invoices@test");
        await AgentsOnceAsync(shell);
        Assert.False(steps.Ended);
        Assert.Equal("  IT IS SAFE TO MOVE THE FOLDER NOW", steps.Shown[0]);

        driving.Escape();
    }

    private static Wire.RegistryReply Safe(string name)
    {
        var now = DateTimeOffset.UtcNow.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture);

        return new Wire.RegistryReply
        {
            Rows =
            {
                new Wire.RegistryRow
                {
                    Name = name, Adapter = "mcp", Tier = Wire.AgentTier.Full, Status = Wire.AgentStatus.Active, Workspace = "C:/src/billing",
                    Presence = Wire.AgentPresence.Startable, TurnsReported = true, HeldUtc = now, Identity = "0c8f8a5e-7d0e-4c55-9d5c-3a1c5f1f2b11",
                    Move = new Wire.AgentMove { StartedUtc = now, From = "C:/src/billing", Step = Wire.MoveStep.Safe },
                },
            },
        };
    }

    [Fact]
    public async Task Two_repositories_whose_agents_have_one_name_are_told_apart_by_their_folders()
    {
        // Review, lens 1 run 16 on 823a7b41: both choices had the same words, and either opened the first.
        var (here, there) = (new Registry { Reply = Safe("billing@test") }, new Registry { Reply = Safe("billing@test") });
        there.Reply.Rows[0].Identity = "5b0f3c1e-2d64-4f0a-8f9b-6a1f0a4e7c22";
        there.Reply.Rows[0].Workspace = there.Reply.Rows[0].Move.From = "C:/work/other";
        using var driving = Driving.Open(120, 40);
        using var directory = new BrokerDirectory(
            [
                new ProjectSettings(ProjectName.Create("alpha"), string.Empty, "http://127.0.0.1:1", null),
                new ProjectSettings(ProjectName.Create("beta"), string.Empty, "http://127.0.0.1:2", null),
            ],
            address => GrpcChannel.ForAddress(
                address, new GrpcChannelOptions { HttpHandler = address.EndsWith('1') ? here : there, DisposeHttpClient = false }));
        using var shell = new Shell(directory) { MailEvery = null, FollowEvery = null };

        driving.Show(shell);
        await Walking.GoAsync(shell, Viewing.Project);
        await AgentsOnceAsync(shell);
        driving.Press(Key.L.WithAlt);
        driving.Row(Assert.IsType<ChoiceDialog>(driving.App.TopRunnableView).Choices, "C:/work/other");
        driving.Enter();

        Assert.Equal("C:/work/other", Assert.IsType<MoveView>(driving.App.TopRunnableView).Shows!.From);

        driving.Escape();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Starting_it_there_too_asks_only_while_the_move_still_stands(bool ended)
    {
        // Review, lenses 1 and 3 run 17 on c2f79bf2: pressed just after the end, it stopped an agent that was done moving.
        var (here, there) = (new Registry { Reply = Safe("billing@test") }, new Registry { Reply = Safe("billing@test") });
        (there.Reply.Rows[0].Move, there.Reply.Rows[0].HeldUtc) = (null, string.Empty);
        using var driving = Driving.Open(120, 40);
        using var directory = new BrokerDirectory(
            [
                new ProjectSettings(ProjectName.Create("alpha"), string.Empty, "http://127.0.0.1:1", null),
                new ProjectSettings(ProjectName.Create("beta"), string.Empty, "http://127.0.0.1:2", null),
            ],
            address => GrpcChannel.ForAddress(
                address, new GrpcChannelOptions { HttpHandler = address.EndsWith('1') ? here : there, DisposeHttpClient = false }));
        using var shell = new Shell(directory) { MailEvery = null, FollowEvery = null };

        driving.Show(shell);
        await Walking.GoAsync(shell, Viewing.Project);
        await AgentsOnceAsync(shell);
        driving.Press(Key.L.WithAlt);
        var steps = Assert.IsType<MoveView>(driving.App.TopRunnableView);

        if (ended)
        {
            foreach (var row in new[] { here.Reply.Rows[0], there.Reply.Rows[0] })
            {
                (row.Move, row.HeldUtc, row.Workspace) = (null, string.Empty, "D:/work/billing");
            }
        }

        await driving.PressThenSettleAsync(Key.S.WithAlt, () => shell.Settled);

        Assert.Equal(ended ? (0, 0) : (1, 1), (here.Started, there.Started));
        Assert.Equal(ended, steps.Ended);

        driving.Escape();
    }

    [Fact]
    public async Task Steps_opened_for_a_move_that_has_ended_never_say_that_the_folder_is_safe()
    {
        // Review, lens 1 run 14 on 4ec4b92e: chosen from a menu left open while the move ended, they said "safe" for good.
        var here = new Registry { Reply = Safe("billing@test") };
        var orders = Safe("orders@test").Rows[0];
        orders.Identity = "5b0f3c1e-2d64-4f0a-8f9b-6a1f0a4e7c22";
        here.Reply.Rows.Add(orders);
        using var driving = Driving.Open(120, 40);
        using var directory = new BrokerDirectory(
            [new ProjectSettings(ProjectName.Create("alpha"), string.Empty, "http://127.0.0.1:1", null)],
            address => GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpHandler = here, DisposeHttpClient = false }));
        using var shell = new Shell(directory) { MailEvery = null, FollowEvery = null };

        driving.Show(shell);
        await Walking.GoAsync(shell, Viewing.Project);
        await AgentsOnceAsync(shell);
        var both = shell.Agents.Moves;

        // The menu stands open while billing's move ends.
        driving.Press(Key.L.WithAlt);
        var menu = Assert.IsType<ChoiceDialog>(driving.App.TopRunnableView);
        here.Reply.Rows[0].Move = null;
        here.Reply.Rows[0].HeldUtc = string.Empty;
        await AgentsOnceAsync(shell);
        driving.Row(menu.Choices, "billing");
        driving.Enter();
        Assert.Null(shell.MoveShown);
        Assert.Equal("The move of billing’s repository is over.", shell.Said);

        // And steps already open on a move the last read no longer had are ended by the next.
        shell.Agents.Moves = both;
        driving.Press(Key.L.WithAlt);
        driving.Row(Assert.IsType<ChoiceDialog>(driving.App.TopRunnableView).Choices, "billing");
        driving.Enter();
        var steps = Assert.IsType<MoveView>(driving.App.TopRunnableView);
        shell.Agents.Moves = [both.Single(move => move.Role == "orders")];
        await AgentsOnceAsync(shell);
        Assert.True(steps.Ended);

        driving.Escape();
    }

    // Reached by no key: it runs from the mail watch, once a seat is held.
    private static async Task AgentsOnceAsync(Shell shell)
    {
        var once = typeof(Shell).GetMethod("AgentsOnceAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Shell.AgentsOnceAsync is gone; this test must find the pane's refresh again.");

        await (Task)once.Invoke(shell, [Ct])!;
    }

    /// <summary>Answers DescribeRegistry and an empty wait-for graph, or nothing at all while it has no reply.</summary>
    private sealed class Registry : HttpMessageHandler
    {
        public Wire.RegistryReply? Reply { get; set; }

        /// <summary>The starts of a move asked for.</summary>
        public int Started { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _ = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);

            Google.Protobuf.IMessage? reply = Reply is null ? null : request.RequestUri!.AbsolutePath switch
            {
                "/parley.v1.Operators/DescribeRegistry" => Reply,
                "/parley.v1.Operators/DescribeWaiting" => new Wire.WaitingReply(),
                _ => null,
            };
            Started += request.RequestUri!.AbsolutePath.EndsWith("/StartMove", StringComparison.Ordinal) ? 1 : 0;
            var bytes = reply is null ? [] : Google.Protobuf.MessageExtensions.ToByteArray(reply);
            var framed = new byte[reply is null ? 0 : 5 + bytes.Length];

            if (reply is not null)
            {
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(framed.AsSpan(1, 4), (uint)bytes.Length);
                bytes.CopyTo(framed, 5);
            }

            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Version = System.Net.HttpVersion.Version20, RequestMessage = request, Content = new ByteArrayContent(framed),
            };

            response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/grpc");

            // 14 is UNAVAILABLE.
            response.TrailingHeaders.Add("grpc-status", reply is null ? "14" : "0");

            return response;
        }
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
            HeldUtc = null,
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
        Assert.DoesNotContain(offered, label => label is Shell.StartThisTitle or Shell.StopThisTitle or Shell.RestartThisTitle);

        var still = Record(MoveStep.Stopping) with { Move = null, HeldUtc = null };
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
        const string start = Shell.StartThisTitle;

        await Walking.GoAsync(seated.Shell, Viewing.Project);
        seated.Focus<AgentsRegion>();

        // As this row says it, not as the project's own broker did.
        seated.Shell.Agents.Everywhere = [];
        seated.Shell.Agents.Moves = [];
        seated.Shell.Agents.Show([moving with { Move = null, HeldUtc = null }], machine.Catalogue, null, "alpha");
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
        seated.Shell.Agents.Show([running with { Move = null, HeldUtc = null }], NodeCatalogue.Empty, null, "alpha");
        var offered = Menu(seated);

        Assert.Contains("Steps of the move", offered);
        Assert.DoesNotContain(offered, act => act == Shell.RestartThisTitle || act.StartsWith("Kill ", StringComparison.Ordinal));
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
    public async Task Cancelling_from_the_steps_lifts_the_stop_the_move_made_and_no_other(bool stoppedBefore)
    {
        await using var seated = await Seated.OpenAsync(Ct);
        using var channel = GrpcChannel.ForAddress(seated.Address);
        var node = new Wire.Nodes.NodesClient(channel);
        using var joined = await JoinAsync(node);

        if (stoppedBefore)
        {
            _ = await seated.Operators.StopAsync(AgentName.Create(Agent), "a test", cancellationToken: Ct);
        }

        await StartAsync(seated);
        Assert.NotNull((await RowAsync(seated)).Move);

        await seated.Session.PressThenSettleAsync(Key.X.WithAlt, () => seated.Shell.Settled);

        Assert.Null(seated.Shell.MoveShown);
        Assert.Null((await RowAsync(seated)).Move);
        Assert.Equal(stoppedBefore, (await RowAsync(seated)).Held);
        Assert.Contains(stoppedBefore ? "and it stays stopped until you start it." : "billing can start again.", seated.Shell.Said, StringComparison.Ordinal);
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
