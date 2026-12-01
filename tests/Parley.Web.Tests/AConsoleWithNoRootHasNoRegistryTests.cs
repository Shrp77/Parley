using System.Net;
using Parley.Configuration;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>
/// That a console following no deployment root has no Agents registry, rather than one in whatever folder it was
/// started from.
/// </summary>
/// <remarks>
/// <para>
/// <b>Found while building feature 034's withdrawal.</b> With no root, the registry's path fell back to a bare
/// <c>node.json</c>, which resolves against the working directory: an enrolment from the console would have written a
/// registry there, which no node reads, and said it had enrolled the agent.
/// </para>
/// <para>
/// <see cref="DeadBrokerConsole"/> builds its projects from a list, which is a console with no root. The process's
/// <c>PARLEY_NODE_CONFIG</c> is the one way a person names a registry and is left out of this: the suite runs with every
/// <c>PARLEY_</c> variable cleared.
/// </para>
/// </remarks>
[Integration]
public sealed class AConsoleWithNoRootHasNoRegistryTests : IDisposable
{
    /// <summary>What the console says, copied rather than referenced, because the console's own type is internal.</summary>
    private const string NoRoot =
        "This console follows no deployment root, so it has no Agents registry for this machine to read or write.";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-no-root-" + Path.GetRandomFileName());

    public AConsoleWithNoRootHasNoRegistryTests() => Directory.CreateDirectory(Path.Combine(_root, "orders", ".git"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover temp directory is not worth failing a green run over.
        }
    }

    [Fact]
    public async Task Enrolling_names_no_registry_in_the_working_directory_and_says_why()
    {
        Assert.Null(Environment.GetEnvironmentVariable(NodeCatalogue.PathVariable));

        using var console = new DeadBrokerConsole();
        using var client = console.CreateStubbornClient();

        var repository = Uri.EscapeDataString(Path.Combine(_root, "orders"));

        var body = WebUtility.HtmlDecode(await client.GetStringAsync(
            new Uri($"/Projects/Enrol?project={DeadBrokerConsole.Project}&workspace={repository}&role=orders", UriKind.Relative),
            TestContext.Current.CancellationToken));

        // The plan is drawn, and where it would record the agent is the reason there is nowhere, never a bare file name.
        Assert.Contains("These files will be written. Nothing has been yet.", body, StringComparison.Ordinal);
        Assert.Contains(NoRoot, body, StringComparison.Ordinal);
        Assert.DoesNotContain(">" + NodeCatalogue.DefaultFileName + "<", body, StringComparison.Ordinal);
    }
}
