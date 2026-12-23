using Grpc.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Server.Tests;

/// <summary>That a start decided from one run of the broker is refused by another, and by a run that has begun to stop (SPEC.md §10.2, §11.7).</summary>
/// <remarks>
/// An agent that outlived a broker reads as not running until it attaches to the next. A caller that looked at one and reached the
/// other put a second process beside it (exchange #57, review round 8).
/// </remarks>
[Integration]
public sealed class AStartIsOfTheRunThatWasReadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_start_that_names_the_run_it_read_is_made_there_and_refused_by_the_next()
    {
        string read;

        await using (var before = await LoopbackBroker.StartAsync(Ct))
        {
            await using var node = await JoinedNodeClient.JoinAsync(before, "alpha", ["orders"], Ct);
            var operators = before.ConnectAsOperator();
            read = (await operators.DescribeRegistryAsync(new Wire.Empty(), cancellationToken: Ct)).BrokerRun;

            Assert.NotEmpty(read);
            Assert.True((await operators.StartAsync(
                new Wire.StartRequest { Agent = "orders@alpha", BrokerRun = read }, cancellationToken: Ct)).Changed);
        }

        await using var after = await LoopbackBroker.StartAsync(Ct);
        await using var rejoined = await JoinedNodeClient.JoinAsync(after, "alpha", ["orders"], Ct);

        var refused = await Assert.ThrowsAsync<RpcException>(async () => await after.ConnectAsOperator().StartAsync(
            new Wire.StartRequest { Agent = "orders@alpha", BrokerRun = read }, cancellationToken: Ct));

        Assert.Equal(StatusCode.FailedPrecondition, refused.StatusCode);
        Assert.Contains("started again meanwhile", refused.Status.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_broker_that_has_begun_to_stop_says_neither_who_is_running_nor_starts_anybody()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        var operators = broker.ConnectAsOperator();

        broker.Runtime.CloseStreams();

        var registry = await Assert.ThrowsAsync<RpcException>(
            async () => await operators.DescribeRegistryAsync(new Wire.Empty(), cancellationToken: Ct));
        var start = await Assert.ThrowsAsync<RpcException>(
            async () => await operators.StartAsync(new Wire.StartRequest { Agent = "orders@alpha" }, cancellationToken: Ct));

        Assert.Equal(StatusCode.Unavailable, registry.StatusCode);
        Assert.Equal(StatusCode.Unavailable, start.StatusCode);
    }
}
