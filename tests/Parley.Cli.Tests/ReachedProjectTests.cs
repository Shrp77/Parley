using Parley.Core;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>That a safe stop finds the projects this machine's node joins on other brokers, from the registry the node reads.</summary>
[Integration]
public sealed class ReachedProjectTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("parley-reached-").FullName;

    private string Registry => Path.Combine(_folder, "node.json");

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Only_a_project_reached_by_address_is_one_with_the_agents_included_in_it()
    {
        var billing = AgentIdentity.Mint();
        var orders = AgentIdentity.Mint();
        MachineRegistry.Enrol(Registry, billing, "billing", _folder, ("alpha", null));
        MachineRegistry.Enrol(Registry, orders, "orders", _folder, ("alpha", null));
        MachineRegistry.Include(Registry, billing, "beta", "http://127.0.0.1:19177");

        var (reached, unclear, problem) = ReachedProject.Read(Registry, [Local("alpha")]);

        Assert.Null(problem);
        Assert.Empty(unclear);
        var beta = Assert.Single(reached);
        Assert.Equal("beta at http://127.0.0.1:19177", beta.Name);
        Assert.Equal("billing", Assert.Single(beta.Agents).Value);
        Assert.Equal(billing, Assert.Single(beta.Agents).Key);
    }

    [Fact]
    public void A_project_its_agents_reach_at_two_addresses_is_said_and_not_guessed()
    {
        var billing = AgentIdentity.Mint();
        var orders = AgentIdentity.Mint();
        MachineRegistry.Enrol(Registry, billing, "billing", _folder, ("beta", null));
        MachineRegistry.Enrol(Registry, orders, "orders", _folder, ("beta", null));
        MachineRegistry.Include(Registry, billing, "beta", "http://127.0.0.1:19177");
        MachineRegistry.Include(Registry, orders, "beta", "http://127.0.0.1:19178");

        var (reached, unclear, problem) = ReachedProject.Read(Registry, []);

        Assert.Null(problem);
        Assert.Empty(reached);
        Assert.Contains("beta", Assert.Single(unclear), StringComparison.Ordinal);
    }

    [Fact]
    public void A_machine_with_no_registry_reaches_none_and_one_that_cannot_be_read_says_why()
    {
        Assert.Equal((0, null), (ReachedProject.Read(Registry, []).Reached.Count, ReachedProject.Read(Registry, []).Problem));

        File.WriteAllText(Registry, "{ \"agents\": {");

        Assert.NotNull(ReachedProject.Read(Registry, []).Problem);
    }

    private static ProjectSettings Local(string name) => new(ProjectName.Create(name), name + ".db", "http://127.0.0.1:19100", null);
}
