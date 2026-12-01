using Parley.Configuration;
using Parley.Core;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// What <c>parley waiting</c> with no agent named takes the repository it runs in to be (<see cref="RepositoryAgent"/>):
/// the agent its adapter would be, or nobody.
/// </summary>
/// <remarks>
/// The waiting hook reports mail and work owed for this answer, so a checkout whose adapter takes no name must not be
/// told another's mail here either. These are the cases where the file is readable and enrolled but its entry makes a
/// setting the adapter refuses (feature 034, Q2; SPEC.md §4.1.2).
/// </remarks>
[Integration]
public sealed class RepositoryAgentTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-repository-agent-" + Path.GetRandomFileName());

    private readonly AgentIdentity _identity = AgentIdentity.Mint();

    public RepositoryAgentTests()
    {
        Directory.CreateDirectory(Path.Combine(Checkout, ".git"));
        MachineRegistry.Enrol(Registry, _identity, "infra", Checkout);
        MachineRegistry.Include(Registry, _identity, "acme", "http://127.0.0.1:1");
    }

    private string Checkout => Path.Combine(_root, "src", "infra");

    private string Registry => Path.Combine(_root, NodeCatalogue.DefaultFileName);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Under the temporary path and named at random.
        }
    }

    [Fact]
    public void A_plain_entry_is_the_agent_in_its_projects()
    {
        Commit("""{ "parley": { "command": "parley-mcp" } }""");

        var here = RepositoryAgent.Read(Checkout, Registry, [], out var why);

        Assert.NotNull(here);
        Assert.Empty(why);
        Assert.Equal(AgentName.Create("infra@" + TestMachine.Name), here.Agent);
        Assert.Equal(["acme"], here.Projects.Select(each => each.Project));
    }

    [Fact]
    public void An_entry_that_says_which_model_answers_is_still_the_agent()
    {
        Commit("""{ "parley": { "command": "parley-mcp", "env": { "PARLEY_RESPONDER": "a-model" } } }""");

        Assert.NotNull(RepositoryAgent.Read(Checkout, Registry, [], out _));
    }

    [Theory]
    [InlineData(BrokerEndpoint.Variable)]
    [InlineData("PARLEY_OWNS")]
    [InlineData(NodeCatalogue.PathVariable)]
    [InlineData(MachineName.Variable)]
    [InlineData("parley_broker")]
    [InlineData("Parley_Node_Config")]
    public void An_entry_that_makes_a_parley_setting_is_nobody_and_says_which(string variable)
    {
        // The adapter takes no name from this file, so the hook must not report this checkout as the agent either.
        Commit($$"""{ "parley": { "command": "parley-mcp", "env": { "{{variable}}": "http://127.0.0.1:1" } } }""");

        var here = RepositoryAgent.Read(Checkout, Registry, [], out var why);

        Assert.Null(here);
        Assert.Contains($"sets {variable}", why, StringComparison.Ordinal);
    }

    /// <summary>Writes the checkout's <c>.mcp.json</c> with these servers and its identity.</summary>
    private void Commit(string servers) =>
        File.WriteAllText(
            Path.Combine(Checkout, LaunchConfiguration.FileName),
            $$"""{ "mcpServers": {{servers}}, "{{LaunchConfiguration.IdentityMember}}": "{{_identity}}" }""");
}
