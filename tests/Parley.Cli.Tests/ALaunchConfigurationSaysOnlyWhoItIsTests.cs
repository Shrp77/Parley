using Parley.Configuration;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// A repository's <c>.mcp.json</c> says which agent it is and nothing else, and an old one is recognised (SPEC.md §4.1.2).
/// </summary>
[Unit]
public sealed class ALaunchConfigurationSaysOnlyWhoItIsTests : IDisposable
{
    private const string Identity = "7f3a1c92-0b4d-4e88-9a15-2c6e0d3b5471";

    private readonly string _root = Directory.CreateTempSubdirectory("parley-launch-").FullName;

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Folder(string name, string? launch = null, bool repository = false)
    {
        var folder = Path.Combine(_root, name);

        Directory.CreateDirectory(folder);

        if (repository)
        {
            Directory.CreateDirectory(Path.Combine(folder, ".git"));
        }

        if (launch is not null)
        {
            File.WriteAllText(Path.Combine(folder, LaunchConfiguration.FileName), launch);
        }

        return folder;
    }

    [Fact]
    public void A_new_file_gives_its_identity_and_is_not_old()
    {
        var folder = Folder("infra", $$"""{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "parleyAgentId": "{{Identity}}" }""");

        Assert.True(LaunchConfiguration.TryRead(folder, out var configuration, out var problem), problem);
        Assert.Equal(Identity, configuration.Identity.ToString());
        Assert.False(configuration.IsOld);
    }

    [Theory]
    [InlineData("""{ "parley-acme": { "command": "parley-mcp" } }""")]
    [InlineData("""{ "parley": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "infra" } } }""")]
    [InlineData("""{ "parley": { "command": "parley-mcp", "env": { "PARLEY_PROJECT": "acme" } } }""")]
    public void A_file_that_names_a_project_or_a_name_is_old(string servers)
    {
        var folder = Folder("infra", $$"""{ "mcpServers": {{servers}}, "parleyAgentId": "{{Identity}}" }""");

        Assert.True(LaunchConfiguration.TryRead(folder, out var configuration, out var problem), problem);
        Assert.True(configuration.IsOld);
    }

    [Theory]
    [InlineData("""{ "other": { "command": "node", "env": { "PARLEY_AGENT": "infra" } } }""")]
    [InlineData("""{ "parley": { "command": "parley-mcp", "env": { "PARLEY_WORKSPACE": "C:/src/infra" } } }""")]
    public void Another_tool_s_entry_or_a_person_s_own_setting_is_not_old(string servers)
    {
        var folder = Folder("infra", $$"""{ "mcpServers": {{servers}} }""");

        Assert.True(LaunchConfiguration.TryRead(folder, out var configuration, out var problem), problem);
        Assert.False(configuration.IsOld);
    }

    [Fact]
    public void A_process_started_in_a_subfolder_of_a_repository_finds_the_repository_s_file()
    {
        var repository = Folder("infra", "{}", repository: true);
        var inside = Path.Combine(repository, "src", "deep");

        Directory.CreateDirectory(inside);

        Assert.Equal(repository, LaunchConfiguration.Find(inside));
    }

    [Fact]
    public void Outside_a_repository_a_parent_s_file_is_not_taken()
    {
        Folder("loose", "{}");
        var inside = Path.Combine(_root, "loose", "child");

        Directory.CreateDirectory(inside);

        Assert.Null(LaunchConfiguration.Find(inside));
    }

    [Fact]
    public void The_walk_stops_at_the_repository_and_takes_nothing_above_it()
    {
        Folder("outer", "{}");
        var repository = Path.Combine(_root, "outer", "inner");

        Directory.CreateDirectory(Path.Combine(repository, ".git"));

        Assert.Null(LaunchConfiguration.Find(repository));
    }
}
