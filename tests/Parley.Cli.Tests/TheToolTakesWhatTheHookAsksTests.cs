using System.Diagnostics;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>The plugin's hook asks the real tool, and the tool's own check of its options lets the question through.</summary>
/// <remarks>The hook's tests ask a stand-in and the gate's ask it directly, so a flag that the tool refused went unnoticed.</remarks>
[Integration]
public sealed class TheToolTakesWhatTheHookAsksTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("parley-room-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData(0, "room")]
    [InlineData(0, "room", "--sub-agent")]
    [InlineData(0, "room", "--kind", "dotnet test")]
    [InlineData(0, "room", "--sub-agent", "--kind", "dotnet test")]
    [InlineData(64, "room", "--sub-agents")]
    [InlineData(64, "waiting", "--sub-agent")]
    public async Task The_question_of_a_sub_agent_is_taken_and_anything_else_is_refused(int exit, params string[] words)
    {
        var (code, said) = await RunAsync(words);

        Assert.True(code == exit, $"exit {code}: {said}");
    }

    private async Task<(int Code, string Said)> RunAsync(string[] words)
    {
        var ct = TestContext.Current.CancellationToken;
        ProcessStartInfo start = new("dotnet", [Path.Combine(AppContext.BaseDirectory, "parley.dll"), .. words])
        {
            WorkingDirectory = _root, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
        };

        // Its own configuration, or it reads this machine's.
        foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("PARLEY_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _ = start.Environment.Remove(name);
        }

        start.Environment["PARLEY_CONFIG"] = Path.Combine(_root, "parley.json");
        start.Environment["PARLEY_NODE_CONFIG"] = Path.Combine(_root, "node.json");
        start.Environment["PARLEY_BROKER"] = "http://127.0.0.1:9";

        using var tool = Process.Start(start)!;
        tool.StandardInput.Close();
        var said = tool.StandardOutput.ReadToEndAsync(ct);
        var complained = tool.StandardError.ReadToEndAsync(ct);
        await tool.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(60), ct);

        return (tool.ExitCode, await said + await complained);
    }
}
