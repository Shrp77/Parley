using Parley.Configuration;
using Parley.Core;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// <c>parley up</c> with nothing named is this machine's one node, unless the person's <c>PARLEY_BROKER</c> turns it into
/// one broker's loop; then it says so (review, lens 1, PR #122).
/// </summary>
/// <remarks>
/// The broker named is a dead loopback port, so the node never reaches anything; the line is said before it tries.
/// </remarks>
[Integration]
public sealed class UpSaysWhatItsBrokerVariableDoesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-up-broker-" + Path.GetRandomFileName());

    public UpSaysWhatItsBrokerVariableDoesTests() => Directory.CreateDirectory(_root);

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

    [Fact]
    public void A_broker_in_the_environment_is_named_as_what_the_node_joins_instead()
    {
        var (_, output, error) = ToolProcess.RunFully(
            [
                (ProjectManifest.PathVariable, _root),
                (NodeCatalogue.PathVariable, Path.Combine(_root, NodeCatalogue.DefaultFileName)),
                (BrokerEndpoint.Variable, "http://127.0.0.1:1"),
            ],
            "up");

        Assert.Contains(
            "PARLEY_BROKER is set to http://127.0.0.1:1, so this node joins only that broker",
            output + error,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_broker_given_on_the_command_line_says_nothing_about_the_variable()
    {
        // Asked for, so there is nothing to tell.
        var (_, output, error) = ToolProcess.RunFully(
            [
                (ProjectManifest.PathVariable, _root),
                (NodeCatalogue.PathVariable, Path.Combine(_root, NodeCatalogue.DefaultFileName)),
            ],
            "up", "--broker", "http://127.0.0.1:1");

        Assert.DoesNotContain("PARLEY_BROKER is set", output + error, StringComparison.Ordinal);
    }
}
