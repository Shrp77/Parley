using Parley.Configuration;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// That the illustrations of a launch configuration agree with each other and with the writer.
/// </summary>
/// <remarks>
/// <para>
/// Every illustration a person is shown must carry the one-entry shape (SPEC.md §4.1.2): an identity and a plain
/// <c>parley</c> entry, naming no agent, project or address. A rule satisfied by hand across several files is a rule
/// that holds until somebody edits one.
/// </para>
/// <para>
/// <b>An illustration showing a name or a project teaches the shape the tools now refuse.</b> A person who hand-wrote
/// it would have an adapter that says the file needs the move, and an enrolment that will not write over it.
/// </para>
/// </remarks>
[Integration]
public sealed class IllustrationsAgreeTests
{
    private static readonly string Root =
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    /// <summary>The illustrations a person is shown.</summary>
    /// <remarks>
    /// The adapter's own header left this list with feature 034's T021, and the contract document and the console's
    /// registration panel moved with the enrolment writer (T031, T035). <c>docs/configuration.md</c> and the plugin's
    /// <c>commands/setup.md</c> join it when the documentation and the plugin are brought to the registry (T058, T060).
    /// </remarks>
    public static TheoryData<string> Illustrations =>
    [
        Path.Combine("docs", "launch-configuration.md"),
        Path.Combine("src", "Parley.Web", "Pages", "Projects", "Register.cshtml"),
    ];

    private static string Read(string relative)
    {
        var path = Path.Combine(Root, relative);

        Assert.True(File.Exists(path), $"{relative} is not there; FR-014's list has moved");

        return File.ReadAllText(path).ReplaceLineEndings("\n");
    }

    [Theory]
    [MemberData(nameof(Illustrations))]
    public void Each_shows_the_one_entry_shape(string relative)
    {
        var text = Read(relative);

        Assert.Contains($"\"{LaunchConfiguration.EntryKey}\"", text, StringComparison.Ordinal);
        Assert.Contains(EnrollmentPlan.AdapterCommand, text, StringComparison.Ordinal);
        Assert.Contains(LaunchConfiguration.IdentityMember, text, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Illustrations))]
    public void None_shows_a_name_or_a_project_in_an_entry(string relative)
    {
        // The half that decides which deployment an agent joins and what it is called. Both are this machine's to say,
        // so an illustration that put either in the file would teach a person to write what the adapter refuses.
        // The adapter's command shares the old prefix, and is the one quoted value here that may.
        var text = Read(relative).Replace($"\"{EnrollmentPlan.AdapterCommand}\"", string.Empty, StringComparison.Ordinal);

        Assert.DoesNotContain($"\"{LaunchConfiguration.OldAgentVariable}\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain($"\"{LaunchConfiguration.OldProjectVariable}\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain($"\"{LaunchConfiguration.OldEntryPrefix}", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_writer_still_writes_what_they_illustrate()
    {
        // The control, and the thing that makes the two above more than a spell-check: the shape is asserted against
        // what `Describe` actually emits, so an illustration cannot agree with the others and all be wrong together.
        var plan = EnrollmentPlan.Describe(
            new EnrollmentEntry("/src/orders", "orders", "Carts and totals.", Unattended: false)
            {
                Enroll = true,
            },
            null,
            null,
            false);

        Assert.Contains($"\"{LaunchConfiguration.EntryKey}\"", plan.LaunchConfiguration!, StringComparison.Ordinal);
        Assert.Contains(LaunchConfiguration.IdentityMember, plan.LaunchConfiguration!, StringComparison.Ordinal);
        Assert.DoesNotContain(LaunchConfiguration.OldAgentVariable, plan.LaunchConfiguration!, StringComparison.Ordinal);
        Assert.DoesNotContain(LaunchConfiguration.OldProjectVariable, plan.LaunchConfiguration!, StringComparison.Ordinal);
        Assert.DoesNotContain(EnrollmentPlan.BrokerVariable, plan.LaunchConfiguration!, StringComparison.Ordinal);
    }
}
