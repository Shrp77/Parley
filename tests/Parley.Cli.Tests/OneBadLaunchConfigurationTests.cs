using System.Text.Json.Nodes;
using Grpc.Net.Client;
using Parley.Broker;
using Parley.Core;
using Parley.Server;
using Parley.Setup;
using Parley.Store;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>
/// That a line which cannot be written refuses its own agent's answer and nothing else.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="OwnershipLine.WriteAsync(string?, string?, AgentName, AgentIdentity, string?, string?, CancellationToken)"/> promises to return
/// rather than throw, even for a registry that names a member twice or is a link. The facilitator's pass calls it for each
/// answer in turn after every answer has been marked answered, so a throw would strand every answer after it — neither
/// accepted nor held, never visited again, and "Parley is deciding" on both surfaces for ever.
/// </para>
/// <para>
/// Since feature 034 a line is written into this machine's Agents registry rather than each repository's
/// <c>.mcp.json</c>, so the one answer that cannot be written is an agent's that is not in the project here, and it must
/// strand no other.
/// </para>
/// </remarks>
[Integration]
public sealed class OneBadLaunchConfigurationTests : IAsyncDisposable
{
    private const string Project = "alpha";

    private readonly string _root = Directory.CreateTempSubdirectory("parley-badlaunch-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Registry => Path.Combine(_root, "node.json");

    private static AgentName Here(string role) => AgentName.Create($"{role}@{MachineName.Current}");

    public ValueTask DisposeAsync()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData("""{ "agents": { "ID": { "name": "orders", "projects": { "alpha": {} } }, "ID": { "name": "orders" } } }""")]
    [InlineData("""{ "agents": { "ID": { "name": "orders", "projects": { "alpha": {} } } }, "agents": { } }""")]
    public async Task A_member_written_twice_is_refused_rather_than_thrown(string registry)
    {
        await File.WriteAllTextAsync(Registry, registry.Replace("ID", AgentIdentity.Mint().ToString(), StringComparison.Ordinal), Ct);

        string? said;

        try
        {
            said = await OwnershipLine.WriteAsync(Registry, Project, Here("orders"), default, null, "orders, nothing else", Ct);
        }
        catch (Exception e)
        {
            Assert.Fail($"THREW {e.GetType().FullName}: {e.Message}");
            return;
        }

        Assert.NotNull(said);
    }

    [Fact]
    public async Task A_linked_registry_is_refused_rather_than_thrown()
    {
        var target = Path.Combine(_root, "elsewhere.json");
        var orders = AgentIdentity.Mint();

        MachineRegistry.Enrol(target, orders, "orders", _root, (Project, null));

        try
        {
            File.CreateSymbolicLink(Registry, target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("no symlink privilege: " + e.Message);
        }

        try
        {
            var said = await OwnershipLine.WriteAsync(Registry, Project, Here("orders"), default, null, "orders, nothing else", Ct);
            Assert.NotNull(said);
        }
        catch (Exception e)
        {
            Assert.Fail($"THREW {e.GetType().FullName}: {e.Message}");
        }

        // Nothing was written through the link.
        Assert.Null(MachineRegistry.OwnsIn(target, orders, Project));
    }

    [Theory]
    [InlineData("orders", "billing")]
    [InlineData("billing", "orders")]
    [InlineData("aaa", "zzz")]
    [InlineData("zzz", "aaa")]
    public async Task One_answer_that_cannot_be_written_in_a_pass_strands_no_other_answer(string badRole, string goodRole)
    {
        // The bad one is enrolled here but in another project, so its line has nowhere to go and is not applied.
        var bad = AgentIdentity.Mint();
        var good = AgentIdentity.Mint();

        MachineRegistry.Enrol(Registry, bad, badRole, Path.Combine(_root, badRole), ("beta", null));
        MachineRegistry.Enrol(Registry, good, goodRole, Path.Combine(_root, goodRole), (Project, null));

        using var store = ParleyDatabase.OpenInMemory();
        var runtime = BrokerRuntime.Over(store, BrokerOptions.Default, TimeProvider.System);
        await using var server = await ParleyServer.StartAsync(runtime, "http://127.0.0.1:0", cancellationToken: Ct);
        using var channel = GrpcChannel.ForAddress(server.Addresses[0]);
        var agents = new Wire.Agents.AgentsClient(channel);
        var operators = new Wire.Operators.OperatorsClient(channel);

        var streams = new List<IDisposable>();

        foreach (var agent in new[] { Here(badRole), Here(goodRole) })
        {
            var a = agents.Attach(new Wire.AttachRequest
            {
                Agent = agent.Value, Adapter = "test", Tier = Wire.AgentTier.Pull, Workspace = Path.Combine(_root, agent.Role),
                ProtocolVersion = ProtocolVersion.Current
            }, cancellationToken: Ct);
            Assert.True(await a.ResponseStream.MoveNext(Ct));
            streams.Add(a);
        }

        var log = new StringWriter();
        await ServeCommand.FacilitateOnceAsync(runtime, Project, Registry, log, Ct);

        foreach (var agent in new[] { Here(badRole), Here(goodRole) })
        {
            var q = Assert.Single((await agents.DrainInboxAsync(
                new Wire.DrainInboxRequest { Agent = agent.Value }, cancellationToken: Ct)).Messages);
            Assert.True((await agents.ResultAsync(new Wire.ResultRequest
            {
                From = agent.Value, ExchangeId = q.Message.ExchangeId, ResponderModel = "m",
                PayloadJson = new JsonObject
                {
                    ["outcomes"] = new JsonArray(new JsonObject
                    {
                        ["id"] = PayloadShape.WholeRequest, ["outcome"] = "answered", ["text"] = agent.Role + " things"
                    })
                }.ToJsonString()
            }, cancellationToken: Ct)).Ok);
        }

        string? thrown = null;
        for (var pass = 0; pass < 3; pass++)
        {
            try
            {
                await ServeCommand.FacilitateOnceAsync(runtime, Project, Registry, log, Ct);
            }
            catch (Exception e)
            {
                thrown ??= $"pass {pass}: {e.GetType().Name}: {e.Message}";
            }
        }

        var questions = (await operators.FacilitationAsync(new Wire.Empty(), cancellationToken: Ct)).Questions;
        var written = MachineRegistry.OwnsIn(Registry, good, Project);
        var report =
            $"thrown={thrown ?? "none"}\nlog=\n{log}\nquestions=\n" +
            string.Join("\n", questions.Select(q => $"  {q.Agent} {q.State} because='{q.WaitingBecause}'")) +
            $"\ngood line written={written ?? "none"}";

        foreach (var s in streams)
        {
            s.Dispose();
        }

        TestContext.Current.SendDiagnosticMessage(report);
        Assert.True(thrown is null && written == goodRole + " things", report);

        // The bad one waits for a person with the reason, and was not added to the project.
        var waiting = Assert.Single(questions, q => q.Agent == Here(badRole).Value);

        Assert.Equal(Wire.QuestionState.Waiting, waiting.State);
        Assert.Contains("not in project 'alpha' on this machine", waiting.WaitingBecause, StringComparison.Ordinal);
        Assert.False(MachineRegistry.Includes(Registry, bad, Project));
    }
}
