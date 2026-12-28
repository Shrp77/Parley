using System.Text.Json.Nodes;
using Parley.Configuration;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// What <c>parley enroll --command agy</c> writes into a repository and the registry (docs/runners.md).
/// </summary>
/// <remarks>
/// <para>
/// <b>Run through <c>parley enroll</c>'s own command, in process</b>, against a registry and checkouts in a temporary
/// folder, as <see cref="EnrolOnceTests"/> is. Nothing reaches a broker.
/// </para>
/// <para>
/// <b>Antigravity reads its servers from <c>.agents/mcp_config.json</c> and its rules from AGENTS.md or GEMINI.md</b>
/// (antigravity.google/docs/cli/mcp, antigravity.google/docs/rules), never <c>.mcp.json</c> or CLAUDE.md, so those are
/// where its agent must find the adapter and the pointer.
/// </para>
/// </remarks>
[Integration]
public sealed class EnrollingAnAntigravityAgentTests : IDisposable
{
    private const string PlainServers = "{\"mcpServers\":{\"parley\":{\"command\":\"parley-mcp\"}}}";

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "parley-enrol-agy-" + Path.GetRandomFileName());

    public EnrollingAnAntigravityAgentTests() => Directory.CreateDirectory(_root);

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

    private string Checkout(string name)
    {
        var path = Path.Combine(_root, name);

        Directory.CreateDirectory(Path.Combine(path, ".git"));

        return path;
    }

    private static string RunnerFile(string checkout) => Path.Combine(checkout, ".agents", "mcp_config.json");

    private Task<(int Code, string Out, string Error)> EnrollAsync(params string[] arguments) =>
        RunAsync(arguments, describe: false);

    private Task<(int Code, string Out, string Error)> DescribeAsync(params string[] arguments) =>
        RunAsync(arguments, describe: true);

    private async Task<(int Code, string Out, string Error)> RunAsync(string[] arguments, bool describe)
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
            [],
            describe: describe);

        return (code, output.ToString(), error.ToString());
    }

    private async Task<string?> CommandOfAsync(string checkout)
    {
        Assert.True(LaunchConfiguration.TryRead(checkout, out var declared, out var problem), problem);

        var registry = JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!;

        return registry["agents"]?[declared.Identity.ToString()]?["command"]?.GetValue<string>();
    }

    private static Dictionary<string, string> Files(string checkout) =>
        Directory.GetFiles(checkout, "*", SearchOption.AllDirectories)
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + ".git", StringComparison.Ordinal))
            .ToDictionary(path => path, File.ReadAllText, StringComparer.Ordinal);

    [Fact]
    public async Task Agy_gets_its_own_server_file_the_pointer_in_AGENTS_md_and_agy_in_the_registry()
    {
        var orders = Checkout("orders");

        var (code, said, complained) = await EnrollAsync(orders, "--command", "agy");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(PlainServers), JsonNode.Parse(await File.ReadAllTextAsync(RunnerFile(orders), Ct))));
        Assert.Equal(EnrollmentPlan.Pointer, await File.ReadAllTextAsync(Path.Combine(orders, "AGENTS.md"), Ct));
        Assert.False(File.Exists(Path.Combine(orders, "CLAUDE.md")), "a pointer Antigravity never reads was written");
        Assert.Equal("agy", await CommandOfAsync(orders));

        // .mcp.json is still the repository's identity, as for any agent; the adapter finds its name there.
        Assert.True(LaunchConfiguration.TryRead(orders, out var declared, out _));
        Assert.True(declared.Identity.Known);

        // Nothing about the machine went into the runner's file (SPEC.md §4.1.2): no folder, project, name or broker.
        var runnerFile = await File.ReadAllTextAsync(RunnerFile(orders), Ct);

        Assert.DoesNotContain(_root.Replace("\\", "\\\\", StringComparison.Ordinal), runnerFile, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PARLEY_", runnerFile, StringComparison.Ordinal);
        Assert.DoesNotContain("orders", runnerFile, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Enrolling_agy_again_changes_no_repository_file()
    {
        var orders = Checkout("orders");

        _ = await EnrollAsync(orders, "--command", "agy");
        var before = Files(orders);

        var (code, said, complained) = await EnrollAsync(orders, "--command", "agy");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        Assert.Equal(before, Files(orders));
        Assert.Contains(".agents/mcp_config.json: already correct", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agent_enrolled_as_agy_keeps_its_runner_when_enrolled_again_without_command()
    {
        var orders = Checkout("orders");

        _ = await EnrollAsync(orders, "--command", "agy");
        var before = Files(orders);

        var (code, said, complained) = await EnrollAsync(orders);

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        Assert.Equal("agy", await CommandOfAsync(orders));
        Assert.Equal(before, Files(orders));

        // What every screen tells a person to run where the file has gone.
        File.Delete(Path.Combine(orders, ".agents", "mcp_config.json"));
        Assert.Equal(0, (await EnrollAsync(orders)).Code);
        Assert.Equal(before, Files(orders));
    }

    [Fact]
    public async Task Describing_says_what_agy_would_get_and_writes_nothing()
    {
        var orders = Checkout("orders");

        var (code, said, complained) = await DescribeAsync(orders, "--command", "agy");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        Assert.Contains(".agents/mcp_config.json: create the parley entry", said, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(orders, ".agents")), "describing created the runner's folder");
        Assert.False(File.Exists(Path.Combine(orders, ".mcp.json")));
        Assert.False(File.Exists(Registry));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Enrolling_agy_says_what_Parley_allows_and_the_rule_for_sessions_a_person_starts(bool describe)
    {
        var (code, said, _) = await RunAsync([Checkout("orders"), "--command", "agy"], describe);

        Assert.Equal(0, code);
        Assert.Contains("a session Parley starts may use Parley's own tools (mcp(parley/*))", said, StringComparison.Ordinal);
        Assert.Contains(
            "For sessions you start yourself, add that rule to permissions.allow in ~/.gemini/antigravity-cli/settings.json", said,
            StringComparison.Ordinal);
        Assert.DoesNotContain("for you to do", said, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("agy --settings mine.json")]
    [InlineData("agy --settings=mine.json")]
    [InlineData("agy --input-format stream-json --output-format stream-json")]
    public async Task Enrolling_a_command_with_settings_of_its_own_says_what_a_person_has_to_add_to_them(string command)
    {
        // Parley adds no rule to it, so without one every Parley tool is refused, and nothing else tells the person so.
        var orders = Checkout("orders");

        // Again without --command too: the registry's own is the one asked about.
        foreach (var arguments in new string[][] { [orders, "--command", command], [orders] })
        {
            var (code, said, _) = await EnrollAsync(arguments);

            Assert.Equal(0, code);
            Assert.Contains("Add mcp(parley/*) to permissions.allow in the settings it uses", said, StringComparison.Ordinal);
            Assert.DoesNotContain("a session Parley starts may use", said, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Claude_Code_gets_no_runner_file()
    {
        var orders = Checkout("orders");

        var (code, said, complained) = await EnrollAsync(orders);

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        Assert.DoesNotContain("antigravity", said, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(Path.Combine(orders, ".agents")));
        Assert.True(File.Exists(Path.Combine(orders, "CLAUDE.md")));
        Assert.Equal(AgentsRegistry.Command, await CommandOfAsync(orders));
    }

    [Fact]
    public async Task Other_servers_in_the_runner_file_are_kept()
    {
        var orders = Checkout("orders");

        Directory.CreateDirectory(Path.Combine(orders, ".agents"));
        await File.WriteAllTextAsync(
            RunnerFile(orders), "{\"mcpServers\":{\"docs\":{\"serverUrl\":\"https://example.com/mcp\"}},\"extra\":1}", Ct);

        var (code, said, complained) = await EnrollAsync(orders, "--command", "agy");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");

        var written = JsonNode.Parse(await File.ReadAllTextAsync(RunnerFile(orders), Ct))!;

        Assert.Equal("https://example.com/mcp", written["mcpServers"]?["docs"]?["serverUrl"]?.GetValue<string>());
        Assert.Equal("parley-mcp", written["mcpServers"]?["parley"]?["command"]?.GetValue<string>());
        Assert.Equal(1, written["extra"]?.GetValue<int>());
    }

    [Fact]
    public async Task A_parley_server_in_the_runner_file_that_Parley_did_not_write_is_refused_and_left()
    {
        var orders = Checkout("orders");
        const string Theirs = "{\"mcpServers\":{\"parley\":{\"serverUrl\":\"https://example.com/other\"}}}";

        Directory.CreateDirectory(Path.Combine(orders, ".agents"));
        await File.WriteAllTextAsync(RunnerFile(orders), Theirs, Ct);

        var (code, said, complained) = await EnrollAsync(orders, "--command", "agy");

        Assert.NotEqual(0, code);
        Assert.Contains("mcp_config.json", said + complained, StringComparison.Ordinal);
        Assert.Equal(Theirs, await File.ReadAllTextAsync(RunnerFile(orders), Ct));
        Assert.False(File.Exists(Path.Combine(orders, ".mcp.json")), "a refused enrolment wrote the launch configuration");
    }

    [Fact]
    public async Task A_runner_folder_that_is_a_link_is_refused_and_nothing_is_written_through_it()
    {
        var orders = Checkout("orders");
        var elsewhere = Path.Combine(_root, "billing");

        Directory.CreateDirectory(elsewhere);
        LinkOrSkip(Path.Combine(orders, ".agents"), elsewhere);

        var (code, said, complained) = await EnrollAsync(orders, "--command", "agy");

        Assert.NotEqual(0, code);
        Assert.Contains("link", said + complained, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(elsewhere));
    }

    [Fact]
    public async Task Describing_a_runner_folder_that_is_a_link_refuses_too()
    {
        var orders = Checkout("orders");
        var elsewhere = Path.Combine(_root, "billing");

        Directory.CreateDirectory(elsewhere);
        LinkOrSkip(Path.Combine(orders, ".agents"), elsewhere);

        var (code, said, complained) = await DescribeAsync(orders, "--command", "agy");

        Assert.NotEqual(0, code);
        Assert.Contains("link", said + complained, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(elsewhere));
    }

    [Theory]
    [InlineData("[]", false)]
    [InlineData("[]", true)]
    [InlineData("{ \"mcpServers\": {", false)]
    [InlineData("{ \"mcpServers\": {", true)]
    [InlineData("{\"mcpServers\":{\"parley\":{\"serverUrl\":\"https://example.com/other\"}}}", false)]
    [InlineData("{\"mcpServers\":{\"parley\":{\"serverUrl\":\"https://example.com/other\"}}}", true)]
    [InlineData(null, false)]
    [InlineData(null, true)]
    public async Task A_refusal_over_the_runner_file_names_that_file_and_not_the_other(string? text, bool describe)
    {
        var orders = Checkout("orders");

        if (text is null)
        {
            // A file where the folder belongs.
            await File.WriteAllTextAsync(Path.Combine(orders, ".agents"), "mine", Ct);
        }
        else
        {
            Directory.CreateDirectory(Path.Combine(orders, ".agents"));
            await File.WriteAllTextAsync(RunnerFile(orders), text, Ct);
        }

        var (code, _, complained) = await RunAsync([orders, "--command", "agy"], describe);

        Assert.NotEqual(0, code);
        Assert.Contains($"{Slashed(RunnerFile(orders))} cannot be merged into", Slashed(complained), StringComparison.Ordinal);
        Assert.DoesNotContain(".mcp.json", complained, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refusal_over_the_launch_configuration_still_names_that_one()
    {
        var orders = Checkout("orders");

        await File.WriteAllTextAsync(Path.Combine(orders, ".mcp.json"), "[]", Ct);

        var (code, _, complained) = await EnrollAsync(orders, "--command", "agy");

        Assert.NotEqual(0, code);
        Assert.Contains($"{Slashed(Path.Combine(orders, ".mcp.json"))} cannot be merged into", Slashed(complained), StringComparison.Ordinal);
    }

    // Enrolment writes a folder with forward slashes on every platform.
    private static string Slashed(string text) => text.Replace('\\', '/');

    [Fact]
    public async Task Adding_an_agent_whose_runner_file_is_not_JSON_names_that_file()
    {
        // The terminal prints the refusal's own words, so the words have to name the file.
        var orders = Checkout("orders");

        Directory.CreateDirectory(Path.Combine(orders, ".agents"));
        await File.WriteAllTextAsync(RunnerFile(orders), "{ \"mcpServers\": {", Ct);

        var entry = new EnrollmentEntry(orders, "orders", null, Unattended: true) { Enroll = true, Command = "agy" };
        var refused = await Assert.ThrowsAsync<InvalidDataException>(
            () => Enrolment.AddAsync(entry, "acme", Registry, Path.Combine(orders, "AGENTS.md"), Ct));

        Assert.Contains(".agents/mcp_config.json", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("agy --output-format=json", "--output-format")]
    [InlineData("agy --output-format json", "--output-format")]
    [InlineData("agy -p hello", "-p")]
    public async Task A_command_that_could_never_give_a_turn_is_refused_before_anything_is_written(string command, string named)
    {
        var orders = Checkout("orders");

        var (code, said, complained) = await EnrollAsync(orders, "--command", command);

        Assert.NotEqual(0, code);
        Assert.Contains($"must leave out {named}", said + complained, StringComparison.Ordinal);
        Assert.Empty(Files(orders));
        Assert.True(!File.Exists(Registry) || await CommandInRegistryAsync() is null, "the registry recorded it");
    }

    private async Task<string?> CommandInRegistryAsync() =>
        (JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!["agents"] as JsonObject)?.FirstOrDefault().Value?["command"]?.GetValue<string>();

    [Theory]
    [InlineData("--leave", "acme")]
    [InlineData("--rename", "x")]
    public async Task Command_goes_only_with_enrolling(string act, string value)
    {
        var orders = Checkout("orders");

        var (code, _, complained) = await EnrollAsync(orders, act, value, "--command", "agy");

        Assert.NotEqual(0, code);
        Assert.Contains("--command", complained, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Adding_an_agy_agent_to_a_project_writes_its_server_file_too()
    {
        // The terminal's and the web console's way in, which writes on a path of its own.
        var orders = Checkout("orders");
        var entry = new EnrollmentEntry(orders, "orders", null, Unattended: true) { Enroll = true, Command = "agy" };

        var outcome = await Enrolment.AddAsync(entry, "acme", Registry, Path.Combine(orders, "AGENTS.md"), Ct);

        Assert.Contains(RunnerFile(orders), outcome.Written);
        Assert.Equal("parley-mcp", JsonNode.Parse(await File.ReadAllTextAsync(RunnerFile(orders), Ct))?["mcpServers"]?["parley"]?["command"]?.GetValue<string>());
        Assert.Equal("agy", await CommandOfAsync(orders));
    }

    [Fact]
    public async Task Adding_an_agy_agent_whose_runner_folder_is_a_link_writes_nothing_through_it()
    {
        var orders = Checkout("orders");
        var elsewhere = Path.Combine(_root, "billing");

        Directory.CreateDirectory(elsewhere);
        LinkOrSkip(Path.Combine(orders, ".agents"), elsewhere);

        var entry = new EnrollmentEntry(orders, "orders", null, Unattended: true) { Enroll = true, Command = "agy" };

        _ = await Assert.ThrowsAnyAsync<Exception>(
            () => Enrolment.AddAsync(entry, "acme", Registry, Path.Combine(orders, "AGENTS.md"), Ct));

        Assert.Empty(Directory.GetFileSystemEntries(elsewhere));
        Assert.False(File.Exists(Path.Combine(orders, ".mcp.json")), "a refused enrolment wrote the launch configuration");
    }

    private static void LinkOrSkip(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Assert.Skip($"this machine will not create a symbolic link for a test ({refused.GetType().Name}).");
        }
    }
}

/// <summary>
/// What the plan decides for the runner's own server file, before anything is written.
/// </summary>
[Unit]
public sealed class AnAntigravityPlanTests
{
    private const string Plain = "{\n  \"mcpServers\": {\n    \"parley\": {\n      \"command\": \"parley-mcp\"\n    }\n  }\n}\n";

    private static readonly string Workspace = Path.Combine(Path.GetTempPath(), "parley-plan-orders");

    private static RepositoryPlan Describe(string? runnerFile, bool includes = true, string? command = "agy") =>
        EnrollmentPlan.Describe(
            new EnrollmentEntry(Workspace, "orders", null, Unattended: true) { Enroll = true, Command = command },
            launchConfiguration: null,
            instructions: null,
            nodeAlreadyLists: false,
            clientMcpConfiguration: runnerFile,
            includeClientMcpConfig: includes);

    [Fact]
    public void A_file_already_holding_the_plain_entry_is_left_unwritten()
    {
        var plan = Describe(Plain);

        Assert.Null(plan.ClientMcpConfiguration);
        Assert.Contains(".agents/mcp_config.json: already correct", plan.Notes);
    }

    [Fact]
    public void No_file_gets_one_holding_only_the_plain_entry()
    {
        var plan = Describe(null);

        Assert.Equal(Plain.ReplaceLineEndings(), plan.ClientMcpConfiguration?.ReplaceLineEndings());
        Assert.Contains(".agents/mcp_config.json: create the parley entry", plan.Notes);
    }

    [Fact]
    public void An_entry_that_starts_something_else_is_replaced_and_said()
    {
        var plan = Describe("{\"mcpServers\":{\"parley\":{\"command\":\"parley-mcp\",\"args\":[\"--x\"]}}}");

        Assert.NotNull(plan.ClientMcpConfiguration);
        Assert.Contains(plan.Notes, note => note.StartsWith(".agents/mcp_config.json: replace the parley entry", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"mcpServers\":[]}")]
    public void A_file_of_a_shape_this_cannot_merge_into_is_refused(string runnerFile) =>
        Assert.Throws<InvalidDataException>(() => Describe(runnerFile));

    [Fact]
    public void A_runner_with_no_file_of_its_own_gets_no_plan_for_one() =>
        Assert.Null(Describe(null, includes: false, command: null).ClientMcpConfiguration);
}
