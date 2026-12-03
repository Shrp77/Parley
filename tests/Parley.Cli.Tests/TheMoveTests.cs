using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Parley.Broker;
using Parley.Configuration;
using Parley.Core;
using Parley.Setup;
using Parley.Store;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// <c>parley enroll --move</c> on the fixture in feature 034's <c>quickstart.md</c> §6, steps 1 to 6: repositories in no,
/// one and two projects, one with different names, one unreadable, one with other servers and a byte-order mark, and one
/// with old permission rules.
/// </summary>
/// <remarks>
/// <para>
/// <b>Held to the bytes on disk.</b> The move edits files people commit, so "the plan changed nothing", "a repository it
/// stopped is as it was" and "a second run changes nothing" are each a comparison of every file's bytes, never of what the
/// command printed.
/// </para>
/// <para>
/// <b>Run through <c>parley enroll</c>'s own command, in process</b>, against a registry and checkouts in a temporary
/// folder. The projects have no endpoint, so nothing reaches a broker. The person's own settings file is a temporary one
/// passed in, never the developer's.
/// </para>
/// </remarks>
[Integration]
public sealed class TheMoveTests : IDisposable
{
    private const string OrdersId = "c41e8b07-52da-4f19-83b6-9e2740ac1d5f";
    private const string InfraId = "7f3a1c92-0b4d-4e88-9a15-2c6e0d3b5471";
    private const string BillingId = "0b6d2f84-3e1a-4c57-9d02-71a8e4c3b960";
    private const string InventoryId = "5e9a7c13-8f24-4b6e-a0d1-c3f7298e4b15";
    private const string SplitId = "a2c4e6f8-1b3d-4f57-8a9c-0e2d4f6b8a1c";
    private const string BrokenId = "d1e2f3a4-b5c6-4d7e-8f90-a1b2c3d4e5f6";

    private const string Remote = "http://127.0.0.1:19240";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-the-move-" + Path.GetRandomFileName());

    public TheMoveTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A store's pooled connection can still hold its file; a leftover temp folder is not worth a red run.
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Machine => NodeCatalogue.Machine;

    private string Registry => Path.Combine(_root, "node.json");

    private string HomeSettings => Path.Combine(_root, "home", "settings.json");

    // The person's Claude Code state file, a temporary one passed in: never the developer's ~/.claude.json.
    private string ClientState => Path.Combine(_root, "home", ".claude.json");

    private IReadOnlyList<ProjectSettings> Projects =>
    [
        new(ProjectName.Create("acme"), Path.Combine(_root, "acme.db"), string.Empty, null),
    ];

    private string Orders => Path.Combine(_root, "orders");

    private string Infra => Path.Combine(_root, "infra");

    private string Billing => Path.Combine(_root, "billing");

    private string Inventory => Path.Combine(_root, "inventory");

    private string Split => Path.Combine(_root, "split");

    private string Broken => Path.Combine(_root, "broken");

    private static AgentIdentity Id(string text) => AgentIdentity.Read(text);

    // ---- the fixture ----

    /// <summary>Writes quickstart §6's machine: six checkouts, each listed in an old registry line.</summary>
    private void Fixture()
    {
        Checkout(Orders, """
            {
              "mcpServers": {
                "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders", "PARLEY_PROJECT": "acme", "PARLEY_OWNS": "Takes orders." } }
              },
              "parleyAgentId": "c41e8b07-52da-4f19-83b6-9e2740ac1d5f"
            }

            """);

        Write(Path.Combine(Orders, ".claude", "settings.local.json"), """
            { "permissions": { "allow": ["mcp__parley-acme__*", "Bash(ls)"] }, "enabledMcpjsonServers": ["parley-acme"] }
            """);

        Checkout(Infra, $$"""
            {
              "mcpServers": {
                "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "infra", "PARLEY_OWNS": "Answers questions about the network." } },
                "parley-beta": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "infra", "PARLEY_OWNS": "Answers questions about DNS.", "PARLEY_BROKER": "{{Remote}}" } }
              },
              "parleyAgentId": "7f3a1c92-0b4d-4e88-9a15-2c6e0d3b5471"
            }

            """);

        // Other servers, an unknown key, a byte-order mark and CRLF line endings: all the person's, all kept.
        var billing = """
            {
              "mcpServers": {
                "github": { "command": "gh-mcp", "args": ["--read-only"] },
                "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "billing" } },
                "search": { "command": "search-mcp" }
              },
              "x-note": "kept",
              "parleyAgentId": "0b6d2f84-3e1a-4c57-9d02-71a8e4c3b960"
            }

            """.ReplaceLineEndings("\r\n");

        Directory.CreateDirectory(Path.Combine(Billing, ".git"));
        File.WriteAllBytes(Path.Combine(Billing, ".mcp.json"), [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(billing)]);

        // In no project: an unnamed entry naming its agent and nothing else.
        Checkout(Inventory, """
            {
              "mcpServers": {
                "parley": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "inventory" } }
              },
              "parleyAgentId": "5e9a7c13-8f24-4b6e-a0d1-c3f7298e4b15"
            }

            """);

        Checkout(Split, """
            {
              "mcpServers": {
                "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "split-a" } },
                "parley-beta": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "split-b" } }
              },
              "parleyAgentId": "a2c4e6f8-1b3d-4f57-8a9c-0e2d4f6b8a1c"
            }

            """);

        Checkout(Broken, "{ \"mcpServers\": { \"parley-acme\": ");

        OldLines((OrdersId, Orders), (InfraId, Infra), (BillingId, Billing), (InventoryId, Inventory), (SplitId, Split),
            (BrokenId, Broken));
    }

    private static void Checkout(string folder, string launch)
    {
        Directory.CreateDirectory(Path.Combine(folder, ".git"));
        Write(Path.Combine(folder, ".mcp.json"), launch);
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>A registry written as a version before the move wrote it: a command and a folder, and no name.</summary>
    private void OldLines(params (string Id, string Workspace)[] lines)
    {
        var agents = new JsonObject();

        foreach (var (id, workspace) in lines)
        {
            agents.Add(id, JsonNode.Parse($$"""{ "command": "claude", "workspace": {{JsonValue.Create(workspace).ToJsonString()}}, "kept": true }"""));
        }

        File.WriteAllText(Registry, new JsonObject { ["agents"] = agents }.ToJsonString());
    }

    /// <summary>Every file the move could touch, by path, with its bytes.</summary>
    /// <remarks>
    /// Not the move's own lock file beside the registry: empty, holding nothing a person wrote, and left in place on
    /// purpose (<c>Move.MoveHoldAsync</c>).
    /// </remarks>
    private Dictionary<string, string> Snapshot() =>
        Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)
            .Where(path => !path.EndsWith(".db", StringComparison.Ordinal)
                           && !path.EndsWith(".lock", StringComparison.Ordinal)
                           && !path.Contains("-wal", StringComparison.Ordinal)
                           && !path.Contains("-shm", StringComparison.Ordinal))
            .ToDictionary(path => path, path => Convert.ToBase64String(File.ReadAllBytes(path)), StringComparer.Ordinal);

    private async Task<(int Code, string Out, string Error)> MoveAsync(params string[] arguments)
    {
        var apply = arguments.Contains("--apply");
        var output = new StringWriter();
        var error = new StringWriter();

        var code = await EnrollCommand.RunAsync(
            [.. arguments.Where(argument => argument is not "--apply")],
            selectAll: null,
            new Resolved(Registry, ValueSource.Argument),
            output,
            error,
            Ct,
            Projects,
            move: true,
            apply: apply,
            userSettings: HomeSettings,
            clientState: ClientState);

        return (code, output.ToString(), error.ToString());
    }

    private NodeCatalogue ReadRegistry()
    {
        Assert.True(NodeCatalogue.TryReadFrom(Registry, out var registry, out var problem), problem);

        return registry;
    }

    private static JsonObject Launch(string folder) =>
        StrictJson.Parse(StrictJson.ReadFile(Path.Combine(folder, ".mcp.json")))!.AsObject();

    // ---- step 1: the plan ----

    [Fact]
    public async Task The_plan_says_what_it_would_do_and_changes_nothing()
    {
        Fixture();
        var before = Snapshot();

        var (code, said, complained) = await MoveAsync();

        Assert.True(code == Move.PlanHasWork, $"exit {code}\n{complained}\n{said}");
        Assert.Equal(before, Snapshot());

        Assert.Contains("parley-acme, parley-beta -> one entry", said, StringComparison.Ordinal);
        Assert.Contains("records: infra, in acme and beta, with their lines", said, StringComparison.Ordinal);
        Assert.Contains($"will ask {Remote} whether it serves beta, and include it there only if it does", said, StringComparison.Ordinal);
        Assert.Contains("records: inventory, in no project", said, StringComparison.Ordinal);
        Assert.Contains("has different names (split-a in acme, split-b in beta): stopped", said, StringComparison.Ordinal);
        Assert.Contains("could not read .mcp.json", said, StringComparison.Ordinal);
        Assert.Contains(
            $"you must: re-allow mcp__parley-acme__* in {Path.Combine(".claude", "settings.local.json")} as mcp__parley__*",
            said, StringComparison.Ordinal);
        Assert.Contains(
            $"will edit: {Path.Combine(".claude", "settings.local.json")}, enabledMcpjsonServers: parley-acme -> parley",
            said, StringComparison.Ordinal);
        Assert.DoesNotContain("approve the parley server", said, StringComparison.Ordinal);
        Assert.Contains("4 of 6 can move. Agents here stay unenrolled until they do.", said, StringComparison.Ordinal);
        Assert.Contains("Nothing was changed.", said, StringComparison.Ordinal);
    }

    // ---- step 2: the apply ----

    [Fact]
    public async Task Applying_moves_what_it_can_and_leaves_the_rest_exactly_as_they_were()
    {
        Fixture();
        var before = Snapshot();

        var (code, said, complained) = await MoveAsync("--apply");

        // Two were stopped, so the run says so; the four it could move are moved all the same.
        Assert.True(code == 78, $"exit {code}\n{complained}\n{said}");
        Assert.Contains("4 of 6 moved.", said, StringComparison.Ordinal);

        var registry = ReadRegistry();

        Assert.Equal("orders", registry.NameOf(Id(OrdersId)));
        Assert.Equal("Takes orders.", registry.ProjectsOf(Id(OrdersId))["acme"].Owns);

        Assert.Equal("infra", registry.NameOf(Id(InfraId)));
        // Beta's address is in the file and nothing answers there, so it is not recorded (FR-016), and the run says what to
        // run once that broker serves beta.
        Assert.Equal(["acme"], registry.ProjectsOf(Id(InfraId)).Keys.Order(StringComparer.Ordinal));
        Assert.Equal("Answers questions about the network.", registry.ProjectsOf(Id(InfraId))["acme"].Owns);
        Assert.Null(registry.ProjectsOf(Id(InfraId))["acme"].Broker);
        Assert.Contains("not included in beta: ", said, StringComparison.Ordinal);
        Assert.Contains($"--into beta --broker {Remote}", said, StringComparison.Ordinal);
        Assert.Contains("its ownership line there was: Answers questions about DNS.", said, StringComparison.Ordinal);

        Assert.Equal("billing", registry.NameOf(Id(BillingId)));
        Assert.Null(registry.ProjectsOf(Id(BillingId))["acme"].Owns);

        Assert.Equal("inventory", registry.NameOf(Id(InventoryId)));
        Assert.Empty(registry.ProjectsOf(Id(InventoryId)));

        // Each moved file holds one plain entry and its identity.
        foreach (var (folder, id) in new[] { (Orders, OrdersId), (Infra, InfraId), (Inventory, InventoryId) })
        {
            var launch = Launch(folder);

            Assert.True(
                JsonNode.DeepEquals(
                    JsonNode.Parse($$"""{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "parleyAgentId": "{{id}}" }"""),
                    launch),
                launch.ToJsonString());
        }

        // The person's other servers, unknown key, byte-order mark and line endings, and the entry where the old one was.
        var bytes = File.ReadAllBytes(Path.Combine(Billing, ".mcp.json"));
        var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        var billing = Launch(Billing);

        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        Assert.DoesNotContain("\n", text.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.EndsWith("\r\n", text, StringComparison.Ordinal);
        Assert.Equal(["github", "parley", "search"], billing["mcpServers"]!.AsObject().Select(pair => pair.Key));
        Assert.Equal("--read-only", billing["mcpServers"]!["github"]!["args"]![0]!.GetValue<string>());
        Assert.Equal("kept", billing["x-note"]!.GetValue<string>());

        // What it stopped is byte for byte what it was: the file, and its line in the registry.
        Assert.Equal(before[Path.Combine(Split, ".mcp.json")], Snapshot()[Path.Combine(Split, ".mcp.json")]);
        Assert.Equal(before[Path.Combine(Broken, ".mcp.json")], Snapshot()[Path.Combine(Broken, ".mcp.json")]);
        Assert.NotNull(registry.ProblemOf(Id(SplitId)));
        Assert.NotNull(registry.ProblemOf(Id(BrokenId)));

        // Permission rules are reported, never edited; the server approval is renamed with the entry (the owner,
        // 2026-12-01); and unknown members of a line are kept.
        var settings = StrictJson.Parse(File.ReadAllText(Path.Combine(Orders, ".claude", "settings.local.json")))!;

        Assert.Equal(
            ["mcp__parley-acme__*", "Bash(ls)"],
            settings["permissions"]!["allow"]!.AsArray().Select(rule => rule!.GetValue<string>()));
        Assert.Equal(["parley"], settings["enabledMcpjsonServers"]!.AsArray().Select(server => server!.GetValue<string>()));
        Assert.True(
            StrictJson.Parse(File.ReadAllText(Registry))!["agents"]![OrdersId]!["kept"]!.GetValue<bool>(),
            "the move replaced the line rather than upgrading it in place");
    }

    // ---- each refusal leaves every file byte for byte (FR-021; review, lens 3, PR #122) ----

    /// <summary>Applies the move and holds that it stopped, saying why, with every file as it was.</summary>
    /// <param name="why">Words the refusal says.</param>
    /// <param name="wholeMachine">True to move every checkout the registry lists, false to name orders' folder.</param>
    private async Task AssertStoppedAsync(string why, bool wholeMachine = false)
    {
        var before = Snapshot();

        var (code, said, complained) = wholeMachine ? await MoveAsync("--apply") : await MoveAsync(Orders, "--apply");

        Assert.True(code == 78, $"exit {code}\n{complained}\n{said}");
        Assert.Contains(why, said + complained, StringComparison.Ordinal);
        Assert.Equal(before, Snapshot());
    }

    private void Orders_(string servers, bool identity = true) =>
        Checkout(Orders, identity
            ? $$"""{ "mcpServers": {{servers}}, "parleyAgentId": "{{OrdersId}}" }"""
            : $$"""{ "mcpServers": {{servers}} }""");

    [Fact]
    public async Task Entries_that_differ_in_more_than_their_project_stop_it()
    {
        Orders_("""{ "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders" } }, "parley-beta": { "command": "parley-mcp", "type": "stdio", "env": { "PARLEY_AGENT": "orders" } } }""");
        OldLines((OrdersId, Orders));

        await AssertStoppedAsync("its Parley entries differ in more than the project each names");
    }

    [Fact]
    public async Task An_old_key_that_does_not_start_the_adapter_stops_it()
    {
        Orders_("""{ "parley-acme": { "command": "somebody-elses-server" } }""");
        OldLines((OrdersId, Orders));

        await AssertStoppedAsync("entry does not start Parley's adapter");
    }

    [Fact]
    public async Task A_key_and_an_environment_naming_different_projects_stop_it()
    {
        Orders_("""{ "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders", "PARLEY_PROJECT": "beta" } } }""");
        OldLines((OrdersId, Orders));

        await AssertStoppedAsync("names one project in its key and another in its environment");
    }

    [Fact]
    public async Task An_identity_this_machine_lists_at_another_folder_stops_it()
    {
        Orders_("""{ "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders" } } }""");
        OldLines((OrdersId, Path.Combine(_root, "elsewhere", "orders")));

        await AssertStoppedAsync("this machine lists that agent at");
    }

    [Fact]
    public async Task Two_entries_naming_one_project_stop_it()
    {
        Orders_("""{ "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders" } }, "parley": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders", "PARLEY_PROJECT": "acme" } } }""");
        OldLines((OrdersId, Orders));

        await AssertStoppedAsync("two of its entries name acme");
    }

    [Fact]
    public async Task An_entry_spelling_one_variable_twice_in_different_case_stops_it()
    {
        // Which spelling a process sees depends on the platform, so the move does not choose (LaunchEntries.Text).
        Orders_("""{ "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders", "parley_agent": "billing" } } }""");
        OldLines((OrdersId, Orders));

        await AssertStoppedAsync("sets PARLEY_AGENT more than once, in different case");
    }

    [Fact]
    public async Task An_entry_choosing_the_registry_stops_it()
    {
        Orders_("""{ "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders", "PARLEY_NODE_CONFIG": "x" } } }""");
        OldLines((OrdersId, Orders));

        await AssertStoppedAsync("sets PARLEY_NODE_CONFIG, which this version refuses to start from");
    }

    [Fact]
    public async Task A_file_naming_another_identity_than_the_registry_lists_there_stops_it()
    {
        Checkout(Orders, $$"""{ "mcpServers": { "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders" } } }, "parleyAgentId": "{{InfraId}}" }""");
        OldLines((OrdersId, Orders));

        await AssertStoppedAsync($"its .mcp.json says it is {InfraId}, and this machine lists the folder as {OrdersId}", wholeMachine: true);
    }

    [Fact]
    public async Task An_ownership_line_this_version_cannot_keep_stops_it()
    {
        Orders_("""{ "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders", "PARLEY_OWNS": "Takes\u0007orders." } } }""");
        OldLines((OrdersId, Orders));

        await AssertStoppedAsync("its line in acme is not one this version can keep");
    }

    [Fact]
    public async Task A_listed_folder_whose_file_holds_no_identity_stops_it()
    {
        Orders_("""{ "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders" } } }""", identity: false);
        OldLines((OrdersId, Orders));

        await AssertStoppedAsync("holds no parleyAgentId, so this machine cannot tell it is the agent it lists there", wholeMachine: true);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("identity")]
    public async Task A_repository_changed_between_the_plan_and_its_apply_is_left_as_it_now_is(string changed)
    {
        Orders_("""{ "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders" } } }""");
        OldLines((OrdersId, Orders));

        var output = new StringWriter();
        Dictionary<string, string>? after = null;

        var code = await Move.RunAsync(
            Orders, null, apply: true, Registry, Projects, null, null, output, output, Ct,
            beforeApply: _ =>
            {
                if (changed == "name")
                {
                    Orders_("""{ "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "shipping" } } }""");
                }
                else
                {
                    Checkout(Orders, $$"""{ "mcpServers": { "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders" } } }, "parleyAgentId": "{{InfraId}}" }""");
                }

                after = Snapshot();

                return Task.CompletedTask;
            });

        Assert.True(code == 78, output.ToString());
        Assert.Contains($"its {changed} changed since the plan. Run the move again", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(after, Snapshot());
    }

    [Theory]
    [InlineData(null, "http://127.0.0.1:19241")]
    [InlineData(Remote, "http://127.0.0.1:19241")]
    public async Task An_address_added_or_changed_between_the_plan_and_its_apply_is_refused_and_nothing_written(
        string? planned, string now)
    {
        // Only the addresses the move asked about may be recorded (FR-016): one that appears or changes after the asking
        // was recorded unasked (review, lens 1, round 2, PR #122).
        string Entry(string? address) => address is null
            ? """{ "parley-beta": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders" } } }"""
            : $$"""{ "parley-beta": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders", "PARLEY_BROKER": "{{address}}" } } }""";

        Orders_(Entry(planned));
        OldLines((OrdersId, Orders));

        var output = new StringWriter();
        Dictionary<string, string>? after = null;

        var code = await Move.RunAsync(
            Orders, null, apply: true, Registry, Projects, null, null, output, output, Ct,
            beforeApply: _ =>
            {
                Orders_(Entry(now));
                after = Snapshot();

                return Task.CompletedTask;
            });

        Assert.True(code == 78, output.ToString());
        Assert.Contains("its addresses changed since the plan. Run the move again", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(after, Snapshot());
    }

    [Fact]
    public async Task The_ownership_line_printed_for_a_dropped_address_is_the_one_the_file_held_when_it_was_moved()
    {
        // Printed from the first plan, it could be a line the file no longer held (review, lens 1, round 3).
        string Entry(string owns) =>
            $$"""{ "parley-beta": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders", "PARLEY_OWNS": "{{owns}}", "PARLEY_BROKER": "{{Remote}}" } } }""";

        Orders_(Entry("Takes orders."));
        OldLines((OrdersId, Orders));

        var output = new StringWriter();

        var code = await Move.RunAsync(
            Orders, null, apply: true, Registry, Projects, null, null, output, output, Ct,
            beforeApply: _ =>
            {
                Orders_(Entry("Takes orders and returns."));

                return Task.CompletedTask;
            });

        Assert.True(code == 0, output.ToString());
        Assert.Contains("its ownership line there was: Takes orders and returns.", output.ToString(), StringComparison.Ordinal);
    }

    // ---- a key spelled another way is the same agent to every writer (review, lens 1, round 2, PR #122) ----

    private string[] Keys() =>
        [.. StrictJson.Parse(File.ReadAllText(Registry))!["agents"]!.AsObject().Select(pair => pair.Key)];

    [Fact]
    public async Task An_upper_case_old_key_is_moved_into_one_entry_under_its_canonical_key()
    {
        // Every writer looked the agent up by its lower-case key, so the move added a second entry beside the hand-edited
        // one, and the reader then refused the whole registry as naming one agent twice.
        Orders_("""{ "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders" } } }""");
        OldLines((OrdersId.ToUpperInvariant(), Orders));

        var (code, said, complained) = await MoveAsync("--apply");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        Assert.Equal([OrdersId], Keys());
        Assert.Equal("orders", ReadRegistry().NameOf(Id(OrdersId)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_agent_under_two_spellings_is_refused_plainly_in_either_order(bool upperFirst)
    {
        // The move exited 127 with an unhandled exception when the upper-case key came first (review, round 3).
        Orders_("""{ "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders" } } }""");
        var line = $$"""{ "command": "claude", "workspace": {{JsonValue.Create(Orders).ToJsonString()}} }""";
        var (first, second) = upperFirst ? (OrdersId.ToUpperInvariant(), OrdersId) : (OrdersId, OrdersId.ToUpperInvariant());

        File.WriteAllText(Registry, $$"""{ "agents": { "{{first}}": {{line}}, "{{second}}": {{line}} } }""");
        var before = Snapshot();

        var (code, said, complained) = await MoveAsync("--apply");

        Assert.True(code == 78, $"exit {code}\n{complained}\n{said}");
        Assert.Contains("cannot be read as this machine's Agents registry", complained, StringComparison.Ordinal);
        Assert.Equal(before, Snapshot());

        // And the bulk enrol says why in its own words.
        var error = new StringWriter();
        var enrolled = await EnrollCommand.RunAsync(
            [Orders], selectAll: null, new Resolved(Registry, ValueSource.Argument), new StringWriter(), error, Ct, Projects);

        Assert.True(enrolled == 78, error.ToString());
        Assert.Contains("more than once, under keys that differ only in case or spacing", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task Enrolling_a_checkout_listed_under_an_upper_case_key_finds_it_and_writes_the_key_canonically()
    {
        Orders_("""{ "parley": { "command": "parley-mcp" } }""");
        File.WriteAllText(Registry, $$"""
            { "agents": { "{{OrdersId.ToUpperInvariant()}}": { "name": "orders", "command": "claude", "workspace": {{JsonValue.Create(Orders).ToJsonString()}}, "projects": {} } } }
            """);

        var output = new StringWriter();
        var error = new StringWriter();

        var code = await EnrollCommand.RunAsync(
            [Orders], selectAll: null, new Resolved(Registry, ValueSource.Argument), output, error, Ct, Projects);

        Assert.True(code == 0, $"exit {code}\n{error}\n{output}");
        Assert.DoesNotContain("already called", error.ToString() + output, StringComparison.Ordinal);

        // One entry, the same agent's: written canonically when anything was written, left as it was when nothing was.
        Assert.Equal(Id(OrdersId), Id(Assert.Single(Keys())));
        Assert.Equal("orders", ReadRegistry().NameOf(Id(OrdersId)));
    }

    [Fact]
    public async Task Enrolling_under_another_name_a_checkout_listed_under_an_upper_case_key_is_refused_as_that_agent()
    {
        // Enrol's own lookup and HeldByAnother compared the key's text: with another name, nothing matched, and a second
        // entry for the same agent was written beside the first.
        Orders_("""{ "parley": { "command": "parley-mcp" } }""");
        File.WriteAllText(Registry, $$"""
            { "agents": { "{{OrdersId.ToUpperInvariant()}}": { "name": "orders", "command": "claude", "workspace": {{JsonValue.Create(Orders).ToJsonString()}}, "projects": {} } } }
            """);
        var before = File.ReadAllBytes(Registry);

        var output = new StringWriter();
        var error = new StringWriter();

        var code = await EnrollCommand.RunAsync(
            [Orders, "--name", "shipping"], selectAll: null, new Resolved(Registry, ValueSource.Argument), output, error, Ct, Projects);

        Assert.True(code == 78, $"exit {code}\n{error}\n{output}");
        Assert.Contains("this agent is already called 'orders'", error.ToString() + output, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(Registry));
    }

    [Fact]
    public async Task A_move_that_would_make_the_registry_too_large_to_read_moves_what_fits_and_refuses_the_rest()
    {
        // Two old checkouts with 600,000-character lines moved fine and left node.json too large for any reader, with the
        // lines by then kept nowhere else (review, round 4, PR #122).
        var line = new string('x', 600_000);

        foreach (var (folder, id, name) in new[] { (Orders, OrdersId, "orders"), (Infra, InfraId, "infra") })
        {
            Checkout(folder, $$"""
                { "mcpServers": { "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "{{name}}", "PARLEY_OWNS": "{{line}}" } } },
                  "parleyAgentId": "{{id}}" }
                """);
        }

        OldLines((OrdersId, Orders), (InfraId, Infra));
        var before = Snapshot();

        var (code, said, complained) = await MoveAsync("--apply");

        Assert.True(code == 78, $"exit {code}\n{complained}");
        Assert.Contains("1 of 2 moved.", said, StringComparison.Ordinal);
        Assert.Contains("more than the 1048576 Parley reads from one file", complained, StringComparison.Ordinal);

        var registry = ReadRegistry();
        var moved = registry.ProjectsOf(Id(OrdersId)).ContainsKey("acme") ? Orders : Infra;
        var refused = moved == Orders ? Infra : Orders;

        Assert.Equal(line, registry.ProjectsOf(Id(moved == Orders ? OrdersId : InfraId))["acme"].Owns);
        Assert.Equal(before[Path.Combine(refused, ".mcp.json")], Snapshot()[Path.Combine(refused, ".mcp.json")]);
    }

    // ---- one move at a time, on a machine with no root too (review, lens 1, PR #122) ----

    [Fact]
    public async Task A_move_while_another_holds_the_registry_changes_nothing_and_says_so()
    {
        Fixture();
        var before = Snapshot();

        // What a second `--move --apply` on this machine holds for its whole run.
        await using (new FileStream(Registry + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var (code, said, complained) = await MoveAsync("--apply");

            Assert.True(code == 78, $"exit {code}\n{complained}\n{said}");
            Assert.Contains("Another enrolment or move is changing this machine's registry", complained, StringComparison.Ordinal);
        }

        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task A_link_planted_at_the_moves_lock_is_refused_and_not_followed()
    {
        // The lock was opened by plain path with OpenOrCreate, which follows a link (review, lens 2, round 2, PR #122).
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs a privilege on Windows that a test run need not have.");

        Fixture();

        var victim = Path.Combine(_root, "elsewhere", "victim.txt");

        Write(victim, "kept");
        _ = File.CreateSymbolicLink(Registry + ".lock", victim);

        var before = Snapshot();
        var (code, said, complained) = await MoveAsync("--apply");

        Assert.True(code == 78, $"exit {code}\n{complained}\n{said}");
        Assert.Contains("is a link", complained, StringComparison.Ordinal);
        Assert.Equal("kept", File.ReadAllText(victim));
        Assert.Equal(before, Snapshot());
    }

    // ---- an address in an old entry is recorded only once its broker confirms the project (FR-016) ----

    /// <summary>A checkout whose one old entry reaches a project at an address.</summary>
    /// <remarks>A loopback test broker's seat says it serves <c>test</c>.</remarks>
    private void Reaching(string project, string address)
    {
        Checkout(Infra, $$"""
            { "mcpServers": { "parley-{{project}}": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "infra", "PARLEY_BROKER": "{{address}}" } } },
              "parleyAgentId": "{{InfraId}}" }
            """);
        OldLines((InfraId, Infra));
    }

    [Fact]
    public async Task An_address_its_broker_confirms_is_recorded()
    {
        await using var served = ServedProject.Start("test", Path.Combine(_root, "test.db"), null);
        var address = served.Settings.Endpoint!;

        Reaching("test", address);

        var (code, said, complained) = await MoveAsync(Infra, "--apply");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        Assert.Equal(address, ReadRegistry().ProjectsOf(Id(InfraId))["test"].Broker);
        Assert.DoesNotContain("not included", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_address_whose_broker_serves_another_project_is_not_recorded()
    {
        // A committed file pointing beta at somebody else's broker: that broker's own seat says it serves another project.
        await using var served = ServedProject.Start("test", Path.Combine(_root, "test.db"), null);
        var address = served.Settings.Endpoint!;

        Reaching("beta", address);

        var (code, said, complained) = await MoveAsync(Infra, "--apply");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        Assert.Empty(ReadRegistry().ProjectsOf(Id(InfraId)));
        Assert.Contains("not included in beta: ", said, StringComparison.Ordinal);
        Assert.Contains("serves 'test', not 'beta'", said, StringComparison.Ordinal);
        Assert.Contains($"--into beta --broker {address}", said, StringComparison.Ordinal);
    }

    // ---- every Parley setting comes out of the entry, in any case (review, lens 2, 2026-12-01) ----

    [Fact]
    public async Task An_entry_as_older_builds_wrote_it_moves_to_the_plain_entry_whatever_the_case_of_its_settings()
    {
        // Older builds wrote PARLEY_WORKSPACE into every entry. Left behind, the adapter refuses the entry and the moved
        // agent has no name. Windows reads a variable's name in any case, so lowercase names are the same settings.
        Checkout(Orders, $$"""
            {
              "mcpServers": {
                "parley-acme": { "command": "parley-mcp", "env": { "parley_agent": "orders", "Parley_Owns": "Takes orders.",
                  "PARLEY_WORKSPACE": "${PARLEY_WORKSPACE:-{{Orders.Replace("\\", "/", StringComparison.Ordinal)}}}", "PARLEY_RESPONDER": "a-model" } }
              },
              "parleyAgentId": "{{OrdersId}}"
            }

            """);
        OldLines((OrdersId, Orders));

        var (code, said, complained) = await MoveAsync(Orders, "--apply");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        Assert.Equal("orders", ReadRegistry().NameOf(Id(OrdersId)));
        Assert.Equal("Takes orders.", ReadRegistry().ProjectsOf(Id(OrdersId))["acme"].Owns);
        Assert.True(
            JsonNode.DeepEquals(
                JsonNode.Parse($$"""{ "mcpServers": { "parley": { "command": "parley-mcp", "env": { "PARLEY_RESPONDER": "a-model" } } }, "parleyAgentId": "{{OrdersId}}" }"""),
                Launch(Orders)),
            Launch(Orders).ToJsonString());

        Assert.True(LaunchConfiguration.TryRead(Orders, out var moved, out var problem), problem);
        Assert.Null(moved.Refused);
    }

    [Fact]
    public async Task An_entry_choosing_the_registry_in_lowercase_stops_the_move()
    {
        Checkout(Orders, $$"""
            { "mcpServers": { "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders", "parley_node_config": "x" } } },
              "parleyAgentId": "{{OrdersId}}" }
            """);
        OldLines((OrdersId, Orders));
        var before = File.ReadAllBytes(Path.Combine(Orders, ".mcp.json"));

        var (code, said, complained) = await MoveAsync(Orders, "--apply");

        Assert.Equal(78, code);
        Assert.Contains("sets parley_node_config, which this version refuses to start from", said + complained, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(Orders, ".mcp.json")));
    }

    // ---- server approvals in the person's ~/.claude.json (the owner, 2026-12-01) ----

    /// <summary>A state file with an entry for orders and one for a folder the move does not touch.</summary>
    private string StateWith(string ordersEntry) =>
        $$"""
        {
          "numStartups": 12,
          "projects": {
            {{JsonValue.Create(Orders).ToJsonString()}}: {{ordersEntry}},
            {{JsonValue.Create(Path.Combine(_root, "elsewhere")).ToJsonString()}}: { "enabledMcpjsonServers": ["parley-acme"] }
          },
          "x-unknown": { "kept": true }
        }

        """;

    [Fact]
    public async Task An_approved_old_entry_is_approved_as_parley_in_the_persons_state_file_and_the_plan_says_so_first()
    {
        Fixture();
        Write(ClientState, StateWith("""{ "enabledMcpjsonServers": ["parley-acme", "github"], "allowedTools": [] }"""));
        var before = Snapshot();

        var (planned, plan, _) = await MoveAsync(Orders);

        Assert.Equal(Move.PlanHasWork, planned);
        Assert.Equal(before, Snapshot());
        Assert.Contains("(this folder's entry), enabledMcpjsonServers: parley-acme -> parley", plan, StringComparison.Ordinal);

        var (code, said, complained) = await MoveAsync(Orders, "--apply");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        Assert.Contains("edited: ", said, StringComparison.Ordinal);

        var state = StrictJson.Parse(File.ReadAllText(ClientState))!;
        var orders = state["projects"]![Orders]!;

        Assert.Equal(["github", "parley"], orders["enabledMcpjsonServers"]!.AsArray().Select(s => s!.GetValue<string>()));
        Assert.NotNull(orders["allowedTools"]);
        Assert.Equal(12, state["numStartups"]!.GetValue<int>());
        Assert.True(state["x-unknown"]!["kept"]!.GetValue<bool>());

        // Another folder's approvals are that folder's, and are not touched.
        Assert.Equal(
            ["parley-acme"],
            state["projects"]![Path.Combine(_root, "elsewhere")]!["enabledMcpjsonServers"]!.AsArray().Select(s => s!.GetValue<string>()));
    }

    [Fact]
    public async Task Off_windows_every_file_the_move_replaces_keeps_its_mode()
    {
        // The move renames a new file over each one, which would otherwise give the default mode: a 0600 ~/.claude.json
        // became 0644 (review, lens 2, PR #122).
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows keeps a file's access in its folder's rules, not a mode.");

        if (OperatingSystem.IsWindows())
        {
            return;
        }

        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        Fixture();
        Write(ClientState, StateWith("""{ "enabledMcpjsonServers": ["parley-acme"] }"""));

        var files = new[]
        {
            Registry, Path.Combine(Orders, ".mcp.json"), Path.Combine(Orders, ".claude", "settings.local.json"), ClientState,
        };

        foreach (var file in files)
        {
            File.SetUnixFileMode(file, ownerOnly);
        }

        var (code, said, complained) = await MoveAsync(Orders, "--apply");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");

        foreach (var file in files)
        {
            Assert.True(File.GetUnixFileMode(file) == ownerOnly, $"{file} is {File.GetUnixFileMode(file)}");
        }
    }

    [Fact]
    public async Task An_old_entry_the_person_turned_down_leaves_parley_turned_down()
    {
        Fixture();
        Write(ClientState, StateWith("""{ "enabledMcpjsonServers": [], "disabledMcpjsonServers": ["parley-acme"] }"""));

        var (code, said, complained) = await MoveAsync(Orders, "--apply");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");

        var orders = StrictJson.Parse(File.ReadAllText(ClientState))!["projects"]![Orders]!;

        Assert.Empty(orders["enabledMcpjsonServers"]!.AsArray());
        Assert.Equal(["parley"], orders["disabledMcpjsonServers"]!.AsArray().Select(s => s!.GetValue<string>()));
    }

    [Fact]
    public async Task A_folder_that_approved_no_old_entry_gains_no_approval()
    {
        Fixture();
        Write(ClientState, StateWith("""{ "enabledMcpjsonServers": ["github"] }"""));
        var before = File.ReadAllBytes(ClientState);

        var (code, said, complained) = await MoveAsync(Orders, "--apply");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        Assert.Equal(before, File.ReadAllBytes(ClientState));
    }

    [Fact]
    public async Task A_state_file_that_cannot_be_read_cleanly_is_left_byte_for_byte_and_said()
    {
        // A member named twice: strict JSON refuses it, so nothing in the file is changed, and the person is told.
        Fixture();
        Write(ClientState, StateWith("""{ "enabledMcpjsonServers": ["parley-acme"], "enabledMcpjsonServers": [] }"""));
        var before = File.ReadAllBytes(ClientState);

        var (_, plan, _) = await MoveAsync(Orders);
        var (code, said, complained) = await MoveAsync(Orders, "--apply");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        Assert.Equal(before, File.ReadAllBytes(ClientState));
        Assert.Contains("left as it is: ", plan, StringComparison.Ordinal);
        Assert.Contains("(this folder's entry), because it is not a JSON object Parley can read cleanly", said, StringComparison.Ordinal);
    }

    // ---- step 3: the same agents, the same conversations ----

    [Fact]
    public async Task Every_agent_attaches_as_itself_and_no_row_in_the_store_changes()
    {
        Fixture();

        var store = Projects[0].Store;
        var orders = AgentName.Create($"orders@{Machine}");
        var infra = AgentName.Create($"infra@{Machine}");
        var billing = AgentName.Create($"billing@{Machine}");

        using (var connection = ParleyDatabase.OpenAndMigrate(store))
        {
            var agents = new AgentRepository(connection);

            foreach (var (name, id) in new[] { (orders, OrdersId), (infra, InfraId), (billing, BillingId) })
            {
                await agents.UpsertAsync(
                    new AgentRecord(name, "mcp", AgentTier.Pull, null, null, null, false, AgentStatus.Active, Identity: Id(id)),
                    Ct);
            }

            var broker = new Broker.Broker(connection, BrokerOptions.Default);
            var t0 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

            await broker.StartAsync(orders, t0, Ct);
            Assert.NotNull((await broker.RequestAsync(
                orders, infra, "some-model-9", """{"ask":"Which subnet does billing use?"}""", t0, null, Ct)).Exchange);
        }

        var counted = await CountsAsync(store);

        var (code, said, complained) = await MoveAsync("--apply");

        Assert.True(code == 78, $"exit {code}\n{complained}\n{said}");
        Assert.Equal(counted, await CountsAsync(store));

        // The name each will attach under is the name the store already holds for that identity on this machine, so each
        // attach is the agent the conversations belong to rather than a new row.
        var registry = ReadRegistry();

        using var read = ParleyDatabase.OpenAndMigrate(store);
        var repository = new AgentRepository(read);

        foreach (var id in new[] { OrdersId, InfraId, BillingId })
        {
            var holder = await repository.HolderOfIdentityAsync(Id(id), Machine, Ct);

            Assert.NotNull(holder);
            Assert.Equal(holder!.Name.Value, $"{registry.NameOf(Id(id))}@{Machine}");
            Assert.Contains("acme", registry.ProjectsOf(Id(id)).Keys);
        }
    }

    private async Task<string> CountsAsync(string store)
    {
        await using var connection = new SqliteConnection($"Data Source={store};Pooling=False");
        await connection.OpenAsync(Ct);

        var counts = new List<string>();

        foreach (var table in new[] { "agents", "conversations", "exchanges", "messages" })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT count(*) FROM {table};";
            counts.Add($"{table}={await command.ExecuteScalarAsync(Ct)}");
        }

        return string.Join(", ", counts);
    }

    // ---- step 4: again ----

    [Fact]
    public async Task Running_it_again_changes_nothing()
    {
        Fixture();

        _ = await MoveAsync("--apply");
        var after = Snapshot();

        var (code, said, complained) = await MoveAsync("--apply");

        Assert.True(code == 78, $"exit {code}\n{complained}\n{said}");
        Assert.Equal(after, Snapshot());
        Assert.Contains("0 of 2 moved.", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_machine_with_nothing_left_to_move_says_so_and_exits_zero()
    {
        Directory.CreateDirectory(Path.Combine(Orders, ".git"));
        Write(Path.Combine(Orders, ".mcp.json"), $$"""
            { "mcpServers": { "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders" } } }, "parleyAgentId": "{{OrdersId}}" }
            """);
        OldLines((OrdersId, Orders));

        Assert.Equal(0, (await MoveAsync("--apply")).Code);

        var (code, said, _) = await MoveAsync();

        Assert.Equal(0, code);
        Assert.Contains("Nothing on this machine needs the move.", said, StringComparison.Ordinal);
    }

    // ---- step 5: killed between the two writes ----

    [Fact]
    public async Task A_move_killed_between_the_registry_and_the_file_is_finished_by_a_rerun_with_nothing_doubled()
    {
        Fixture();

        var output = new StringWriter();

        // The first repository's registry write lands and its file write never happens, as a process killed there.
        await Assert.ThrowsAsync<Killed>(() => Move.RunAsync(
            Infra, null, apply: true, Registry, Projects, null, null, output, output, Ct,
            betweenWrites: _ => throw new Killed()));

        var registry = ReadRegistry();

        Assert.Equal("infra", registry.NameOf(Id(InfraId)));
        Assert.True(LaunchConfiguration.NamesProjects(File.ReadAllText(Path.Combine(Infra, ".mcp.json"))),
            "the file was written although the move was killed before it");
        Assert.Empty(Directory.EnumerateFiles(Infra, "*.moving"));

        // A line accepted between the two runs is newer than the file, and the rerun keeps it.
        MachineRegistry.Include(Registry, Id(InfraId), "acme", broker: null, owns: "Answers questions about routing.");

        var line = StrictJson.Parse(File.ReadAllText(Registry))!["agents"]![InfraId]!.ToJsonString();

        var (code, said, complained) = await MoveAsync("--apply");

        Assert.True(code == 78, $"exit {code}\n{complained}\n{said}");
        Assert.Contains($"{Infra}  moved", said, StringComparison.Ordinal);
        Assert.Equal(line, StrictJson.Parse(File.ReadAllText(Registry))!["agents"]![InfraId]!.ToJsonString());
        Assert.True(
            JsonNode.DeepEquals(
                JsonNode.Parse($$"""{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "parleyAgentId": "{{InfraId}}" }"""),
                Launch(Infra)),
            Launch(Infra).ToJsonString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_move_killed_between_its_writes_for_a_file_with_no_identity_is_finished_by_a_rerun(bool wholeMachine)
    {
        // Review, round 21: the first write gave the checkout a new identity in the registry and the file never got it, so
        // a rerun refused it, by folder as another agent already called orders at this same folder, and over the whole
        // machine as a file holding no identity. The advice it gave, another name, left two entries for one checkout.
        Orders_("""{ "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders" } } }""", identity: false);
        File.WriteAllText(Registry, """{ "agents": {} }""");

        var output = new StringWriter();

        await Assert.ThrowsAsync<Killed>(() => Move.RunAsync(
            Orders, null, apply: true, Registry, Projects, null, null, output, output, Ct,
            betweenWrites: _ => throw new Killed()));

        var first = Assert.Single(StrictJson.Parse(File.ReadAllText(Registry))!["agents"]!.AsObject());
        Assert.False(Launch(Orders).ContainsKey(LaunchConfiguration.IdentityMember));

        var (code, said, complained) = wholeMachine ? await MoveAsync("--apply") : await MoveAsync(Orders, "--apply");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        Assert.Contains($"{Orders}  moved", said, StringComparison.Ordinal);

        var after = Assert.Single(StrictJson.Parse(File.ReadAllText(Registry))!["agents"]!.AsObject());
        Assert.Equal(first.Key, after.Key);
        Assert.Equal("orders", after.Value!["name"]!.GetValue<string>());
        Assert.Equal(first.Key, Launch(Orders)[LaunchConfiguration.IdentityMember]!.GetValue<string>());
        Assert.False(LaunchConfiguration.NamesProjects(File.ReadAllText(Path.Combine(Orders, ".mcp.json"))));
    }

    [Fact]
    public async Task An_entry_at_the_folder_under_a_name_the_file_never_gave_is_not_taken()
    {
        // The guard kept: only the entry the stopped move wrote is this checkout's. One called something the file never
        // named is left for a person.
        Orders_("""{ "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders" } } }""", identity: false);
        File.WriteAllText(Registry, $$"""{ "agents": { "{{InfraId}}": { "name": "shipping", "command": "claude", "workspace": {{JsonValue.Create(Orders).ToJsonString()}}, "projects": {} } } }""");

        await AssertStoppedAsync("this machine lists an agent at this folder as 'shipping'");
    }

    [Fact]
    public async Task A_file_write_that_fails_after_the_registry_changed_says_the_registry_changed()
    {
        // Review, round 21: the run said the repository was left as it is, and the registry had changed.
        Orders_("""{ "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders" } } }""", identity: false);
        File.WriteAllText(Registry, """{ "agents": {} }""");

        var output = new StringWriter();
        var error = new StringWriter();

        var code = await Move.RunAsync(
            Orders, null, apply: true, Registry, Projects, null, null, output, error, Ct,
            betweenWrites: _ => throw new UnauthorizedAccessException("Access to the path is denied."));

        Assert.NotEqual(0, code);
        Assert.Contains("this machine's registry was changed, but its .mcp.json could not be written", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("run the same command again to finish the move", error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("left as it is", error.ToString(), StringComparison.Ordinal);

        var (again, said, complained) = await MoveAsync(Orders, "--apply");

        Assert.True(again == 0, $"exit {again}\n{complained}\n{said}");
        Assert.Single(StrictJson.Parse(File.ReadAllText(Registry))!["agents"]!.AsObject());
    }

    [Theory]
    [InlineData("io")]
    [InlineData("data")]
    public async Task A_run_whose_file_write_fails_after_the_registry_says_so_in_its_summary(string kind)
    {
        // Review, round 22: the summary said every repository not moved was left as it was, under the line saying this one's
        // registry had changed. And a file write refused as leading off the machine was said as left as it is.
        Orders_("""{ "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders" } } }""", identity: false);
        File.WriteAllText(Registry, """{ "agents": {} }""");

        var output = new StringWriter();
        var error = new StringWriter();

        var code = await Move.RunAsync(
            Orders, null, apply: true, Registry, Projects, null, null, output, error, Ct,
            betweenWrites: _ => throw (kind == "io"
                ? new IOException("The disk is full.")
                : new InvalidDataException("the folder leads to another machine")));

        Assert.NotEqual(0, code);
        Assert.Contains("this machine's registry was changed, but its .mcp.json could not be written", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("1 stopped part-way: this machine's registry was changed and the .mcp.json was not.", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("left as they were", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("left as it is", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_given_a_name_and_stopped_between_its_writes_is_finished_by_the_same_command()
    {
        // Review, round 22: the stopped run wrote the name given with --name, which the old file never gave, and the same
        // command, which the failure line named, was then refused.
        Orders_("""{ "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders" } } }""", identity: false);
        File.WriteAllText(Registry, """{ "agents": {} }""");

        var output = new StringWriter();

        await Assert.ThrowsAsync<Killed>(() => Move.RunAsync(
            Orders, "sales", apply: true, Registry, Projects, null, null, output, output, Ct,
            betweenWrites: _ => throw new Killed()));

        var first = Assert.Single(StrictJson.Parse(File.ReadAllText(Registry))!["agents"]!.AsObject());
        Assert.Equal("sales", first.Value!["name"]!.GetValue<string>());

        var (code, said, complained) = await MoveAsync(Orders, "--name", "sales", "--apply");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");

        var after = Assert.Single(StrictJson.Parse(File.ReadAllText(Registry))!["agents"]!.AsObject());
        Assert.Equal(first.Key, after.Key);
        Assert.Equal(first.Key, Launch(Orders)[LaunchConfiguration.IdentityMember]!.GetValue<string>());
    }

    [Fact]
    public async Task A_plain_file_with_no_identity_beside_an_entry_at_its_folder_stops_and_names_the_identity()
    {
        // Review, round 22: it read as nothing needing the move, and the file was left with no identity.
        Orders_("""{ "parley": { "command": "parley-mcp" } }""", identity: false);
        File.WriteAllText(Registry, $$"""{ "agents": { "{{OrdersId}}": { "name": "orders", "command": "claude", "workspace": {{JsonValue.Create(Orders).ToJsonString()}}, "projects": {} } } }""");

        await AssertStoppedAsync($"\"parleyAgentId\": \"{OrdersId}\" in its .mcp.json by hand");
    }

    private sealed class Killed : Exception;

    // ---- step 6: a second machine pulls the moved file ----

    [Fact]
    public async Task A_machine_that_pulls_a_moved_file_is_told_it_has_no_memberships_and_rejoins_by_enrolling()
    {
        // This machine has the old line; the checkout's file was moved on another machine and pulled here.
        Directory.CreateDirectory(Path.Combine(Infra, ".git"));
        Write(Path.Combine(Infra, ".mcp.json"), $$"""
            { "mcpServers": { "parley": { "command": "parley-mcp" } }, "parleyAgentId": "{{InfraId}}" }
            """);
        OldLines((InfraId, Infra));

        var before = Snapshot();

        Assert.Null(ReadRegistry().NameOf(Id(InfraId)));
        Assert.Contains("--move", ReadRegistry().ProblemOf(Id(InfraId)), StringComparison.Ordinal);

        var (planned, said, _) = await MoveAsync("--apply");

        Assert.Equal(78, planned);
        Assert.Contains("already moved, on another machine", said, StringComparison.Ordinal);
        Assert.Contains("parley enroll <folder> --into <project> --name <role>", said, StringComparison.Ordinal);
        Assert.Equal(before, Snapshot());

        var output = new StringWriter();
        var error = new StringWriter();

        var code = await EnrollCommand.RunAsync(
            [Infra, "--into", "acme", "--name", "infra"],
            selectAll: null,
            new Resolved(Registry, ValueSource.Argument),
            output,
            error,
            Ct,
            Projects);

        Assert.True(code == 0, $"exit {code}\n{error}\n{output}");
        Assert.Equal("infra", ReadRegistry().NameOf(Id(InfraId)));
        Assert.Contains("acme", ReadRegistry().ProjectsOf(Id(InfraId)).Keys);
        Assert.Equal(InfraId, Launch(Infra)[LaunchConfiguration.IdentityMember]!.GetValue<string>());
    }

    // ---- the refusals ----

    [Fact]
    public async Task Different_names_move_once_a_name_is_chosen_and_the_other_project_is_told_of_the_rename()
    {
        Fixture();

        var (code, said, complained) = await MoveAsync(Split, "--name", "split-a", "--apply");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        Assert.Contains("beta knew it as split-b: it is renamed split-a there when it next attaches", said,
            StringComparison.Ordinal);
        Assert.Equal("split-a", ReadRegistry().NameOf(Id(SplitId)));
        Assert.Equal(["acme", "beta"], ReadRegistry().ProjectsOf(Id(SplitId)).Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_name_a_newer_entry_already_holds_is_refused_naming_the_holder_and_nothing_is_written()
    {
        Fixture();

        // Somebody enrolled another checkout as `orders` on this version, before the old one was moved.
        var other = Path.Combine(_root, "orders-two");

        Directory.CreateDirectory(other);
        MachineRegistry.Enrol(Registry, Id("9d8c7b6a-5f4e-4d3c-8b2a-1f0e9d8c7b6a"), "orders", other);

        var before = Snapshot();

        // The plan says so, naming the holder, rather than leaving it to the write to find.
        var (planned, plan, _) = await MoveAsync(Orders);

        Assert.Equal(Move.PlanHasWork, planned);
        Assert.Contains($"another agent on this machine is already called 'orders', at {other}: stopped", plan,
            StringComparison.Ordinal);
        Assert.Contains("0 of 1 can move.", plan, StringComparison.Ordinal);

        var (code, said, complained) = await MoveAsync(Orders, "--apply");

        Assert.Equal(78, code);
        Assert.Contains("another agent on this machine is already called 'orders'", said + complained, StringComparison.Ordinal);
        Assert.Contains(other, said + complained, StringComparison.Ordinal);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task Two_old_lines_claiming_one_name_are_both_stopped_and_neither_is_chosen()
    {
        Fixture();

        Write(Path.Combine(Inventory, ".mcp.json"), $$"""
            { "mcpServers": { "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders" } } }, "parleyAgentId": "{{InventoryId}}" }
            """);

        var (code, said, _) = await MoveAsync("--apply");

        Assert.Equal(78, code);
        Assert.Contains($"{Inventory}  {Orders} also calls itself 'orders' here: stopped", said, StringComparison.Ordinal);
        Assert.Contains($"{Orders}  {Inventory} also calls itself 'orders' here: stopped", said, StringComparison.Ordinal);
        Assert.Null(ReadRegistry().NameOf(Id(OrdersId)));
        Assert.Null(ReadRegistry().NameOf(Id(InventoryId)));
    }

    [Fact]
    public async Task A_repository_that_disables_the_new_entry_is_stopped()
    {
        Fixture();
        Write(Path.Combine(Orders, ".claude", "settings.json"), """{ "disabledMcpjsonServers": ["parley"] }""");

        var before = File.ReadAllBytes(Path.Combine(Orders, ".mcp.json"));
        var (_, said, _) = await MoveAsync("--apply");

        Assert.Contains("disables the parley server, so the moved entry would never start", said, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(Orders, ".mcp.json")));
        Assert.Null(ReadRegistry().NameOf(Id(OrdersId)));
    }

    [Fact]
    public async Task A_plan_asked_for_one_folder_and_a_name_says_to_apply_it_with_both()
    {
        // The stop says to run the move for the folder with --name, and the plan that follows said to run it with neither
        // (review, pass 2 of round 13).
        Fixture();

        var (_, said, _) = await MoveAsync(Orders, "--name", "orders");

        Assert.Contains($"Run 'parley enroll {Orders} --move --name orders --apply' to do it.", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_folder_the_persons_client_state_disables_parley_for_is_stopped()
    {
        // The billing case (review, pass 2 of round 13): the folder's entry in ~/.claude.json approved the old entry and
        // refused parley, and the move took the approval away and left the refusal, switching off an agent that worked.
        Fixture();
        Write(ClientState, StateWith("""{ "enabledMcpjsonServers": ["parley-acme"], "disabledMcpjsonServers": ["parley"] }"""));

        var launch = File.ReadAllBytes(Path.Combine(Orders, ".mcp.json"));
        var state = File.ReadAllBytes(ClientState);
        var (_, said, _) = await MoveAsync("--apply");

        Assert.Contains("(this folder's entry) disables the parley server, so the moved entry would never start", said, StringComparison.Ordinal);
        Assert.Equal(launch, File.ReadAllBytes(Path.Combine(Orders, ".mcp.json")));
        Assert.Equal(state, File.ReadAllBytes(ClientState));
        Assert.Null(ReadRegistry().NameOf(Id(OrdersId)));
    }

    [Fact]
    public async Task A_folder_key_spelled_another_way_on_windows_that_disables_parley_still_stops_the_move()
    {
        // Claude Code's key may differ from the checkout's path in case or a trailing separator on Windows, and two keys may
        // name the folder; any of them refusing parley stops the move (review, round 15).
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows' paths ignore case; elsewhere the case is the path's.");

        Fixture();

        var spelled = JsonValue.Create(Orders.ToUpperInvariant() + "\\").ToJsonString();

        Write(ClientState, StateWith("""{ "enabledMcpjsonServers": ["parley-acme"] }""").Replace(
            "\"projects\": {", $"\"projects\": {{ {spelled}: {{ \"disabledMcpjsonServers\": [\"parley\"] }},", StringComparison.Ordinal));

        var launch = File.ReadAllBytes(Path.Combine(Orders, ".mcp.json"));
        var (_, said, _) = await MoveAsync("--apply");

        Assert.Contains("(this folder's entry) disables the parley server", said, StringComparison.Ordinal);
        Assert.Equal(launch, File.ReadAllBytes(Path.Combine(Orders, ".mcp.json")));
    }

    [Fact]
    public async Task The_persons_own_rules_are_reported_once_and_never_edited()
    {
        Fixture();
        Write(HomeSettings, """{ "permissions": { "deny": ["mcp__parley-acme__parley_file_place"] } }""");

        var before = File.ReadAllBytes(HomeSettings);
        var (_, said, _) = await MoveAsync();

        Assert.Contains(
            $"you must: re-deny mcp__parley-acme__parley_file_place in {HomeSettings} as mcp__parley__parley_file_place",
            said, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(HomeSettings));
    }

    [Fact]
    public async Task A_checkout_this_machine_never_listed_is_moved_by_naming_it()
    {
        Directory.CreateDirectory(Path.Combine(Orders, ".git"));
        Write(Path.Combine(Orders, ".mcp.json"), $$"""
            { "mcpServers": { "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders" } } }, "parleyAgentId": "{{OrdersId}}" }
            """);

        var (code, said, complained) = await MoveAsync(Orders, "--apply");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        Assert.Equal("orders", ReadRegistry().NameOf(Id(OrdersId)));
        Assert.Equal(Path.GetFullPath(Orders), ReadRegistry().WorkspaceFor(Id(OrdersId)));
    }

    [Fact]
    public async Task A_checkout_with_no_identity_is_given_the_one_its_plan_showed_in_both_files()
    {
        Directory.CreateDirectory(Path.Combine(Orders, ".git"));
        Write(Path.Combine(Orders, ".mcp.json"), """
            { "mcpServers": { "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders" } } } }
            """);

        var (code, said, complained) = await MoveAsync(Orders, "--apply");

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");

        var identity = AgentIdentity.Read(Launch(Orders)[LaunchConfiguration.IdentityMember]!.GetValue<string>());

        Assert.Contains($"parleyAgentId {identity}", said, StringComparison.Ordinal);
        Assert.Equal("orders", ReadRegistry().NameOf(identity));
    }

    [Fact]
    public async Task An_address_for_a_project_this_machine_describes_elsewhere_is_refused()
    {
        Directory.CreateDirectory(Path.Combine(Orders, ".git"));
        Write(Path.Combine(Orders, ".mcp.json"), $$"""
            { "mcpServers": { "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "orders", "PARLEY_BROKER": "{{Remote}}" } } }, "parleyAgentId": "{{OrdersId}}" }
            """);
        OldLines((OrdersId, Orders));

        var (code, said, _) = await MoveAsync("--apply");

        Assert.Equal(78, code);
        Assert.Contains($"its file reaches acme at {Remote}, and this machine describes acme", said, StringComparison.Ordinal);
        Assert.Null(ReadRegistry().NameOf(Id(OrdersId)));
    }

    [Theory]
    [InlineData("--apply")]
    [InlineData("--move", "--into", "acme")]
    [InlineData("--move", "--name", "orders")]
    [InlineData("--move", "--leave", "acme")]
    public async Task The_move_takes_nothing_but_a_folder_and_a_name_for_it(params string[] words)
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var code = await EnrollCommand.RunAsync(
            [.. words.Where(word => word is not ("--move" or "--apply"))],
            selectAll: null,
            new Resolved(Registry, ValueSource.Argument),
            output,
            error,
            Ct,
            Projects,
            move: words.Contains("--move"),
            apply: words.Contains("--apply"));

        Assert.Equal(64, code);
        Assert.False(File.Exists(Registry));
    }

    [Theory]
    [InlineData("mcp__parley-acme__*", "mcp__parley__*")]
    [InlineData("mcp__parley-acme", "mcp__parley")]
    [InlineData("mcp__parley-acme__parley_inbox", "mcp__parley__parley_inbox")]
    [InlineData("mcp__parley__*", null)]
    [InlineData("mcp__parley-Tools__*", null)]
    [InlineData("Bash(ls)", null)]
    public void A_rule_is_rewritten_only_when_it_names_an_old_entry(string rule, string? now) =>
        Assert.Equal(now, Settings.Renamed(rule));
}
