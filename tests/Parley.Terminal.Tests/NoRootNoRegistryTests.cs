using Parley.Configuration;
using Parley.Setup;
using Xunit;

namespace Parley.Terminal.Tests;

/// <summary>
/// That a terminal with no root, and nothing naming a registry, has no Agents registry rather than one beside the folder it
/// was started in.
/// </summary>
/// <remarks>
/// A bare <c>node.json</c> resolves against the working directory, which no node reads: an agent added or withdrawn there
/// would change nothing a node offers while the person was told it had. The web console decided this first
/// (<c>WebCatalogue</c>); these hold the terminal and the one resolution both use to the same answer.
/// </remarks>
[Unit]
public sealed class NoRootNoRegistryTests
{
    private static readonly Func<string, string?> NoVariables = _ => null;

    [Fact]
    public void With_no_root_and_nothing_named_the_terminal_has_no_registry()
    {
        var catalogue = new Catalogue(null);

        Assert.Null(catalogue.Proposed());
        Assert.False(catalogue.Exists());
        Assert.Throws<InvalidOperationException>(catalogue.Required);
    }

    [Fact]
    public void A_registry_named_is_used_and_a_root_puts_it_in_the_root()
    {
        var root = Path.Combine(Path.GetTempPath(), "parley-no-root-" + Guid.NewGuid().ToString("N"));

        Assert.Equal("/named/node.json", new Catalogue(null, "/named/node.json").Proposed());
        Assert.Equal(
            Path.Combine(Path.GetFullPath(root), NodeCatalogue.DefaultFileName),
            new Catalogue(root).Proposed());
    }

    [Fact]
    public void The_resolution_both_surfaces_use_gives_none_with_no_root()
    {
        Assert.Null(ProjectResolution.NodeConfig(null, NoVariables, null).Value);

        Assert.Equal(
            "/from/env-node.json",
            ProjectResolution.NodeConfig(
                null, name => name == NodeCatalogue.PathVariable ? "/from/env-node.json" : null, null).Value);
    }
}
