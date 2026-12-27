using Parley.Core;
using Xunit;

namespace Parley.Headless.Tests;

/// <summary>
/// That a person's stop or restart of an agent waits for its turn to end and never stops it mid-work (SPEC.md §11.1).
/// </summary>
/// <remarks>
/// <para>
/// <b>The one promise a stop rests on.</b> The broker cannot see a turn in progress and must not learn to, so the node
/// keeps the promise by waiting on the turn lock. A stop that did not wait would discard whatever the agent was halfway
/// through.
/// </para>
/// <para>
/// Driven with a real stand-in process that takes three seconds over its turn, and watched to fail against a
/// <see cref="ResidentAgent.ShutdownWhenIdleAsync(TimeSpan, CancellationToken, Func{bool})"/> that did not take the lock: the turn then comes back died.
/// </para>
/// </remarks>
[Integration]
public sealed class AStopWaitsForTheTurnTests : IDisposable
{
    private readonly string _workspace =
        Path.Combine(Path.GetTempPath(), "parley-stop-" + Guid.NewGuid().ToString("N"));

    public AStopWaitsForTheTurnTests() => Directory.CreateDirectory(_workspace);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_workspace, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_stop_asked_during_a_turn_stops_the_agent_only_after_the_turn_ends()
    {
        await using var agent = ResidentAgent.Start(
            AgentName.Create("billing@test"),
            InvocationCommand.Parse(StubRunner.Answering(_workspace, delaySeconds: 3)),
            _workspace,
            TimeProvider.System);

        var turn = agent.TakeTurnAsync("do the work", TimeSpan.FromSeconds(30), Ct);

        // Long enough for the turn to hold the lock; well short of the stub's three seconds.
        await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);

        // **A grace far shorter than the turn, and that is what makes this a test.** Closing a runner's input does not end
        // its turn -- the stand-in finishes the line it is on -- so with a generous grace a stop that ignored the turn
        // would still pass here. With 200 ms, one that did not wait kills the agent halfway through its work.
        var stopped = agent.ShutdownWhenIdleAsync(TimeSpan.FromMilliseconds(200), Ct);

        var finished = await turn;

        Assert.True(finished.Succeeded, finished.Describe());
        Assert.False(finished.ProcessDied);

        Assert.True(await stopped, "the agent did not exit on its own once told");
        Assert.False(agent.IsAlive);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_turn_past_its_time_is_waited_for_only_for_as_long_as_the_one_who_asked_lets_it(bool finishes)
    {
        // A person's stop lets it finish. Asked with now, or by the node for a reason of its own, it does not wait.
        await using var agent = ResidentAgent.Start(
            AgentName.Create("billing@test"),
            InvocationCommand.Parse(StubRunner.Answering(_workspace, delaySeconds: 6)),
            _workspace,
            TimeProvider.System);

        var turn = await agent.TakeTurnAsync("do the work", TimeSpan.FromMilliseconds(500), Ct);

        Assert.True(turn.TimedOut, turn.Describe());
        Assert.Equal(0, agent.ResultsGiven);

        _ = await agent.ShutdownWhenIdleAsync(TimeSpan.FromMilliseconds(200), Ct, () => finishes);

        Assert.Equal(finishes ? 1 : 0, agent.ResultsGiven);
        Assert.False(agent.IsAlive);
    }

    [Fact]
    public async Task No_turn_begins_between_the_wait_and_the_stop()
    {
        // A turn asked for after the stop took the lock finds the process gone rather than being started and then
        // killed halfway through.
        await using var agent = ResidentAgent.Start(
            AgentName.Create("billing@test"),
            InvocationCommand.Parse(StubRunner.Answering(_workspace)),
            _workspace,
            TimeProvider.System);

        var stopped = agent.ShutdownWhenIdleAsync(TimeSpan.FromSeconds(10), Ct);
        var after = await agent.TakeTurnAsync("too late", TimeSpan.FromSeconds(30), Ct);

        Assert.True(await stopped);
        Assert.True(after.ProcessDied, after.Describe());
    }
}
