using Xunit;
using Wire = Parley.Transport;

namespace Parley.Server.Tests;

/// <summary>A node's word that an agent's checkout is not set up (feature 065, SPEC.md §11.6): what the registry says, what a
/// person's start is answered, and that it starts again once that is put right.</summary>
[Integration]
public sealed class SetupProblemReportingTests
{
    private const string Here = "m1";
    private const string Agent = "billing@m1";
    private const string Path = "C:/src/billing/.mcp.json";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Wire.SetupProblem Old(string path = Path) => new() { Kind = Wire.SetupProblemKind.OldFormat, Path = path };

    private static async Task SayAsync(
        JoinedNodeClient node, long sequence, Wire.SetupProblem? problem, bool starting = false, string machine = Here) =>
        _ = await node.Nodes.ReportTurnAsync(
            new Wire.TurnReport
            {
                Machine = machine,
                Agent = Agent,
                Setup = new Wire.SetupStanding { SetupProblem = problem, Sequence = sequence, Starting = starting },
            },
            cancellationToken: Ct);

    private static async Task<Wire.RegistryRow> RowAsync(LoopbackBroker broker) =>
        (await broker.ConnectAsOperator().DescribeRegistryAsync(new Wire.Empty(), cancellationToken: Ct)).Rows.Single(row => row.Name == Agent);

    /// <summary>Registers the agent, as its first session would have, and leaves it not running.</summary>
    private static async Task RegisteredAsync(LoopbackBroker broker)
    {
        await using (await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct))
        {
        }

        for (var tries = 0; tries < 100 && (await RowAsync(broker)).Connected; tries++)
        {
            await Task.Delay(50, Ct);
        }
    }

    [Fact]
    public async Task It_stands_on_the_row_until_the_node_says_it_is_right_and_a_late_report_changes_nothing()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisteredAsync(broker);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);

        // Nothing read yet, so nothing is said to be right either.
        Assert.False((await RowAsync(broker)).SetupRight);

        await SayAsync(node, 2, Old("C:/src/\u202Ebilling\n/.mcp.json"));
        Assert.False((await RowAsync(broker)).SetupRight);
        var said = (await RowAsync(broker)).SetupProblem;

        Assert.Equal(Wire.SetupProblemKind.OldFormat, said?.Kind);
        Assert.NotEmpty(said!.SinceUtc);
        Assert.DoesNotContain(said.Path, c => char.IsControl(c) || c == '\u202E');

        // The same again keeps when it was first heard, and a kind this broker does not know is ignored whole.
        await SayAsync(node, 3, Old());
        Assert.Equal(said.SinceUtc, (await RowAsync(broker)).SetupProblem.SinceUtc);
        await SayAsync(node, 4, new Wire.SetupProblem { Kind = (Wire.SetupProblemKind)99, Path = Path });
        Assert.Equal(Wire.SetupProblemKind.OldFormat, (await RowAsync(broker)).SetupProblem?.Kind);

        await SayAsync(node, 5, problem: null);
        var right = await RowAsync(broker);
        Assert.Null(right.SetupProblem);
        Assert.True(right.SetupRight);

        await SayAsync(node, 3, Old());
        Assert.Null((await RowAsync(broker)).SetupProblem);
    }

    [Fact]
    public async Task Only_its_own_machines_node_is_heard_and_an_attached_agent_shows_none()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisteredAsync(broker);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        await using var other = await JoinedNodeClient.JoinAsync(broker, "m2", ["billing"], Ct, reportsTurns: true);

        await SayAsync(other, 1, Old(), machine: "m2");
        Assert.Null((await RowAsync(broker)).SetupProblem);

        await SayAsync(node, 1, Old());
        Assert.NotNull((await RowAsync(broker)).SetupProblem);

        await using var agent = await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct);
        Assert.Null((await RowAsync(broker)).SetupProblem);
    }

    [Fact]
    public async Task A_persons_start_is_answered_with_the_reason()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisteredAsync(broker);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);

        var asking = broker.ConnectAsOperator()
            .StartAsync(new Wire.StartRequest { Agent = Agent, Because = "a person asked" }, cancellationToken: Ct).ResponseAsync;

        Assert.Equal(1, await node.CountCommandsAsync(1, TimeSpan.Zero, TimeSpan.FromSeconds(10)));
        Assert.Equal(Agent, node.Commands[0].Start?.Agent);
        await SayAsync(node, 1, Old());

        var answer = await asking;
        Assert.False(answer.Changed);
        Assert.Equal(Path, answer.SetupProblem?.Path);
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    public async Task Work_that_crosses_a_stop_asked_through_another_project_is_asked_for_when_its_start_is_undone(bool crosses, int asked)
    {
        var clock = new StubClock(DateTimeOffset.UtcNow);
        await using var broker = await LoopbackBroker.StartAsync(Ct, clock: clock);
        await RegisteredAsync(broker);
        await using var orders = await AttachedClient.AttachAsync(broker, "orders@m1", cancellationToken: Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);

        _ = await orders.Client.RequestAsync(Requests.Open("orders@m1", Agent, "net or gross?"), cancellationToken: Ct);
        Assert.Equal(1, await node.CountCommandsAsync(1, TimeSpan.Zero, TimeSpan.FromSeconds(10)));
        clock.Advance(BrokerRuntime.StopCrossing * 2);

        // Told that a turn is coming: the node's word that it is not arrives after this.
        if (crosses)
        {
            _ = await orders.Client.RequestAsync(Requests.Open("orders@m1", Agent, "and the fee?"), cancellationToken: Ct);
        }

        await SayAsync(node, 1, problem: null, starting: false);
        Assert.Equal(asked, await node.CountCommandsAsync(asked, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(10)));

        // A second stop, with nothing new, leaves it stopped.
        await SayAsync(node, 2, problem: null, starting: false);
        Assert.Equal(asked, await node.CountCommandsAsync(asked, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(10)));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task Work_asks_for_a_start_again_once_the_node_says_it_is_making_none(bool starting, int asked)
    {
        // A stop asked through another project undid the start this one had asked for.
        var clock = new StubClock(DateTimeOffset.UtcNow);
        await using var broker = await LoopbackBroker.StartAsync(Ct, clock: clock);
        await RegisteredAsync(broker);
        await using var orders = await AttachedClient.AttachAsync(broker, "orders@m1", cancellationToken: Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);

        _ = await orders.Client.RequestAsync(Requests.Open("orders@m1", Agent, "net or gross?"), cancellationToken: Ct);
        Assert.Equal(1, await node.CountCommandsAsync(1, TimeSpan.Zero, TimeSpan.FromSeconds(10)));

        clock.Advance(BrokerRuntime.StopCrossing * 2);
        await SayAsync(node, 1, problem: null, starting: true);
        await SayAsync(node, 2, problem: null, starting);

        _ = await orders.Client.RequestAsync(Requests.Open("orders@m1", Agent, "and the fee?"), cancellationToken: Ct);
        Assert.Equal(asked, await node.CountCommandsAsync(asked, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task A_restart_the_node_will_not_make_is_answered_with_why()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        _ = await node.Nodes.ReportLaunchAsync(new Wire.LaunchReport { Machine = Here, Agent = Agent, Token = "t-1" }, cancellationToken: Ct);
        await using var agent = await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct, launchToken: "t-1");

        var asking = broker.ConnectAsOperator()
            .RestartAsync(new Wire.StopRequest { Agent = Agent, Because = "a person asked" }, cancellationToken: Ct).ResponseAsync;
        Assert.Equal(1, await node.CountCommandsAsync(1, TimeSpan.Zero, TimeSpan.FromSeconds(10)));
        await SayAsync(node, 1, Old());

        var answer = await asking;
        Assert.False(answer.Changed);
        Assert.Equal(Path, answer.SetupProblem?.Path);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task Work_for_an_agent_its_node_has_running_costs_one_turn_however_its_setup_reads(bool running, int asked)
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisteredAsync(broker);
        await using var orders = await AttachedClient.AttachAsync(broker, "orders@m1", cancellationToken: Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        _ = await node.Nodes.ReportLaunchAsync(new Wire.LaunchReport { Machine = Here, Agent = Agent, Token = "t-1" }, cancellationToken: Ct);
        await using var agent = running ? await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct, launchToken: "t-1") : null;

        // The repository was moved, and its new folder is not set up: the node says so at each turn asked of it, and gives it.
        _ = await orders.Client.RequestAsync(Requests.Open("orders@m1", Agent, "net or gross?"), cancellationToken: Ct);
        Assert.Equal(1, await node.CountCommandsAsync(1, TimeSpan.Zero, TimeSpan.FromSeconds(10)));
        await SayAsync(node, 1, Old());

        _ = await orders.Client.RequestAsync(Requests.Open("orders@m1", Agent, "and the fee?"), cancellationToken: Ct);
        Assert.Equal(asked, await node.CountCommandsAsync(asked, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task One_held_when_its_node_left_is_asked_to_start_when_the_node_is_back()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        broker.Runtime.RestartWakeDelay = TimeSpan.Zero;
        await RegisteredAsync(broker);
        await using var orders = await AttachedClient.AttachAsync(broker, "orders@m1", cancellationToken: Ct);

        await using (var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true))
        {
            _ = await orders.Client.RequestAsync(
                Requests.Open("orders@m1", Agent, "Which refunds put the item back in stock?"), cancellationToken: Ct);
            Assert.Equal(1, await node.CountCommandsAsync(1, TimeSpan.Zero, TimeSpan.FromSeconds(10)));
            await SayAsync(node, 1, Old());
        }

        for (var tries = 0; tries < 100 && broker.Runtime.Nodes.Contains(Here); tries++)
        {
            await Task.Delay(50, Ct);
        }

        // Put right meanwhile, with no broker to hear it.
        await using var back = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);

        Assert.Equal(1, await back.CountCommandsAsync(1, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(10)));
        Assert.Equal(Agent, back.Commands[0].Start?.Agent);
    }

    [Fact]
    public async Task One_renamed_on_its_machine_and_not_attached_since_is_said_and_started_under_the_name_held_here()
    {
        var identity = Parley.Core.AgentIdentity.Mint().ToString();
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using (await AttachedClient.AttachAsync(broker, Agent, "C:/src/billing", Ct, identity: identity))
        {
        }

        for (var tries = 0; tries < 100 && (await RowAsync(broker)).Connected; tries++)
        {
            await Task.Delay(50, Ct);
        }

        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["invoicing"], Ct, reportsTurns: true, identities: [identity]);
        await using var orders = await AttachedClient.AttachAsync(broker, "orders@m1", cancellationToken: Ct);
        _ = await orders.Client.RequestAsync(
            Requests.Open("orders@m1", Agent, "Which refunds put the item back in stock?"), cancellationToken: Ct);
        Assert.Equal(1, await node.CountCommandsAsync(1, TimeSpan.Zero, TimeSpan.FromSeconds(10)));

        Task NewNameAsync(long sequence, Wire.SetupProblem? problem) => node.Nodes.ReportTurnAsync(
            new Wire.TurnReport
            {
                Machine = Here, Agent = "invoicing@m1",
                Setup = new Wire.SetupStanding { SetupProblem = problem, Sequence = sequence, Identity = identity },
            },
            cancellationToken: Ct).ResponseAsync;

        await NewNameAsync(1, Old());
        Assert.Equal(Wire.SetupProblemKind.OldFormat, (await RowAsync(broker)).SetupProblem?.Kind);

        await NewNameAsync(2, problem: null);
        Assert.Null((await RowAsync(broker)).SetupProblem);
        Assert.Equal(2, await node.CountCommandsAsync(2, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(10)));
        Assert.Equal(identity, node.Commands[1].Start?.Identity);
    }

    [Fact]
    public async Task Once_it_is_right_the_agent_is_started_for_what_waits_and_not_when_the_node_starts_it_already()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await RegisteredAsync(broker);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        await using var orders = await AttachedClient.AttachAsync(broker, "orders@m1", cancellationToken: Ct);

        _ = await orders.Client.RequestAsync(
            Requests.Open("orders@m1", Agent, "Which refunds put the item back in stock?"), cancellationToken: Ct);
        Assert.Equal(1, await node.CountCommandsAsync(1, TimeSpan.Zero, TimeSpan.FromSeconds(10)));
        await SayAsync(node, 1, Old());

        // The node is starting it now, so nothing more is asked.
        await SayAsync(node, 2, problem: null, starting: true);
        Assert.Equal(1, await node.CountCommandsAsync(TimeSpan.FromMilliseconds(300)));

        await SayAsync(node, 3, Old());
        await SayAsync(node, 4, problem: null);
        Assert.Equal(2, await node.CountCommandsAsync(2, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(10)));
        Assert.Equal(Agent, node.Commands[1].Start?.Agent);
    }
}
