using Parley.Configuration;
using Xunit;

namespace Parley.Headless.Tests;

/// <summary>
/// Antigravity's <c>num_turns</c> and <c>denied_actions</c> are the session's so far, and each turn is told as what it did
/// itself. The lines are those <c>agy</c> 1.6.4 wrote, shortened.
/// </summary>
[Unit]
public sealed class EachAntigravityTurnIsToldItsOwnTests
{
    private const string OneDenied = """[{"action":"mcp","display_name":"McpTool"}]""";

    private readonly AntigravityTurns _turns = new();

    private static string Refused(int step) =>
        """{"event":"step_update","step_update":{"conversation_id":"c1","step_index":"""
        + step.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + ""","state":"ERROR","step_type":"tool","tool_name":"call_mcp_tool","duration_seconds":0.1078891,"tool_info":{"name":"call_mcp_tool","parameters":{"Arguments":{},"ServerName":"parley","ToolName":"parley_inbox"},"error":{"type":"TOOL_ERROR","message":"permission check failed for mcp \"parley/parley_inbox\": user denied permission for mcp(parley/parley_inbox)\nDo not attempt to circumvent this denial."}}}}""";

    private static string Result(int turns, string? denied = null) =>
        """{"event":"result","result":{"conversation_id":"c1","status":"SUCCESS","response":"two\n","duration_seconds":9.9193374,"num_turns":"""
        + turns.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + (denied is null ? string.Empty : ",\"denied_actions\":" + denied) + "}}";

    /// <summary>Reads lines as the node does, and gives the last one as its turn is told.</summary>
    private ResidentAgent.RunnerEvent Read(params string[] lines)
    {
        // Every one taken, in order: Last() over a lazy Select would read the last line alone.
        ResidentAgent.RunnerEvent[] taken =
            [.. lines.Select(line => _turns.OfItsTurn(ResidentAgent.RunnerEvent.Read(line, RunnerKind.Antigravity)!))];

        return taken[^1];
    }

    [Fact]
    public void A_good_turn_after_a_refused_one_is_clean()
    {
        // As 1.6.4 wrote them: the second result still lists the first turn's refusal.
        Assert.Equal(1, Read(Refused(5), Result(1, OneDenied)).PermissionDenials);
        Assert.Equal(0, Read(Result(2, OneDenied)).PermissionDenials);
    }

    [Theory]
    [InlineData(OneDenied)]
    [InlineData("""[{"action":"mcp","display_name":"McpTool"},{"action":"mcp","display_name":"McpTool"}]""")]
    public void Two_refusals_of_one_kind_in_two_turns_are_both_seen_whether_or_not_the_list_grows(string afterTheSecond)
    {
        Assert.Equal(1, Read(Refused(5), Result(1, OneDenied)).PermissionDenials);
        Assert.Equal(1, Read(Refused(9), Result(2, afterTheSecond)).PermissionDenials);
        Assert.Equal(0, Read(Result(3, afterTheSecond)).PermissionDenials);
    }

    [Fact]
    public void A_refusal_is_named_by_the_lists_own_word_and_by_the_tool_where_the_list_did_not_grow()
    {
        Assert.Equal(["mcp"], Read(Refused(5), Result(1, OneDenied)).Refused);
        Assert.Equal(["call_mcp_tool"], Read(Refused(9), Result(2, OneDenied)).Refused);
        Assert.Equal([], Read(Result(3, OneDenied)).Refused);

        // Only what this turn added.
        Assert.Equal(["command"], Read(Result(4, """[{"action":"mcp"},{"display_name":"Bash","action":"command"}]""")).Refused);
    }

    [Theory]
    [InlineData("\"git push https://hunter2@host\"")]
    [InlineData("\"mcp\\nNode forged joined\"")]
    [InlineData("\"\"")]
    [InlineData("\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"")]
    [InlineData("7")]
    [InlineData("{\"action\":\"command\"}")]
    public void A_refusal_whose_kind_is_no_plain_name_is_counted_and_not_named(string action)
    {
        var turn = Read(Result(1, "[{\"action\":" + action + "}]"));

        Assert.Equal(1, turn.PermissionDenials);
        Assert.Equal([null], turn.Refused);
    }

    [Fact]
    public void Claude_Codes_refusals_are_named_by_their_tool_and_never_by_what_the_call_was_to_do()
    {
        var turn = ResidentAgent.RunnerEvent.Read(
            """{"type":"result","permission_denials":[{"tool_name":"Bash","tool_use_id":"t1","tool_input":{"tool_name":"inner","command":"git push https://hunter2@host"}},"odd",{"tool_input":{}}]}""")!;

        Assert.Equal(3, turn.PermissionDenials);
        Assert.Equal(["Bash", null, null], turn.Refused);
    }

    [Fact]
    public void Each_kind_is_named_once_and_no_more_than_five() =>
        Assert.Equal(["a", "b", "c", "d", "e"], RefusedTools.Kinds(["a", null, "b", "a", "c", "d", "e", "f"]));

    [Fact]
    public void Each_refused_call_of_one_turn_counts_and_a_step_written_twice_counts_once() =>
        Assert.Equal(2, Read(Refused(5), Refused(5), Refused(6), Result(1, OneDenied)).PermissionDenials);

    [Fact]
    public void What_the_list_grew_by_counts_where_no_step_said_it_was_refused()
    {
        Assert.Equal(1, Read(Result(1, OneDenied)).PermissionDenials);
        Assert.Equal(0, Read(Result(2, OneDenied)).PermissionDenials);
        Assert.Equal(2, Read(Result(3, """[{"action":"mcp"},{"action":"command"},{"action":"file"}]""")).PermissionDenials);

        // Left out for once, it says nothing, and what comes back is not new.
        Assert.Equal(0, Read(Result(4)).PermissionDenials);
        Assert.Equal(0, Read(Result(5, """[{"action":"mcp"},{"action":"command"},{"action":"file"}]""")).PermissionDenials);
    }

    [Theory]
    [InlineData("""{"event":"step_update","step_update":{"step_index":3,"state":"ERROR","step_type":"tool","tool_info":{"error":{"type":"TOOL_ERROR","message":"no such file"}}}}""")]
    [InlineData("""{"event":"step_update","step_update":{"step_index":3,"state":"ERROR","step_type":"tool","tool_info":{"error":"permission check failed for x"}}}""")]
    [InlineData("""{"event":"step_update","step_update":{"step_index":3,"state":"DONE","step_type":"tool","tool_info":{"output":"permission check failed for x"}}}""")]
    [InlineData("""{"event":"step_update","step_update":{"step_index":3,"state":"DONE","tool_info":{"error":{"message":"permission check failed for x"}}}}""")]
    [InlineData("""{"event":"step_update","step_update":{"step_index":3,"state":"ERROR","tool_info":{"parameters":{"error":{"message":"permission check failed for x"}},"output":"permission check failed for x"}}}""")]
    [InlineData("""{"event":"step_update","step_update":[3]}""")]
    public void A_step_that_ended_any_other_way_is_no_refusal(string line) =>
        Assert.Equal(0, Read(line, Result(1)).PermissionDenials);

    [Fact]
    public void Model_turns_are_the_turns_own()
    {
        Assert.Equal(1, Read(Result(1)).ModelTurns);
        Assert.Equal(1, Read(Result(2)).ModelTurns);
        Assert.Equal(3, Read(Result(5)).ModelTurns);

        // A count that fell began again.
        Assert.Equal(2, Read(Result(2)).ModelTurns);
    }
}
