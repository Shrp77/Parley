using Parley.Setup;
using System.Text.Json.Nodes;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// Which agent a repository is, when it answers in several projects.
/// </summary>
/// <remarks>
/// <para>
/// Identity is the single thing this protocol makes unforgeable. Since the Agents registry (SPEC.md §4.1.2) an agent has
/// one name on a machine, held in that machine's registry, and every project it is in sees that name; the repository's
/// file says only which agent it is. So the ways one can be attributed to the wrong agent are a second name slipped in
/// while including it somewhere, and a name read out of a file somebody else wrote.
/// </para>
/// </remarks>
[Integration]
public sealed class ProbeSeventeenTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "parley-probe17-" + Path.GetRandomFileName());

    public ProbeSeventeenTests()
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

    private string Workspace => Path.Combine(_root, "orders");

    private string LaunchFile => Path.Combine(Workspace, ".mcp.json");

    private string Registry => Path.Combine(_root, "node.json");

    private Task<Enrolment.Outcome> EnrolAsync(string project, string agent) =>
        Enrolment.AddAsync(
            new EnrollmentEntry(Workspace, agent, "Carts and totals.", Unattended: false)
            {
                Enroll = true,
            },
            project,
            Registry,
            Path.Combine(Workspace, "CLAUDE.md"),
            TestContext.Current.CancellationToken);

    [Fact]
    public async Task Two_projects_see_one_name_for_one_repository()
    {
        // The registry holds one name per agent, so including it in a second project gives it no second name.
        await EnrolAsync("alpha", "orders");
        await EnrolAsync("beta", "orders");

        var agents = (JsonObject)JsonNode.Parse(
            await File.ReadAllTextAsync(Registry, TestContext.Current.CancellationToken))!["agents"]!;
        var agent = Assert.Single(agents).Value!;

        Assert.Equal("orders", agent["name"]!.GetValue<string>());
        Assert.Equal(["alpha", "beta"], ((JsonObject)agent["projects"]!).Select(pair => pair.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Re_enrolling_under_a_different_name_is_refused_and_names_the_name_it_has()
    {
        // An agent's name *is* its identity. Re-enrolling once renamed it quietly; since 034 an agent has one name on a
        // machine and a rename is its own act, so enrolling it under another is refused before anything is written, and
        // the refusal says what it is called.
        await EnrolAsync("alpha", "orders");

        var before = await File.ReadAllTextAsync(LaunchFile, TestContext.Current.CancellationToken);

        var refused = await Assert.ThrowsAsync<InvalidDataException>(() => EnrolAsync("beta", "sales"));

        Assert.Contains("'orders'", refused.Message, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllTextAsync(LaunchFile, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_name_in_a_file_somebody_else_wrote_is_never_taken()
    {
        // The merge reads the existing file to decide what to write. A name in it is a file from before the registry, and
        // taking it would let whoever wrote the file choose what this agent is called on this machine.
        await File.WriteAllTextAsync(
            LaunchFile,
            """
            { "mcpServers": { "parley": { "command": "parley-mcp", "env": {
                "PARLEY_AGENT": "somebody-else", "PARLEY_OWNS": "Something else entirely." } } } }
            """,
            TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidDataException>(() => EnrolAsync("alpha", "orders"));

        Assert.False(File.Exists(Registry), "a refused enrolment wrote the registry");
    }
}
