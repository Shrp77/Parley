using Microsoft.Data.Sqlite;
using Parley.Configuration;
using Parley.Core;
using Parley.Mcp;
using Parley.Store;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// A commit to a repository cannot make any machine join a project, leave one, or connect to a different broker
/// (feature 034, SC-006; SPEC.md §4.1.2; T039).
/// </summary>
/// <remarks>
/// <para>
/// <b>What a commit can reach is the checkout's <c>.mcp.json</c>, and the environment its entry hands the adapter.</b>
/// Each case here is a file somebody could push: an entry pointing at another broker, one naming a project, an entry per
/// project from before the registry, and another agent's identity. The machine's registry, which is the only source of
/// inclusions, is the same file before and after, and the only broker that hears from this checkout is the one the
/// registry names.
/// </para>
/// <para>
/// The variables an entry sets are handed to the adapter as the client would hand them: in its environment. So a case
/// that sets one reads it from the same source as the rig's own.
/// </para>
/// </remarks>
[Integration]
public sealed class ACommitChangesNothingTests : IAsyncLifetime
{
    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(200);

    private static readonly AgentName Infra = AgentName.Create("infra@" + TestMachine.Name);

    private static readonly AgentName Orders = AgentName.Create("orders@" + TestMachine.Name);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-commit-" + Path.GetRandomFileName());

    private readonly AgentIdentity _infra = AgentIdentity.Mint();

    private readonly AgentIdentity _orders = AgentIdentity.Mint();

    private SqliteConnection _acmeStore = null!;

    private SqliteConnection _elsewhereStore = null!;

    private LoopbackOperator _acme = null!;

    private LoopbackOperator _elsewhere = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Checkout => Path.Combine(_root, "src", "infra");

    private string OrdersCheckout => Path.Combine(_root, "src", "orders");

    private string Registry => Path.Combine(_root, NodeCatalogue.DefaultFileName);

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(Checkout, ".git"));
        Directory.CreateDirectory(Path.Combine(OrdersCheckout, ".git"));

        _acmeStore = ParleyDatabase.OpenInMemory();
        _elsewhereStore = ParleyDatabase.OpenInMemory();
        _acme = LoopbackOperator.Start(_acmeStore);
        _elsewhere = LoopbackOperator.Start(_elsewhereStore);

        // This machine's decision: infra is in acme, and orders, another checkout here, is in a project of its own.
        MachineRegistry.Enrol(Registry, _infra, "infra", Checkout);
        MachineRegistry.Include(Registry, _infra, "acme", _acme.Address);
        MachineRegistry.Enrol(Registry, _orders, "orders", OrdersCheckout);
        MachineRegistry.Include(Registry, _orders, "elsewhere", _elsewhere.Address);

        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _acme.DisposeAsync();
        await _elsewhere.DisposeAsync();
        _acmeStore.Dispose();
        _elsewhereStore.Dispose();

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Under the temporary path and named at random.
        }
    }

    [Fact]
    public async Task An_entry_naming_another_broker_gives_no_name_and_no_connection()
    {
        // Refused rather than ignored (034, Q2): an ignored setting told the person who wrote it nothing.
        Commit(_infra, $$"""{ "parley": { "command": "parley-mcp", "env": { "PARLEY_BROKER": "{{_elsewhere.Address}}" } } }""");

        await AssertNothingAsync((BrokerEndpoint.Variable, _elsewhere.Address));
    }

    [Fact]
    public async Task A_broker_a_person_set_on_the_machine_connects_only_where_the_registry_says()
    {
        // The tunnel path: PARLEY_BROKER in the person's own environment is the terminal's and the command line's, never
        // the entry's, and the adapter still takes its name and its brokers from the registry.
        Commit(_infra, """{ "parley": { "command": "parley-mcp" } }""");

        var before = await File.ReadAllBytesAsync(Registry, Ct);
        var options = ServerOptions.Read(Variables((BrokerEndpoint.Variable, _elsewhere.Address)), Checkout);

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);

        Assert.Equal(Infra, options.Agent);
        Assert.Equal(["acme"], links.Projects.Select(project => project.Project));
        Assert.Equal(1, _acme.Runtime.SessionsFor(Infra));
        Assert.Equal(0, _elsewhere.Runtime.SessionsFor(Infra));
        Assert.Equal(before, await File.ReadAllBytesAsync(Registry, Ct));
    }

    public static TheoryData<string, string> Pushed => new()
    {
        { "a project named in the entry", """{ "parley": { "command": "parley-mcp", "env": { "PARLEY_PROJECT": "elsewhere" } } }""" },
        { "an entry per project", """{ "parley-elsewhere": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "infra" } } }""" },
        {
            "all of them at once",
            """{ "parley": { "command": "parley-mcp", "env": { "PARLEY_BROKER": "http://127.0.0.1:1", "PARLEY_PROJECT": "elsewhere" } }, "parley-acme": { "command": "parley-mcp" } }"""
        },
    };

    [Theory]
    [MemberData(nameof(Pushed))]
    public async Task A_file_that_names_projects_gives_no_name_and_no_connection(string what, string entries)
    {
        Assert.NotEmpty(what);
        Commit(_infra, entries);

        await AssertNothingAsync();
    }

    [Fact]
    public async Task Another_agents_identity_takes_neither_its_name_nor_its_projects()
    {
        // R6: orders is enrolled from its own folder, so this checkout claiming its identity takes nothing of it.
        Commit(_orders, """{ "parley": { "command": "parley-mcp" } }""");

        await AssertNothingAsync();

        Assert.Equal(0, _elsewhere.Runtime.SessionsFor(Orders));
    }

    [Fact]
    public async Task An_identity_nobody_enrolled_here_joins_nothing()
    {
        Commit(AgentIdentity.Mint(), """{ "parley": { "command": "parley-mcp" } }""");

        await AssertNothingAsync();
    }

    /// <summary>Holds that the checkout's adapter took no name, attached nowhere and left the registry as it was.</summary>
    /// <param name="set">What the entry set, handed to the adapter in its environment as a client would hand it.</param>
    private async Task AssertNothingAsync(params (string Name, string Value)[] set)
    {
        var before = await File.ReadAllBytesAsync(Registry, Ct);
        var options = ServerOptions.Read(Variables(set), Checkout);

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);

        // Several looks, in case a later one would connect what the first did not.
        await Task.Delay(Look * 5, Ct);

        Assert.Equal(default, options.Agent);
        Assert.Equal(default, links.Agent);
        Assert.NotNull(options.NotEnrolled);
        Assert.Empty(links.Projects);
        Assert.Equal(0, _acme.Runtime.SessionsFor(Infra));
        Assert.Equal(0, _elsewhere.Runtime.SessionsFor(Infra));
        Assert.Equal(before, await File.ReadAllBytesAsync(Registry, Ct));
    }

    /// <summary>What a commit pushes: the checkout's whole <c>.mcp.json</c>.</summary>
    private void Commit(AgentIdentity identity, string entries) =>
        File.WriteAllText(
            Path.Combine(Checkout, LaunchConfiguration.FileName),
            $$"""{ "mcpServers": {{entries}}, "{{LaunchConfiguration.IdentityMember}}": "{{identity}}" }""");

    /// <summary>The adapter's environment: this machine's registry and root, and whatever the entry set.</summary>
    private Func<string, string?> Variables(params (string Name, string Value)[] set) =>
        name => name switch
        {
            NodeCatalogue.PathVariable => Registry,
            ProjectManifest.PathVariable => _root,
            _ => set.FirstOrDefault(each => each.Name == name).Value,
        };
}
