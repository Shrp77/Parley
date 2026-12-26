using System.Collections.Concurrent;
using System.Text.Json;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Data.Sqlite;
using Parley.Client;
using Parley.Configuration;
using Parley.Core;
using Parley.Headless;
using Parley.Headless.Tests;
using Parley.Store;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>
/// That a folder said to be safe to move can be moved at that moment, and that the agent then starts in the new one by itself, in every
/// project, whether the person told Parley first or not (SPEC.md §14, feature 067).
/// </summary>
/// <remarks>
/// Two brokers, two real node loops sharing one table, as <c>serve</c> runs them, and a real process working in the folder. Windows refuses
/// to move a folder anything has open, so there a <c>Directory.Move</c> that succeeds says more than any standing Parley could report.
/// </remarks>
[Integration]
[Slow]
public sealed class ARepositoryIsMovedForRealTests : IAsyncDisposable
{
    private const string Started =
        """{"type":"result","subtype":"success","is_error":false,"result":"STARTED","num_turns":1,"total_cost_usd":1,"permission_denials":[]}""";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
    private static readonly AgentName Billing = AgentName.Create("billing@" + NodeCatalogue.Machine);
    private static readonly AgentName Orders = AgentName.Create("orders@" + NodeCatalogue.Machine);

    private readonly SqliteConnection[] _stores = [ParleyDatabase.OpenInMemory(), ParleyDatabase.OpenInMemory()];
    private readonly LoopbackOperator[] _brokers;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-moved-" + Path.GetRandomFileName());
    private readonly AgentIdentity _identity = AgentIdentity.Mint();
    private readonly ConcurrentDictionary<AgentIdentity, ResidentAgent> _residents = new();
    private readonly StringWriter _said = new();
    private readonly TextWriter _output;

    public ARepositoryIsMovedForRealTests()
    {
        _output = TextWriter.Synchronized(_said);
        _brokers = [LoopbackOperator.Start(_stores[0]), LoopbackOperator.Start(_stores[1])];
        _ = Directory.CreateDirectory(_root);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Old => Path.Combine(_root, "billing");

    private string New => Path.Combine(_root, "work", "billing");

    private string Registry => Path.Combine(_root, NodeCatalogue.DefaultFileName);

    public async ValueTask DisposeAsync()
    {
        foreach (var broker in _brokers)
        {
            await broker.DisposeAsync().ConfigureAwait(false);
        }

        foreach (var store in _stores)
        {
            store.Dispose();
        }

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task It_starts_in_the_new_folder_by_itself_in_every_project(bool toldFirst)
    {
        await LayAsync();

        var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        GrpcChannel[] channels = [.. _brokers.Select(broker => GrpcChannel.ForAddress(broker.Address))];
        Task<int>[] nodes = [.. channels.Select((channel, at) => NodeCommand.RunAsync(
            channel, _brokers[at].Address, Registry, _output, at == 0 ? "alpha" : "beta", _residents, stopping.Token))];

        try
        {
            await UntilAsync(() => Task.FromResult(_brokers.All(broker => broker.Runtime.Nodes.Contains(NodeCatalogue.Machine))), "a node never joined");
            await UntilAsync(() => Task.FromResult(_brokers[0].Runtime.RequestAttention(Billing, "a test asks it to start")), "it was never asked to start");
            var first = await StartedAsync(except: null);

            if (toldFirst)
            {
                foreach (var broker in _brokers)
                {
                    Assert.True(await new BrokerClient(broker.Operators).StartMoveAsync(Billing, Ct));
                }

                await EverywhereAsync(row => row.Move is { Step: MoveStep.Safe }, "the folder was never said to be safe to move");

                Assert.False(first.IsAlive);
            }
            else
            {
                // Nobody told Parley: the agent is stopped for another reason, and its folder goes while nothing runs.
                foreach (var broker in _brokers)
                {
                    _ = await new BrokerClient(broker.Operators).StopAsync(Billing, "a test stops it", cancellationToken: Ct);
                }

                await UntilAsync(() => Task.FromResult(!first.IsAlive), "it was never stopped");
            }

            await MoveFolderAsync();

            if (!toldFirst)
            {
                // A start has the node look at once, where by itself it looks every 30 seconds (AMissingFolderHoldsItsAgentTests). The
                // stop is ended in the other project first, as the surfaces do it: one that still says stopped starts nothing here.
                Assert.True(await new BrokerClient(_brokers[1].Operators).EndStopAsync(Billing, Ct));
                var asked = await new BrokerClient(_brokers[0].Operators).StartAsync(Billing, "a test asks it to start", cancellationToken: Ct);

                Assert.Equal(SetupProblemKind.FolderMissing, asked.Setup?.Kind);
                await EverywhereAsync(row => row.Turns?.Setup is { Kind: SetupProblemKind.FolderMissing }, "a project was not told of the missing folder");
            }

            // What `parley enroll .` writes there (EnrolOnceTests has the command itself).
            await EnrolAsync(New);

            Assert.Equal(New, (await StartedAsync(except: first)).Workspace);
            await EverywhereAsync(
                row => row is { Move: null, Held: false, Status: AgentStatus.Active, Turns.Setup: null }
                    && WorkspacePath.SameRepository(row.Workspace!, New),
                "a project did not follow it to its new folder");
        }
        finally
        {
            await stopping.CancelAsync();

            foreach (var node in nodes)
            {
                try
                {
                    _ = await node;
                }
                catch (Exception ex) when (ex is OperationCanceledException || ex is RpcException { StatusCode: StatusCode.Cancelled })
                {
                }
            }

            foreach (var resident in _residents.Values)
            {
                await resident.DisposeAsync();
            }

            foreach (var channel in channels)
            {
                channel.Dispose();
            }

            stopping.Dispose();
        }
    }

    /// <summary>Here because it takes the same two brokers, node loops and process (SPEC.md §11.1).</summary>
    /// <param name="beforeTheyJoin">Whether the stop is told at the join, or to a node that is there already.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Stopped_in_one_project_it_is_started_by_neither_until_the_person_starts_it(bool beforeTheyJoin)
    {
        await LayAsync();

        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        GrpcChannel[] channels = [.. _brokers.Select(broker => GrpcChannel.ForAddress(broker.Address))];
        var beta = new BrokerClient(_brokers[1].Operators);

        if (beforeTheyJoin)
        {
            Assert.True((await beta.StopAsync(Billing, "a test stops it", cancellationToken: Ct)).Changed);
        }

        // Beta's node first and joined, so that its word is there before alpha asks for anything.
        List<Task<int>> nodes = [];

        try
        {
            foreach (var at in new[] { 1, 0 })
            {
                nodes.Add(NodeCommand.RunAsync(
                    channels[at], _brokers[at].Address, Registry, _output, at == 0 ? "alpha" : "beta", _residents, stopping.Token));
                await UntilAsync(() => Task.FromResult(_brokers[at].Runtime.Nodes.Contains(NodeCatalogue.Machine)), "a node never joined");
            }

            if (!beforeTheyJoin)
            {
                Assert.True((await beta.StopAsync(Billing, "a test stops it", cancellationToken: Ct)).Changed);
            }

            await UntilAsync(
                () =>
                {
                    // Until one is declined: the word that beta gives may still be on its way at the first.
                    _ = _brokers[0].Runtime.RequestAttention(Billing, "mail");

                    lock (_output)
                    {
                        return Task.FromResult(_said.ToString().Contains("not started, because the person stopped it in beta", StringComparison.Ordinal));
                    }
                },
                "alpha's start was never declined");

            await UntilAsync(() => Task.FromResult(!_residents.Values.Any(one => one.IsAlive)), "it runs though it is stopped");
            await Task.Delay(TimeSpan.FromSeconds(3), Ct);
            Assert.DoesNotContain(_residents.Values, one => one.IsAlive);

            // Ended in beta alone, and alpha's own work is what starts it.
            Assert.True(await beta.EndStopAsync(Billing, Ct));
            _ = await StartedAsync(except: null);
        }
        finally
        {
            await stopping.CancelAsync();

            foreach (var node in nodes)
            {
                try
                {
                    _ = await node;
                }
                catch (Exception ex) when (ex is OperationCanceledException || ex is RpcException { StatusCode: StatusCode.Cancelled })
                {
                }
            }

            foreach (var resident in _residents.Values)
            {
                await resident.DisposeAsync();
            }

            foreach (var channel in channels)
            {
                channel.Dispose();
            }
        }
    }

    [Fact]
    public async Task A_connection_that_drops_does_not_end_a_move_in_the_folder_an_earlier_one_left()
    {
        // Review, lens 1 run 1 on 7271a279: the node joined again with the registry it had started with, which had the agent in the
        // folder it was in before. The broker took that for the end of the move and started the agent in the folder being moved.
        await LayAsync();
        var sockets = new ConcurrentBag<System.Net.Sockets.Socket>();
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (asked, token) =>
            {
                var socket = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
                await socket.ConnectAsync(asked.DnsEndPoint, token);
                sockets.Add(socket);

                return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
            },
        };
        using var channel = GrpcChannel.ForAddress(_brokers[0].Address, new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = true });
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var node = NodeCommand.RunAsync(
            channel, _brokers[0].Address, Registry, _output, "alpha", _residents, stopping.Token, keepTrying: true);
        var person = new BrokerClient(_brokers[0].Operators);

        async Task<AgentRecord> RowAsync() => (await person.RegistryAsync(Ct)).Single(row => row.Name == Billing);

        try
        {
            await UntilAsync(() => Task.FromResult(_brokers[0].Runtime.Nodes.Contains(NodeCatalogue.Machine)), "the node never joined");

            await MoveFolderAsync();
            await EnrolAsync(New);
            await UntilAsync(async () => _brokers[0].Runtime.PlaceOf(Billing) is { } at && WorkspacePath.SameRepository(at, New)
                && await person.StartMoveAsync(Billing, Ct), "the second move never started");
            await UntilAsync(async () => (await RowAsync()).Move is { Step: MoveStep.Safe }, "it was never safe to move");

            foreach (var socket in sockets)
            {
                socket.Dispose();
            }

            await UntilAsync(async () => (await RowAsync()).Move is not { Step: MoveStep.Safe }, "the broker never saw the connection go");
            await UntilAsync(async () => (await RowAsync()).Move is { Step: MoveStep.Safe }, "the move did not outlast the connection");

            Assert.True((await RowAsync()).Held);
            Assert.DoesNotContain(_residents.Values, resident => resident.IsAlive);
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

            foreach (var resident in _residents.Values)
            {
                await resident.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task A_folder_that_changed_with_the_names_is_told_on_the_next_join_and_never_on_the_one_that_ends()
    {
        // Review, lens 1 run 2 on 5a24f95d: the report that ended the move went out as the node left to join again, so the start asked for
        // then went down with the connection, and nothing asked again. A rename, or another agent enrolled, within one look of the folder.
        const string OnlyAlpha = """{ "alpha": {} }""";
        _ = Directory.CreateDirectory(Old);
        await EnrolAsync(Old, OnlyAlpha);

        var heard = new ToldWhere();
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateSlimBuilder();
        _ = Microsoft.Extensions.DependencyInjection.GrpcServicesExtensions.AddGrpc(builder.Services);
        _ = Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(builder.Services, heard);
        _ = Microsoft.AspNetCore.Hosting.WebHostBuilderKestrelExtensions.ConfigureKestrel(
            builder.WebHost,
            options => options.Listen(
                System.Net.IPAddress.Loopback, 0, listen => listen.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http2));
        await using var broker = builder.Build();
        _ = Microsoft.AspNetCore.Builder.GrpcEndpointRouteBuilderExtensions.MapGrpcService<ToldWhere>(broker);
        await broker.StartAsync(Ct);

        var address = broker.Urls.Single();
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        using var channel = GrpcChannel.ForAddress(address);
        var node = NodeCommand.RunAsync(channel, address, Registry, _output, "alpha", _residents, stopping.Token);

        try
        {
            await UntilAsync(() => Task.FromResult(heard.Told(Old).Length > 0), "the node never said where it is");
            await MoveFolderAsync();
            await EnrolAsync(
                New, OnlyAlpha,
                $$""", "{{AgentIdentity.Mint()}}": { "name": "inventory", "command": "none", "workspace": {{JsonSerializer.Serialize(_root)}}, "projects": { "alpha": {} } }""");
            await UntilAsync(() => Task.FromResult(heard.Told(New).Contains(2)), "the new folder was never told on the next join");

            Assert.DoesNotContain(1, heard.Told(New));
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
        }
    }

    [Fact]
    public async Task A_registry_another_program_holds_open_does_not_keep_the_node_from_its_other_work()
    {
        // Review, lens 1 run 4 on fa026562: asked where its agents are, the node read the registry with no limit, in the loop every start,
        // stop and restart waits for.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "an open that waits for another program's lock is Windows'");
        _ = Directory.CreateDirectory(Old);
        await EnrolAsync(Old, """{ "alpha": {} }""");

        var heard = new ToldWhere();
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateSlimBuilder();
        _ = Microsoft.Extensions.DependencyInjection.GrpcServicesExtensions.AddGrpc(builder.Services);
        _ = Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(builder.Services, heard);
        _ = Microsoft.AspNetCore.Hosting.WebHostBuilderKestrelExtensions.ConfigureKestrel(
            builder.WebHost,
            options => options.Listen(
                System.Net.IPAddress.Loopback, 0, listen => listen.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http2));
        await using var broker = builder.Build();
        _ = Microsoft.AspNetCore.Builder.GrpcEndpointRouteBuilderExtensions.MapGrpcService<ToldWhere>(broker);
        await broker.StartAsync(Ct);

        var address = broker.Urls.Single();
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        using var channel = GrpcChannel.ForAddress(address);
        var node = NodeCommand.RunAsync(channel, address, Registry, _output, "alpha", _residents, stopping.Token);

        try
        {
            await UntilAsync(() => Task.FromResult(heard.Told(Old).Length > 0), "the node never said where it is");

            using (AnAgentThatIsNotSetUpIsNotStartedTests.Holding(Registry))
            {
                heard.Ask(new Wire.NodeCommand { Places = new Wire.TellPlaces { Token = "one" } });
                heard.Ask(new Wire.NodeCommand { Start = new Wire.StartAgent { Agent = "billing@" + NodeCatalogue.Machine } });

                await UntilAsync(() => Task.FromResult(heard.Held), "the start was never answered while the registry was held");
            }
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
        }
    }

    /// <summary>A broker that takes joins and keeps, of each place it is told, how many joins there had been.</summary>
    private sealed class ToldWhere : Wire.Nodes.NodesBase
    {
        private readonly ConcurrentQueue<(int Join, string Folder)> _told = new();
        private readonly System.Threading.Channels.Channel<Wire.NodeCommand> _asked =
            System.Threading.Channels.Channel.CreateUnbounded<Wire.NodeCommand>();

        private int _joins;

        /// <summary>Gets whether the node has said that another program holds a file it needs.</summary>
        public bool Held { get; private set; }

        public void Ask(Wire.NodeCommand command) => _asked.Writer.TryWrite(command);

        public int[] Told(string folder) => [.. _told.Where(one => one.Folder == folder).Select(one => one.Join)];

        public override async Task Join(Wire.JoinRequest request, IServerStreamWriter<Wire.NodeCommand> responseStream, ServerCallContext context)
        {
            _ = Interlocked.Increment(ref _joins);
            await responseStream.WriteAsync(new Wire.NodeCommand { Joined = new Wire.Joined { Machine = request.Machine } }).ConfigureAwait(false);

            await foreach (var command in _asked.Reader.ReadAllAsync(context.CancellationToken).ConfigureAwait(false))
            {
                await responseStream.WriteAsync(command).ConfigureAwait(false);
            }
        }

        public override Task<Wire.Empty> ReportPlaces(Wire.PlacesReport request, ServerCallContext context)
        {
            foreach (var place in request.Places)
            {
                _told.Enqueue((Volatile.Read(ref _joins), place.Folder));
            }

            return Task.FromResult(new Wire.Empty());
        }

        public override Task<Wire.Empty> ReportTurn(Wire.TurnReport request, ServerCallContext context)
        {
            Held |= request.Setup?.SetupProblem?.Kind == Wire.SetupProblemKind.FileHeld;

            return Task.FromResult(new Wire.Empty());
        }
    }

    /// <summary>Moves the folder as a person does: tried again while Windows is still letting go of what the ended process had open.</summary>
    private Task MoveFolderAsync()
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(New)!);

        return UntilAsync(
            () =>
            {
                try
                {
                    Directory.Move(Old, New);

                    return Task.FromResult(true);
                }
                catch (IOException)
                {
                    return Task.FromResult(false);
                }
            },
            "the folder could not be moved");
    }

    /// <summary>A checkout in two projects, owing one exchange in each.</summary>
    private async Task LayAsync()
    {
        _ = Directory.CreateDirectory(Old);
        await File.WriteAllTextAsync(
            Path.Combine(Old, ".mcp.json"),
            $$"""{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "parleyAgentId": "{{_identity}}" }""",
            Ct);
        await EnrolAsync(Old);

        foreach (var store in _stores)
        {
            var agents = new AgentRepository(store);
            await agents.UpsertAsync(
                new AgentRecord(Billing, "test", AgentTier.Headless, Old, null, null, false, AgentStatus.Active, Identity: _identity), Ct);
            await agents.UpsertAsync(new AgentRecord(Orders, "test", AgentTier.Pull, null, null, null, false, AgentStatus.Active), Ct);

            var speaking = new Broker.Broker(store, Parley.Broker.BrokerOptions.Default);
            await speaking.StartAsync(Orders, DateTimeOffset.UtcNow, Ct);
            var sent = await speaking.RequestAsync(
                Orders, Billing, "model-a", """{"ask":"is the invoice sent?"}""", DateTimeOffset.UtcNow, "room", Ct);
            Assert.NotNull(sent.Exchange);
        }
    }

    private Task EnrolAsync(string folder, string projects = """{ "alpha": {}, "beta": {} }""", string beside = "")
    {
        var command = StubRunner.Scripted(Path.Combine(_root, "runner"), [Started, StubRunner.Pause(300)]);

        return File.WriteAllTextAsync(
            Registry,
            $$"""
            { "agents": { "{{_identity}}": {
              "name": "billing", "command": {{JsonSerializer.Serialize(command)}}, "workspace": {{JsonSerializer.Serialize(folder)}},
              "projects": {{projects}} }{{beside}} } }
            """,
            Ct);
    }

    private async Task<ResidentAgent> StartedAsync(ResidentAgent? except)
    {
        ResidentAgent? started = null;
        await UntilAsync(
            () => Task.FromResult((started = _residents.Values.FirstOrDefault(one => one.IsAlive && one != except)) is not null),
            "it was never started");

        return started!;
    }

    private Task EverywhereAsync(Func<AgentRecord, bool> reads, string otherwise) => UntilAsync(
        async () =>
        {
            foreach (var broker in _brokers)
            {
                if (!reads((await new BrokerClient(broker.Operators).RegistryAsync(Ct)).Single(row => row.Name == Billing)))
                {
                    return false;
                }
            }

            return true;
        },
        otherwise);

    private async Task UntilAsync(Func<Task<bool>> met, string otherwise)
    {
        var deadline = DateTimeOffset.UtcNow + Patience;

        while (!await met())
        {
            if (DateTimeOffset.UtcNow >= deadline)
            {
                // The wrapper's own lock, which both nodes write under.
                lock (_output)
                {
                    Assert.Fail($"{otherwise}:{Environment.NewLine}{_said}");
                }
            }

            await Task.Delay(50, Ct);
        }
    }
}
