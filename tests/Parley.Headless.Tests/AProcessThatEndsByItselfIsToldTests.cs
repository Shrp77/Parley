using Parley.Core;
using Xunit;

namespace Parley.Headless.Tests;

/// <summary>Whoever watches an agent is told that its process ended, unless it was this node that ended it (SPEC.md §11.6).</summary>
[Integration]
public sealed class AProcessThatEndsByItselfIsToldTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private readonly string _workspace = Directory.CreateTempSubdirectory("parley-process-ended").FullName;
    private readonly TaskCompletionSource<ProcessEnding> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_workspace, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private ResidentAgent Start(string template) =>
        ResidentAgent.Start(AgentName.Create("billing@test"), InvocationCommand.Parse(template), _workspace, TimeProvider.System);

    private OwnWork Watching() => new(
        _ => Task.CompletedTask,
        (_, _) => Task.CompletedTask,
        _ => Task.CompletedTask,
        ProcessEnded: ending =>
        {
            _ = _ended.TrySetResult(ending);

            return Task.CompletedTask;
        });

    [Fact]
    public async Task Its_exit_code_and_the_end_of_its_errors_are_told_to_a_watch_set_after_it_had_gone()
    {
        await using var agent = Start(StubRunner.Failing(_workspace, "it cannot start here", 3));

        for (var waited = 0; waited < 600 && agent.IsAlive; waited++)
        {
            await Task.Delay(100, Ct);
        }

        Assert.False(agent.IsAlive);

        agent.Watch(Watching());

        var ending = await _ended.Task.WaitAsync(Patience, Ct);

        Assert.Equal(3, ending.ExitCode);
        Assert.Equal(["it cannot start here"], ending.LastErrors);
        Assert.Equal("it cannot start here", agent.Diagnostics());
    }

    [Fact]
    public async Task One_that_was_told_to_go_is_not_said_to_have_ended_by_itself()
    {
        var agent = Start(StubRunner.Silent(_workspace));

        agent.Watch(Watching());
        Assert.True(agent.IsAlive);
        await agent.DisposeAsync();

        Assert.False(_ended.Task.IsCompleted);
    }

    /// <summary>The node ends one that stopped reading its input, so the log must not send a person to look for a crash.</summary>
    [Fact]
    public async Task One_that_was_killed_for_not_taking_its_prompt_is_not_said_to_have_ended_by_itself()
    {
        var agent = Start(StubRunner.NotReading(_workspace));

        agent.Watch(Watching());

        // Far beyond any pipe's buffer, so the write can only finish if the agent reads.
        var outcome = await agent.TakeTurnAsync(new string('x', 4 * 1024 * 1024), TimeSpan.FromSeconds(2), Ct);

        // Disposing waits for its end to be told, if it is going to be.
        await agent.DisposeAsync();

        Assert.True(outcome.ProcessDied, outcome.Describe());
        Assert.False(_ended.Task.IsCompleted);
    }

    [Fact]
    public async Task One_that_ended_as_its_agent_is_let_go_is_told_before_that_is_done()
    {
        var agent = Start(StubRunner.Failing(_workspace, "it cannot start here", 3));

        agent.Watch(Watching());

        for (var waited = 0; waited < 600 && agent.IsAlive; waited++)
        {
            await Task.Delay(100, Ct);
        }

        await agent.DisposeAsync();

        Assert.True(_ended.Task.IsCompletedSuccessfully);
    }
}
