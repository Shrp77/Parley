using Parley.Configuration;
using Parley.Setup;
using System.Text.Json.Nodes;
using System.Text.Json;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// That the contract document's example is the file this actually writes.
/// </summary>
/// <remarks>
/// <para>
/// <c>docs/launch-configuration.md</c> shows a launch configuration: the identity, the one plain entry, and a server
/// that is somebody else's. A contract nobody verifies is prose, and prose drifts, so this checks it.
/// </para>
/// <para>
/// The drift runs both ways. A variable added to the writer and not
/// to the document leaves the document lying to whoever reads it before hand-editing a file; a
/// variable shown and never written sends somebody looking for something that was never there.
/// </para>
/// </remarks>
[Integration]
public sealed class LaunchContractTests
{
    private static readonly string Contract = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..",
        "docs", "launch-configuration.md"));

    /// <summary>The first fenced JSON block in the contract, as the document shows it.</summary>
    /// <remarks>
    /// Comments are skipped rather than stripped by hand: the block is annotated, which is what makes
    /// it worth reading, and a parser that admits them is one line where a stripper is a second
    /// implementation of JSON.
    /// </remarks>
    private static JsonObject Illustrated()
    {
        var text = File.ReadAllText(Contract).ReplaceLineEndings("\n");

        var open = text.IndexOf("```json", StringComparison.Ordinal);

        Assert.True(open >= 0, $"no fenced JSON in {Contract}");

        var from = text.IndexOf('\n', open) + 1;
        var to = text.IndexOf("```", from, StringComparison.Ordinal);

        return (JsonObject)JsonNode.Parse(
            text[from..to],
            documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            })!;
    }

    [Fact]
    public void The_illustrated_parley_entry_is_exactly_the_one_this_writes()
    {
        // The strongest of the checks and the least brittle: the entry a person reads this document to learn is the one
        // enrolment writes, member for member.
        var plan = EnrollmentPlan.Describe(
            new EnrollmentEntry("/src/inventory", "inventory", "Stock levels. Not pricing.", false) { Enroll = true },
            null,
            null,
            false);

        var written = JsonNode.Parse(plan.LaunchConfiguration!)!["mcpServers"]![LaunchConfiguration.EntryKey];
        var shown = Illustrated()["mcpServers"]![LaunchConfiguration.EntryKey];

        Assert.True(JsonNode.DeepEquals(written, shown), $"the contract shows {shown}, and this writes {written}");
    }

    [Fact]
    public void The_illustration_shows_a_server_this_does_not_own()
    {
        // The document has to keep showing a stranger, because "leaving N other server(s)" is a promise about somebody
        // else's configuration and an illustration with only our own entry never shows it being kept.
        var servers = (JsonObject)Illustrated()["mcpServers"]!;

        Assert.Contains(servers, pair => !string.Equals(pair.Key, LaunchConfiguration.EntryKey, StringComparison.Ordinal));
    }

    [Fact]
    public void The_illustration_shows_the_identity_and_no_membership()
    {
        // The file says which agent the repository is and nothing about where it runs or which projects it is in.
        var illustrated = Illustrated();

        Assert.True(illustrated.ContainsKey(LaunchConfiguration.IdentityMember));

        foreach (var (key, _) in (JsonObject)illustrated["mcpServers"]!)
        {
            Assert.Null(LaunchConfiguration.ProjectOfOldKey(key));
        }

        var text = illustrated.ToJsonString();

        Assert.DoesNotContain(LaunchConfiguration.OldAgentVariable, text, StringComparison.Ordinal);
        Assert.DoesNotContain(LaunchConfiguration.OldProjectVariable, text, StringComparison.Ordinal);
        Assert.DoesNotContain(EnrollmentPlan.BrokerVariable, text, StringComparison.Ordinal);
    }
}
