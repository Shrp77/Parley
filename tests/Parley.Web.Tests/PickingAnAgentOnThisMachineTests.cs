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
/// offers each one <i>Include in a project</i>, and a project's Register panel offers <i>Pick an agent already on this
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
    public async Task All_agents_offers_each_one_on_this_machine_to_include_in_a_project_it_is_not_in()
    {
        var registry = await File.ReadAllTextAsync(Registry, TestContext.Current.CancellationToken);

        using var console = new RootConsole(_root);
        using var client = console.CreateClient();

        var page = await GetAsync(client, "/?tab=agents");

        Assert.Contains("On this machine", page, StringComparison.Ordinal);
        Assert.Contains("network", page, StringComparison.Ordinal);
        Assert.Contains("Include in a project", page, StringComparison.Ordinal);
        Assert.Contains($"name=\"agent\" value=\"{Network}\"", page, StringComparison.Ordinal);

        // Only the project it is not in already is offered. Read from its own chooser: the page's filter lists every project.
        var from = page.IndexOf($"id=\"include-{Network}\"", StringComparison.Ordinal);

        Assert.True(from >= 0, "no project chooser for the agent");

        var chooser = page[from..page.IndexOf("</select>", from, StringComparison.Ordinal)];

        Assert.Contains("<option value=\"alpha\">", chooser, StringComparison.Ordinal);
        Assert.DoesNotContain("<option value=\"beta\">", chooser, StringComparison.Ordinal);

        // An entry that cannot be used is a row naming its identity and why, never a gap.
        Assert.Contains(Broken, page, StringComparison.Ordinal);
        Assert.Contains("Cannot be used", page, StringComparison.Ordinal);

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
        Assert.Contains($"/Projects/Enrol?project=alpha&amp;agent={Network}", alpha, StringComparison.Ordinal);

        // Already in beta, so nothing to pick there; registering a repository stays offered.
        Assert.DoesNotContain("Pick an agent already on this machine", beta, StringComparison.Ordinal);
        Assert.Contains("name=\"workspace\"", beta, StringComparison.Ordinal);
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
        Assert.Contains("No file in it changes, unless its", page, StringComparison.Ordinal);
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
