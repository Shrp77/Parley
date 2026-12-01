using Parley.Configuration;
using Parley.Core;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// That <c>parley enroll</c> needs no project, and that the project it includes a checkout in is named, never guessed.
/// </summary>
/// <remarks>
/// <para>
/// <b>Enrolling names no project</b> (SPEC.md §4.1.2, the owner's decision of 2026-11-04): it puts a checkout in this
/// machine's Agents registry, and including it in a project is a separate act, <c>--into</c>. So a machine naming several
/// projects enrols with none named, where it used to refuse. What survives of the old rule is the half that still bites:
/// a project named for <c>--into</c> that this machine does not describe is refused, and <c>--project</c>, which says
/// what a command acts on, is refused for enrolling rather than read as the project to join.
/// </para>
/// <para>
/// Driven through the real binary rather than through <c>EnrollCommand</c>, because the refusals are in the entry point
/// and an in-process call never reaches them. That is the same reason <c>FilesCommand.OwnOptions</c> is tested this way:
/// half of <c>parley files</c> was unreachable from a shell while every in-process test passed.
/// </para>
/// </remarks>
[Integration]
public sealed class EnrolNeedsNoProjectTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "parley-enrol-project-" + Guid.NewGuid().ToString("N"));

    public EnrolNeedsNoProjectTests()
    {
        Directory.CreateDirectory(_directory);
        Directory.CreateDirectory(Checkouts);

        // A directory is a repository when git says so, which is what the scan filters on. The marker is enough:
        // nothing here runs git, and a scan that shelled out would be a scan that needs git on the machine.
        Directory.CreateDirectory(Path.Combine(Checkouts, "orders"));
        Directory.CreateDirectory(Path.Combine(Checkouts, "orders", ".git"));

        ProjectManifest.Write(
            Root,
            [
                new ProjectSettings(
                    ProjectName.Create("alpha"), Path.Combine(_directory, "a.db"), "http://127.0.0.1:2", null),
                new ProjectSettings(
                    ProjectName.Create("beta"), Path.Combine(_directory, "b.db"), "http://127.0.0.1:3", null),
            ]);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort.
        }
    }

    // **The root rather than the manifest file.** `--config` and PARLEY_CONFIG name the directory
    // this machine keeps its Parley files in; the projects are the folders under it.
    private string Root => _directory;

    private string Checkouts => Path.Combine(_directory, "checkouts");

    [Fact]
    public void Enrolling_on_a_machine_naming_several_projects_needs_none_named()
    {
        // `--none` ticks nothing, so this configures nothing and still has to get past any project selection: what says
        // none was demanded is that the command was reached and had nothing to do.
        var (code, _, error) = ToolProcess.RunFully(
            [(ProjectManifest.PathVariable, Root)], "enroll", Checkouts, "--none");

        Assert.Equal(78, code);
        Assert.DoesNotContain("alpha, beta", error, StringComparison.Ordinal);
        Assert.Contains("Nothing was configured", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_project_to_include_in_that_this_machine_does_not_describe_is_refused()
    {
        // Never exempt from being told a name that is wrong: a misspelling answered by silence is how somebody includes
        // an agent in a deployment they did not mean.
        var (code, error) = ToolProcess.Run(
            [(ProjectManifest.PathVariable, Root)],
            "enroll", Path.Combine(Checkouts, "orders"), "--into", "gamma");

        Assert.Equal(78, code);
        Assert.Contains("No project named 'gamma'", error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(Checkouts, "orders", ".mcp.json")), "a refused project still wrote the repository");
    }

    [Fact]
    public void The_project_a_command_acts_on_is_not_read_as_the_one_to_join()
    {
        // `--project` chooses what a command acts on; joining a project is `--into`. Reading one as the other would let a
        // terminal's PARLEY_PROJECT add agents to a project nobody named for this.
        var (code, error) = ToolProcess.Run(
            [(ProjectManifest.PathVariable, Root)],
            "--project", "alpha", "enroll", Checkouts, "--none");

        Assert.Equal(64, code);
        Assert.Contains("--into", error, StringComparison.Ordinal);
    }

    [Fact]
    public void An_option_only_enroll_takes_is_let_through_to_it_and_no_further()
    {
        // `--into` reaches `enroll`, which is what the in-process tests cannot show, and is refused on a verb without it.
        var (code, error) = ToolProcess.Run(
            [(ProjectManifest.PathVariable, Root)], "project", "list", "--into", "alpha");

        Assert.Equal(64, code);
        Assert.Contains("'--into' is not an option this command takes", error, StringComparison.Ordinal);
    }
}
