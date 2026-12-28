using System.Text.Json.Nodes;
using Parley.Configuration;
using Parley.Core;
using Xunit;

namespace Parley.Headless.Tests;

/// <summary>
/// The settings Parley gives an Antigravity session reach the program whole, whether an executable or a wrapper script
/// <c>cmd.exe</c> reads takes them.
/// </summary>
/// <remarks>
/// The program is a stand-in that writes down its arguments, named by its full path and never found on the <c>PATH</c>. Each
/// quote in the JSON is one a command line can lose, and a session whose settings are not read has no Parley tools.
/// </remarks>
[Integration]
public sealed class AntigravitySettingsArriveWholeTests : IDisposable
{
    private const string Rule = """{"permissions":{"allow":["mcp(parley/*)"]}}""";

    private readonly string _folder = Directory.CreateTempSubdirectory("parley agy settings").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Seen => Path.Combine(_folder, "seen.txt");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task An_executable_reads_them_as_written()
    {
        // pwsh is the executable, and takes its command line apart as any program does; -File hands the rest to the script.
        var arguments = await ArgumentsAsync($"pwsh -NoProfile -NonInteractive -File \"{StandIn()}\"", RunnerKind.Antigravity);

        Assert.Equal(["--settings", Rule, "--input-format", "stream-json", "--output-format", "stream-json"], arguments);
    }

    [Theory]
    [InlineData("@pwsh -NoProfile -NonInteractive -File \"%~dp0stand-in.ps1\" %*\r\n")]
    [InlineData("@if exist \"%~dp0stand-in.ps1\" (\r\n  pwsh -NoProfile -NonInteractive -File \"%~dp0stand-in.ps1\" %*\r\n)\r\n")]
    public async Task A_wrapper_script_hands_them_on_with_the_same_meaning(string wrapper)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has cmd.exe.");

        var program = Path.Combine(_folder, "agy.cmd");

        _ = StandIn();
        await File.WriteAllTextAsync(program, wrapper, Ct);

        // No kind given: it is Antigravity by its name.
        var arguments = await ArgumentsAsync($"\"{program}\"", kind: null);

        Assert.Equal(["--settings", "--input-format", "stream-json", "--output-format", "stream-json"], arguments.Where((_, at) => at != 1));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Rule), JsonNode.Parse(arguments[1])), arguments[1]);
    }

    private string StandIn()
    {
        var script = Path.Combine(_folder, "stand-in.ps1");

        File.WriteAllLines(
            script,
            [
                $"[System.IO.File]::WriteAllLines('{Seen}', [string[]]$args)",
                "while ($null -ne ($line = [Console]::In.ReadLine())) {",
                "  [Console]::Out.WriteLine('{\"event\":\"result\",\"result\":{\"status\":\"SUCCESS\",\"num_turns\":1}}'); [Console]::Out.Flush()",
                "}",
            ]);

        return script;
    }

    private async Task<string[]> ArgumentsAsync(string template, RunnerKind? kind)
    {
        await using var agent = ResidentAgent.Start(
            AgentName.Create("orders@test"), InvocationCommand.Parse(template, kind: kind), _folder, TimeProvider.System);

        Assert.True((await agent.TakeTurnAsync("work", TimeSpan.FromSeconds(60), Ct)).Succeeded);

        return await File.ReadAllLinesAsync(Seen, Ct);
    }
}
