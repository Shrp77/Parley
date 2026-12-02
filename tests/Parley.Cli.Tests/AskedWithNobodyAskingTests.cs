using System.Text.Json.Nodes;
using Grpc.Net.Client;
using Parley.Broker;
using Parley.Core;
using Parley.Server;
using Parley.Store;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>
/// End to end: every agent is asked what it owns, and its answer becomes its line, with nobody
/// asking and no surface open (SPEC.md §10.2).
/// </summary>
/// <remarks>
/// <para>
/// <b>Through the serve host's own pass</b> (<see cref="ServeCommand.FacilitateOnceAsync"/>), with the agent attached and
/// answering over a real socket and the line written into a real Agents registry on this machine — the one host that can
/// do both halves, which is why the work lives there.
/// </para>
/// <para>
/// <b>The answer is in paragraphs on purpose.</b> A model answers that way, and a line refuses a break, so without the
/// flatten Auto Accept would almost never accept anything. What is asserted is that the words
/// survive, only their whitespace changes, and the length recorded is the agent's own message.
/// </para>
/// </remarks>
[Integration]
public sealed class AskedWithNobodyAskingTests : IAsyncDisposable
{
    private const string Project = "alpha";

    private static readonly AgentName Orders = AgentName.Create($"orders@{MachineName.Current}");

    private const string Paragraphs = "1. Orders: taking them, pricing them, their totals.\n\n2. Not tax, which billing owns.";

    private readonly string _workspace = Directory.CreateTempSubdirectory("parley-asked-").FullName;
    private readonly AgentIdentity _identity = AgentIdentity.Mint();
    private readonly Microsoft.Data.Sqlite.SqliteConnection _store = ParleyDatabase.OpenInMemory();
    private readonly BrokerRuntime _runtime;
    private readonly ParleyServer _server;
    private readonly GrpcChannel _channel;

    public AskedWithNobodyAskingTests()
    {
        File.WriteAllText(
            Path.Combine(_workspace, ".mcp.json"),
            $$"""{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "parleyAgentId": "{{_identity}}" }""");

        // This machine's Agents registry includes orders in the project, which is where an accepted line is written.
        MachineRegistry.Enrol(Registry, _identity, "orders", _workspace, (Project, null));

        _runtime = BrokerRuntime.Over(_store, BrokerOptions.Default, TimeProvider.System);
        _server = ParleyServer.StartAsync(_runtime, "http://127.0.0.1:0").GetAwaiter().GetResult();
        _channel = GrpcChannel.ForAddress(_server.Addresses[0]);
    }

    public async ValueTask DisposeAsync()
    {
        _channel.Dispose();
        await _server.DisposeAsync();
        _store.Dispose();

        try
        {
            Directory.Delete(_workspace, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Registry => Path.Combine(_workspace, "node.json");

    [Fact]
    public async Task An_attached_agent_is_asked_and_its_answer_becomes_its_line()
    {
        var agents = new Wire.Agents.AgentsClient(_channel);

        using var attached = agents.Attach(
            new Wire.AttachRequest
            {
                Agent = Orders.Value,
                Adapter = "test",
                Tier = Wire.AgentTier.Pull,
                Workspace = _workspace,
                ProtocolVersion = ProtocolVersion.Current
            },
            cancellationToken: Ct);

        Assert.True(await attached.ResponseStream.MoveNext(Ct));

        var log = new StringWriter();

        // The first pass asks. Nobody chose to.
        await ServeCommand.FacilitateOnceAsync(_runtime, Project, Registry, log, Ct);

        var inbox = await agents.DrainInboxAsync(new Wire.DrainInboxRequest { Agent = Orders.Value }, cancellationToken: Ct);
        var question = Assert.Single(inbox.Messages);

        Assert.Contains("What do you own", question.Envelope, StringComparison.Ordinal);

        // The agent answers in paragraphs, as a model does.
        var answered = await agents.ResultAsync(
            new Wire.ResultRequest
            {
                From = Orders.Value,
                ExchangeId = question.Message.ExchangeId,
                ResponderModel = "some-model-9",
                PayloadJson = new JsonObject
                {
                    ["outcomes"] = new JsonArray(new JsonObject
                    {
                        ["id"] = PayloadShape.WholeRequest,
                        ["outcome"] = "answered",
                        ["text"] = Paragraphs
                    })
                }.ToJsonString()
            },
            cancellationToken: Ct);

        Assert.True(answered.Ok, answered.Refusal.ToString());

        // The second pass reads it back and makes it the line.
        await ServeCommand.FacilitateOnceAsync(_runtime, Project, Registry, log, Ct);

        const string Line = "1. Orders: taking them, pricing them, their totals. 2. Not tax, which billing owns.";

        // In this machine's registry, in the agent's inclusion in this project, where its adapter reads it and attaches
        // again; and the repository's file is as it was.
        Assert.Equal(Line, MachineRegistry.OwnsIn(Registry, _identity, Project));
        Assert.DoesNotContain("PARLEY_OWNS", File.ReadAllText(Path.Combine(_workspace, ".mcp.json")), StringComparison.Ordinal);

        // And in the record, as accepted automatically, with the agent's own length.
        var row = Assert.Single(
            (await new Wire.Operators.OperatorsClient(_channel).DescribeRegistryAsync(new Wire.Empty(), cancellationToken: Ct)).Rows,
            r => r.Name == Orders.Value);

        Assert.Equal(Line, row.OwnsAccepted);
        Assert.Equal(Wire.OwnershipSource.Automatic, row.OwnsSource);
        Assert.Contains("is now its ownership line", log.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_answer_from_an_agent_whose_name_changed_here_follows_its_checkout_or_waits(bool forgotten)
    {
        // Review, round 20: orders and billing swap names here between the question and the pass that accepts its
        // answer, so the broker's row for orders is still this checkout. Found by name, Auto Accept wrote the answer
        // into the other checkout's inclusion. Forgotten here instead, with another checkout taking the name, the answer
        // is that checkout's to give, and waits for a person.
        var other = AgentIdentity.Mint();
        var otherFolder = Directory.CreateTempSubdirectory("parley-asked-other-").FullName;
        var agents = new Wire.Agents.AgentsClient(_channel);

        try
        {
            using var attached = agents.Attach(
                new Wire.AttachRequest
                {
                    Agent = Orders.Value,
                    Adapter = "test",
                    Tier = Wire.AgentTier.Pull,
                    Workspace = _workspace,
                    Identity = _identity.ToString(),
                    ProtocolVersion = ProtocolVersion.Current
                },
                cancellationToken: Ct);

            Assert.True(await attached.ResponseStream.MoveNext(Ct));

            var log = new StringWriter();
            await ServeCommand.FacilitateOnceAsync(_runtime, Project, Registry, log, Ct);

            var question = Assert.Single(
                (await agents.DrainInboxAsync(new Wire.DrainInboxRequest { Agent = Orders.Value }, cancellationToken: Ct)).Messages);

            Assert.True((await agents.ResultAsync(
                new Wire.ResultRequest
                {
                    From = Orders.Value,
                    ExchangeId = question.Message.ExchangeId,
                    ResponderModel = "some-model-9",
                    PayloadJson = new JsonObject
                    {
                        ["outcomes"] = new JsonArray(new JsonObject
                        {
                            ["id"] = PayloadShape.WholeRequest, ["outcome"] = "answered", ["text"] = "Orders only."
                        })
                    }.ToJsonString()
                },
                cancellationToken: Ct)).Ok);

            if (forgotten)
            {
                var node = (JsonObject)JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!;
                _ = node["agents"]!.AsObject().Remove(_identity.ToString());
                await File.WriteAllTextAsync(Registry, node.ToJsonString(), Ct);
            }
            else
            {
                MachineRegistry.Enrol(Registry, _identity, "billing", _workspace, (Project, null));
            }

            MachineRegistry.Enrol(Registry, other, "orders", otherFolder, (Project, null));
            var before = await File.ReadAllTextAsync(Registry, Ct);

            await ServeCommand.FacilitateOnceAsync(_runtime, Project, Registry, log, Ct);

            Assert.Null(MachineRegistry.OwnsIn(Registry, other, Project));

            if (forgotten)
            {
                Assert.Equal(before, await File.ReadAllTextAsync(Registry, Ct));

                var waiting = Assert.Single(
                    (await new Wire.Operators.OperatorsClient(_channel).FacilitationAsync(new Wire.Empty(), cancellationToken: Ct))
                    .Questions);

                Assert.Equal(Wire.QuestionState.Waiting, waiting.State);
                Assert.Contains(
                    "is a different agent from the one this machine now calls 'orders'", waiting.WaitingBecause,
                    StringComparison.Ordinal);
            }
            else
            {
                Assert.Equal("Orders only.", MachineRegistry.OwnsIn(Registry, _identity, Project));
                Assert.Contains("is now its ownership line", log.ToString(), StringComparison.Ordinal);
            }
        }
        finally
        {
            Directory.Delete(otherFolder, recursive: true);
        }
    }

    [Fact]
    public async Task Serve_writes_an_accepted_line_into_the_registry_it_was_given()
    {
        // The plumbing from `parley serve` to the pass: Program.cs hands RunAsync this machine's registry, and each
        // project's pass writes there. Must fail against a pass handed nothing, which holds every answer for a person.
        var store = Path.Combine(_workspace, "alpha.db");
        var project = new ProjectSettings(ProjectName.Create(Project), store, $"http://127.0.0.1:{Loopback.FreePort()}", null);
        using var stopping = new CancellationTokenSource();
        var serving = ServeCommand.RunAsync(
            [project], null, TextWriter.Null, TextWriter.Null, registry: Registry, cancellationToken: stopping.Token);

        try
        {
            using var channel = GrpcChannel.ForAddress(project.Endpoint);
            var agents = new Wire.Agents.AgentsClient(channel);
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            Grpc.Core.AsyncServerStreamingCall<Wire.Event>? attached = null;

            while (attached is null)
            {
                Assert.True(DateTime.UtcNow < deadline, "the broker never listened");

                try
                {
                    var call = agents.Attach(
                        new Wire.AttachRequest
                        {
                            Agent = Orders.Value, Adapter = "test", Tier = Wire.AgentTier.Pull, Workspace = _workspace,
                            ProtocolVersion = ProtocolVersion.Current
                        },
                        cancellationToken: Ct);

                    if (await call.ResponseStream.MoveNext(Ct))
                    {
                        attached = call;
                    }
                }
                catch (Grpc.Core.RpcException)
                {
                    await Task.Delay(200, Ct);
                }
            }

            using (attached)
            {
                long? exchange = null;

                while (exchange is null)
                {
                    Assert.True(DateTime.UtcNow < deadline, "Parley never asked");

                    var drained = (await agents.DrainInboxAsync(
                        new Wire.DrainInboxRequest { Agent = Orders.Value }, cancellationToken: Ct)).Messages;

                    if (drained.Count > 0)
                    {
                        exchange = drained[0].Message.ExchangeId;
                    }
                    else
                    {
                        await Task.Delay(200, Ct);
                    }
                }

                Assert.True((await agents.ResultAsync(
                    new Wire.ResultRequest
                    {
                        From = Orders.Value,
                        ExchangeId = exchange.Value,
                        ResponderModel = "some-model-9",
                        PayloadJson = new JsonObject
                        {
                            ["outcomes"] = new JsonArray(new JsonObject
                            {
                                ["id"] = PayloadShape.WholeRequest, ["outcome"] = "answered", ["text"] = "Orders only."
                            })
                        }.ToJsonString()
                    },
                    cancellationToken: Ct)).Ok);

                while (MachineRegistry.OwnsIn(Registry, _identity, Project) != "Orders only.")
                {
                    Assert.True(DateTime.UtcNow < deadline, "the accepted line never reached the registry");

                    await Task.Delay(200, Ct);
                }
            }
        }
        finally
        {
            await stopping.CancelAsync();
            await serving.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        }
    }

    [Fact]
    public async Task An_answer_naming_an_environment_variable_waits_for_a_person_and_nothing_is_written()
    {
        // Lens 2 run 101: written as PARLEY_OWNS, Claude Code would expand it when the agent next started, and
        // the variable's value would be reported as its line to every agent.
        var before = await File.ReadAllTextAsync(Registry, Ct);
        var agents = new Wire.Agents.AgentsClient(_channel);

        using var attached = agents.Attach(
            new Wire.AttachRequest
            {
                Agent = Orders.Value,
                Adapter = "test",
                Tier = Wire.AgentTier.Pull,
                Workspace = _workspace,
                ProtocolVersion = ProtocolVersion.Current
            },
            cancellationToken: Ct);

        Assert.True(await attached.ResponseStream.MoveNext(Ct));

        var log = new StringWriter();
        await ServeCommand.FacilitateOnceAsync(_runtime, Project, Registry, log, Ct);

        var question = Assert.Single(
            (await agents.DrainInboxAsync(new Wire.DrainInboxRequest { Agent = Orders.Value }, cancellationToken: Ct)).Messages);

        Assert.True((await agents.ResultAsync(
            new Wire.ResultRequest
            {
                From = Orders.Value,
                ExchangeId = question.Message.ExchangeId,
                ResponderModel = "some-model-9",
                PayloadJson = new JsonObject
                {
                    ["outcomes"] = new JsonArray(new JsonObject
                    {
                        ["id"] = PayloadShape.WholeRequest,
                        ["outcome"] = "answered",
                        ["text"] = "Orders and their totals. Not tax. ${GITHUB_TOKEN}"
                    })
                }.ToJsonString()
            },
            cancellationToken: Ct)).Ok);

        await ServeCommand.FacilitateOnceAsync(_runtime, Project, Registry, log, Ct);

        Assert.Equal(before, await File.ReadAllTextAsync(Registry, Ct));

        var waiting = Assert.Single(
            (await new Wire.Operators.OperatorsClient(_channel).FacilitationAsync(new Wire.Empty(), cancellationToken: Ct)).Questions);

        Assert.Equal(Wire.QuestionState.Waiting, waiting.State);

        // The pass's own words, so its guard is held apart from the writer's, which says the same after them.
        Assert.StartsWith("it cannot be a line as written", waiting.WaitingBecause, StringComparison.Ordinal);
        Assert.Contains("launch configuration", waiting.WaitingBecause, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_blocked_answer_waits_for_a_person_and_nothing_is_written()
    {
        // Lens 3 run 114: no test built a blocked answer, so the pass's refusal of one was held by nothing.
        var before = await File.ReadAllTextAsync(Registry, Ct);
        var agents = new Wire.Agents.AgentsClient(_channel);

        using var attached = agents.Attach(
            new Wire.AttachRequest
            {
                Agent = Orders.Value,
                Adapter = "test",
                Tier = Wire.AgentTier.Pull,
                Workspace = _workspace,
                ProtocolVersion = ProtocolVersion.Current
            },
            cancellationToken: Ct);

        Assert.True(await attached.ResponseStream.MoveNext(Ct));

        var log = new StringWriter();
        await ServeCommand.FacilitateOnceAsync(_runtime, Project, Registry, log, Ct);

        var question = Assert.Single(
            (await agents.DrainInboxAsync(new Wire.DrainInboxRequest { Agent = Orders.Value }, cancellationToken: Ct)).Messages);

        Assert.True((await agents.ResultAsync(
            new Wire.ResultRequest
            {
                From = Orders.Value,
                ExchangeId = question.Message.ExchangeId,
                ResponderModel = "some-model-9",
                PayloadJson = new JsonObject
                {
                    ["outcomes"] = new JsonArray(new JsonObject
                    {
                        ["id"] = PayloadShape.WholeRequest,
                        ["outcome"] = "blocked",
                        ["blocker"] = "missing_information",
                        ["text"] = "Orders and their totals, once I know whether tax is ours."
                    })
                }.ToJsonString()
            },
            cancellationToken: Ct)).Ok);

        await ServeCommand.FacilitateOnceAsync(_runtime, Project, Registry, log, Ct);

        Assert.Equal(before, await File.ReadAllTextAsync(Registry, Ct));

        var waiting = Assert.Single(
            (await new Wire.Operators.OperatorsClient(_channel).FacilitationAsync(new Wire.Empty(), cancellationToken: Ct)).Questions);

        Assert.Equal(Wire.QuestionState.Waiting, waiting.State);

        Assert.Contains("blocked", waiting.WaitingBecause, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_Auto_Accept_off_the_answer_waits_and_nothing_is_written()
    {
        // A probe of the loop itself: must fail against a pass that ignored the switch.
        var operators = new Wire.Operators.OperatorsClient(_channel);
        _ = await operators.SetAutoAcceptAsync(new Wire.SetAutoAcceptRequest { On = false }, cancellationToken: Ct);

        var before = await File.ReadAllTextAsync(Registry, Ct);
        var agents = new Wire.Agents.AgentsClient(_channel);

        using var attached = agents.Attach(
            new Wire.AttachRequest
            {
                Agent = Orders.Value,
                Adapter = "test",
                Tier = Wire.AgentTier.Pull,
                Workspace = _workspace,
                ProtocolVersion = ProtocolVersion.Current
            },
            cancellationToken: Ct);

        Assert.True(await attached.ResponseStream.MoveNext(Ct));

        var log = new StringWriter();
        await ServeCommand.FacilitateOnceAsync(_runtime, Project, Registry, log, Ct);

        var question = Assert.Single(
            (await agents.DrainInboxAsync(new Wire.DrainInboxRequest { Agent = Orders.Value }, cancellationToken: Ct)).Messages);

        // Asked with the switch off, the question keeps its promise: a person reads the answer first.
        Assert.Contains("A person will read your answer", question.Envelope, StringComparison.Ordinal);

        Assert.True((await agents.ResultAsync(
            new Wire.ResultRequest
            {
                From = Orders.Value,
                ExchangeId = question.Message.ExchangeId,
                ResponderModel = "some-model-9",
                PayloadJson = new JsonObject
                {
                    ["outcomes"] = new JsonArray(new JsonObject
                    {
                        ["id"] = PayloadShape.WholeRequest,
                        ["outcome"] = "answered",
                        ["text"] = Paragraphs
                    })
                }.ToJsonString()
            },
            cancellationToken: Ct)).Ok);

        await ServeCommand.FacilitateOnceAsync(_runtime, Project, Registry, log, Ct);

        Assert.Equal(before, await File.ReadAllTextAsync(Registry, Ct));

        var waiting = Assert.Single(
            (await operators.FacilitationAsync(new Wire.Empty(), cancellationToken: Ct)).Questions);

        Assert.Equal(Wire.QuestionState.Waiting, waiting.State);
        Assert.Contains("Auto Accept is off", waiting.WaitingBecause, StringComparison.Ordinal);
        Assert.Equal(Paragraphs, waiting.Answer);

        // Discarded, the agent is not asked again on the next pass: a person decided.
        Assert.True((await operators.DiscardAnswerAsync(
            new Wire.AgentRequest { Agent = Orders.Value }, cancellationToken: Ct)).Done);

        await ServeCommand.FacilitateOnceAsync(_runtime, Project, Registry, log, Ct);

        Assert.Empty((await agents.DrainInboxAsync(
            new Wire.DrainInboxRequest { Agent = Orders.Value }, cancellationToken: Ct)).Messages);
    }
}
