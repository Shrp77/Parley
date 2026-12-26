using Grpc.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Server.Tests;

/// <summary>
/// A person's move of an agent's repository, and a folder found missing, from the node's word to the registry (SPEC.md §14, the owner in
/// exchange #295).
/// </summary>
[Integration]
public sealed class MovingARepositoryTests : IDisposable
{
    private const string Here = "m1";
    private const string Agent = "billing@m1";
    private const string Old = "C:/src/billing";
    private const string New = "D:/work/billing";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private readonly string _folder = Directory.CreateTempSubdirectory("parley-move").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Store => Path.Combine(_folder, "parley.db");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // A folder that cannot be removed is the temp directory's to clean.
        }
    }

    private static async Task RegisterAsync(LoopbackBroker broker)
    {
        await using (await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct))
        {
        }

        await broker.WaitUntilDetachedAsync(Agent, Patience);
    }

    private static Task<JoinedNodeClient> JoinAsync(LoopbackBroker broker) =>
        JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);

    private static async Task PlaceAsync(
        JoinedNodeClient node, long sequence, string folder, bool running = false, string answers = "", bool found = false, bool anyCase = false) =>
        _ = await node.Nodes.ReportPlacesAsync(
            new Wire.PlacesReport
            {
                Machine = node.Machine, Sequence = sequence, Answers = answers, AnyCase = anyCase,
                Places = { new Wire.AgentPlace { Agent = Agent, Folder = folder, Running = running, Found = found } },
            },
            cancellationToken: Ct);

    private static async Task MissingAsync(JoinedNodeClient node, long sequence, bool missing = true) =>
        _ = await node.Nodes.ReportTurnAsync(
            new Wire.TurnReport
            {
                Machine = Here, Agent = Agent,
                Setup = new Wire.SetupStanding
                {
                    Sequence = sequence,
                    SetupProblem = missing ? new Wire.SetupProblem { Kind = Wire.SetupProblemKind.FolderMissing, Path = Old } : null,
                },
            },
            cancellationToken: Ct);

    private static async Task<Wire.RegistryRow> RowAsync(LoopbackBroker broker) =>
        (await broker.ConnectAsOperator().DescribeRegistryAsync(new Wire.Empty(), cancellationToken: Ct)).Rows.Single(row => row.Name == Agent);

    private static Wire.AgentRequest Billing => new() { Agent = Agent };

    /// <summary>The broker's question to the node, whose commands come in order.</summary>
    private static async Task<string> AskedAsync(JoinedNodeClient node, string but = "")
    {
        for (var tries = 0; tries < 100; tries++)
        {
            if (node.Commands.LastOrDefault(command => command.CommandCase == Wire.NodeCommand.CommandOneofCase.Places && command.Places.Token != but) is { } asked)
            {
                return asked.Places.Token;
            }

            await Task.Delay(50, Ct);
        }

        throw new TimeoutException("The node was not asked where its agents are.");
    }

    [Fact]
    public async Task It_is_safe_only_once_the_node_has_answered_and_it_ends_by_itself_in_the_new_folder()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisterAsync(broker);
        await using var node = await JoinAsync(broker);
        await PlaceAsync(node, 1, Old);

        Assert.True((await broker.ConnectAsOperator().StartMoveAsync(Billing, cancellationToken: Ct)).Changed);

        // The node's last word is that nothing runs, and a start asked for just before may still be on its way to it.
        var started = await RowAsync(broker);
        Assert.Equal(Wire.MoveStep.Stopping, started.Move.Step);
        Assert.Equal(Old, started.Move.From);
        Assert.Equal(Wire.HoldReason.Move, started.HeldFor);

        // That start arrived, and the process has not gone.
        await PlaceAsync(node, 2, Old, running: true, answers: await AskedAsync(node));
        Assert.Equal(Wire.MoveStep.Stopping, (await RowAsync(broker)).Move.Step);

        await PlaceAsync(node, 3, Old);
        var safe = (await RowAsync(broker)).Move;
        Assert.Equal(Wire.MoveStep.Safe, safe.Step);
        Assert.NotEmpty(safe.StoppedUtc);

        // The same folder spelled another way is the same folder, in another case too where its machine says that case is no part of a path
        // (review, lens 2 run 3 on 1012f55b: enrolling it again from a folder typed so ended the move).
        await PlaceAsync(node, 4, @"C:\src\billing\");
        Assert.Equal(Wire.MoveStep.Safe, (await RowAsync(broker)).Move.Step);
        await PlaceAsync(node, 4, "c:/SRC/Billing", anyCase: true);
        Assert.Equal(Wire.MoveStep.Safe, (await RowAsync(broker)).Move?.Step);

        await PlaceAsync(node, 5, New);
        var ended = await RowAsync(broker);
        Assert.Null(ended.Move);
        Assert.Empty(ended.HeldUtc);
    }

    [Fact]
    public async Task Another_checkout_that_took_its_name_on_the_machine_neither_ends_the_move_nor_is_taken_for_it()
    {
        // Review, lens 2 run 2 on 5a24f95d: renamed on its machine while frozen, its row keeps the old name, which a new clone then had.
        var (mine, other) = (Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
        await using var broker = await LoopbackBroker.StartAsync(Ct);

        await using (await AttachedClient.AttachAsync(broker, Agent, Old, Ct, identity: mine))
        {
        }

        await broker.WaitUntilDetachedAsync(Agent, Patience);
        await using var node = await JoinAsync(broker);
        await PlaceAsync(node, 1, Old);
        _ = await broker.ConnectAsOperator().StartMoveAsync(Billing, cancellationToken: Ct);

        async Task TellAsync(long sequence, params Wire.AgentPlace[] places) =>
            _ = await node.Nodes.ReportPlacesAsync(
                new Wire.PlacesReport { Machine = Here, Sequence = sequence, Answers = await AskedAsync(node), Places = { places } },
                cancellationToken: Ct);

        Wire.AgentPlace renamed = new() { Agent = "billing-old@m1", Identity = mine, Folder = Old };
        Wire.AgentPlace clone = new() { Agent = Agent, Identity = other, Folder = "C:/src/new-clone", Found = true };

        await TellAsync(2, renamed, clone);
        await TellAsync(3, clone, renamed);

        var row = await RowAsync(broker);

        Assert.Equal(Wire.MoveStep.Safe, row.Move?.Step);
        Assert.Equal(Old, row.Workspace);

        // Nor is what is wrong with the clone said of it.
        _ = await node.Nodes.ReportTurnAsync(
            new Wire.TurnReport
            {
                Machine = Here, Agent = Agent,
                Setup = new Wire.SetupStanding
                {
                    Sequence = 4, Identity = other, Folder = clone.Folder,
                    SetupProblem = new Wire.SetupProblem { Kind = Wire.SetupProblemKind.FolderMissing, Path = clone.Folder },
                },
            },
            cancellationToken: Ct);
        Assert.Null((await RowAsync(broker)).SetupProblem);

        // The repository itself, moved: found by its identifier, whatever it is called there.
        await TellAsync(5, clone, new Wire.AgentPlace { Agent = "billing-old@m1", Identity = mine, Folder = New });
        Assert.Null((await RowAsync(broker)).Move);
        Assert.Equal(New, (await RowAsync(broker)).Workspace);
    }

    [Fact]
    public async Task A_session_the_person_opened_is_theirs_to_close_before_it_is_safe()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisterAsync(broker);
        await using var node = await JoinAsync(broker);
        await PlaceAsync(node, 1, Old);

        await using (await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct))
        {
            _ = await broker.ConnectAsOperator().StartMoveAsync(Billing, cancellationToken: Ct);
            await PlaceAsync(node, 2, Old, answers: await AskedAsync(node));

            Assert.Equal(Wire.MoveStep.OpenOutside, (await RowAsync(broker)).Move.Step);
        }

        await broker.WaitUntilDetachedAsync(Agent, Patience);
        Assert.Equal(Wire.MoveStep.Safe, (await RowAsync(broker)).Move.Step);
    }

    [Fact]
    public async Task It_outlasts_the_broker_and_is_never_safe_with_no_node_to_say_so()
    {
        await using (var first = await LoopbackBroker.StartOnAsync(Store, Ct))
        {
            await RegisterAsync(first);
            await using var node = await JoinAsync(first);
            await PlaceAsync(node, 1, Old);
            _ = await first.ConnectAsOperator().StartMoveAsync(Billing, cancellationToken: Ct);
        }

        await using var second = await LoopbackBroker.StartOnAsync(Store, Ct);
        Assert.Equal(Wire.MoveStep.NoNode, (await RowAsync(second)).Move.Step);
        Assert.NotEmpty((await RowAsync(second)).HeldUtc);

        // The machine comes back with the folder moved and enrolled meanwhile.
        await using var back = await JoinAsync(second);
        await PlaceAsync(back, 1, New);
        Assert.Null((await RowAsync(second)).Move);
        Assert.Empty((await RowAsync(second)).HeldUtc);
    }

    [Fact]
    public async Task Cancelling_it_ends_it_and_neither_a_start_nor_the_end_of_a_stop_does()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisterAsync(broker);
        await using var node = await JoinAsync(broker);
        await PlaceAsync(node, 1, Old);
        var person = broker.ConnectAsOperator();
        _ = await person.StartMoveAsync(Billing, cancellationToken: Ct);

        // Stopped by the person while it is moved, and that taken back: the move's own hold stands (FR-006).
        Assert.True((await person.StopAsync(new Wire.StopRequest { Agent = Agent }, cancellationToken: Ct)).Changed);
        Assert.True((await RowAsync(broker)).Move.StaysStopped);
        _ = await Assert.ThrowsAsync<RpcException>(
            async () => await person.StartAsync(new Wire.StartRequest { Agent = Agent, EndStopOnly = true }, cancellationToken: Ct));
        Assert.False((await person.ReleaseAsync(Billing, cancellationToken: Ct)).Changed);
        Assert.NotNull((await RowAsync(broker)).Move);

        Assert.True((await person.CancelMoveAsync(Billing, cancellationToken: Ct)).Changed);
        Assert.Equal(Wire.HoldReason.Person, (await RowAsync(broker)).HeldFor);
        Assert.True((await person.StartAsync(new Wire.StartRequest { Agent = Agent, EndStopOnly = true }, cancellationToken: Ct)).Changed);

        var row = await RowAsync(broker);
        Assert.Null(row.Move);
        Assert.Empty(row.HeldUtc);
        Assert.False((await person.CancelMoveAsync(Billing, cancellationToken: Ct)).Changed);
    }

    [Fact]
    public async Task An_agent_that_left_the_project_on_its_machine_holds_no_move_there()
    {
        // Review, lens 3 run 10 on 2269f9f0: its node never says again where it is, so the move stood for good as "not connected".
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisterAsync(broker);

        await using (var node = await JoinAsync(broker))
        {
            await PlaceAsync(node, 1, Old);
            Assert.False((await RowAsync(broker)).NotStartedHere);
            _ = await broker.ConnectAsOperator().StartMoveAsync(Billing, cancellationToken: Ct);
        }

        for (var tries = 0; tries < 100 && (await RowAsync(broker)).Move.Step != Wire.MoveStep.NoNode; tries++)
        {
            await Task.Delay(50, Ct);
        }

        // A machine that is away has not said that it left.
        Assert.False((await RowAsync(broker)).NotStartedHere);

        await using var without = await JoinedNodeClient.JoinAsync(broker, Here, ["orders"], Ct, reportsTurns: true);

        var row = await RowAsync(broker);
        Assert.True(row.NotStartedHere);
        Assert.Null(row.Move);
        Assert.Empty(row.HeldUtc);

        var refused = await Assert.ThrowsAsync<RpcException>(
            async () => await broker.ConnectAsOperator().StartMoveAsync(Billing, cancellationToken: Ct));
        Assert.Contains("does not start 'billing@m1' for this project", refused.Status.Detail, StringComparison.Ordinal);

        // A session of it there may have the folder open, whoever starts it.
        await using var session = await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct);
        Assert.False((await RowAsync(broker)).NotStartedHere);
    }

    private static async Task OweAsync(LoopbackBroker broker)
    {
        await using var docs = await AttachedClient.AttachAsync(broker, "docs@m1", cancellationToken: Ct);
        Assert.True(Assert.Single((await docs.Client.RequestAsync(
            Requests.Open("docs@m1", Agent, "waits for the move", "c1"), cancellationToken: Ct)).Outcomes).Ok);
    }

    private static int Starts(JoinedNodeClient node) =>
        node.Commands.Count(command => command.CommandCase == Wire.NodeCommand.CommandOneofCase.Start);

    private static async Task StartedOnceAsync(JoinedNodeClient node)
    {
        for (var tries = 0; tries < 100 && Starts(node) == 0; tries++)
        {
            await Task.Delay(50, Ct);
        }

        Assert.Equal(1, Starts(node));
    }

    [Theory]
    [InlineData("a session the person opened there", false)]
    [InlineData("a process left running", false)]
    [InlineData("nobody", true)]
    public async Task One_that_ends_as_the_node_joins_starts_the_agent_only_once_an_open_session_has_had_time_to_come_back(string there, bool starts)
    {
        // Review, lens 1 run 10 on 2269f9f0: the start went out at once, and the session attached beside it, two in one checkout.
        await using (var first = await LoopbackBroker.StartOnAsync(Store, Ct))
        {
            await RegisterAsync(first);
            await using var node = await JoinAsync(first);
            await PlaceAsync(node, 1, Old);
            _ = await first.ConnectAsOperator().StartMoveAsync(Billing, cancellationToken: Ct);
            await OweAsync(first);
        }

        await using var second = await LoopbackBroker.StartOnAsync(Store, Ct, restartWakeDelay: TimeSpan.FromSeconds(1.5));
        await using var back = await JoinedNodeClient.JoinAsync(second, Here, ["billing"], Ct, reportsTurns: true, waitForRestartWake: false);
        await PlaceAsync(back, 1, New, found: true);

        var row = await RowAsync(second);
        Assert.Null(row.Move);
        Assert.Empty(row.HeldUtc);
        Assert.Equal(0, Starts(back));

        await using var session = there switch
        {
            "nobody" => null,
            "a process left running" => await AttachedClient.AttachAsync(
                second, Agent, cancellationToken: Ct, launchToken: "from-a-node-that-is-gone", processId: 4242),
            _ => await AttachedClient.AttachAsync(second, Agent, cancellationToken: Ct),
        };

        await second.Runtime.RestartWakeOf(Here).WaitAsync(Patience, Ct);

        if (starts)
        {
            await StartedOnceAsync(back);
        }
        else
        {
            await Task.Delay(300, Ct);
            Assert.Equal(0, Starts(back));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancelled_while_its_machine_is_away_it_starts_the_agent_when_the_machine_is_back(bool brokerStartsAgain)
    {
        var broker = await LoopbackBroker.StartOnAsync(Store, Ct);

        try
        {
            await RegisterAsync(broker);
            await using (var node = await JoinAsync(broker))
            {
                await PlaceAsync(node, 1, Old);
                _ = await broker.ConnectAsOperator().StartMoveAsync(Billing, cancellationToken: Ct);
                await OweAsync(broker);
            }

            for (var tries = 0; tries < 100 && (await RowAsync(broker)).Move.Step != Wire.MoveStep.NoNode; tries++)
            {
                await Task.Delay(50, Ct);
            }

            Assert.True((await broker.ConnectAsOperator().CancelMoveAsync(Billing, cancellationToken: Ct)).Changed);
            Assert.Empty((await RowAsync(broker)).HeldUtc);

            if (brokerStartsAgain)
            {
                await broker.DisposeAsync();
                broker = await LoopbackBroker.StartOnAsync(Store, Ct);
                Assert.Empty((await RowAsync(broker)).HeldUtc);
            }

            await using var back = await JoinAsync(broker);
            await StartedOnceAsync(back);
        }
        finally
        {
            await broker.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task It_says_whether_the_agent_is_still_frozen_when_it_ends(bool frozenBefore)
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisterAsync(broker);
        await using var node = await JoinAsync(broker);
        await PlaceAsync(node, 1, Old);
        var person = broker.ConnectAsOperator();

        if (frozenBefore)
        {
            _ = await person.StopAsync(new Wire.StopRequest { Agent = Agent }, cancellationToken: Ct);
        }

        _ = await person.StartMoveAsync(Billing, cancellationToken: Ct);
        Assert.Equal(frozenBefore, (await RowAsync(broker)).Move.StaysStopped);

        _ = await person.CancelMoveAsync(Billing, cancellationToken: Ct);
        Assert.Equal(frozenBefore, (await RowAsync(broker)).HeldUtc.Length > 0);
    }

    [Fact]
    public async Task A_freeze_made_before_it_stands_when_it_ends_after_the_broker_started_again_and_nothing_starts_the_agent()
    {
        // Review, lens 3 run 8 on 33a8428b: told that it stays frozen, the person restarted the machine, and the end of the move started it.
        await using (var first = await LoopbackBroker.StartOnAsync(Store, Ct))
        {
            await RegisterAsync(first);
            await using var node = await JoinAsync(first);
            await PlaceAsync(node, 1, Old);
            _ = await first.ConnectAsOperator().StopAsync(new Wire.StopRequest { Agent = Agent }, cancellationToken: Ct);
            _ = await first.ConnectAsOperator().StartMoveAsync(Billing, cancellationToken: Ct);
        }

        await using var second = await LoopbackBroker.StartOnAsync(Store, Ct);
        await using var again = await JoinAsync(second);
        await PlaceAsync(again, 1, Old);
        Assert.True((await RowAsync(second)).Move.StaysStopped);

        await PlaceAsync(again, 2, New, found: true);

        Assert.Null((await RowAsync(second)).Move);
        Assert.NotEmpty((await RowAsync(second)).HeldUtc);
        Assert.Equal(0, Starts(again));
        Assert.Equal(
            Parley.Core.WakeOutcome.Stopped,
            second.Runtime.RequestAttentionForMail(Parley.Core.AgentName.Create(Agent), "after the move"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_checkout_enrolled_afresh_in_the_same_folder_typed_in_another_case_is_listened_to(bool anyCase)
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);

        await using (await AttachedClient.AttachAsync(broker, Agent, Old, Ct, identity: Guid.NewGuid().ToString()))
        {
        }

        await broker.WaitUntilDetachedAsync(Agent, Patience);
        await using var node = await JoinAsync(broker);
        _ = await node.Nodes.ReportPlacesAsync(
            new Wire.PlacesReport
            {
                Machine = Here, Sequence = 1, AnyCase = anyCase,
                Places = { new Wire.AgentPlace { Agent = Agent, Identity = Guid.NewGuid().ToString(), Folder = "c:/SRC/billing" } },
            },
            cancellationToken: Ct);

        // Where case tells folders apart it is another checkout, and nothing says where the agent is, so it can't be moved.
        var start = async () => (await broker.ConnectAsOperator().StartMoveAsync(Billing, cancellationToken: Ct)).Changed;

        if (anyCase)
        {
            Assert.True(await start());
        }
        else
        {
            _ = await Assert.ThrowsAsync<RpcException>(start);
        }
    }

    [Fact]
    public async Task It_is_refused_where_nothing_could_say_the_folder_is_free()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisterAsync(broker);
        var person = broker.ConnectAsOperator();

        var away = await Assert.ThrowsAsync<RpcException>(async () => await person.StartMoveAsync(Billing, cancellationToken: Ct));
        Assert.Contains("is not connected", away.Status.Detail, StringComparison.Ordinal);

        await using var node = await JoinAsync(broker);
        await PlaceAsync(node, 1, Old);
        await MissingAsync(node, 2);

        var gone = await Assert.ThrowsAsync<RpcException>(async () => await person.StartMoveAsync(Billing, cancellationToken: Ct));
        Assert.Contains("parley enroll .", gone.Status.Detail, StringComparison.Ordinal);
        Assert.Empty((await RowAsync(broker)).HeldUtc);
    }

    [Theory]
    [InlineData(false, Wire.WakeOutcome.BeingMoved)]
    [InlineData(true, Wire.WakeOutcome.Stopped)] // the move's end does not start it, so its sender is not told to wait for that
    public async Task Work_for_it_and_a_start_of_it_are_told_of_the_move_and_never_to_unfreeze_it(bool frozenBefore, Wire.WakeOutcome told)
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisterAsync(broker);
        await using var node = await JoinAsync(broker);
        await PlaceAsync(node, 1, Old);
        var person = broker.ConnectAsOperator();

        if (frozenBefore)
        {
            _ = await person.StopAsync(new Wire.StopRequest { Agent = Agent }, cancellationToken: Ct);
        }

        _ = await person.StartMoveAsync(Billing, cancellationToken: Ct);

        await using var docs = await AttachedClient.AttachAsync(broker, "docs@alpha", cancellationToken: Ct);
        var sent = await docs.Client.RequestAsync(Requests.Open("docs@alpha", Agent, "while it is moved", "c1"), cancellationToken: Ct);

        Assert.Equal(told, Assert.Single(sent.Outcomes).Wake);

        var refused = await Assert.ThrowsAsync<RpcException>(
            async () => await person.StartAsync(new Wire.StartRequest { Agent = Agent }, cancellationToken: Ct));

        Assert.Contains("its repository is moved", refused.Status.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("nfreeze", refused.Status.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_start_that_dies_before_its_node_looks_again_does_not_leave_it_stopping_for_good()
    {
        // Review, lens 1 run 1 on 7271a279: another project's work started it, the process ended between two of the node's looks, and
        // the node, for which nothing had changed, said nothing more.
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisterAsync(broker);
        await using var node = await JoinAsync(broker);
        await PlaceAsync(node, 1, Old);
        _ = await broker.ConnectAsOperator().StartMoveAsync(Billing, cancellationToken: Ct);
        var first = await AskedAsync(node);
        await PlaceAsync(node, 2, Old, answers: first);
        Assert.Equal(Wire.MoveStep.Safe, (await RowAsync(broker)).Move.Step);

        _ = await node.Nodes.ReportLaunchAsync(
            new Wire.LaunchReport { Machine = Here, Agent = Agent, Token = "one-launch", Sequence = 3 }, cancellationToken: Ct);
        Assert.Equal(Wire.MoveStep.Stopping, (await RowAsync(broker)).Move.Step);

        await PlaceAsync(node, 4, Old, answers: await AskedAsync(node, but: first));
        Assert.Equal(Wire.MoveStep.Safe, (await RowAsync(broker)).Move.Step);
    }

    [Fact]
    public async Task It_is_not_safe_while_a_session_may_only_be_on_its_way_back()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct, restartWakeDelay: TimeSpan.FromHours(1));
        await RegisterAsync(broker);
        await using var node = await JoinAsync(broker);
        await PlaceAsync(node, 1, Old);
        _ = await broker.ConnectAsOperator().StartMoveAsync(Billing, cancellationToken: Ct);
        await PlaceAsync(node, 2, Old, answers: await AskedAsync(node));

        Assert.Equal(Wire.MoveStep.Stopping, (await RowAsync(broker)).Move.Step);

        broker.Runtime.RestartWakeDelay = TimeSpan.Zero;
        Assert.Equal(Wire.MoveStep.Safe, (await RowAsync(broker)).Move.Step);
    }

    [Theory]
    [InlineData(New, true, false, false)]
    [InlineData(New, false, false, false)]
    [InlineData("c:/SRC/billing", true, false, true)]
    [InlineData("c:/SRC/billing", false, false, true)]
    [InlineData(New, true, true, true)]
    public async Task Its_freeze_stops_what_works_in_the_old_folder_and_not_what_another_project_started_in_the_new_one(
        string folder, bool attachedFirst, bool frozenBefore, bool stops)
    {
        // Review, lens 1 run 21 on 58fbf704: a project whose broker had been away stopped the agent another one had started in its new folder.
        var identity = Guid.NewGuid().ToString();
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using (await AttachedClient.AttachAsync(broker, Agent, Old, Ct, identity: identity))
        {
        }

        await broker.WaitUntilDetachedAsync(Agent, Patience);
        await using var node = await JoinAsync(broker);
        await PlaceAsync(node, 1, Old);

        if (frozenBefore)
        {
            _ = await broker.ConnectAsOperator().StopAsync(new Wire.StopRequest { Agent = Agent }, cancellationToken: Ct);
        }

        Assert.True((await broker.ConnectAsOperator().StartMoveAsync(Billing, cancellationToken: Ct)).Changed);

        Task<AttachedClient> AttachAsync() => AttachedClient.AttachAsync(broker, Agent, folder, Ct, identity: identity, launchToken: "t-1");
        async Task LaunchAsync() => _ = await node.Nodes.ReportLaunchAsync(
            new Wire.LaunchReport { Machine = Here, Agent = Agent, Token = "t-1", Sequence = 2 }, cancellationToken: Ct);

        if (!attachedFirst)
        {
            await LaunchAsync();
        }

        await using var session = await AttachAsync();

        if (attachedFirst)
        {
            await LaunchAsync();
        }

        bool Stopped() => node.Commands.Any(command => command.CommandCase == Wire.NodeCommand.CommandOneofCase.Stop);

        for (var tries = 0; tries < (stops ? 100 : 10) && !Stopped(); tries++)
        {
            await Task.Delay(50, Ct);
        }

        Assert.Equal(stops, Stopped());
    }

    [Theory]
    [InlineData(New, false, 0)]
    [InlineData(New, true, 0)]
    [InlineData(Old, false, 1)]
    [InlineData(Old, true, 1)]
    public async Task Its_end_has_an_agent_started_again_only_when_its_freeze_was_stopping_it(string folder, bool cancel, int starts)
    {
        // Review, lens 1 run 22 on ef3ad74f: a process the freeze had left alone was noted as one its stop waited for, so the person's next
        // stop of it was followed by a start.
        var identity = Guid.NewGuid().ToString();
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using (await AttachedClient.AttachAsync(broker, Agent, Old, Ct, identity: identity))
        {
        }

        await broker.WaitUntilDetachedAsync(Agent, Patience);
        await OweAsync(broker);
        await using var node = await JoinAsync(broker);
        await PlaceAsync(node, 1, Old);
        Assert.True((await broker.ConnectAsOperator().StartMoveAsync(Billing, cancellationToken: Ct)).Changed);
        _ = await node.Nodes.ReportLaunchAsync(
            new Wire.LaunchReport { Machine = Here, Agent = Agent, Token = "t-1", Sequence = 2 }, cancellationToken: Ct);

        await using (await AttachedClient.AttachAsync(broker, Agent, folder, Ct, identity: identity, launchToken: "t-1"))
        {
            if (cancel)
            {
                Assert.True((await broker.ConnectAsOperator().CancelMoveAsync(Billing, cancellationToken: Ct)).Changed);
            }
            else
            {
                await PlaceAsync(node, 3, New, running: true);
            }

            Assert.Null((await RowAsync(broker)).Move);

            // The freeze's own stop is on its way to what works in the old folder. What works in the new one the person stops, later.
            if (folder == New)
            {
                await broker.Runtime.RestartWakeOf(Here).WaitAsync(Patience, Ct);
                Assert.True((await broker.ConnectAsOperator().StopAsync(new Wire.StopRequest { Agent = Agent }, cancellationToken: Ct)).Changed);
            }
        }

        await broker.WaitUntilDetachedAsync(Agent, Patience);

        for (var tries = 0; tries < (starts > 0 ? 100 : 10) && Starts(node) == 0; tries++)
        {
            await Task.Delay(50, Ct);
        }

        Assert.Equal(starts, Starts(node));
    }

    [Fact]
    public async Task A_retirement_ends_it()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisterAsync(broker);
        await using var node = await JoinAsync(broker);
        await PlaceAsync(node, 1, Old);
        var person = broker.ConnectAsOperator();
        _ = await person.StartMoveAsync(Billing, cancellationToken: Ct);

        _ = await person.RetireAsync(Billing, cancellationToken: Ct);

        Assert.Null((await RowAsync(broker)).Move);
        Assert.Empty((await RowAsync(broker)).HeldUtc);
    }

    [Theory]
    [InlineData(New, New)]
    [InlineData(null, Old)]
    public async Task The_registry_gives_the_folder_a_session_gave_and_the_nodes_where_it_gave_none_or_has_gone(string? gave, string attached)
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinAsync(broker);

        await using (await AttachedClient.AttachAsync(broker, Agent, workspace: gave, cancellationToken: Ct))
        {
            await PlaceAsync(node, 1, Old);
            Assert.Equal(attached, (await RowAsync(broker)).Workspace);
        }

        await broker.WaitUntilDetachedAsync(Agent, Patience);
        Assert.Equal(Old, (await RowAsync(broker)).Workspace);
    }

    [Fact]
    public async Task A_missing_folder_retires_nobody_and_is_said_since_the_first_time_through_a_start_of_the_broker()
    {
        string since;

        await using (var first = await LoopbackBroker.StartOnAsync(Store, Ct))
        {
            await RegisterAsync(first);
            await using var node = await JoinAsync(first);
            await MissingAsync(node, 1);

            var row = await RowAsync(first);
            Assert.Equal(Wire.AgentStatus.Active, row.Status);
            since = row.SetupProblem.SinceUtc;
        }

        await Task.Delay(50, Ct);
        await using var second = await LoopbackBroker.StartOnAsync(Store, Ct);
        await using var back = await JoinAsync(second);
        await MissingAsync(back, 1);
        Assert.Equal(since, (await RowAsync(second)).SetupProblem.SinceUtc);

        // Found, and gone again: that is another time.
        await MissingAsync(back, 2, missing: false);
        await Task.Delay(50, Ct);
        await MissingAsync(back, 3);
        Assert.NotEqual(since, (await RowAsync(second)).SetupProblem.SinceUtc);
    }

    [Fact]
    public async Task A_folder_a_new_run_of_the_node_finds_there_is_missing_since_the_next_time_it_goes()
    {
        // Review, lens 1 run 1 on 7271a279: it went, the node stopped, it came back, the node started and found it, and said nothing.
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisterAsync(broker);
        string since;

        await using (var first = await JoinAsync(broker))
        {
            await MissingAsync(first, 5);
            since = (await RowAsync(broker)).SetupProblem.SinceUtc;

            // Read before that and landed after it: it changes nothing.
            await PlaceAsync(first, 4, Old, found: true);
            await Task.Delay(50, Ct);
            await MissingAsync(first, 6);
            Assert.Equal(since, (await RowAsync(broker)).SetupProblem.SinceUtc);
        }

        for (var tries = 0; broker.Runtime.Nodes.Contains(Here) && tries < 100; tries++)
        {
            await Task.Delay(50, Ct);
        }

        await using var next = await JoinAsync(broker);
        await PlaceAsync(next, 1, Old, found: true);
        await MissingAsync(next, 2);
        Assert.NotEqual(since, (await RowAsync(broker)).SetupProblem.SinceUtc);
    }
}
