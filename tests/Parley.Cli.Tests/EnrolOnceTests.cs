using System.Text.Json.Nodes;
using Parley.Configuration;
using Parley.Core;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// Enrol once, include anywhere (feature 034, user story 1a): a checkout has one name on this machine, and adding it to a
/// project is a small separate act that asks for nothing the registry holds.
/// </summary>
/// <remarks>
/// <para>
/// <b>Run through <c>parley enroll</c>'s own command, in process</b>, against a registry and checkouts in a temporary
/// folder. The projects have no endpoint, so nothing reaches a broker: what is under test is what is written, and where.
/// </para>
/// <para>
/// <b>The repository is held to the bytes.</b> FR-014 and SC-001 say enrolling gives a repository an identity and one
/// plain entry, once, and that repeating it, or including the agent anywhere, changes no repository file once the first
/// enrolment has written the <c>.parley</c> files and the pointer line. Asserting on
/// what the command printed would pass while a file quietly changed.
/// </para>
/// </remarks>
[Integration]
public sealed class EnrolOnceTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "parley-enrol-once-" + Path.GetRandomFileName());

    public EnrolOnceTests() => Directory.CreateDirectory(_root);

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

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Registry => Path.Combine(_root, "node.json");

    private IReadOnlyList<ProjectSettings> Projects =>
    [
        new(ProjectName.Create("acme"), Path.Combine(_root, "acme.db"), string.Empty, null),
        new(ProjectName.Create("beta"), Path.Combine(_root, "beta.db"), string.Empty, null),
    ];

    private string Checkout(string name)
    {
        var path = Path.Combine(_root, name);

        Directory.CreateDirectory(Path.Combine(path, ".git"));

        return path;
    }

    private async Task<(int Code, string Out, string Error)> EnrollAsync(params string[] arguments)
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var code = await EnrollCommand.RunAsync(
            arguments,
            selectAll: null,
            new Resolved(Registry, ValueSource.Argument),
            output,
            error,
            Ct,
            Projects);

        return (code, output.ToString(), error.ToString());
    }

    private NodeCatalogue ReadRegistry()
    {
        Assert.True(NodeCatalogue.TryReadFrom(Registry, out var registry, out var problem), problem);

        return registry;
    }

    private static AgentIdentity IdentityOf(string checkout)
    {
        Assert.True(LaunchConfiguration.TryRead(checkout, out var declared, out var problem), problem);

        return declared.Identity;
    }

    private static string Launch(string checkout) => File.ReadAllText(Path.Combine(checkout, ".mcp.json"));

    private static string Instructions(string checkout) => File.ReadAllText(Path.Combine(checkout, "CLAUDE.md"));

    [Fact]
    public async Task Enrolling_needs_no_project_and_leaves_the_agent_in_none()
    {
        var infra = Checkout("infra");

        var (code, said, complained) = await EnrollAsync(infra);

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");

        var registry = ReadRegistry();
        var identity = IdentityOf(infra);

        Assert.True(identity.Known, "enrolling gave the checkout no identity");
        Assert.Equal("infra", registry.NameOf(identity));
        Assert.Empty(registry.ProjectsOf(identity));
    }

    [Fact]
    public async Task A_moved_checkout_enrolled_by_a_relative_folder_keeps_its_agent_and_its_projects()
    {
        // What every screen tells a person whose folder moved: `parley enroll .`, in the folder where it is now (feature 065).
        var was = Checkout("infra");
        var (code, said, complained) = await EnrollAsync(was, "--into", "acme");
        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        var identity = IdentityOf(was);
        var now = Path.Combine(_root, "moved");
        Directory.Move(was, now);

        (code, said, complained) = await EnrollAsync(Path.GetRelativePath(Directory.GetCurrentDirectory(), now));

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        Assert.Equal(Path.GetFullPath(now), Path.GetFullPath(ReadRegistry().WorkspaceFor(identity)!));
        Assert.Equal("infra", ReadRegistry().NameOf(identity));
        Assert.Equal("acme", Assert.Single(ReadRegistry().ProjectsOf(identity)).Key);

        // And says so: told it was in no project, a person would add it to the one it never left.
        Assert.Contains("infra is still in acme.", said, StringComparison.Ordinal);
        Assert.Contains("Parley starts it by itself when work is waiting for it.", said, StringComparison.Ordinal);
        Assert.Contains("If `parley agents` says it is still frozen in a minute, unfreeze it.", said, StringComparison.Ordinal);
        Assert.Contains("reinstate it and then start it", said, StringComparison.Ordinal);
        Assert.Contains("wait a minute before you start it", said, StringComparison.Ordinal);
        Assert.DoesNotContain("enrolled on this machine and in no project", said, StringComparison.Ordinal);
        Assert.DoesNotContain("write-peers", said, StringComparison.Ordinal);
        Assert.DoesNotContain("--into", said, StringComparison.Ordinal);
        Assert.DoesNotContain("Next, in this order", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_with_one_in_a_project_and_one_in_none_tells_them_apart()
    {
        var infra = Checkout("infra");
        var (code, said, complained) = await EnrollAsync(infra, "--into", "acme");
        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        (code, said, complained) = await EnrollAsync(infra, "--into", "beta");
        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");

        var output = new StringWriter();
        var error = new StringWriter();

        code = await EnrollCommand.EnrolAsync(
            [
                new EnrollmentEntry(infra, "infra", null, false) { Enroll = true },
                new EnrollmentEntry(Checkout("orders"), "orders", null, false) { Enroll = true },
            ],
            describe: false,
            new Resolved(Registry, ValueSource.Argument),
            output,
            error,
            cancellationToken: Ct);
        said = output.ToString();

        Assert.True(code == 0, $"exit {code}\n{error}\n{said}");
        Assert.Contains("infra is still in acme, beta.", said, StringComparison.Ordinal);
        Assert.Contains("orders is enrolled on this machine and in no project; include it with", said, StringComparison.Ordinal);
        Assert.Contains("1. Include each of the others in a project", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_entry_the_node_cannot_use_is_not_said_to_be_in_its_projects()
    {
        var infra = Checkout("infra");
        var (code, said, complained) = await EnrollAsync(infra, "--into", "acme");
        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");

        // Edited by hand: the node reads an inclusion that is not an object as an entry it cannot use, in no project.
        var edited = JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!;
        edited["agents"]![IdentityOf(infra).ToString()]!["projects"]!["acme"] = null;
        await File.WriteAllTextAsync(Registry, edited.ToJsonString(), Ct);

        (_, said, _) = await EnrollAsync(infra);

        Assert.DoesNotContain("is still in", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_still_in_its_projects_with_an_older_Peers_section_is_told_to_move_it()
    {
        var infra = Checkout("infra");
        var (code, said, complained) = await EnrollAsync(infra, "--into", "acme");
        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        await File.WriteAllTextAsync(
            Path.Combine(infra, "CLAUDE.md"), "## Peers\n\n- `billing` says it owns invoicing.\n", Ct);

        (code, said, complained) = await EnrollAsync(infra);

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        Assert.Contains("infra is still in acme.", said, StringComparison.Ordinal);
        Assert.Contains(
            "Last, run /parley:write-peers in each one whose instructions file has an older ## Peers section",
            said,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_given_the_pointer_is_told_nothing_about_write_peers()
    {
        // No roster is written into a repository any longer, so a fresh pointer leaves nothing to fill in (spec 072).
        var infra = Checkout("infra");
        var (code, said, complained) = await EnrollAsync(infra, "--into", "acme");
        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        File.Delete(Path.Combine(infra, "CLAUDE.md"));

        (code, said, complained) = await EnrollAsync(infra);

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        Assert.Contains("infra is still in acme.", said, StringComparison.Ordinal);
        Assert.DoesNotContain("write-peers", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_repository_is_given_only_an_identity_and_one_plain_entry()
    {
        var infra = Checkout("infra");

        var (code, said, complained) = await EnrollAsync(infra, "--into", "acme");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");

        var root = JsonNode.Parse(Launch(infra))!.AsObject();

        // Two members: the identity and the servers. No name, no project, no address and no line anywhere in the file.
        Assert.Equal(
            new[] { LaunchConfiguration.IdentityMember, "mcpServers" }.Order(StringComparer.Ordinal),
            root.Select(member => member.Key).Order(StringComparer.Ordinal));

        var servers = root["mcpServers"]!.AsObject();
        var entry = Assert.Single(servers);

        Assert.Equal(LaunchConfiguration.EntryKey, entry.Key);
        Assert.True(
            JsonNode.DeepEquals(new JsonObject { ["command"] = EnrollmentPlan.AdapterCommand }, entry.Value),
            $"the entry holds more than the command: {entry.Value}");

        foreach (var named in (string[])["acme", "infra", "127.0.0.1"])
        {
            Assert.DoesNotContain(named, Launch(infra), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Enrolling_again_and_including_it_anywhere_changes_no_repository_file()
    {
        var infra = Checkout("infra");

        var (first, said, complained) = await EnrollAsync(infra);

        Assert.True(first == 0, $"exit {first}\n{complained}\n{said}");

        var launch = Launch(infra);
        var instructions = Instructions(infra);

        foreach (var again in (string[][])[[infra], [infra, "--into", "acme"], [infra, "--into", "beta"], [infra]])
        {
            var (code, saidAgain, complainedAgain) = await EnrollAsync(again);

            Assert.True(code == 0, $"{string.Join(' ', again)}: exit {code}\n{complainedAgain}\n{saidAgain}");
            Assert.Equal(launch, Launch(infra));
            Assert.Equal(instructions, Instructions(infra));
        }

        Assert.Equal(
            new[] { "CLAUDE.md", ".mcp.json", ".git", ".parley" }.Order(StringComparer.Ordinal),
            Directory.EnumerateFileSystemEntries(infra).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Including_an_enrolled_agent_asks_for_nothing_the_registry_holds()
    {
        var infra = Checkout("infra");

        // Enrolled under a name its folder would never suggest, so a name taken from anywhere but the registry shows.
        var (first, said, complained) = await EnrollAsync(infra, "--name", "network");

        Assert.True(first == 0, $"exit {first}\n{complained}\n{said}");

        var (code, saidInto, complainedInto) = await EnrollAsync(infra, "--into", "acme");

        Assert.True(code == 0, $"exit {code}\n{complainedInto}\n{saidInto}");

        var registry = ReadRegistry();
        var identity = IdentityOf(infra);

        Assert.Equal("network", registry.NameOf(identity));
        Assert.Equal(["acme"], registry.ProjectsOf(identity).Keys);
    }

    [Fact]
    public async Task A_row_picked_from_the_registry_includes_the_agent_through_the_same_enrolment()
    {
        var infra = Checkout("infra");

        var (first, said, complained) = await EnrollAsync(infra, "--name", "network");

        Assert.True(first == 0, $"exit {first}\n{complained}\n{said}");

        var launch = Launch(infra);
        var picked = Assert.Single(EnrollCommand.Registered(Registry));

        Assert.Null(picked.Problem);
        Assert.Equal("network", picked.Name);

        var code = await EnrollCommand.EnrolAsync(
            [picked.Row!], describe: false, new Resolved(Registry, ValueSource.Argument),
            TextWriter.Null, TextWriter.Null, Projects[1], cancellationToken: Ct);

        Assert.Equal(0, code);
        Assert.Equal(["beta"], ReadRegistry().ProjectsOf(IdentityOf(infra)).Keys);
        Assert.Equal(launch, Launch(infra));
    }

    [Fact]
    public async Task An_agent_in_two_projects_has_one_name_in_both()
    {
        var infra = Checkout("infra");

        Assert.Equal(0, (await EnrollAsync(infra, "--into", "acme")).Code);
        Assert.Equal(0, (await EnrollAsync(infra, "--into", "beta")).Code);

        var registry = ReadRegistry();
        var identity = IdentityOf(infra);

        Assert.Equal("infra", registry.NamesIn("acme")[identity]);
        Assert.Equal("infra", registry.NamesIn("beta")[identity]);
    }

    [Fact]
    public async Task A_rename_is_one_name_everywhere_and_keeps_every_project()
    {
        var infra = Checkout("infra");

        Assert.Equal(0, (await EnrollAsync(infra, "--into", "acme")).Code);
        Assert.Equal(0, (await EnrollAsync(infra, "--into", "beta")).Code);

        var launch = Launch(infra);
        var (code, said, complained) = await EnrollAsync("--rename", infra, "--name", "network");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");

        var registry = ReadRegistry();
        var identity = IdentityOf(infra);

        Assert.Equal("network", registry.NamesIn("acme")[identity]);
        Assert.Equal("network", registry.NamesIn("beta")[identity]);
        Assert.Equal(launch, Launch(infra));
    }

    [Fact]
    public async Task A_rename_given_the_folder_as_a_relative_path_finds_its_entry()
    {
        // Review, round 20: the entry's folder is a full path, and a relative one was compared with it as given, so the
        // rename said the agent was enrolled from somewhere else.
        var infra = Checkout("infra");

        Assert.Equal(0, (await EnrollAsync(infra, "--into", "acme")).Code);

        var relative = Path.GetRelativePath(Environment.CurrentDirectory, infra);
        Assert.SkipWhen(Path.IsPathRooted(relative), "the checkout is on another drive from the working directory");

        var (code, said, complained) = await EnrollAsync("--rename", relative, "--name", "network");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        Assert.Equal("network", ReadRegistry().NamesIn("acme")[IdentityOf(infra)]);
    }

    [Fact]
    public async Task A_name_another_checkout_holds_is_refused_and_the_holder_named()
    {
        var infra = Checkout("infra");
        var other = Checkout("other");

        Assert.Equal(0, (await EnrollAsync(infra)).Code);

        var (code, said, complained) = await EnrollAsync(other, "--name", "infra");

        Assert.NotEqual(0, code);
        Assert.Contains(infra.Replace('\\', '/'), complained, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(other, ".mcp.json")), $"a refused name still wrote the repository\n{said}");
    }

    [Fact]
    public async Task Leaving_one_project_keeps_the_agent_enrolled_and_in_the_other()
    {
        var infra = Checkout("infra");

        Assert.Equal(0, (await EnrollAsync(infra, "--into", "acme")).Code);
        Assert.Equal(0, (await EnrollAsync(infra, "--into", "beta")).Code);

        var launch = Launch(infra);
        var (code, said, complained) = await EnrollAsync(infra, "--leave", "acme");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");

        var registry = ReadRegistry();
        var identity = IdentityOf(infra);

        Assert.Equal("infra", registry.NameOf(identity));
        Assert.Equal(["beta"], registry.ProjectsOf(identity).Keys);
        Assert.Equal(launch, Launch(infra));
    }

    [Fact]
    public async Task Forgetting_is_refused_while_the_agent_is_in_a_project()
    {
        var infra = Checkout("infra");

        Assert.Equal(0, (await EnrollAsync(infra, "--into", "acme")).Code);

        var (refused, _, complained) = await EnrollAsync("--forget", infra);

        Assert.NotEqual(0, refused);
        Assert.Contains("acme", complained, StringComparison.Ordinal);
        Assert.NotNull(ReadRegistry().NameOf(IdentityOf(infra)));

        Assert.Equal(0, (await EnrollAsync(infra, "--leave", "acme")).Code);
        Assert.Equal(0, (await EnrollAsync("--forget", infra)).Code);
        Assert.Null(ReadRegistry().NameOf(IdentityOf(infra)));
    }

    [Fact]
    public async Task A_file_that_names_projects_is_refused_and_left_as_it_was()
    {
        var infra = Checkout("infra");
        var old = """
            {
              "mcpServers": {
                "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "infra", "PARLEY_PROJECT": "acme" } }
              }
            }
            """;

        await File.WriteAllTextAsync(Path.Combine(infra, ".mcp.json"), old, Ct);

        var (code, _, complained) = await EnrollAsync(infra, "--into", "acme");

        Assert.NotEqual(0, code);
        Assert.Contains("parley enroll --move", complained, StringComparison.Ordinal);
        Assert.Equal(old, Launch(infra));
    }
}
