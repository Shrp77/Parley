using System.Globalization;
using Parley.Core;
using Xunit;

namespace Parley.Headless.Tests;

/// <summary>An agent says whether its runner can take turns, and why not, from the runner's own error and nothing else (SPEC.md §11.6).</summary>
/// <remarks>
/// The signed-out lines are what Claude Code 2.1.345 wrote, run as a node runs it against a profile nobody is signed in to
/// (specs/049-runner-cannot-work/research.md), less the members nothing reads. The others are the same lines with the
/// runner's other error kinds.
/// </remarks>
[Integration]
public sealed class RunnerProblemTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private const string Failed =
        """{"type":"result","subtype":"success","is_error":true,"num_turns":1,"total_cost_usd":0,"permission_denials":[],"api_error":"no_credential","terminal_reason":"api_error","result":"Not logged in · Please run /login"}""";

    private const string Answer =
        """{"type":"assistant","message":{"model":"claude","role":"assistant","content":[{"type":"text","text":"Carrying on"}]},"parent_tool_use_id":null}""";

    private const string Worked =
        """{"type":"result","subtype":"success","is_error":false,"num_turns":1,"total_cost_usd":0,"permission_denials":[],"result":"Not logged in · Please run /login"}""";

    private readonly string _workspace = Path.Combine(Path.GetTempPath(), "parley-problem-" + Guid.NewGuid().ToString("N"));

    public RunnerProblemTests() => Directory.CreateDirectory(_workspace);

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

    private static string Error(string kind, string parent = "null") =>
        $$"""{"type":"assistant","message":{"model":"<synthetic>","role":"assistant","content":[{"type":"text","text":"Not logged in"}]},"parent_tool_use_id":{{parent}},"error":"{{kind}}","is_api_error_message":true}""";

    private static string Limit(string status, DateTimeOffset resets) =>
        $$$"""{"type":"rate_limit_event","rate_limit_info":{"status":"{{{status}}}","resetsAt":{{{resets.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}}},"rateLimitType":"seven_day"}}""";

    // What was told after each turn: the last standing, or none.
    private async Task<IReadOnlyList<RunnerStanding?>> TakeAsync(params string[][] turns)
    {
        await using var agent = ResidentAgent.Start(
            AgentName.Create("billing@test"),
            InvocationCommand.Parse(StubRunner.Scripted(_workspace, turns)),
            _workspace,
            TimeProvider.System);

        var after = new List<RunnerStanding?>();

        for (var turn = 0; turn < turns.Length; turn++)
        {
            _ = await agent.TakeTurnAsync("go", Patience, Ct);
            after.Add(agent.Standing);
        }

        return after;
    }

    [Theory]
    [InlineData("authentication_failed", RunnerProblemKind.SignedOut)]
    [InlineData("billing_error", RunnerProblemKind.OutOfCredit)]
    [InlineData("rate_limit", RunnerProblemKind.UsageLimit)]
    public async Task Each_reason_is_told_with_the_runners_own_words(string error, RunnerProblemKind kind)
    {
        var standing = Assert.Single(await TakeAsync([Error(error), Failed]));

        Assert.Equal(kind, standing?.Problem?.Kind);
        Assert.StartsWith("Not logged in", standing?.Problem?.Message, StringComparison.Ordinal);
        Assert.Null(standing?.Problem?.Resets);
    }

    [Fact]
    public async Task Words_alone_never_make_a_reason_and_neither_does_an_error_that_did_not_stop_the_turn()
    {
        var outcomes = await TakeAsync(
            // The reply says it, and the turn worked.
            [Answer, Worked],

            // The turn failed, and only its words say it.
            [Answer, Failed],

            // The runner's error, then the model went on: whatever failed the turn later was not this.
            [Error("authentication_failed"), Answer, Failed],

            // The runner's error, and the turn worked all the same.
            [Error("authentication_failed"), Worked],

            // A sub-agent's, which is not this turn's.
            [Error("authentication_failed", "\"toolu_1\""), Failed],

            // One this does not know.
            [Error("server_error"), Failed]);

        Assert.All(outcomes, standing => Assert.Null(standing?.Problem));
    }

    [Fact]
    public async Task It_is_told_as_soon_as_the_runner_answers_and_not_before()
    {
        var told = new System.Collections.Concurrent.ConcurrentQueue<RunnerStanding>();
        var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = Path.Combine(_workspace, "finish");

        await using var agent = ResidentAgent.Start(
            AgentName.Create("billing@test"),
            InvocationCommand.Parse(StubRunner.Scripted(
                _workspace,
                [Error("authentication_failed"), Failed],
                // Failed some other way, which says nothing about the sign-in.
                [Error("server_error"), Failed],
                [Answer, StubRunner.Until(finish), Answer, Worked])),
            _workspace,
            TimeProvider.System);

        agent.Watch(new OwnWork(
            _ => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            _ => Task.CompletedTask,
            standing =>
            {
                told.Enqueue(standing);

                if (standing.Problem is null)
                {
                    _ = answered.TrySetResult();
                }

                return Task.CompletedTask;
            }));

        _ = await agent.TakeTurnAsync("1", Patience, Ct);
        var said = agent.Standing;
        Assert.NotNull(said?.Problem);

        _ = await agent.TakeTurnAsync("2", Patience, Ct);
        Assert.Same(said, agent.Standing);

        // The turn is still running when it is told.
        var third = agent.TakeTurnAsync("3", Patience, Ct);
        await answered.Task.WaitAsync(Patience, Ct);
        Assert.False(third.IsCompleted);

        await File.WriteAllTextAsync(finish, string.Empty, Ct);
        Assert.True((await third).Succeeded);

        // Once, however many lines it answers with, and each numbered after the one before.
        Assert.Equal([false, true], told.Select(standing => standing.Problem is null));
        Assert.True(told.First().Sequence < told.Last().Sequence);
    }

    [Fact]
    public async Task A_limits_reset_is_the_one_the_runner_was_last_refused_under()
    {
        var resets = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(3).ToUnixTimeSeconds());

        var outcomes = await TakeAsync(
            [Limit("rejected", resets), Error("rate_limit"), Failed],

            // Said when it changes, not every turn, so it still stands.
            [Error("rate_limit"), Failed],

            // Not a limit's: a sign-in has no reset.
            [Error("authentication_failed"), Failed],

            // No longer refused under it.
            [Limit("allowed", resets), Error("rate_limit"), Failed],

            // Already past, so an earlier limit's.
            [Limit("rejected", DateTimeOffset.UtcNow.AddHours(-1)), Error("rate_limit"), Failed]);

        Assert.Equal(
            [resets, resets, null, null, null],
            outcomes.Select(standing => standing?.Problem?.Resets));
    }

    [Fact]
    public async Task A_model_answering_ends_a_limits_reset_so_a_later_limit_without_one_is_not_held_to_it()
    {
        // Must fail against keeping the reset until the runner says the limit is no longer refused: a limit after the model
        // had answered carried the earlier limit's reset, twenty days off, and the agent was held to it (lens 2 on d38490c0).
        var resets = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddDays(20).ToUnixTimeSeconds());

        var outcomes = await TakeAsync(
            [Limit("rejected", resets), Error("rate_limit"), Failed],
            [Answer, Worked],
            [Error("rate_limit"), Failed]);

        Assert.Equal(resets, outcomes[0]?.Problem?.Resets);
        Assert.Null(outcomes[1]?.Problem);
        Assert.Equal(RunnerProblemKind.UsageLimit, outcomes[2]?.Problem?.Kind);
        Assert.Null(outcomes[2]?.Problem?.Resets);
    }

    [Theory]
    [InlineData("{\"type\":\"authentication_failed\"}")]
    [InlineData("7")]
    public void An_error_that_is_no_word_is_still_an_error_so_its_line_is_no_answer(string error)
    {
        var read = ResidentAgent.RunnerEvent.Read($$"""{"type":"assistant","error":{{error}},"parent_tool_use_id":null}""");

        Assert.Equal(string.Empty, read?.Error);
        Assert.Null(ResidentAgent.RunnerEvent.Read("""{"type":"assistant","error":null}""")?.Error);
    }

    [Theory]
    [InlineData("1e300")]
    [InlineData("-5")]
    [InlineData("\"soon\"")]
    public void A_reset_that_is_no_time_is_none_and_costs_nothing_else(string resets)
    {
        var read = ResidentAgent.RunnerEvent.Read(
            $$$"""{"type":"rate_limit_event","rate_limit_info":{"status":"rejected","resetsAt":{{{resets}}}}}""");

        Assert.Equal(new ResidentAgent.LimitStanding(true, null), read?.Limit);
    }

    [Fact]
    public void The_message_is_one_bounded_line_and_a_far_off_reset_is_dropped()
    {
        var now = DateTimeOffset.UtcNow;
        var problem = RunnerProblem.Create(
            RunnerProblemKind.UsageLimit, "One\nTwo " + new string('x', 5_000), now.AddDays(400), now);

        Assert.StartsWith("One Two", problem.Message, StringComparison.Ordinal);
        Assert.True(new StringInfo(problem.Message).LengthInTextElements <= RunnerProblem.LongestMessage);
        Assert.Null(problem.Resets);
    }
}
