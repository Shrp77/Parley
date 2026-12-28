using System.Text.Json.Nodes;
using Parley.Configuration;
using Parley.Core;
using Xunit;

namespace Parley.Headless.Tests;

/// <summary>
/// Which runner a launch command starts, read from its executable's name (docs/runners.md).
/// </summary>
/// <remarks>
/// <b>Anything not recognised is Claude Code</b>, because every launch command written before there was a second runner
/// is one, and a wrapper script or a full path to <c>claude</c> must go on being spoken to as it was.
/// </remarks>
[Unit]
public sealed class WhichRunnerACommandStartsTests
{
    [Theory]
    [InlineData("agy")]
    [InlineData("AGY")]
    [InlineData("agy.exe")]
    [InlineData("Agy.EXE")]
    [InlineData("agy.cmd")]
    [InlineData(@"C:\Users\someone\AppData\Local\agy\bin\agy.exe")]
    [InlineData("/usr/local/bin/agy")]
    public void An_executable_named_agy_is_Antigravity(string fileName) =>
        Assert.Equal(RunnerKind.Antigravity, AgentRunner.DetectKind(fileName));

    [Theory]
    [InlineData("claude")]
    [InlineData("claude.exe")]
    [InlineData("/usr/local/bin/claude")]
    [InlineData("pwsh")]
    [InlineData("agy-wrapper")]
    [InlineData("magy")]
    [InlineData("agy.sh.bak")]
    [InlineData("agy.js")]
    [InlineData("agy.bak")]
    [InlineData("agy.ps1")]
    [InlineData("/opt/tools/agy.d")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Anything_else_is_Claude_Code(string? fileName) =>
        Assert.Equal(RunnerKind.Claude, AgentRunner.DetectKind(fileName));

    [Theory]
    [InlineData("agy", RunnerKind.Antigravity)]
    [InlineData("agy --model fast", RunnerKind.Antigravity)]
    [InlineData("\"C:\\Program Files\\agy\\agy.exe\" --add-dir x", RunnerKind.Antigravity)]
    [InlineData("  agy  ", RunnerKind.Antigravity)]
    [InlineData("claude --model opus", RunnerKind.Claude)]
    [InlineData("pwsh -File agy.ps1", RunnerKind.Claude)]
    [InlineData("", RunnerKind.Claude)]
    [InlineData(null, RunnerKind.Claude)]
    public void A_command_is_the_runner_its_first_word_names(string? template, RunnerKind expected)
    {
        Assert.Equal(expected, AgentRunner.FromCommand(template));
        Assert.Equal(expected == RunnerKind.Antigravity, AgentRunner.IsAntigravityCommand(template));
    }

    [Theory]
    [InlineData("claude", true)]
    [InlineData("CLAUDE", true)]
    [InlineData("agy", true)]
    [InlineData("Agy", true)]
    [InlineData("node", false)]
    [InlineData("pwsh", false)]
    [InlineData(null, false)]
    public void Only_a_runners_own_process_is_one_a_stop_may_end(string? processName, bool expected) =>
        Assert.Equal(expected, AgentRunner.IsAgentProcessName(processName));

    [Fact]
    public void A_quoted_path_with_spaces_stays_one_part() =>
        Assert.Equal(
            [@"C:\Program Files\agy\agy.exe", "--model", "fast"],
            AgentRunner.Split("\"C:\\Program Files\\agy\\agy.exe\"  --model\tfast"));
}

/// <summary>
/// What the node adds to an Antigravity launch command, as Google's headless page gives the flags
/// (antigravity.google/docs/cli/headless).
/// </summary>
[Unit]
public sealed class AnAntigravityCommandTests
{
    private const string OurTools = """{"permissions":{"allow":["mcp(parley/*)"]}}""";

    [Fact]
    public void Agy_is_given_leave_to_use_Parleys_tools_and_both_stream_formats_and_nothing_else()
    {
        var command = InvocationCommand.Parse("agy", "orders");

        Assert.Equal(RunnerKind.Antigravity, command.Kind);
        Assert.Equal("agy", command.FileName);

        // The whole of it: this rule and no wider one.
        Assert.Equal(
            ["--settings", OurTools, "--input-format", "stream-json", "--output-format", "stream-json"],
            command.Arguments);
        Assert.True(command.GivesSettings);

        // Streaming mode takes its prompts only from standard input, and Antigravity has no flag naming a session.
        Assert.DoesNotContain("-p", command.Arguments);
        Assert.DoesNotContain("--verbose", command.Arguments);
        Assert.DoesNotContain("-n", command.Arguments);
        Assert.DoesNotContain("orders", command.Arguments);
    }

    [Fact]
    public void The_operators_own_arguments_come_first_and_are_kept()
    {
        var command = InvocationCommand.Parse("agy --model fast");

        Assert.Equal(["--model", "fast"], command.Arguments.Take(2));
    }

    [Theory]
    [InlineData("agy --settings mine.json", "--settings", "mine.json")]
    [InlineData("agy --settings=mine.json", "--settings=mine.json")]
    public void Settings_the_operator_gave_are_left_as_they_are(string template, params string[] given)
    {
        var command = InvocationCommand.Parse(template);

        Assert.Equal([.. given, .. InvocationCommand.AntigravityProtocolArguments], command.Arguments);
        Assert.False(command.GivesSettings);
    }

    [Theory]
    [InlineData("agy.cmd")]
    [InlineData("C:/tools/AGY.CMD")]
    public void A_wrapper_cmd_reads_is_given_the_same_settings_with_nothing_cmd_acts_on(string program)
    {
        var settings = InvocationCommand.Parse(program).Arguments[1];

        Assert.DoesNotContain(settings, letter => "()&|<>^%! ,;=".Contains(letter, StringComparison.Ordinal));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(OurTools), JsonNode.Parse(settings)), settings);
    }

    [Fact]
    public void An_output_format_of_stream_json_gets_only_the_input_format()
    {
        var command = InvocationCommand.Parse("agy --output-format stream-json");

        Assert.Equal(
            ["--output-format", "stream-json", "--settings", OurTools, "--input-format", "stream-json"], command.Arguments);
    }

    [Theory]
    [InlineData("agy --output-format json")]
    [InlineData("agy --output-format text")]
    [InlineData("agy --output-format")]
    [InlineData("agy --output-format=json")]
    [InlineData("agy --output-format=")]
    [InlineData("agy --output-format stream-json --output-format=json")]
    public void Another_output_format_is_refused_since_stream_input_requires_stream_output(string template)
    {
        var refused = Assert.Throws<ArgumentException>(() => InvocationCommand.Parse(template));

        Assert.Contains("stream-json", refused.Message, StringComparison.Ordinal);
        Assert.Contains("stream-json", AgentRunner.CommandRefusal(template), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("agy -p")]
    [InlineData("agy --model fast -p hello")]
    [InlineData("agy.exe -p=hello")]
    public void A_prompt_of_its_own_is_refused_since_a_session_reads_its_turns_from_standard_input(string template)
    {
        var refused = Assert.Throws<ArgumentException>(() => InvocationCommand.Parse(template));

        Assert.Contains("leave out -p", refused.Message, StringComparison.Ordinal);
        Assert.Contains("leave out -p", AgentRunner.CommandRefusal(template), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("claude -p --output-format json")]
    [InlineData("agy")]
    [InlineData("agy --output-format=stream-json")]
    [InlineData("agy --input-format=text -p hello")]
    [InlineData(null)]
    public void A_command_that_can_run_is_not_refused(string? template) =>
        Assert.Null(AgentRunner.CommandRefusal(template));

    [Fact]
    public void A_flag_and_its_value_joined_by_an_equals_sign_are_read_as_the_same_flag()
    {
        Assert.Equal(
            ["--output-format=stream-json", "--settings", OurTools, "--input-format", "stream-json"],
            InvocationCommand.Parse("agy --output-format=stream-json").Arguments);
        Assert.Equal(["--input-format=stream-json"], InvocationCommand.Parse("agy --input-format=stream-json").Arguments);
    }

    [Fact]
    public void A_template_naming_its_input_format_is_taken_at_its_word_and_still_spoken_to_as_Antigravity()
    {
        var command = InvocationCommand.Parse("agy --input-format stream-json --output-format stream-json");

        Assert.False(command.GivesSettings);
        Assert.Equal(RunnerKind.Antigravity, command.Kind);
        Assert.Equal(["--input-format", "stream-json", "--output-format", "stream-json"], command.Arguments);
    }

    [Fact]
    public void Claude_Code_is_given_no_settings()
    {
        // The person allows Parley's tools in Claude Code's own settings.
        var command = InvocationCommand.Parse("claude", "orders");

        Assert.Equal(RunnerKind.Claude, command.Kind);
        Assert.Equal(["-n", "orders", .. InvocationCommand.ProtocolArguments], command.Arguments);
    }

    [Fact]
    public void A_kind_given_outright_wins_over_the_executables_name()
    {
        var command = InvocationCommand.Parse("pwsh -File stub.ps1 --input-format stream-json", kind: RunnerKind.Antigravity);

        Assert.Equal(RunnerKind.Antigravity, command.Kind);
    }
}

/// <summary>
/// How an Antigravity stream-json line is read, on the fields Google's headless page documents and no others
/// (antigravity.google/docs/cli/headless).
/// </summary>
[Unit]
public sealed class AnAntigravityLineTests
{
    private static ResidentAgent.RunnerEvent? Read(string line) =>
        ResidentAgent.RunnerEvent.Read(line, RunnerKind.Antigravity);

    [Fact]
    public void Init_is_the_sessions_start_and_names_its_conversation()
    {
        var read = Read("{\"event\":\"init\",\"conversation_id\":\"9ec58bfd\",\"init\":{\"cwd\":\"/r\",\"tools\":[]}}");

        Assert.NotNull(read);
        Assert.Equal("system", read.Type);
        Assert.Equal("init", read.Subtype);
        Assert.Equal("9ec58bfd", read.SessionId);
    }

    [Fact]
    public void A_successful_result_ends_the_turn_with_its_response()
    {
        var read = Read(
            "{\"event\":\"result\",\"result\":{\"conversation_id\":\"c1\",\"status\":\"SUCCESS\",\"response\":\"done\","
            + "\"duration_seconds\":3.5,\"num_turns\":4,\"usage\":{\"total_tokens\":10}}}");

        Assert.NotNull(read);
        Assert.Equal("result", read.Type);
        Assert.False(read.IsError);
        Assert.Equal("done", read.Result);
        Assert.Equal(4, read.ModelTurns);
        Assert.Equal("c1", read.SessionId);
        Assert.Equal("SUCCESS", read.StopReason);
        Assert.Equal(0, read.CostUsd);
        Assert.Equal(0, read.PermissionDenials);

        // No origin is documented, so every result ends a turn the node gave rather than one the runner began.
        Assert.Null(read.OriginKind);
    }

    [Fact]
    public void A_finished_reason_is_the_stop_reason()
    {
        var read = Read("{\"event\":\"result\",\"result\":{\"status\":\"SUCCESS\",\"finished_reason\":\"MAX_TOKENS\"}}");

        Assert.Equal("MAX_TOKENS", read?.StopReason);
    }

    [Theory]
    [InlineData("ERROR")]
    [InlineData("CANCELED")]
    [InlineData("INTERRUPTED")]
    [InlineData("INVALID")]
    public void Any_status_but_success_is_an_error(string status)
    {
        var read = Read("{\"event\":\"result\",\"result\":{\"status\":\"" + status + "\"}}");

        Assert.True(read?.IsError);
    }

    [Fact]
    public void A_missing_status_is_an_error_rather_than_a_success()
    {
        Assert.True(Read("{\"event\":\"result\",\"result\":{\"response\":\"x\"}}")?.IsError);
    }

    [Fact]
    public void An_error_is_an_error_and_its_message_is_the_reply()
    {
        var read = Read("{\"event\":\"result\",\"result\":{\"status\":\"ERROR\",\"error\":\"quota exhausted\"}}");

        Assert.True(read?.IsError);
        Assert.Equal("quota exhausted", read?.Result);
    }

    [Fact]
    public void An_error_of_another_shape_is_still_an_error_even_beside_success()
    {
        var read = Read("{\"event\":\"result\",\"result\":{\"status\":\"SUCCESS\",\"error\":{\"code\":7}}}");

        Assert.True(read?.IsError);
    }

    [Fact]
    public void Denied_actions_are_counted_as_refused_tool_calls()
    {
        var read = Read("{\"event\":\"result\",\"result\":{\"status\":\"SUCCESS\",\"denied_actions\":[{\"a\":1},\"b\",3]}}");

        Assert.Equal(3, read?.PermissionDenials);
    }

    [Fact]
    public void Claude_Codes_field_names_mean_nothing_in_an_Antigravity_line()
    {
        // The fields the pull request first read were Claude Code's, which Google's page does not name.
        var read = Read(
            "{\"event\":\"result\",\"origin\":{\"kind\":\"peer\"},\"result\":{\"status\":\"SUCCESS\",\"is_error\":true,"
            + "\"total_cost_usd\":9,\"permission_denials\":[1,2],\"stop_reason\":\"x\"}}");

        Assert.NotNull(read);
        Assert.False(read.IsError);
        Assert.Equal(0, read.CostUsd);
        Assert.Equal(0, read.PermissionDenials);
        Assert.Null(read.OriginKind);
        Assert.Equal("SUCCESS", read.StopReason);
    }

    [Fact]
    public void A_step_update_is_no_turns_end()
    {
        var read = Read("{\"event\":\"step_update\",\"step\":{\"status\":\"RUNNING\"}}");

        Assert.NotNull(read);
        Assert.Equal("step_update", read.Type);
    }

    [Fact]
    public void A_Claude_Code_result_is_no_result_to_Antigravitys_reader_and_the_reverse()
    {
        Assert.Null(Read(StubRunner.Result)?.Type);
        Assert.NotEqual(
            "result",
            ResidentAgent.RunnerEvent.Read("{\"event\":\"result\",\"result\":{\"status\":\"SUCCESS\"}}")?.Type);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("{\"event\":\"result\"} trailing")]
    [InlineData("")]
    public void A_line_that_is_not_one_object_is_skipped(string line) => Assert.Null(Read(line));
}

/// <summary>
/// A resident Antigravity session spoken to through a fake runner: the prompt line the node writes, and the turn's end it
/// reads back.
/// </summary>
[Integration]
public sealed class AResidentAntigravitySessionTests : IDisposable
{
    private const string Init = "{\"event\":\"init\",\"conversation_id\":\"agy-session\",\"init\":{\"cwd\":\"x\"}}";

    private const string Done =
        "{\"event\":\"result\",\"result\":{\"conversation_id\":\"agy-session\",\"status\":\"SUCCESS\","
        + "\"response\":\"ok\",\"num_turns\":2,\"denied_actions\":[\"run\"]}}";

    private readonly string _workspace =
        Path.Combine(Path.GetTempPath(), "parley-agy-" + Guid.NewGuid().ToString("N"));

    public AResidentAntigravitySessionTests() => Directory.CreateDirectory(_workspace);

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

    private string Record => Path.Combine(_workspace, "prompts.txt");

    [Fact]
    public async Task A_turn_is_written_as_Antigravitys_user_event_and_its_result_ends_it()
    {
        var template = StubRunner.Recording(_workspace, Record, Init, Done);

        await using var agent = ResidentAgent.Start(
            AgentName.Create("orders@test"),
            InvocationCommand.Parse(template, kind: RunnerKind.Antigravity),
            _workspace,
            TimeProvider.System);

        var outcome = await agent.TakeTurnAsync("Parley work is waiting.", TimeSpan.FromSeconds(60), Ct);

        Assert.True(outcome.Succeeded, outcome.Describe());
        Assert.Equal("ok", outcome.Reply);
        Assert.Equal(1, outcome.PermissionDenials);

        var line = Assert.Single(await File.ReadAllLinesAsync(Record, Ct));
        var sent = Assert.IsType<JsonObject>(JsonNode.Parse(line));

        // The shape on Google's headless page: {"event":"user","message":{"content":"..."}}, and nothing of Claude Code's.
        Assert.Equal("user", sent["event"]?.GetValue<string>());
        Assert.Equal("Parley work is waiting.", sent["message"]?["content"]?.GetValue<string>());
        Assert.False(sent.ContainsKey("type"));
    }

    [Fact]
    public async Task A_second_turn_goes_to_the_same_process()
    {
        var template = StubRunner.Recording(_workspace, Record, Init, Done);

        await using var agent = ResidentAgent.Start(
            AgentName.Create("orders@test"),
            InvocationCommand.Parse(template, kind: RunnerKind.Antigravity),
            _workspace,
            TimeProvider.System);

        var first = await agent.TakeTurnAsync("one", TimeSpan.FromSeconds(60), Ct);
        var second = await agent.TakeTurnAsync("two", TimeSpan.FromSeconds(60), Ct);

        Assert.True(first.Succeeded);
        Assert.True(second.Succeeded);

        // Both results say the same of the session so far, so the second turn did none of it.
        Assert.Equal((2, 1), (first.ModelTurns, first.PermissionDenials));
        Assert.Equal((0, 0), (second.ModelTurns, second.PermissionDenials));

        Assert.Equal(2, (await File.ReadAllLinesAsync(Record, Ct)).Length);
    }
}
