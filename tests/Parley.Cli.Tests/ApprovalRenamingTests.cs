using System.Text.Json.Nodes;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// The move's rule for renaming Claude Code's server approvals (the owner, 2026-12-01): an approval of an old entry
/// becomes one of <c>parley</c>, a refusal stays a refusal, and nothing is granted the person did not grant.
/// </summary>
[Unit]
public sealed class ApprovalRenamingTests
{
    private static (string[] Enabled, string[] Disabled, IReadOnlyList<string> Said) Renamed(string holder)
    {
        var node = JsonNode.Parse(holder)!.AsObject();
        var said = Move.RenameApprovals(node);

        return (Strings(node["enabledMcpjsonServers"]), Strings(node["disabledMcpjsonServers"]), said);
    }

    private static string[] Strings(JsonNode? list) =>
        list is JsonArray array ? [.. array.Select(item => item is JsonValue v && v.TryGetValue<string>(out var s) ? s : "?")] : [];

    [Fact]
    public void Every_approved_old_entry_becomes_one_approval_of_parley_beside_the_others()
    {
        var (enabled, disabled, said) = Renamed(
            """{ "enabledMcpjsonServers": ["parley-acme", "github", "parley-beta"] }""");

        Assert.Equal(["github", "parley"], enabled);
        Assert.Empty(disabled);
        Assert.Equal(["enabledMcpjsonServers: parley-acme, parley-beta -> parley"], said);
    }

    [Fact]
    public void A_refused_old_entry_makes_parley_refused_even_beside_an_approved_one()
    {
        // A refusal is the person saying no, so it wins over an approval of another old entry.
        var (enabled, disabled, _) = Renamed(
            """{ "enabledMcpjsonServers": ["parley-acme"], "disabledMcpjsonServers": ["parley-beta"] }""");

        Assert.Empty(enabled);
        Assert.Equal(["parley"], disabled);
    }

    [Theory]
    [InlineData("""{ "enabledMcpjsonServers": ["parley", "parley-acme"], "disabledMcpjsonServers": ["parley-beta"] }""", new[] { "parley" }, new string[0])]
    [InlineData("""{ "enabledMcpjsonServers": ["parley-acme"], "disabledMcpjsonServers": ["parley"] }""", new string[0], new[] { "parley" })]
    public void Where_the_person_already_decided_about_parley_only_the_old_names_go(
        string holder, string[] enabledAfter, string[] disabledAfter)
    {
        var (enabled, disabled, said) = Renamed(holder);

        Assert.Equal(enabledAfter, enabled);
        Assert.Equal(disabledAfter, disabled);
        Assert.Contains("parley is left as you set it", said);
    }

    [Theory]
    [InlineData("""{ "enabledMcpjsonServers": ["github"] }""")]
    [InlineData("""{ "enabledMcpjsonServers": ["parley-Tools"] }""")]
    [InlineData("""{ "other": 1 }""")]
    public void Nothing_without_an_old_entry_is_changed_or_granted(string holder)
    {
        var before = JsonNode.Parse(holder)!.ToJsonString();
        var node = JsonNode.Parse(holder)!.AsObject();

        Assert.Empty(Move.RenameApprovals(node));
        Assert.Equal(before, node.ToJsonString());
    }

    [Fact]
    public void An_item_that_is_not_a_name_is_kept_where_it_was()
    {
        var (enabled, _, _) = Renamed("""{ "enabledMcpjsonServers": [7, "parley-acme"] }""");

        Assert.Equal(["?", "parley"], enabled);
    }
}
