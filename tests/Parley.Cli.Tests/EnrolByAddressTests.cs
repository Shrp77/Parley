using Microsoft.Data.Sqlite;
using Parley.Configuration;
using Parley.Core;
using Parley.Setup;
using Parley.Store;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// Including a checkout in a project this machine reaches only by address (feature 034, US4, T048; quickstart §5 step 1):
/// the broker at that address must say it is that project, by its person's seat, before anything is recorded (FR-016).
/// </summary>
/// <remarks>
/// Run through <c>parley enroll</c>'s own command, in process, against a loopback broker, which serves a project named
/// <c>test</c>. The machine describes no project at all, as a server that only runs agents does.
/// </remarks>
[Integration]
public sealed class EnrolByAddressTests : IAsyncDisposable
{
    private readonly SqliteConnection _store = ParleyDatabase.OpenInMemory();
    private readonly LoopbackOperator _broker;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-enrol-by-address-" + Path.GetRandomFileName());

    public EnrolByAddressTests()
    {
        _broker = LoopbackOperator.Start(_store);
        _ = Directory.CreateDirectory(_root);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Registry => Path.Combine(_root, NodeCatalogue.DefaultFileName);

    public async ValueTask DisposeAsync()
    {
        await _broker.DisposeAsync().ConfigureAwait(false);
        _store.Dispose();

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task A_broker_that_serves_another_project_is_refused_and_nothing_is_recorded()
    {
        var checkout = Checkout("orders");

        var (code, _, error) = await EnrollAsync(checkout, "--into", "acme", _broker.Address);

        Assert.NotEqual(0, code);
        Assert.Contains("serves 'test', not 'acme'", error, StringComparison.Ordinal);
        Assert.False(File.Exists(Registry), "the registry was written for a refused address");
        Assert.False(File.Exists(Path.Combine(checkout, ".mcp.json")), "the repository was written for a refused address");
    }

    [Fact]
    public async Task The_project_that_broker_serves_is_included_with_its_address()
    {
        var checkout = Checkout("orders");

        var (code, output, error) = await EnrollAsync(checkout, "--into", "test", _broker.Address);

        Assert.True(code == 0, output + error);

        Assert.True(NodeCatalogue.TryReadFrom(Registry, out var registry, out var problem), problem);
        var identity = Assert.Single(registry.Identities);
        var inclusion = Assert.Single(registry.ProjectsOf(identity));

        Assert.Equal("test", inclusion.Key);
        Assert.Equal(_broker.Address, inclusion.Value.Broker);
    }

    [Fact]
    public async Task One_that_leaves_agents_here_at_two_addresses_says_so_until_all_are_at_one()
    {
        Assert.Equal(0, (await EnrollAsync(Checkout("orders"), "--into", "test", _broker.Address)).Code);
        const string Elsewhere = "http://127.0.0.1:19999";
        await File.WriteAllTextAsync(Registry, (await File.ReadAllTextAsync(Registry, Ct)).Replace(_broker.Address, Elsewhere, StringComparison.Ordinal), Ct);

        var (code, output, error) = await EnrollAsync(Checkout("billing"), "--into", "test", _broker.Address);

        Assert.True(code == 0, output + error);
        Assert.Contains("Recorded, and not started: billing. This computer runs no agent in test until all of them are in it at one address. Still at another one: orders.", output, StringComparison.Ordinal);
        Assert.Contains($"Run this for each of those: parley enroll <folder> --into test --broker {_broker.Address}", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Starting each one", output, StringComparison.Ordinal);

        (code, output, error) = await EnrollAsync(Checkout("orders"), "--into", "test", _broker.Address);

        Assert.True(code == 0, output + error);
        Assert.DoesNotContain("not started", output, StringComparison.Ordinal);
        Assert.DoesNotContain("not started now", output, StringComparison.Ordinal);
        var starts = output[output.IndexOf("Starting each one", StringComparison.Ordinal)..];
        Assert.Contains("Also billing: in test on this computer already, and not registered there.", starts, StringComparison.Ordinal);
        Assert.Contains("\n  orders: ", starts, StringComparison.Ordinal);
        Assert.Contains("\n  billing: ", starts, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_into_this_machines_own_project_starts_and_says_who_is_left_at_another_address()
    {
        Assert.Equal(0, (await EnrollAsync(Checkout("orders"), "--into", "test", _broker.Address)).Code);
        ProjectSettings[] own = [new(ProjectName.Create("test"), Path.Combine(_root, "test.db"), _broker.Address, null)];
        var billing = Checkout("billing");

        var (code, output, error) = await EnrollAsync(billing, "--into", "test", null, own);

        Assert.True(code == 0, output + error);
        Assert.DoesNotContain("not started", output, StringComparison.Ordinal);
        Assert.Contains("\n  billing: ", output, StringComparison.Ordinal);
        Assert.Contains("no longer runs these in the test at another address: orders.", output, StringComparison.Ordinal);

        // As the terminal and the web console do it.
        var outcome = new EnrolmentOutcome();
        var complained = new StringWriter();
        var again = await EnrollCommand.EnrolAsync(
            [new EnrollmentEntry(billing, "billing", null, Unattended: false) { Enroll = true }], describe: false, new Resolved(Registry, ValueSource.Argument),
            TextWriter.Null, complained, own[0], cancellationToken: Ct, outcome: outcome);
        Assert.True(again == 0, complained.ToString());

        var notice = Assert.Single(outcome.Notices).Says;
        Assert.StartsWith("This computer has a project called test of its own", notice, StringComparison.Ordinal);
        Assert.Contains("`parley enroll <folder> --into test`", notice, StringComparison.Ordinal);
        Assert.DoesNotContain(notice, char.IsControl);
    }

    [Fact]
    public async Task One_at_an_address_moves_to_this_machines_own_project_when_it_is_enrolled_there()
    {
        var checkout = Checkout("orders");
        Assert.Equal(0, (await EnrollAsync(checkout, "--into", "test", _broker.Address)).Code);
        const string Elsewhere = "http://127.0.0.1:19999";
        await File.WriteAllTextAsync(Registry, (await File.ReadAllTextAsync(Registry, Ct)).Replace(_broker.Address, Elsewhere, StringComparison.Ordinal), Ct);
        ProjectSettings[] own = [new(ProjectName.Create("test"), Path.Combine(_root, "test.db"), _broker.Address, null)];

        // The terminal and the web console offer it, though it is in one of that name.
        Assert.Equal("orders", Assert.Single(EnrollCommand.Offered(EnrollCommand.Registered(Registry), "test")).Agent.Name);
        Assert.Null(IncludePick.Of($"orders@{MachineName.Current}", EnrollCommand.Registered(Registry), "test").Why);

        var (code, output, error) = await EnrollAsync(checkout, "--into", "test", null, own);

        Assert.True(code == 0, output + error);
        Assert.Empty(EnrollCommand.Offered(EnrollCommand.Registered(Registry), "test"));
        Assert.Contains($"It was in the test at {Elsewhere}. It moves to this computer's own project of that name.", output, StringComparison.Ordinal);
        Assert.Contains("What it owes there stays there. It cannot go back while", output, StringComparison.Ordinal);
        Assert.Contains("node.json: move to this computer's own", output, StringComparison.Ordinal);
        Assert.True(NodeCatalogue.TryReadFrom(Registry, out var registry, out var problem), problem);
        Assert.Null(registry.ProjectsOf(Assert.Single(registry.Identities))["test"].Broker);

        // As it was told: not back, while this machine has one of that name.
        Assert.NotEqual(0, (await EnrollAsync(checkout, "--into", "test", Elsewhere, own)).Code);
    }

    [Fact]
    public void Only_those_that_leave_another_computers_project_are_said_to()
    {
        static RegisteredAgent Agent(string name, params string[] elsewhere) =>
            new(null, AgentIdentity.Mint(), name, ["test"], null) { Elsewhere = elsewhere };

        Assert.Null(EnrollCommand.Leaving([Agent("orders"), Agent("billing", "other")], "test"));
        Assert.StartsWith("billing is in the test of", EnrollCommand.Leaving([Agent("orders"), Agent("billing", "test")], "test"), StringComparison.Ordinal);
        Assert.StartsWith(
            "orders, billing and inventory are in the test of another computer now, and leave that one.",
            EnrollCommand.Leaving([Agent("orders", "test"), Agent("billing", "test"), Agent("inventory", "test")], "test"),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_that_the_terminal_adds_by_its_folder_is_said_to_move_too()
    {
        var checkout = Checkout("orders");
        Assert.Equal(0, (await EnrollAsync(checkout, "--into", "test", _broker.Address)).Code);

        Task<Enrolment.Outcome> AddAsync() => Enrolment.AddAsync(
            new EnrollmentEntry(checkout, "orders", null, Unattended: true) { Enroll = true }, "test", Registry, Path.Combine(checkout, "CLAUDE.md"), Ct);

        Assert.Contains((await AddAsync()).Notes, note => note.StartsWith($"It was in the test at {_broker.Address}. It moves", StringComparison.Ordinal));
        Assert.DoesNotContain((await AddAsync()).Notes, note => note.Contains("It moves", StringComparison.Ordinal));
    }

    [Fact]
    public async Task One_more_at_an_address_names_another_that_the_broker_does_not_know_and_does_not_start_it()
    {
        Assert.Equal(0, (await EnrollAsync(Checkout("orders"), "--into", "test", _broker.Address)).Code);

        var (code, output, error) = await EnrollAsync(Checkout("billing"), "--into", "test", _broker.Address);

        Assert.True(code == 0, output + error);
        Assert.Contains("\n  billing: ", output, StringComparison.Ordinal);
        Assert.DoesNotContain("\n  orders: ", output, StringComparison.Ordinal);
        Assert.Contains("Not registered in test, and not started now: orders.", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_of_a_connection_needs_no_address_and_two_of_one_name_are_not_chosen_between()
    {
        var port = new Uri(_broker.Address).Port;
        await Connections.ChangeAsync(
            Connections.Beside(Registry), _ => [new("devbox", "devbox", "you", [new ConnectedProject("test", 19100, port)])], Ct);
        var checkout = Checkout("orders");

        var (code, output, error) = await EnrollAsync(checkout, "--into", "test", null);

        Assert.True(code == 0, output + error);
        Assert.True(NodeCatalogue.TryReadFrom(Registry, out var registry, out var problem), problem);
        Assert.Equal($"http://127.0.0.1:{port}", registry.ProjectsOf(Assert.Single(registry.Identities))["test"].Broker);

        await Connections.ChangeAsync(
            Connections.Beside(Registry), all => [.. all, new("buildbox", "buildbox", "you", [new ConnectedProject("test", 19100, port == 19200 ? 19201 : 19200)])], Ct);
        (code, _, error) = await EnrollAsync(Checkout("billing"), "--into", "test", null);

        Assert.NotEqual(0, code);
        Assert.Contains("devbox and buildbox each have a project called 'test'", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_of_this_machine_comes_before_one_of_that_name_on_another_computer()
    {
        await Connections.ChangeAsync(
            Connections.Beside(Registry), _ => [new("devbox", "devbox", "you", [new ConnectedProject("test", 19100, Loopback.FreePort())])], Ct);
        ProjectSettings[] own = [new(ProjectName.Create("test"), Path.Combine(_root, "test.db"), _broker.Address, null)];

        var (code, output, error) = await EnrollAsync(Checkout("orders"), "--into", "test", null, own);

        Assert.True(code == 0, output + error);
        Assert.True(NodeCatalogue.TryReadFrom(Registry, out var registry, out var problem), problem);
        Assert.Null(registry.ProjectsOf(Assert.Single(registry.Identities))["test"].Broker);
    }

    [Fact]
    public async Task A_connection_that_is_not_open_is_named_and_not_a_broker_to_start_here()
    {
        await Connections.ChangeAsync(
            Connections.Beside(Registry), _ => [new("devbox", "devbox", "you", [new ConnectedProject("acme", 19100, Loopback.FreePort())])], Ct);

        var (code, _, error) = await EnrollAsync(Checkout("orders"), "--into", "acme", null);

        Assert.NotEqual(0, code);
        Assert.Contains("It is on devbox: the connection to it is not open", error, StringComparison.Ordinal);
        Assert.DoesNotContain("Start it first", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_address_for_a_project_this_machine_describes_is_refused()
    {
        var checkout = Checkout("orders");
        IReadOnlyList<ProjectSettings> described =
            [new(ProjectName.Create("test"), Path.Combine(_root, "test.db"), _broker.Address, null)];

        var (code, _, error) = await EnrollAsync(checkout, "--into", "test", _broker.Address, described);

        Assert.NotEqual(0, code);
        Assert.Contains("Leave out --broker", error, StringComparison.Ordinal);
        Assert.False(File.Exists(Registry));
    }

    [Fact]
    public async Task An_address_with_no_project_named_is_refused()
    {
        var (code, _, error) = await EnrollAsync(Checkout("orders"), null, null, _broker.Address);

        Assert.Equal(64, code);
        Assert.Contains("goes with --into", error, StringComparison.Ordinal);
    }

    private string Checkout(string name)
    {
        var path = Path.Combine(_root, name);

        Directory.CreateDirectory(Path.Combine(path, ".git"));

        return path;
    }

    private async Task<(int Code, string Out, string Error)> EnrollAsync(
        string checkout, string? option, string? project, string? broker, IReadOnlyList<ProjectSettings>? described = null)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        string[] arguments = option is null ? [checkout] : [checkout, option, project!];

        var code = await EnrollCommand.RunAsync(
            arguments,
            selectAll: null,
            new Resolved(Registry, ValueSource.Argument),
            output,
            error,
            Ct,
            described ?? [],
            _root,
            broker: broker);

        return (code, output.ToString(), error.ToString());
    }
}
