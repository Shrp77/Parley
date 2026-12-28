using Grpc.Net.Client;
using Parley.Configuration;
using Parley.Core;
using Parley.Store;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>
/// That each reason an agent is not set up is still that reason once the node has reported it, the broker has kept it and a
/// surface has read it (SPEC.md §11.6). Each of the three names the reasons for itself, and one left out holds an agent while
/// no screen says why.
/// </summary>
[Integration]
public sealed class EveryReasonAnAgentIsNotSetUpReachesThePersonTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Each_reason_a_node_reports_is_the_one_a_surface_reads()
    {
        var billing = AgentName.Create("billing@" + NodeCatalogue.Machine);
        using var store = ParleyDatabase.OpenInMemory();
        await new AgentRepository(store).UpsertAsync(
            new AgentRecord(billing, "mcp", AgentTier.Pull, null, null, null, false, AgentStatus.Active), Ct);
        await using var broker = LoopbackOperator.Start(store);
        using var channel = GrpcChannel.ForAddress(broker.Address);
        var nodes = new Wire.Nodes.NodesClient(channel);
        using var join = nodes.Join(
            new Wire.JoinRequest
            {
                ProtocolVersion = ProtocolVersion.Current, Machine = NodeCatalogue.Machine, StartableRoles = { "billing" }, ReportsTurns = true,
            },
            cancellationToken: Ct);
        Assert.True(await join.ResponseStream.MoveNext(Ct), "the node was not acknowledged");
        var reporter = new TurnReporter(nodes, NodeCatalogue.Machine, TextWriter.Null);
        var identity = AgentIdentity.Mint();
        var reader = new Parley.Client.BrokerClient(broker.Operators);
        var sequence = 0L;

        foreach (var kind in Enum.GetValues<SetupProblemKind>())
        {
            await reporter.SetupAsync(
                billing, identity, new SetupStanding(SetupProblem.Create(kind, "C:/src/billing/file.json"), ++sequence, Starting: false));

            var read = Assert.Single(await reader.RegistryAsync(Ct), agent => agent.Name == billing).Turns?.Setup;
            Assert.True(read?.Kind == kind, $"{kind} was read as {read?.Kind.ToString() ?? "nothing"}");
        }
    }
}
