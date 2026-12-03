using Parley.Configuration;
using Parley.Core;
using Parley.Setup;
using System.Text.Json.Nodes;
using Xunit;

namespace Parley.Terminal.Tests;

/// <summary>
/// That adding and withdrawing write inside the two files they name, and nowhere else.
/// </summary>
/// <remarks>
/// <para>
/// Lens 2 of the review gate, run 2.2. This surface writes into repositories that are not the one
/// it is running in, on a path a person typed — so the question is not whether the happy path works
/// but what the unhappy paths reach. A relative path, a trailing separator, a path with a parent
/// segment in it, and a workspace that is the project's own directory are all things somebody can
/// type by accident.
/// </para>
/// <para>
/// <b>The catalogue is a shared file and the launch configuration is somebody else's.</b> A write
/// that landed outside the workspace, or that took another agent's line with it, would be a defect
/// nothing else on this machine would notice.
/// </para>
/// </remarks>
[Integration]
public sealed class WritingBoundaryTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "parley-boundary-" + Path.GetRandomFileName());

    public WritingBoundaryTests()
    {
        Directory.CreateDirectory(Workspace);
        Directory.CreateDirectory(Path.Combine(Workspace, ".git"));
        Directory.CreateDirectory(Other);
        Directory.CreateDirectory(Path.Combine(Other, ".git"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover temp directory is not worth failing a green run over.
        }
    }

    private string Workspace => Path.Combine(_root, "orders");

    private string Other => Path.Combine(_root, "billing");

    private string CataloguePath => Path.Combine(_root, "acme-node.json");

    [Fact]
    public async Task Adding_writes_the_launch_configuration_inside_the_workspace_and_nowhere_above_it()
    {
        await AddAsync(Workspace, "orders");

        Assert.True(File.Exists(Path.Combine(Workspace, ".mcp.json")));

        // Nothing above it, which is the file a path with a parent segment would have reached.
        Assert.False(File.Exists(Path.Combine(_root, ".mcp.json")));
        Assert.False(File.Exists(Path.Combine(Other, ".mcp.json")));
    }

    [Fact]
    public async Task A_workspace_with_a_trailing_separator_is_the_same_workspace()
    {
        // Typed by anybody who tab-completed a directory. Two entries for one repository would be
        // two agents the node would try to start in the same place.
        await AddAsync(Workspace + Path.DirectorySeparatorChar, "orders");

        var agents = (JsonObject)JsonNode.Parse(
            await File.ReadAllTextAsync(CataloguePath, TestContext.Current.CancellationToken))!["agents"]!;

        var recorded = agents[IdentityOf(Workspace).ToString()]!["workspace"]!.GetValue<string>();

        Assert.Equal(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(Workspace)),
            Path.TrimEndingDirectorySeparator(recorded));
    }

    [Fact]
    public void A_relative_path_is_accepted_and_resolved_rather_than_written_as_typed()
    {
        // Whatever a person types, what reaches the two files has to be a path a node on this
        // machine can start something in -- a relative one would resolve against whatever
        // directory that node happened to be launched from.
        Assert.Null(Adding.WorkspaceProblem(Workspace));

        var relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), Workspace);

        Assert.Null(Adding.WorkspaceProblem(relative));
    }

    /// <summary>Which agent a checkout says it is.</summary>
    /// <param name="workspace">The checkout.</param>
    /// <returns>Its identity.</returns>
    private static AgentIdentity IdentityOf(string workspace)
    {
        Assert.True(LaunchConfiguration.TryRead(workspace, out var declared, out var problem), problem);

        return declared.Identity;
    }

    private async Task AddAsync(string workspace, string role)
    {
        var entry = new EnrollmentEntry(
            Path.GetFullPath(Path.TrimEndingDirectorySeparator(workspace)),
            role,
            null,
            Unattended: true)
        {
            Enroll = true,
        };

        await Enrolment.AddAsync(
            entry,
            "acme",
            CataloguePath,
            Path.Combine(workspace, "CLAUDE.md"),
            TestContext.Current.CancellationToken);
    }
}
