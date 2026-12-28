using System.Collections.Concurrent;
using Parley.Core;
using Xunit;

namespace Parley.Headless.Tests;

/// <summary>A resident agent tells its watcher each change in what it has running, by what names the tasks as well as how
/// many there are (feature 043, SPEC.md §11.6).</summary>
/// <remarks>
/// One task ending as another starts leaves the count where it was: compared by count alone, the person would go on being
/// shown the first task's name for work that is no longer running. And the runner saying the same list again is not a
/// change, so it is told once.
/// </remarks>
[Integration]
public sealed class EachChangeInWhatRunsIsToldTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private const string FirstTask =
        """{"type":"system","subtype":"background_tasks_changed","tasks":[{"task_id":"a1","task_type":"local_agent","description":"Count to three"}]}""";

    private const string OtherTask =
        """{"type":"system","subtype":"background_tasks_changed","tasks":[{"task_id":"b2","task_type":"local_bash","description":"Wait a while"}]}""";

    private const string NoTasks = """{"type":"system","subtype":"background_tasks_changed","tasks":[]}""";

    private const string Started = """{"type":"result","subtype":"success","is_error":false,"result":"STARTED","num_turns":1,"total_cost_usd":1,"permission_denials":[]}""";

    private const string Init = """{"type":"system","subtype":"init","session_id":"s"}""";

    private const string Taken = """{"type":"result","subtype":"success","is_error":false,"result":"DONE","num_turns":1,"total_cost_usd":2,"permission_denials":[],"origin":{"kind":"task-notification","producer":"session-task"}}""";

    private readonly string _workspace =
        Path.Combine(Path.GetTempPath(), "parley-each-change-" + Guid.NewGuid().ToString("N"));

    public EachChangeInWhatRunsIsToldTests() => Directory.CreateDirectory(_workspace);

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
    public async Task A_different_task_at_the_same_count_is_told_and_the_same_list_said_again_is_not()
    {
        // The last line, nothing running, is a change too: once it is told, every notice before it has been.
        var told = await TellAsync([FirstTask, OtherTask, OtherTask, NoTasks, Started]);

        Assert.Equal(
            [
                new BackgroundSnapshot(1, [new BackgroundTask("a1", TaskKind.Agent, "Count to three")]),
                new BackgroundSnapshot(1, [new BackgroundTask("b2", TaskKind.Command, "Wait a while")]),
                BackgroundSnapshot.None,
                BackgroundSnapshot.None with { TurnOver = true },
            ],
            told);
    }

    [Fact]
    public async Task A_turn_in_which_no_task_ended_tells_nothing_as_it_ends()
    {
        // The second turn ends one, and only its end is told: a turn over is news only for a result somebody may have read.
        var template = StubRunner.Scripted(_workspace, [FirstTask, Started]);
        var told = new ConcurrentQueue<BackgroundSnapshot>();

        await using (var agent = ResidentAgent.Start(
            AgentName.Create("billing@test"), InvocationCommand.Parse(template), _workspace, TimeProvider.System))
        {
            agent.Watch(new OwnWork(
                _ => Task.CompletedTask,
                (_, _) => Task.CompletedTask,
                work =>
                {
                    told.Enqueue(work);

                    return Task.CompletedTask;
                }));

            Assert.True((await agent.TakeTurnAsync("1", Patience, Ct)).Succeeded);
        }

        // Everything queued was told before the agent was gone.
        Assert.DoesNotContain(told, work => work.TurnOver);
        Assert.NotEmpty(told);
    }

    [Fact]
    public async Task The_same_list_said_twice_is_told_once()
    {
        var told = await TellAsync([FirstTask, FirstTask, NoTasks, Started]);

        Assert.Equal(
            [
                new BackgroundSnapshot(1, [new BackgroundTask("a1", TaskKind.Agent, "Count to three")]),
                BackgroundSnapshot.None,
                BackgroundSnapshot.None with { TurnOver = true },
            ],
            told);
    }

    /// <summary>A task that ends between turns, and what the runner does next.</summary>
    /// <param name="next">What it says after the task has ended.</param>
    /// <param name="beforeTheClock">How many times the turn is said to be over before the node's clock has run.</param>
    [Theory]
    [InlineData(new string[0], 0)]
    [InlineData(new[] { Init, Taken }, 1)]
    public async Task An_agent_that_takes_no_turn_for_what_ended_is_said_to_be_idle_and_only_once(string[] next, int beforeTheClock)
    {
        var template = StubRunner.Scripted(_workspace, [FirstTask, Started, NoTasks, .. next]);
        var clock = new HandClock();
        var told = new ConcurrentQueue<BackgroundSnapshot>();
        var saidOver = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using (var agent = ResidentAgent.Start(AgentName.Create("billing@test"), InvocationCommand.Parse(template), _workspace, clock))
        {
            agent.Watch(new OwnWork(
                _ => Task.CompletedTask,
                (_, _) => Task.CompletedTask,
                work =>
                {
                    told.Enqueue(work);

                    if (work.TurnOver)
                    {
                        saidOver.TrySetResult();
                    }

                    return Task.CompletedTask;
                }));

            Assert.True((await agent.TakeTurnAsync("1", Patience, Ct)).Succeeded);
            await clock.Asked.WaitAsync(Patience, Ct);

            if (next.Length > 0)
            {
                await saidOver.Task.WaitAsync(Patience, Ct);
            }

            Assert.Equal(beforeTheClock, told.Count(work => work.TurnOver));
            clock.Run();
            await saidOver.Task.WaitAsync(Patience, Ct);
        }

        // Everything queued was told before the agent was gone.
        var over = Assert.Single(told, work => work.TurnOver);

        Assert.Equal(0, over.Count);
        Assert.True(over.Sequence > told.First(work => work.Count == 0).Sequence);
    }

    /// <summary>The system's clock, whose timers go off when the test says so.</summary>
    private sealed class HandClock : TimeProvider
    {
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Action? _due;

        /// <summary>Completes once something waits on the clock.</summary>
        public Task Asked => _asked.Task;

        /// <summary>Runs the clock past what waits.</summary>
        public void Run() => _due!();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _due = () => callback(state);
            _asked.TrySetResult();

            return new Timer();
        }

        private sealed class Timer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>Runs one turn whose lines are <paramref name="lines"/>, in which a task ends, and gives back every snapshot
    /// told, up to the one that says the turn is over.</summary>
    private async Task<BackgroundSnapshot[]> TellAsync(string[] lines)
    {
        var template = StubRunner.Scripted(_workspace, lines);
        var told = new ConcurrentQueue<BackgroundSnapshot>();
        var over = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var agent = ResidentAgent.Start(
            AgentName.Create("billing@test"), InvocationCommand.Parse(template), _workspace, TimeProvider.System);

        agent.Watch(new OwnWork(
            _ => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            work =>
            {
                told.Enqueue(work);

                if (work.TurnOver)
                {
                    over.TrySetResult();
                }

                return Task.CompletedTask;
            }));

        var turn = await agent.TakeTurnAsync("1", Patience, Ct);

        Assert.True(turn.Succeeded, turn.Describe());

        await over.Task.WaitAsync(Patience, Ct);

        var snapshots = told.ToArray();

        // Each told snapshot is numbered after the one before it.
        for (var i = 1; i < snapshots.Length; i++)
        {
            Assert.True(snapshots[i].Sequence > snapshots[i - 1].Sequence, $"snapshot {i} is not numbered after {i - 1}");
        }

        return snapshots;
    }
}
