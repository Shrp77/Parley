using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Parley.Broker;
using Parley.Configuration;
using Parley.Core;
using Parley.Server;
using Parley.Store;
using Xunit;

namespace Parley.Mcp.Tests;

/// <summary>
/// One adapter, one set of tools, every project a checkout is in on its machine (feature 034, User Story 1; SPEC.md
/// §4.1.2; FR-006 to FR-013).
/// </summary>
/// <remarks>
/// <para>
/// Two real brokers on loopback sockets, one per project, and a machine root in a temporary folder whose registry names
/// the checkout. Nothing here reads the registry of the machine running the suite: <see cref="RegistryRig.Variables"/>
/// names the rig's root and registry and nothing else.
/// </para>
/// <para>
/// What the tools say per project (a <c>project</c> on every act, and on every result) is feature 034's T025; the two
/// tests that need it are skipped until then and say so.
/// </para>
/// </remarks>
[Integration]
public sealed class OneAdapterTests : IDisposable
{
    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(200);

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private readonly RegistryRig _rig = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AgentName Infra => AgentName.Create("infra@" + TestMachine.Name);

    public void Dispose() => _rig.Dispose();

    // ---- who the adapter is (T021) ----

    [Fact]
    public void The_name_is_the_registrys_found_by_the_checkouts_identity_and_no_variable_changes_it()
    {
        var (folder, identity) = _rig.Checkout("infra");

        _rig.Enrol(identity, "infra", folder);

        var variables = _rig.Variables;
        var options = ServerOptions.Read(
            name => name == ServerOptions.AgentVariable ? "orders" : variables(name), folder);

        Assert.Null(options.NotEnrolled);
        Assert.Equal(Infra, options.Agent);
        Assert.Equal(identity, options.Identity);
        Assert.True(WorkspacePath.SameRepository(folder, options.Workspace));
    }

    [Fact]
    public void A_session_started_in_a_subfolder_finds_its_checkout()
    {
        var (folder, identity) = _rig.Checkout("infra");
        var deeper = Directory.CreateDirectory(Path.Combine(folder, "src", "deeper")).FullName;

        _rig.Enrol(identity, "infra", folder);

        Assert.Equal(Infra, ServerOptions.Read(_rig.Variables, deeper).Agent);
    }

    [Fact]
    public void An_identity_enrolled_from_another_folder_takes_no_name_and_says_why()
    {
        // R6: a commit that copies another agent's identity into this checkout finds that agent's entry naming the other
        // folder, and this process does not become it.
        var (folder, _) = _rig.Checkout("infra");
        var (elsewhere, identity) = _rig.Checkout("orders");

        _rig.Enrol(identity, "orders", elsewhere);
        File.WriteAllText(
            Path.Combine(folder, LaunchConfiguration.FileName),
            $$"""{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "parleyAgentId": "{{identity}}" }""");

        var refused = Assert.Throws<InvalidOperationException>(() => ServerOptions.Read(_rig.Variables, folder));

        Assert.Contains("another folder", refused.Message, StringComparison.Ordinal);
        Assert.Contains("parley enroll", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "infra" } } }""")]
    [InlineData("""{ "parley": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "infra", "PARLEY_PROJECT": "acme" } } }""")]
    public void An_old_launch_configuration_is_refused_naming_the_move(string entries)
    {
        var (folder, identity) = _rig.Checkout("infra", entries);

        _rig.Enrol(identity, "infra", folder);

        var refused = Assert.Throws<InvalidOperationException>(() => ServerOptions.Read(_rig.Variables, folder));

        Assert.Contains("parley enroll --move", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(NodeCatalogue.PathVariable)]
    [InlineData(ProjectManifest.PathVariable)]
    [InlineData(MachineName.Variable)]
    public void An_entry_that_chooses_the_registry_or_the_machine_is_refused(string variable)
    {
        // FR-004: no variable a server entry sets can decide which registry names this agent, or the machine half of its
        // name. The person's own environment may set them; a checked-in entry may not.
        var (folder, identity) = _rig.Checkout(
            "infra", $$"""{ "parley": { "command": "parley-mcp", "env": { "{{variable}}": "elsewhere" } } }""");

        _rig.Enrol(identity, "infra", folder);

        var refused = Assert.Throws<InvalidOperationException>(() => ServerOptions.Read(_rig.Variables, folder));

        Assert.Contains(variable, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unreadable_registry_stops_the_adapter_naming_the_file()
    {
        var (folder, _) = _rig.Checkout("infra");

        File.WriteAllText(_rig.Registry, "{ not json");

        var refused = Assert.Throws<InvalidOperationException>(() => ServerOptions.Read(_rig.Variables, folder));

        Assert.Contains(_rig.Registry, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_registry_line_from_before_the_move_is_not_enrolled_and_names_the_move()
    {
        var (folder, identity) = _rig.Checkout("infra");

        _rig.Enrol(identity, "infra", folder);

        // A command and a workspace and nothing else: the shape of a line from before the registry.
        var registry = JsonNode.Parse(File.ReadAllText(_rig.Registry))!;
        var line = registry["agents"]![identity.ToString()]!.AsObject();

        line.Remove("name");
        line.Remove("projects");
        File.WriteAllText(_rig.Registry, registry.ToJsonString());

        var options = ServerOptions.Read(_rig.Variables, folder);

        Assert.Contains("parley enroll --move", options.NotEnrolled, StringComparison.Ordinal);
    }

    // ---- the links (T022, T023) ----

    [Fact]
    public async Task One_adapter_attaches_in_every_project_with_one_name_and_each_projects_line()
    {
        // FR-006, FR-007: each broker sees an ordinary attach by the same agent, carrying that project's line.
        await using var acme = await LoopbackBroker.StartAsync();
        await using var beta = await LoopbackBroker.StartAsync();
        var options = Included(("acme", acme.Address, "Answers questions about the network."), ("beta", beta.Address, "Answers questions about DNS."));

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);

        Assert.All(links.Projects, project => Assert.Equal(LinkState.Attached, project.State));
        Assert.Equal(["acme", "beta"], links.Projects.Select(project => project.Project));
        Assert.Equal(1, acme.Runtime.SessionsFor(Infra));
        Assert.Equal(1, beta.Runtime.SessionsFor(Infra));
        Assert.Equal("Answers questions about the network.", acme.OwnsOf(Infra));
        Assert.Equal("Answers questions about DNS.", beta.OwnsOf(Infra));
    }

    [Fact]
    public async Task In_several_projects_an_act_that_names_none_is_refused_naming_each()
    {
        // FR-009, until each tool takes a project (T025): no link is chosen, so nothing can be sent anywhere.
        await using var acme = await LoopbackBroker.StartAsync();
        await using var beta = await LoopbackBroker.StartAsync();

        await using var links = await AdapterLinks.StartAsync(
            Included(("acme", acme.Address, null), ("beta", beta.Address, null)), Look, Ct);

        Assert.False(links.TryChoose(out _, out var why));
        Assert.Equal("project is required: this agent is in acme and beta", why);
    }

    [Fact]
    public async Task In_one_project_an_act_goes_there()
    {
        await using var acme = await LoopbackBroker.StartAsync();

        await using var links = await AdapterLinks.StartAsync(Included(("acme", acme.Address, null)), Look, Ct);

        Assert.True(links.TryChoose(out var link, out _));
        Assert.Equal("acme", link.Project);
    }

    [Fact]
    public async Task One_broker_down_stops_that_project_and_it_attaches_when_the_broker_comes_up()
    {
        // FR-010 and User Story 1, scenario 6.
        await using var acme = await LoopbackBroker.StartAsync();
        var down = await LoopbackBroker.FreeAddressAsync();

        await using var links = await AdapterLinks.StartAsync(Included(("acme", acme.Address, null), ("beta", down, null)), Look, Ct);

        var beta = links.Projects.Single(project => project.Project == "beta");

        Assert.Equal(LinkState.Unreachable, beta.State);
        Assert.Contains("cannot be reached", beta.Reason, StringComparison.Ordinal);
        Assert.Equal(LinkState.Attached, links.Projects.Single(project => project.Project == "acme").State);

        // Work in acme is unaffected.
        var listed = await links.Projects.Single(project => project.Project == "acme").Link!.Agents
            .ListAgentsAsync(new Transport.ListAgentsRequest { AskingAs = Infra.Value }, cancellationToken: Ct);

        Assert.NotEmpty(listed.Agents);

        await using var late = await LoopbackBroker.StartAsync(down);

        await Eventually(() => links.Projects.Single(project => project.Project == "beta").State == LinkState.Attached);
        Assert.Equal(1, late.Runtime.SessionsFor(Infra));
    }

    [Fact]
    public async Task An_agent_retired_in_one_project_stops_only_that_project()
    {
        // FR-010, T023: before, a retirement ended the process, and with it every other project.
        await using var acme = await LoopbackBroker.StartAsync();
        await using var beta = await LoopbackBroker.StartAsync();
        var options = Included(("acme", acme.Address, null), ("beta", beta.Address, null));

        await beta.RegisterAndRetireAsync(options);

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);

        var retired = links.Projects.Single(project => project.Project == "beta");

        Assert.Equal(LinkState.Retired, retired.State);
        Assert.Contains("retired in beta", retired.Reason, StringComparison.Ordinal);
        Assert.Null(retired.Link);
        Assert.Equal(LinkState.Attached, links.Projects.Single(project => project.Project == "acme").State);
    }

    [Fact]
    public async Task An_agent_retired_while_attached_stops_that_link_when_its_broker_refuses_it_again()
    {
        // T023: the broker restarts, the link tries to attach again, and the broker refuses it as retired. That link stops
        // and says why; the other carries on, and so does the process.
        await using var acme = await LoopbackBroker.StartAsync();
        await using var beta = await LoopbackBroker.StartAsync();

        await using var links = await AdapterLinks.StartAsync(
            Included(("acme", acme.Address, null), ("beta", beta.Address, null)), Look, Ct);

        await beta.RetireAsync(Infra);
        await beta.RestartAsync();

        await Eventually(() => links.Projects.Single(project => project.Project == "beta").State == LinkState.Retired);

        Assert.Contains("retired in beta", links.Projects.Single(project => project.Project == "beta").Reason, StringComparison.Ordinal);
        Assert.Equal(LinkState.Attached, links.Projects.Single(project => project.Project == "acme").State);
        Assert.Equal(1, acme.Runtime.SessionsFor(Infra));
    }

    [Fact]
    public async Task A_checkout_in_no_project_starts_and_its_tools_say_so()
    {
        // FR-013.
        var (folder, identity) = _rig.Checkout("infra");

        _rig.Enrol(identity, "infra", folder);

        var options = ServerOptions.Read(_rig.Variables, folder);

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);

        Assert.Empty(links.Projects);
        Assert.False(links.TryChoose(out _, out var why));
        Assert.Contains("in no project", why, StringComparison.Ordinal);
        Assert.Contains("parley enroll", why, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_checkout_nobody_enrolled_here_starts_and_its_tools_say_so()
    {
        var (folder, _) = _rig.Checkout("infra");

        var options = ServerOptions.Read(_rig.Variables, folder);

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);

        Assert.NotNull(options.NotEnrolled);
        Assert.Empty(links.Projects);
        Assert.False(links.TryChoose(out _, out var why));
        Assert.Contains("not enrolled", why, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_inclusion_connects_and_a_withdrawn_one_disconnects_without_a_restart()
    {
        // FR-012: within a minute; the look here is shortened so the test does not wait one.
        await using var acme = await LoopbackBroker.StartAsync();
        await using var beta = await LoopbackBroker.StartAsync();
        var options = Included(("acme", acme.Address, null));

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);

        _rig.Include(options.Identity, "beta", beta.Address);

        await Eventually(() => links.Projects.Any(project => project.Project == "beta" && project.State == LinkState.Attached));
        Assert.Equal(1, beta.Runtime.SessionsFor(Infra));

        _rig.Withdraw(options.Identity, "acme");

        await Eventually(() => links.Projects.All(project => project.Project != "acme") && acme.Runtime.SessionsFor(Infra) == 0);
        Assert.Equal(LinkState.Attached, links.Projects.Single().State);
    }

    [Fact]
    public async Task A_registry_that_does_not_read_cleanly_changes_nothing()
    {
        await using var acme = await LoopbackBroker.StartAsync();
        var options = Included(("acme", acme.Address, null));

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);

        File.WriteAllText(_rig.Registry, "{ \"agents\": { half");

        await Task.Delay(Look * 5, Ct);

        Assert.Equal(LinkState.Attached, links.Projects.Single().State);
        Assert.Equal(1, acme.Runtime.SessionsFor(Infra));
    }

    [Fact]
    public async Task A_project_with_no_address_is_found_among_this_machines_projects()
    {
        await using var acme = await LoopbackBroker.StartAsync();

        _rig.Name("acme", acme.Address);

        await using var links = await AdapterLinks.StartAsync(Included(("acme", null, null)), Look, Ct);

        Assert.Equal(LinkState.Attached, links.Projects.Single().State);
        Assert.Equal(1, acme.Runtime.SessionsFor(Infra));
    }

    [Fact]
    public async Task A_project_this_machine_does_not_have_is_gone_and_says_so()
    {
        await using var links = await AdapterLinks.StartAsync(Included(("removed", null, null)), Look, Ct);

        var gone = links.Projects.Single();

        Assert.Equal(LinkState.Gone, gone.State);
        Assert.Contains("no project named removed", gone.Reason, StringComparison.Ordinal);
        Assert.False(links.TryChoose(out _, out var why));
        Assert.Contains("removed", why, StringComparison.Ordinal);
    }

    // ---- what the tools say per project (T025) ----

    [Fact(Skip = "Needs project on every tool (feature 034, T025): a reply naming no project, with the same exchange number in acme and beta, is refused naming both and sends nothing.")]
    public Task The_same_exchange_number_in_two_projects_is_never_guessed_between() => Task.CompletedTask;

    [Fact(Skip = "Needs project on every result (feature 034, T025): the roster and every collected message say which project each belongs to.")]
    public Task Everything_the_agent_receives_names_its_project() => Task.CompletedTask;

    // ---- helpers ----

    /// <summary>Enrols a checkout as infra, includes it in each project, and reads who its adapter is.</summary>
    private ServerOptions Included(params (string Project, string? Broker, string? Owns)[] projects)
    {
        var (folder, identity) = _rig.Checkout("infra");

        _rig.Enrol(identity, "infra", folder);

        foreach (var (project, broker, owns) in projects)
        {
            _rig.Include(identity, project, broker, owns);
        }

        var options = ServerOptions.Read(_rig.Variables, folder);

        Assert.Null(options.NotEnrolled);

        return options;
    }

    private static async Task Eventually(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Patience;

        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "the condition did not hold within " + Patience);

            await Task.Delay(50, Ct);
        }
    }

    /// <summary>One project's broker on a loopback socket, over a store in memory that outlives a restart.</summary>
    private sealed class LoopbackBroker : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private ParleyServer _server;

        private LoopbackBroker(SqliteConnection connection, ParleyServer server)
        {
            _connection = connection;
            _server = server;
        }

        public string Address => _server.Addresses[0];

        public BrokerRuntime Runtime => _server.Runtime;

        public static async Task<LoopbackBroker> StartAsync(string address = "http://127.0.0.1:0")
        {
            var connection = ParleyDatabase.OpenInMemory();

            return new LoopbackBroker(connection, await ServeAsync(connection, address));
        }

        /// <summary>An address nothing listens on, which a broker may be started at later.</summary>
        public static async Task<string> FreeAddressAsync()
        {
            await using var held = await StartAsync();

            return held.Address;
        }

        /// <summary>Stops the broker and starts it again at the same address over the same store, as an upgrade does.</summary>
        public async Task RestartAsync()
        {
            var address = Address;

            await _server.DisposeAsync();
            _server = await ServeAsync(_connection, address);
        }

        public async Task RetireAsync(AgentName agent) =>
            Assert.Equal(1, await new AgentRepository(_connection).RetireAsync(agent, Ct));

        /// <summary>Attaches the agent once, so it has a row here, then retires it, as a person would.</summary>
        public async Task RegisterAndRetireAsync(ServerOptions options)
        {
            await using (await BrokerLink.StartAsync(options, new LinkTarget("beta", Address, null), Ct))
            {
            }

            var deadline = DateTime.UtcNow + Patience;

            while (Runtime.SessionsFor(options.Agent) > 0)
            {
                Assert.True(DateTime.UtcNow < deadline, "the broker never saw the agent go");

                await Task.Delay(20, Ct);
            }

            await RetireAsync(options.Agent);
        }

        public string? OwnsOf(AgentName agent)
        {
            using var command = _connection.CreateCommand();

            command.CommandText = "SELECT owns FROM agents WHERE name = $name;";
            command.Parameters.AddWithValue("$name", agent.Value);

            return command.ExecuteScalar() as string;
        }

        public async ValueTask DisposeAsync()
        {
            await _server.DisposeAsync();
            _connection.Dispose();
        }

        private static Task<ParleyServer> ServeAsync(SqliteConnection connection, string address) =>
            ParleyServer.StartAsync(BrokerRuntime.Over(connection, BrokerOptions.Default, TimeProvider.System), address, Ct);
    }
}
