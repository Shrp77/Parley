using System.Reflection;
using System.Text.Json.Nodes;
using Grpc.Core;
using Microsoft.Data.Sqlite;
using Parley.Client;
using Parley.Configuration;
using Parley.Core;
using Parley.Mcp;
using Parley.Setup;
using Parley.Store;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// That a withdrawal holds, whatever else happens to the checkout (feature 034, User Story 3; SPEC.md §4.1.2; FR-017).
/// </summary>
/// <remarks>
/// <para>
/// One test per step of <c>quickstart.md</c> §4 and per finding of PR #103's review round 5, each of which was a way a
/// withdrawal came undone while membership lived in a repository's files. A withdrawal is now one inclusion taken out of
/// this machine's Agents registry, so each test asserts what was <i>left</i>: the other project, the entry, and every
/// file in the repository byte for byte.
/// </para>
/// <para>
/// Two real brokers on loopback sockets stand for <c>acme</c> and <c>beta</c>, with in-memory stores. The registry is in
/// a temporary root and is passed in; nothing here reads the machine running the suite.
/// </para>
/// </remarks>
[Integration]
public sealed class WithdrawalHoldsTests : IAsyncDisposable
{
    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(200);

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private static readonly AgentName Infra = AgentName.Create("infra@" + NodeCatalogue.Machine);

    private static readonly AgentName Billing = AgentName.Create("billing@" + NodeCatalogue.Machine);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-withdrawal-holds-" + Path.GetRandomFileName());

    private readonly SqliteConnection _acmeStore = ParleyDatabase.OpenInMemory();
    private readonly SqliteConnection _betaStore = ParleyDatabase.OpenInMemory();

    private LoopbackOperator? _acme;
    private LoopbackOperator? _beta;

    public WithdrawalHoldsTests() => Directory.CreateDirectory(Path.Combine(Workspace, ".git"));

    public async ValueTask DisposeAsync()
    {
        if (_acme is not null)
        {
            await _acme.DisposeAsync();
        }

        if (_beta is not null)
        {
            await _beta.DisposeAsync();
        }

        _acmeStore.Dispose();
        _betaStore.Dispose();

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

    private string Workspace => Path.Combine(_root, "infra");

    private string Registry => Path.Combine(_root, NodeCatalogue.DefaultFileName);

    private Func<string, string?> Variables => name => name switch
    {
        NodeCatalogue.PathVariable => Registry,
        ProjectManifest.PathVariable => _root,
        _ => null,
    };

    // ---- quickstart §4, and the base case: one inclusion, no repository file ----

    [Fact]
    public async Task Withdrawing_takes_out_one_inclusion_and_no_repository_file()
    {
        var identity = await EnrolAsync("acme", "beta");
        var files = await RepositoryFilesAsync(Workspace);

        var outcome = await Enrolment.WithdrawAsync(Registry, "acme", Infra, Ct);

        Assert.Equal([Registry], outcome.Written);
        Assert.Equal(["beta"], ProjectsOf(identity));
        Assert.Equal(files, await RepositoryFilesAsync(Workspace));

        // What a node offers in each project is the registry's inclusions and nothing else (FR-019).
        var registry = NodeCatalogue.ReadFrom(Registry);
        Assert.DoesNotContain("infra", registry.Announceable("acme").Names);
        Assert.Contains("infra", registry.Announceable("beta").Names);
    }

    [Fact]
    public async Task Enrolling_into_another_project_does_not_bring_a_withdrawal_back()
    {
        // Round 5, lens 1: "a recorded withdrawal is lost: Unlist drops the line and List replaces it". Quickstart §4
        // step 1: withdraw from beta too, then enrol into beta only.
        var identity = await EnrolAsync("acme", "beta");

        await Enrolment.WithdrawAsync(Registry, "acme", Infra, Ct);
        await Enrolment.WithdrawAsync(Registry, "beta", Infra, Ct);
        Assert.Empty(ProjectsOf(identity));

        await EnrolAsync("beta");

        Assert.Equal(["beta"], ProjectsOf(identity));
    }

    [Fact]
    public async Task Moving_the_checkout_and_enrolling_it_again_keeps_the_withdrawal()
    {
        // Round 5, lens 2: "moving a checkout and enrolling again loses the withdrawal". Quickstart §4 step 2.
        var identity = await EnrolAsync("acme", "beta");

        await Enrolment.WithdrawAsync(Registry, "acme", Infra, Ct);

        var moved = Path.Combine(_root, "moved-infra");
        Directory.Move(Workspace, moved);

        await EnrolFromAsync(moved, "beta");

        var registry = NodeCatalogue.ReadFrom(Registry);
        Assert.Equal(moved, registry.WorkspaceFor(identity));
        Assert.Equal(["beta"], registry.ProjectsOf(identity).Keys);
    }

    [Fact]
    public async Task A_line_accepted_after_the_withdrawal_is_not_applied_and_says_so()
    {
        // Round 5, lens 1: "a line accepted after retire and withdraw writes a block that undoes the withdrawal".
        // Quickstart §4 step 3, and FR-018: no inclusion, no line, and no inclusion made.
        var identity = await EnrolAsync("acme", "beta");

        await Enrolment.WithdrawAsync(Registry, "acme", Infra, Ct);

        var registry = await File.ReadAllBytesAsync(Registry, Ct);
        var files = await RepositoryFilesAsync(Workspace);

        var refused = await OwnershipLine.WriteAsync(Registry, "acme", Infra, default, null, "Answers questions about the network.", Ct);

        Assert.NotNull(refused);
        Assert.Contains("is not in project 'acme' on this machine, so the line was not applied here", refused, StringComparison.Ordinal);
        Assert.Equal(registry, await File.ReadAllBytesAsync(Registry, Ct));
        Assert.Equal(files, await RepositoryFilesAsync(Workspace));
        Assert.Equal(["beta"], ProjectsOf(identity));
    }

    [Fact]
    public async Task A_purged_agent_does_not_come_back_through_a_session_for_another_project()
    {
        // Round 5, lens 1: "a session started for one project can bring a purged agent back in another". Quickstart §4
        // step 4: purge in acme, then start a session for beta, and acme holds no row for it.
        StartBrokers();
        await RegisterAsync(_acmeStore, Infra);

        var identity = await EnrolAsync("acme", "beta");
        await AddressAsync(identity);

        var said = await AgentWithdrawal.PurgeAsync(new BrokerClient(_acme!.Operators), Infra, "acme", Registry, Ct);

        Assert.Contains($"Purged '{Infra.Value}'", said, StringComparison.Ordinal);
        Assert.Contains("Took 'infra@", said, StringComparison.Ordinal);
        Assert.Equal(["beta"], ProjectsOf(identity));

        await using var links = await AdapterLinks.StartAsync(ServerOptions.Read(Variables, Workspace), Look, Ct);

        await EventuallyAsync(() => links.Projects.Any(link => link.Project == "beta" && link.State == LinkState.Attached));

        Assert.DoesNotContain(links.Projects, link => link.Project == "acme");
        Assert.Equal(0, _acme.Runtime.SessionsFor(Infra));
        Assert.DoesNotContain(
            await new BrokerClient(_acme.Operators).RegistryAsync(Ct), row => row.Name == Infra);
    }

    [Fact]
    public async Task A_pulled_commit_naming_the_project_in_the_launch_configuration_is_not_obeyed()
    {
        // Quickstart §4 step 5: text added anywhere in .mcp.json, a `parley-acme` entry included, brings nothing back.
        var identity = await EnrolAsync("acme", "beta");

        await Enrolment.WithdrawAsync(Registry, "acme", Infra, Ct);

        var launch = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(Workspace, ".mcp.json"), Ct))!.AsObject();
        launch["anything"] = "a commit somebody else made";
        launch["mcpServers"]!["parley-acme"] = new JsonObject
        {
            ["command"] = "parley-mcp",
            ["env"] = new JsonObject { ["PARLEY_AGENT"] = "infra", ["PARLEY_PROJECT"] = "acme" },
        };
        await File.WriteAllTextAsync(Path.Combine(Workspace, ".mcp.json"), launch.ToJsonString(), Ct);

        // The adapter attaches nothing from such a file and says what to run; the registry is the only source.
        var options = ServerOptions.Read(Variables, Workspace);

        Assert.NotNull(options.NotEnrolled);
        Assert.Equal(["beta"], ProjectsOf(identity));
        Assert.DoesNotContain("infra", NodeCatalogue.ReadFrom(Registry).Announceable("acme").Names);
    }

    [Fact]
    public async Task A_running_session_leaves_the_project_and_what_it_owes_there_stays_open_and_flagged()
    {
        // Quickstart §4 steps 6 and 7, User Story 3 scenarios 5 to 7, and T044: within a minute the session stops being
        // reachable in acme and its acts there are refused with the reason, beta carries on, the work it owes in acme stays
        // open and flagged as for any agent that has gone away, and enrolling it back is the same agent with that work.
        var owed = await OwedInAcmeAsync();

        StartBrokers();

        var identity = await EnrolAsync("acme", "beta");
        await AddressAsync(identity);

        await using var links = await AdapterLinks.StartAsync(ServerOptions.Read(Variables, Workspace), Look, Ct);

        await EventuallyAsync(() => links.Projects.Count(link => link.State == LinkState.Attached) == 2);

        var outcome = await Enrolment.WithdrawAsync(Registry, "acme", Infra, Ct);
        Assert.Equal([Registry], outcome.Written);

        await EventuallyAsync(() => links.Projects.All(link => link.Project != "acme") && _acme!.Runtime.SessionsFor(Infra) == 0);
        Assert.Equal(LinkState.Attached, Assert.Single(links.Projects).State);

        var refused = await new ParleyTools(links).RequestAsync("billing", "Anything?", project: "acme", cancellationToken: Ct);

        Assert.Equal("notyourproject", refused["refused"]!.GetValue<string>());
        Assert.Contains("not in a project called acme", refused["why"]!.GetValue<string>(), StringComparison.Ordinal);

        // Nothing times out: the exchange it owes is open and in front of the person.
        var acme = new BrokerClient(_acme!.Operators);

        Assert.Contains(await acme.WaitingAsync(Ct), edge => edge.ExchangeId == owed && edge.WaitedOn == Infra);
        Assert.Contains((await acme.FlagsAsync(Ct)).Exchanges, flag => flag.ExchangeId == owed && flag.WaitingOn == Infra);

        // Added again, it is the same agent and its work there is where it was.
        await EnrolAsync("acme");
        await AddressAsync(identity);

        Assert.Equal(identity, AssertDeclared(Workspace));
        await EventuallyAsync(() => links.Projects.Any(link => link.Project == "acme" && link.State == LinkState.Attached));
        Assert.Contains(await acme.WaitingAsync(Ct), edge => edge.ExchangeId == owed && edge.WaitedOn == Infra);
    }

    // ---- round 5, lens 3 ----

    [Fact]
    public void The_refusal_that_told_a_person_to_edit_the_launch_configuration_is_gone()
    {
        // Round 5, lens 3: "the refusal 'Take this machine's part out of .mcp.json first' does not work". Nothing a
        // person is told may send them to a repository file to change a membership (SPEC.md §4.1.2).
        var said = Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path => File.ReadAllText(path).Contains("out of .mcp.json first", StringComparison.Ordinal))
            .ToList();

        Assert.Empty(said);
    }

    [Fact]
    public void The_spec_keeps_memberships_in_the_registry_and_no_withdrawn_list()
    {
        // Round 5, lens 3: "SPEC says the catalogue holds no projects; `withdrawn` names launch keys". A withdrawal is
        // an inclusion taken out, so there is no list of withdrawals to keep or lose.
        var spec = File.ReadAllText(Path.Combine(RepositoryRoot(), "SPEC.md"));

        Assert.Contains("**The registry is the only source of inclusions.**", spec, StringComparison.Ordinal);
        Assert.Contains("Withdrawing removes only this\nmachine's inclusion in that project", spec.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.DoesNotContain("\"withdrawn\"", spec, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_machines_agent_leaves_this_machines_registry_alone()
    {
        // Round 5, lens 3: the machine guard's mutation survived. An agent of the same name on another machine is another
        // agent, and this machine's registry holds this machine's.
        await EnrolAsync("acme", "beta");
        var before = await File.ReadAllBytesAsync(Registry, Ct);

        var outcome = await Enrolment.WithdrawAsync(Registry, "acme", AgentName.Create("infra@elsewhere"), Ct);

        Assert.Empty(outcome.Written);
        Assert.Contains(outcome.Notes, note => note.Contains("runs on elsewhere", StringComparison.Ordinal));
        Assert.Equal(before, await File.ReadAllBytesAsync(Registry, Ct));
    }

    [Fact]
    public async Task A_withdrawal_through_a_window_takes_the_projects_own_inclusion()
    {
        // Round 5, lens 3: the window project's mutation survived. A surface shows a project reached by address as a
        // window, and the inclusion is under the project's real name, which that broker's seat says.
        StartBrokers();
        await RegisterAsync(_acmeStore, Infra);

        var acme = new BrokerClient(_acme!.Operators);

        // The project this broker's own seat names, which is what the window is.
        var real = BrokerProject.FromSeat((await acme.RegistryAsync(Ct)).Select(row => row.Name.Value));
        Assert.NotNull(real);
        Assert.NotEqual(ProjectManifest.WindowName, real);

        var identity = await EnrolAsync(real, "beta");

        var said = await AgentWithdrawal.RetireAsync(acme, Infra, ProjectManifest.WindowName, Registry, Ct);

        Assert.Contains($"Retired '{Infra.Value}'", said, StringComparison.Ordinal);
        Assert.Equal(["beta"], ProjectsOf(identity));
    }

    [Fact]
    public async Task A_retire_the_broker_refused_leaves_the_inclusion()
    {
        // The inclusion goes after the broker has acted, never before: nothing is registered here, so nothing is retired.
        StartBrokers();
        var identity = await EnrolAsync("acme", "beta");

        var said = await AgentWithdrawal.RetireAsync(new BrokerClient(_acme!.Operators), Infra, "acme", Registry, Ct);

        Assert.Contains($"'{Infra.Value}' was not registered", said, StringComparison.Ordinal);
        Assert.Equal(["acme", "beta"], ProjectsOf(identity));
    }

    // ---- what a withdrawal says and keeps ----

    [Fact]
    public async Task Withdrawing_twice_says_so_and_writes_nothing_the_second_time()
    {
        await EnrolAsync("acme");
        await Enrolment.WithdrawAsync(Registry, "acme", Infra, Ct);
        var before = await File.ReadAllBytesAsync(Registry, Ct);

        var again = await Enrolment.WithdrawAsync(Registry, "acme", Infra, Ct);

        Assert.Empty(again.Written);
        Assert.Contains(again.Notes, note => note.Contains("was not in 'acme' on this machine", StringComparison.Ordinal));
        Assert.Equal(before, await File.ReadAllBytesAsync(Registry, Ct));
    }

    [Fact]
    public async Task The_registrys_byte_order_mark_and_unknown_members_are_kept()
    {
        var identity = await EnrolAsync("acme", "beta");

        var node = JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!.AsObject();
        node["kept"] = "beside the agents";
        node["agents"]![identity.ToString()]!["note"] = "a person wrote this";
        node["agents"]![identity.ToString()]!["projects"]!["beta"]!["extra"] = 1;
        await File.WriteAllTextAsync(Registry, node.ToJsonString(), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true), Ct);

        await Enrolment.WithdrawAsync(Registry, "acme", Infra, Ct);

        var bytes = await File.ReadAllBytesAsync(Registry, Ct);
        Assert.True(bytes is [0xEF, 0xBB, 0xBF, ..], "the byte-order mark was dropped");

        var after = JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!;
        Assert.Equal("beside the agents", after["kept"]!.GetValue<string>());
        Assert.Equal("a person wrote this", after["agents"]![identity.ToString()]!["note"]!.GetValue<string>());
        Assert.Equal(1, after["agents"]![identity.ToString()]!["projects"]!["beta"]!["extra"]!.GetValue<int>());
        Assert.Null(after["agents"]![identity.ToString()]!["projects"]!["acme"]);
    }

    [Fact]
    public async Task A_name_two_entries_hold_is_not_guessed_between()
    {
        // A hand edit. Choosing either would be choosing which agent leaves the project.
        var identity = await EnrolAsync("acme");

        var node = JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!.AsObject();
        node["agents"]![AgentIdentity.Mint().ToString()] = JsonNode.Parse(node["agents"]![identity.ToString()]!.ToJsonString());
        await File.WriteAllTextAsync(Registry, node.ToJsonString(), Ct);
        var before = await File.ReadAllBytesAsync(Registry, Ct);

        var outcome = await Enrolment.WithdrawAsync(Registry, "acme", Infra, Ct);

        Assert.Empty(outcome.Written);
        Assert.Contains(outcome.Notes, note => note.Contains("is not enrolled on this machine under that name", StringComparison.Ordinal));
        Assert.Equal(before, await File.ReadAllBytesAsync(Registry, Ct));
    }

    [Fact]
    public async Task No_registry_is_said_and_nothing_is_made()
    {
        var outcome = await Enrolment.WithdrawAsync(Registry, "acme", Infra, Ct);

        Assert.Empty(outcome.Written);
        Assert.Contains(outcome.Notes, note => note.Contains("has no Agents registry", StringComparison.Ordinal));
        Assert.False(File.Exists(Registry));
    }

    // ---- a row's name another checkout holds since a rename (review, pass 2 of round 13, PR #122) ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Withdrawing_a_row_whose_name_another_checkout_now_holds_takes_out_the_rows_own_checkout(bool purges)
    {
        // A enrolled as orders and attached in acme; renamed here to orders-old; B then enrolled as orders. Retiring or
        // purging orders@machine, A's row, found B by its name and took it out, and A stayed in.
        StartBrokers();
        var a = await EnrolAsAsync("a", "orders", "acme");

        await RegisterAsync(_acmeStore, Orders, a, Path.Combine(_root, "a"));
        await RenameHereAsync(a, "orders-old");

        var b = await EnrolAsAsync("b", "orders", "acme");
        var acme = new BrokerClient(_acme!.Operators);

        var said = purges
            ? await AgentWithdrawal.PurgeAsync(acme, Orders, "acme", Registry, Ct)
            : await AgentWithdrawal.RetireAsync(acme, Orders, "acme", Registry, Ct);

        Assert.Contains($"Took '{Orders.Value}' out of", said, StringComparison.Ordinal);
        Assert.Empty(ProjectsOf(a));
        Assert.Equal(["acme"], ProjectsOf(b));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_withdrawal_that_cannot_read_whose_row_it_is_changes_nothing(bool purges)
    {
        // Review, round 10, exchange #57: a broker that has begun to stop refuses the registry and still takes a retire. Going on
        // by name took B, which has the name on this machine now, out of the project in A's place.
        StartBrokers();
        var a = await EnrolAsAsync("a", "orders", "acme");

        await RegisterAsync(_acmeStore, Orders, a, Path.Combine(_root, "a"));
        await RenameHereAsync(a, "orders-old");

        var b = await EnrolAsAsync("b", "orders", "acme");
        var acme = new BrokerClient(_acme!.Operators);
        var stopping = RefusesItsRegistry.Over(acme);

        await Assert.ThrowsAsync<RpcException>(() => purges
            ? AgentWithdrawal.PurgeAsync(stopping, Orders, "acme", Registry, Ct)
            : AgentWithdrawal.RetireAsync(stopping, Orders, "acme", Registry, Ct));

        Assert.Equal(["acme"], ProjectsOf(a));
        Assert.Equal(["acme"], ProjectsOf(b));
        Assert.Contains(await acme.RegistryAsync(Ct), row => row.Name == Orders && row.Status == AgentStatus.Active);
    }

    /// <summary>A broker's client whose registry read is refused as a stopping broker refuses it, and nothing else is.</summary>
    public class RefusesItsRegistry : DispatchProxy
    {
        private IParleyBrokerClient? _inner;

        /// <summary>Wraps a client.</summary>
        /// <param name="inner">The client that answers everything else.</param>
        /// <returns>The wrapped client.</returns>
        public static IParleyBrokerClient Over(IParleyBrokerClient inner)
        {
            var wrapped = Create<IParleyBrokerClient, RefusesItsRegistry>();
            ((RefusesItsRegistry)(object)wrapped)._inner = inner;

            return wrapped;
        }

        /// <inheritdoc/>
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.Name == nameof(IParleyBrokerClient.RegistryAsync)
                ? throw new RpcException(new Status(StatusCode.Unavailable, "This broker is stopping."))
                : targetMethod.Invoke(_inner, args);
    }

    [Fact]
    public async Task Retiring_a_row_under_the_name_it_had_before_a_rename_takes_that_checkout_out()
    {
        // The registry calls it orders-old now and the broker's row still orders@machine: found by name, it was not
        // enrolled, and it stayed in the project it was retired from.
        StartBrokers();
        var a = await EnrolAsAsync("a", "orders", "acme");

        await RegisterAsync(_acmeStore, Orders, a, Path.Combine(_root, "a"));
        await RenameHereAsync(a, "orders-old");

        var said = await AgentWithdrawal.RetireAsync(new BrokerClient(_acme!.Operators), Orders, "acme", Registry, Ct);

        Assert.Contains($"Took '{Orders.Value}' out of", said, StringComparison.Ordinal);
        Assert.Empty(ProjectsOf(a));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_row_for_an_agent_this_machine_no_longer_holds_under_that_name_takes_nobody_out(bool repointed, bool purges)
    {
        // Review, round 15: A is forgotten here (or repointed to another folder and renamed), B then takes the name orders,
        // and A's old row is retired or purged. Falling back to the name took B out, and the surface said A had gone.
        StartBrokers();
        var a = await EnrolAsAsync("a", "orders", "acme");

        await RegisterAsync(_acmeStore, Orders, a, Path.Combine(_root, "a"));

        if (repointed)
        {
            await EditEntryAsync(a, entry =>
            {
                entry["workspace"] = Path.Combine(_root, "a-moved");
                entry["name"] = "orders-old";
            });
        }
        else
        {
            await ForgetHereAsync(a);
        }

        var b = await EnrolAsAsync("b", "orders", "acme");
        var acme = new BrokerClient(_acme!.Operators);

        var said = purges
            ? await AgentWithdrawal.PurgeAsync(acme, Orders, "acme", Registry, Ct)
            : await AgentWithdrawal.RetireAsync(acme, Orders, "acme", Registry, Ct);

        Assert.Contains("is a different agent from the one this machine now calls 'orders'", said, StringComparison.Ordinal);
        Assert.Contains("'parley enroll <its folder> --leave acme'", said, StringComparison.Ordinal);
        Assert.DoesNotContain("Took ", said, StringComparison.Ordinal);
        Assert.Equal(["acme"], ProjectsOf(b));

        if (repointed)
        {
            Assert.Equal(["acme"], ProjectsOf(a));
        }
    }

    /// <summary>Takes an entry out of this machine's registry, as forgetting a checkout does.</summary>
    private async Task ForgetHereAsync(AgentIdentity identity)
    {
        var node = JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!.AsObject();

        node["agents"]!.AsObject().Remove(identity.ToString());

        await File.WriteAllTextAsync(Registry, node.ToJsonString(), Ct);
    }

    /// <summary>Edits an entry in this machine's registry by hand.</summary>
    private async Task EditEntryAsync(AgentIdentity identity, Action<JsonObject> edit)
    {
        var node = JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!.AsObject();

        edit(node["agents"]![identity.ToString()]!.AsObject());

        await File.WriteAllTextAsync(Registry, node.ToJsonString(), Ct);
    }

    private static readonly AgentName Orders = AgentName.Create("orders@" + NodeCatalogue.Machine);

    /// <summary>Enrols a checkout of its own under a name, into one project, and returns its identity.</summary>
    private async Task<AgentIdentity> EnrolAsAsync(string folder, string name, string project)
    {
        var workspace = Path.Combine(_root, folder);

        Directory.CreateDirectory(Path.Combine(workspace, ".git"));

        await Enrolment.AddAsync(
            new EnrollmentEntry(workspace, name, null, Unattended: true) { Enroll = true },
            project,
            Registry,
            Path.Combine(workspace, "CLAUDE.md"),
            Ct);

        return AssertDeclared(workspace);
    }

    /// <summary>Gives an enrolled checkout a new name in this machine's registry, as a rename does.</summary>
    private async Task RenameHereAsync(AgentIdentity identity, string name)
    {
        var node = JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!.AsObject();

        node["agents"]![identity.ToString()]!["name"] = name;

        await File.WriteAllTextAsync(Registry, node.ToJsonString(), Ct);
    }

    /// <summary>Registers an agent as its adapter's attach would, saying its repository's identifier and folder.</summary>
    private static Task RegisterAsync(SqliteConnection store, AgentName agent, AgentIdentity identity, string workspace) =>
        new AgentRepository(store).UpsertAsync(
            new AgentRecord(agent, "mcp", AgentTier.Full, workspace, null, null, false, AgentStatus.Active, Identity: identity), Ct);

    // ---- the rig ----

    private void StartBrokers()
    {
        _acme = LoopbackOperator.Start(_acmeStore);
        _beta = LoopbackOperator.Start(_betaStore);
    }

    private Task<AgentIdentity> EnrolAsync(params string[] projects) => EnrolFromAsync(Workspace, projects);

    private async Task<AgentIdentity> EnrolFromAsync(string workspace, params string[] projects)
    {
        foreach (var project in projects)
        {
            await Enrolment.AddAsync(
                new EnrollmentEntry(workspace, "infra", null, Unattended: true) { Enroll = true },
                project,
                Registry,
                Path.Combine(workspace, "CLAUDE.md"),
                Ct);
        }

        return AssertDeclared(workspace);
    }

    private static AgentIdentity AssertDeclared(string workspace)
    {
        Assert.True(LaunchConfiguration.TryRead(workspace, out var declared, out var problem), problem);

        return declared.Identity;
    }

    private IReadOnlyList<string> ProjectsOf(AgentIdentity identity) =>
        [.. NodeCatalogue.ReadFrom(Registry).ProjectsOf(identity).Keys.Order(StringComparer.Ordinal)];

    /// <summary>Points each inclusion at its loopback broker, as a machine reaching a project by address records it.</summary>
    private async Task AddressAsync(AgentIdentity identity)
    {
        var node = JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!.AsObject();
        var projects = node["agents"]![identity.ToString()]!["projects"]!.AsObject();

        foreach (var (project, inclusion) in projects)
        {
            inclusion!["broker"] = project == "acme" ? _acme!.Address : _beta!.Address;
        }

        await File.WriteAllTextAsync(Registry, node.ToJsonString(), Ct);
    }

    /// <summary>Every file in a repository and its bytes, so a test can say none of them changed.</summary>
    private static async Task<IReadOnlyDictionary<string, string>> RepositoryFilesAsync(string workspace)
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);

        foreach (var path in Directory.EnumerateFiles(workspace, "*", SearchOption.AllDirectories))
        {
            files[Path.GetRelativePath(workspace, path)] = Convert.ToBase64String(await File.ReadAllBytesAsync(path, Ct));
        }

        return files;
    }

    private static Task RegisterAsync(SqliteConnection store, AgentName agent) =>
        new AgentRepository(store).UpsertAsync(
            new AgentRecord(agent, "mcp", AgentTier.Full, null, null, null, false, AgentStatus.Active), Ct);

    /// <summary>Has billing ask infra something in acme a day ago, which nobody has collected.</summary>
    private async Task<long> OwedInAcmeAsync()
    {
        await RegisterAsync(_acmeStore, Infra);
        await RegisterAsync(_acmeStore, Billing);

        var then = DateTimeOffset.UtcNow.AddDays(-1);
        var broker = new Parley.Broker.Broker(_acmeStore);
        broker.ServeFrom(then);

        var sent = await broker.RequestAsync(
            Billing, Infra, "claude-opus-5", new JsonObject { ["ask"] = "which subnet is the printer on?" }.ToJsonString(),
            then, cancellationToken: Ct);

        Assert.True(sent.Succeeded, $"expected to send, got {sent.Rejection}");

        return sent.Exchange!.Id;
    }

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Patience;

        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "the condition did not hold within " + Patience);

            await Task.Delay(50, Ct);
        }
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SPEC.md")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("No repository root above the test binary.");
    }
}
