using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Grpc.Net.Client;
using Parley.Configuration;
using Parley.Core;
using Parley.Headless;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>
/// An agent held because Claude Code cannot take turns is let go when it is restarted as Antigravity (SPEC.md §11.1, §11.6).
/// </summary>
/// <remarks>
/// Real processes: one that says it is signed out, as Claude Code does, and one named <c>agy</c>. Only Claude Code's own lines
/// say that it has answered, so nothing Antigravity writes could end a hold.
/// </remarks>
[Integration]
public sealed class AnAgentMovedToAnotherRunnerIsLetGoTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private readonly string _root = Directory.CreateTempSubdirectory("parley-runner-moved").FullName;
    private readonly ConcurrentDictionary<AgentIdentity, ResidentAgent> _residents = new();
    private readonly Dictionary<string, AgentIdentity> _identities = [];
    private readonly StringWriter _written = new();
    private readonly TextWriter _output;
    private readonly ConcurrentQueue<Wire.LaunchReport> _launches = new();
    private readonly GrpcChannel _channel = GrpcChannel.ForAddress("http://127.0.0.1:1");
    private readonly TurnReporter _reporter;

    public AnAgentMovedToAnotherRunnerIsLetGoTests()
    {
        _output = TextWriter.Synchronized(_written);
        _reporter = new TurnReporter(
            new Wire.Nodes.NodesClient(_channel.Intercept(new TakesEveryReport(_launches))), "m1", TextWriter.Null);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Registry => Path.Combine(_root, "node.json");

    public void Dispose()
    {
        _channel.Dispose();

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task It_is_held_no_longer_and_the_others_still_are(bool toAntigravity)
    {
        var catalogue = Catalogued("billing", "orders");

        try
        {
            await StartedAndHeldAsync(catalogue);

            var billing = Running("billing")!;

            if (toAntigravity)
            {
                await MoveBillingAsync();
            }

            var before = _launches.Count;

            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = "billing@m1", Because = "another runner", Restart = true },
                catalogue, "alpha", _residents, _output, Ct, _reporter, Registry);
            await UntilAsync(() => Running("billing") is { } now && now != billing, "billing restarted");
            await UntilAsync(() => Running("billing")!.ResultsGiven > 0, "billing's first turn");

            Assert.Equal(toAntigravity ? RunnerKind.Antigravity : RunnerKind.Claude, Running("billing")!.Runner);
            Assert.Equal(!toAntigravity, NodeCommand.WaitsOf(_residents).Holds(_identities["billing"]));

            // A start lets go of the reason a broker holds, and a restart as the same runner keeps it (SPEC.md §11.6).
            Assert.All(_launches.Skip(before), launch => Assert.Equal(toAntigravity, launch.FreshStart));
            Assert.True(_launches.Count > before, "the restart was not reported");

            // It is no answer for the others: Claude Code is still signed out.
            Assert.True(NodeCommand.WaitsOf(_residents).Holds(_identities["orders"]));
        }
        finally
        {
            await EndedAsync();
        }
    }

    [Fact]
    public async Task One_whose_process_had_gone_is_let_go_when_it_is_started_as_another_runner()
    {
        var catalogue = Catalogued("billing");

        try
        {
            await StartedAndHeldAsync(catalogue);

            var billing = Running("billing")!;

            await MoveBillingAsync();
            await billing.DisposeAsync();
            await NodeCommand.StartAsync(
                new Wire.StartAgent { Agent = "billing@m1", Because = "more work" }, NodeCatalogue.ReadFrom(Registry), "alpha",
                _residents, _output, Ct, _reporter, catalogueFile: Registry);

            Assert.Equal(RunnerKind.Antigravity, Running("billing")!.Runner);
            Assert.False(NodeCommand.WaitsOf(_residents).Holds(_identities["billing"]));
        }
        finally
        {
            await EndedAsync();
        }
    }

    private async Task StartedAndHeldAsync(NodeCatalogue catalogue)
    {
        foreach (var role in _identities.Keys)
        {
            await NodeCommand.StartAsync(
                new Wire.StartAgent { Agent = role + "@m1", Because = "work" }, catalogue, "alpha", _residents, _output, Ct,
                _reporter, catalogueFile: Registry);
            await UntilAsync(() => NodeCommand.WaitsOf(_residents).Holds(_identities[role]), role + " held");
        }
    }

    private async Task MoveBillingAsync()
    {
        var registry = JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!;

        registry["agents"]![_identities["billing"].ToString()]!["command"] = AgyStub.Command(_root, AgyStub.Answers);
        await File.WriteAllTextAsync(Registry, registry.ToJsonString(), Ct);
    }

    private async Task EndedAsync()
    {
        foreach (var resident in _residents.Values)
        {
            await resident.DisposeAsync();
        }
    }

    private ResidentAgent? Running(string role) => _residents.GetValueOrDefault(_identities[role]);

    private async Task UntilAsync(Func<bool> so, string what)
    {
        var until = DateTime.UtcNow + Patience;

        while (!so())
        {
            string text;

            lock (_output)
            {
                text = _written.ToString();
            }

            Assert.True(DateTime.UtcNow < until, $"never saw {what}:{Environment.NewLine}{text}");
            await Task.Delay(20, Ct);
        }
    }

    private NodeCatalogue Catalogued(params string[] roles)
    {
        var stub = Path.Combine(_root, "claude-stub.ps1");

        File.WriteAllLines(stub,
        [
            "function Say($line) { [Console]::Out.WriteLine($line); [Console]::Out.Flush() }",
            """Say '{"type":"system","subtype":"init","session_id":"s","model":"stub"}'""",
            "while ($null -ne ($line = [Console]::In.ReadLine())) {",
            """  Say '{"type":"assistant","message":{"model":"<synthetic>","content":[]},"parent_tool_use_id":null,"error":"authentication_failed","is_api_error_message":true}'""",
            """  Say '{"type":"result","subtype":"success","is_error":true,"result":"no","num_turns":1,"total_cost_usd":0,"permission_denials":[]}'""",
            "}",
        ]);

        var agents = new JsonObject();

        foreach (var role in roles)
        {
            var workspace = Directory.CreateDirectory(Path.Combine(_root, role)).FullName;
            var identity = _identities[role] = AgentIdentity.Mint();

            File.WriteAllText(
                Path.Combine(workspace, LaunchConfiguration.FileName),
                $$"""{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "{{LaunchConfiguration.IdentityMember}}": "{{identity}}" }""");
            AgyStub.WriteServers(workspace);

            agents[identity.ToString()] = new JsonObject
            {
                ["name"] = role,
                ["command"] = "pwsh -NoProfile -NonInteractive -File \"" + stub + "\" --input-format stream-json",
                ["workspace"] = workspace,
                ["projects"] = new JsonObject { ["alpha"] = new JsonObject() },
            };
        }

        File.WriteAllText(Registry, new JsonObject { ["agents"] = agents }.ToJsonString(new JsonSerializerOptions()));

        return NodeCatalogue.ReadFrom(Registry);
    }

    /// <summary>Answers every report at once, keeping what each launch said, so nothing listens and nothing waits.</summary>
    private sealed class TakesEveryReport(ConcurrentQueue<Wire.LaunchReport> launches) : Interceptor
    {
        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
            TRequest request,
            ClientInterceptorContext<TRequest, TResponse> context,
            AsyncUnaryCallContinuation<TRequest, TResponse> continuation)
        {
            if (request is Wire.LaunchReport launch)
            {
                launches.Enqueue(launch);
            }

            return new AsyncUnaryCall<TResponse>(
                Task.FromResult(Activator.CreateInstance<TResponse>()),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => [],
                () => { });
        }
    }
}
