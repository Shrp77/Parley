using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Parley.Client;
using Parley.Configuration;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>
/// All Agents as rows with a box each, and the bar that acts on the ticked ones: Add to project and Start a conversation
/// (the owner, exchange #91).
/// </summary>
/// <remarks>
/// <para>
/// <b>What the bar leads to only asks.</b> Both pages are GETs that say what would happen and change nothing; only Add to
/// project's own confirmation writes, and it writes this machine's registry through the enrolment every surface runs.
/// </para>
/// <para>
/// A console of its own following a root in a temp folder, so the registry it reads and writes is this test's. The test
/// that writes refuses to run with <c>PARLEY_NODE_CONFIG</c> set, which would point the console at a live registry.
/// </para>
/// </remarks>
[Integration]
public sealed partial class TickingAgentsOnAllAgentsTests : IDisposable
{
    private const string Network = "3f2b86d1-9c47-4a05-b8e3-51d0c7a29e64";
    private const string Broken = "1c3e5a77-3b41-4e0e-8a6f-7c4b2d9e5012";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-tick-" + Guid.NewGuid().ToString("N"));

    public TickingAgentsOnAllAgentsTests()
    {
        Directory.CreateDirectory(Path.Combine(Workspace, ".git"));
        File.WriteAllText(Launch, $$"""{ "parleyAgentId": "{{Network}}", "mcpServers": { "parley": { "command": "parley-mcp" } } }""");

        ProjectManifest.Write(
            _root,
            [
                new ProjectSettings(ProjectName.Create("alpha"), Path.Combine(_root, "a.db"), "http://127.0.0.1:2", null),
                new ProjectSettings(ProjectName.Create("beta"), Path.Combine(_root, "b.db"), "http://127.0.0.1:3", null),
            ]);

        // network is enrolled on this machine and in no project, so no broker lists it.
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
                        ["projects"] = new JsonObject(),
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

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Here => MachineName.Current;

    private string Workspace => Path.Combine(_root, "infra");

    private string Launch => Path.Combine(Workspace, ".mcp.json");

    private string Registry => Path.Combine(_root, NodeCatalogue.DefaultFileName);

    [Fact]
    public async Task The_page_has_a_bar_for_the_ticked_agents_and_a_box_to_tick_every_one()
    {
        using var console = new TwoProjects(_root);
        using var client = console.CreateClient();

        var page = await GetAsync(client, "/?tab=agents");

        Assert.Contains("<form id=\"agent-pick\" method=\"get\"", page, StringComparison.Ordinal);
        Assert.Contains("data-pick-bar", page, StringComparison.Ordinal);
        Assert.Contains("formaction=\"/Projects/IncludeMany\"", page, StringComparison.Ordinal);
        Assert.Contains("Add to project", page, StringComparison.Ordinal);
        Assert.Contains("formaction=\"/Conversations/Start\"", page, StringComparison.Ordinal);
        Assert.Contains("Start a conversation", page, StringComparison.Ordinal);
        Assert.Contains("<button type=\"reset\" form=\"agent-pick\"", page, StringComparison.Ordinal);
        Assert.Contains("data-pick-all", page, StringComparison.Ordinal);

        // On a phone the last two are a menu above the dots its script shows (FR-010); with no script the dots stay hidden and
        // both are in the bar. Each box is in a label, whose finger-sized area is the stylesheet's.
        Assert.Matches("(?s)<button type=\"button\"[^>]*data-pick-more aria-expanded=\"false\" aria-controls=\"pick-others\"[^>]*hidden>.*<div class=\"pick-others\" id=\"pick-others\">.*IncludeMany.*Conversations/Start.*</div>\\s*<button type=\"reset\"", page);
        Assert.Contains("<label><input type=\"checkbox\" data-pick-all", page, StringComparison.Ordinal);
        var css = await client.GetStringAsync(new Uri("/brand/components.css", UriKind.Relative), Ct);
        Assert.Matches(@"(?s)@media \(hover: none\), \(max-width: 64rem\) \{\s*\.pick-bar button \{ min-height: 3rem; \}.*?\.dgrid-head:has\(\.pick-cell\) \{ min-height: 3rem;.*?\.pick-cell label::after \{[^}]*width: 3rem; height: 3rem;", css);

        // The card that listed this machine's agents apart is gone: they are rows of the grid.
        Assert.DoesNotContain("machine-agents", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_agent_is_a_row_with_a_box_an_agent_in_no_project_included()
    {
        using var console = new TwoProjects(_root);
        console.Alpha.Registry.Add(Row("orders@" + Here));
        using var client = console.CreateClient();

        var lines = await GetAsync(client, "/?tab=agents&handler=AgentTable");

        Assert.Equal(["network@" + Here, "orders@" + Here], [.. Boxes(lines).Order(StringComparer.Ordinal)]);
        Assert.Contains("data-local", lines, StringComparison.Ordinal);
        Assert.Contains("In no project yet", lines, StringComparison.Ordinal);

        // An entry that cannot be used is said under the rows, with its identity, never a row of its own.
        Assert.Contains("data-unusable", lines, StringComparison.Ordinal);
        Assert.Contains(Broken, lines, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agent_a_broker_lists_is_never_drawn_as_only_this_machines_when_a_filter_hides_it()
    {
        // This machine includes it in beta, and only alpha's broker lists it. A search for "beta" leaves alpha's row out, and
        // the registry's row must not stand in for it: a broker lists it, so it is not only this machine's. (A project
        // filter reads only that project's broker, so there an agent it does not list is rightly not started there.)
        var registry = JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!;
        registry["agents"]![Network]!["projects"] = new JsonObject { ["beta"] = new JsonObject() };
        await File.WriteAllTextAsync(Registry, registry.ToJsonString(), Ct);

        using var console = new TwoProjects(_root);
        console.Alpha.Registry.Add(Row("network@" + Here));
        using var client = console.CreateClient();

        var searched = await GetAsync(client, "/?tab=agents&q=beta&handler=AgentTable");

        Assert.Empty(Boxes(searched));
        Assert.DoesNotContain("data-local", searched, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_page_that_takes_fewer_than_were_ticked_says_how_many_it_took()
    {
        using var console = new TwoProjects(_root);
        using var client = console.CreateClient();

        var query = string.Join('&', Enumerable.Range(0, Parley.Web.Pages.Shared.TickedAgents.Most + 1).Select(i => $"agent=a{i}@pc"));
        var taken = $"{Parley.Web.Pages.Shared.TickedAgents.Most} of {Parley.Web.Pages.Shared.TickedAgents.Most + 1} taken";

        Assert.Contains(taken, await GetAsync(client, "/Conversations/Start?" + query), StringComparison.Ordinal);
        Assert.Contains(taken, await GetAsync(client, "/Projects/IncludeMany?" + query), StringComparison.Ordinal);
        Assert.DoesNotMatch(TakenLine(), await GetAsync(client, "/Conversations/Start?agent=a1@pc"));
    }

    [Fact]
    public async Task An_agent_only_this_machine_knows_is_left_out_by_a_state_filter()
    {
        using var console = new TwoProjects(_root);
        using var client = console.CreateClient();

        var lines = await GetAsync(client, "/?tab=agents&state=startable&handler=AgentTable");

        Assert.Empty(Boxes(lines));
    }

    [Fact]
    public async Task Add_to_project_says_what_happens_to_each_and_writes_nothing()
    {
        var registry = await File.ReadAllBytesAsync(Registry, Ct);
        var launch = await File.ReadAllBytesAsync(Launch, Ct);

        using var console = new TwoProjects(_root);
        using var client = console.CreateClient();

        var page = WebUtility.HtmlDecode(await GetAsync(
            client, $"/Projects/IncludeMany?project=alpha&agent=network@{Here}&agent=orders@elsewhere&agent=ghost@{Here}"));

        Assert.Contains("Add agents to alpha", page, StringComparison.Ordinal);
        Assert.Contains("It is on another machine, elsewhere.", page, StringComparison.Ordinal);
        Assert.Contains("has no agent of that name", page, StringComparison.Ordinal);
        Assert.Contains("Include 1 agent in alpha", page, StringComparison.Ordinal);

        // Only the agent that can be included goes in the form that writes.
        var form = page[page.IndexOf("method=\"post\"", StringComparison.Ordinal)..];
        Assert.Contains($"name=\"Agent\" value=\"network@{Here}\"", form, StringComparison.Ordinal);
        Assert.DoesNotContain("orders@elsewhere", form, StringComparison.Ordinal);

        Assert.Equal(registry, await File.ReadAllBytesAsync(Registry, Ct));
        Assert.Equal(launch, await File.ReadAllBytesAsync(Launch, Ct));
    }

    [Fact]
    public async Task Add_to_project_with_no_project_chosen_offers_a_choice_and_no_button()
    {
        using var console = new TwoProjects(_root);
        using var client = console.CreateClient();

        var page = await GetAsync(client, $"/Projects/IncludeMany?agent=network@{Here}");

        Assert.Contains("Choose a project", page, StringComparison.Ordinal);
        Assert.DoesNotContain("method=\"post\"", page, StringComparison.Ordinal);
    }

    /// <summary>
    /// The POST hands the ticked agent to the enrolment every surface runs, for the project chosen, and the Enrol page
    /// watches the run. What enrolment then writes is <c>EnrolOnceTests</c>' to hold: it starts each agent, which needs the
    /// project's broker, so here, with none answering, it refuses whole and writes nothing, and says so.
    /// </summary>
    [Fact]
    public async Task Including_hands_the_ticked_agent_to_the_enrolment_for_the_project_chosen()
    {
        Assert.SkipWhen(
            Environment.GetEnvironmentVariable(NodeCatalogue.PathVariable) is { Length: > 0 },
            $"{NodeCatalogue.PathVariable} is set, so the console would write that registry rather than this test's.");

        using var console = new TwoProjects(_root);
        using var client = console.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var opening = await client.GetAsync(new Uri($"/Projects/IncludeMany?project=alpha&agent=network@{Here}", UriKind.Relative), Ct);
        var html = await opening.Content.ReadAsStringAsync(Ct);
        var token = Token().Match(html).Groups[1].Value;

        Assert.NotEmpty(token);

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/Projects/IncludeMany?handler=Apply", UriKind.Relative))
        {
            Content = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("Project", "alpha"),
                new KeyValuePair<string, string>("Agent", "network@" + Here),
                new KeyValuePair<string, string>("__RequestVerificationToken", token),
            ]),
        };

        if (opening.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            request.Headers.Add("Cookie", string.Join("; ", cookies.Select(c => c.Split(';')[0])));
        }

        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        var running = response.Headers.Location!.OriginalString;

        Assert.Contains("/Projects/Enrol?handler=Running", running, StringComparison.Ordinal);
        Assert.Contains("project=alpha", running, StringComparison.Ordinal);

        // The Enrol page watches the run, listing the one agent handed to it.
        var watched = await GetAsync(client, running);

        Assert.Contains("data-role=\"network\"", watched, StringComparison.Ordinal);
        Assert.Contains("Registering 1 repository", watched, StringComparison.Ordinal);

        // It finishes beyond the request: with alpha's broker not answering, enrolment says so about alpha and writes nothing.
        var run = RunId().Match(running).Groups[1].Value;
        var deadline = DateTime.UtcNow.AddSeconds(30);
        string? said = null;

        while (said is null && DateTime.UtcNow < deadline)
        {
            await Task.Delay(200, Ct);

            using var result = await client.GetAsync(new Uri($"/Projects/Enrol?handler=Result&run={run}&project=alpha", UriKind.Relative), Ct);

            if (result.StatusCode == HttpStatusCode.OK)
            {
                said = WebUtility.HtmlDecode(await result.Content.ReadAsStringAsync(Ct));
            }
        }

        Assert.NotNull(said);
        Assert.Contains("the broker for 'alpha'", said, StringComparison.Ordinal);
        Assert.Contains("Nothing was included.", said, StringComparison.Ordinal);
        Assert.False(IncludedIn("alpha"));
    }

    [Fact]
    public async Task Including_none_that_can_be_writes_nothing_and_says_so()
    {
        var registry = await File.ReadAllBytesAsync(Registry, Ct);

        using var console = new TwoProjects(_root);
        using var client = console.CreateClient();

        var opening = await client.GetAsync(new Uri("/Projects/IncludeMany?project=alpha&agent=orders@elsewhere", UriKind.Relative), Ct);
        var html = await opening.Content.ReadAsStringAsync(Ct);

        // No button is offered; posting anyway changes nothing.
        Assert.DoesNotContain("method=\"post\"", html, StringComparison.Ordinal);

        var token = Token().Match(html).Groups[1].Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/Projects/IncludeMany?handler=Apply", UriKind.Relative))
        {
            Content = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("Project", "alpha"),
                new KeyValuePair<string, string>("Agent", "orders@elsewhere"),
                new KeyValuePair<string, string>("__RequestVerificationToken", token),
            ]),
        };

        if (opening.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            request.Headers.Add("Cookie", string.Join("; ", cookies.Select(c => c.Split(';')[0])));
        }

        using var response = await client.SendAsync(request, Ct);

        if (token.Length > 0)
        {
            Assert.Contains("Nothing was included", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        Assert.NotEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(registry, await File.ReadAllBytesAsync(Registry, Ct));
    }

    [Fact]
    public async Task Start_offers_only_the_projects_every_ticked_agent_is_in()
    {
        using var console = new TwoProjects(_root);
        console.Alpha.Registry.Add(Row("orders@pc"));
        console.Alpha.Registry.Add(Row("billing@pc"));
        console.Beta.Registry.Add(Row("orders@pc"));
        using var client = console.CreateClient();

        var both = await GetAsync(client, "/Conversations/Start?agent=orders@pc&agent=billing@pc");

        Assert.Contains("<option value=\"alpha\">alpha</option>", both, StringComparison.Ordinal);
        Assert.DoesNotContain("<option value=\"beta\">", both, StringComparison.Ordinal);
        Assert.Contains("action=\"/Conversations/Detail\"", both, StringComparison.Ordinal);
        Assert.Contains("name=\"With\" value=\"orders@pc\"", both, StringComparison.Ordinal);
        Assert.Contains("name=\"With\" value=\"billing@pc\"", both, StringComparison.Ordinal);
        Assert.DoesNotContain("method=\"post\"", both, StringComparison.Ordinal);

        var alone = await GetAsync(client, "/Conversations/Start?agent=orders@pc");

        Assert.Contains("<option value=\"alpha\">alpha</option>", alone, StringComparison.Ordinal);
        Assert.Contains("<option value=\"beta\">beta</option>", alone, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Start_with_no_shared_project_says_where_each_agent_is()
    {
        using var console = new TwoProjects(_root);
        console.Alpha.Registry.Add(Row("orders@pc"));
        console.Beta.Registry.Add(Row("billing@pc"));
        var retired = Row("refunds@pc");
        retired.Status = Wire.AgentStatus.Retired;
        console.Alpha.Registry.Add(retired);
        using var client = console.CreateClient();

        var page = await GetAsync(client, "/Conversations/Start?agent=orders@pc&agent=billing@pc&agent=refunds@pc");

        Assert.Contains("These agents share no project", page, StringComparison.Ordinal);
        Assert.Contains("<strong>orders@pc</strong>: in alpha", page, StringComparison.Ordinal);
        Assert.Contains("<strong>billing@pc</strong>: in beta", page, StringComparison.Ordinal);
        Assert.Contains("<strong>refunds@pc</strong>: in no project", page, StringComparison.Ordinal);
        Assert.DoesNotContain("action=\"/Conversations/Detail\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Start_with_nothing_ticked_says_so()
    {
        using var console = new TwoProjects(_root);
        using var client = console.CreateClient();

        var page = await GetAsync(client, "/Conversations/Start");

        Assert.Contains("No agent was ticked", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Adding_from_a_projects_register_with_nothing_ticked_speaks_of_that_project_and_leads_back_to_it()
    {
        // Review gate round 2 on #129: the Register dialog leads here too, and the page spoke only of All Agents.
        using var console = new TwoProjects(_root);
        using var client = console.CreateClient();

        var fromProject = await GetAsync(client, "/Projects/IncludeMany?project=alpha&from=project");
        var fromAllAgents = await GetAsync(client, "/Projects/IncludeMany?project=alpha");

        Assert.Contains("Tick the agents to add in alpha&#x27;s Register first.", fromProject, StringComparison.Ordinal);
        Assert.Contains("<a href=\"/?tab=agents&amp;project=alpha\">Back to alpha</a>", fromProject, StringComparison.Ordinal);
        Assert.Contains("Tick the agents on All Agents first.", fromAllAgents, StringComparison.Ordinal);
        Assert.Contains("<a href=\"/?tab=agents\">Back to All Agents</a>", fromAllAgents, StringComparison.Ordinal);
    }

    private bool IncludedIn(string project)
    {
        try
        {
            var read = JsonNode.Parse(File.ReadAllText(Registry));

            return read?["agents"]?[Network]?["projects"]?[project] is not null;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static Wire.RegistryRow Row(string name) =>
        new() { Name = name, Adapter = "claude-code", Tier = Wire.AgentTier.Full, Status = Wire.AgentStatus.Active };

    private static Task<string> GetAsync(HttpClient client, string path) =>
        client.GetStringAsync(new Uri(path, UriKind.Relative), Ct);

    private static IEnumerable<string> Boxes(string lines) =>
        BoxValue().Matches(lines).Select(m => WebUtility.HtmlDecode(m.Groups[1].Value));

    [GeneratedRegex("<input type=\"checkbox\" name=\"agent\" value=\"([^\"]+)\" form=\"agent-pick\" data-pick")]
    private static partial Regex BoxValue();

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex Token();

    [GeneratedRegex("run=([^&]+)")]
    private static partial Regex RunId();

    [GeneratedRegex(@"\d+ of \d+ taken")]
    private static partial Regex TakenLine();

    /// <summary>A console following this test's root, with a scripted broker for each of its two projects.</summary>
    private sealed class TwoProjects(string root) : WebApplicationFactory<Program>
    {
        public ScriptedExport Alpha { get; } = new();

        public ScriptedExport Beta { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            ArgumentNullException.ThrowIfNull(builder);

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<BrokerDirectory>();
                services.AddSingleton(_ => BrokerDirectory.FollowingRoot(
                    root,
                    address => GrpcChannel.ForAddress(
                        address,
                        new GrpcChannelOptions
                        {
                            HttpHandler = address.Contains(":2", StringComparison.Ordinal) ? Alpha : Beta,
                            DisposeHttpClient = false,
                        })));
            });
        }
    }
}
