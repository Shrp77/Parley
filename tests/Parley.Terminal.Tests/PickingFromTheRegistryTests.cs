using Terminal.Gui.Input;
using Microsoft.Data.Sqlite;
using Parley.Cli.Tests;
using Parley.Client;
using Parley.Configuration;
using Parley.Core;
using Parley.Store;
using System.Text.Json.Nodes;
using Parley.Setup;
using Xunit;

namespace Parley.Terminal.Tests;

/// <summary>
/// Adding an agent already on this machine to a project by picking it from this machine's Agents registry (feature 034,
/// T034).
/// </summary>
/// <remarks>
/// <para>
/// <b>Held to what is drawn.</b> The picker's rows are read off the laid-out screen, so a row the list holds and the
/// screen does not show would fail. What it writes is read off the disk: the registry gains the inclusion and the
/// repository's file is the same bytes.
/// </para>
/// <para>
/// <b>Nothing is asked again.</b> The registry holds the agent's name and folder, so picking it goes straight to a
/// confirmation that names both; no form opens.
/// </para>
/// </remarks>
[Integration]
public sealed class PickingFromTheRegistryTests : IAsyncDisposable
{
    private const string Identity = "3f2b86d1-9c47-4a05-b8e3-51d0c7a29e64";

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "parley-picking-" + Path.GetRandomFileName());

    private readonly SqliteConnection _connection;
    private readonly LoopbackOperator _broker;

    public PickingFromTheRegistryTests()
    {
        Directory.CreateDirectory(Path.Combine(Workspace, ".git"));

        File.WriteAllText(
            LaunchFile,
            $$"""{ "parleyAgentId": "{{Identity}}", "mcpServers": { "parley": { "command": "parley-mcp" } } }""");

        _connection = ParleyDatabase.OpenInMemory();
        _broker = LoopbackOperator.Start(_connection);
    }

    public async ValueTask DisposeAsync()
    {
        await _broker.DisposeAsync();

        _connection.Dispose();

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover temp directory is not worth failing a green run over.
        }
    }

    private string Workspace => Path.Combine(_root, "infra");

    private string LaunchFile => Path.Combine(Workspace, ".mcp.json");

    private string RegistryPath => Path.Combine(_root, NodeCatalogue.DefaultFileName);

    /// <summary>Writes the registry with the one agent enrolled, in the projects given.</summary>
    private Task RegistryAsync(params string[] projects)
    {
        var included = new JsonObject();

        foreach (var project in projects)
        {
            included[project] = new JsonObject();
        }

        return File.WriteAllTextAsync(
            RegistryPath,
            new JsonObject
            {
                ["agents"] = new JsonObject
                {
                    [Identity] = new JsonObject
                    {
                        ["name"] = "network",
                        ["command"] = "claude",
                        ["workspace"] = Workspace.Replace('\\', '/'),
                        ["projects"] = included,
                    },
                },
            }.ToJsonString(),
            TestContext.Current.CancellationToken);
    }

    private async Task<Shell> OpenAsync(Driving.Session driving)
    {
        ProjectManifest.Write(
            _root, [new ProjectSettings(ProjectName.Create("acme"), Path.Combine(_root, "acme.db"), _broker.Address, null)]);

        var shell = TerminalCommand.Build(
            BrokerDirectory.FromManifest(_root), manifestPath: _root, cataloguePath: RegistryPath);

        driving.Show(shell);

        await shell.RefreshAsync(TestContext.Current.CancellationToken);
        await shell.Settled;

        return shell;
    }

    [Fact]
    public async Task An_enrolled_agent_is_offered_by_its_name_and_folder_and_asks_for_nothing()
    {
        await RegistryAsync("beta");

        using var driving = Driving.Open();
        using var shell = await OpenAsync(driving);

        await shell.Add();

        var picking = (ChoiceDialog)driving.Find(Adding.Title);
        var drawn = driving.Text();

        Assert.Contains("network", drawn, StringComparison.Ordinal);
        Assert.Contains("Pick an agent already on this machine", drawn, StringComparison.Ordinal);
        Assert.Contains(Adding.NotYetEnrolled, drawn, StringComparison.Ordinal);

        driving.Row(picking.Choices, "network");
        driving.Enter();

        // Straight to the confirmation, which names the folder from the registry: no form asked for a name or a path.
        var asking = (ChoiceDialog)driving.Find(Adding.IncludeTitle);

        Assert.Contains(
            "Nothing else in the repository changes, except that .parley/peers.md and .parley/files/.gitignore are written "
            + "if they are missing",
            asking.Described,
            StringComparison.Ordinal);
        Assert.False(driving.Has(Browsing.Name), "a folder was asked for although the registry holds it");

        driving.Row(asking.Choices, Adding.NotNow);
        await driving.PressThenSettleAsync(Key.Enter, () => shell.Settled);

        Assert.Equal(Adding.NothingWritten, shell.Said);
    }

    [Fact]
    public async Task Including_an_agent_whose_repository_uses_AGENTS_md_names_that_file()
    {
        // Enrolment puts the pointer in AGENTS.md where only that one is there (SPEC.md §4.1.2), and the confirmation said
        // CLAUDE.md whatever the repository used, so the person was told of a file that would never be written.
        await File.WriteAllTextAsync(
            Path.Combine(Workspace, "AGENTS.md"), "# infra\n", TestContext.Current.CancellationToken);
        await RegistryAsync("beta");

        using var driving = Driving.Open();
        using var shell = await OpenAsync(driving);

        await shell.Add();

        var picking = (ChoiceDialog)driving.Find(Adding.Title);

        driving.Row(picking.Choices, "network");
        driving.Enter();

        var asking = (ChoiceDialog)driving.Find(Adding.IncludeTitle);

        Assert.Contains("is added to AGENTS.md if it has no Peers section", asking.Described, StringComparison.Ordinal);
        Assert.DoesNotContain("CLAUDE.md", asking.Described, StringComparison.Ordinal);

        driving.Row(asking.Choices, Adding.NotNow);
        await driving.PressThenSettleAsync(Key.Enter, () => shell.Settled);
    }

    [Fact]
    public async Task One_in_another_computers_project_of_that_name_is_said_to_leave_it_before_it_is_included()
    {
        // It said that the agent joins, and only afterwards that it had left the other and cannot go back (review, lens 3 round 15).
        await RegistryAsync("acme");
        var ct = TestContext.Current.CancellationToken;
        var registry = (JsonObject)JsonNode.Parse(await File.ReadAllTextAsync(RegistryPath, ct))!;
        ((JsonObject)registry["agents"]!).Single().Value!["projects"]!["acme"] = new JsonObject { ["broker"] = "http://127.0.0.1:19101" };
        await File.WriteAllTextAsync(RegistryPath, registry.ToJsonString(), ct);

        using var driving = Driving.Open();
        using var shell = await OpenAsync(driving);

        await shell.Add();
        driving.Row(((ChoiceDialog)driving.Find(Adding.Title)).Choices, "network");
        driving.Enter();

        var asking = (ChoiceDialog)driving.Find(Adding.IncludeTitle);

        Assert.Contains(
            "It is in the acme of another computer now, and leaves that one. What it owes there stays there. "
            + "It cannot go back while this computer has a project of that name.",
            asking.Described,
            StringComparison.Ordinal);

        driving.Row(asking.Choices, Adding.NotNow);
        await driving.PressThenSettleAsync(Key.Enter, () => shell.Settled);

        // By its folder it says so too, alone and in a list (review, lens 3 round 16).
        Assert.StartsWith("It is in the acme of another computer now", Adding.Leaves(Workspace, RegistryPath, "acme"), StringComparison.Ordinal);
        Assert.Empty(Adding.Leaves(Workspace, RegistryPath, "beta"));

        ProjectSettings acme = new(ProjectName.Create("acme"), "acme.db", "http://127.0.0.1:1", null);
        EnrollmentEntry[] ticked = [new(Workspace, "network", null, Unattended: false), new(Path.GetTempPath(), "orders", null, Unattended: false)];
        Assert.Contains("network is in the acme of another computer now", Onboarding.Asked(ticked, acme, RegistryPath), StringComparison.Ordinal);
        Assert.DoesNotContain("another computer", Onboarding.Asked(ticked[1..], acme, RegistryPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agent_already_in_this_project_is_not_offered_and_browsing_opens()
    {
        await RegistryAsync("acme");

        using var driving = Driving.Open();
        using var shell = await OpenAsync(driving);

        await shell.Add();

        // Nothing to pick, so the flow is the one for a checkout not yet enrolled.
        Assert.True(driving.Has(Browsing.Name), "the folder picker did not open");
        Assert.DoesNotContain("Pick an agent already on this machine", driving.Text(), StringComparison.Ordinal);
    }

    [Fact]
    [Slow]
    public async Task Including_a_picked_agent_records_it_here_and_changes_no_repository_file()
    {
        await RegistryAsync("beta");

        var launch = await File.ReadAllBytesAsync(LaunchFile, TestContext.Current.CancellationToken);

        using var driving = Driving.Open();
        using var shell = await OpenAsync(driving);

        await shell.Add();

        driving.Row(((ChoiceDialog)driving.Find(Adding.Title)).Choices, "network");
        driving.Enter();

        driving.Row(((ChoiceDialog)driving.Find(Adding.IncludeTitle)).Choices, Adding.Include);
        await driving.PressThenSettleAsync(Key.Enter, () => shell.Settled);

        Assert.Contains(Adding.Added, shell.Said, StringComparison.Ordinal);
        Assert.Equal(launch, await File.ReadAllBytesAsync(LaunchFile, TestContext.Current.CancellationToken));

        var agent = JsonNode.Parse(await File.ReadAllTextAsync(RegistryPath, TestContext.Current.CancellationToken))!
            ["agents"]![Identity]!;

        Assert.Equal("network", agent["name"]!.GetValue<string>());
        Assert.Equal(
            ["acme", "beta"],
            ((JsonObject)agent["projects"]!).Select(pair => pair.Key).Order(StringComparer.Ordinal));
    }
}
