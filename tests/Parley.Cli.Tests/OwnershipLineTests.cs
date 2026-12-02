using System.Text;
using System.Text.Json.Nodes;
using Parley.Core;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// Writing an accepted ownership line into this machine's Agents registry, as one inclusion's line (SPEC.md §4.1.2,
/// FR-018; feature 034, T037).
/// </summary>
/// <remarks>
/// <para>
/// <b>This is the only thing that makes an accepted line reach anybody.</b> The broker's <c>owns</c> is filled from the
/// attach, which carries the line the registry holds for that inclusion, and no operation writes it, so
/// <c>record_ownership</c> stores a decision and this puts it where the decision takes effect.
/// </para>
/// <para>
/// The refusals are the probes: every one of them is a case where the tempting implementation writes something, and the
/// worst of them writes an inclusion that a person had withdrawn.
/// </para>
/// </remarks>
[Integration]
public sealed class OwnershipLineTests : IDisposable
{
    private const string Project = "acme";

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "parley-owns-" + Path.GetRandomFileName());

    private readonly AgentIdentity _orders = AgentIdentity.Mint();

    public OwnershipLineTests()
    {
        Directory.CreateDirectory(Workspace);
        File.WriteAllText(LaunchFile, $$"""{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "parleyAgentId": "{{_orders}}" }""");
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

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Workspace => Path.Combine(_root, "orders");

    private string LaunchFile => Path.Combine(Workspace, ".mcp.json");

    private string Registry => Path.Combine(_root, "node.json");

    /// <summary>The agent this machine can actually write for.</summary>
    /// <remarks>
    /// Built from <see cref="MachineName.Current"/> rather than from a literal, because the machine check compares against
    /// exactly that: a fixture naming another machine would be refused before it reached the thing under test.
    /// </remarks>
    private static AgentName Here(string role = "orders") =>
        AgentName.Create($"{role}@{MachineName.Current}");

    private void Enrolled(params (string Project, string? Owns)[] projects) =>
        MachineRegistry.Enrol(Registry, _orders, "orders", Workspace, projects);

    private string? Owns(string project = Project) => MachineRegistry.OwnsIn(Registry, _orders, project);

    [Fact]
    public async Task The_line_is_written_into_this_machines_inclusion_where_the_adapter_reads_it()
    {
        Enrolled((Project, null));

        Assert.Null(await OwnershipLine.WriteAsync(Registry, Project, Here(), default, null, "Invoicing and tax. Not stock.", Ct));

        Assert.Equal("Invoicing and tax. Not stock.", Owns());
    }

    [Fact]
    public async Task A_line_that_would_make_the_registry_too_large_to_read_is_refused_and_nothing_written()
    {
        // 400,000 CJK characters are under the message cap and three bytes each in UTF-8: written, node.json passed the
        // 1 MiB every reader refuses, and every adapter on the machine started with no name (review, lens 2, round 3).
        Enrolled((Project, null));
        var before = await File.ReadAllBytesAsync(Registry, Ct);
        var line = new string('漢', 400_000);

        var refused = await OwnershipLine.WriteAsync(Registry, Project, Here(), default, null, line, Ct);

        Assert.NotNull(refused);
        Assert.Contains("more than the 1048576 Parley reads from one file", refused, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllBytesAsync(Registry, Ct));
        Assert.True(Parley.Configuration.NodeCatalogue.TryReadFrom(Registry, out _, out var problem), problem);
        Assert.Null(Owns());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_registry_naming_one_agent_under_two_spellings_is_refused_in_either_order(bool upperFirst)
    {
        // With the upper-case key first, rewriting it onto the canonical key further down threw before the duplicate
        // was seen (review, lens 1 and lens 2, round 3).
        var entry = $$"""{ "name": "orders", "command": "claude", "workspace": {{JsonValue.Create(Workspace).ToJsonString()}}, "projects": { "acme": {} } }""";
        var upper = _orders.ToString().ToUpperInvariant();
        var lower = _orders.ToString();
        var (first, second) = upperFirst ? (upper, lower) : (lower, upper);

        await File.WriteAllTextAsync(Registry, $$"""{ "agents": { "{{first}}": {{entry}}, "{{second}}": {{entry}} } }""", Ct);
        var before = await File.ReadAllBytesAsync(Registry, Ct);

        var refused = await OwnershipLine.WriteAsync(Registry, Project, Here(), default, null, "Invoicing and tax. Not stock.", Ct);

        Assert.Contains("more than once, under keys that differ only in case or spacing", refused, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllBytesAsync(Registry, Ct));
    }

    [Fact]
    public async Task No_repository_file_is_written()
    {
        // FR-002: a line is one machine's decision, and the repository's files are every machine's.
        Enrolled((Project, null));

        var before = await File.ReadAllBytesAsync(LaunchFile, Ct);

        Assert.Null(await OwnershipLine.WriteAsync(Registry, Project, Here(), default, null, "Invoicing.", Ct));

        Assert.Equal(before, await File.ReadAllBytesAsync(LaunchFile, Ct));
        Assert.Equal(["orders/.mcp.json"], Directory.GetFiles(Workspace, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(_root, path).Replace('\\', '/')));
    }

    [Fact]
    public async Task Each_project_keeps_its_own_line()
    {
        // FR-015a: one agent in two projects holds a line in each, and accepting one leaves the other alone.
        Enrolled((Project, "Invoicing."), ("beta", "Payroll."));

        Assert.Null(await OwnershipLine.WriteAsync(Registry, Project, Here(), default, null, "Invoicing and tax.", Ct));

        Assert.Equal("Invoicing and tax.", Owns());
        Assert.Equal("Payroll.", Owns("beta"));
    }

    [Fact]
    public async Task An_agent_not_in_the_project_here_is_not_applied_and_not_added()
    {
        // FR-018 and User Story 3, scenario 4: a late acceptance after a withdrawal must not include the agent again.
        Enrolled(("beta", null));

        var before = await File.ReadAllBytesAsync(Registry, Ct);
        var wrong = await OwnershipLine.WriteAsync(Registry, Project, Here(), default, null, "Invoicing.", Ct);

        Assert.NotNull(wrong);
        Assert.Contains("not in project 'acme' on this machine", wrong, StringComparison.Ordinal);
        Assert.Contains("not applied", wrong, StringComparison.Ordinal);
        Assert.False(MachineRegistry.Includes(Registry, _orders, Project));
        Assert.Equal(before, await File.ReadAllBytesAsync(Registry, Ct));
    }

    [Fact]
    public async Task An_agent_not_enrolled_here_is_not_applied()
    {
        MachineRegistry.Enrol(Registry, AgentIdentity.Mint(), "billing", Path.Combine(_root, "billing"), (Project, null));

        var before = await File.ReadAllBytesAsync(Registry, Ct);
        var wrong = await OwnershipLine.WriteAsync(Registry, Project, Here(), default, null, "Invoicing.", Ct);

        Assert.NotNull(wrong);
        Assert.Contains("not enrolled on this machine", wrong, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllBytesAsync(Registry, Ct));
    }

    [Fact]
    public async Task A_machine_with_no_registry_is_refused_rather_than_given_one()
    {
        // Creating one here would enrol an agent as a side effect of somebody accepting a line.
        var wrong = await OwnershipLine.WriteAsync(Registry, Project, Here(), default, null, "Invoicing.", Ct);

        Assert.NotNull(wrong);
        Assert.False(File.Exists(Registry));
    }

    [Fact]
    public async Task No_project_is_refused()
    {
        Enrolled((Project, null));

        Assert.Contains("no project was named", await OwnershipLine.WriteAsync(Registry, null, Here(), default, null, "Invoicing.", Ct),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_line_can_be_taken_back_out()
    {
        // Declining is not the same as writing an empty line, and an agent with no line is listed without one.
        Enrolled((Project, "Invoicing."));

        Assert.Null(await OwnershipLine.WriteAsync(Registry, Project, Here(), default, null, null, Ct));

        Assert.Null(Owns());
        Assert.True(MachineRegistry.Includes(Registry, _orders, Project));
    }

    [Fact]
    public async Task A_byte_order_mark_survives_the_write()
    {
        Enrolled((Project, null));
        await File.WriteAllTextAsync(Registry, await File.ReadAllTextAsync(Registry, Ct), new UTF8Encoding(true), Ct);

        Assert.Null(await OwnershipLine.WriteAsync(Registry, Project, Here(), default, null, "Invoicing.", Ct));

        Assert.Equal([0xEF, 0xBB, 0xBF], (await File.ReadAllBytesAsync(Registry, Ct))[..3]);
        Assert.Equal("Invoicing.", Owns());
    }

    [Fact]
    public async Task A_line_naming_an_environment_variable_is_refused_and_nothing_is_written()
    {
        // Lens 3 run 112: every route a person takes reaches the registry through here, so this guard holds them all.
        Enrolled((Project, null));

        Assert.NotNull(await OwnershipLine.WriteAsync(Registry, Project, Here(), default, null, "Invoicing. ${GITHUB_TOKEN}", Ct));
        Assert.Null(Owns());
    }

    [Fact]
    public async Task An_agent_on_another_machine_is_refused_by_name_and_its_line_stays_pending()
    {
        // Plan decision 7: that machine's registry is a file there, and this machine cannot write it.
        Enrolled((Project, null));

        var wrong = await OwnershipLine.WriteAsync(Registry, Project, AgentName.Create("orders@server-b"), default, null, "Invoicing.", Ct);

        Assert.NotNull(wrong);
        Assert.Contains("server-b", wrong, StringComparison.Ordinal);
        Assert.Contains("stays pending", wrong, StringComparison.Ordinal);
        Assert.Null(Owns());
    }

    [Fact]
    public async Task A_statement_the_broker_would_refuse_is_refused_before_the_registry_is_opened()
    {
        Enrolled((Project, null));

        var before = await File.ReadAllBytesAsync(Registry, Ct);

        Assert.NotNull(await OwnershipLine.WriteAsync(
            Registry, Project, Here(), default, null, "Invoicing." + (char)0x2028 + "Everything.", Ct));
        Assert.Equal(before, await File.ReadAllBytesAsync(Registry, Ct));
    }

    [Fact]
    public async Task A_long_statement_is_written_because_the_bound_came_off()
    {
        Enrolled((Project, null));

        Assert.Null(await OwnershipLine.WriteAsync(Registry, Project, Here(), default, null, new string('x', 1_200), Ct));

        Assert.Equal(1_200, Owns()!.Length);
    }

    [Fact]
    public async Task An_unreadable_registry_is_refused_and_left_exactly_as_it_was()
    {
        // Must fail against an implementation that parses what it can and rewrites the rest.
        await File.WriteAllTextAsync(Registry, "{ this is not json", Ct);

        var before = await File.ReadAllBytesAsync(Registry, Ct);

        Assert.NotNull(await OwnershipLine.WriteAsync(Registry, Project, Here(), default, null, "Invoicing.", Ct));
        Assert.Equal(before, await File.ReadAllBytesAsync(Registry, Ct));
    }

    [Fact]
    public async Task Two_entries_holding_one_name_are_refused_rather_than_one_chosen()
    {
        // A hand edit: choosing one would be choosing whose line to change.
        Enrolled((Project, null));
        MachineRegistry.Enrol(Registry, AgentIdentity.Mint(), "orders", Path.Combine(_root, "copy"), (Project, null));

        var before = await File.ReadAllBytesAsync(Registry, Ct);

        Assert.NotNull(await OwnershipLine.WriteAsync(Registry, Project, Here(), default, null, "Invoicing.", Ct));
        Assert.Equal(before, await File.ReadAllBytesAsync(Registry, Ct));
    }

    [Fact]
    public async Task Everything_else_in_the_registry_survives()
    {
        // A registry holds other agents and members this build does not know. A write that dropped them would lose
        // another agent's inclusions to record one line.
        Enrolled((Project, null));

        var root = JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!.AsObject();

        root["somebodysSetting"] = "kept";
        root["agents"]![_orders.ToString()]!["projects"]![Project]!["later"] = 7;
        await File.WriteAllTextAsync(Registry, root.ToJsonString(), Ct);
        MachineRegistry.Enrol(Registry, AgentIdentity.Mint(), "billing", Path.Combine(_root, "billing"), (Project, "Payroll."));

        Assert.Null(await OwnershipLine.WriteAsync(Registry, Project, Here(), default, null, "Invoicing.", Ct));

        var after = JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!;

        Assert.Equal("kept", after["somebodysSetting"]!.GetValue<string>());
        Assert.Equal(7, after["agents"]![_orders.ToString()]!["projects"]![Project]!["later"]!.GetValue<int>());
        Assert.Equal("Invoicing.", Owns());
        Assert.Contains(after["agents"]!.AsObject(), agent => agent.Value!["name"]!.GetValue<string>() == "billing");
    }

    [Fact]
    public async Task A_line_already_held_is_not_written_again()
    {
        // A save is a change every adapter on this machine reads again, so one that changes nothing is not made.
        Enrolled((Project, "Invoicing."));

        var before = File.GetLastWriteTimeUtc(Registry);

        File.SetLastWriteTimeUtc(Registry, before.AddMinutes(-5));
        var stamped = File.GetLastWriteTimeUtc(Registry);

        Assert.Null(await OwnershipLine.WriteAsync(Registry, Project, Here(), default, null, "Invoicing.", Ct));

        Assert.Equal(stamped, File.GetLastWriteTimeUtc(Registry));
    }
}
