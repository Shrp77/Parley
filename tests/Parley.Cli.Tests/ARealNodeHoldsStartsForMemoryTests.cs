using System.Collections.Concurrent;
using System.Text.Json;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Data.Sqlite;
using Parley.Client;
using Parley.Configuration;
using Parley.Core;
using Parley.Headless;
using Parley.Setup;
using Parley.Store;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>
/// Starts a person asks for reach a node through a real broker, wait while memory is low, leave the queue when the agent is
/// stopped, and are made when there is room.
/// </summary>
[Integration]
[Slow]
public sealed class ARealNodeHoldsStartsForMemoryTests : IAsyncDisposable
{
    private const long Gibibyte = 1L << 30;
    private const string Project = "beta";

    private static readonly string[] Roles = ["orders", "billing", "inventory"];

    private readonly SqliteConnection _store = ParleyDatabase.OpenInMemory();
    private readonly LoopbackOperator _broker;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-memory-" + Path.GetRandomFileName());
    private readonly ConcurrentDictionary<AgentIdentity, ResidentAgent> _residents = new();
    private readonly Dictionary<string, string> _identities = [];
    private long _free = 2 * Gibibyte;

    public ARealNodeHoldsStartsForMemoryTests()
    {
        _broker = LoopbackOperator.Start(_store);
        _ = Directory.CreateDirectory(_root);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        foreach (var resident in _residents.Values)
        {
            await resident.DisposeAsync();
        }

        await _broker.DisposeAsync();
        _store.Dispose();

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task Low_memory_starts_nobody_and_room_starts_those_still_wanted()
    {
        var gate = MemoryGate.For(_residents);
        gate.Read = () => new MachineMemory(Interlocked.Read(ref _free), 64 * Gibibyte);
        gate.Every = TimeSpan.FromMilliseconds(50);

        var said = new StringWriter();
        var output = TextWriter.Synchronized(said);
        using var channel = GrpcChannel.ForAddress(_broker.Address);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var catalogue = await CatalogueAsync(channel);
        var node = NodeCommand.RunAsync(channel, _broker.Address, catalogue, output, Project, _residents, stopping.Token);
        var person = new BrokerClient(_broker.Operators);

        async Task<MemoryWait?> WaitOf(string role) => (await person.RegistryAsync(Ct)).Single(row => row.Name == Name(role)).Turns?.Memory;

        try
        {
            foreach (var role in Roles)
            {
                // Refused until the node has joined.
                await UntilAsync(async () => (await person.StartAsync(Name(role), "a person asked", Ct)).Asked, said);
            }

            await UntilAsync(() => Task.FromResult(gate.Waiting.Count == 3), said);
            Assert.All(gate.Waiting, work => Assert.True(work.FromPerson));

            await Task.Delay(300, Ct);
            Assert.Empty(_residents);

            // The person asks how the machine stands, and its node says who waits, in order, with the largest programs.
            var stands = await person.DescribeMemoryAsync(Name("orders").Machine, TimeSpan.FromHours(1), Ct);
            Assert.NotNull(stands);
            Assert.Equal((64 * Gibibyte, 2 * Gibibyte), (stands.LimitBytes, stands.LeftBytes));
            Assert.Equal(gate.Waiting.Select(work => work.Key), stands.Waiting.Select(one => $"{Project}/{one.Agent}"));
            Assert.All(stands.Waiting, one => Assert.False(one.Command));
            Assert.Null(await person.DescribeMemoryAsync("nowhere", TimeSpan.FromHours(1), Ct));

            // The person takes back what was learnt of one kind, and another stays.
            gate.Learnt.Ran("dotnet test", "orders", Gibibyte);
            gate.Learnt.Ran("dotnet build", "orders", Gibibyte);
            gate.Learnt.Ran("dotnet test", "elsewhere", Gibibyte);
            var learnt = (await person.DescribeMemoryAsync(Name("orders").Machine, TimeSpan.FromHours(1), Ct))!.Kinds;
            var test = Assert.Single(learnt, kind => kind.Kind == "dotnet test");

            // One of a repository that is not in this project is neither shown nor forgotten.
            Assert.DoesNotContain(learnt, kind => kind.Repository == "elsewhere");
            Assert.False(await person.ForgetMemoryAsync(Name("orders").Machine, test with { Repository = "elsewhere" }, Ct));
            Assert.True(gate.Learnt.Forget("dotnet test", "elsewhere"));

            Assert.True(await person.ForgetMemoryAsync(Name("orders").Machine, test, Ct));
            Assert.False(await person.ForgetMemoryAsync(Name("orders").Machine, test, Ct));
            Assert.Null(await person.ForgetMemoryAsync("nowhere", test, Ct));
            Assert.Equal("dotnet build", Assert.Single(gate.Learnt.Kinds).Kind);

            if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
            {
                Assert.InRange(stands.Holders.Count, 1, MemoryHolders.Most);
            }

            // Stopped while it waits: it is not started when there is room.
            _ = await _broker.Operators.StopAsync(new Wire.StopRequest { Agent = Name("billing").Value }, cancellationToken: Ct);
            await UntilAsync(() => Task.FromResult(gate.Waiting.Count == 2), said);
            await UntilAsync(async () => await WaitOf("billing") is null, said);

            // The broker knows who waits, with the reading, and the person sends one on.
            Assert.Equal((2 * Gibibyte, MemoryLimits.For(64 * Gibibyte).ReleaseAt), (await WaitOf("orders")) is { } wait ? (wait.FreeBytes, wait.NeedsBytes) : default);
            Assert.True(await person.StartAnywayAsync(Name("orders"), "a person asked", Ct));
            await UntilAsync(() => Task.FromResult(_residents.Count == 1), said);
            Assert.Equal("orders", Assert.Single(_residents.Values).Name.Role);
            await UntilAsync(async () => await WaitOf("orders") is null, said);
            Assert.False(await person.StartAnywayAsync(Name("orders"), "a person asked", Ct));

            _ = Interlocked.Exchange(ref _free, 40 * Gibibyte);
            await UntilAsync(() => Task.FromResult(_residents.Count == 2), said);

            Assert.Equal(["inventory", "orders"], _residents.Values.Select(r => r.Name.Role).Order());
            Assert.Empty(gate.Waiting);

            // A heavy command: it may start with room, is held without, and its agent is given a turn once there is.
            var agents = new Wire.Agents.AgentsClient(channel);
            async Task<Wire.AskRoomReply> Room(string role, bool opened = false) => await agents.AskRoomAsync(
                new Wire.AskRoomRequest
                {
                    Agent = Name(role).Value,
                    LaunchToken = opened ? string.Empty : _residents.Values.FirstOrDefault(r => r.Name.Role == role)?.IssuedToken ?? string.Empty,
                },
                cancellationToken: Ct);

            Assert.Null((await Room("orders")).Wait);
            _ = Interlocked.Exchange(ref _free, 2 * Gibibyte);
            var held = await Room("orders");
            Assert.NotNull(held.Wait);
            Assert.True(held.Woken);

            // One this node does not run is held too, and not promised a turn.
            var opened = await Room("billing");
            Assert.NotNull(opened.Wait);
            Assert.False(opened.Woken);

            // Nor is a session somebody opened beside the process this node runs, and that process keeps its own place.
            var session = await AttachAsync(channel, "orders");
            var beside = await Room("orders", opened: true);
            Assert.NotNull(beside.Wait);
            Assert.False(beside.Woken);
            Assert.Equal(2, gate.Waiting.Count(work => work.Key.Contains("/orders@", StringComparison.Ordinal)));

            // That session's command goes when it closes, though the agent's own process is still attached, and the agent's own stays.
            session.Dispose();
            await UntilAsync(() => Task.FromResult(gate.Waiting.Count(work => work.Key.Contains("/orders@", StringComparison.Ordinal)) == 1), said);
            await UntilAsync(async () => await WaitOf("orders") is { Opened: false }, said);
            _ = Assert.Single(gate.Waiting, work => work.Key.EndsWith("#command", StringComparison.Ordinal));

            _ = Interlocked.Exchange(ref _free, 60 * Gibibyte);
            await UntilAsync(() => Task.FromResult(gate.Waiting.Count == 0), said);
            _ = Interlocked.Exchange(ref _free, 2 * Gibibyte);

            // A sub-agent that asks first, through the tool as the hook does, leaves the place to its agent.
            var asked = new StringWriter();
            _ = await RoomHere.RunAsync(
                new RepositoryAgent(Name("orders"), [new RepositoryInclusion(Project, _broker.Address)]),
                asked,
                _residents.Values.Single(r => r.Name.Role == "orders").IssuedToken,
                subAgent: true);
            Assert.StartsWith("held 1 ", asked.ToString(), StringComparison.Ordinal);
            Assert.Null((await Room("orders")).Wait);
            Assert.NotNull((await Room("orders")).Wait);

            // With nothing of the agent's own waiting, the wait is said to be the opened session's, and it too goes when that closes.
            session = await AttachAsync(channel, "inventory");
            Assert.NotNull((await Room("inventory", opened: true)).Wait);
            await UntilAsync(async () => await WaitOf("inventory") is { Opened: true }, said);
            session.Dispose();
            await UntilAsync(async () => await WaitOf("inventory") is null, said);
        }
        finally
        {
            await stopping.CancelAsync();

            try
            {
                _ = await node;
            }
            catch (Exception ex) when (ex is OperationCanceledException or RpcException { StatusCode: StatusCode.Cancelled })
            {
            }
        }
    }

    [Fact]
    public async Task What_waits_is_never_started_once_it_is_stopped_retired_or_opened_by_somebody()
    {
        var gate = MemoryGate.For(_residents);
        gate.Read = () => new MachineMemory(Interlocked.Read(ref _free), 64 * Gibibyte);
        gate.Every = TimeSpan.FromMilliseconds(50);

        var said = new StringWriter();
        using var channel = GrpcChannel.ForAddress(_broker.Address);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var catalogue = await CatalogueAsync(channel);
        var node = NodeCommand.RunAsync(channel, _broker.Address, catalogue, TextWriter.Synchronized(said), Project, _residents, stopping.Token);
        var person = new BrokerClient(_broker.Operators);

        try
        {
            foreach (var role in Roles)
            {
                await UntilAsync(async () => (await person.StartAsync(Name(role), "a person asked", Ct)).Asked, said);
            }

            await UntilAsync(() => Task.FromResult(gate.Waiting.Count == 3), said);
            await UntilAsync(async () => (await person.RegistryAsync(Ct)).Count(row => row.Turns?.Memory is not null) == 3, said);

            // A stop of one that only waits is something done, and is said to be.
            Assert.True((await person.StopAsync(Name("orders"), "a person asked", cancellationToken: Ct)).Changed);
            await UntilAsync(() => Task.FromResult(gate.Waiting.Count == 2), said);

            _ = await _broker.Operators.RetireAsync(new Wire.AgentRequest { Agent = Name("inventory").Value }, cancellationToken: Ct);
            await UntilAsync(() => Task.FromResult(gate.Waiting.Count == 1), said);
            Assert.False(await person.StartAnywayAsync(Name("inventory"), "a person asked", Ct));

            // Somebody opens its repository: a second process there would be two models in one checkout.
            using var opened = await AttachAsync(channel, "billing");
            await UntilAsync(() => Task.FromResult(gate.Waiting.Count == 0), said);

            // Its own command may still wait, and be let through, with no process started beside it.
            Assert.NotNull((await new Wire.Agents.AgentsClient(channel).AskRoomAsync(
                new Wire.AskRoomRequest { Agent = Name("billing").Value }, cancellationToken: Ct)).Wait);
            await UntilAsync(async () => await person.StartAnywayAsync(Name("billing"), "a person asked", Ct), said);
            await UntilAsync(() => Task.FromResult(gate.Waiting.Count == 0), said);

            _ = Interlocked.Exchange(ref _free, 60 * Gibibyte);
            await Task.Delay(500, Ct);
            Assert.Empty(_residents);
        }
        finally
        {
            await stopping.CancelAsync();

            try
            {
                _ = await node;
            }
            catch (Exception ex) when (ex is OperationCanceledException or RpcException { StatusCode: StatusCode.Cancelled })
            {
            }
        }
    }

    [Fact]
    public async Task A_start_that_waits_after_its_process_died_goes_when_somebody_opens_the_repository()
    {
        var gate = MemoryGate.For(_residents);
        gate.Read = () => new MachineMemory(Interlocked.Read(ref _free), 64 * Gibibyte);
        gate.Every = TimeSpan.FromMilliseconds(50);
        _ = Interlocked.Exchange(ref _free, 60 * Gibibyte);

        var said = new StringWriter();
        using var channel = GrpcChannel.ForAddress(_broker.Address);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var catalogue = await CatalogueAsync(channel);
        var node = NodeCommand.RunAsync(channel, _broker.Address, catalogue, TextWriter.Synchronized(said), Project, _residents, stopping.Token);
        var person = new BrokerClient(_broker.Operators);

        try
        {
            await UntilAsync(async () => (await person.StartAsync(Name("orders"), "a person asked", Ct)).Asked, said);
            await UntilAsync(() => Task.FromResult(_residents.Count == 1), said);
            var died = Assert.Single(_residents.Values);

            using (var process = System.Diagnostics.Process.GetProcessById(died.ProcessId))
            {
                process.Kill(entireProcessTree: true);
            }

            await UntilAsync(() => Task.FromResult(!died.IsAlive), said);
            _ = Interlocked.Exchange(ref _free, 2 * Gibibyte);
            await UntilAsync(async () => (await person.StartAsync(Name("orders"), "a person asked", Ct)).Asked && gate.Waiting.Count == 1, said);
            await UntilAsync(async () => (await person.RegistryAsync(Ct)).Any(row => row.Turns?.Memory is not null), said);

            using var opened = await AttachAsync(channel, "orders");
            await UntilAsync(() => Task.FromResult(gate.Waiting.Count == 0), said);

            // The session's own command is held, and it is not promised a turn that this node cannot give it.
            var held = await new Wire.Agents.AgentsClient(channel).AskRoomAsync(
                new Wire.AskRoomRequest { Agent = Name("orders").Value }, cancellationToken: Ct);
            Assert.NotNull(held.Wait);
            Assert.False(held.Woken);

            _ = Interlocked.Exchange(ref _free, 60 * Gibibyte);
            await Task.Delay(500, Ct);
            Assert.DoesNotContain(_residents.Values, resident => resident.IsAlive);
        }
        finally
        {
            await stopping.CancelAsync();

            try
            {
                _ = await node;
            }
            catch (Exception ex) when (ex is OperationCanceledException or RpcException { StatusCode: StatusCode.Cancelled })
            {
            }
        }
    }

    private async Task<AsyncServerStreamingCall<Wire.Event>> AttachAsync(GrpcChannel channel, string role)
    {
        var attached = new Wire.Agents.AgentsClient(channel).Attach(
            new Wire.AttachRequest
            {
                Agent = Name(role).Value,
                Adapter = "test",
                Tier = Wire.AgentTier.Pull,
                Identity = _identities[role],
                ProtocolVersion = ProtocolVersion.Current,
            },
            cancellationToken: Ct);
        Assert.True(await attached.ResponseStream.MoveNext(Ct));

        return attached;
    }

    private static AgentName Name(string role) => AgentName.Create($"{role}@{NodeCatalogue.Machine}");

    private static async Task UntilAsync(Func<Task<bool>> done, StringWriter said)
    {
        for (var look = 0; look < 200; look++)
        {
            if (await done())
            {
                return;
            }

            await Task.Delay(100, Ct);
        }

        Assert.Fail("It never came. The node said: " + said);
    }

    // Three checkouts, each registered here once, so the broker knows whom it may start.
    private async Task<string> CatalogueAsync(GrpcChannel channel)
    {
        var entries = new List<string>();

        foreach (var role in Roles)
        {
            var identity = AgentIdentity.Mint();
            _identities[role] = identity.ToString();
            var workspace = Path.Combine(_root, role);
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

            entries.Add(
                $$"""
                "{{identity}}": {
                  "name": "{{role}}",
                  "command": {{JsonSerializer.Serialize(StandingAgent.Command)}},
                  "workspace": {{JsonSerializer.Serialize(workspace)}},
                  "projects": { "{{Project}}": {} }
                }
                """);

            using var attached = await AttachAsync(channel, role);
        }

        var path = Path.Combine(_root, NodeCatalogue.DefaultFileName);
        await File.WriteAllTextAsync(path, $$"""{ "agents": { {{string.Join(",", entries)}} } }""", Ct);

        return path;
    }
}
