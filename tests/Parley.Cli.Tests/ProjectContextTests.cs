using Parley.Core;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// Which project a command's context chooses, and which projects this machine includes the repository it runs in.
/// </summary>
/// <remarks>
/// <para>
/// A command acts on the project <c>--project</c> names, then the terminal's <c>PARLEY_PROJECT</c>, then
/// the repository it runs in when that names exactly one project this machine describes, then the only project; otherwise
/// it refuses. A saved "current project" was offered and declined, because chosen in one window it would quietly apply to
/// a purge in another.
/// </para>
/// <para>
/// The choice is a pure function and is held to each rung here; the repository is read from real files, because what
/// counts as the repository — the nearest <c>.git</c>, and never a launch configuration above it — is the part a
/// reasoned version would get wrong.
/// </para>
/// </remarks>
[Integration]
public sealed class ProjectContextTests : IDisposable
{
    private static readonly IReadOnlyList<ProjectSettings> Two = [Project("alpha"), Project("beta")];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-context-" + Guid.NewGuid().ToString("N"));

    public ProjectContextTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    private static ProjectSettings Project(string name) =>
        new(ProjectName.Create(name), $"C:/stores/{name}.db", "http://127.0.0.1:1", null);

    private static (bool Chosen, string? Name, string? Source, string? Problem) Select(
        string? named, string? variable, string[] repository, IReadOnlyList<ProjectSettings> projects)
    {
        var chosen = ProjectResolution.TrySelect(named, variable, repository, projects, out var project, out var source, out var problem);

        return (chosen, project?.Name.Value, source, problem);
    }

    [Fact]
    public void The_flag_wins_over_the_terminal_and_the_repository()
    {
        var (chosen, name, source, _) = Select("beta", "alpha", ["alpha"], Two);

        Assert.True(chosen);
        Assert.Equal("beta", name);
        Assert.Equal("named with --project", source);
    }

    [Fact]
    public void The_terminal_wins_over_the_repository()
    {
        var (chosen, name, source, _) = Select(null, "beta", ["alpha"], Two);

        Assert.True(chosen);
        Assert.Equal("beta", name);
        Assert.Equal("from PARLEY_PROJECT", source);
    }

    [Fact]
    public void A_terminal_naming_a_project_this_machine_does_not_describe_is_refused_and_says_how_to_clear_it()
    {
        // Somebody set it, so passing over it would act somewhere they did not choose.
        var (chosen, name, _, problem) = Select(null, "gamma", ["alpha"], Two);

        Assert.False(chosen);
        Assert.Null(name);
        Assert.Contains("gamma", problem, StringComparison.Ordinal);
        Assert.Contains("parley use --clear", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void The_repository_chooses_on_a_machine_naming_several()
    {
        var (chosen, name, source, _) = Select(null, null, ["beta"], Two);

        Assert.True(chosen);
        Assert.Equal("beta", name);
        Assert.Equal("this repository's project on this machine", source);
    }

    [Fact]
    public void A_repository_naming_two_projects_this_machine_describes_is_refused()
    {
        var (chosen, _, _, problem) = Select(null, null, ["alpha", "beta"], Two);

        Assert.False(chosen);
        Assert.Contains("alpha", problem, StringComparison.Ordinal);
        Assert.Contains("beta", problem, StringComparison.Ordinal);
        Assert.Contains("--project", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_repository_naming_only_projects_that_live_elsewhere_falls_through_to_the_only_project()
    {
        // A machine with one project must keep resolving as it did; the command says which it took.
        var (chosen, name, source, _) = Select(null, null, ["gamma"], [Project("alpha")]);

        Assert.True(chosen);
        Assert.Equal("alpha", name);
        Assert.Equal("the only project on this machine", source);
    }

    [Fact]
    public void Nothing_choosing_between_several_is_refused_and_offers_a_terminal_project()
    {
        var (chosen, _, _, problem) = Select(null, null, [], Two);

        Assert.False(chosen);
        Assert.Contains("none was named", problem, StringComparison.Ordinal);
        Assert.Contains("parley use <name>", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_machine_with_no_projects_needs_none_whatever_the_repository_says()
    {
        var (chosen, name, source, problem) = Select(null, null, ["gamma"], []);

        Assert.True(chosen);
        Assert.Null(name);
        Assert.Null(source);
        Assert.Null(problem);
    }

    private const string Identity = "3f2b86d1-9c47-4a05-b8e3-51d0c7a29e64";

    private const string Enrolled =
        """{ "parleyAgentId": "3f2b86d1-9c47-4a05-b8e3-51d0c7a29e64", "mcpServers": { "parley": { "command": "parley-mcp" } } }""";

    private string RegistryFile => Path.Combine(_root, "node.json");

    private string Repository(string name, string? launch)
    {
        var repository = Path.Combine(_root, name);

        Directory.CreateDirectory(Path.Combine(repository, ".git"));

        if (launch is not null)
        {
            File.WriteAllText(Path.Combine(repository, ".mcp.json"), launch);
        }

        return repository;
    }

    /// <summary>Writes this machine's registry with the one agent in the given projects, enrolled from a folder.</summary>
    private void Registry(string workspace, params string[] projects)
    {
        var included = string.Join(", ", projects.Select(project => $"\"{project}\": {{}}"));

        File.WriteAllText(
            RegistryFile,
            $$"""
            { "agents": { "{{Identity}}": {
                "name": "orders", "command": "claude", "workspace": "{{workspace.Replace((char)92, '/')}}",
                "projects": { {{included}} } } } }
            """);
    }

    [Fact]
    public void A_repository_is_read_from_a_folder_deep_inside_it()
    {
        var repository = Repository("orders", Enrolled);

        Registry(repository, "alpha");

        var deep = Path.Combine(repository, "src", "deep");

        Directory.CreateDirectory(deep);

        Assert.Equal(new[] { "alpha" }, RepositoryProjects.Read(deep, RegistryFile));
    }

    [Fact]
    public void A_launch_configuration_above_the_repository_is_never_read()
    {
        // The home directory, or a checkout this repository sits inside, must not choose a project for it.
        var outer = Path.Combine(_root, "outer");

        Directory.CreateDirectory(Path.Combine(outer, "inner", ".git"));
        File.WriteAllText(Path.Combine(outer, ".mcp.json"), Enrolled);
        Registry(outer, "beta");

        Assert.Empty(RepositoryProjects.Read(Path.Combine(outer, "inner"), RegistryFile));
    }

    [Fact]
    public void A_repository_in_two_projects_on_this_machine_names_both()
    {
        var repository = Repository("both", Enrolled);

        Registry(repository, "beta", "alpha");

        Assert.Equal(new[] { "alpha", "beta" }, RepositoryProjects.Read(repository, RegistryFile));
    }

    [Fact]
    public void A_file_naming_projects_names_none_of_them()
    {
        // The repository says only which agent it is (SPEC.md §4.1.2), so a project in its file chooses nothing: a commit
        // cannot decide what a command acts on.
        var repository = Repository(
            "old",
            """{ "mcpServers": { "parley-alpha": { "env": { "PARLEY_AGENT": "orders", "PARLEY_PROJECT": "alpha" } } } }""");

        Assert.Empty(RepositoryProjects.Read(repository, RegistryFile));
    }

    [Fact]
    public void A_copy_of_an_enrolled_repository_names_nothing()
    {
        // The registry holds the identity at another folder, so this checkout is not the agent enrolled here.
        var enrolled = Repository("orders", Enrolled);
        var copy = Repository("copy", Enrolled);

        Registry(enrolled, "alpha");

        Assert.Empty(RepositoryProjects.Read(copy, RegistryFile));
    }

    [Fact]
    public void A_repository_this_machine_has_not_enrolled_names_nothing()
    {
        Assert.Empty(RepositoryProjects.Read(Repository("orders", Enrolled), RegistryFile));
    }

    [Fact]
    public void A_launch_configuration_that_does_not_parse_names_nothing()
    {
        // A broken file in the working directory must not stop every command from running.
        var repository = Repository("broken", "{ not json");

        Registry(repository, "alpha");

        Assert.Empty(RepositoryProjects.Read(repository, RegistryFile));
    }

    [Fact]
    public void A_launch_configuration_larger_than_the_json_bound_is_not_read()
    {
        // Without the bound every command typed in a repository read its .mcp.json whole, however large an agent made it,
        // and a valid one past the bound still chose the project (review, lens 3 round 36).
        var small = Repository("small", Enrolled);

        Registry(small, "beta");

        // The same file within the bound names the project, so what is refused below is only the size. A little over
        // 1 MiB of spaces, in this test's own temp folder, which Dispose deletes.
        Assert.Equal(new[] { "beta" }, RepositoryProjects.Read(small, RegistryFile));

        var large = Repository("large", Enrolled + new string(' ', Parley.Configuration.StrictJson.MostBytes));

        Registry(large, "beta");

        Assert.True(new FileInfo(Path.Combine(large, ".mcp.json")).Length > Parley.Configuration.StrictJson.MostBytes);
        Assert.Empty(RepositoryProjects.Read(large, RegistryFile));
    }
}
