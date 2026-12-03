using System.Collections.Concurrent;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Data.Sqlite;
using Parley.Configuration;
using Parley.Core;
using Parley.Headless;
using Parley.Store;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>
/// That a node reports a turn under the name the asking project gave the agent, not the name of the project that started
/// its process (SPEC.md §11.6).
/// </summary>
/// <remarks>
/// Found by review, lens 2 run 108 and lens 1 run 106. One checkout is one process in every project that enrols it, under
/// a name in each, and the process carries the name of whichever started it. A turn another project asked for was
/// reported under that name, so that project recorded the wrong agent's turn: another agent showed as working, and the
/// one asked showed nothing.
/// </remarks>
[Integration]
public sealed class ATurnIsReportedUnderTheAskingProjectsNameTests : IAsyncDisposable
{
    private const string Project = "beta";
    private const string Token = "started-by-alpha";

    private static readonly AgentName StartedAs = AgentName.Create("billing@" + NodeCatalogue.Machine);
    private static readonly AgentName AskedAs = AgentName.Create("orders@" + NodeCatalogue.Machine);

    private readonly SqliteConnection _store = ParleyDatabase.OpenInMemory();
    private readonly LoopbackOperator _broker;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-asked-name-" + Path.GetRandomFileName());

    public ATurnIsReportedUnderTheAskingProjectsNameTests()
    {
        _broker = LoopbackOperator.Start(_store);
        _ = Directory.CreateDirectory(_root);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _broker.DisposeAsync().ConfigureAwait(false);
        _store.Dispose();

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
    public async Task A_turn_another_project_asked_for_is_reported_under_that_projects_name(bool attachedHere)
    {
        var identity = AgentIdentity.Mint();
        var workspace = Path.Combine(_root, "checkout");
        _ = Directory.CreateDirectory(workspace);

        // Started as billing by the other project; since 034 an agent has one name on a machine, so the name this project
        // asks by is the one the registry holds now, after a rename.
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
            "{ \"agents\": { \"" + identity + "\": { \"name\": \"orders\", \"command\": "
            + System.Text.Json.JsonSerializer.Serialize(StandingAgent.Command) + ", \"workspace\": "
            + System.Text.Json.JsonSerializer.Serialize(workspace)
            + ", \"projects\": { \"alpha\": {}, \"" + Project + "\": {} } } } }",
            Ct);

        // The process the other project started, which never answers, so its turn stays running.
        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        await using var resident = ResidentAgent.Start(
            StartedAs,
            InvocationCommand.Parse(StandingAgent.Command),
            workspace,
            TimeProvider.System,
            new Dictionary<string, string> { [LaunchToken.Variable] = Token });
        residents[identity] = resident;

        using var channel = GrpcChannel.ForAddress(_broker.Address);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var node = NodeCommand.RunAsync(channel, _broker.Address, cataloguePath, TextWriter.Null, Project, residents, stopping.Token);

        try
        {
            // This project's adapter in that process, attached under this project's name, once its node has rejoined:
            // the broker asks for a turn. With none attached here it asks for a start, which finds the process already
            // running and gives it a turn there (lens 3 run 120).
            using var detach = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            using var attached = new Wire.Agents.AgentsClient(channel).Attach(
                new Wire.AttachRequest
                {
                    Agent = AskedAs.Value,
                    Adapter = "test",
                    Tier = Wire.AgentTier.Pull,
                    Identity = identity.ToString(),
                    LaunchToken = Token,
                    ProtocolVersion = ProtocolVersion.Current,
                },
                cancellationToken: detach.Token);
            Assert.True(await attached.ResponseStream.MoveNext(Ct));

            if (!attachedHere)
            {
                // Registered here, and gone: a start is asked for.
                await detach.CancelAsync();

                for (var tries = 0; tries < 50 && _broker.Runtime.Attached.Contains(AskedAs.Value); tries++)
                {
                    await Task.Delay(100, Ct);
                }

                Assert.DoesNotContain(AskedAs.Value, _broker.Runtime.Attached);
            }

            var asked = false;

            for (var tries = 0; tries < 50 && _broker.Runtime.TurnRunningSince(AskedAs) is null; tries++)
            {
                asked |= _broker.Runtime.RequestAttention(AskedAs, "a test asks for a turn");
                await Task.Delay(200, Ct);
            }

            Assert.True(asked, "the broker never asked the node for a turn, so this probe measured nothing");
            Assert.NotNull(_broker.Runtime.TurnRunningSince(AskedAs));
            Assert.Null(_broker.Runtime.TurnRunningSince(StartedAs));
        }
        finally
        {
            await stopping.CancelAsync();

            try
            {
                _ = await node;
            }
            catch (Exception ex) when (ex is OperationCanceledException
                                       || ex is RpcException { StatusCode: StatusCode.Cancelled })
            {
            }
        }
    }
}
