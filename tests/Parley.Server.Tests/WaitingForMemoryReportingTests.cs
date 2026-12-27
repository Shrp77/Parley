using Xunit;
using Wire = Parley.Transport;

namespace Parley.Server.Tests;

/// <summary>A node's word that an agent waits for memory (feature 078, SPEC.md §11.6): what the registry says, and what a person's
/// Start anyway asks of the node.</summary>
[Integration]
public sealed class WaitingForMemoryReportingTests
{
    private const string Here = "m1";
    private const string Agent = "billing@m1";
    private const string Since = "2026-12-25T19:20:00.0000000+00:00";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task SayAsync(JoinedNodeClient node, long sequence, Wire.MemoryWait? wait) =>
        _ = await node.Nodes.ReportTurnAsync(
            new Wire.TurnReport { Machine = Here, Agent = Agent, Memory = new Wire.MemoryStanding { Wait = wait, Sequence = sequence } },
            cancellationToken: Ct);

    private static Wire.MemoryWait Waits(long free = 2) => new() { SinceUtc = Since, FreeBytes = free, NeedsBytes = 8 };

    private static async Task<Wire.MemoryWait?> OnTheRowAsync(LoopbackBroker broker) =>
        (await broker.ConnectAsOperator().DescribeRegistryAsync(new Wire.Empty(), cancellationToken: Ct)).Rows.Single(row => row.Name == Agent).MemoryWait;

    private static async Task RegisteredAsync(LoopbackBroker broker)
    {
        await using (await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct))
        {
        }

        for (var tries = 0; tries < 100 && await ConnectedAsync(); tries++)
        {
            await Task.Delay(50, Ct);
        }

        async Task<bool> ConnectedAsync() => (await broker.ConnectAsOperator().DescribeRegistryAsync(new Wire.Empty(), cancellationToken: Ct))
            .Rows.Single(row => row.Name == Agent).Connected;
    }

    [Fact]
    public async Task It_stands_on_the_row_until_it_is_over_and_a_late_report_changes_nothing()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisteredAsync(broker);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);

        Assert.Null(await OnTheRowAsync(broker));

        await SayAsync(node, 5, Waits(free: 3));
        await SayAsync(node, 4, Waits(free: 1));
        Assert.Equal((3L, 8L), await OnTheRowAsync(broker) is { } wait ? (wait.FreeBytes, wait.NeedsBytes) : default);

        // One with no time is no wait, and ends none.
        await SayAsync(node, 6, new Wire.MemoryWait { SinceUtc = "soon", FreeBytes = 9, NeedsBytes = 9 });
        Assert.Equal(3L, (await OnTheRowAsync(broker))?.FreeBytes);

        await SayAsync(node, 7, wait: null);
        await SayAsync(node, 5, Waits());
        Assert.Null(await OnTheRowAsync(broker));
    }

    [Fact]
    public async Task It_goes_with_the_node_that_said_it()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisteredAsync(broker);

        await using (var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true))
        {
            await SayAsync(node, 5, Waits());
            Assert.NotNull(await OnTheRowAsync(broker));
        }

        for (var tries = 0; tries < 100 && await OnTheRowAsync(broker) is not null; tries++)
        {
            await Task.Delay(50, Ct);
        }

        // Not hidden by the node being away only: it is not said again when one joins that has said nothing.
        await using var next = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        Assert.Null(await OnTheRowAsync(broker));
    }

    [Fact]
    public async Task Start_anyway_asks_only_while_something_waits_and_never_ends_a_stop()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisteredAsync(broker);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        var person = broker.ConnectAsOperator();
        var anyway = new Wire.StartRequest { Agent = Agent, Because = "a person asked", Anyway = true };

        Assert.False((await person.StartAsync(anyway, cancellationToken: Ct)).Changed);

        await SayAsync(node, 1, Waits());
        Assert.True((await person.StartAsync(anyway, cancellationToken: Ct)).Changed);

        // Pressed on a page left open from before the stop (review, lens 3 run 1 on ff24de61).
        _ = await person.StopAsync(new Wire.StopRequest { Agent = Agent }, cancellationToken: Ct);
        Assert.False((await person.StartAsync(anyway, cancellationToken: Ct)).NoLongerStopped);
        Assert.Equal(
            Wire.HoldReason.Person,
            Assert.Single((await person.DescribeRegistryAsync(new Wire.Empty(), cancellationToken: Ct)).Rows, row => row.Name == Agent).HeldFor);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the node's word crosses the session as it opens
    public async Task A_start_its_node_keeps_for_another_projects_stop_is_taken_back_when_somebody_opens_the_agent(bool openedFirst)
    {
        // The node made it beside that session once the stop ended (review, lens 2 run 2 on ff24de61).
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisteredAsync(broker);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);

        await using (var first = openedFirst ? await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct) : null)
        {
            _ = await node.Nodes.ReportTurnAsync(
                new Wire.TurnReport { Machine = Here, Agent = Agent, Setup = new Wire.SetupStanding { Sequence = 1, Kept = true } }, cancellationToken: Ct);

            await using var second = openedFirst ? null : await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct);
            var told = await node.WaitForCommandAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(Wire.NodeCommand.CommandOneofCase.ForgetWaiting, told.CommandCase);
            Assert.True(told.ForgetWaiting.StartOnly);
        }
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("hold")]
    [InlineData("retire")]
    [InlineData("purge")]
    public async Task What_a_node_kept_while_it_was_away_is_taken_back_when_it_says_so(string act)
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisteredAsync(broker);
        var person = broker.ConnectAsOperator();

        // No node is joined, so none can be told now.
        _ = act switch
        {
            "stop" => (object)await person.StopAsync(new Wire.StopRequest { Agent = Agent }, cancellationToken: Ct),
            "hold" => await person.HoldAsync(new Wire.AgentRequest { Agent = Agent }, cancellationToken: Ct),
            _ => await person.RetireAsync(new Wire.AgentRequest { Agent = Agent }, cancellationToken: Ct),
        };

        if (act == "purge")
        {
            _ = await person.PurgeAsync(new Wire.AgentRequest { Agent = Agent }, cancellationToken: Ct);
        }

        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        await SayAsync(node, 1, Waits());

        var told = await node.WaitForCommandAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(Wire.NodeCommand.CommandOneofCase.ForgetWaiting, told.CommandCase);
        Assert.False(told.ForgetWaiting.StartOnly);

        if (act == "stop")
        {
            // Asked for again, it may wait again.
            await SayAsync(node, 2, wait: null);
            _ = person.StartAsync(new Wire.StartRequest { Agent = Agent, Because = "a person asked" }, cancellationToken: Ct);
            Assert.Equal(Wire.NodeCommand.CommandOneofCase.Start, (await node.WaitForCommandAsync(TimeSpan.FromSeconds(5))).CommandCase);
            await SayAsync(node, 3, Waits());
            await Assert.ThrowsAsync<TimeoutException>(() => node.WaitForCommandAsync(TimeSpan.FromMilliseconds(300)));
        }
    }

    [Fact]
    public async Task A_persons_start_that_waits_is_answered_with_the_wait_at_once()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisteredAsync(broker);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);

        var start = broker.ConnectAsOperator().StartAsync(new Wire.StartRequest { Agent = Agent, Because = "a person asked" }, cancellationToken: Ct).ResponseAsync;

        for (var sequence = 1; !start.IsCompleted && sequence < 100; sequence++)
        {
            await SayAsync(node, sequence, Waits());
            await Task.Delay(20, Ct);
        }

        var said = await start;
        Assert.True(said.Changed);
        Assert.Equal(Since, said.MemoryWait?.SinceUtc);
    }
}
