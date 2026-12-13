using System.Globalization;
using Parley.Core;
using Xunit;

namespace Parley.Headless.Tests;

/// <summary>A turn the runner could not take says why, from the runner's own error and nothing else (SPEC.md §11.6).</summary>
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

    private async Task<IReadOnlyList<TurnOutcome>> TakeAsync(params string[][] turns)
    {
        await using var agent = ResidentAgent.Start(
            AgentName.Create("billing@test"),
            InvocationCommand.Parse(StubRunner.Scripted(_workspace, turns)),
            _workspace,
            TimeProvider.System);

        var outcomes = new List<TurnOutcome>();

        foreach (var _ in turns)
        {
            outcomes.Add(await agent.TakeTurnAsync("go", Patience, Ct));
        }

        return outcomes;
    }

    [Theory]
    [InlineData("authentication_failed", RunnerProblemKind.SignedOut)]
    [InlineData("billing_error", RunnerProblemKind.OutOfCredit)]
    [InlineData("rate_limit", RunnerProblemKind.UsageLimit)]
    public async Task Each_reason_is_told_with_the_runners_own_words(string error, RunnerProblemKind kind)
    {
        var outcome = Assert.Single(await TakeAsync([Error(error), Failed]));

        Assert.False(outcome.Succeeded);
        Assert.Equal(kind, outcome.Problem?.Kind);
        Assert.StartsWith("Not logged in", outcome.Problem?.Message, StringComparison.Ordinal);
        Assert.Null(outcome.Problem?.Resets);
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

        Assert.All(outcomes, outcome => Assert.Null(outcome.Problem));
    }

    [Fact]
    public async Task A_reason_does_not_outlive_its_turn()
    {
        var outcomes = await TakeAsync([Error("authentication_failed"), Failed], [Failed]);

        Assert.NotNull(outcomes[0].Problem);
        Assert.Null(outcomes[1].Problem);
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
            outcomes.Select(outcome => outcome.Problem?.Resets));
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
