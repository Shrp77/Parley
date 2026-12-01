using System.Collections.Concurrent;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Data.Sqlite;
using Parley.Client;
using Parley.Configuration;
using Parley.Core;
using Parley.Headless;
using Parley.Store;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>
/// That a checkout enrolled in two projects, one process for both, is known as Parley's in each as soon as either starts
/// it (SPEC.md §11.7, §12).
/// </summary>
/// <remarks>
/// Found by review, lens 1 run 107, and older than the rule that a token lasts across reconnects. Only the project whose
/// node launched the process was told its token, so the other read it as open outside Parley: its wakes asked nobody and
/// a person's start was refused, until that project's node happened to join again. Through two real node loops sharing
/// one table, as <c>serve</c> runs them.
/// </remarks>
[Integration]
public sealed class ACheckoutInTwoProjectsIsParleysInBothTests : IAsyncDisposable
{
    private static readonly AgentName InAlpha = AgentName.Create("billing@" + NodeCatalogue.Machine);
    /// <summary>The same name as in alpha: since 034 an agent has one name on a machine, in every project it is in.</summary>
    private static readonly AgentName InBeta = AgentName.Create("billing@" + NodeCatalogue.Machine);

    /// <summary>Beta's own invoices, another checkout, which the claimant's registry entry also names.</summary>
    private static readonly AgentName Invoices = AgentName.Create("invoices@" + NodeCatalogue.Machine);

    private readonly SqliteConnection _alphaStore = ParleyDatabase.OpenInMemory();
    private readonly SqliteConnection _betaStore = ParleyDatabase.OpenInMemory();
    private readonly LoopbackOperator _alpha;
    private readonly LoopbackOperator _beta;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-two-projects-" + Path.GetRandomFileName());

    public ACheckoutInTwoProjectsIsParleysInBothTests()
    {
        _alpha = LoopbackOperator.Start(_alphaStore);
        _beta = LoopbackOperator.Start(_betaStore);
        _ = Directory.CreateDirectory(_root);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _alpha.DisposeAsync().ConfigureAwait(false);
        await _beta.DisposeAsync().ConfigureAwait(false);
        _alphaStore.Dispose();
        _betaStore.Dispose();

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true, Skip = "034 T028a: the refresh is removed")]
    public async Task A_process_one_project_started_is_Parleys_in_the_other_too(bool refreshed)
    {
        var identity = AgentIdentity.Mint();
        var workspace = Path.Combine(_root, "checkout");
        _ = Directory.CreateDirectory(workspace);

        await File.WriteAllTextAsync(
            Path.Combine(workspace, ".mcp.json"),
            $$"""
            {
              "mcpServers": {
                "parley": { "command": "parley-mcp" }
              },
              "parleyAgentId": "{{identity}}"
            }
            """,
            Ct);

        var cataloguePath = Path.Combine(_root, NodeCatalogue.DefaultFileName);
        await File.WriteAllTextAsync(
            cataloguePath,
            "{ \"agents\": { \"" + identity + "\": { \"name\": \"billing\", \"command\": "
            + System.Text.Json.JsonSerializer.Serialize(StandingAgent.Command) + ", \"workspace\": "
            + System.Text.Json.JsonSerializer.Serialize(workspace)
            + ", \"projects\": { \"alpha\": {}, \"beta\": {} } } } }",
            Ct);

        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();

        using var alphaChannel = GrpcChannel.ForAddress(_alpha.Address);
        using var betaChannel = GrpcChannel.ForAddress(_beta.Address);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var alphaNode = NodeCommand.RunAsync(alphaChannel, _alpha.Address, cataloguePath, TextWriter.Null, "alpha", residents, stopping.Token);
        var betaNode = NodeCommand.RunAsync(betaChannel, _beta.Address, cataloguePath, TextWriter.Null, "beta", residents, stopping.Token);

        try
        {
            // Both nodes joined before alpha starts the checkout, so nothing that joins later explains the result.
            for (var tries = 0; tries < 50 && !(_alpha.Runtime.Nodes.Contains(NodeCatalogue.Machine) && _beta.Runtime.Nodes.Contains(NodeCatalogue.Machine)); tries++)
            {
                await Task.Delay(100, Ct);
            }

            ResidentAgent? started = null;

            if (refreshed)
            {
                // Idle, as a refresh waits for, with an old token: alpha's refresh replaces it with a new one.
                var old = ResidentAgent.Start(
                    InAlpha, InvocationCommand.Parse(StandingAgent.Command), workspace, TimeProvider.System,
                    new Dictionary<string, string> { [LaunchToken.Variable] = "before-the-refresh" });
                residents[identity] = old;

                await NodeCommand.RefreshAsync(
                    new Wire.RefreshAgent { Agent = InAlpha.Value, Identity = identity.ToString(), Because = "a test" },
                    NodeCatalogue.ReadFrom(cataloguePath),
                    "alpha",
                    residents,
                    TextWriter.Null,
                    Ct,
                    new TurnReporter(new Wire.Nodes.NodesClient(alphaChannel), NodeCatalogue.Machine, TextWriter.Null));

                for (var tries = 0; tries < 50 && started is null; tries++)
                {
                    await Task.Delay(200, Ct);
                    started = residents.TryGetValue(identity, out var now) && !ReferenceEquals(now, old) && now.IsAlive ? now : null;
                }

                await old.DisposeAsync();
            }
            else
            {
                for (var tries = 0; tries < 50 && started is null; tries++)
                {
                    _ = _alpha.Runtime.RequestAttention(InAlpha, "a test asks alpha to start it");
                    await Task.Delay(200, Ct);
                    started = residents.Values.FirstOrDefault(resident => resident.IsAlive);
                }
            }

            Assert.NotNull(started);
            var token = Assert.IsType<string>(started.IssuedToken);

            // Beta's adapter in that same process, with the token the process inherited.
            Assert.False(await AttachReadsOutsideAsync(betaChannel, _beta, InBeta, identity, token),
                "beta read alpha's process as open outside Parley");
        }
        finally
        {
            await stopping.CancelAsync();

            foreach (var node in new[] { alphaNode, betaNode })
            {
                try
                {
                    _ = await node;
                }
                catch (Exception ex) when (ex is OperationCanceledException
                                           || ex is RpcException { StatusCode: StatusCode.Cancelled })
                {
                }
            }

            foreach (var resident in residents.Values)
            {
                await resident.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task A_checkout_claiming_another_agents_name_does_not_take_its_token()
    {
        // Lens 2 run 111: a second checkout claiming beta's invoices, started by alpha, was reported to beta under that
        // name and took the token of the checkout beta's invoices is, which then read as open outside Parley and was woken
        // by nobody. The claim came from a repository's launch key; since 034 it can only be this machine's registry
        // naming the claimant invoices while beta's store holds another checkout under that name.
        var claimed = Path.Combine(_root, "invoices");
        var claimant = Path.Combine(_root, "claimant");
        _ = Directory.CreateDirectory(claimed);
        _ = Directory.CreateDirectory(claimant);
        var identity = AgentIdentity.Mint();

        await File.WriteAllTextAsync(
            Path.Combine(claimant, ".mcp.json"),
            $$"""
            {
              "mcpServers": {
                "parley": { "command": "parley-mcp" }
              },
              "parleyAgentId": "{{identity}}"
            }
            """,
            Ct);

        var cataloguePath = Path.Combine(_root, NodeCatalogue.DefaultFileName);
        await File.WriteAllTextAsync(
            cataloguePath,
            "{ \"agents\": { \"" + identity + "\": { \"name\": \"invoices\", \"command\": "
            + System.Text.Json.JsonSerializer.Serialize(StandingAgent.Command) + ", \"workspace\": "
            + System.Text.Json.JsonSerializer.Serialize(claimant)
            + ", \"projects\": { \"alpha\": {}, \"beta\": {} } } } }",
            Ct);

        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();

        using var alphaChannel = GrpcChannel.ForAddress(_alpha.Address);
        using var betaChannel = GrpcChannel.ForAddress(_beta.Address);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var alphaNode = NodeCommand.RunAsync(alphaChannel, _alpha.Address, cataloguePath, TextWriter.Null, "alpha", residents, stopping.Token);
        var betaNode = NodeCommand.RunAsync(betaChannel, _beta.Address, cataloguePath, TextWriter.Null, "beta", residents, stopping.Token);

        try
        {
            for (var tries = 0; tries < 50 && !(_alpha.Runtime.Nodes.Contains(NodeCatalogue.Machine) && _beta.Runtime.Nodes.Contains(NodeCatalogue.Machine)); tries++)
            {
                await Task.Delay(100, Ct);
            }

            // Beta's invoices, a checkout of its own, attached as the process beta's node started.
            Assert.True(_beta.Runtime.LaunchReported(NodeCatalogue.Machine, Invoices, "beta-started-it"));
            using var invoices = new Wire.Agents.AgentsClient(betaChannel).Attach(
                new Wire.AttachRequest
                {
                    Agent = Invoices.Value,
                    Adapter = "test",
                    Tier = Wire.AgentTier.Pull,
                    Workspace = claimed,
                    Identity = AgentIdentity.Mint().ToString(),
                    LaunchToken = "beta-started-it",
                    ProtocolVersion = ProtocolVersion.Current,
                },
                cancellationToken: Ct);
            Assert.True(await invoices.ResponseStream.MoveNext(Ct));
            Assert.False(await OpenOutsideAsync(_beta, Invoices));

            ResidentAgent? started = null;

            for (var tries = 0; tries < 50 && started is null; tries++)
            {
                _ = _alpha.Runtime.RequestAttention(Invoices, "a test asks alpha to start it");
                await Task.Delay(200, Ct);
                started = residents.Values.FirstOrDefault(resident => resident.IsAlive);
            }

            Assert.NotNull(started);

            // The report reaches beta just after the start; long enough for it to have landed.
            for (var tries = 0; tries < 10; tries++)
            {
                await Task.Delay(200, Ct);
                Assert.False(await OpenOutsideAsync(_beta, Invoices), "the claimant took beta's invoices' token");
            }
        }
        finally
        {
            await stopping.CancelAsync();

            foreach (var node in new[] { alphaNode, betaNode })
            {
                try
                {
                    _ = await node;
                }
                catch (Exception ex) when (ex is OperationCanceledException
                                           || ex is RpcException { StatusCode: StatusCode.Cancelled })
                {
                }
            }

            foreach (var resident in residents.Values)
            {
                await resident.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task A_launch_reaches_no_project_that_does_not_enrol_the_checkout()
    {
        // Lens 3 run 120: the board's filter by project was held by no test. A checkout only alpha enrols, told to beta
        // under any name beta knows, put its token on beta's own billing, a different checkout, as the re-announce once
        // did (lens 2 run 107). Beta's billing has no recorded folder, so the folder check (lens 2 run 111) cannot
        // stand in for the filter.
        var alphaOnly = Path.Combine(_root, "alpha-only");
        var betasOwn = Path.Combine(_root, "betas-own");
        _ = Directory.CreateDirectory(alphaOnly);
        _ = Directory.CreateDirectory(betasOwn);
        var started = AgentIdentity.Mint();
        var other = AgentIdentity.Mint();

        await File.WriteAllTextAsync(
            Path.Combine(alphaOnly, ".mcp.json"),
            "{ \"mcpServers\": { \"parley\": { \"command\": \"parley-mcp\" } }, \"parleyAgentId\": \"" + started + "\" }",
            Ct);
        await File.WriteAllTextAsync(
            Path.Combine(betasOwn, ".mcp.json"),
            "{ \"mcpServers\": { \"parley\": { \"command\": \"parley-mcp\" } }, \"parleyAgentId\": \"" + other + "\" }",
            Ct);

        // Since 034 one machine holds one billing, so beta's own checkout is orders in the registry. Beta's store still
        // holds a billing at this machine's name, which is the agent a launch told to the wrong project would land on.
        var command = System.Text.Json.JsonSerializer.Serialize(StandingAgent.Command);
        var cataloguePath = Path.Combine(_root, NodeCatalogue.DefaultFileName);
        await File.WriteAllTextAsync(
            cataloguePath,
            "{ \"agents\": { \"" + started + "\": { \"name\": \"billing\", \"command\": " + command + ", \"workspace\": "
            + System.Text.Json.JsonSerializer.Serialize(alphaOnly) + ", \"projects\": { \"alpha\": {} } }, \"" + other
            + "\": { \"name\": \"orders\", \"command\": " + command
            + ", \"workspace\": " + System.Text.Json.JsonSerializer.Serialize(betasOwn) + ", \"projects\": { \"beta\": {} } } } }",
            Ct);

        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();

        using var alphaChannel = GrpcChannel.ForAddress(_alpha.Address);
        using var betaChannel = GrpcChannel.ForAddress(_beta.Address);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var alphaNode = NodeCommand.RunAsync(alphaChannel, _alpha.Address, cataloguePath, TextWriter.Null, "alpha", residents, stopping.Token);
        var betaNode = NodeCommand.RunAsync(betaChannel, _beta.Address, cataloguePath, TextWriter.Null, "beta", residents, stopping.Token);

        try
        {
            for (var tries = 0; tries < 50 && !(_alpha.Runtime.Nodes.Contains(NodeCatalogue.Machine) && _beta.Runtime.Nodes.Contains(NodeCatalogue.Machine)); tries++)
            {
                await Task.Delay(100, Ct);
            }

            // Beta's billing, attached as the process beta's node started.
            var betasBilling = AgentName.Create("billing@" + NodeCatalogue.Machine);
            Assert.True(_beta.Runtime.LaunchReported(NodeCatalogue.Machine, betasBilling, "betas-own"));
            using var attached = new Wire.Agents.AgentsClient(betaChannel).Attach(
                new Wire.AttachRequest
                {
                    Agent = betasBilling.Value,
                    Adapter = "test",
                    Tier = Wire.AgentTier.Pull,
                    LaunchToken = "betas-own",
                    ProtocolVersion = ProtocolVersion.Current,
                },
                cancellationToken: Ct);
            Assert.True(await attached.ResponseStream.MoveNext(Ct));
            Assert.False(await OpenOutsideAsync(_beta, betasBilling));

            ResidentAgent? launched = null;

            for (var tries = 0; tries < 50 && launched is null; tries++)
            {
                _ = _alpha.Runtime.RequestAttention(InAlpha, "a test asks alpha to start it");
                await Task.Delay(200, Ct);
                launched = residents.TryGetValue(started, out var now) && now.IsAlive ? now : null;
            }

            Assert.NotNull(launched);

            for (var tries = 0; tries < 10; tries++)
            {
                await Task.Delay(200, Ct);
                Assert.False(await OpenOutsideAsync(_beta, betasBilling), "alpha's launch took beta's billing's token");
            }
        }
        finally
        {
            await stopping.CancelAsync();

            foreach (var node in new[] { alphaNode, betaNode })
            {
                try
                {
                    _ = await node;
                }
                catch (Exception ex) when (ex is OperationCanceledException
                                           || ex is RpcException { StatusCode: StatusCode.Cancelled })
                {
                }
            }

            foreach (var resident in residents.Values)
            {
                await resident.DisposeAsync();
            }
        }
    }

    private static async Task<bool> OpenOutsideAsync(LoopbackOperator broker, AgentName name) =>
        (await new BrokerClient(broker.Operators).RegistryAsync(Ct)).Single(agent => agent.Name == name).OpenOutside;

    private static async Task<bool> AttachReadsOutsideAsync(
        GrpcChannel channel, LoopbackOperator broker, AgentName name, AgentIdentity identity, string token)
    {
        using var attached = new Wire.Agents.AgentsClient(channel).Attach(
            new Wire.AttachRequest
            {
                Agent = name.Value,
                Adapter = "test",
                Tier = Wire.AgentTier.Pull,
                Identity = identity.ToString(),
                LaunchToken = token,
                ProtocolVersion = ProtocolVersion.Current,
            },
            cancellationToken: Ct);
        Assert.True(await attached.ResponseStream.MoveNext(Ct));

        return (await new BrokerClient(broker.Operators).RegistryAsync(Ct)).Single(agent => agent.Name == name).OpenOutside;
    }
}
