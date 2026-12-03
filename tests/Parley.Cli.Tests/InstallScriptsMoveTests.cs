using System.Text.RegularExpressions;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// The install scripts' move option (feature 034, FR-022a): both take it under one name, both run the one command, and
/// both run it after the tools are installed and before the broker and node start again.
/// </summary>
/// <remarks>
/// <para>
/// <b>Read, never run.</b> A test that ran an install would replace the tools on whatever machine ran the tests. What
/// can be held from the text is held here: the option names, that the move is <c>parley enroll --move</c> and nothing
/// of the script's own, and where in the run it happens. That the scripts behave is checked by hand (quickstart §6 step
/// 7).
/// </para>
/// <para>
/// <b>The plan's exit code is a contract between three files.</b> Each script tells "something to move" from "nothing to
/// move" by <see cref="Move.PlanHasWork"/>, so a change to the number in one place is caught here rather than by a
/// machine whose install says nothing.
/// </para>
/// </remarks>
[Unit]
public sealed partial class InstallScriptsMoveTests
{
    private const string MoveMarker = "------------------------------------------------------------------- move ----";
    private const string BrokerMarker = "---------------------------------------------------------------- broker ----";
    private const string VerifyMarker = "------------------------------------------------------------------ verify ---";

    private static string Windows => RepositoryFile.Read("install.ps1");

    private static string Unix => RepositoryFile.Read("install.sh");

    public static TheoryData<string> BothScripts => ["install.ps1", "install.sh"];

    [Fact]
    public void Both_scripts_take_the_move_under_the_same_names()
    {
        Assert.Matches(@"\[switch\]\s*\$Migrate\b", Windows);
        Assert.Matches(@"\[switch\]\s*\$Yes\b", Windows);
        Assert.Contains("--migrate) migrate=1", Unix, StringComparison.Ordinal);
        Assert.Contains("--yes) yes=1", Unix, StringComparison.Ordinal);

        // Documented where each script documents its options: comment-based help, and the header `--help` prints.
        Assert.Contains(".PARAMETER Migrate", Windows, StringComparison.Ordinal);
        Assert.Contains(".PARAMETER Yes", Windows, StringComparison.Ordinal);
        Assert.Matches(@"(?m)^#\s+\./install\.sh --migrate\b", Unix);
        Assert.Matches(@"(?m)^#\s+\./install\.sh --migrate --yes\b", Unix);
    }

    [Theory]
    [MemberData(nameof(BothScripts))]
    public void Each_script_moves_by_calling_the_one_command_and_nothing_of_its_own(string script)
    {
        var section = Section(RepositoryFile.Read(script));

        // The plan, then the apply, each by the parley this run installed.
        Assert.Matches(@"(?m)(& \$parley|""\$parley_command"") enroll --move\b(?! --apply)", section);
        Assert.Matches(@"(?m)(& \$parley|""\$parley_command"") enroll --move --apply\b", section);

        // Every call of the tool in this section is one of those two, and the section writes no repository file itself.
        foreach (Match call in Calls().Matches(section))
        {
            Assert.Matches(@"^enroll --move( --apply)?\b", call.Groups["arguments"].Value);
        }

        Assert.DoesNotContain(".mcp.json", section, StringComparison.Ordinal);
        Assert.DoesNotContain("mcpServers", section, StringComparison.Ordinal);
        Assert.DoesNotContain("node.json", section, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(BothScripts))]
    public void Each_script_tells_a_plan_with_work_by_the_number_the_move_exits_with(string script)
    {
        var section = Section(RepositoryFile.Read(script));
        var code = Move.PlanHasWork.ToString(System.Globalization.CultureInfo.InvariantCulture);

        // Every comparison of the plan's exit code is with nothing to move (0) or with work in it, and both branches, the
        // move and the plain install's word to the person, look for the work.
        var compared = Comparisons().Matches(section).Select(match => match.Groups["code"].Value).ToList();

        Assert.All(compared, value => Assert.Contains(value, new[] { "0", code }));
        Assert.Equal(2, compared.Count(value => value == code));
    }

    // `$planned -eq 3`, `$LASTEXITCODE -eq 3`, `[ "$planned" = "3" ]` and their `-ne` and `!=` forms.
    [GeneratedRegex(@"(?:\$(?:planned|LASTEXITCODE) -(?:eq|ne) |""\$planned"" !?= "")(?<code>\d+)")]
    private static partial Regex Comparisons();

    [Theory]
    [MemberData(nameof(BothScripts))]
    public void Each_script_moves_after_the_tools_are_installed_and_before_anything_starts_again(string script)
    {
        var text = RepositoryFile.Read(script).ReplaceLineEndings("\n");
        var verify = text.IndexOf(VerifyMarker, StringComparison.Ordinal);
        var move = text.IndexOf(MoveMarker, StringComparison.Ordinal);
        var broker = text.IndexOf(BrokerMarker, StringComparison.Ordinal);

        Assert.True(verify > 0 && move > verify && broker > move,
            $"{script}: the move must come after the version check and before the broker section");

        // Nothing that starts a broker or a node comes before it: the logon entry's install, and the node's start.
        foreach (var start in new[] { "autostart install @extraArguments", "install_arguments=(autostart install)", "    Start-Node\n", "    start_node\n" })
        {
            var at = text.IndexOf(start, StringComparison.Ordinal);

            Assert.True(at < 0 || at > move, $"{script}: '{start.Trim()}' runs before the move");
        }
    }

    [Theory]
    [MemberData(nameof(BothScripts))]
    public void With_nobody_to_ask_and_no_yes_each_script_changes_nothing(string script)
    {
        var section = Section(RepositoryFile.Read(script));

        // A hidden run never reads an answer, and the apply is reached only with a yes given or read.
        Assert.Matches(script.EndsWith(".ps1", StringComparison.Ordinal) ? @"\$Hidden -or" : @"""\$hidden"" != ""1""", section);
        Assert.Matches(script.EndsWith(".ps1", StringComparison.Ordinal) ? @"\$apply = \[bool\]\$Yes" : @"apply=""\$yes""", section);

        var apply = section.IndexOf("enroll --move --apply", StringComparison.Ordinal);
        var guard = section.LastIndexOf(script.EndsWith(".ps1", StringComparison.Ordinal) ? "if ($apply)" : "if [ \"$apply\" = \"1\" ]",
            apply, StringComparison.Ordinal);

        Assert.True(guard >= 0, $"{script}: the apply is not behind the yes");
    }

    private static string Section(string text)
    {
        var start = text.IndexOf(MoveMarker, StringComparison.Ordinal);
        var end = text.IndexOf(BrokerMarker, StringComparison.Ordinal);

        Assert.True(start > 0 && end > start, "the move section is missing or out of place");

        return text[start..end].ReplaceLineEndings("\n");
    }

    // Every call of the installed tool, and what follows it on the line.
    [GeneratedRegex(@"(?m)(?:& \$parley|""\$parley_command"") (?<arguments>[^\r\n]*)")]
    private static partial Regex Calls();
}
