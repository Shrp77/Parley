using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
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
/// That a machine has one node: a loop for every project its Agents registry includes an agent in, whether the project is
/// served here or reached by address, sharing one table, so a checkout in both is one process with one launch token
/// (SPEC.md §4.1.2, §11.7; feature 034, T046).
/// </summary>
/// <remarks>
/// Alpha stands for a project this machine describes and beta for one it reaches only by address, through a tunnel. Both
/// are loopback brokers in this process; what differs is only where the node learns each one's address.
/// </remarks>
[Integration]
public sealed class OneNodePerMachineTests : IAsyncDisposable
{
    private static readonly AgentName Billing = AgentName.Create("billing@" + NodeCatalogue.Machine);

    private readonly SqliteConnection _alphaStore = ParleyDatabase.OpenInMemory();
    private readonly SqliteConnection _betaStore = ParleyDatabase.OpenInMemory();
    private readonly LoopbackOperator _alpha;
    private readonly LoopbackOperator _beta;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-one-node-" + Path.GetRandomFileName());
    private readonly List<Process> _running = [];

    public OneNodePerMachineTests()
    {
        _alpha = LoopbackOperator.Start(_alphaStore);
        _beta = LoopbackOperator.Start(_betaStore);
        _ = Directory.CreateDirectory(_root);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Registry => Path.Combine(_root, NodeCatalogue.DefaultFileName);

    public async ValueTask DisposeAsync()
    {
        foreach (var process in _running)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    _ = process.WaitForExit(5000);
                }
            }
            catch (InvalidOperationException)
            {
                // Already gone.
            }

            process.Dispose();
        }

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

    [Fact]
    public async Task What_one_broker_refuses_does_not_end_the_node_for_the_others()
    {
        // It answers, and knows no node: another program, or a Parley that is not this one's.
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateSlimBuilder();
        Microsoft.AspNetCore.Hosting.WebHostBuilderKestrelExtensions.ConfigureKestrel(
            builder.WebHost,
            options => options.Listen(
                System.Net.IPAddress.Loopback, 0, listen => listen.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http2));
        await using var other = builder.Build();
        await other.StartAsync(Ct);
        _ = await CheckoutAsync(new JsonObject
        {
            ["alpha"] = new JsonObject(),
            ["beta"] = new JsonObject { ["broker"] = other.Urls.Single() },
        });
        var inner = new StringWriter();
        var output = TextWriter.Synchronized(inner);
        string Said()
        {
            lock (output)
            {
                return inner.ToString();
            }
        }

        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var node = MachineNode.RunAsync(
            Registry, () => [Alpha], output, keepTrying: true, cancellationToken: stopping.Token, interval: TimeSpan.FromMilliseconds(100));

        await UntilAsync(() => Said().Contains("refused this node", StringComparison.Ordinal) || node.IsCompleted, "nothing was said of it");
        await Task.Delay(500, Ct);
        Assert.False(node.IsCompleted, Said());
        Assert.Contains(NodeCatalogue.Machine, _alpha.Runtime.Nodes);

        await stopping.CancelAsync();
        Assert.Equal(76, await node);
        Assert.Contains("beta: the broker at", Said(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_served_here_and_one_by_address_are_one_process_with_one_token()
    {
        var identity = await CheckoutAsync(new JsonObject
        {
            ["alpha"] = new JsonObject(),
            ["beta"] = new JsonObject { ["broker"] = _beta.Address },
        });

        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();

        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var node = MachineNode.RunAsync(
            Registry, () => [Alpha], TextWriter.Null, residents: residents, keepTrying: true,
            cancellationToken: stopping.Token, interval: TimeSpan.FromMilliseconds(200));

        try
        {
            await UntilAsync(
                () => _alpha.Runtime.Nodes.Contains(NodeCatalogue.Machine) && _beta.Runtime.Nodes.Contains(NodeCatalogue.Machine),
                "the one node did not join both brokers");

            ResidentAgent? started = null;

            for (var tries = 0; tries < 50 && started is null; tries++)
            {
                _ = _alpha.Runtime.RequestAttention(Billing, "a test asks alpha to start it");
                await Task.Delay(200, Ct);
                started = residents.Values.FirstOrDefault(resident => resident.IsAlive);
            }

            Assert.NotNull(started);
            var token = Assert.IsType<string>(started.IssuedToken);

            // Beta, reached by address, wakes the same checkout: nothing new is started for it.
            _ = _beta.Runtime.RequestAttention(Billing, "a test asks beta for it");
            await Task.Delay(1000, Ct);

            Assert.Single(residents);
            Assert.Same(started, residents[identity]);

            // And the process beta's adapter attaches from carries the one token beta was told, so beta reads it as
            // Parley's, which it can wake, rather than open outside Parley.
            using var channel = GrpcChannel.ForAddress(_beta.Address);
            using var attached = new Wire.Agents.AgentsClient(channel).Attach(
                new Wire.AttachRequest
                {
                    Agent = Billing.Value,
                    Adapter = "test",
                    Tier = Wire.AgentTier.Pull,
                    Identity = identity.ToString(),
                    LaunchToken = token,
                    ProtocolVersion = ProtocolVersion.Current,
                },
                cancellationToken: Ct);
            Assert.True(await attached.ResponseStream.MoveNext(Ct));

            var row = (await new BrokerClient(_beta.Operators).RegistryAsync(Ct)).Single(agent => agent.Name == Billing);
            Assert.False(row.OpenOutside, "beta read the one process as open outside Parley");
        }
        finally
        {
            await stopping.CancelAsync();

            try
            {
                _ = await node;
            }
            catch (Exception ex) when (ex is OperationCanceledException || ex is RpcException { StatusCode: StatusCode.Cancelled })
            {
            }

            foreach (var resident in residents.Values)
            {
                await resident.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task An_agent_stopped_in_a_project_then_removed_from_this_machine_can_be_started_in_another()
    {
        // The stop recorded there could be ended by nobody, and Start in the other project said that it had started the agent
        // (review, round 4 lens 1).
        _ = await CheckoutAsync(new JsonObject
        {
            ["alpha"] = new JsonObject(),
            ["beta"] = new JsonObject { ["broker"] = _beta.Address },
        });

        foreach (var broker in new[] { _alpha, _beta })
        {
            _ = await broker.Runtime.UseConnectionAsync(
                (connection, _, token) => new AgentRepository(connection).RegisterIfAbsentAsync(
                    new AgentRecord(
                        Billing, "claude-code", AgentTier.Full, Path.Combine(_root, "billing"), null, null, false, AgentStatus.Active),
                    token),
                Ct);
        }

        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        IReadOnlyList<ProjectSettings> described = [Alpha];
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var node = MachineNode.RunAsync(
            Registry, () => Volatile.Read(ref described), TextWriter.Null, residents: residents, keepTrying: true,
            cancellationToken: stopping.Token, interval: TimeSpan.FromMilliseconds(200));

        try
        {
            await UntilAsync(
                () => _alpha.Runtime.Nodes.Contains(NodeCatalogue.Machine) && _beta.Runtime.Nodes.Contains(NodeCatalogue.Machine),
                "the one node did not join both brokers");

            _ = await new BrokerClient(_alpha.Operators).StopAsync(Billing, "a test", cancellationToken: Ct);
            await Task.Delay(500, Ct);

            // Stopped in alpha, so beta's start is not made.
            var beta = new BrokerClient(_beta.Operators);
            _ = await beta.StartAsync(Billing, "a test", Ct);
            await Task.Delay(1000, Ct);
            Assert.Empty(residents);

            Volatile.Write(ref described, []);
            await UntilAsync(() => !_alpha.Runtime.Nodes.Contains(NodeCatalogue.Machine), "alpha, removed, was still joined");

            _ = await beta.StartAsync(Billing, "a test", Ct);
            await UntilAsync(() => residents.Values.Any(resident => resident.IsAlive), "it was still held by a project that is gone");
        }
        finally
        {
            await stopping.CancelAsync();
            _ = await node;

            foreach (var resident in residents.Values)
            {
                await resident.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task An_agent_stopped_at_an_address_stays_stopped_when_another_moves_to_this_machines_own_project()
    {
        // The own project's broker has stopped nobody, and its empty list took the place of the other's (review, lens 2 round 12).
        using var gammaStore = ParleyDatabase.OpenInMemory();
        await using var gamma = LoopbackOperator.Start(gammaStore);
        var billing = await CheckoutAsync(new JsonObject
        {
            ["alpha"] = new JsonObject { ["broker"] = _beta.Address },
            ["gamma"] = new JsonObject { ["broker"] = gamma.Address },
        });
        var orders = AgentIdentity.Mint();

        async Task OrdersInAsync(JsonObject alpha)
        {
            var registry = JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!.AsObject();
            registry["agents"]![orders.ToString()] = Agent("orders", new JsonObject { ["alpha"] = alpha });
            await ReplaceRegistryAsync(registry);
        }

        await OrdersInAsync(new JsonObject { ["broker"] = _beta.Address });

        foreach (var broker in new[] { _beta, gamma })
        {
            _ = await broker.Runtime.UseConnectionAsync(
                (connection, _, token) => new AgentRepository(connection).RegisterIfAbsentAsync(
                    new AgentRecord(
                        Billing, "claude-code", AgentTier.Full, Path.Combine(_root, "billing"), null, null, false, AgentStatus.Active),
                    token),
                Ct);
        }

        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var node = MachineNode.RunAsync(
            Registry, () => [Alpha], TextWriter.Null, residents: residents, keepTrying: true,
            cancellationToken: stopping.Token, interval: TimeSpan.FromMilliseconds(200));

        try
        {
            await UntilAsync(
                () => _beta.Runtime.Nodes.Contains(NodeCatalogue.Machine) && gamma.Runtime.Nodes.Contains(NodeCatalogue.Machine),
                "the node did not join both brokers");
            _ = await new BrokerClient(_beta.Operators).StopAsync(Billing, "a test", cancellationToken: Ct);
            await Task.Delay(500, Ct);

            await OrdersInAsync([]);
            await UntilAsync(
                () => _alpha.Runtime.Nodes.Contains(NodeCatalogue.Machine) && !_beta.Runtime.Nodes.Contains(NodeCatalogue.Machine),
                "the node did not go over to this machine's own project");
            await Task.Delay(500, Ct);

            var asked = new BrokerClient(gamma.Operators);
            _ = await asked.StartAsync(Billing, "a test", Ct);
            await Task.Delay(1000, Ct);
            Assert.False(residents.ContainsKey(billing));

            // Out of the project it was stopped in, nothing holds it.
            var registry = JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!.AsObject();
            _ = registry["agents"]![billing.ToString()]!["projects"]!.AsObject().Remove("alpha");
            await ReplaceRegistryAsync(registry);
            _ = await asked.StartAsync(Billing, "a test", Ct);
            await UntilAsync(() => residents.Values.Any(resident => resident.IsAlive), "it never started, so the test proves nothing");
        }
        finally
        {
            await stopping.CancelAsync();
            _ = await node;

            foreach (var resident in residents.Values)
            {
                await resident.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task A_stop_in_this_machines_own_project_goes_with_it_though_another_place_of_the_name_is_joined()
    {
        // The name was still reached, at the address, so nothing let go of what the own broker had said (review, lens 1 round 27).
        using var gammaStore = ParleyDatabase.OpenInMemory();
        await using var gamma = LoopbackOperator.Start(gammaStore);
        _ = await CheckoutAsync(new JsonObject
        {
            ["alpha"] = new JsonObject(),
            ["gamma"] = new JsonObject { ["broker"] = gamma.Address },
        });
        var registry = JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!.AsObject();
        registry["agents"]![AgentIdentity.Mint().ToString()] =
            Agent("orders", new JsonObject { ["alpha"] = new JsonObject { ["broker"] = _beta.Address } });
        await ReplaceRegistryAsync(registry);

        foreach (var broker in new[] { _alpha, gamma })
        {
            _ = await broker.Runtime.UseConnectionAsync(
                (connection, _, token) => new AgentRepository(connection).RegisterIfAbsentAsync(
                    new AgentRecord(
                        Billing, "claude-code", AgentTier.Full, Path.Combine(_root, "billing"), null, null, false, AgentStatus.Active),
                    token),
                Ct);
        }

        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        IReadOnlyList<ProjectSettings> described = [Alpha];
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var node = MachineNode.RunAsync(
            Registry, () => Volatile.Read(ref described), TextWriter.Null, residents: residents, keepTrying: true,
            cancellationToken: stopping.Token, interval: TimeSpan.FromMilliseconds(200));

        try
        {
            await UntilAsync(
                () => _alpha.Runtime.Nodes.Contains(NodeCatalogue.Machine) && gamma.Runtime.Nodes.Contains(NodeCatalogue.Machine),
                "the node did not join both brokers");
            _ = await new BrokerClient(_alpha.Operators).StopAsync(Billing, "a test", cancellationToken: Ct);
            await Task.Delay(500, Ct);

            var asked = new BrokerClient(gamma.Operators);
            _ = await asked.StartAsync(Billing, "a test", Ct);
            await Task.Delay(1000, Ct);
            Assert.Empty(residents);

            Volatile.Write(ref described, []);
            await UntilAsync(() => _beta.Runtime.Nodes.Contains(NodeCatalogue.Machine), "the one at the address was not joined");
            await Task.Delay(500, Ct);

            _ = await asked.StartAsync(Billing, "a test", Ct);
            await UntilAsync(() => residents.Values.Any(resident => resident.IsAlive), "it was still held by a project that is gone");
        }
        finally
        {
            await stopping.CancelAsync();
            _ = await node;

            foreach (var resident in residents.Values)
            {
                await resident.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task A_project_whose_file_is_being_written_is_not_taken_for_one_that_was_removed()
    {
        ProjectManifest.Write(_root, [Alpha with { Store = Path.Combine(_root, "alpha.db") }]);
        var read = MachineNode.Described(_root);
        Assert.Equal("alpha", Assert.Single(read()).Name.Value);

        var file = Assert.Single(Directory.GetFiles(_root, "project.json", SearchOption.AllDirectories));
        var whole = await File.ReadAllTextAsync(file, Ct);
        await File.WriteAllTextAsync(file, whole[..(whole.Length / 2)], Ct);
        Assert.Equal("alpha", Assert.Single(read()).Name.Value);

        File.Delete(file);
        Assert.Empty(read());
    }

    [Fact]
    public async Task A_project_included_while_it_runs_is_joined_and_one_withdrawn_is_left()
    {
        _ = await CheckoutAsync(new JsonObject { ["alpha"] = new JsonObject() });

        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var node = MachineNode.RunAsync(
            Registry, () => [Alpha], TextWriter.Null, keepTrying: true,
            cancellationToken: stopping.Token, interval: TimeSpan.FromMilliseconds(200));

        try
        {
            await UntilAsync(() => _alpha.Runtime.Nodes.Contains(NodeCatalogue.Machine), "alpha was not joined");
            Assert.DoesNotContain(NodeCatalogue.Machine, _beta.Runtime.Nodes);

            await RewriteProjectsAsync(new JsonObject { ["beta"] = new JsonObject { ["broker"] = _beta.Address } });

            await UntilAsync(() => _beta.Runtime.Nodes.Contains(NodeCatalogue.Machine), "beta, included later, was not joined");
            await UntilAsync(() => !_alpha.Runtime.Nodes.Contains(NodeCatalogue.Machine), "alpha, withdrawn, was still joined");
        }
        finally
        {
            await stopping.CancelAsync();
            _ = await node;
        }
    }

    [Fact]
    public async Task Serve_joins_only_the_projects_it_does_not_serve_itself()
    {
        _ = await CheckoutAsync(new JsonObject
        {
            ["alpha"] = new JsonObject(),
            ["beta"] = new JsonObject { ["broker"] = _beta.Address },
        });

        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var node = MachineNode.RunAsync(
            Registry, () => [Alpha], TextWriter.Null, onlyByAddress: true, keepTrying: true,
            cancellationToken: stopping.Token, interval: TimeSpan.FromMilliseconds(200));

        try
        {
            await UntilAsync(() => _beta.Runtime.Nodes.Contains(NodeCatalogue.Machine), "beta was not joined");
            await Task.Delay(600, Ct);
            Assert.DoesNotContain(NodeCatalogue.Machine, _alpha.Runtime.Nodes);
        }
        finally
        {
            await stopping.CancelAsync();
            _ = await node;
        }
    }

    [Fact]
    public async Task A_registry_that_includes_nothing_is_said_and_the_node_ends()
    {
        await File.WriteAllTextAsync(Registry, """{ "agents": {} }""", Ct);

        var said = new StringWriter();

        var code = await MachineNode.RunAsync(Registry, () => [], said, cancellationToken: Ct);

        Assert.Equal(78, code);
        Assert.Contains("includes no agent in a project", said.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Two_addresses_for_one_project_join_neither()
    {
        var catalogue = Read(new JsonObject
        {
            ["a"] = Agent("orders", new JsonObject { ["acme"] = new JsonObject { ["broker"] = "http://127.0.0.1:19101" } }),
            ["b"] = Agent("billing", new JsonObject { ["acme"] = new JsonObject { ["broker"] = "http://127.0.0.1:19102" } }),
            ["c"] = Agent("inventory", new JsonObject { ["beta"] = new JsonObject { ["broker"] = "http://127.0.0.1:19103" } }),
        });

        var reached = MachineNode.Projects(catalogue, []);

        var acme = Assert.Single(reached, reach => reach.Project == "acme");
        Assert.Null(acme.Endpoint);
        Assert.Contains("different addresses", acme.Problem, StringComparison.Ordinal);

        var beta = Assert.Single(reached, reach => reach.Project == "beta");
        Assert.Equal("http://127.0.0.1:19103", beta.Endpoint);
        Assert.True(beta.ByAddress);
    }

    [Fact]
    public void This_machines_own_project_is_joined_although_others_are_at_an_address_of_that_name()
    {
        var catalogue = Read(new JsonObject
        {
            ["a"] = Agent("orders", new JsonObject { ["alpha"] = new JsonObject() }),
            ["b"] = Agent("billing", new JsonObject { ["alpha"] = new JsonObject { ["broker"] = "http://127.0.0.1:19101" } }),
        });

        var alpha = Assert.Single(MachineNode.Projects(catalogue, [Alpha]));

        Assert.Equal(Alpha.Endpoint, alpha.Endpoint);
        Assert.False(alpha.ByAddress);
        Assert.Null(alpha.Problem);
    }

    [Fact]
    public async Task This_machines_own_project_is_offered_only_the_agents_that_are_in_it_here()
    {
        await File.WriteAllTextAsync(
            Registry,
            new JsonObject
            {
                ["agents"] = new JsonObject
                {
                    [AgentIdentity.Mint().ToString()] = Agent("orders", new JsonObject { ["alpha"] = new JsonObject() }),
                    [AgentIdentity.Mint().ToString()] = Agent("billing", new JsonObject { ["alpha"] = new JsonObject { ["broker"] = _beta.Address } }),
                },
            }.ToJsonString(),
            Ct);
        var inner = new StringWriter();
        var output = TextWriter.Synchronized(inner);
        string Said()
        {
            lock (output)
            {
                return inner.ToString();
            }
        }

        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var node = MachineNode.RunAsync(
            Registry, () => [Alpha], output, keepTrying: true, cancellationToken: stopping.Token, interval: TimeSpan.FromMilliseconds(100));

        await UntilAsync(() => Said().Contains("Can start:", StringComparison.Ordinal) || node.IsCompleted, "the node joined nothing");
        await stopping.CancelAsync();
        _ = await node;

        Assert.Contains("Can start: orders.", Said(), StringComparison.Ordinal);
        Assert.Contains("for them at another address, or at none: billing.", Said(), StringComparison.Ordinal);
        Assert.DoesNotContain(NodeCatalogue.Machine, _beta.Runtime.Nodes);
    }

    [Fact]
    public void A_project_this_machine_does_not_describe_and_no_address_reaches_is_said()
    {
        var catalogue = Read(new JsonObject { ["a"] = Agent("orders", new JsonObject { ["gone"] = new JsonObject() }) });

        var gone = Assert.Single(MachineNode.Projects(catalogue, [Alpha]));

        Assert.Null(gone.Endpoint);
        Assert.Contains("no project by that name", gone.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Up_with_no_project_named_joins_a_project_reached_only_by_address()
    {
        _ = await CheckoutAsync(new JsonObject { ["beta"] = new JsonObject { ["broker"] = _beta.Address } });

        var up = ToolProcess.Launch(
            [(ProjectManifest.PathVariable, _root), ("PARLEY_MACHINE", "tunnelled"), (NodeCatalogue.PathVariable, Registry)],
            "up");

        _running.Add(up);
        up.OutputDataReceived += (_, _) => { };
        up.ErrorDataReceived += (_, _) => { };
        up.BeginOutputReadLine();
        up.BeginErrorReadLine();

        await UntilAsync(() => _beta.Runtime.Nodes.Contains("tunnelled"), "`parley up` did not join beta by its address", 150);
    }

    [Fact]
    public void Up_with_nothing_included_says_so_and_exits()
    {
        File.WriteAllText(Registry, """{ "agents": {} }""");

        var (code, output, _) = ToolProcess.RunFully(
            [(ProjectManifest.PathVariable, _root), (NodeCatalogue.PathVariable, Registry)], "up");

        Assert.Equal(78, code);
        Assert.Contains("includes no agent in a project", output, StringComparison.Ordinal);
    }

    private ProjectSettings Alpha => new(ProjectName.Create("alpha"), string.Empty, _alpha.Address, null);

    private static JsonObject Agent(string name, JsonObject projects) => new()
    {
        ["name"] = name,
        ["command"] = StandingAgent.Command,
        ["workspace"] = Path.GetTempPath(),
        ["projects"] = projects,
    };

    private NodeCatalogue Read(JsonObject agents)
    {
        var keyed = new JsonObject();

        foreach (var (_, entry) in agents)
        {
            keyed[AgentIdentity.Mint().ToString()] = entry!.DeepClone();
        }

        File.WriteAllText(Registry, new JsonObject { ["agents"] = keyed }.ToJsonString());

        Assert.True(NodeCatalogue.TryReadFrom(Registry, out var catalogue, out var problem), problem);

        return catalogue;
    }

    private async Task<AgentIdentity> CheckoutAsync(JsonObject projects)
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

        await File.WriteAllTextAsync(
            Registry,
            new JsonObject
            {
                ["agents"] = new JsonObject
                {
                    [identity.ToString()] = new JsonObject
                    {
                        ["name"] = "billing",
                        ["command"] = StandingAgent.Command,
                        ["workspace"] = workspace,
                        ["projects"] = projects,
                    },
                },
            }.ToJsonString(),
            Ct);

        return identity;
    }

    private async Task RewriteProjectsAsync(JsonObject projects)
    {
        var registry = JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!.AsObject();
        var agent = registry["agents"]!.AsObject().Single().Value!.AsObject();

        agent["projects"] = projects;
        await ReplaceRegistryAsync(registry);
    }

    private async Task ReplaceRegistryAsync(JsonObject registry)
    {
        var staged = Registry + ".staged";
        await File.WriteAllTextAsync(staged, registry.ToJsonString(), Ct);

        // The running node reads the file every 200 ms, and Windows refuses to replace a file while it is open.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(staged, Registry, overwrite: true);

                return;
            }
            catch (Exception refused) when (refused is IOException or UnauthorizedAccessException && attempt < 50)
            {
                await Task.Delay(20, Ct);
            }
        }
    }

    private static async Task UntilAsync(Func<bool> condition, string because, int tries = 75)
    {
        for (var attempt = 0; attempt < tries && !condition(); attempt++)
        {
            await Task.Delay(200, Ct);
        }

        Assert.True(condition(), because);
    }
}
