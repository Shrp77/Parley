using Parley.Configuration;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// That <c>--agent-only</c> and <c>autostart remove --all</c> are refused wherever they would be accepted and ignored
/// (feature 034, T049).
/// </summary>
/// <remarks>
/// Only refusals, through the real binary: every one is refused before anything reaches a supervisor, so no test here
/// installs or removes an entry on the machine it runs on.
/// </remarks>
[Integration]
public sealed class AgentOnlyIsRefusedWhereItMeansNothingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-agent-only-" + Path.GetRandomFileName());

    public AgentOnlyIsRefusedWhereItMeansNothingTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private (string, string)[] Here => [(ProjectManifest.PathVariable, _root)];

    [Theory]
    [InlineData("--project", "acme")]
    [InlineData("--broker", "http://127.0.0.1:1")]
    [InlineData("--web-ui", "http://127.0.0.1:5280")]
    public void The_nodes_entry_takes_no_project_address_or_web_UI(string option, string value)
    {
        var (code, _, error) = ToolProcess.RunFully(Here, "autostart", "install", "--agent-only", option, value);

        Assert.Equal(64, code);
        Assert.Contains("takes no --project, --broker or --web-ui", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Agent_only_is_for_autostart_alone()
    {
        var (code, _, error) = ToolProcess.RunFully(Here, "up", "--agent-only");

        Assert.Equal(64, code);
        Assert.Contains("--agent-only is only for `parley autostart`", error, StringComparison.Ordinal);
    }

    [Fact]
    public void All_is_for_removing_alone()
    {
        var (code, _, error) = ToolProcess.RunFully(Here, "autostart", "install", "--all");

        Assert.Equal(64, code);
        Assert.Contains("--all is only for `parley autostart remove`", error, StringComparison.Ordinal);
    }
}
