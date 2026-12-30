using System.Text.Json.Nodes;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Parley.Client;
using Parley.Configuration;
using Parley.Core;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>
/// Including an agent already on this machine in a project, from the web console (feature 034, T035 and T035a): All Agents
/// draws each one as a row to tick and add to a project, and a project's Register panel offers <i>Pick an agent already on this
/// machine</i>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Only GETs, and nothing is written by one.</b> Both offers lead to the Enrol page, which describes what including the
/// agent would write and writes nothing until it is confirmed; the write is the command line's own enrolment, which
/// <c>EnrolOnceTests</c> holds. What is held here is what the pages offer, read from this machine's registry, and that a
/// look changes no file.
/// </para>
/// <para>
/// A console of its own following a root in a temp folder, so the registry it reads is this test's and never a
/// developer's.
/// </para>
/// </remarks>
[Integration]
public sealed class PickingAnAgentOnThisMachineTests : IDisposable
{
    private const string Network = "3f2b86d1-9c47-4a05-b8e3-51d0c7a29e64";
    private const string Broken = "1c3e5a77-3b41-4e0e-8a6f-7c4b2d9e5012";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-pick-" + Guid.NewGuid().ToString("N"));

    public PickingAnAgentOnThisMachineTests()
    {
        Directory.CreateDirectory(Path.Combine(Workspace, ".git"));
        File.WriteAllText(Launch, $$"""{ "parleyAgentId": "{{Network}}", "mcpServers": { "parley": { "command": "parley-mcp" } } }""");

        ProjectManifest.Write(
            _root,
            [
                new ProjectSettings(ProjectName.Create("alpha"), Path.Combine(_root, "a.db"), "http://127.0.0.1:2", null),
                new ProjectSettings(ProjectName.Create("beta"), Path.Combine(_root, "b.db"), "http://127.0.0.1:3", null),
            ]);

        File.WriteAllText(
            Registry,
            new JsonObject
            {
                ["agents"] = new JsonObject
                {
                    [Network] = new JsonObject
                    {
                        ["name"] = "network",
                        ["command"] = "claude",
                        ["workspace"] = Workspace.Replace('\\', '/'),
                        ["projects"] = new JsonObject { ["beta"] = new JsonObject() },
                    },
                    [Broken] = new JsonObject { ["name"] = "Not A Name", ["command"] = "claude", ["projects"] = new JsonObject() },
                },
            }.ToJsonString());
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string Workspace => Path.Combine(_root, "infra");

    private string Launch => Path.Combine(Workspace, ".mcp.json");

    private string Registry => Path.Combine(_root, NodeCatalogue.DefaultFileName);

    private static Task<string> GetAsync(HttpClient client, string path) =>
        client.GetStringAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);

    [Fact]
    public async Task All_agents_draws_each_one_on_this_machine_as_a_row_to_tick()
    {
        var registry = await File.ReadAllTextAsync(Registry, TestContext.Current.CancellationToken);

        using var console = new RootConsole(_root);
        using var client = console.CreateClient();

        // No broker lists it, so it is this machine's row: ticked, it can be added to a project from the bar.
        var lines = await GetAsync(client, "/?tab=agents&handler=AgentTable");
        var name = "network@" + MachineName.Current;

        Assert.Contains($"data-agent=\"{name}\" data-local", lines, StringComparison.Ordinal);
        Assert.Contains($"name=\"agent\" value=\"{name}\" form=\"agent-pick\"", lines, StringComparison.Ordinal);
        Assert.Contains("<span class=\"project-chip\">beta</span>", lines, StringComparison.Ordinal);
        Assert.Contains("Not started yet", lines, StringComparison.Ordinal);

        // An entry that cannot be used is said with its identity and why, never a gap.
        Assert.Contains(Broken, lines, StringComparison.Ordinal);
        Assert.Contains("cannot be used", lines, StringComparison.Ordinal);

        Assert.Equal(registry, await File.ReadAllTextAsync(Registry, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_projects_register_panel_offers_the_agents_on_this_machine_not_in_it()
    {
        using var console = new RootConsole(_root);
        using var client = console.CreateClient();

        var alpha = await GetAsync(client, "/?tab=agents&project=alpha");
        var beta = await GetAsync(client, "/?tab=agents&project=beta");

        Assert.Contains("Pick an agent already on this machine", alpha, StringComparison.Ordinal);

        // A box to tick, carrying the agent's whole name, in a form that leads to the page that adds the ticked ones.
        Assert.Contains("action=\"/Projects/IncludeMany\"", alpha, StringComparison.Ordinal);
        Assert.Contains("<input type=\"hidden\" name=\"from\" value=\"project\" />", alpha, StringComparison.Ordinal);
        Assert.Contains($"type=\"checkbox\" name=\"agent\" value=\"network@{MachineName.Current}\" data-pick-one", alpha, StringComparison.Ordinal);

        // Already in beta, so nothing to pick there; registering a repository stays offered.
        Assert.DoesNotContain("Pick an agent already on this machine", beta, StringComparison.Ordinal);
        Assert.Contains("name=\"workspace\"", beta, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agent_whose_name_another_shares_is_offered_by_its_identity_not_as_a_box()
    {
        // The Add page finds a ticked agent by name and refuses a name two entries share, so a box for either would only be
        // refused there.
        const string Twin = "5d1e8a3c-7b2f-4c69-9e04-2a6b8f1c3d70";
        var registry = JsonNode.Parse(File.ReadAllText(Registry))!;
        registry["agents"]![Twin] = new JsonObject
        {
            ["name"] = "network",
            ["command"] = "claude",
            ["workspace"] = Path.Combine(_root, "other").Replace('\\', '/'),
            ["projects"] = new JsonObject(),
        };
        File.WriteAllText(Registry, registry.ToJsonString());

        using var console = new RootConsole(_root);
        using var client = console.CreateClient();

        var alpha = await GetAsync(client, "/?tab=agents&project=alpha");

        Assert.DoesNotContain($"value=\"network@{MachineName.Current}\" data-pick-one", alpha, StringComparison.Ordinal);
        Assert.Contains($"/Projects/Enrol?project=alpha&amp;agent={Network}", alpha, StringComparison.Ordinal);
        Assert.Contains($"/Projects/Enrol?project=alpha&amp;agent={Twin}", alpha, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_folder_dialog_offers_the_folder_holding_this_machines_agents()
    {
        using var console = new RootConsole(_root);
        using var client = console.CreateClient();

        var places = await PlacesAsync(client);

        Assert.Equal("This computer", places["computer"]);
        Assert.Equal(_root, places["repositories"]);
    }

    [Fact]
    public async Task The_folder_dialog_never_offers_or_looks_up_a_place_on_another_machine()
    {
        // Two agents whose folders are on a share: the folder holding both names another machine, and looking it up would
        // offer the person's credentials there. TEST-NET never routes, so a lookup that slipped through shows as a wait.
        // Only Windows reads //host/share as another machine: elsewhere it is a local folder that is not there, so a
        // missing guard would pass unseen. The guard's text rule is held on every platform by
        // NoPathIsLookedUpOnAnotherMachineTests.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows looks a //host/share path up on another machine.");

        var registry = new JsonObject
        {
            ["agents"] = new JsonObject
            {
                [Network] = new JsonObject { ["name"] = "network", ["command"] = "claude", ["workspace"] = "//192.0.2.1/share/x/network", ["projects"] = new JsonObject() },
                [Broken] = new JsonObject { ["name"] = "billing", ["command"] = "claude", ["workspace"] = "//192.0.2.1/share/x/billing", ["projects"] = new JsonObject() },
            },
        };
        File.WriteAllText(Registry, registry.ToJsonString());

        using var console = new RootConsole(_root);
        using var client = console.CreateClient();
        var waited = System.Diagnostics.Stopwatch.StartNew();

        var places = await PlacesAsync(client);

        Assert.False(places.ContainsKey("repositories"), $"a place on another machine was offered: {places.GetValueOrDefault("repositories")}");
        Assert.True(waited.Elapsed < TimeSpan.FromSeconds(5), $"the dialog waited {waited.Elapsed}, as a lookup would");
    }

    /// <summary>The places the folder dialog's first answer offers, by kind.</summary>
    private static async Task<Dictionary<string, string>> PlacesAsync(HttpClient client)
    {
        using var json = System.Text.Json.JsonDocument.Parse(await GetAsync(client, "/?handler=Folders&path="));

        Assert.False(json.RootElement.GetProperty("capped").GetBoolean());

        return json.RootElement.GetProperty("places").EnumerateArray().ToDictionary(
            place => place.GetProperty("kind").GetString()!,
            place => place.GetProperty("kind").GetString() == "computer"
                ? place.GetProperty("name").GetString()!
                : place.GetProperty("path").GetString()!,
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task One_in_another_computers_project_of_that_name_is_offered_and_said_to_move()
    {
        await File.WriteAllTextAsync(
            Registry,
            (await File.ReadAllTextAsync(Registry, TestContext.Current.CancellationToken))
                .Replace("\"beta\":{}", "\"beta\":{\"broker\":\"http://127.0.0.1:19101\"}", StringComparison.Ordinal),
            TestContext.Current.CancellationToken);

        using var console = new RootConsole(_root);
        using var client = console.CreateClient();

        var page = await GetAsync(client, $"/Projects/Enrol?project=beta&agent={Network}");

        Assert.DoesNotContain("already in beta", page, StringComparison.Ordinal);
        Assert.Contains("Moves from", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Those stay as they are.", page, StringComparison.Ordinal);

        const string Leaves = "It is in the beta of another computer now, and leaves that one. What it owes there stays there. "
            + "It cannot go back while this computer has a project of that name.";
        Assert.Contains(Leaves, page, StringComparison.Ordinal);

        // The usual way in: the Register dialog's ticks and All Agents lead to this page, which said it only after the move.
        var ticked = $"/Projects/IncludeMany?agent=network@{MachineName.Current}&project=";
        Assert.Contains(Leaves, await GetAsync(client, ticked + "beta"), StringComparison.Ordinal);
        Assert.DoesNotContain("another computer now", await GetAsync(client, ticked + "alpha"), StringComparison.Ordinal);

        // By its folder, alone and in a list, the page knew the agent by neither its name here nor its project.
        var folder = Uri.EscapeDataString(Workspace);
        Assert.Contains(Leaves, await GetAsync(client, $"/Projects/Enrol?project=beta&workspace={folder}&role=network"), StringComparison.Ordinal);
        var list = await GetAsync(client, $"/Projects/Enrol?project=beta&folder={Uri.EscapeDataString(Path.GetDirectoryName(Workspace)!)}");
        Assert.Contains(Leaves, list, StringComparison.Ordinal);
        Assert.Contains("already an agent", list, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Picking_one_describes_what_including_it_writes_and_writes_nothing()
    {
        var launch = await File.ReadAllBytesAsync(Launch, TestContext.Current.CancellationToken);
        var registry = await File.ReadAllBytesAsync(Registry, TestContext.Current.CancellationToken);

        using var console = new RootConsole(_root);
        using var client = console.CreateClient();

        var page = await GetAsync(client, $"/Projects/Enrol?project=alpha&agent={Network}");

        Assert.Contains("Include network in alpha", page, StringComparison.Ordinal);
        Assert.Contains("Nothing in it changes, except that <code>.parley/peers.md</code>", page, StringComparison.Ordinal);
        Assert.Contains("Include it and start it", page, StringComparison.Ordinal);

        // The form carries the identity and the project, and nothing the registry holds: name and folder are read again
        // from it on the POST.
        Assert.Contains($"name=\"Agent\" value=\"{Network}\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"Workspace\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"Role\"", page, StringComparison.Ordinal);

        Assert.Equal(launch, await File.ReadAllBytesAsync(Launch, TestContext.Current.CancellationToken));
        Assert.Equal(registry, await File.ReadAllBytesAsync(Registry, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("beta", Network, "already in beta")]
    [InlineData("alpha", Broken, "cannot use that agent")]
    [InlineData("alpha", "9a9a9a9a-0000-4000-8000-000000000000", "no such agent")]
    public async Task An_agent_that_cannot_be_included_says_why_and_offers_nothing(string project, string agent, string reason)
    {
        using var console = new RootConsole(_root);
        using var client = console.CreateClient();

        var page = await GetAsync(client, $"/Projects/Enrol?project={project}&agent={agent}");

        Assert.Contains(reason, page, StringComparison.Ordinal);
        Assert.Contains("Nothing was written.", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Include it and start it", page, StringComparison.Ordinal);
    }

    /// <summary>A console following this test's root, whose brokers are never reached.</summary>
    private sealed class RootConsole(string root) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            ArgumentNullException.ThrowIfNull(builder);

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<BrokerDirectory>();
                services.AddSingleton(_ => BrokerDirectory.FollowingRoot(
                    root,
                    address => GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpHandler = new ScriptedExport(), DisposeHttpClient = true })));
            });
        }
    }
}
