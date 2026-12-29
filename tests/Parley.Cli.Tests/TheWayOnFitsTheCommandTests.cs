using Parley.Configuration;
using Parley.Core;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// A project this machine does not describe is refused with a way on the command can take: <c>--broker</c> only for the
/// commands that join a project by address (review, lens 3, round 2, PR #122).
/// </summary>
/// <remarks>
/// Every command shared one refusal that said "add --broker", so <c>files</c> and <c>registry</c>, which connect to an
/// address and join nothing, sent a person who had already given one round in a loop. The brokers named are a dead
/// loopback port; nothing is reached.
/// </remarks>
[Integration]
public sealed class TheWayOnFitsTheCommandTests : IDisposable
{
    private const string Dead = "http://127.0.0.1:1";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-way-on-" + Path.GetRandomFileName());

    public TheWayOnFitsTheCommandTests() => Directory.CreateDirectory(_root);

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

    /// <summary>This machine: a root naming no project, and a registry beside it.</summary>
    private (string, string)[] Here =>
    [
        (ProjectManifest.PathVariable, _root),
        (NodeCatalogue.PathVariable, Path.Combine(_root, NodeCatalogue.DefaultFileName)),
    ];

    private string Run(params string[] arguments)
    {
        var (_, output, error) = ToolProcess.RunFully(Here, arguments);

        return output + error;
    }

    [Theory]
    [InlineData("registry")]
    [InlineData("files", "list")]
    public void A_client_given_an_address_and_a_project_it_lacks_is_told_to_leave_out_the_project(params string[] verb)
    {
        var said = Run([.. verb, "--project", "beta", "--broker", Dead]);

        Assert.Contains("No project named 'beta'", said, StringComparison.Ordinal);
        Assert.Contains("leave out --project", said, StringComparison.Ordinal);
        Assert.DoesNotContain("add --broker", said, StringComparison.Ordinal);
    }

    [Fact]
    public void A_client_given_only_a_project_it_lacks_is_not_sent_to_an_address()
    {
        var said = Run("registry", "--project", "beta");

        Assert.Contains("No project named 'beta'", said, StringComparison.Ordinal);
        Assert.DoesNotContain("--broker", said, StringComparison.Ordinal);
    }

    [Fact]
    public void Up_given_only_a_project_it_lacks_is_told_to_add_the_address()
    {
        var said = Run("up", "--project", "beta");

        Assert.Contains("No project named 'beta'", said, StringComparison.Ordinal);
        Assert.Contains(ProjectResolution.UpByAddress, said, StringComparison.Ordinal);

        // It does not look at the connections, so connecting is no way on (review of PR #185).
        Assert.DoesNotContain("parley connect", said, StringComparison.Ordinal);
    }

    [Fact]
    public void Up_given_a_name_that_cannot_be_a_project_and_an_address_is_told_so()
    {
        var said = Run("up", "--project", "Bad Name", "--broker", Dead);

        Assert.Contains("'Bad Name' is not a project name", said, StringComparison.Ordinal);
        Assert.DoesNotContain(ProjectResolution.UpByAddress, said, StringComparison.Ordinal);
    }

    [Fact]
    public void Up_given_a_project_it_lacks_and_its_address_runs_that_loop()
    {
        // The 034 plan, Phase 8: --project or an address runs the one loop it names.
        var said = Run("up", "--project", "beta", "--broker", Dead);

        Assert.DoesNotContain("No project named", said, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Up_given_its_project_by_the_terminals_variable_and_its_address_runs_that_loop(bool projectsOfItsOwn)
    {
        // PARLEY_PROJECT narrows `up` as --project does (plan, Phase 8); refused, it told a person who had given the
        // address to add one (review, round 3). With no project of its own a machine ignored the variable instead.
        if (projectsOfItsOwn)
        {
            ProjectManifest.Write(_root, [new ProjectSettings(ProjectName.Create("alpha"), Path.Combine(_root, "alpha.db"), Dead, null)]);
        }

        var (_, output, error) = ToolProcess.RunFully(
            [.. Here, (EnrollmentPlan.ProjectVariable, "beta")], "up", "--broker", Dead);
        var said = output + error;

        // Neither refusal: the variable's own ("PARLEY_PROJECT is 'beta'") nor a project named.
        Assert.DoesNotContain("PARLEY_PROJECT is 'beta'", said, StringComparison.Ordinal);
        Assert.DoesNotContain("No project named", said, StringComparison.Ordinal);
        Assert.DoesNotContain(ProjectResolution.UpByAddress, said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Enrolling_into_a_project_it_lacks_is_told_to_add_the_address_with_projects_of_its_own_or_none()
    {
        var checkout = Directory.CreateDirectory(Path.Combine(_root, "checkouts", "orders")).FullName;

        Directory.CreateDirectory(Path.Combine(checkout, ".git"));

        foreach (var projects in new IReadOnlyList<ProjectSettings>[]
                 {
                     [],
                     [new(ProjectName.Create("alpha"), Path.Combine(_root, "alpha.db"), Dead, null)],
                 })
        {
            var error = new StringWriter();

            var code = await EnrollCommand.RunAsync(
                [checkout, "--into", "beta"],
                selectAll: null,
                new Resolved(Path.Combine(_root, NodeCatalogue.DefaultFileName), ValueSource.Argument),
                new StringWriter(),
                error,
                TestContext.Current.CancellationToken,
                projects);

            Assert.Equal(78, code);
            Assert.Contains("No project named 'beta'", error.ToString(), StringComparison.Ordinal);
            Assert.Contains(ProjectResolution.ByAddress, error.ToString(), StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(checkout, LaunchConfiguration.FileName)), "a refused --into wrote the repository");
        }
    }
}
