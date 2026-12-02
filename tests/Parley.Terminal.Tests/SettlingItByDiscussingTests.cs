using System.Text;
using Grpc.Net.Client;
using Parley.Cli.Tests;
using Parley.Client;
using Parley.Core;
using Parley.Store;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Terminal.Tests;

/// <summary>
/// Asking, disagreeing, and writing what was agreed rather than what was first said.
/// </summary>
/// <remarks>
/// <para>
/// <b>The whole act, over a socket and onto a real file.</b> Everything else about this feature is
/// tested a piece at a time; this is the one that would notice the pieces being wired together wrongly.
/// Parley asks, the agent proposes too much, the person disagrees through Parley, the agent revises, and what
/// reaches the repository's launch configuration is the revision. No seat anywhere: since 022 Parley asks, and
/// a person's reply goes through Parley recorded as theirs.
/// </para>
/// <para>
/// <b>Must fail against taking the first proposal</b>, which is the tempting implementation and the one
/// that puts in front of somebody the sentence they had just talked the agent out of — and then writes
/// it where every peer reads it. 0.30.1 records the same rule being needed for the room's own column.
/// </para>
/// <para>
/// <b>It asserts the file's bytes and the broker's record, never the screen.</b> A dialog can show the
/// right words and write the wrong ones; 0.30.3 records a message going out as
/// <c>@ordthe build is greeners@test</c> under a test that stopped at the screen and passed.
/// </para>
/// </remarks>
[Integration]
[Slow]
public sealed class SettlingItByDiscussingTests : IDisposable
{
    private static readonly AgentName Orders = AgentName.Create("orders@test");

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "parley-settle-" + Path.GetRandomFileName());

    private readonly AgentIdentity _identity = AgentIdentity.Mint();

    public SettlingItByDiscussingTests()
    {
        Directory.CreateDirectory(Workspace);

        File.WriteAllText(
            LaunchFile,
            $$"""{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "parleyAgentId": "{{_identity}}" }""",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        // This machine's Agents registry includes orders in alpha, which is where an accepted line is written.
        MachineRegistry.Enrol(Registry, _identity, "orders", Workspace, ("alpha", null));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover temp directory is not worth failing a green run over.
        }
    }

    private string Workspace => Path.Combine(_root, "orders");

    private string LaunchFile => Path.Combine(Workspace, ".mcp.json");

    private string Registry => Path.Combine(_root, "node.json");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The project's registry row for orders, as its attach would have left it.</summary>
    private AgentRecord Registered() =>
        new(Orders, "mcp", AgentTier.Pull, Workspace, null, null, false, AgentStatus.Active);

    /// <summary>The line this machine's Agents registry holds for orders in alpha, where the write lands.</summary>
    private string? Written()
    {
        // The repository's file is never where a line goes (feature 034).
        Assert.DoesNotContain("PARLEY_OWNS", File.ReadAllText(LaunchFile), StringComparison.Ordinal);

        return MachineRegistry.OwnsIn(Registry, _identity, "alpha");
    }

    [Fact]
    public async Task What_is_written_is_the_revision_and_not_the_first_proposal()
    {
        // The agent is registered with the workspace the write lands in, because the workspace comes
        // from the registry -- which is what 005's gate found being trusted too far, and why the write
        // reads the role back out of the file before touching it.
        using var connection = ParleyDatabase.OpenInMemory();

        await new AgentRepository(connection).UpsertAsync(
            new AgentRecord(
                Orders, "mcp", AgentTier.Pull, Workspace, null, null, false, AgentStatus.Active),
            Ct);

        await using var broker = LoopbackOperator.Start(connection);
        using var driving = Driving.Open();
        using var directory = Wired(broker);

        var project = directory.Projects[0];

        // The agent has to be attached to answer, which is also true of the deployment: §4.0 makes an
        // open connection the evidence it is reachable.
        using var attached = broker.Agents.Attach(
            new Wire.AttachRequest
            {
                Agent = Orders.Value,
                Adapter = "test",
                Tier = Wire.AgentTier.Pull,
                Workspace = Workspace,
                ProtocolVersion = ProtocolVersion.Current,
            },
            cancellationToken: Ct);

        Assert.True(await attached.ResponseStream.MoveNext(Ct), "the attach stream said nothing");

        // 1. Parley asks.
        var discussion = await ParleyAsksAsync(broker);

        var asked = Assert.Single((await broker.Operators.DescribeWaitingAsync(
            new Wire.Empty(), cancellationToken: Ct)).Edges, e => e.WaitedOn == Orders.Value);

        // 2. The agent proposes something too broad, as a Clarify so the exchange stays open -- which is
        //    what lets the argument happen at all (§5.2, FR-009).
        await broker.Agents.ClarifyAsync(
            new Wire.ClarifyRequest
            {
                From = Orders.Value,
                ExchangeId = asked.ExchangeId,
                PayloadJson = """{"ask":"Orders, invoicing, stock and shipping."}""",
                ResponderModel = "claude-opus-5",
            },
            cancellationToken: Ct);

        // 3. The person disagrees, through Parley and recorded as the person's words.
        Assert.True((await broker.Operators.ReplyToAskedBackAsync(
            new Wire.ReplyToAskedBackRequest { Agent = Orders.Value, Text = "You do not own stock. Inventory does." },
            cancellationToken: Ct)).Done);

        // 4. The agent revises. This is what must be written.
        await broker.Agents.ResultAsync(
            new Wire.ResultRequest
            {
                From = Orders.Value,
                ExchangeId = asked.ExchangeId,
                PayloadJson =
                    """{"outcomes":[{"id":"request","outcome":"answered","text":"Orders and invoicing. Not stock."}]}""",
                ResponderModel = "claude-opus-5",
            },
            cancellationToken: Ct);

        // 5. The person accepts what is in front of them, unedited.
        //
        // **The queue is run rather than swallowed.** A first draft passed `_ => { }` here, so the
        // acceptance was handed to nothing and the test asserted against a file the surface had never
        // been asked to write -- it would have passed just as well with the write deleted.
        var work = new List<Task>();
        var said = string.Empty;

        await Ownership.ReviewAsync(
            driving.App,
            new BrokerClient(directory.ClientFor(project)),
            discussion,
            [Registered()],
            Registry,
            project.Name.Value,
            run => work.Add(run(Ct)),
            reported =>
            {
                said = reported;

                return Task.CompletedTask;
            },
            Ct);

        var dialog = (TextDialog)driving.Find(Ownership.AcceptTitle);

        // **The field opens holding the agent's own sentence**, which is what makes accepting one
        // keystroke -- and asserting it here is how "the latest thing it said" is checked at the place a
        // person actually reads it.
        Assert.Equal("Orders and invoicing. Not stock.", dialog.Typed);

        dialog.Finish(taken: true);

        await Task.WhenAll(work);

        // The file, not the screen.
        Assert.Equal("Orders and invoicing. Not stock.", Written());
        Assert.DoesNotContain("stock and shipping", Written() ?? string.Empty, StringComparison.Ordinal);

        // And it says peers have not read it yet, which is the half a person would otherwise assume.
        Assert.Contains("Recorded", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Leaving_the_discussion_without_accepting_writes_nothing()
    {
        // AC US2.4. **Must fail against a surface that writes on the way out**, and against one that
        // treats an empty field as "remove the line": abandoning an argument is not a decision that the
        // agent owns nothing, and the conversation stays readable either way.
        using var connection = ParleyDatabase.OpenInMemory();

        await new AgentRepository(connection).UpsertAsync(
            new AgentRecord(
                Orders, "mcp", AgentTier.Pull, Workspace, null, null, false, AgentStatus.Active),
            Ct);

        await using var broker = LoopbackOperator.Start(connection);
        using var driving = Driving.Open();
        using var directory = Wired(broker);

        var project = directory.Projects[0];
        var abandoned = new List<Task>();

        using var attached = broker.Agents.Attach(
            new Wire.AttachRequest
            {
                Agent = Orders.Value,
                Adapter = "test",
                Tier = Wire.AgentTier.Pull,
                Workspace = Workspace,
                ProtocolVersion = ProtocolVersion.Current,
            },
            cancellationToken: Ct);

        Assert.True(await attached.ResponseStream.MoveNext(Ct), "the attach stream said nothing");

        var discussion = await ParleyAsksAsync(broker);

        var asked = Assert.Single((await broker.Operators.DescribeWaitingAsync(
            new Wire.Empty(), cancellationToken: Ct)).Edges, e => e.WaitedOn == Orders.Value);

        await broker.Agents.ResultAsync(
            new Wire.ResultRequest
            {
                From = Orders.Value,
                ExchangeId = asked.ExchangeId,
                PayloadJson =
                    """{"outcomes":[{"id":"request","outcome":"answered","text":"Orders and invoicing."}]}""",
                ResponderModel = "claude-opus-5",
            },
            cancellationToken: Ct);

        await Ownership.ReviewAsync(
            driving.App,
            new BrokerClient(directory.ClientFor(project)),
            discussion,
            [Registered()],
            Registry,
            project.Name.Value,
            run => abandoned.Add(run(Ct)),
            _ => Task.CompletedTask,
            Ct);

        var dialog = (TextDialog)driving.Find(Ownership.AcceptTitle);

        dialog.Finish(taken: false);

        await Task.WhenAll(abandoned);

        // Nothing was queued at all, which is the stronger statement: leaving does not ask for work and
        // then have it do nothing.
        Assert.Empty(abandoned);
        Assert.Null(Written());

        // And the discussion is still there to come back to, which is what FR-011 needs of it.
        var export = await broker.Operators.ExportAsync(
            new Wire.ExportRequest { ConversationId = discussion }, cancellationToken: Ct);

        Assert.NotEmpty(export.Messages);
    }

    [Fact]
    public async Task A_line_overwritten_while_it_is_recorded_is_written_again_once_recorded()
    {
        // The serve pass can write the agent's own words over the registry between the terminal's write and its record
        // and accept them; the person's record then wins in the store, so the registry must be put right too, or the
        // agent's next attach carries the words the person overruled (review, lens 1 run 79). The overwrite is made by
        // the call itself, just before the record leaves.
        using var connection = ParleyDatabase.OpenInMemory();
        await new AgentRepository(connection).UpsertAsync(Registered(), Ct);
        await using var broker = LoopbackOperator.Start(connection);
        using var driving = Driving.Open();
        using var channel = GrpcChannel.ForAddress(broker.Address);
        var overwriting = new BeforeRecording(() => Assert.Null(Parley.Setup.OwnershipLine.WriteAsync(
            Registry, "alpha", Orders, default, null, "Orders, and tax.").GetAwaiter().GetResult()));
        var client = new BrokerClient(new Wire.Operators.OperatorsClient(
            Grpc.Core.Interceptors.CallInvokerExtensions.Intercept(channel.CreateCallInvoker(), overwriting)));

        await Ownership.AcceptAsync(
            client,
            Orders,
            Registry,
            "alpha",
            new OwnershipAcceptance("Orders only.", OwnershipSource.Composed, null, null),
            Ct,
            _ => Task.CompletedTask);

        Assert.True(overwriting.Ran);
        Assert.Equal("Orders only.", Written());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_window_onto_a_broker_writes_under_the_projects_real_name_or_not_at_all(bool seated)
    {
        // T038, carried from PR #103: a machine with no project of its own shows a broker reached by address as a
        // window, and the agent's inclusion is under the project's real name, which the broker's own seat says. Without
        // a seat nothing says which project it is, so nothing is written.
        using var connection = ParleyDatabase.OpenInMemory();
        await new AgentRepository(connection).UpsertAsync(Registered(), Ct);

        if (seated)
        {
            await new AgentRepository(connection).EnsurePersonAsync(ProjectName.Create("alpha"), cancellationToken: Ct);
        }

        await using var broker = LoopbackOperator.Start(connection);
        using var channel = GrpcChannel.ForAddress(broker.Address);
        var said = string.Empty;

        await Ownership.AcceptAsync(
            new BrokerClient(new Wire.Operators.OperatorsClient(channel)),
            Orders,
            Registry,
            Parley.Configuration.ProjectManifest.WindowName,
            new OwnershipAcceptance("Orders only.", OwnershipSource.Composed, null, null),
            Ct,
            reported =>
            {
                said = reported;

                return Task.CompletedTask;
            });

        if (seated)
        {
            Assert.Equal("Orders only.", Written());
        }
        else
        {
            Assert.StartsWith("Not recorded", said, StringComparison.Ordinal);
            Assert.Null(Written());
        }

        Assert.False(MachineRegistry.Includes(Registry, _identity, Parley.Configuration.ProjectManifest.WindowName));
    }

    [Fact]
    public async Task A_line_for_an_agent_whose_name_was_swapped_here_lands_on_its_own_checkout()
    {
        // Review, round 20: orders and billing swap names here before either attaches again, so the broker's row for
        // orders is still this checkout. Found by name, the person's line went into the other checkout's inclusion.
        var other = AgentIdentity.Mint();
        var otherFolder = Path.Combine(_root, "billing");
        Directory.CreateDirectory(otherFolder);
        MachineRegistry.Enrol(Registry, _identity, "billing", Workspace, ("alpha", null));
        MachineRegistry.Enrol(Registry, other, "orders", otherFolder, ("alpha", null));

        using var connection = ParleyDatabase.OpenInMemory();
        await new AgentRepository(connection).UpsertAsync(Registered() with { Identity = _identity }, Ct);
        await using var broker = LoopbackOperator.Start(connection);
        using var channel = GrpcChannel.ForAddress(broker.Address);
        var said = string.Empty;

        await Ownership.AcceptAsync(
            new BrokerClient(new Wire.Operators.OperatorsClient(channel)),
            Orders,
            Registry,
            "alpha",
            new OwnershipAcceptance("Orders only.", OwnershipSource.Composed, null, null),
            Ct,
            reported =>
            {
                said = reported;

                return Task.CompletedTask;
            });

        Assert.DoesNotContain("Not recorded", said, StringComparison.Ordinal);
        Assert.Equal("Orders only.", Written());
        Assert.Null(MachineRegistry.OwnsIn(Registry, other, "alpha"));
    }

    /// <summary>Runs something just before a RecordOwnership call leaves, as the serve pass could.</summary>
    private sealed class BeforeRecording(Action before) : Grpc.Core.Interceptors.Interceptor
    {
        public bool Ran { get; private set; }

        public override Grpc.Core.AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
            TRequest request,
            Grpc.Core.Interceptors.ClientInterceptorContext<TRequest, TResponse> context,
            AsyncUnaryCallContinuation<TRequest, TResponse> continuation)
        {
            if (context.Method.Name == "RecordOwnership")
            {
                before();
                Ran = true;
            }

            return continuation(request, context);
        }
    }

    private static BrokerDirectory Wired(LoopbackOperator broker) =>
        new(
            [new ProjectSettings(ProjectName.Create("alpha"), "unused.db", broker.Address, null)],
            _ => GrpcChannel.ForAddress(broker.Address));

    /// <summary>Has Parley ask orders what it owns, and returns the conversation it asked in.</summary>
    private static async Task<string> ParleyAsksAsync(LoopbackOperator broker)
    {
        Assert.True((await broker.Operators.AskAgainAsync(
            new Wire.AgentRequest { Agent = Orders.Value }, cancellationToken: Ct)).Done);

        return Assert.Single(
            (await broker.Operators.FacilitationAsync(new Wire.Empty(), cancellationToken: Ct)).Questions)
            .ConversationId;
    }
}
