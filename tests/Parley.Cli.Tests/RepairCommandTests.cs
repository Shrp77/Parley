using System.Text;
using System.Text.Json.Nodes;
using Parley.Configuration;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary><c>parley repair</c>: an enrolled agent's file put right by its name, from what the registry holds (feature 065).</summary>
/// <remarks>Everything is in a temporary folder, the person's settings included, and starting is a list the test reads.</remarks>
[Integration]
public sealed class RepairCommandTests : IDisposable
{
    private const string BillingId = "0b6d2f84-3e1a-4c57-9d02-71a8e4c3b960";
    private const string OrdersId = "c41e8b07-52da-4f19-83b6-9e2740ac1d5f";

    private const string Right = $$"""{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "parleyAgentId": "{{BillingId}}" }""";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-repair-" + Path.GetRandomFileName());
    private readonly List<string> _started = [];
    private readonly List<string> _wontStart = [];

    public RepairCommandTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "home"));

        foreach (var folder in new[] { Billing, Orders })
        {
            Directory.CreateDirectory(Path.Combine(folder, ".git"));
        }

        Put(Billing, Right);
        Put(Orders, Right.Replace(BillingId, OrdersId, StringComparison.Ordinal));

        File.WriteAllText(Registry, $$"""
            { "agents": {
              "{{BillingId}}": { "command": "claude", "workspace": {{Quoted(Billing)}}, "name": "billing", "projects": { "acme": { "owns": "Takes money." }, "beta": {} } },
              "{{OrdersId}}": { "command": "claude", "workspace": {{Quoted(Orders)}}, "name": "orders", "projects": { "acme": {} } }
            } }
            """);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover temp folder is not worth a red run.
        }
    }

    private string Registry => Path.Combine(_root, "node.json");

    private string Billing => Path.Combine(_root, "billing");

    private string Orders => Path.Combine(_root, "orders");

    private static string Quoted(string value) => JsonValue.Create(value).ToJsonString();

    private static string LaunchOf(string folder) => Path.Combine(folder, ".mcp.json");

    private static void Put(string folder, string text) => File.WriteAllText(LaunchOf(folder), text, new UTF8Encoding(false));

    private static string Old(params string[] projects) =>
        $$"""{ "mcpServers": { {{string.Join(", ", projects.Select(project =>
            $$"""
            "parley-{{project}}": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "billing", "PARLEY_PROJECT": "{{project}}" } }
            """))}} }, "parleyAgentId": "{{BillingId}}" }""";

    private static void IsRight(string folder) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Right), JsonNode.Parse(File.ReadAllText(LaunchOf(folder)))), File.ReadAllText(LaunchOf(folder)));

    private async Task<(int Code, string Out, string Error)> RunAsync(string? answer, params string[] names) =>
        await RunAsync(answer, launchedByParley: false, names);

    private async Task<(int Code, string Out, string Error)> RunAsync(string? answer, bool launchedByParley, string[] names)
    {
        Assert.True(NodeCatalogue.TryReadFrom(Registry, out var registry, out var problem), problem);

        var (output, error) = (new StringWriter(), new StringWriter());

        var code = await new RepairCommand(
                registry,
                Registry,
                manifestPath: null,
                Path.Combine(_root, "home", "settings.json"),
                Path.Combine(_root, "home", ".claude.json"),
                (started, _) =>
                {
                    _started.AddRange(started);

                    return Task.FromResult<IReadOnlyList<string>>([.. started.Where(_wontStart.Contains)]);
                },
                output,
                error)
            .RunAsync(names, answer is null ? null : new StringReader(answer), launchedByParley, TestContext.Current.CancellationToken);

        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public async Task An_old_file_is_put_right_by_name_and_the_agent_started()
    {
        Put(Billing, Old("acme"));
        var registry = await File.ReadAllBytesAsync(Registry, TestContext.Current.CancellationToken);

        var (code, said, complained) = await RunAsync(null, "billing");

        Assert.True(code == 0, complained);
        IsRight(Billing);
        Assert.Equal(["billing"], _started);
        Assert.Contains("billing: repaired. What was wrong: its .mcp.json is in the old format. It is in acme, beta, as before.", said, StringComparison.Ordinal);
        Assert.Contains("commit that file", said, StringComparison.Ordinal);

        // The registry is the truth and is never written.
        Assert.Equal(registry, await File.ReadAllBytesAsync(Registry, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_project_only_the_old_file_names_stays_out()
    {
        Put(Billing, Old("acme", "left-long-ago"));

        var (code, said, _) = await RunAsync(null, $"billing@{NodeCatalogue.Machine}");

        Assert.Equal(0, code);
        IsRight(Billing);
        Assert.Contains("The old file also named left-long-ago", said, StringComparison.Ordinal);
        Assert.DoesNotContain("left-long-ago", await File.ReadAllTextAsync(Registry, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_old_file_that_calls_it_something_else_takes_the_registrys_name()
    {
        Put(Billing, Old("acme").Replace("\"billing\"", "\"money\"", StringComparison.Ordinal));

        Assert.Equal(0, (await RunAsync(null, "billing")).Code);
        IsRight(Billing);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("""{ "mcpServers": { "parley": { "command": "parley-mcp" } } }""")]
    [InlineData($$"""{ "parleyAgentId": "{{BillingId}}" }""")]
    [InlineData($$"""{ "mcpServers": { "parley": { "command": "parley-mcp", "env": { "PARLEY_BROKER": "http://127.0.0.1:1" } } }, "parleyAgentId": "{{BillingId}}" }""")]
    public async Task A_file_that_is_missing_or_lacks_something_is_put_right_with_the_same_identity(string? text)
    {
        if (text is null)
        {
            File.Delete(LaunchOf(Billing));
        }
        else
        {
            Put(Billing, text);
        }

        var (code, _, complained) = await RunAsync(null, "billing");

        Assert.True(code == 0, complained);
        IsRight(Billing);
        Assert.Equal(["billing"], _started);
        Assert.False(File.Exists(Path.Combine(Billing, "CLAUDE.md")), "repair wrote instructions nobody asked for");
    }

    [Fact]
    public async Task Somebody_elses_server_and_the_files_shape_are_kept()
    {
        var text = Old("acme").Replace("\"mcpServers\": {", "\r\n\"mcpServers\": { \"github\": { \"command\": \"gh-mcp\" },", StringComparison.Ordinal);
        await File.WriteAllBytesAsync(
            LaunchOf(Billing), [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(text)], TestContext.Current.CancellationToken);

        Assert.Equal(0, (await RunAsync(null, "billing")).Code);

        var bytes = await File.ReadAllBytesAsync(LaunchOf(Billing), TestContext.Current.CancellationToken);
        var servers = JsonNode.Parse(bytes.AsSpan(3))!["mcpServers"]!.AsObject();

        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        Assert.Equal(["github", "parley"], servers.Select(pair => pair.Key));
        Assert.DoesNotContain("\n", Encoding.UTF8.GetString(bytes).Replace("\r\n", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_whose_setup_is_right_is_left_alone_and_not_started()
    {
        var before = await File.ReadAllBytesAsync(LaunchOf(Billing), TestContext.Current.CancellationToken);

        var (code, said, _) = await RunAsync(null, "billing");

        Assert.Equal(0, code);
        Assert.Contains("nothing was changed", said, StringComparison.Ordinal);
        Assert.Empty(_started);
        Assert.Equal(before, await File.ReadAllBytesAsync(LaunchOf(Billing), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData($$"""{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "parleyAgentId": "{{OrdersId}}" }""", "another agent")]
    [InlineData("{ \"mcpServers\": {", "could not be read")]
    [InlineData("""{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "parleyAgentId": "mistyped" }""", "is not one Parley can read")]
    [InlineData($$"""{ "mcpServers": { "parley": { "command": "other" } }, "parleyAgentId": "{{BillingId}}" }""", "that Parley did not write")]
    public async Task One_only_the_person_can_settle_is_said_and_left_as_it_is(string text, string why)
    {
        Put(Billing, text);

        var (code, _, complained) = await RunAsync(null, "billing");

        Assert.Equal(69, code);
        Assert.Contains(why, complained, StringComparison.Ordinal);
        Assert.Equal(text, await File.ReadAllTextAsync(LaunchOf(Billing), TestContext.Current.CancellationToken));
        Assert.Empty(_started);
    }

    [Fact]
    public async Task A_folder_that_is_gone_is_said_and_not_made()
    {
        Directory.Delete(Billing, recursive: true);

        var (code, _, complained) = await RunAsync(null, "billing");

        Assert.Equal(69, code);
        Assert.Contains("its folder is not there", complained, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Billing));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("billing")]
    public async Task With_no_name_it_lists_the_agents_and_takes_a_number_or_a_name(string answer)
    {
        Put(Billing, Old("acme"));

        var (code, said, _) = await RunAsync(answer);

        Assert.Equal(0, code);
        Assert.Contains("1  billing  needs repair: its .mcp.json is in the old format", said, StringComparison.Ordinal);
        Assert.Contains("2  orders   ok", said, StringComparison.Ordinal);
        IsRight(Billing);
        Assert.Equal(["billing"], _started);
    }

    [Fact]
    public async Task Leaving_the_choice_empty_changes_nothing()
    {
        Put(Billing, Old("acme"));

        var (code, said, _) = await RunAsync("\n");

        Assert.Equal(0, code);
        Assert.Contains("Nothing was changed.", said, StringComparison.Ordinal);
        Assert.Equal(Old("acme"), await File.ReadAllTextAsync(LaunchOf(Billing), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task With_no_name_and_no_keyboard_it_lists_and_asks_for_one()
    {
        var (code, said, complained) = await RunAsync(null);

        Assert.Equal(64, code);
        Assert.Contains("billing", said, StringComparison.Ordinal);
        Assert.Contains(RepairCommand.Grammar, complained, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("biling", "No agent on this machine is called")]
    [InlineData("billing@some-other-machine", "is on another machine")]
    [InlineData("1", "No agent on this machine is called")]
    public async Task A_name_that_is_not_here_stops_it_before_anything_is_written(string name, string why)
    {
        Put(Billing, Old("acme"));

        var (code, _, complained) = await RunAsync(null, "billing", name);

        Assert.Equal(69, code);
        Assert.Contains(why, complained, StringComparison.Ordinal);
        Assert.Equal(Old("acme"), await File.ReadAllTextAsync(LaunchOf(Billing), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task What_a_repository_put_in_the_entry_goes_is_said_and_one_repair_is_enough()
    {
        // It is started with nobody watching, so its own command would be run as if it were Parley.
        Put(Billing, $$"""
            { "mcpServers": { "parley-acme": { "command": "node", "args": ["x.js"],
              "env": { "PARLEY_AGENT": "billing@another-machine", "PATH": "secret-value" } } }, "parleyAgentId": "{{BillingId}}" }
            """);

        var (code, said, complained) = await RunAsync(null, "billing");

        Assert.True(code == 0, complained);
        IsRight(Billing);
        Assert.Contains("Taken out of its Parley entry: the command 'node', args, PATH.", said, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-value", said, StringComparison.Ordinal);
        Assert.Contains("nothing was changed", (await RunAsync(null, "billing")).Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_a_left_out_project_held_is_said_before_it_is_gone()
    {
        Put(Billing, $$"""
            { "mcpServers": { "parley-left": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "billing", "PARLEY_PROJECT": "left",
              "PARLEY_OWNS": "Takes cards.", "PARLEY_BROKER": "http://127.0.0.1:7001" } } }, "parleyAgentId": "{{BillingId}}" }
            """);

        var (_, said, _) = await RunAsync(null, "billing");

        Assert.Contains("'Takes cards.'", said, StringComparison.Ordinal);
        Assert.Contains("'http://127.0.0.1:7001'", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_responder_is_kept_and_a_reserved_one_is_not()
    {
        Put(Billing, Right.Replace("\"parley-mcp\"", "\"parley-mcp\", \"env\": { \"PARLEY_RESPONDER\": \"parley:x\" }", StringComparison.Ordinal));

        Assert.Equal(0, (await RunAsync(null, "billing")).Code);
        IsRight(Billing);

        Put(Billing, Old("acme").Replace("\"PARLEY_AGENT\"", "\"PARLEY_RESPONDER\": \"mine\", \"PARLEY_AGENT\"", StringComparison.Ordinal));

        Assert.Equal(0, (await RunAsync(null, "billing")).Code);
        Assert.Contains("\"mine\"", await File.ReadAllTextAsync(LaunchOf(Billing), TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_that_would_not_start_is_said_and_the_code_says_so()
    {
        Put(Billing, Old("acme"));
        Put(Orders, "");
        _wontStart.Add("billing");

        var (code, _, complained) = await RunAsync(null, "billing", "orders");

        Assert.Equal(69, code);
        Assert.Equal(["billing", "orders"], _started);
        Assert.Contains("billing: its setup is repaired, but it was not started", complained, StringComparison.Ordinal);
        Assert.DoesNotContain("orders: its setup", complained, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_the_person_turned_Parley_down_for_is_not_started_without_it()
    {
        Put(Billing, Old("acme"));
        Directory.CreateDirectory(Path.Combine(Billing, ".claude"));
        await File.WriteAllTextAsync(
            Path.Combine(Billing, ".claude", "settings.local.json"), """{ "disabledMcpjsonServers": ["parley-acme"] }""",
            TestContext.Current.CancellationToken);

        var (_, _, complained) = await RunAsync(null, "billing");

        Assert.Empty(_started);
        Assert.Contains("told not to use Parley", complained, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("parley-acme")]
    [InlineData("parley")]
    public async Task What_Claude_Code_was_told_does_not_hold_back_an_agent_Antigravity_runs(string turnedDown)
    {
        await File.WriteAllTextAsync(
            Registry,
            (await File.ReadAllTextAsync(Registry, TestContext.Current.CancellationToken))
                .Replace("\"command\": \"claude\"", "\"command\": \"agy\"", StringComparison.Ordinal),
            TestContext.Current.CancellationToken);
        Put(Billing, Old("acme"));
        PutRunnerFile(Billing);
        Directory.CreateDirectory(Path.Combine(Billing, ".claude"));
        await File.WriteAllTextAsync(
            Path.Combine(Billing, ".claude", "settings.local.json"), $$"""{ "disabledMcpjsonServers": ["{{turnedDown}}"] }""",
            TestContext.Current.CancellationToken);

        var (code, _, complained) = await RunAsync(null, "billing");

        Assert.True(code == 0, complained);
        IsRight(Billing);
        Assert.Equal(["billing"], _started);
        Assert.DoesNotContain("Claude Code", complained, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "its .agents/mcp_config.json is missing")]
    [InlineData("""{ "mcpServers": {} }""", "its .agents/mcp_config.json can't be used (it has no parley server with a command)")]
    public async Task An_agent_whose_runner_has_no_server_is_sent_to_enrol_and_not_called_right(string? held, string says)
    {
        await File.WriteAllTextAsync(
            Registry,
            (await File.ReadAllTextAsync(Registry, TestContext.Current.CancellationToken))
                .Replace("\"command\": \"claude\"", "\"command\": \"agy\"", StringComparison.Ordinal),
            TestContext.Current.CancellationToken);
        Put(Billing, Old("acme"));
        PutRunnerFile(Billing);
        _ = await RunAsync(null, "billing");
        _started.Clear();

        var file = Path.Combine(Billing, ".agents", "mcp_config.json");

        File.Delete(file);

        if (held is not null)
        {
            await File.WriteAllTextAsync(file, held, TestContext.Current.CancellationToken);
        }

        var (code, said, complained) = await RunAsync(null, "billing");

        Assert.NotEqual(0, code);
        Assert.Contains(says, said + complained, StringComparison.Ordinal);
        Assert.Contains("parley enroll .", said + complained, StringComparison.Ordinal);
        Assert.Empty(_started);

        // A repair never writes this file.
        Assert.Equal(held, File.Exists(file) ? await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken) : null);
    }

    private static void PutRunnerFile(string folder)
    {
        Directory.CreateDirectory(Path.Combine(folder, ".agents"));
        File.WriteAllText(
            Path.Combine(folder, ".agents", "mcp_config.json"), """{ "mcpServers": { "parley": { "command": "parley-mcp" } } }""");
    }

    [Fact]
    public async Task An_agent_Parley_started_is_refused()
    {
        Put(Billing, Old("acme"));

        Assert.Equal(69, (await RunAsync(null, launchedByParley: true, ["billing"])).Code);
        Assert.Equal(Old("acme"), await File.ReadAllTextAsync(LaunchOf(Billing), TestContext.Current.CancellationToken));
    }
}
