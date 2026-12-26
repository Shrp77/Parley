using System.Globalization;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Server.Tests;

/// <summary>A node's word on why an agent's runner cannot take turns (SPEC.md §11.6), as the registry carries it.</summary>
/// <remarks>
/// Held in memory with the node that said it, like a running turn. The runner answering clears it, the node's latest reading
/// wins whichever lands last, and the node leaving takes it along.
/// </remarks>
[Integration]
public sealed class RunnerProblemReportingTests
{
    private const string Here = "m1";
    private const string Agent = "billing@m1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Wire.RunnerProblem SignedOut(string message = "Please run /login") =>
        new() { Kind = Wire.RunnerProblemKind.SignedOut, Message = message };

    private static async Task SayAsync(
        JoinedNodeClient node, long sequence, Wire.RunnerProblem? problem, string machine = Here) =>
        _ = await node.Nodes.ReportTurnAsync(
            new Wire.TurnReport
            {
                Machine = machine,
                Agent = Agent,
                Runner = new Wire.RunnerStanding { RunnerProblem = problem, Sequence = sequence },
            },
            cancellationToken: Ct);

    private static async Task<Wire.RunnerProblem?> ProblemAsync(LoopbackBroker broker) =>
        (await broker.ConnectAsOperator().DescribeRegistryAsync(new Wire.Empty(), cancellationToken: Ct)).Rows
        .Single(row => row.Name == Agent).RunnerProblem;

    private static async Task<AttachedClient> LaunchedAsync(LoopbackBroker broker, JoinedNodeClient node)
    {
        _ = await node.Nodes.ReportLaunchAsync(
            new Wire.LaunchReport { Machine = Here, Agent = Agent, Token = "t-1" }, cancellationToken: Ct);

        return await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct, launchToken: "t-1");
    }

    [Fact]
    public async Task It_stands_until_the_runner_answers_and_a_late_report_does_not_bring_it_back()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        await using var agent = await LaunchedAsync(broker, node);

        Assert.Null(await ProblemAsync(broker));

        await SayAsync(node, 1, SignedOut("Please\nrun /login"));
        var said = await ProblemAsync(broker);

        Assert.Equal(Wire.RunnerProblemKind.SignedOut, said?.Kind);
        Assert.Equal("Please run /login", said?.Message);
        Assert.NotEmpty(said!.SinceUtc);

        // The same again keeps when it was first heard.
        await SayAsync(node, 3, SignedOut("Please run /login"));
        Assert.Equal(said.SinceUtc, (await ProblemAsync(broker))?.SinceUtc);

        await SayAsync(node, 4, problem: null);
        Assert.Null(await ProblemAsync(broker));

        // An earlier reading, landing late.
        await SayAsync(node, 3, SignedOut());
        Assert.Null(await ProblemAsync(broker));
    }

    [Fact]
    public async Task A_limits_reset_travels_and_a_reason_the_broker_does_not_know_changes_nothing()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        await using var agent = await LaunchedAsync(broker, node);

        var resets = DateTimeOffset.UtcNow.AddHours(2).ToString("O", CultureInfo.InvariantCulture);
        await SayAsync(node, 2, new Wire.RunnerProblem { Kind = Wire.RunnerProblemKind.UsageLimit, ResetsUtc = resets });
        Assert.Equal(resets, (await ProblemAsync(broker))?.ResetsUtc);

        // Not taken as the runner working, either: the report is ignored whole.
        await SayAsync(node, 3, new Wire.RunnerProblem { Kind = (Wire.RunnerProblemKind)99, Message = "new" });
        Assert.Equal(Wire.RunnerProblemKind.UsageLimit, (await ProblemAsync(broker))?.Kind);
    }

    [Fact]
    public async Task Only_the_agents_own_node_is_heard_and_one_open_outside_Parley_shows_none()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        await using var other = await JoinedNodeClient.JoinAsync(broker, "m2", ["billing"], Ct, reportsTurns: true);

        await using (await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct))
        {
            await SayAsync(node, 1, SignedOut());
            Assert.Null(await ProblemAsync(broker));
        }

        await using var agent = await LaunchedAsync(broker, node);

        await SayAsync(node, 2, problem: null);
        await SayAsync(other, 3, SignedOut(), machine: "m2");
        Assert.Null(await ProblemAsync(broker));
    }

    [Fact]
    public async Task A_node_that_leaves_takes_it_along()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        await using var agent = await LaunchedAsync(broker, node);

        await SayAsync(node, 1, SignedOut());
        Assert.NotNull(await ProblemAsync(broker));

        await node.DisposeAsync();

        // With no node joined nothing is reported whatever is held, so it is read once one is joined again and has said it
        // still runs the process.
        JoinedNodeClient? back = null;

        for (var tries = 0; tries < 50 && back is null; tries++)
        {
            try
            {
                back = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
            }
            catch (Grpc.Core.RpcException refused) when (refused.StatusCode == Grpc.Core.StatusCode.AlreadyExists)
            {
                await Task.Delay(100, Ct);
            }
        }

        Assert.NotNull(back);
        await using var rejoined = back;
        _ = await rejoined.Nodes.ReportLaunchAsync(
            new Wire.LaunchReport { Machine = Here, Agent = Agent, Token = "t-1" }, cancellationToken: Ct);

        Assert.Null(await ProblemAsync(broker));

        await SayAsync(rejoined, 2, SignedOut());
        Assert.NotNull(await ProblemAsync(broker));
    }

    [Fact]
    public async Task A_persons_stop_clears_it_once_the_process_has_gone_and_a_restart_keeps_it_until_the_new_process_says()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        var agent = await LaunchedAsync(broker, node);
        var operators = broker.ConnectAsOperator();

        await SayAsync(node, 1, SignedOut());
        _ = await operators.RestartAsync(new Wire.StopRequest { Agent = Agent, Because = "try" }, cancellationToken: Ct);
        Assert.NotNull(await ProblemAsync(broker));

        // While the stopped process is going its row reads running, and a reason gone would read as Claude working again.
        _ = await operators.StopAsync(new Wire.StopRequest { Agent = Agent, Because = "enough" }, cancellationToken: Ct);
        Assert.NotNull(await ProblemAsync(broker));

        // Once it has gone no process is left to try, so nothing would ever clear it: the banner would outlast the cause.
        await agent.DisposeAsync();
        await GoneAsync(broker);
    }

    [Fact]
    public async Task A_restart_asked_after_a_stop_keeps_it_when_the_stopped_process_goes()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        var agent = await LaunchedAsync(broker, node);
        var operators = broker.ConnectAsOperator();

        await SayAsync(node, 1, SignedOut());
        _ = await operators.StopAsync(new Wire.StopRequest { Agent = Agent, Because = "enough" }, cancellationToken: Ct);
        _ = await operators.RestartAsync(new Wire.StopRequest { Agent = Agent, Because = "try" }, cancellationToken: Ct);

        // The node does the latest ending asked: a process follows, so the reason stands until it says.
        await agent.DisposeAsync();
        await GoneFromTheBrokerAsync(broker);
        Assert.NotNull(await ProblemAsync(broker));
    }

    [Fact]
    public async Task A_stopped_process_that_goes_after_the_next_one_started_does_not_take_the_new_ones_reason()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        var agent = await LaunchedAsync(broker, node);

        await SayAsync(node, 1, SignedOut());
        _ = await broker.ConnectAsOperator().StopAsync(new Wire.StopRequest { Agent = Agent, Because = "enough" }, cancellationToken: Ct);

        // The person starts it again before the broker has heard the stopped process go, and the new one's runner says.
        _ = await node.Nodes.ReportLaunchAsync(
            new Wire.LaunchReport { Machine = Here, Agent = Agent, Token = "t-2", Sequence = 2, FreshStart = true },
            cancellationToken: Ct);
        await SayAsync(node, 3, SignedOut());

        await agent.DisposeAsync();
        await GoneFromTheBrokerAsync(broker);
        Assert.NotNull(await ProblemAsync(broker));
    }

    // Nothing else is visible to wait on when the reason must stay, so this waits until the registry no longer shows the
    // stopped process as connected.
    private static async Task GoneFromTheBrokerAsync(LoopbackBroker broker)
    {
        var operators = broker.ConnectAsOperator();

        for (var tries = 0; tries < 100; tries++)
        {
            var row = (await operators.DescribeRegistryAsync(new Wire.Empty(), cancellationToken: Ct)).Rows.Single(r => r.Name == Agent);

            if (!row.Connected)
            {
                // The session is dropped before the rest of the release runs, so give that a moment to finish.
                await Task.Delay(500, Ct);
                return;
            }

            await Task.Delay(50, Ct);
        }

        Assert.Fail("The broker never heard the stopped process go.");
    }

    // The broker hears that a process went when its stream ends, a moment after the client lets go of it.
    private static async Task GoneAsync(LoopbackBroker broker)
    {
        for (var tries = 0; tries < 100 && await ProblemAsync(broker) is not null; tries++)
        {
            await Task.Delay(50, Ct);
        }

        Assert.Null(await ProblemAsync(broker));
    }

    [Fact]
    public async Task The_last_turn_of_a_process_a_person_stopped_does_not_hand_its_reason_to_the_next_one()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        var agent = await LaunchedAsync(broker, node);

        await SayAsync(node, 1, SignedOut());
        _ = await broker.ConnectAsOperator().StopAsync(new Wire.StopRequest { Agent = Agent, Because = "enough" }, cancellationToken: Ct);

        // The turn the stop waited for fails, says so, and the process goes.
        await SayAsync(node, 2, SignedOut());
        await agent.DisposeAsync();
        await GoneAsync(broker);

        // Its node's report of that turn, held up, lands after it went.
        await SayAsync(node, 2, SignedOut());

        // The person signs in and starts it again: the node says it is a start, in every project it is in.
        _ = await node.Nodes.ReportLaunchAsync(
            new Wire.LaunchReport { Machine = Here, Agent = Agent, Token = "t-2", Sequence = 3, FreshStart = true },
            cancellationToken: Ct);
        await using var again = await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct, launchToken: "t-2");
        Assert.Null(await ProblemAsync(broker));

        // What the new process's runner says is heard.
        await SayAsync(node, 4, SignedOut());
        Assert.NotNull(await ProblemAsync(broker));
    }

    [Fact]
    public async Task A_restart_keeps_the_reason_until_the_new_process_says()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        var agent = await LaunchedAsync(broker, node);

        await SayAsync(node, 1, SignedOut());
        await agent.DisposeAsync();

        // The node's own retry, or a person's restart: not a start.
        _ = await node.Nodes.ReportLaunchAsync(
            new Wire.LaunchReport { Machine = Here, Agent = Agent, Token = "t-2", Sequence = 2 }, cancellationToken: Ct);
        await using var again = await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct, launchToken: "t-2");
        Assert.NotNull(await ProblemAsync(broker));

        await SayAsync(node, 3, problem: null);
        Assert.Null(await ProblemAsync(broker));
    }

    [Fact]
    public async Task A_stop_asked_between_the_two_processes_of_its_nodes_retry_still_reaches_the_node()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        var agent = await LaunchedAsync(broker, node);

        await SayAsync(node, 1, SignedOut());

        // The node's retry has ended the first process and not yet started the second: nothing is attached.
        await agent.DisposeAsync();
        await GoneFromTheBrokerAsync(broker);

        var reply = await broker.ConnectAsOperator().StopAsync(new Wire.StopRequest { Agent = Agent, Because = "enough" }, cancellationToken: Ct);
        Assert.False(reply.Changed);

        var command = await node.WaitForCommandAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(Wire.NodeCommand.CommandOneofCase.Stop, command.CommandCase);
        Assert.False(command.Stop.Restart);
        Assert.Null(await ProblemAsync(broker));
    }
}
