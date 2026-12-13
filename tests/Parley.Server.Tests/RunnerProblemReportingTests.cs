using System.Globalization;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Server.Tests;

/// <summary>A node's word on why an agent's runner cannot take turns (SPEC.md §11.6), as the registry carries it.</summary>
/// <remarks>
/// Held in memory with the node that said it, like a running turn. Only a clean turn clears it, the latest turn's word wins
/// whichever lands last, and the node leaving takes it along.
/// </remarks>
[Integration]
public sealed class RunnerProblemReportingTests
{
    private const string Here = "m1";
    private const string Agent = "billing@m1";

    // Today, to the second: the broker believes a node's time only within a day of its own clock.
    private static readonly DateTimeOffset T0 = new(
        DateTimeOffset.UtcNow.Ticks - (DateTimeOffset.UtcNow.Ticks % TimeSpan.TicksPerSecond), TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Stamp(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static Wire.RunnerProblem SignedOut(string message = "Please run /login") =>
        new() { Kind = Wire.RunnerProblemKind.SignedOut, Message = message };

    private static async Task EndAsync(
        JoinedNodeClient node, int minute, Wire.RunnerProblem? problem, bool clean = false, string machine = Here) =>
        _ = await node.Nodes.ReportTurnAsync(
            new Wire.TurnReport
            {
                Machine = machine,
                Agent = Agent,
                Ended = new Wire.TurnEnded
                {
                    StartedUtc = Stamp(T0.AddMinutes(minute)),
                    ElapsedMs = 50,
                    Clean = clean,
                    RunnerProblem = problem,
                },
            },
            cancellationToken: Ct);

    private static async Task<Wire.RunnerProblem?> ProblemAsync(LoopbackBroker broker) =>
        (await broker.ConnectAsOperator().DescribeRegistryAsync(new Wire.Empty(), cancellationToken: Ct)).Rows
        .Single(row => row.Name == Agent).RunnerProblem;

    private static async Task<AttachedClient> LaunchedAsync(LoopbackBroker broker, JoinedNodeClient node)
    {
        _ = await node.Nodes.ReportLaunchAsync(
            new Wire.LaunchReport { Machine = Here, Agent = Agent, Token = "t-1" }, cancellationToken: Ct);

        return await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct, launchToken: "t-1");
    }

    [Fact]
    public async Task It_stands_from_the_turn_that_said_it_until_a_turn_works()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        await using var agent = await LaunchedAsync(broker, node);

        Assert.Null(await ProblemAsync(broker));

        await EndAsync(node, 1, SignedOut("Please\nrun /login"));
        var said = await ProblemAsync(broker);

        Assert.Equal(Wire.RunnerProblemKind.SignedOut, said?.Kind);
        Assert.Equal("Please run /login", said?.Message);
        Assert.NotEmpty(said!.SinceUtc);

        // A turn that failed some other way says nothing about the cause.
        await EndAsync(node, 2, problem: null);
        Assert.Equal(said, await ProblemAsync(broker));

        // The same again keeps when it was first heard.
        await EndAsync(node, 3, SignedOut("Please run /login"));
        Assert.Equal(said.SinceUtc, (await ProblemAsync(broker))?.SinceUtc);

        await EndAsync(node, 4, problem: null, clean: true);
        Assert.Null(await ProblemAsync(broker));

        // An earlier turn's report, landing late.
        await EndAsync(node, 3, SignedOut());
        Assert.Null(await ProblemAsync(broker));
    }

    [Fact]
    public async Task A_limits_reset_travels_and_a_reason_the_broker_does_not_know_is_none()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        await using var agent = await LaunchedAsync(broker, node);

        await EndAsync(node, 1, new Wire.RunnerProblem { Kind = (Wire.RunnerProblemKind)99, Message = "new" });
        Assert.Null(await ProblemAsync(broker));

        var resets = Stamp(T0.AddHours(2));
        await EndAsync(node, 2, new Wire.RunnerProblem { Kind = Wire.RunnerProblemKind.UsageLimit, ResetsUtc = resets });
        Assert.Equal(resets, (await ProblemAsync(broker))?.ResetsUtc);

        // A clean turn has no problem, whatever else its report says.
        await EndAsync(node, 3, SignedOut(), clean: true);
        Assert.Null(await ProblemAsync(broker));
    }

    [Fact]
    public async Task Only_the_agents_own_node_is_heard_and_one_open_outside_Parley_shows_none()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        await using var other = await JoinedNodeClient.JoinAsync(broker, "m2", ["billing"], Ct, reportsTurns: true);

        await using (await AttachedClient.AttachAsync(broker, Agent, cancellationToken: Ct))
        {
            await EndAsync(node, 1, SignedOut());
            Assert.Null(await ProblemAsync(broker));
        }

        await using var agent = await LaunchedAsync(broker, node);

        await EndAsync(node, 2, problem: null, clean: true);
        await EndAsync(other, 3, SignedOut(), machine: "m2");
        Assert.Null(await ProblemAsync(broker));
    }

    [Fact]
    public async Task A_node_that_leaves_takes_it_along()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        var node = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
        await using var agent = await LaunchedAsync(broker, node);

        await EndAsync(node, 1, SignedOut());
        Assert.NotNull(await ProblemAsync(broker));

        await node.DisposeAsync();

        // With no node joined nothing is reported whatever is held, so it is read once one is joined again and has said it
        // still runs the process.
        JoinedNodeClient? back = null;

        for (var tries = 0; tries < 50 && back is null; tries++)
        {
            try
            {
                back = await JoinedNodeClient.JoinAsync(broker, Here, ["billing"], Ct, reportsTurns: true);
            }
            catch (Grpc.Core.RpcException refused) when (refused.StatusCode == Grpc.Core.StatusCode.AlreadyExists)
            {
                await Task.Delay(100, Ct);
            }
        }

        Assert.NotNull(back);
        await using var rejoined = back;
        _ = await rejoined.Nodes.ReportLaunchAsync(
            new Wire.LaunchReport { Machine = Here, Agent = Agent, Token = "t-1" }, cancellationToken: Ct);

        Assert.Null(await ProblemAsync(broker));

        await EndAsync(rejoined, 2, SignedOut());
        Assert.NotNull(await ProblemAsync(broker));
    }
}
