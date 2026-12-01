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
    public async Task Withdrawing_undoes_exactly_what_adding_did()
    {
        // The inverse property, asserted on the content rather than on a report of it: what the
        // file holds after adding and withdrawing is what it held before, other server and all.
        // Compared as parsed JSON rather than as bytes, because the round trip reformats and this
        // is a claim about what the file says, not about how it is laid out.
        await File.WriteAllTextAsync(
            LaunchFile,
            "{\n  \"mcpServers\": {\n    \"other\": {\n      \"command\": \"something\"\n    }\n  }\n}\n",
            TestContext.Current.CancellationToken);

        var before = await File.ReadAllTextAsync(LaunchFile, TestContext.Current.CancellationToken);

        await Enrolment.AddAsync(
            Entry("orders", Workspace), "acme", CatalogueFile, InstructionsFile,
            TestContext.Current.CancellationToken);

        await Enrolment.WithdrawAsync(
            Workspace, "orders", "acme", CatalogueFile, TestContext.Current.CancellationToken);

        var after = await File.ReadAllTextAsync(LaunchFile, TestContext.Current.CancellationToken);
        var catalogue = JsonNode.Parse(await File.ReadAllTextAsync(CatalogueFile, TestContext.Current.CancellationToken))!;

        Assert.Equal(
            JsonNode.Parse(before)!.ToJsonString(),
            JsonNode.Parse(after)!.ToJsonString());

        Assert.Empty((JsonObject)catalogue["agents"]!);
    }

    [Fact]
    public async Task Withdrawing_leaves_every_other_server_and_the_file_itself()
    {
        await File.WriteAllTextAsync(
            LaunchFile,
            """
            {
              "mcpServers": {
                "parley": { "command": "parley-mcp" },
                "other": { "command": "something" }
              }
            }
            """,
            TestContext.Current.CancellationToken);

        await Enrolment.WithdrawAsync(
            Workspace, "orders", "acme", CatalogueFile, TestContext.Current.CancellationToken);

        var launch = JsonNode.Parse(await File.ReadAllTextAsync(LaunchFile, TestContext.Current.CancellationToken))!;
        var servers = (JsonObject)launch["mcpServers"]!;

        Assert.True(File.Exists(LaunchFile), "the launch configuration was deleted rather than edited");
        Assert.False(servers.ContainsKey("parley"));
        Assert.True(servers.ContainsKey("other"), "another repository's MCP server was removed with ours");
    }

    [Fact]
    public async Task Withdrawing_for_another_identity_leaves_the_repository_and_its_catalogue_line_alone()
    {
        // A registry row naming this repository's role and path, but registered with another identity: an agent attached
        // under a name it does not own, or one that wrote another's identity into its own file. The entry names only the
        // role, so without the identity this repository's entry and catalogue line went for it.
        await Enrolment.AddAsync(
            Entry("orders", Workspace), "acme", CatalogueFile, InstructionsFile, TestContext.Current.CancellationToken);

        var launch = JsonNode.Parse(await File.ReadAllTextAsync(LaunchFile, TestContext.Current.CancellationToken))!;
        var own = AgentIdentity.Read(launch[LaunchConfiguration.IdentityMember]!.GetValue<string>());

        var refused = await Enrolment.WithdrawAsync(
            Workspace, "orders@test", "acme", CatalogueFile, AgentIdentity.Mint(), TestContext.Current.CancellationToken);

        Assert.Contains(refused.Notes, note => note.Contains("another agent's repository", StringComparison.Ordinal));
        Assert.True(await HasEntryAsync(), "another identity's withdrawal took this repository's entry");
        Assert.Contains(own.ToString(), await File.ReadAllTextAsync(CatalogueFile, TestContext.Current.CancellationToken), StringComparison.Ordinal);

        // The agent the registry knows by this repository's own identity is withdrawn as before.
        await Enrolment.WithdrawAsync(
            Workspace, "orders@test", "acme", CatalogueFile, own, TestContext.Current.CancellationToken);

        Assert.False(await HasEntryAsync(), "its own withdrawal left the entry");
        Assert.DoesNotContain(own.ToString(), await File.ReadAllTextAsync(CatalogueFile, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Withdrawing_for_another_identity_leaves_the_catalogue_line_of_a_repository_with_no_entry()
    {
        // The repository's file keeps its identity but no longer has an entry for this project, so nothing says it still
        // answers somewhere. The registry knows the agent by another identity: the line is still not this agent's to take.
        await Enrolment.AddAsync(
            Entry("orders", Workspace), "acme", CatalogueFile, InstructionsFile, TestContext.Current.CancellationToken);

        var launch = JsonNode.Parse(await File.ReadAllTextAsync(LaunchFile, TestContext.Current.CancellationToken))!;
        var own = launch[LaunchConfiguration.IdentityMember]!.GetValue<string>();

        Assert.True(launch["mcpServers"]!.AsObject().Remove(LaunchConfiguration.EntryKey));
        await File.WriteAllTextAsync(LaunchFile, launch.ToJsonString(), TestContext.Current.CancellationToken);

        var refused = await Enrolment.WithdrawAsync(
            Workspace, "orders@test", "acme", CatalogueFile, AgentIdentity.Mint(), TestContext.Current.CancellationToken);

        Assert.Contains(refused.Notes, note => note.Contains("the repository is another agent's", StringComparison.Ordinal));
        Assert.Contains(own, await File.ReadAllTextAsync(CatalogueFile, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_workspace_that_leads_off_this_machine_is_never_looked_up()
    {
        // The workspace is what the agent reported, and the agent can make it a link to a share after it attached. Looking
        // for its .mcp.json there offers the person's sign-in to that host (review, lens 2 round 12).
        Assert.SkipUnless(OperatingSystem.IsWindows(), "A share path is a Windows path.");

        var started = System.Diagnostics.Stopwatch.StartNew();
        var outcome = await Enrolment.WithdrawAsync(
            @"\\192.0.2.77\zz\orders", "orders", "acme", CatalogueFile, TestContext.Current.CancellationToken);

        Assert.Contains(outcome.Notes, note => note.Contains("not a folder on this machine", StringComparison.Ordinal));
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(5), $"took {started.Elapsed}: it went looking");
    }

    [Fact]
    public async Task A_catalogue_line_naming_another_repository_is_never_taken_by_a_withdrawal()
    {
        // This repository's file carries an identity whose catalogue line is another checkout's: an agent copied it into
        // its own file. Withdrawing this repository must not take that line.
        await Enrolment.AddAsync(
            Entry("orders", Workspace), "acme", CatalogueFile, InstructionsFile, TestContext.Current.CancellationToken);

        var launch = JsonNode.Parse(await File.ReadAllTextAsync(LaunchFile, TestContext.Current.CancellationToken))!;
        var identity = launch[LaunchConfiguration.IdentityMember]!.GetValue<string>();
        var catalogue = JsonNode.Parse(await File.ReadAllTextAsync(CatalogueFile, TestContext.Current.CancellationToken))!;
        var elsewhere = Path.Combine(Path.GetTempPath(), "parley-another-checkout");

        catalogue["agents"]![identity]!["workspace"] = elsewhere;
        await File.WriteAllTextAsync(CatalogueFile, catalogue.ToJsonString(), TestContext.Current.CancellationToken);

        var outcome = await Enrolment.WithdrawAsync(
            Workspace, "orders", "acme", CatalogueFile, TestContext.Current.CancellationToken);

        Assert.Contains(outcome.Notes, note => note.Contains("another repository's", StringComparison.Ordinal));
        Assert.Contains(identity, await File.ReadAllTextAsync(CatalogueFile, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Withdrawing_never_rewrites_the_standing_instructions()
    {
        // The peers frame belongs to the project and the roster block inside it is written by
        // somebody else. Nothing here can tell a line the project added from a line a tool did,
        // and the thing that cannot tell is the thing that would be deleting it.
        const string Instructions = "# Orders\n\n## Peers\n\nSomething the project wrote itself.\n";

        await File.WriteAllTextAsync(InstructionsFile, Instructions, TestContext.Current.CancellationToken);

        var outcome = await Enrolment.WithdrawAsync(
            Workspace, "orders", "acme", CatalogueFile, TestContext.Current.CancellationToken);

        Assert.Equal(
            Instructions,
            await File.ReadAllTextAsync(InstructionsFile, TestContext.Current.CancellationToken));

        Assert.DoesNotContain(InstructionsFile, outcome.Written);
        Assert.Contains(outcome.Notes, note => note.Contains("left untouched", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Withdrawing_what_was_never_there_says_so_and_writes_nothing()
    {
        var outcome = await Enrolment.WithdrawAsync(
            Workspace, "orders", "acme", CatalogueFile, TestContext.Current.CancellationToken);

        Assert.Empty(outcome.Written);
        Assert.Contains(outcome.Notes, note => note.Contains("already absent", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_launch_configuration_whose_servers_are_not_an_object_is_left_alone()
    {
        // The probe: `mcpServers` is well-formed JSON of the wrong type. Casting it away and
        // writing an object over it destroys what it held exactly as an unparseable file would,
        // and the run would report a successful withdrawal. Three instances of that one class of
        // bug were found in this feature's first form.
        const string Hostile = "{\n  \"mcpServers\": \"not an object\"\n}\n";

        await File.WriteAllTextAsync(LaunchFile, Hostile, TestContext.Current.CancellationToken);

        var outcome = await Enrolment.WithdrawAsync(
            Workspace, "orders", "acme", CatalogueFile, TestContext.Current.CancellationToken);

        Assert.Equal(Hostile, await File.ReadAllTextAsync(LaunchFile, TestContext.Current.CancellationToken));
        Assert.DoesNotContain(LaunchFile, outcome.Written);
        Assert.Contains(outcome.Notes, note => note.Contains("left alone", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_launch_configuration_that_is_not_readable_json_is_left_alone()
    {
        const string Broken = "{ this is not json";

        await File.WriteAllTextAsync(LaunchFile, Broken, TestContext.Current.CancellationToken);

        var outcome = await Enrolment.WithdrawAsync(
            Workspace, "orders", "acme", CatalogueFile, TestContext.Current.CancellationToken);

        Assert.Equal(Broken, await File.ReadAllTextAsync(LaunchFile, TestContext.Current.CancellationToken));
        Assert.DoesNotContain(LaunchFile, outcome.Written);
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

    [Fact]
    public async Task A_catalogue_entry_for_somebody_else_is_removed_only_by_its_own_checkout()
    {
        // The probe: withdrawing 'orders' must not take 'billing' with it, even though both are
        // in the same file and only one of them is being withdrawn.
        //
        // **What decides is the identity the withdrawn repository declares**, not the name typed.
        // That is the stronger answer: a name is what one project
        // calls something and two checkouts can claim one — a withdrawal that removed a second agent's launch entry and reported success.
        await Enrolment.AddAsync(
            Entry("orders", Workspace), "acme", CatalogueFile, InstructionsFile,
            TestContext.Current.CancellationToken);

        var mine = IdentityOf(Workspace);
        var billing = Path.Combine(_root, "billing");

        Directory.CreateDirectory(Path.Combine(billing, ".git"));

        await Enrolment.AddAsync(
            Entry("billing", billing), "acme", CatalogueFile, InstructionsFile,
            TestContext.Current.CancellationToken);

        var theirs = IdentityOf(billing);

        Assert.NotEqual(mine, theirs);

        await Enrolment.WithdrawAsync(
            Workspace, "orders", "acme", CatalogueFile, TestContext.Current.CancellationToken);

        var agents = (JsonObject)JsonNode.Parse(
            await File.ReadAllTextAsync(CatalogueFile, TestContext.Current.CancellationToken))!["agents"]!;

        Assert.False(agents.ContainsKey(mine.ToString()));
        Assert.True(
            agents.ContainsKey(theirs.ToString()),
            "another agent's catalogue entry went with this one");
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
