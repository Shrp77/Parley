using Grpc.Core;
using Parley.Broker;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Server.Tests;

/// <summary>
/// The person's stop of an agent: it lasts until they start it, and nothing else starts the agent meanwhile (SPEC.md §14, feature 079).
/// </summary>
/// <remarks>
/// <see cref="HoldingAnAgentTests"/> and <see cref="AHoldStandsWhateverTheAgentWasDoingTests"/> hold what every hold has in common,
/// and <see cref="StoppedThroughABrokerStartTests"/> what a start of the broker does to one.
/// </remarks>
[Integration]
public sealed class StoppingAnAgentTests
{
    private const string Here = "alpha";
    private const string Orders = "orders@alpha";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Briefly = TimeSpan.FromMilliseconds(300);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Wire.StopRequest Stop(bool now = false) => new() { Agent = Orders, Now = now };

    private static Wire.StartRequest Start() => new() { Agent = Orders };

    private static Wire.AgentRequest Agent => new() { Agent = Orders };

    // A node says so when nothing of the agent waits any more.
    private static Wire.TurnReport MemoryCameFree() =>
        new() { Machine = Here, Agent = Orders, Memory = new Wire.MemoryStanding { Sequence = 2 } };

    private static async Task RegisterAsync(LoopbackBroker broker)
    {
        await using (await AttachedClient.AttachAsync(broker, Orders, cancellationToken: Ct))
        {
        }

        await broker.WaitUntilDetachedAsync(Orders, Patience);
    }

    private static async Task<AttachedClient> LaunchedAsync(LoopbackBroker broker, JoinedNodeClient node, string token)
    {
        _ = await node.Nodes.ReportLaunchAsync(
            new Wire.LaunchReport { Machine = Here, Agent = Orders, Token = token }, cancellationToken: Ct);

        return await AttachedClient.AttachAsync(broker, Orders, cancellationToken: Ct, launchToken: token);
    }

    private static async Task<Wire.HoldReason> HeldForAsync(LoopbackBroker broker) =>
        (await broker.ConnectAsOperator().DescribeRegistryAsync(new Wire.Empty(), cancellationToken: Ct)).Rows
            .Single(row => row.Name == Orders).HeldFor;

    private static async Task<IReadOnlyList<Wire.StoppedAgents>> ToldAsync(JoinedNodeClient node, int count)
    {
        for (var tries = 0; tries < 100 && node.ToldStopped.Count < count; tries++)
        {
            await Task.Delay(20, Ct);
        }

        return node.ToldStopped;
    }

    [Fact]
    public async Task The_registry_counts_the_messages_a_stopped_agent_has_not_collected()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisterAsync(broker);
        await using var billing = await AttachedClient.AttachAsync(broker, "billing@alpha", cancellationToken: Ct);
        var person = broker.ConnectAsOperator();
        _ = await person.StopAsync(Stop(), cancellationToken: Ct);

        async Task<int> WaitingAsync(string agent) =>
            (await person.DescribeRegistryAsync(new Wire.Empty(), cancellationToken: Ct)).Rows.Single(row => row.Name == agent).MessagesWaiting;

        Assert.Equal(0, await WaitingAsync(Orders));

        _ = await billing.Client.RequestAsync(Requests.Open("billing@alpha", Orders, "one", "c1"), cancellationToken: Ct);
        _ = await billing.Client.RequestAsync(Requests.Open("billing@alpha", Orders, "two", "c2"), cancellationToken: Ct);

        Assert.Equal(2, await WaitingAsync(Orders));
        Assert.Equal(0, await WaitingAsync("billing@alpha"));
    }

    [Fact]
    public async Task A_start_ends_the_stop_and_starts_an_agent_that_owes_nothing()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["orders"], Ct, reportsTurns: true);
        await RegisterAsync(broker);
        var person = broker.ConnectAsOperator();

        Assert.True((await person.StopAsync(Stop(), cancellationToken: Ct)).Changed);
        Assert.False((await person.StopAsync(Stop(), cancellationToken: Ct)).Changed);
        Assert.Equal(Wire.HoldReason.Person, await HeldForAsync(broker));

        // The node hears of it, since it may serve another project that would start the agent (FR-004).
        Assert.Equal(Orders, Assert.Single((await ToldAsync(node, 1))[^1].Agents).Agent);

        _ = await node.CountCommandsAsync(Briefly);
        var before = node.Commands.Count(command => command.CommandCase == Wire.NodeCommand.CommandOneofCase.Start);
        var started = await person.StartAsync(Start(), cancellationToken: Ct);

        Assert.Equal(0, before);
        Assert.True(started.Changed);
        Assert.True(started.NoLongerStopped);
        Assert.Equal(Wire.HoldReason.Unspecified, await HeldForAsync(broker));
        Assert.Empty((await ToldAsync(node, 2))[^1].Agents);
        _ = await node.CountCommandsAsync(Briefly);
        Assert.Single(node.Commands, command => command.CommandCase == Wire.NodeCommand.CommandOneofCase.Start);
    }

    [Fact]
    public async Task Ending_the_stop_alone_starts_an_agent_only_for_what_waits_for_it()
    {
        // What a surface asks of every project but one, so that one start is made of an agent that serves several (FR-004).
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["orders"], Ct, reportsTurns: true);
        await RegisterAsync(broker);
        var person = broker.ConnectAsOperator();
        var end = new Wire.StartRequest { Agent = Orders, EndStopOnly = true };

        Assert.False((await person.StartAsync(end, cancellationToken: Ct)).Changed);

        _ = await person.StopAsync(Stop(), cancellationToken: Ct);
        Assert.True((await person.StartAsync(end, cancellationToken: Ct)).Changed);
        _ = await node.CountCommandsAsync(Briefly);
        Assert.DoesNotContain(node.Commands, command => command.CommandCase == Wire.NodeCommand.CommandOneofCase.Start);

        _ = await person.StopAsync(Stop(), cancellationToken: Ct);
        await using var docs = await AttachedClient.AttachAsync(broker, "docs@alpha", cancellationToken: Ct);
        _ = await docs.Client.RequestAsync(Requests.Open("docs@alpha", Orders, "while you are stopped", "c1"), cancellationToken: Ct);

        Assert.True((await person.StartAsync(end, cancellationToken: Ct)).Changed);
        _ = await node.CountCommandsAsync(Briefly);
        Assert.Single(node.Commands, command => command.CommandCase == Wire.NodeCommand.CommandOneofCase.Start);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_node_is_asked_to_end_its_process_after_the_turn_or_now_and_the_last_way_asked_is_sent_too(bool now)
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["orders"], Ct, reportsTurns: true);
        await using var agent = await LaunchedAsync(broker, node, "t-1");
        var person = broker.ConnectAsOperator();

        var stopped = await person.StopAsync(Stop(now), cancellationToken: Ct);

        Assert.True(stopped.Changed);
        Assert.Equal("stopping", stopped.Process);

        var command = await node.WaitForCommandAsync(Patience);

        Assert.Equal(Wire.NodeCommand.CommandOneofCase.Stop, command.CommandCase);
        Assert.Equal(now, command.Stop.Now);
        Assert.False(command.Stop.Restart);

        // Let finish first and cut off afterwards, which changes no hold and still has to reach the node (US1.5).
        Assert.False((await person.StopAsync(Stop(now: true), cancellationToken: Ct)).Changed);
        Assert.True((await node.WaitForCommandAsync(Patience)).Stop.Now);
    }

    [Fact]
    public async Task Carrying_on_ends_the_stop_and_tells_the_node_before_anything_starts_the_agent()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["orders"], Ct, reportsTurns: true);
        await using var agent = await LaunchedAsync(broker, node, "t-1");
        var person = broker.ConnectAsOperator();

        // Not stopped: there is nothing to take back.
        Assert.False((await person.CarryOnAsync(Agent, cancellationToken: Ct)).Changed);

        _ = await person.StopAsync(Stop(), cancellationToken: Ct);
        _ = await node.WaitForCommandAsync(Patience);

        Assert.True((await person.CarryOnAsync(Agent, cancellationToken: Ct)).Changed);

        var command = await node.WaitForCommandAsync(Patience);

        Assert.Equal(Wire.NodeCommand.CommandOneofCase.CarryOn, command.CommandCase);
        Assert.Equal(Orders, command.CarryOn.Agent);
        Assert.Equal(Wire.HoldReason.Unspecified, await HeldForAsync(broker));

        // The next stop of the same process is sent, though one was asked of it before.
        _ = await person.StopAsync(Stop(), cancellationToken: Ct);
        Assert.Equal(Wire.NodeCommand.CommandOneofCase.Stop, (await node.WaitForCommandAsync(Patience)).CommandCase);
    }

    [Fact]
    public async Task Carrying_on_one_whose_process_has_gone_leaves_it_stopped()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["orders"], Ct, reportsTurns: true);

        await using (await LaunchedAsync(broker, node, "t-1"))
        {
            _ = await broker.ConnectAsOperator().StopAsync(Stop(), cancellationToken: Ct);
        }

        await broker.WaitUntilDetachedAsync(Orders, Patience);

        Assert.False((await broker.ConnectAsOperator().CarryOnAsync(Agent, cancellationToken: Ct)).Changed);
        Assert.Equal(Wire.HoldReason.Person, await HeldForAsync(broker));
    }

    [Fact]
    public async Task Carried_on_as_its_turn_ended_it_is_started_again_for_what_waits()
    {
        // The node had begun to end the process as the person took the stop back, so it goes all the same (plan 079, D4).
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["orders"], Ct, reportsTurns: true);
        await using var docs = await AttachedClient.AttachAsync(broker, "docs@alpha", cancellationToken: Ct);
        var person = broker.ConnectAsOperator();

        await using (await LaunchedAsync(broker, node, "t-1"))
        {
            _ = await person.StopAsync(Stop(), cancellationToken: Ct);
            _ = await docs.Client.RequestAsync(Requests.Open("docs@alpha", Orders, "while you are stopping", "c1"), cancellationToken: Ct);
            Assert.True((await person.CarryOnAsync(Agent, cancellationToken: Ct)).Changed);
        }

        await broker.WaitUntilDetachedAsync(Orders, Patience);

        for (var tries = 0; tries < 100 && node.Commands[^1].CommandCase != Wire.NodeCommand.CommandOneofCase.Start; tries++)
        {
            await Task.Delay(20, Ct);
        }

        Assert.Single(node.Commands, command => command.CommandCase == Wire.NodeCommand.CommandOneofCase.Start);
    }

    [Theory]
    [InlineData("left")] // a process a node that is gone left running
    [InlineData("memory")] // its start waited for memory
    [InlineData("poll")] // a closure poll waits for its vote
    [InlineData("mail")]
    public async Task Nothing_that_comes_free_or_waits_starts_a_stopped_agent(string what)
    {
        var always = BrokerOptions.Default with { ResumePolicy = ResumePolicy.Always };
        await using var broker = await LoopbackBroker.StartAsync(Ct, options: always);
        await using var docs = await AttachedClient.AttachAsync(broker, "docs@alpha", cancellationToken: Ct);
        await RegisterAsync(broker);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["orders"], Ct, reportsTurns: true);
        var person = broker.ConnectAsOperator();

        if (what == "left")
        {
            await using (await AttachedClient.AttachAsync(
                broker, Orders, cancellationToken: Ct, launchToken: "from-a-node-that-is-gone", processId: 4242))
            {
                _ = await docs.Client.RequestAsync(Requests.Open("docs@alpha", Orders, "read this", "c1"), cancellationToken: Ct);
                Assert.Equal("left_running", (await person.StopAsync(Stop(), cancellationToken: Ct)).Process);
            }

            await broker.WaitUntilDetachedAsync(Orders, Patience);
        }
        else
        {
            _ = await person.StopAsync(Stop(), cancellationToken: Ct);
            _ = await docs.Client.RequestAsync(Requests.Open("docs@alpha", Orders, "read this", "c1"), cancellationToken: Ct);

            if (what == "poll")
            {
                _ = await docs.Client.ConcludeAsync(
                    new Wire.ConcludeRequest { From = "docs@alpha", ConversationId = "c1", Vote = Wire.Vote.Done }, cancellationToken: Ct);
            }

            if (what == "memory")
            {
                var waits = MemoryCameFree();
                waits.Memory.Sequence = 1;
                waits.Memory.Wait = new Wire.MemoryWait { SinceUtc = "2026-12-20T09:00:00.000Z", FreeBytes = 2, NeedsBytes = 8 };
                _ = await node.Nodes.ReportTurnAsync(waits, cancellationToken: Ct);
                _ = await node.Nodes.ReportTurnAsync(
                    MemoryCameFree(), cancellationToken: Ct);
            }
        }

        _ = await broker.Runtime.TickAsync(Ct);
        _ = await node.CountCommandsAsync(Briefly);

        Assert.DoesNotContain(
            node.Commands,
            command => command.CommandCase is Wire.NodeCommand.CommandOneofCase.Start or Wire.NodeCommand.CommandOneofCase.Turn);
        Assert.Equal(Wire.HoldReason.Person, await HeldForAsync(broker));
    }

    [Fact]
    public async Task A_stop_with_no_node_joined_is_recorded_and_the_node_is_told_as_it_joins()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisterAsync(broker);

        Assert.True((await broker.ConnectAsOperator().StopAsync(Stop(), cancellationToken: Ct)).Changed);

        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["orders"], Ct, reportsTurns: true);

        Assert.Equal(Orders, Assert.Single(node.ToldStoppedAsItJoined.Agents).Agent);
    }

    [Fact]
    public async Task A_restart_of_a_stopped_agent_is_refused_and_the_words_say_to_start_it()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisterAsync(broker);
        var person = broker.ConnectAsOperator();
        _ = await person.StopAsync(Stop(), cancellationToken: Ct);

        var refused = await Assert.ThrowsAsync<RpcException>(async () => await person.RestartAsync(Stop(), cancellationToken: Ct));

        Assert.Equal(StatusCode.FailedPrecondition, refused.StatusCode);
        Assert.Contains("Start it instead", refused.Status.Detail, StringComparison.Ordinal);
    }
}
