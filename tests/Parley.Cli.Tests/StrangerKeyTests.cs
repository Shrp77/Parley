using Parley.Configuration;
using Parley.Setup;
using System.Text.Json.Nodes;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// The key this tooling writes at, held by an entry it did not write.
/// </summary>
/// <remarks>
/// <para>
/// <b>Three silent replacements of somebody's MCP configuration are recorded in this codebase's
/// comments, and none of them was malice.</b> Each was a cast or an index that treated a shape it did
/// not understand as a shape it could overwrite, and each reported a successful enrolment. A repository
/// may perfectly reasonably already run a server called <c>parley</c>, so that is refused rather than
/// replaced.
/// </para>
/// <para>
/// <b>"Ours" is broader than "names an agent", and that distinction is the whole test.</b> An entry
/// carrying a parley variable or running the adapter is this tooling's, and enrolling leaves it as it is;
/// an entry carrying no parley variable at all and some other command is somebody else's.
/// </para>
/// </remarks>
[Unit]
public sealed class StrangerKeyTests
{
    private static EnrollmentEntry Entry() =>
        new("/srv/checkouts/orders", "orders", "Carts and totals.", false);

    [Fact]
    public void A_hand_written_server_at_our_key_is_refused_and_named()
    {
        const string Existing = """
            {
              "mcpServers": {
                "parley": { "command": "some-other-thing", "args": ["--serve"] }
              }
            }
            """;

        var refusal = Assert.Throws<InvalidDataException>(
            () => EnrollmentPlan.Describe(Entry(), Existing, null, false));

        Assert.Contains($"'{LaunchConfiguration.EntryKey}'", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_stranger_is_still_there_afterwards()
    {
        // Belt and braces on the refusal: a plan that threw after mutating its copy would still have
        // reported the right message, and the caller writes what the plan hands back.
        const string Existing = """
            { "mcpServers": { "parley": { "command": "some-other-thing" } } }
            """;

        try
        {
            EnrollmentPlan.Describe(Entry(), Existing, null, false);
        }
        catch (InvalidDataException)
        {
            // Expected. What matters is what was not written.
        }

        var servers = (JsonObject)JsonNode.Parse(Existing)!["mcpServers"]!;

        Assert.Equal("some-other-thing", servers["parley"]!["command"]!.GetValue<string>());
    }

    [Fact]
    public void Our_own_entry_with_a_setting_of_its_own_is_ours_and_loses_the_setting()
    {
        // Carries a parley variable and no agent: still this tooling's entry, not a stranger's, so it is not refused, which
        // would refuse the repair. The adapter refuses an entry making the setting (SPEC.md §4.1.2), so enrolling takes it
        // out rather than calling the file correct (feature 034, Q2).
        const string Existing = """
            {
              "mcpServers": {
                "parley": { "command": "parley-mcp", "env": { "PARLEY_OWNS": "Carts." } }
              },
              "parleyAgentId": "3f2b86d1-9c47-4a05-b8e3-51d0c7a29e64"
            }
            """;

        var plan = EnrollmentPlan.Describe(Entry(), Existing, null, false);
        var entry = JsonNode.Parse(plan.LaunchConfiguration!)!["mcpServers"]!["parley"]!;

        Assert.Equal("""{"command":"parley-mcp"}""", entry.ToJsonString());
        Assert.Contains(plan.Notes, n => n.Contains("PARLEY_OWNS", StringComparison.Ordinal));
    }

    [Fact]
    public void An_entry_that_is_only_our_command_is_not_a_stranger_either()
    {
        const string Existing = """
            { "mcpServers": { "parley": { "command": "parley-mcp" } } }
            """;

        var plan = EnrollmentPlan.Describe(Entry(), Existing, null, false);

        // Only the identity is added: the entry was already the one this writes.
        var root = JsonNode.Parse(plan.LaunchConfiguration!)!.AsObject();

        Assert.True(root.ContainsKey(LaunchConfiguration.IdentityMember));
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""{ "command": "parley-mcp" }"""), root["mcpServers"]!["parley"]));
    }

    [Fact]
    public void A_stranger_under_a_key_we_would_never_write_is_none_of_our_business()
    {
        const string Existing = """
            {
              "mcpServers": {
                "parley-Alpha": { "command": "some-other-thing" },
                "parleyx": { "command": "some-other-thing" }
              }
            }
            """;

        var plan = EnrollmentPlan.Describe(Entry(), Existing, null, false);
        var servers = (JsonObject)JsonNode.Parse(plan.LaunchConfiguration!)!["mcpServers"]!;

        Assert.Equal(3, servers.Count);
        Assert.Equal("some-other-thing", servers["parley-Alpha"]!["command"]!.GetValue<string>());
    }
}
