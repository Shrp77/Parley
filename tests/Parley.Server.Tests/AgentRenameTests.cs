using Grpc.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Server.Tests;

/// <summary>
/// That an agent is its identity and a name is only what a project shows for it (SPEC.md §4.1.1).
/// </summary>
/// <remarks>
/// The identity is a label the adapter reports, never authority, so each case is a way a label could be abused or
/// misread: a repository presenting it from another folder, a name taken by somebody else, a session still attached under the
/// old name, the same checkout on another machine.
/// </remarks>
[Integration]
public sealed class AgentRenameTests
{
    private const string Id = "9f2c1a77-3b41-4e0e-8a6f-7c4b2d9e5011";
    private const string Other = "1a2b3c4d-0000-4000-8000-00000000abcd";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string[]> NamesAsync(LoopbackBroker broker) =>
        [.. (await broker.ConnectAsOperator().DescribeRegistryAsync(new Wire.Empty(), cancellationToken: Ct)).Rows
            .Select(row => row.Name)];

    private static async Task Detached(LoopbackBroker broker, AttachedClient agent)
    {
        await agent.DisposeAsync();
        await broker.WaitUntilDetachedAsync(agent.Name, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task An_attach_under_a_new_name_with_the_same_identity_renames_the_agent()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);

        var first = await AttachedClient.AttachAsync(
            broker, "billing@m1", workspace: "/work/billing", cancellationToken: Ct, identity: Id);
        await using var orders = await AttachedClient.AttachAsync(broker, "orders@m1", cancellationToken: Ct);

        _ = await orders.Client.RequestAsync(
            Requests.Open("orders@m1", "billing@m1", "what do you own?"), cancellationToken: Ct);

        await Detached(broker, first);

        await using var renamed = await AttachedClient.AttachAsync(
            broker, "payments@m1", workspace: "/work/billing", cancellationToken: Ct, identity: Id);

        var names = await NamesAsync(broker);

        Assert.Contains("payments@m1", names);
        Assert.DoesNotContain("billing@m1", names);

        // What was asked of it under the old name is still asked of it.
        var waiting = Assert.Single((await renamed.Client.DrainInboxAsync(
            new Wire.DrainInboxRequest { Agent = "payments@m1" }, cancellationToken: Ct)).Messages);

        Assert.Contains("what do you own?", waiting.Message.PayloadJson, StringComparison.Ordinal);
    }

    private static async Task<string> FolderAsync(LoopbackBroker broker, string name) =>
        (await broker.ConnectAsOperator().DescribeRegistryAsync(new Wire.Empty(), cancellationToken: Ct)).Rows
            .Single(row => row.Name == name).Workspace;

    [Theory]
    [InlineData("billing@m1")]
    [InlineData("payments@m1")]
    public async Task The_same_identity_from_another_folder_is_the_agent_moved_there(string now)
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);

        var first = await AttachedClient.AttachAsync(
            broker, "billing@m1", workspace: "/work/billing", cancellationToken: Ct, identity: Id);
        await using var orders = await AttachedClient.AttachAsync(broker, "orders@m1", cancellationToken: Ct);

        _ = await orders.Client.RequestAsync(
            Requests.Open("orders@m1", "billing@m1", "what do you own?"), cancellationToken: Ct);

        await Detached(broker, first);

        await using var moved = await AttachedClient.AttachAsync(
            broker, now, workspace: "/elsewhere/billing", cancellationToken: Ct, identity: Id);

        Assert.Equal("/elsewhere/billing", await FolderAsync(broker, now));

        // The work that was waiting for it in the old folder is collected in the new one.
        var waiting = Assert.Single((await moved.Client.DrainInboxAsync(
            new Wire.DrainInboxRequest { Agent = now }, cancellationToken: Ct)).Messages);

        Assert.Contains("what do you own?", waiting.Message.PayloadJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_moved_agent_waits_until_its_session_in_the_old_folder_has_closed()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);

        var old = await AttachedClient.AttachAsync(
            broker, "billing@m1", workspace: "/work/billing", cancellationToken: Ct, identity: Id);

        var refused = await Assert.ThrowsAsync<RpcException>(async () => await AttachedClient.AttachAsync(
            broker, "billing@m1", workspace: "/elsewhere/billing", cancellationToken: Ct, identity: Id));

        Assert.Equal(StatusCode.FailedPrecondition, refused.StatusCode);
        Assert.Contains("still attached", refused.Status.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("/work/billing", refused.Status.Detail, StringComparison.Ordinal);
        Assert.Equal("/work/billing", await FolderAsync(broker, "billing@m1"));

        await Detached(broker, old);

        await using var moved = await AttachedClient.AttachAsync(
            broker, "billing@m1", workspace: "/elsewhere/billing", cancellationToken: Ct, identity: Id);

        Assert.Equal("/elsewhere/billing", await FolderAsync(broker, "billing@m1"));
    }

    // The turn its node gave it at its start found no project to collect from, and nothing else would give it one.
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task A_moved_agent_refused_while_a_session_held_the_old_folder_is_given_a_turn_once_it_is_let_in(
        bool owesWork, bool collected)
    {
        var patience = TimeSpan.FromSeconds(10);
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, "m1", ["billing"], Ct, reportsTurns: true);
        await using var docs = await AttachedClient.AttachAsync(broker, "docs@m1", cancellationToken: Ct);
        var opened = await AttachedClient.AttachAsync(
            broker, "billing@m1", workspace: "/work/billing", cancellationToken: Ct, identity: Id);

        if (owesWork)
        {
            _ = await docs.Client.RequestAsync(Requests.Open("docs@m1", "billing@m1", "what do you own?", "c1"), cancellationToken: Ct);
        }

        if (collected)
        {
            _ = await opened.Client.DrainInboxAsync(new Wire.DrainInboxRequest { Agent = "billing@m1" }, cancellationToken: Ct);
        }

        _ = await node.Nodes.ReportLaunchAsync(
            new Wire.LaunchReport { Machine = "m1", Agent = "billing@m1", Token = "t-1" }, cancellationToken: Ct);

        _ = await Assert.ThrowsAsync<RpcException>(async () => await AttachedClient.AttachAsync(
            broker, "billing@m1", workspace: "/elsewhere/billing", cancellationToken: Ct, identity: Id, launchToken: "t-1"));
        await Detached(broker, opened);

        if (collected)
        {
            // Asked for while the process still waits to be let in, so the turn its node gives it for this collects nothing too.
            _ = await docs.Client.RequestAsync(Requests.Open("docs@m1", "billing@m1", "and this?", "c2"), cancellationToken: Ct);
            Assert.Equal(Wire.NodeCommand.CommandOneofCase.Start, (await node.WaitForCommandAsync(patience)).CommandCase);
        }

        await using var moved = await AttachedClient.AttachAsync(
            broker, "billing@m1", workspace: "/elsewhere/billing", cancellationToken: Ct, identity: Id, launchToken: "t-1");

        if (owesWork)
        {
            var command = await node.WaitForCommandAsync(patience);

            Assert.Equal(Wire.NodeCommand.CommandOneofCase.Turn, command.CommandCase);
            Assert.Equal("billing@m1", command.Turn.Agent);
        }

        await Assert.ThrowsAsync<TimeoutException>(() => node.WaitForCommandAsync(TimeSpan.FromMilliseconds(600)));
    }

    [Theory]
    [InlineData(Other)]
    [InlineData("")]
    public async Task Another_identity_or_none_does_not_take_a_name_from_another_folder(string presented)
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);

        var first = await AttachedClient.AttachAsync(
            broker, "billing@m1", workspace: "/work/billing", cancellationToken: Ct, identity: Id);
        await Detached(broker, first);

        var refused = await Assert.ThrowsAsync<RpcException>(async () => await AttachedClient.AttachAsync(
            broker, "billing@m1", workspace: "/elsewhere/billing", cancellationToken: Ct, identity: presented));

        Assert.Equal(StatusCode.FailedPrecondition, refused.StatusCode);
        Assert.Contains("already registered to another repository", refused.Status.Detail, StringComparison.Ordinal);
        Assert.Equal("/work/billing", await FolderAsync(broker, "billing@m1"));
    }

    [Fact]
    public async Task A_retired_agent_that_moved_is_taken_back_from_its_new_folder_once_it_is_reinstated()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);

        var first = await AttachedClient.AttachAsync(
            broker, "billing@m1", workspace: "/work/billing", cancellationToken: Ct, identity: Id);
        await Detached(broker, first);

        _ = await broker.ConnectAsOperator().RetireAsync(new Wire.AgentRequest { Agent = "billing@m1" }, cancellationToken: Ct);

        var refused = await Assert.ThrowsAsync<RpcException>(async () => await AttachedClient.AttachAsync(
            broker, "billing@m1", workspace: "/elsewhere/billing", cancellationToken: Ct, identity: Id));

        Assert.Contains("is retired", refused.Status.Detail, StringComparison.Ordinal);
        Assert.Equal("/work/billing", await FolderAsync(broker, "billing@m1"));

        _ = await broker.ConnectAsOperator().ReinstateAsync(new Wire.AgentRequest { Agent = "billing@m1" }, cancellationToken: Ct);

        await using var moved = await AttachedClient.AttachAsync(
            broker, "billing@m1", workspace: "/elsewhere/billing", cancellationToken: Ct, identity: Id);

        Assert.Equal("/elsewhere/billing", await FolderAsync(broker, "billing@m1"));
    }

    [Fact]
    public async Task A_name_somebody_else_holds_is_not_taken()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);

        var billing = await AttachedClient.AttachAsync(
            broker, "billing@m1", workspace: "/work/billing", cancellationToken: Ct, identity: Id);
        var payments = await AttachedClient.AttachAsync(
            broker, "payments@m1", workspace: "/work/payments", cancellationToken: Ct, identity: Other);
        await Detached(broker, billing);
        await Detached(broker, payments);

        var refused = await Assert.ThrowsAsync<RpcException>(async () => await AttachedClient.AttachAsync(
            broker, "payments@m1", workspace: "/work/billing", cancellationToken: Ct, identity: Id));

        Assert.Equal(StatusCode.FailedPrecondition, refused.StatusCode);

        var names = await NamesAsync(broker);

        Assert.Contains("billing@m1", names);
        Assert.Contains("payments@m1", names);
    }

    [Fact]
    public async Task A_rename_waits_until_the_old_name_has_detached()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);

        await using var running = await AttachedClient.AttachAsync(
            broker, "billing@m1", workspace: "/work/billing", cancellationToken: Ct, identity: Id);

        var refused = await Assert.ThrowsAsync<RpcException>(async () => await AttachedClient.AttachAsync(
            broker, "payments@m1", workspace: "/work/billing", cancellationToken: Ct, identity: Id));

        Assert.Equal(StatusCode.FailedPrecondition, refused.StatusCode);
        Assert.Contains("still attached", refused.Status.Detail, StringComparison.Ordinal);
        Assert.Contains("billing@m1", await NamesAsync(broker));
    }

    [Fact]
    public async Task With_no_identity_a_new_name_is_a_new_agent()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);

        var first = await AttachedClient.AttachAsync(
            broker, "billing@m1", workspace: "/work/billing", cancellationToken: Ct);
        await Detached(broker, first);

        await using var second = await AttachedClient.AttachAsync(
            broker, "payments@m1", workspace: "/work/billing", cancellationToken: Ct);

        var names = await NamesAsync(broker);

        Assert.Contains("billing@m1", names);
        Assert.Contains("payments@m1", names);
    }

    [Fact]
    public async Task The_same_identity_on_another_machine_is_another_agent()
    {
        // A committed launch configuration carries one identifier to every machine that checks the repository out.
        await using var broker = await LoopbackBroker.StartAsync(Ct);

        await using var here = await AttachedClient.AttachAsync(
            broker, "billing@m1", workspace: "/work/billing", cancellationToken: Ct, identity: Id);
        await using var there = await AttachedClient.AttachAsync(
            broker, "billing@m2", workspace: "/work/billing", cancellationToken: Ct, identity: Id);

        var names = await NamesAsync(broker);

        Assert.Contains("billing@m1", names);
        Assert.Contains("billing@m2", names);
    }

    [Fact]
    public async Task Something_that_is_not_an_identity_is_refused_whole()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);

        var refused = await Assert.ThrowsAsync<RpcException>(async () => await AttachedClient.AttachAsync(
            broker, "billing@m1", cancellationToken: Ct, identity: "not-an-identity"));

        Assert.Equal(StatusCode.InvalidArgument, refused.StatusCode);
        Assert.DoesNotContain("billing@m1", await NamesAsync(broker));
    }

    [Fact]
    public async Task A_joining_node_is_told_the_identity_of_each_agent_that_has_one()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);

        var first = await AttachedClient.AttachAsync(
            broker, "billing@m1", workspace: "/work/billing", cancellationToken: Ct, identity: Id);
        await Detached(broker, first);

        using var stream = broker.ConnectAsNode().Join(
            new Wire.JoinRequest { ProtocolVersion = Parley.Core.ProtocolVersion.Current, Machine = "m1", Facts = new Wire.NodeFacts { Os = "test-os" } }, cancellationToken: Ct);

        Assert.True(await stream.ResponseStream.MoveNext(Ct));

        var joined = stream.ResponseStream.Current.Joined;

        Assert.Equal(Id, joined.Identities["billing@m1"]);
    }

    [Fact]
    public async Task A_start_names_the_checkout_by_its_identity_and_reaches_a_node_that_knows_it_only_so()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);

        // The node announces no role at all: the repository's launch configuration has been renamed since, so only the
        // identifier still says which checkout this is.
        await using var node = await JoinedNodeClient.JoinAsync(
            broker, "m1", [], Ct, reportsTurns: true, identities: [Id]);

        var first = await AttachedClient.AttachAsync(
            broker, "billing@m1", workspace: "/work/billing", cancellationToken: Ct, identity: Id);
        await Detached(broker, first);

        _ = await broker.ConnectAsOperator().StartAsync(new Wire.StartRequest { Agent = "billing@m1" }, cancellationToken: Ct);

        var command = await node.WaitForCommandAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("billing@m1", command.Start.Agent);
        Assert.Equal(Id, command.Start.Identity);
    }
}
