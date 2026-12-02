using Microsoft.Data.Sqlite;
using Parley.Configuration;
using Parley.Core;
using Parley.Mcp;
using Parley.Setup;
using Parley.Store;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// The same repository, a different job on each machine (feature 034, User Story 2; SPEC.md §4.1.2; T036).
/// </summary>
/// <remarks>
/// <para>
/// <b>Two machine names, two roots, one file.</b> A laptop and a server each hold their own Agents registry, both enrolling
/// one checkout under one identity, and both reach one project's broker. The checkout's <c>.mcp.json</c> is the one file
/// they share, and nothing either machine does may change a byte of it.
/// </para>
/// <para>
/// One process cannot be two machines, because <see cref="MachineName.Current"/> is fixed once per process. So each
/// machine's adapter is given its name directly, and the acceptance is made through
/// <see cref="OwnershipLine"/>'s seam for the machine it runs on. What is under test is the registry each writes and the
/// broker each reaches, not how a machine learns its own name.
/// </para>
/// </remarks>
[Integration]
public sealed class TwoMachinesOneFileTests : IAsyncLifetime
{
    private const string Project = "acme";

    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(200);

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private static readonly AgentName Laptop = AgentName.Create("infra@laptop");

    private static readonly AgentName Server = AgentName.Create("infra@server");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-two-machines-" + Path.GetRandomFileName());

    private readonly AgentIdentity _identity = AgentIdentity.Mint();

    private SqliteConnection _store = null!;

    private LoopbackOperator _broker = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Checkout => Path.Combine(_root, "src", "infra");

    private string LaunchFile => Path.Combine(Checkout, LaunchConfiguration.FileName);

    private string RegistryOf(string machine) => Path.Combine(_root, machine, NodeCatalogue.DefaultFileName);

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(Checkout, ".git"));
        File.WriteAllText(
            LaunchFile,
            $$"""{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "parleyAgentId": "{{_identity}}" }""");

        _store = ParleyDatabase.OpenInMemory();
        _broker = LoopbackOperator.Start(_store);

        // Each machine enrolled on its own, with its own line, as its person would.
        MachineRegistry.Enrol(RegistryOf("laptop"), _identity, "infra", Checkout);
        MachineRegistry.Include(RegistryOf("laptop"), _identity, Project, _broker.Address, "Answers questions about the network.");
        MachineRegistry.Enrol(RegistryOf("server"), _identity, "infra", Checkout);
        MachineRegistry.Include(RegistryOf("server"), _identity, Project, _broker.Address, "Executes changes to the network.");

        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _broker.DisposeAsync();
        _store.Dispose();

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
    public async Task Each_machine_carries_its_own_line_and_accepting_one_changes_no_byte_of_the_file()
    {
        var file = await File.ReadAllBytesAsync(LaunchFile, Ct);
        var checkout = Snapshot(Checkout);

        await using var laptop = await AdapterLinks.StartAsync(On(Laptop, "laptop"), Look, Ct);
        await using var server = await AdapterLinks.StartAsync(On(Server, "server"), Look, Ct);

        // Scenario 1: the roster's lines are all that describe the difference.
        await Eventually(async () => await OwnsOfAsync(Laptop) == "Answers questions about the network."
                                     && await OwnsOfAsync(Server) == "Executes changes to the network.");

        // Scenario 2: a person on the laptop accepts a new line for the laptop's agent.
        var serverRegistry = await File.ReadAllBytesAsync(RegistryOf("server"), Ct);

        Assert.Null(await OwnershipLine.WriteAsync(
            RegistryOf("laptop"), Project, Laptop, default, null, "Answers questions about the network and DNS.", "laptop", Ct));

        await Eventually(async () => await OwnsOfAsync(Laptop) == "Answers questions about the network and DNS.");

        Assert.Equal("Executes changes to the network.", await OwnsOfAsync(Server));
        Assert.Equal(serverRegistry, await File.ReadAllBytesAsync(RegistryOf("server"), Ct));
        Assert.Equal(file, await File.ReadAllBytesAsync(LaunchFile, Ct));
        Assert.Equal(checkout, Snapshot(Checkout));
    }

    [Fact]
    public async Task The_laptop_cannot_accept_the_servers_line_which_stays_pending()
    {
        // Plan decision 7: a line for an agent on another machine is that machine's to write.
        var laptopRegistry = await File.ReadAllBytesAsync(RegistryOf("laptop"), Ct);
        var serverRegistry = await File.ReadAllBytesAsync(RegistryOf("server"), Ct);

        var refused = await OwnershipLine.WriteAsync(
            RegistryOf("laptop"), Project, Server, default, null, "Executes anything.", "laptop", Ct);

        Assert.NotNull(refused);
        Assert.Contains("runs on server", refused, StringComparison.Ordinal);
        Assert.Contains("stays pending", refused, StringComparison.Ordinal);
        Assert.Equal(laptopRegistry, await File.ReadAllBytesAsync(RegistryOf("laptop"), Ct));
        Assert.Equal(serverRegistry, await File.ReadAllBytesAsync(RegistryOf("server"), Ct));

        // The server itself can, and only its own registry changes.
        Assert.Null(await OwnershipLine.WriteAsync(
            RegistryOf("server"), Project, Server, default, null, "Executes changes to the network and DNS.", "server", Ct));
        Assert.Equal("Executes changes to the network and DNS.", MachineRegistry.OwnsIn(RegistryOf("server"), _identity, Project));
        Assert.Equal(laptopRegistry, await File.ReadAllBytesAsync(RegistryOf("laptop"), Ct));
    }

    [Fact]
    public async Task A_fresh_clone_on_a_third_machine_is_in_no_project_and_says_so()
    {
        // Scenario 4: nothing in the repository enrols it.
        var third = Path.Combine(_root, "third");

        Directory.CreateDirectory(third);

        var options = ServerOptions.Read(
            name => name switch
            {
                NodeCatalogue.PathVariable => Path.Combine(third, NodeCatalogue.DefaultFileName),
                ProjectManifest.PathVariable => third,
                _ => null,
            },
            Checkout);

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);

        Assert.Empty(links.Projects);
        Assert.Contains("not enrolled on this machine", options.NotEnrolled, StringComparison.Ordinal);
        Assert.Equal(0, _broker.Runtime.SessionsFor(AgentName.Create("infra@" + TestMachine.Name)));
    }

    /// <summary>One machine's adapter for the shared checkout.</summary>
    private ServerOptions On(AgentName agent, string machine) =>
        new(agent, "test-model", Checkout, null, _identity)
        {
            Registry = RegistryOf(machine),
            Root = Path.GetDirectoryName(RegistryOf(machine)),
        };

    /// <summary>What the broker's registry says an agent owns, read through its gate as every caller does.</summary>
    private async Task<string?> OwnsOfAsync(AgentName agent) =>
        (await _broker.Runtime.UseConnectionAsync(
            (connection, _, ct) => new AgentRepository(connection).GetAllAsync(ct), Ct))
        .FirstOrDefault(row => row.Name == agent)?.Owns;

    /// <summary>Every file under a folder, with its bytes, so a test can say nothing in it changed.</summary>
    private static string Snapshot(string folder) =>
        string.Join(
            "\n",
            Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(path => Path.GetRelativePath(folder, path) + " " + Convert.ToHexString(File.ReadAllBytes(path))));

    private static async Task Eventually(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + Patience;

        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "the condition did not hold within " + Patience);

            await Task.Delay(50, Ct);
        }
    }
}
