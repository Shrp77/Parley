using Parley.Configuration;
using Parley.Core;
using Parley.Setup;
using System.Text.Json.Nodes;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// What one unattended start actually starts.
/// </summary>
/// <remarks>
/// <para>
/// Consent to run unattended is enforced as <i>one workspace, one
/// catalogue entry</i> — because a node starts an agent with the workspace as its working
/// directory, and two nodes doing that is two models editing one checkout.
/// </para>
/// <para>
/// <b>One start starts the agent in every project it is in.</b> The client the node launches reads the one
/// <c>parley</c> entry in that directory, and that one adapter serves each project this machine's registry includes the
/// agent in (SPEC.md §4.1.2). Consent is the machine's, given once when the agent is enrolled.
/// </para>
/// <para>
/// The tooling cannot change what a client loads. What it can do is not let this be discovered
/// afterwards: the person granting the consent is the only one in a position to weigh it, and the
/// facts are all in the file in front of them.
/// </para>
/// </remarks>
[Integration]
public sealed class ProbeThirtyFiveTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "parley-probe35-" + Path.GetRandomFileName());

    public ProbeThirtyFiveTests()
    {
        Directory.CreateDirectory(Workspace);
        Directory.CreateDirectory(Path.Combine(Workspace, ".git"));
    }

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

    private string Workspace => Path.Combine(_root, "shared");

    private string LaunchFile => Path.Combine(Workspace, ".mcp.json");

    // **A root, not the old manifest file.** Writing through a path ending in `projects.json`
    // creates a *directory* of that name and every read of it afterwards is refused — which is
    // why `ProjectManifest.Write` now refuses it too.
    private string ManifestPath => _root;

    /// <summary>The three projects, as a machine's manifest holds them.</summary>
    /// <remarks>
    /// Passed on every call, because the terminal passes it on every call. A probe that withheld it
    /// would be asking the code to know something its caller never told it, and the answer would say
    /// more about the probe than about the code.
    /// </remarks>
    private IReadOnlyList<ProjectSettings> Deployment()
    {
        var projects = new List<ProjectSettings>();

        foreach (var (name, port) in ((string, int)[])[("alpha", 7001), ("beta", 7002), ("gamma", 7003)])
        {
            projects.Add(new ProjectSettings(
                ProjectName.Create(name),
                Path.Combine(_root, $"{name}.db"),
                $"http://127.0.0.1:{port}",
                null));
        }

        ProjectManifest.Write(ManifestPath, projects);

        return projects;
    }

    /// <summary>This machine's one catalogue, which every project on it is started from (018).</summary>
    private string MachineCatalogue => Path.Combine(_root, "node.json");

    private Task<Enrolment.Outcome> EnrolAsync(string project, bool unattended)
    {
        // The three projects exist on disk before anything is enrolled into them.
        _ = Deployment();

        return Enrolment.AddAsync(
            new EnrollmentEntry(Workspace, "infra", "Pipelines and images. Not the product.", unattended)
            {
                Enroll = true,
            },
            project,
            MachineCatalogue,
            Path.Combine(Workspace, "CLAUDE.md"),
            TestContext.Current.CancellationToken,
            ManifestPath);
    }

    [Fact]
    public async Task An_attended_enrolment_beside_an_unattended_one_says_it_too()
    {
        // The other order, and the one that is easier to miss: the checkout was catalogued first and
        // what this enrolment adds is loaded by the same start. Nothing re-reads the catalogue
        // afterwards, so this is the only moment anybody could be told.
        //
        // **The sentence names the machine, not a project.** Consent is not per project, so a person
        // does not need to know which project to take it from. There is one catalogue per machine,
        // so the thing that already starts this checkout is the machine.
        await EnrolAsync("alpha", unattended: true);

        var outcome = await EnrolAsync("beta", unattended: false);

        Assert.Contains(
            outcome.Notes,
            note => note.Contains("this machine already starts", StringComparison.Ordinal)
                && note.Contains("nobody watching", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_only_project_there_is_said_nothing_about()
    {
        // The control. A repository that answers in one project has nothing to warn about, and a
        // note on every enrolment is a note nobody reads.
        var outcome = await EnrolAsync("alpha", unattended: true);

        Assert.DoesNotContain(
            outcome.Notes,
            note => note.Contains("also", StringComparison.OrdinalIgnoreCase)
                    && note.Contains("unattended", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Three_projects_are_one_entry_and_three_inclusions()
    {
        // The fact one process per checkout rests on (SPEC.md §4.1.2), asserted rather than assumed: one server in the
        // `.mcp.json` the client in that working directory reads, and the projects in this machine's registry.
        await EnrolAsync("alpha", unattended: false);
        await EnrolAsync("beta", unattended: false);
        await EnrolAsync("gamma", unattended: true);

        var servers = (JsonObject)JsonNode.Parse(
            await File.ReadAllTextAsync(LaunchFile, TestContext.Current.CancellationToken))!["mcpServers"]!;

        Assert.Equal(["parley"], servers.Select(pair => pair.Key));

        var agents = (JsonObject)JsonNode.Parse(
            await File.ReadAllTextAsync(MachineCatalogue, TestContext.Current.CancellationToken))!["agents"]!;

        Assert.Equal(
            ["alpha", "beta", "gamma"],
            ((JsonObject)Assert.Single(agents).Value!["projects"]!).Select(pair => pair.Key).Order(StringComparer.Ordinal));
    }
}
