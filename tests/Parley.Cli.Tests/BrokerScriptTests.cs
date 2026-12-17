using Xunit;

namespace Parley.Cli.Tests;

/// <summary>That the two broker scripts only pass a person's choice to <c>parley broker</c> and <c>parley agents</c>, and both offer the same ones.</summary>
/// <remarks>Read, never run: a run would reach the broker of whoever runs the tests.</remarks>
[Unit]
public sealed class BrokerScriptTests
{
    private static string Windows => RepositoryFile.Read("parley-broker.ps1");

    private static string Unix => RepositoryFile.Read("parley-broker.sh");

    [Theory]
    [InlineData("Start")]
    [InlineData("Stop")]
    [InlineData("Restart")]
    [InlineData("Safe")]
    [InlineData("Status")]
    [InlineData("Log")]
    [InlineData("List")]
    [InlineData("Freeze")]
    [InlineData("Unfreeze")]
    [InlineData("All")]
    public void Both_scripts_offer_the_choice(string choice)
    {
        Assert.Contains($"[switch] ${choice}", Windows, StringComparison.Ordinal);
        Assert.Contains("--" + choice.ToLowerInvariant(), Unix, StringComparison.Ordinal);
    }

    [Fact]
    public void Neither_script_stops_or_starts_anything_itself()
    {
        Assert.Contains("'broker', $action", Windows, StringComparison.Ordinal);
        Assert.Contains("'agents', $action", Windows, StringComparison.Ordinal);
        Assert.Contains("exec parley agents \"$action\"", Unix, StringComparison.Ordinal);
        Assert.Contains("exec parley broker \"$action\"", Unix, StringComparison.Ordinal);

        foreach (var own in new[] { "ScheduledTask", "Stop-Process", "systemctl", "launchctl", "kill" })
        {
            Assert.DoesNotContain(own, Windows, StringComparison.Ordinal);
            Assert.DoesNotContain(own, Unix, StringComparison.Ordinal);
        }
    }
}
