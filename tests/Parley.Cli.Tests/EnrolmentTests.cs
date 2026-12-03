using Parley.Configuration;
using Parley.Core;
using Parley.Setup;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// That adding a repository to a project and withdrawing it are inverses, and that neither
/// touches anything it was not asked to.
/// </summary>
/// <remarks>
/// <para>
/// <c>Enrolment</c> exists so the terminal and <c>parley enroll apply</c> write the same two
/// files through the same code, and the failure it prevents is not a crash: it is two
/// writers that agree today and differ in six months, leaving a repository that is an agent
/// according to one of them.
/// </para>
/// <para>
/// <b>The probes here are the point.</b> Withdrawing is the operation that runs over somebody
/// else's file with an instruction to remove something from it, and every case below is one where
/// the tempting implementation destroys what it does not understand — a launch configuration
/// holding other servers, an <c>agents</c> entry of the wrong type, a catalogue line pointing
/// somewhere else. CLAUDE.md's record is that this class of defect is found by writing the
/// malicious case, never by reading the code.
/// </para>
/// </remarks>
[Integration]
public sealed class EnrolmentTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "parley-enrolment-" + Path.GetRandomFileName());

    public EnrolmentTests()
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
            // A leftover temp directory is not worth failing a green run over.
        }
    }

    private string Workspace => Path.Combine(_root, "orders");

    private string CatalogueFile => Path.Combine(_root, "node.json");

    private string LaunchFile => Path.Combine(Workspace, ".mcp.json");

    private string InstructionsFile => Path.Combine(Workspace, "CLAUDE.md");

    private static EnrollmentEntry Entry(string agent, string workspace) =>
        new(workspace, agent, null, Unattended: true) { Enroll = true };

    private async Task<bool> HasEntryAsync() =>
        ((JsonObject)JsonNode.Parse(await File.ReadAllTextAsync(LaunchFile, TestContext.Current.CancellationToken))!
            ["mcpServers"]!).ContainsKey(LaunchConfiguration.EntryKey);

    [Fact]
    public async Task Adding_writes_the_launch_configuration_and_the_catalogue_entry()
    {
        var outcome = await Enrolment.AddAsync(
            Entry("orders", Workspace),
            "acme",
            CatalogueFile,
            InstructionsFile,
            TestContext.Current.CancellationToken);

        var launch = JsonNode.Parse(await File.ReadAllTextAsync(LaunchFile, TestContext.Current.CancellationToken))!;

        // The one plain entry, naming nothing (SPEC.md §4.1.2).
        Assert.True(JsonNode.DeepEquals(
            new JsonObject { ["command"] = EnrollmentPlan.AdapterCommand }, launch["mcpServers"]![LaunchConfiguration.EntryKey]));

        // **The registry is keyed by the identity the enrolment minted, not by the role**, and holds the name, the
        // folder and the project; the identity is written into the repository, which is where the adapter reads it.
        var identity = AgentIdentity.Read(launch[LaunchConfiguration.IdentityMember]!.GetValue<string>());

        var catalogue = JsonNode.Parse(await File.ReadAllTextAsync(CatalogueFile, TestContext.Current.CancellationToken))!;
        var agent = catalogue["agents"]![identity.ToString()]!;

        Assert.Equal(Workspace, agent["workspace"]!.GetValue<string>());
        Assert.Equal("orders", agent["name"]!.GetValue<string>());
        Assert.NotNull(agent["projects"]!["acme"]);

        Assert.Contains(LaunchFile, outcome.Written);
        Assert.Contains(CatalogueFile, outcome.Written);
    }

    [Fact]
    public async Task A_catalogue_whose_agents_are_not_an_object_is_refused_rather_than_replaced()
    {
        await File.WriteAllTextAsync(
            CatalogueFile,
            "{\n  \"agents\": [\"orders\"]\n}\n",
            TestContext.Current.CancellationToken);

        var before = await File.ReadAllTextAsync(CatalogueFile, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidDataException>(() => Enrolment.AddAsync(
            Entry("orders", Workspace), "acme", CatalogueFile, InstructionsFile,
            TestContext.Current.CancellationToken));

        Assert.Equal(before, await File.ReadAllTextAsync(CatalogueFile, TestContext.Current.CancellationToken));
    }

    /// <summary>Which agent a checkout says it is.</summary>
    /// <param name="workspace">The checkout.</param>
    /// <returns>Its identity.</returns>
    private static AgentIdentity IdentityOf(string workspace)
    {
        Assert.True(LaunchConfiguration.TryRead(workspace, out var declared, out var problem), problem);
        Assert.True(declared.Identity.Known, "the enrolment left the repository with no identity");

        return declared.Identity;
    }

    [Fact]
    public async Task Adding_a_repository_to_a_second_project_changes_no_repository_file()
    {
        // A repository several product lines depend on answers in each of their projects. Since the Agents registry
        // (SPEC.md §4.1.2) the second project is one more inclusion on this machine, and the repository, which every
        // machine shares, is not told.
        await Enrolment.AddAsync(
            Entry("orders", Workspace), "acme", CatalogueFile, InstructionsFile,
            TestContext.Current.CancellationToken);

        var launch = await File.ReadAllBytesAsync(LaunchFile, TestContext.Current.CancellationToken);
        var instructions = await File.ReadAllBytesAsync(InstructionsFile, TestContext.Current.CancellationToken);

        var outcome = await Enrolment.AddAsync(
            Entry("orders", Workspace), "other", CatalogueFile, InstructionsFile,
            TestContext.Current.CancellationToken);

        Assert.Equal(launch, await File.ReadAllBytesAsync(LaunchFile, TestContext.Current.CancellationToken));
        Assert.Equal(instructions, await File.ReadAllBytesAsync(InstructionsFile, TestContext.Current.CancellationToken));
        Assert.Equal([CatalogueFile], outcome.Written);

        var agents = (JsonObject)JsonNode.Parse(
            await File.ReadAllTextAsync(CatalogueFile, TestContext.Current.CancellationToken))!["agents"]!;
        var projects = (JsonObject)Assert.Single(agents).Value!["projects"]!;

        Assert.Equal(["acme", "other"], projects.Select(pair => pair.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_byte_order_mark_the_instructions_had_is_kept()
    {
        // Not cosmetic. ReadAllText strips one and WriteAllText does not put it back, so a
        // twelve-line addition rewrites every byte of the file a project reads on every turn.
        await File.WriteAllTextAsync(
            InstructionsFile,
            "# Orders\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
            TestContext.Current.CancellationToken);

        await Enrolment.AddAsync(
            Entry("orders", Workspace), "acme", CatalogueFile, InstructionsFile,
            TestContext.Current.CancellationToken);

        var bytes = await File.ReadAllBytesAsync(InstructionsFile, TestContext.Current.CancellationToken);

        Assert.True(
            bytes is [0xEF, 0xBB, 0xBF, ..],
            "the byte-order mark the file had was dropped");
    }
}
