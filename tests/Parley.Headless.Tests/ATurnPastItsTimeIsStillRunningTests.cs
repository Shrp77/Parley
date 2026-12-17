using Parley.Core;
using Xunit;

namespace Parley.Headless.Tests;

/// <summary>
/// A turn that runs past the node's patience is still the agent at work, so its end is said once the agent answers or goes,
/// never at the patience (SPEC.md §11.6).
/// </summary>
/// <remarks>
/// Said at the patience, the broker read the agent as idle while it worked, and the person's graph hid it among the agents
/// not working (exchange #104 in the project's own history).
/// </remarks>
[Integration]
public sealed class ATurnPastItsTimeIsStillRunningTests : IDisposable
{
    private static readonly TimeSpan Short = TimeSpan.FromSeconds(40);

    private const string Init = """{"type":"system","subtype":"init","session_id":"s"}""";

    private const string Started = """{"type":"result","subtype":"success","is_error":false,"result":"STARTED","num_turns":1,"total_cost_usd":1,"permission_denials":[]}""";

    private const string PeerDone = """{"type":"result","subtype":"success","is_error":false,"result":"PEER","num_turns":1,"total_cost_usd":2,"permission_denials":[],"origin":{"kind":"peer","from":"a1","name":"general-purpose"}}""";

    private readonly string _workspace =
        Path.Combine(Path.GetTempPath(), "parley-overrun-" + Guid.NewGuid().ToString("N"));

    public ATurnPastItsTimeIsStillRunningTests() => Directory.CreateDirectory(_workspace);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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

    [Fact]
    public async Task A_turn_of_the_agents_own_past_its_patience_is_said_to_end_only_when_its_result_comes()
    {
        // A sub-agent hands back and the runner begins a turn of its own, which runs for fifteen seconds against one of patience:
        // long enough that a notice delivered late on a loaded machine still lands well before the result.
        var template = StubRunner.Scripted(_workspace, [Started, StubRunner.Pause(1), Init, StubRunner.Pause(15), PeerDone]);

        var began = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource<TurnOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var agent = ResidentAgent.Start(
            AgentName.Create("billing@test"), InvocationCommand.Parse(template), _workspace, TimeProvider.System);

        agent.OwnTurnPatience = TimeSpan.FromSeconds(1);
        agent.Watch(new OwnWork(
            _ =>
            {
                began.TrySetResult();
                return Task.CompletedTask;
            },
            (_, outcome) =>
            {
                ended.TrySetResult(outcome);
                return Task.CompletedTask;
            },
            _ => Task.CompletedTask));

        Assert.Equal("STARTED", (await agent.TakeTurnAsync("1", Short, Ct)).Reply);

        await began.Task.WaitAsync(Short, Ct);

        // Well past the patience, and well before the result: still running.
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);
        Assert.False(ended.Task.IsCompleted, "the turn was said to end at the patience while the agent still worked");
        Assert.True(agent.IsAtWork, "ending the process now would cut the turn off");

        var own = await ended.Task.WaitAsync(Short, Ct);

        Assert.False(agent.IsAtWork);

        Assert.True(own.TimedOut, own.Describe());

        // What it ran, not the second it was waited for: the broker dates its end from this.
        Assert.True(own.Elapsed > TimeSpan.FromSeconds(3), $"the turn was said to have run for {own.Elapsed}");
    }

    [Fact]
    public async Task A_given_turn_past_its_time_settles_when_the_late_reply_comes()
    {
        await using var agent = ResidentAgent.Start(
            AgentName.Create("billing@test"),
            InvocationCommand.Parse(StubRunner.Answering(_workspace, delaySeconds: 4)),
            _workspace,
            TimeProvider.System);

        Assert.False(agent.IsAtWork);

        var seen = agent.ResultsGiven;
        var abandoned = await agent.TakeTurnAsync("go", TimeSpan.FromMilliseconds(300), Ct);

        Assert.True(abandoned.TimedOut, abandoned.Describe());

        var settled = agent.TurnSettledAsync(seen, Ct);

        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        Assert.False(settled.IsCompleted, "the turn settled before the agent answered");
        Assert.True(agent.IsAtWork, "ending the process now would cut the turn off");

        await settled.WaitAsync(Short, Ct);

        Assert.False(agent.IsAtWork);
    }

    [Fact]
    public async Task A_turn_queued_behind_another_does_not_take_its_result_for_its_own_end()
    {
        await using var agent = ResidentAgent.Start(
            AgentName.Create("billing@test"),
            InvocationCommand.Parse(StubRunner.Answering(_workspace, delaySeconds: 4)),
            _workspace,
            TimeProvider.System);

        var first = agent.TakeTurnAsync("1", Short, Ct);
        var queued = agent.TakeTurnAsync("2", TimeSpan.FromMilliseconds(300), Ct);

        Assert.True((await first).Succeeded);

        var abandoned = await queued;

        Assert.True(abandoned.TimedOut, abandoned.Describe());

        var settled = agent.GivenTurnSettledAsync(abandoned, Ct);

        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        Assert.False(settled.IsCompleted, "the turn settled on the result of the one before it");

        await settled.WaitAsync(Short, Ct);

        Assert.False(agent.IsAtWork);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_prompt_given_during_a_turn_past_its_time_leaves_the_agent_at_work_only_if_it_began_another(bool begins)
    {
        // A prompt folded into the agent's own turn is answered by that turn's result and never on its own: waiting for another,
        // the node took an idle agent for one at work until something else gave it a turn, and a safe stop waited for it.
        var finish = Path.Combine(_workspace, "finish");
        var template = StubRunner.Scripted(
            _workspace,
            [Started, Init, StubRunner.Until(finish), PeerDone],
            begins ? [Init, StubRunner.Pause(60)] : []);

        await using var agent = ResidentAgent.Start(
            AgentName.Create("billing@test"), InvocationCommand.Parse(template), _workspace, TimeProvider.System);

        agent.OwnTurnPatience = TimeSpan.FromSeconds(1);

        Assert.Equal("STARTED", (await agent.TakeTurnAsync("1", Short, Ct)).Reply);

        // Its own turn has run past its time and let go, so the next turn is given while it works.
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);
        Assert.Equal(1, agent.ResultsGiven);

        var given = agent.TakeTurnAsync("2", TimeSpan.FromSeconds(6), Ct);

        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        await File.WriteAllTextAsync(finish, string.Empty, Ct);

        var outcome = await given;

        Assert.True(outcome.TimedOut, outcome.Describe());
        Assert.Equal(2, agent.ResultsGiven);
        Assert.Equal(begins, agent.IsAtWork);

        // Its end is said only where the agent is in no turn: folded, it was answered by the result already given.
        var settled = agent.GivenTurnSettledAsync(outcome, Ct);

        await Task.WhenAny(settled, Task.Delay(TimeSpan.FromSeconds(8), Ct));
        Assert.Equal(!begins, settled.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task A_turn_of_its_own_begun_while_a_given_turn_waits_for_an_owed_reply_is_the_agent_at_work()
    {
        // Review, round 15 lens 1 on 8dcb7895: the second given turn holds the agent while it waits for the reply the first left
        // owed, so the init read meanwhile begins no turn here; once that wait gave up, the agent read as idle in its turn.
        var finish = Path.Combine(_workspace, "finish");
        var next = Path.Combine(_workspace, "next");
        var template = StubRunner.Scripted(
            _workspace,
            [Started, Init, StubRunner.Until(finish), PeerDone, StubRunner.Until(next), Init, StubRunner.Pause(60)]);

        await using var agent = ResidentAgent.Start(
            AgentName.Create("billing@test"), InvocationCommand.Parse(template), _workspace, TimeProvider.System);

        agent.OwnTurnPatience = TimeSpan.FromSeconds(1);

        Assert.Equal("STARTED", (await agent.TakeTurnAsync("1", Short, Ct)).Reply);
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);

        var folded = agent.TakeTurnAsync("2", TimeSpan.FromSeconds(6), Ct);

        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        await File.WriteAllTextAsync(finish, string.Empty, Ct);

        Assert.True((await folded).TimedOut);
        Assert.False(agent.IsAtWork);

        var waiting = agent.TakeTurnAsync("3", TimeSpan.FromSeconds(6), Ct);

        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        await File.WriteAllTextAsync(next, string.Empty, Ct);

        Assert.True((await waiting).TimedOut);
        Assert.True(agent.IsAtWork, "ending the process now would cut the turn off");
    }
}
