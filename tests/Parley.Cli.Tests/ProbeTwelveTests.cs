using Parley.Configuration;
using Parley.Core;
using Parley.Setup;
using System.Text.Json.Nodes;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// What a person can put into the values this tooling writes into somebody's repository.
/// </summary>
/// <remarks>
/// <para>
/// Every path here edits a file inside a checkout, and three of the values written into it come from
/// outside: the project name, the workspace path, and the <c>owns</c> line. The launch configuration
/// is not only JSON — <c>${VAR:-default}</c> is expanded by the client that reads it, so a value that
/// is safe as JSON can still be unsafe as configuration.
/// </para>
/// <para>
/// The other half is what this tooling prints. A refusal quotes a catalogue's path and a role taken
/// from a file, and refusals are read in terminals, so a value able to move the cursor can imitate the
/// lines around it. This repository has fixed that shape twice before — in the transcript's
/// column-zero rule and in the destroy dialog quoting a manifest raw.
/// </para>
/// </remarks>
[Integration]
public sealed class ProbeTwelveTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "parley-probe12-" + Path.GetRandomFileName());

    public ProbeTwelveTests() => Directory.CreateDirectory(_root);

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

    private static EnrollmentEntry Entry(string workspace, string owns = "Carts and totals.") =>
        new(workspace, "orders", owns, Unattended: false) { Enroll = true };

    [Theory]
    [InlineData("/src/orders}")]
    [InlineData("/src/or}ders")]
    [InlineData("/src/orders}\"")]
    [InlineData("/src/${OTHER}")]
    public void A_workspace_that_could_close_an_expansion_is_never_written_into_the_repository(string workspace)
    {
        // **JSON-safe is not configuration-safe.** A client expands `${VAR:-default}` in this file, and a path holding `}`
        // would close such an expansion early. Since the Agents registry (SPEC.md §4.1.2) the workspace is this machine's
        // to record and is not written here at all, so no path can reach the file's expansions.
        var plan = EnrollmentPlan.Describe(Entry(workspace), null, null, false);

        var entry = (JsonObject)JsonNode.Parse(plan.LaunchConfiguration!)!["mcpServers"]![LaunchConfiguration.EntryKey]!;

        Assert.False(entry.ContainsKey("env"), $"the entry carries an environment: {entry}");
        Assert.DoesNotContain(workspace.Replace('\\', '/'), plan.LaunchConfiguration!, StringComparison.Ordinal);
    }

    [Fact]
    public void A_project_name_from_a_hand_edited_manifest_cannot_shape_the_key()
    {
        // The key is built from a project name. If a hand edit could carry a name the grammar refuses,
        // that name would reach a JSON key — and a key is one of the few places JSON escaping is not
        // the whole story, because the client uses it to namespace tool names.
        //
        // **A project's name is its *directory entry***, not a string somebody types into a field,
        // so a hand edit has to create a folder — and a folder cannot hold a
        // quote on Windows or a separator anywhere, which removes most of the attack before the reader
        // sees it. What is left is a name the grammar refuses but a filesystem allows.
        foreach (var hostile in new[] { "alpha two", "ALPHA", "9lives", "-leading", "a.b", "évil" })
        {
            var folder = Path.Combine(_root, ProjectFolder.ProjectsDirectoryName, hostile);

            Directory.CreateDirectory(folder);

            File.WriteAllText(
                Path.Combine(folder, ProjectFolder.ConfigurationFileName),
                """{ "endpoint": "http://127.0.0.1:51707" }""");
        }

        var read = ProjectManifest.TryRead(_root, out var projects, out var problem);

        // Either refused outright, or read as something the grammar accepts. What must not happen is a
        // project whose name is not a project name.
        Assert.True(
            !read || projects.All(p => ProjectName.IsValid(p.Name.Value)),
            $"a folder yielded a name the grammar refuses (problem: {problem})");

        // And the refusal names them rather than passing over them: a folder somebody
        // made in the one directory whose contents are the answer is somebody's mistake, and silence
        // there is how a project goes missing.
        Assert.True(projects.Count == 0 && problem is { Length: > 0 }, "a folder named something the grammar refuses was read as a project, or passed over in silence");
        Assert.Contains("not a project name", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_old_key_a_project_name_makes_is_read_back_as_that_project()
    {
        // The round trip, as a property rather than a case list: whatever project an old file's key was built from, the
        // move must read the same project back out of it, or it loses a membership.
        foreach (var name in new[] { "a", "alpha", "alpha-two", "parley", "a1", "z9-x" })
        {
            Assert.Equal(name, LaunchConfiguration.ProjectOfOldKey(LaunchConfiguration.OldEntryPrefix + name));
        }
    }

    [Theory]
    [InlineData("[2J")]
    [InlineData("a\rb")]
    [InlineData("a\nb")]
    [InlineData("‮")]
    public void A_refusal_quoting_a_catalogue_carries_no_control_characters(string mischief)
    {
        // A refusal quotes the path a catalogue records and the one this run was offered — both read out
        // of a file, and refusals are read in terminals. This repository has fixed this shape twice: the
        // transcript's column-zero rule, and the destroy dialog quoting a manifest's endpoint raw.
        //
        // The sentence this probes is the copied-repository refusal; the values are read from a file
        // and printed in a terminal, which is what this probe asks about.
        var refusal = Catalogues.Copied($"/tmp/orders{mischief}", $"/tmp/copy{mischief}");

        foreach (var character in refusal)
        {
            Assert.False(
                char.IsControl(character) && character != '\n',
                $"a refusal carried U+{(int)character:X4}: {refusal}");
        }

        Assert.DoesNotContain('‮', refusal);
    }

    [Fact]
    public void An_owns_line_that_could_break_its_roster_row_is_still_refused_per_entry()
    {
        // Not new, and worth one assertion here because this feature multiplied the number of
        // entries an `owns` line can be written into: what was one line per repository is now one
        // per project. A rule applied to the first entry and not to the rest is the shape this
        // probe exists to catch.
        //
        // **It drives the character rule, not a length.** 500 characters is perfectly legal, and a
        // probe asserting a length would pass against nothing, which is worse than none because a
        // green probe reads as a checked rule.
        var problems = EnrollmentPlan.Validate(
            [Entry("/src/orders", "Carts." + (char)0x2028 + "No tax.")],
            _ => true);

        Assert.NotEmpty(problems);

        // And the length half really is gone, which is the other half of the same statement.
        Assert.Empty(EnrollmentPlan.Validate([Entry("/src/orders", new string('x', 500))], _ => true));
    }
}
