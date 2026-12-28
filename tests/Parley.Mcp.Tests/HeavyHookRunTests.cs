using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace Parley.Mcp.Tests;

/// <summary>The hook that asks whether a heavy command may start (feature 078), run as the plugin runs it against a stand-in <c>parley</c>.</summary>
[Integration]
public sealed class HeavyHookRunTests : IDisposable
{
    private const string Script = "plugins/parley/hooks/parley_heavy.py";
    private const string Held = "held 1 2147483648 8589934592";

    private static readonly Lazy<string?> Python = HookPython.Found;

    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "parley-heavy-" + Path.GetRandomFileName())).FullName;

    public HeavyHookRunTests() => File.WriteAllText(Path.Combine(_root, ".mcp.json"), """{ "mcpServers": {}, "parleyAgentId": "0b8f3f0e-6a0e-4b0e-9a57-1d1f8f0a2c11" }""");

    private readonly string _tools = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "parley-heavy-tools-" + Path.GetRandomFileName())).FullName;

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        Directory.Delete(_tools, recursive: true);
    }

    /// <summary>Runs the hook with a <c>parley</c> that notes it was asked and says <paramref name="answer"/>.</summary>
    private (string Said, bool Asked) Run(object payload, string answer = Held, int exit = 0, string? from = null, string asks = "", bool knowsKind = true, bool slow = false)
    {
        if (Python.Value is null)
        {
            Assert.Skip("no python interpreter on this machine.");
        }

        var tools = from ?? _tools;
        var asked = Path.Combine(_root, "asked");
        File.Delete(asked);

        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(Path.Combine(tools, "parley.cmd"), $"@echo %* > \"{asked}\"\r\n{(knowsKind ? string.Empty : "@echo %* | findstr /c:\"--kind\" >nul && exit /b 64\r\n")}{(slow ? "@ping -n 4 127.0.0.1 >nul\r\n" : string.Empty)}@echo {answer}\r\n@exit /b {exit}\r\n");
        }
        else
        {
            var tool = Path.Combine(tools, "parley");
            File.WriteAllText(tool, $"#!/bin/sh\necho \"$@\" > '{asked}'\n{(knowsKind ? string.Empty : "case \"$*\" in *--kind*) exit 64;; esac\n")}{(slow ? "sleep 3\n" : string.Empty)}echo '{answer}'\nexit {exit}\n");
            File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var start = new ProcessStartInfo(Python.Value!, $"\"{Path.Combine(RepositoryFile.RootHolding(Script), Script)}\"")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        start.Environment["PATH"] = tools + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");

        using var hook = Process.Start(start)!;
        hook.StandardInput.Write(JsonSerializer.Serialize(payload));
        hook.StandardInput.Close();
        var said = hook.StandardOutput.ReadToEndAsync();
        Assert.True(hook.WaitForExit(30_000));
        Assert.Equal(0, hook.ExitCode);

        return (said.Result.Trim(), File.Exists(asked) && File.ReadAllText(asked).Replace("\"", string.Empty, StringComparison.Ordinal).Trim() is var words && words.Split(' ')[0] == "room" && (asks.Length == 0 || words == asks));
    }

    private object Bash(string command) => new { hook_event_name = "PreToolUse", tool_name = "Bash", tool_input = new { command }, cwd = _root };

    private static string Refusal(string said)
    {
        using var read = JsonDocument.Parse(said);
        var specific = read.RootElement.GetProperty("hookSpecificOutput");
        Assert.Equal("PreToolUse", specific.GetProperty("hookEventName").GetString());
        Assert.Equal("deny", specific.GetProperty("permissionDecision").GetString());

        return specific.GetProperty("permissionDecisionReason").GetString()!;
    }

    [Fact]
    public void A_heavy_command_is_refused_with_the_amounts_and_what_to_do()
    {
        var (said, asked) = Run(Bash("cd src && dotnet test --nologo"));

        Assert.True(asked);
        var why = Refusal(said);
        Assert.Contains("2.0 GB is left for new work and it needs 8.0 GB.", why, StringComparison.Ordinal);
        Assert.Contains("Parley gives you a turn when there is room.", why, StringComparison.Ordinal);

        // One a person opened is promised no turn, and a sub-agent cannot be woken at all.
        Assert.Contains("try it again in a few minutes", Refusal(Run(Bash("npm test"), "held 0 1 2").Said), StringComparison.Ordinal);
        Assert.Contains("You are a sub-agent", Refusal(Run(new
        {
            hook_event_name = "PreToolUse", tool_name = "Bash", tool_input = new { command = "npm test" }, cwd = _root, agent_id = "a1",
        }).Said), StringComparison.Ordinal);
        Assert.NotEmpty(Refusal(Run(new { hook_event_name = "PreToolUse", tool_name = "Agent", tool_input = new { prompt = "look" }, cwd = _root }).Said));
    }

    /// <summary>Each question takes three seconds and is refused. A third would end after the hook's own limit in <c>hooks.json</c>.</summary>
    [Fact]
    public void Every_question_together_stays_within_the_hooks_own_time() =>
        Assert.False(Run(
            new { hook_event_name = "PreToolUse", tool_name = "Bash", tool_input = new { command = "npm test" }, cwd = _root, agent_id = "a1" },
            exit: 64, asks: "room", slow: true).Asked);

    [Fact]
    public void A_sub_agent_is_said_to_be_one_and_asks_an_older_tool_as_before()
    {
        var helper = new { hook_event_name = "PreToolUse", tool_name = "Bash", tool_input = new { command = "npm test" }, cwd = _root, agent_id = "a1" };

        Assert.True(Run(helper, asks: "room --sub-agent --kind npm test").Asked);

        // A tool that does not know the flag refuses it. The last question it was asked is the one without.
        Assert.True(Run(helper, exit: 64, asks: "room").Asked);

        // One that knows a sub-agent but no kind is still told that a sub-agent asks.
        Assert.Contains("You are a sub-agent", Refusal(Run(helper, knowsKind: false, asks: "room --sub-agent").Said), StringComparison.Ordinal);
        Assert.True(Run(helper, knowsKind: false, asks: "room --sub-agent").Asked);

        // One that failed in another way is not asked as if the agent itself did, which would give its place away.
        Assert.Equal((string.Empty, true), Run(helper, exit: 1, asks: "room --sub-agent --kind npm test"));
    }

    [Theory]
    [InlineData("git commit -m \"fix: run dotnet test && npm test\"")]
    [InlineData("grep -rn 'dotnet test' .")]
    [InlineData("git status")]
    [InlineData("parley waiting")]
    [InlineData("cat Makefile")]
    [InlineData("command -v make")]
    [InlineData("pwsh -c 'Get-Content scripts/test.ps1'")]
    [InlineData("pwsh scripts/latest.ps1")]
    [InlineData("git ls-files | xargs grep make")]
    public void An_ordinary_command_is_not_even_asked_about(string command) => Assert.Equal((string.Empty, false), Run(Bash(command)));

    [Theory]
    [InlineData("cd src && dotnet test --filter Password=hunter2", "dotnet test")]
    [InlineData("TOKEN=hunter2 go test ./...", "go test")]
    [InlineData("dotnet build && dotnet test && dotnet build", "dotnet build + dotnet test")]
    [InlineData("npm run test:secret", "npm test")]
    [InlineData("C:/src/hunter2/Orders.Tests.exe -class X", "tests")]
    [InlineData("python -m pytest -k hunter2", "pytest")]
    [InlineData("npx playwright test", "playwright")]
    [InlineData("cmake --build .", "cmake build")]
    public void The_kind_is_said_in_the_hooks_own_words_and_nothing_else_of_the_command(string command, string kind) =>
        Assert.True(Run(Bash(command), asks: "room --kind " + kind).Asked);

    [Fact]
    public void What_runs_outside_the_agents_processes_is_asked_about_without_a_kind()
    {
        Assert.True(Run(Bash("podman build ."), asks: "room").Asked);
        Assert.True(Run(new { hook_event_name = "PreToolUse", tool_name = "Agent", tool_input = new { prompt = "look" }, cwd = _root }, asks: "room").Asked);
    }

    [Theory]
    [InlineData("env -u CI make")]
    [InlineData("ls | xargs -n 1 make")]
    [InlineData("pwsh -File scripts/run-tests.ps1")]
    [InlineData("uv run --with x pytest")]
    [InlineData("uv run -m pytest")]
    [InlineData("pwsh -c './scripts/test.ps1'")]
    public void One_started_by_another_program_is_asked_about(string command) => Assert.True(Run(Bash(command)).Asked);

    [Fact]
    public void Three_thousand_of_the_same_word_still_ask() =>
        Assert.True(Run(Bash(string.Concat(Enumerable.Repeat("uv run ", 2800)) + "make")).Asked);

    [Fact]
    public void A_parley_that_the_repository_itself_holds_is_never_run() =>
        Assert.Equal((string.Empty, false), Run(Bash("dotnet test"), from: Directory.CreateDirectory(Path.Combine(_root, "tools")).FullName));

    [Fact]
    public void A_long_address_costs_no_time()
    {
        var clock = Stopwatch.StartNew();
        Assert.Equal((string.Empty, false), Run(Bash("URL=https://h/?" + string.Join('&', Enumerable.Range(0, 200).Select(i => $"k{i}=v")))));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"it took {clock.Elapsed}");
    }

    [Fact]
    public void Room_no_answer_an_old_tool_or_no_agent_here_lets_it_run()
    {
        Assert.Equal((string.Empty, true), Run(Bash("dotnet test"), answer: " "));
        Assert.Equal((string.Empty, true), Run(Bash("dotnet test"), exit: 64));
        Assert.Equal((string.Empty, true), Run(Bash("dotnet test"), answer: "held for some reason I cannot read"));

        File.Delete(Path.Combine(_root, ".mcp.json"));
        Assert.Equal((string.Empty, false), Run(Bash("dotnet test")));
    }
}
