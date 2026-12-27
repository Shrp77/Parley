using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Server.Tests;

/// <summary>
/// That a start which waits for memory, taken back because somebody opened the repository, is asked for again once they close it
/// with work still waiting (SPEC.md §11.6), and that what goes with their session takes no newer start with it.
/// </summary>
[Integration]
public sealed class AStartTakenBackForASessionIsOwedAgainTests
{
    private const string Here = "m1";
    private const string Agent = "billing@m1";
    private const string Sender = "docs@m1";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(500);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task RegisteredAsync(LoopbackBroker broker)
    {
        await using (await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct))
        {
        }

        await broker.WaitUntilDetachedAsync(Agent, Patience);
    }

    private static async Task<Wire.WakeOutcome> SendAsync(AttachedClient from, string ask, string conversation) =>
        Assert.Single((await from.Client.RequestAsync(Requests.Open(Sender, Agent, ask, conversation), cancellationToken: Ct)).Outcomes).Wake;

    private static async Task WaitsAsync(JoinedNodeClient node, long sequence, bool opened = false) =>
        _ = await node.Nodes.ReportTurnAsync(
            new Wire.TurnReport
            {
                Machine = Here,
                Agent = Agent,
                Memory = new Wire.MemoryStanding
                {
                    Sequence = sequence,
                    Wait = new Wire.MemoryWait { SinceUtc = "2026-12-25T19:20:00.0000000+00:00", FreeBytes = 2, NeedsBytes = 8, Opened = opened },
                },
            },
            cancellationToken: Ct);

    // Every command so far, in order, once this many have come and a moment has passed for one that should not.
    private static async Task<string> CommandsAsync(JoinedNodeClient node, int expected)
    {
        _ = await node.CountCommandsAsync(expected, Quiet, Patience);

        return string.Join(", ", node.Commands.Select(command => command.CommandCase switch
        {
            Wire.NodeCommand.CommandOneofCase.ForgetWaiting => command.ForgetWaiting switch
            {
                { StartOnly: true } => "forget start",
                { OpenedOnly: true } => "forget opened",
                _ => "forget",
            },
            var other => other.ToString(),
        }));
    }

    [Fact]
    public async Task Closed_without_collecting_it_is_asked_for_once_more_and_nobody_is_told_meanwhile_that_it_is_coming()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisteredAsync(broker);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        await using var docs = await AttachedClient.AttachAsync(broker, Sender, cancellationToken: Ct);

        Assert.Equal(Wire.WakeOutcome.Started, await SendAsync(docs, "first", "c1"));
        await WaitsAsync(node, 1);

        await using (await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct))
        {
            Assert.Equal("Start, forget start", await CommandsAsync(node, 2));
            Assert.Equal(Wire.WakeOutcome.OpenOutside, await SendAsync(docs, "second", "c2"));
        }

        // The closing session asked for nothing, so nothing of it is taken back.
        Assert.Equal("Start, forget start, Start", await CommandsAsync(node, 3));
    }

    [Theory]
    [InlineData("nothing owed")]
    [InlineData("stopped")]
    [InlineData("frozen")]
    public async Task It_is_not_asked_for_again_when_nothing_is_owed_or_the_person_undid_it(string why)
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisteredAsync(broker);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        await using var docs = await AttachedClient.AttachAsync(broker, Sender, cancellationToken: Ct);
        var person = broker.ConnectAsOperator();

        if (why == "nothing owed")
        {
            _ = broker.Runtime.RequestAttentionForMail(AgentName.Create(Agent), "a start with nothing behind it");
        }
        else
        {
            _ = await SendAsync(docs, "first", "c1");
        }

        await using (await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct))
        {
            Assert.Equal("Start, forget start", await CommandsAsync(node, 2));

            if (why == "stopped")
            {
                // Refused in words, as nothing of it is Parley's to stop, and what it was asked to start is undone all the same.
                _ = await Assert.ThrowsAsync<Grpc.Core.RpcException>(async () =>
                    await person.StopAsync(new Wire.StopRequest { Agent = Agent }, cancellationToken: Ct));
            }
            else if (why == "frozen")
            {
                _ = await person.FreezeAsync(new Wire.FreezeRequest { Agent = Agent }, cancellationToken: Ct);
            }
        }

        await broker.WaitUntilDetachedAsync(Agent, Patience);
        Assert.Equal("Start, forget start", await CommandsAsync(node, 2));
    }

    [Fact]
    public async Task A_command_held_while_it_is_frozen_does_not_lose_the_start_that_is_owed_once_it_is_not()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisteredAsync(broker);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        await using var docs = await AttachedClient.AttachAsync(broker, Sender, cancellationToken: Ct);
        var person = broker.ConnectAsOperator();

        _ = await SendAsync(docs, "first", "c1");

        await using (await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct))
        {
            _ = await person.FreezeAsync(new Wire.FreezeRequest { Agent = Agent }, cancellationToken: Ct);
            await WaitsAsync(node, 1);
            Assert.Equal("Start, forget start, forget", await CommandsAsync(node, 3));
            _ = await person.UnfreezeAsync(new Wire.AgentRequest { Agent = Agent }, cancellationToken: Ct);
        }

        Assert.EndsWith(", Start", await CommandsAsync(node, 5), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_command_asked_about_is_taken_back_though_the_session_closed_before_its_node_said_that_it_waits()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisteredAsync(broker);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);

        await using (var opened = await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct))
        {
            _ = await opened.Client.AskRoomAsync(new Wire.AskRoomRequest { Agent = Agent }, cancellationToken: Ct);
        }

        Assert.Equal("AskRoom, forget opened", await CommandsAsync(node, 2));
    }

    [Fact]
    public async Task A_command_whose_session_closed_while_its_node_was_away_is_taken_back_when_the_node_says_it_waits()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisteredAsync(broker);

        var opened = await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct);

        await using (await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true))
        {
            _ = await opened.Client.AskRoomAsync(new Wire.AskRoomRequest { Agent = Agent }, cancellationToken: Ct);
        }

        await broker.WaitUntilNodeGoneAsync(Here, Patience);
        await opened.DisposeAsync();
        await broker.WaitUntilDetachedAsync(Agent, Patience);

        await using var back = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        await WaitsAsync(back, 1, opened: true);
        Assert.Equal("forget opened", await CommandsAsync(back, 1));
    }

    [Fact]
    public async Task A_start_asked_for_as_the_session_goes_is_not_taken_back_with_its_command()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisteredAsync(broker);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);

        var opened = await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct);
        await WaitsAsync(node, 1, opened: true);

        // The store is held, so the detach stops between leaving the table and its last write.
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var occupied = broker.Runtime.UseConnectionAsync<bool>(async (_, _, _) => { await release.Task; return true; }, Ct);

        try
        {
            await opened.DisposeAsync();
            await broker.WaitUntilDetachedAsync(Agent, Patience);

            Assert.Equal(WakeOutcome.Started, broker.Runtime.RequestAttentionForMail(AgentName.Create(Agent), "a message as it goes"));
        }
        finally
        {
            release.SetResult();
        }

        _ = await occupied;

        // In either order: only the session's command is taken back, so the start stands.
        Assert.Equal(["Start", "forget opened", "forget start"], (await CommandsAsync(node, 3)).Split(", ").Order(StringComparer.Ordinal));
    }
}
