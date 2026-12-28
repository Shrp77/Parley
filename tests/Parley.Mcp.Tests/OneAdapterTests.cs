using System.Collections.Concurrent;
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
/// What the tools say per project (a <c>project</c> on every act, and on every result) is feature 034's T025 and T027;
/// that every tool chooses its link through the one function is <see cref="EveryToolChoosesItsProjectTests"/>.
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
            name => name == LaunchConfiguration.OldAgentVariable ? "orders" : variables(name), folder);

        Assert.Null(options.NotEnrolled);
        Assert.Equal(Infra, options.Agent);
        Assert.Equal(identity, options.Identity);
        Assert.True(WorkspacePath.SameRepository(folder, options.Workspace));
    }

    [Fact]
    public void On_windows_a_session_started_from_the_folder_spelled_in_another_case_is_named()
    {
        // Review, round 16: enrolled from c:\..., opened from C:\..., the adapter said the identity was enrolled from
        // another folder and took no name. They are one folder on this machine.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows' paths ignore case; elsewhere the case is the path's.");

        var (folder, identity) = _rig.Checkout("infra");
        var respelled = char.ToLowerInvariant(folder[0]) + folder[1..].ToUpperInvariant() + Path.DirectorySeparatorChar;

        _rig.Enrol(identity, "infra", respelled);

        var options = ServerOptions.Read(_rig.Variables, folder);

        Assert.Null(options.NotEnrolled);
        Assert.Equal(Infra, options.Agent);
    }

    [Fact]
    public async Task On_windows_sessions_opened_from_two_spellings_attach_under_the_registrys_one()
    {
        // Round 17: the session reported its own spelling, and the broker, comparing by spelling as it must, read the
        // second as another repository and refused it. Both now report the registry's.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows' paths ignore case; elsewhere the case is the path's.");

        await using var acme = await LoopbackBroker.StartAsync();
        var (folder, identity) = _rig.Checkout("infra");

        _rig.Enrol(identity, "infra", folder);
        _rig.Include(identity, "acme", acme.Address);

        var respelled = char.ToLowerInvariant(folder[0]) + folder[1..].ToLowerInvariant();
        var first = ServerOptions.Read(_rig.Variables, folder);
        var second = ServerOptions.Read(_rig.Variables, respelled);

        Assert.Equal(folder, second.Workspace);

        await using var one = await AdapterLinks.StartAsync(first, Look, Ct);
        await using var other = await AdapterLinks.StartAsync(second, Look, Ct);

        Assert.Equal(LinkState.Attached, one.Projects.Single().State);
        Assert.Equal(LinkState.Attached, other.Projects.Single().State);
        Assert.Equal(2, acme.Runtime.SessionsFor(Infra));
    }

    [Fact]
    public void A_session_started_in_a_subfolder_finds_its_checkout()
    {
        var (folder, identity) = _rig.Checkout("infra");
        var deeper = Directory.CreateDirectory(Path.Combine(folder, "src", "deeper")).FullName;

        _rig.Enrol(identity, "infra", folder);

        Assert.Equal(Infra, ServerOptions.Read(_rig.Variables, deeper).Agent);
    }

    // ---- a bad setup starts with no name, and every tool says what is wrong and what to run (the owner, 2026-12-01) ----

    [Fact]
    public async Task An_identity_enrolled_from_another_folder_takes_no_name_and_says_why()
    {
        // R6: a commit that copies another agent's identity into this checkout finds that agent's entry naming the other
        // folder, and this process does not become it. It starts, attaches nothing, and its tools say why.
        await using var orders = await LoopbackBroker.StartAsync();
        var (folder, _) = _rig.Checkout("infra");
        var (elsewhere, identity) = _rig.Checkout("orders");

        _rig.Enrol(identity, "orders", elsewhere);
        _rig.Include(identity, "acme", orders.Address);
        File.WriteAllText(
            Path.Combine(folder, LaunchConfiguration.FileName),
            $$"""{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "parleyAgentId": "{{identity}}" }""");

        var options = ServerOptions.Read(_rig.Variables, folder);

        Assert.Equal(default, options.Agent);
        Assert.Contains("another folder", options.NotEnrolled, StringComparison.Ordinal);
        Assert.Contains("parley enroll", options.NotEnrolled, StringComparison.Ordinal);

        await AssertEveryToolSaysAsync(options, "another folder");
        Assert.Equal(0, orders.Runtime.SessionsFor(AgentName.Create("orders@" + TestMachine.Name)));
    }

    [Theory]
    [InlineData("""{ "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "infra" } } }""")]
    [InlineData("""{ "parley": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "infra", "PARLEY_PROJECT": "acme" } } }""")]
    public async Task An_old_launch_configuration_starts_with_no_name_and_every_tool_names_the_repair(string entries)
    {
        await using var acme = await LoopbackBroker.StartAsync();
        var (folder, identity) = _rig.Checkout("infra", entries);

        _rig.Enrol(identity, "infra", folder);
        _rig.Include(identity, "acme", acme.Address);

        var options = ServerOptions.Read(_rig.Variables, folder);

        Assert.Equal(default, options.Agent);
        Assert.Contains("from before the Agents registry", options.NotEnrolled, StringComparison.Ordinal);

        // By the name this machine holds it under: the person is asked for no folder (feature 065).
        await AssertEveryToolSaysAsync(options, "a person runs 'parley repair infra'");
        Assert.Equal(0, acme.Runtime.SessionsFor(Infra));
    }

    [Theory]
    [InlineData("""{ "mcpServers": { "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "infra" } } } }""")]
    [InlineData("""{ "mcpServers": { "parley": { "command": "parley-mcp" } } }""")]
    [InlineData("""{ "mcpServers": { "parley": { "command": "parley-mcp", "env": { "PARLEY_BROKER": "http://127.0.0.1:1" } } } }""")]
    [InlineData(null)]
    public void A_file_that_lost_something_names_the_repair_where_this_machine_holds_the_folder(string? text)
    {
        var (folder, identity) = _rig.Checkout("infra");
        var file = Path.Combine(folder, LaunchConfiguration.FileName);

        _rig.Enrol(identity, "infra", folder);

        if (text is null)
        {
            File.Delete(file);
        }
        else
        {
            File.WriteAllText(file, text);
        }

        Assert.Contains("'parley repair infra'", ServerOptions.Read(_rig.Variables, folder).NotEnrolled, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_old_launch_configuration_this_machine_does_not_hold_there_names_the_move(bool heldElsewhere)
    {
        var (folder, identity) = _rig.Checkout(
            "infra", """{ "parley-acme": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "infra" } } }""");

        if (heldElsewhere)
        {
            _rig.Enrol(identity, "infra", _rig.Checkout("other").Folder);
        }

        var said = ServerOptions.Read(_rig.Variables, folder).NotEnrolled;

        Assert.Contains("Run 'parley enroll --move'", said, StringComparison.Ordinal);
        Assert.DoesNotContain("parley repair", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unreadable_launch_configuration_starts_with_no_name_and_says_so()
    {
        var (folder, identity) = _rig.Checkout("infra");

        _rig.Enrol(identity, "infra", folder);
        File.WriteAllText(Path.Combine(folder, LaunchConfiguration.FileName), "{ \"mcpServers\": ");

        var options = ServerOptions.Read(_rig.Variables, folder);

        Assert.Equal(default, options.Agent);
        await AssertEveryToolSaysAsync(options, "could not be read");
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("\"x\"")]
    [InlineData("""{ "agents": [] }""")]
    public async Task An_unreadable_registry_starts_with_no_name_and_every_tool_names_the_file(string text)
    {
        // Never a fallback to the repository's file: the agent is told which file, and nothing attaches. JSON that is no
        // registry made the adapter exit 78 instead (review, round 8).
        var (folder, _) = _rig.Checkout("infra");

        File.WriteAllText(_rig.Registry, text);

        var options = ServerOptions.Read(_rig.Variables, folder);

        Assert.Equal(default, options.Agent);
        await AssertEveryToolSaysAsync(options, _rig.Registry);
    }

    [Theory]
    [InlineData(NodeCatalogue.PathVariable)]
    [InlineData(ProjectManifest.PathVariable)]
    [InlineData(MachineName.Variable)]
    [InlineData("parley_node_config")]
    [InlineData("Parley_Machine")]
    public void An_entry_that_chooses_the_registry_or_the_machine_is_refused(string variable)
    {
        // FR-004, and kept as a refusal to start by the owner, 2026-12-01: no variable a server entry sets can decide which
        // registry names this agent, or the machine half of its name. The person's own environment may set them; a
        // checked-in entry may not, and the process that entry started is not given a name at all.
        var (folder, identity) = _rig.Checkout(
            "infra", $$"""{ "parley": { "command": "parley-mcp", "env": { "{{variable}}": "elsewhere" } } }""");

        _rig.Enrol(identity, "infra", folder);

        var refused = Assert.Throws<InvalidOperationException>(() => ServerOptions.Read(_rig.Variables, folder));

        Assert.Contains(variable, refused.Message, StringComparison.Ordinal);
        Assert.StartsWith("Parley cannot start", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(BrokerEndpoint.Variable)]
    [InlineData("PARLEY_OWNS")]
    [InlineData("PARLEY_WORKSPACE")]
    [InlineData(Parley.Core.LaunchToken.Variable)]
    [InlineData("parley_broker")]
    [InlineData("Parley_Owns")]
    public async Task An_entry_that_sets_any_other_parley_setting_starts_with_no_name_and_every_tool_says_which(
        string variable)
    {
        // The owner kept refusing an entry's PARLEY_ settings (034, Q2), and SPEC §4.1.2 gives the entry no settings: one
        // pointing at a broker was ignored and the agent attached where the registry said, so a person who wrote it was
        // never told it did nothing. It is a bad setup now, and starts as one: no name, nothing attached, and every tool
        // names the variable.
        await using var acme = await LoopbackBroker.StartAsync();
        var (folder, identity) = _rig.Checkout(
            "infra", $$"""{ "parley": { "command": "parley-mcp", "env": { "{{variable}}": "http://127.0.0.1:1" } } }""");

        _rig.Enrol(identity, "infra", folder);
        _rig.Include(identity, "acme", acme.Address);

        var options = ServerOptions.Read(_rig.Variables, folder);

        Assert.Equal(default, options.Agent);
        Assert.Equal(identity, options.Identity);

        await AssertEveryToolSaysAsync(options, $"sets {variable}");
        Assert.Equal(0, acme.Runtime.SessionsFor(Infra));
    }

    [Fact]
    public async Task An_entry_spelling_the_responder_twice_in_different_case_starts_with_no_name_and_says_so()
    {
        // Windows reads both as one variable and Linux as two (review, round 6, PR #122).
        var (folder, identity) = _rig.Checkout(
            "infra", """{ "parley": { "command": "parley-mcp", "env": { "PARLEY_RESPONDER": "a", "parley_responder": "b" } } }""");

        _rig.Enrol(identity, "infra", folder);

        var options = ServerOptions.Read(_rig.Variables, folder);

        Assert.Equal(default, options.Agent);
        await AssertEveryToolSaysAsync(options, "PARLEY_RESPONDER more than once, in different case");
    }

    [Fact]
    public void An_entry_that_says_which_model_answers_is_obeyed()
    {
        // The one setting an entry may make (docs/configuration.md): it decides nothing about who or where this agent is.
        var (folder, identity) = _rig.Checkout(
            "infra", """{ "parley": { "command": "parley-mcp", "env": { "PARLEY_RESPONDER": "a-model" } } }""");

        _rig.Enrol(identity, "infra", folder);

        var variables = _rig.Variables;
        var options = ServerOptions.Read(
            name => name == ServerOptions.ResponderVariable ? "a-model" : variables(name), folder);

        Assert.Null(options.NotEnrolled);
        Assert.Equal(Infra, options.Agent);
        Assert.Equal("a-model", options.ResponderModel);
    }

    // ---- a session started before its checkout was enrolled takes its name when the registry gives it one ----

    [Fact]
    public async Task A_session_started_before_enrolment_takes_its_name_and_connects_without_a_restart()
    {
        // Decision 3 of 2026-12-01: the first name the registry gives is the session's.
        await using var acme = await LoopbackBroker.StartAsync();
        var (folder, identity) = _rig.Checkout("infra");

        var options = ServerOptions.Read(_rig.Variables, folder);

        Assert.NotNull(options.NotEnrolled);

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);

        Assert.Equal("notenrolled", links.Choose(null).Refusal);

        _rig.Enrol(identity, "infra", folder);
        _rig.Include(identity, "acme", acme.Address);

        await Eventually(() => links.Projects.Any(project => project.State == LinkState.Attached));

        Assert.Equal(Infra, links.Agent);
        Assert.Null(links.Options.NotEnrolled);
        Assert.Equal(1, acme.Runtime.SessionsFor(Infra));

        // The tools act under the name it took, built after it as the server builds them for every call.
        var listed = await new ParleyTools(links).AgentsAsync(cancellationToken: Ct);

        Assert.Equal("acme", listed["project"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_setup_put_right_while_the_session_runs_names_it()
    {
        // The same rule for a bad setup: once the registry names this folder, the session takes the name.
        await using var acme = await LoopbackBroker.StartAsync();
        var (folder, identity) = _rig.Checkout("infra");

        _rig.Enrol(identity, "infra", Path.Combine(_rig.Root, "checkouts", "moved-away"));
        _rig.Include(identity, "acme", acme.Address);

        var options = ServerOptions.Read(_rig.Variables, folder);

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);

        Assert.Contains("another folder", links.Choose(null).Why, StringComparison.Ordinal);

        _rig.Enrol(identity, "infra", folder);
        _rig.Include(identity, "acme", acme.Address);

        await Eventually(() => acme.Runtime.SessionsFor(Infra) == 1);
        Assert.Equal(Infra, links.Agent);
    }

    [Fact]
    public async Task A_reason_for_having_no_name_is_said_afresh_at_each_look()
    {
        // A person who puts half of a setup right is told the half that is left, not what was wrong at the start.
        var (folder, _) = _rig.Checkout("infra");

        File.WriteAllText(_rig.Registry, "{ not json");

        await using var links = await AdapterLinks.StartAsync(ServerOptions.Read(_rig.Variables, folder), Look, Ct);

        Assert.Contains(_rig.Registry, links.Choose(null).Why, StringComparison.Ordinal);

        File.WriteAllText(_rig.Registry, """{ "agents": {} }""");

        await Eventually(() => links.Choose(null).Why?.Contains("not enrolled on this machine", StringComparison.Ordinal) == true);
        Assert.Equal(default, links.Agent);
    }

    [Fact]
    public async Task A_name_once_taken_is_kept_for_the_session()
    {
        // A rename after the first name takes effect at the next start (SPEC.md §4.1.2), as before.
        await using var acme = await LoopbackBroker.StartAsync();
        var options = Included(("acme", acme.Address, null));

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);

        _rig.Rename(options.Identity, "network");

        // A change to an inclusion is seen within a look, so several looks have passed once the line is.
        _rig.Include(options.Identity, "acme", acme.Address, "Answers questions about the network.");
        await Eventually(() => acme.OwnsOf(Infra) == "Answers questions about the network.");

        Assert.Equal(Infra, links.Agent);
        Assert.Equal(0, acme.Runtime.SessionsFor(AgentName.Create("network@" + TestMachine.Name)));
    }

    /// <summary>Starts the links for a session with no name and holds that every tool refuses in the same words.</summary>
    private async Task AssertEveryToolSaysAsync(ServerOptions options, string words)
    {
        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);
        var tools = new ParleyTools(links);

        Assert.Empty(links.Projects);

        foreach (var said in new[]
                 {
                     await tools.AgentsAsync(cancellationToken: Ct),
                     await tools.InboxAsync(cancellationToken: Ct),
                     await tools.RequestAsync("orders", "Anything?", cancellationToken: Ct),
                     await tools.FileListAsync(cancellationToken: Ct),
                 })
        {
            Assert.Equal("notenrolled", said["refused"]!.GetValue<string>());
            Assert.Contains(words, said["why"]!.GetValue<string>(), StringComparison.Ordinal);
        }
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
        // FR-009: no link is chosen, so nothing can be sent anywhere.
        await using var acme = await LoopbackBroker.StartAsync();
        await using var beta = await LoopbackBroker.StartAsync();

        await using var links = await AdapterLinks.StartAsync(
            Included(("acme", acme.Address, null), ("beta", beta.Address, null)), Look, Ct);

        var choice = links.Choose(null);

        Assert.Null(choice.Link);
        Assert.Equal("projectrequired", choice.Refusal);
        Assert.Equal("project is required: this agent is in acme and beta", choice.Why);
        Assert.Equal("beta", links.Choose("beta").Link!.Project);
    }

    [Fact]
    public async Task A_project_that_is_not_one_of_this_agents_is_refused_listing_its_projects()
    {
        await using var acme = await LoopbackBroker.StartAsync();
        await using var beta = await LoopbackBroker.StartAsync();
        var options = Included(("acme", acme.Address, null), ("beta", beta.Address, null));

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);

        var sent = await new ParleyTools(links).RequestAsync("orders", "Anything?", project: "gamma", cancellationToken: Ct);

        Assert.Equal("notyourproject", sent["refused"]!.GetValue<string>());
        Assert.Contains("acme and beta", sent["why"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(0, acme.MessageCount() + beta.MessageCount());
    }

    [Fact]
    public async Task In_one_project_an_act_goes_there()
    {
        await using var acme = await LoopbackBroker.StartAsync();

        await using var links = await AdapterLinks.StartAsync(Included(("acme", acme.Address, null)), Look, Ct);

        Assert.Equal("acme", links.Choose(null).Link!.Project);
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

        // Every tool answers in words and nothing throws (the contract's "In no project").
        var said = await new ParleyTools(links).InboxAsync(cancellationToken: Ct);

        Assert.Equal("noproject", said["refused"]!.GetValue<string>());
        Assert.Contains("in no project", said["why"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("parley enroll", said["why"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_checkout_nobody_enrolled_here_starts_and_its_tools_say_so()
    {
        var (folder, _) = _rig.Checkout("infra");

        var options = ServerOptions.Read(_rig.Variables, folder);

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);

        Assert.NotNull(options.NotEnrolled);
        Assert.Empty(links.Projects);

        var said = await new ParleyTools(links).AgentsAsync(cancellationToken: Ct);

        Assert.Equal("notenrolled", said["refused"]!.GetValue<string>());
        Assert.Contains("not enrolled", said["why"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_session_left_in_the_folder_its_agent_moved_from_lets_go_and_the_new_folders_session_is_let_in()
    {
        // A folder can be moved under a running session. Left attached, that session kept the new one out, and took the
        // agent back to the old folder whenever the new one closed (SPEC.md §4.1.1).
        await using var acme = await LoopbackBroker.StartAsync();
        var options = Included(("acme", acme.Address, null));
        var moved = _rig.Checkout("infra-moved").Folder;

        File.Copy(
            Path.Combine(options.Workspace!, LaunchConfiguration.FileName),
            Path.Combine(moved, LaunchConfiguration.FileName),
            overwrite: true);

        await using var old = await AdapterLinks.StartAsync(options, Look, Ct);

        Assert.Equal(1, acme.Runtime.SessionsFor(Infra));

        _rig.Move(options.Identity, moved);

        await Eventually(() => old.Projects.Count == 0 && acme.Runtime.SessionsFor(Infra) == 0);

        var said = await new ParleyTools(old).InboxAsync(cancellationToken: Ct);

        Assert.Equal("moved", said["refused"]!.GetValue<string>());
        Assert.Contains("open the agent in its new folder", said["why"]!.GetValue<string>(), StringComparison.Ordinal);

        await using (var now = await AdapterLinks.StartAsync(ServerOptions.Read(_rig.Variables, moved), Look, Ct))
        {
            Assert.Equal(LinkState.Attached, now.Projects.Single().State);
        }

        // Its looks go on, and none takes the agent back.
        await Eventually(() => acme.Runtime.SessionsFor(Infra) == 0);
        Assert.Empty(old.LookOnce());
        Assert.Equal(0, acme.Runtime.SessionsFor(Infra));

        // The folder moved back: the session goes on without a restart.
        _rig.Move(options.Identity, options.Workspace!);
        await Eventually(() => old.Projects.Any(project => project.State == LinkState.Attached));
    }

    [Fact]
    public async Task A_session_a_node_started_keeps_its_agent_after_a_move_until_the_node_ends_it()
    {
        // Letting go by itself, it did so in mid-turn: its Result was refused and nothing answered what it had collected.
        await using var acme = await LoopbackBroker.StartAsync();
        var options = Included(("acme", acme.Address, null)) with { LaunchToken = "started-by-a-node" };
        var moved = _rig.Checkout("infra-moved").Folder;

        File.Copy(
            Path.Combine(options.Workspace!, LaunchConfiguration.FileName),
            Path.Combine(moved, LaunchConfiguration.FileName),
            overwrite: true);

        await using (var old = await AdapterLinks.StartAsync(options, Look, Ct))
        {
            _rig.Move(options.Identity, moved);

            for (var looks = 0; looks < 5; looks++)
            {
                _ = old.LookOnce();
            }

            Assert.Equal(LinkState.Attached, old.Projects.Single().State);
            Assert.Null((await new ParleyTools(old).InboxAsync(cancellationToken: Ct))["refused"]);
            Assert.Equal(1, acme.Runtime.SessionsFor(Infra));
        }

        await Eventually(() => acme.Runtime.SessionsFor(Infra) == 0);

        await using var now = await AdapterLinks.StartAsync(ServerOptions.Read(_rig.Variables, moved), Look, Ct);
        Assert.Equal(LinkState.Attached, now.Projects.Single().State);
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
    public async Task A_changed_line_reattaches_that_one_project_carrying_the_new_line()
    {
        // SPEC.md §4.1.2: the attach reports this machine's inclusion's line, and a changed line reattaches that one
        // connection with no restart. The other project's connection is the same one it was.
        await using var acme = await LoopbackBroker.StartAsync();
        await using var beta = await LoopbackBroker.StartAsync();
        var options = Included(("acme", acme.Address, "Answers questions about the network."), ("beta", beta.Address, "Answers questions about DNS."));

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);
        var before = links.Projects.Single(project => project.Project == "acme").Link;
        var untouched = links.Projects.Single(project => project.Project == "beta").Link;
        Assert.NotNull(before);

        _rig.Include(options.Identity, "acme", acme.Address, "Answers questions about the network and the firewall.");

        await Eventually(() => acme.OwnsOf(Infra) == "Answers questions about the network and the firewall.");
        await Eventually(() => acme.Runtime.SessionsFor(Infra) == 1);

        var after = links.Projects.Single(project => project.Project == "acme");
        Assert.Equal(LinkState.Attached, after.State);
        Assert.NotSame(before, after.Link);
        Assert.Same(untouched, links.Projects.Single(project => project.Project == "beta").Link);
        Assert.Equal(1, beta.Runtime.SessionsFor(Infra));
        Assert.Equal("Answers questions about DNS.", beta.OwnsOf(Infra));
    }

    [Fact]
    public async Task A_line_taken_out_of_the_inclusion_is_cleared_at_the_reattach()
    {
        // The broker clears `owns` when the attach stops supplying one (§12.3), so a line a person removed here is not
        // left standing in that project's roster.
        await using var acme = await LoopbackBroker.StartAsync();
        var options = Included(("acme", acme.Address, "Answers questions about the network."));

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);
        Assert.Equal("Answers questions about the network.", acme.OwnsOf(Infra));

        _rig.Include(options.Identity, "acme", acme.Address);

        await Eventually(() => acme.OwnsOf(Infra) is null);
        await Eventually(() => acme.Runtime.SessionsFor(Infra) == 1);
        Assert.Equal(LinkState.Attached, links.Projects.Single().State);
    }

    [Fact]
    public async Task A_registry_saved_again_unchanged_reattaches_nothing()
    {
        // A save that changes nothing about this agent, as another agent's enrolment makes, must not drop and remake its
        // connections: a reattach is a session ended and begun at the broker.
        await using var acme = await LoopbackBroker.StartAsync();
        var options = Included(("acme", acme.Address, "Answers questions about the network."));

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);
        var before = links.Projects.Single().Link;

        _rig.Include(options.Identity, "acme", acme.Address, "Answers questions about the network.");

        await Task.Delay(Look * 5, Ct);

        Assert.Same(before, links.Projects.Single().Link);
        Assert.Equal(1, acme.Runtime.SessionsFor(Infra));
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

        var choice = links.Choose(null);

        Assert.Equal("projectstopped", choice.Refusal);
        Assert.Contains("removed", choice.Why, StringComparison.Ordinal);
    }

    // ---- what the tools say per project (T025) ----

    [Fact]
    public async Task The_same_exchange_number_in_two_projects_is_never_guessed_between()
    {
        // User Story 1, scenario 4: exchange 1 exists in both stores, and a reply naming no project goes to neither.
        await using var acme = await LoopbackBroker.StartAsync();
        await using var beta = await LoopbackBroker.StartAsync();
        var options = Included(("acme", acme.Address, null), ("beta", beta.Address, null));

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);
        await using var ordersInAcme = await OrdersAsync(acme, "acme");
        await using var ordersInBeta = await OrdersAsync(beta, "beta");

        var askedInAcme = await new ParleyTools(ordersInAcme, OrdersOptions).RequestAsync(Infra.Value, "Which subnet?", cancellationToken: Ct);
        var askedInBeta = await new ParleyTools(ordersInBeta, OrdersOptions).RequestAsync(Infra.Value, "Which zone?", cancellationToken: Ct);

        Assert.Equal(askedInAcme["exchange_id"]!.GetValue<long>(), askedInBeta["exchange_id"]!.GetValue<long>());

        var tools = new ParleyTools(links);
        var exchange = askedInAcme["exchange_id"]!.GetValue<long>();

        var refused = await tools.ResultAsync(exchange, "answered", "10.0.0.0/8", cancellationToken: Ct);

        Assert.Equal("projectrequired", refused["refused"]!.GetValue<string>());
        Assert.Equal("project is required: this agent is in acme and beta", refused["why"]!.GetValue<string>());
        Assert.Equal(1, acme.MessageCount());
        Assert.Equal(1, beta.MessageCount());

        var answered = await tools.ResultAsync(exchange, "answered", "example.org", project: "beta", cancellationToken: Ct);

        Assert.True(answered["ok"]!.GetValue<bool>(), answered.ToJsonString());
        Assert.Equal("beta", answered["project"]!.GetValue<string>());
        Assert.Equal(1, acme.MessageCount());
        Assert.Equal(2, beta.MessageCount());
    }

    [Fact]
    public async Task Everything_the_agent_receives_names_its_project()
    {
        // FR-008 and User Story 1, scenarios 2 and 3.
        await using var acme = await LoopbackBroker.StartAsync();
        await using var beta = await LoopbackBroker.StartAsync();
        var options = Included(("acme", acme.Address, null), ("beta", beta.Address, null));

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);
        await using var ordersInAcme = await OrdersAsync(acme, "acme");
        await using var ordersInBeta = await OrdersAsync(beta, "beta");

        await new ParleyTools(ordersInAcme, OrdersOptions).RequestAsync(Infra.Value, "Which subnet?", cancellationToken: Ct);
        await new ParleyTools(ordersInBeta, OrdersOptions).RequestAsync(Infra.Value, "Which zone?", cancellationToken: Ct);

        var tools = new ParleyTools(links);

        // The roster: each project's apart, each saying its project, and the same name in both is listed in both.
        var roster = await tools.AgentsAsync(cancellationToken: Ct);
        var projects = roster["projects"]!.AsArray();

        Assert.Equal(["acme", "beta"], projects.Select(each => each!["project"]!.GetValue<string>()));
        Assert.All(projects, each => Assert.Contains(
            each!["agents"]!.AsArray(), agent => agent!["name"]!.GetValue<string>() == OrdersOptions.Agent.Value));

        // The collection: one project's messages at a time, every item saying its project, and the rest counted where
        // they wait (T027).
        var first = await tools.InboxAsync(cancellationToken: Ct);
        var firstProject = Assert.Single(first["messages"]!.AsArray())!["project"]!.GetValue<string>();
        var otherProject = firstProject == "acme" ? "beta" : "acme";

        Assert.Equal(1, first["messages_waiting"]!.GetValue<int>());
        Assert.Equal(1, first["messages_waiting_in"]![otherProject]!.GetValue<int>());

        var second = await tools.InboxAsync(cancellationToken: Ct);

        Assert.Equal(otherProject, Assert.Single(second["messages"]!.AsArray())!["project"]!.GetValue<string>());
        Assert.Null(second["messages_waiting"]);

        // A tool's result names the project it acted in, whichever tool it is.
        var files = await tools.FileListAsync(project: "acme", cancellationToken: Ct);

        Assert.Equal("acme", files["project"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_collection_reads_the_projects_it_can_and_says_which_it_could_not()
    {
        // FR-010: one broker down leaves the other's mail collected, and the stopped project is named with its reason.
        await using var acme = await LoopbackBroker.StartAsync();
        var down = await LoopbackBroker.FreeAddressAsync();
        var options = Included(("acme", acme.Address, null), ("beta", down, null));

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);
        await using var ordersInAcme = await OrdersAsync(acme, "acme");

        await new ParleyTools(ordersInAcme, OrdersOptions).RequestAsync(Infra.Value, "Which subnet?", cancellationToken: Ct);

        var tools = new ParleyTools(links);
        var collected = await tools.InboxAsync(cancellationToken: Ct);

        Assert.Equal("acme", Assert.Single(collected["messages"]!.AsArray())!["project"]!.GetValue<string>());

        var stopped = Assert.Single(collected["projects_not_reached"]!.AsArray())!;

        Assert.Equal("beta", stopped["project"]!.GetValue<string>());
        Assert.Contains("cannot be reached", stopped["why"]!.GetValue<string>(), StringComparison.Ordinal);

        var refused = await tools.RequestAsync("orders", "Anything?", project: "beta", cancellationToken: Ct);

        Assert.Equal("projectstopped", refused["refused"]!.GetValue<string>());
        Assert.Equal("beta", refused["project"]!.GetValue<string>());
    }

    // ---- a link the registry moves on from (review, round 10, PR #122) ----

    [Fact]
    public async Task A_changed_line_hands_back_none_of_the_work_the_agent_already_collected()
    {
        // The old link was stopped before the new one attached, so the broker saw no session and handed back every exchange
        // collected and not answered: ten rounds out of ten. Now the new one attaches first.
        await using var acme = await LoopbackBroker.StartAsync();
        var options = Included(("acme", acme.Address, "Line 0."));

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);
        await using var ordersInAcme = await OrdersAsync(acme, "acme");

        await new ParleyTools(ordersInAcme, OrdersOptions).RequestAsync(Infra.Value, "Which subnet?", cancellationToken: Ct);

        Assert.Equal(1, MessagesIn(await new ParleyTools(links).InboxAsync(cancellationToken: Ct)));

        for (var round = 1; round <= 10; round++)
        {
            var line = $"Line {round}.";

            _rig.Include(options.Identity, "acme", acme.Address, line);

            await Eventually(() => acme.OwnsOf(Infra) == line && acme.Runtime.SessionsFor(Infra) == 1);

            Assert.Equal(0, links.Projects.Single().Link!.Attached.ExchangesRedelivered);
            Assert.Equal(0, MessagesIn(await new ParleyTools(links).InboxAsync(cancellationToken: Ct)));
        }
    }

    [Fact]
    public async Task Requests_under_way_while_a_line_changes_each_go_once_and_say_so()
    {
        // The old link was disposed under calls in flight: requests the broker recorded were reported as not sent, and some
        // met no link at all. Every act now finishes on the link it chose, and none meets a moment with none.
        await using var acme = await LoopbackBroker.StartAsync();
        var options = Included(("acme", acme.Address, "Line 0."));

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);
        await using var ordersInAcme = await OrdersAsync(acme, "acme");

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var replies = new ConcurrentBag<JsonNode>();
        var asked = 0;

        var workers = Enumerable.Range(0, 8).Select(_ => Task.Run(
            async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    replies.Add(await new ParleyTools(links).RequestAsync(
                        OrdersOptions.Agent.Value, $"Which subnet, {Interlocked.Increment(ref asked)}?", cancellationToken: Ct));
                }
            },
            Ct)).ToList();

        await ChangeTheLineFiveTimesAsync(links, options, acme);

        await stop.CancelAsync();
        await Task.WhenAll(workers);
        await QuietAsync(acme);

        Assert.Equal("Line 5.", acme.OwnsOf(Infra));
        Assert.NotEmpty(replies);
        Assert.All(replies, reply => Assert.True(reply["ok"]!.GetValue<bool>(), reply.ToJsonString()));
        Assert.Equal(replies.Count, acme.MessageCount());
    }

    [Fact]
    public async Task Collections_under_way_while_a_line_changes_lose_nothing()
    {
        // A collection whose drain had taken the messages threw when its link closed under the count that follows, and the
        // messages were lost. Every message sent reaches the agent.
        await using var acme = await LoopbackBroker.StartAsync();
        var options = Included(("acme", acme.Address, "Line 0."));

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);
        await using var ordersInAcme = await OrdersAsync(acme, "acme");

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var sent = new ConcurrentBag<long>();
        var asked = 0;
        var received = new ConcurrentDictionary<long, bool>();

        async Task CollectAsync()
        {
            var said = await new ParleyTools(links).InboxAsync(cancellationToken: Ct);

            Assert.True(said["refused"] is null, said.ToJsonString());

            foreach (var message in said["messages"]?.AsArray() ?? [])
            {
                received[message!["exchange_id"]!.GetValue<long>()] = true;
            }
        }

        var sending = Task.Run(
            async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    var request = await new ParleyTools(ordersInAcme, OrdersOptions).RequestAsync(
                        Infra.Value, $"Which subnet, {Interlocked.Increment(ref asked)}?", cancellationToken: Ct);

                    sent.Add(request["exchange_id"]!.GetValue<long>());
                }
            },
            Ct);

        var collecting = Enumerable.Range(0, 4).Select(_ => Task.Run(
            async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    await CollectAsync();
                }
            },
            Ct)).ToList();

        await ChangeTheLineFiveTimesAsync(links, options, acme);

        await stop.CancelAsync();
        await Task.WhenAll([sending, .. collecting]);

        await QuietAsync(acme);
        await CollectAsync();

        Assert.NotEmpty(sent);
        Assert.Equal(sent.Order(), received.Keys.Order());
    }

    [Fact]
    public async Task A_collection_whose_link_closed_after_its_drain_still_hands_over_what_it_took()
    {
        // The count after a drain caught only a transport failure, so a link closed under it threw and the drained messages
        // never reached the agent.
        await using var acme = await LoopbackBroker.StartAsync();
        var link = await BrokerLink.StartAsync(OrdersOptions, new LinkTarget("acme", acme.Address, null), Ct);
        var told = 0;

        link.Collected += (_, _) => told++;

        await link.DisposeAsync();
        await link.CollectedAsync(Ct);
        await link.CollectedAsync(new CancellationToken(canceled: true));

        Assert.Equal(2, told);
        Assert.Equal(0, link.Waiting.MessagesWaiting);
    }

    [Fact]
    public async Task A_send_cut_off_before_its_answer_is_not_said_to_have_sent_nothing()
    {
        // Whether a call that went and was cut off was recorded is not known, so the agent is told to look, never that
        // nothing was sent. Here it was recorded: the broker's answer is lost on the way back, as a dropped connection loses
        // it, and the call is given up.
        await using var acme = await LoopbackBroker.StartAsync();
        var options = Included(("acme", acme.Address, null));

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);

        using var proxy = new CuttingProxy(acme.Address);
        var orders = await BrokerLink.StartAsync(OrdersOptions, new LinkTarget("acme", proxy.Address, null), Ct);

        try
        {
            proxy.Swallow = true;

            using (var cut = CancellationTokenSource.CreateLinkedTokenSource(Ct))
            {
                cut.CancelAfter(TimeSpan.FromSeconds(2));

                var said = await new ParleyTools(orders, OrdersOptions).RequestAsync(
                    Infra.Value, "Which subnet?", cancellationToken: cut.Token);

                Assert.Equal("outcomeunknown", said["refused"]!.GetValue<string>());
                Assert.DoesNotContain("othing was sent", said["why"]!.GetValue<string>(), StringComparison.Ordinal);
                Assert.Contains("may send it twice", said["why"]!.GetValue<string>(), StringComparison.Ordinal);
            }

            // A read cut off the same way changes nothing, so it is never told it may have done something twice.
            using (var cut = CancellationTokenSource.CreateLinkedTokenSource(Ct))
            {
                cut.CancelAfter(TimeSpan.FromSeconds(2));

                var read = await new ParleyTools(orders, OrdersOptions).AgentsAsync(cancellationToken: cut.Token);

                Assert.Equal("outcomeunknown", read["refused"]!.GetValue<string>());
                Assert.DoesNotContain("twice", read["why"]!.GetValue<string>(), StringComparison.Ordinal);
            }
        }
        finally
        {
            proxy.Dispose();
            await orders.DisposeAsync();
        }

        await Eventually(() => acme.Runtime.SessionsFor(OrdersOptions.Agent) == 0);
        Assert.Equal(1, acme.MessageCount());
    }

    [Fact]
    public async Task A_send_given_up_before_it_was_made_says_nothing_was_sent()
    {
        // A call already cancelled never leaves this machine, so that much is known (review, round 11).
        await using var acme = await LoopbackBroker.StartAsync();
        var options = Included(("acme", acme.Address, null));

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);
        await using var ordersInAcme = await OrdersAsync(acme, "acme");

        var said = await new ParleyTools(links).RequestAsync(
            OrdersOptions.Agent.Value, "Which subnet?", cancellationToken: new CancellationToken(canceled: true));

        Assert.Equal("cancelled", said["refused"]!.GetValue<string>());
        Assert.StartsWith("Nothing was sent", said["why"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(0, acme.MessageCount());
    }

    [Fact]
    public async Task A_broker_that_takes_the_connection_and_never_answers_holds_up_only_its_own_project()
    {
        // Each attach ran together and only the connect was bounded, so a listener that accepts and never writes stalled the
        // start and every project's changes for about 105 seconds at a time (review, round 11).
        await using var acme = await LoopbackBroker.StartAsync();
        await using var beta = await LoopbackBroker.StartAsync();
        using var mute = new SilentListener();
        var options = Included(("acme", acme.Address, null), ("mute", mute.Address, null));

        var clock = System.Diagnostics.Stopwatch.StartNew();

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);

        Assert.True(clock.Elapsed < AdapterLinks.StartupGrace + TimeSpan.FromSeconds(2), $"the start took {clock.Elapsed}");

        // The real project works at once; the silent one says it is still connecting.
        Assert.Equal(LinkState.Attached, links.Projects.Single(project => project.Project == "acme").State);
        Assert.True((await new ParleyTools(links).AgentsAsync(project: "acme", cancellationToken: Ct))["refused"] is null);

        var waiting = await new ParleyTools(links).RequestAsync(Infra.Value, "Anything?", project: "mute", cancellationToken: Ct);

        Assert.Equal("projectstopped", waiting["refused"]!.GetValue<string>());
        Assert.Contains("still connecting", waiting["why"]!.GetValue<string>(), StringComparison.Ordinal);

        // The silent one is given up at its own deadline, saying what it met, and is then tried again at every look, each try
        // hanging for the deadline again.
        await Eventually(() => links.Projects.Single(project => project.Project == "mute").Reason?
            .Contains("did not answer as a broker", StringComparison.Ordinal) == true);

        // A new inclusion and then a withdrawal each apply within a look or two while it hangs: no look waits on it.
        clock.Restart();
        _rig.Include(options.Identity, "beta", beta.Address);
        await Eventually(() => beta.Runtime.SessionsFor(Infra) == 1);
        Assert.True(clock.Elapsed < BrokerLink.AttachWithin / 2, $"the inclusion took {clock.Elapsed}");

        clock.Restart();
        _rig.Withdraw(options.Identity, "acme");
        await Eventually(() => acme.Runtime.SessionsFor(Infra) == 0);
        Assert.True(clock.Elapsed < BrokerLink.AttachWithin / 2, $"the withdrawal took {clock.Elapsed}");
    }

    [Fact]
    public async Task An_agent_reinstated_after_its_retirement_rejoins_without_a_restart()
    {
        // A retired or refused project was never asked again, though its reason told the agent a person reinstates it.
        await using var acme = await LoopbackBroker.StartAsync();
        var options = Included(("acme", acme.Address, null));

        await acme.RegisterAndRetireAsync(options, "acme");

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);

        var retired = links.Projects.Single();

        Assert.Equal(LinkState.Retired, retired.State);
        Assert.Contains("asks again every", retired.Reason, StringComparison.Ordinal);

        await acme.ReinstateAsync(Infra);

        await Eventually(() => links.Projects.Single().State == LinkState.Attached);
        Assert.Equal(1, acme.Runtime.SessionsFor(Infra));
    }

    [Fact]
    public async Task A_broken_folder_elsewhere_under_the_projects_holds_back_no_change_to_this_agents_projects()
    {
        // Any folder left out of the projects directory made the whole read unclean, and the adapter stopped following the
        // registry for every project. Only a project whose own file does not read is held back.
        await using var acme = await LoopbackBroker.StartAsync();
        await using var beta = await LoopbackBroker.StartAsync();
        await using var gamma = await LoopbackBroker.StartAsync();

        _rig.Name("acme", acme.Address);
        _rig.Name("beta", beta.Address);
        _rig.Name("gamma", gamma.Address);

        var stray = Directory.CreateDirectory(Path.Combine(ProjectFolder.ProjectsIn(_rig.Root), "Not_A_Name")).FullName;

        File.WriteAllText(Path.Combine(stray, ProjectFolder.ConfigurationFileName), "{}");

        var options = Included(("acme", null, null), ("beta", null, null));

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);

        Assert.All(links.Projects, project => Assert.Equal(LinkState.Attached, project.State));

        _rig.Withdraw(options.Identity, "beta");

        await Eventually(() => links.Projects.All(project => project.Project != "beta") && beta.Runtime.SessionsFor(Infra) == 0);

        _rig.Include(options.Identity, "gamma", null);

        await Eventually(() => gamma.Runtime.SessionsFor(Infra) == 1);
        Assert.Equal(1, acme.Runtime.SessionsFor(Infra));
    }

    [Fact]
    public async Task A_project_whose_own_file_does_not_read_keeps_its_link_and_the_others_follow_the_registry()
    {
        await using var acme = await LoopbackBroker.StartAsync();
        await using var beta = await LoopbackBroker.StartAsync();

        _rig.Name("acme", acme.Address);
        _rig.Name("beta", beta.Address);

        var options = Included(("acme", null, null), ("beta", null, null));

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);
        var held = links.Projects.Single(project => project.Project == "acme").Link;

        // acme's own file, half-written; beta withdrawn meanwhile.
        File.WriteAllText(Path.Combine(ProjectFolder.ProjectsIn(_rig.Root), "acme", ProjectFolder.ConfigurationFileName), "{ half");
        _rig.Withdraw(options.Identity, "beta");

        await Eventually(() => beta.Runtime.SessionsFor(Infra) == 0);

        Assert.Same(held, links.Projects.Single(project => project.Project == "acme").Link);
        Assert.Equal(1, acme.Runtime.SessionsFor(Infra));
    }

    [Fact]
    public async Task A_look_while_a_changed_projects_attach_is_settling_leaves_no_link_without_an_owner()
    {
        // Between an attach recording its new link and letting go of the one it took over, a look handed over or closed a
        // stale pair: a withdrawal left the old link attached for the life of the process, and a change handed the stale one
        // on (review, round 12). The looks are made one at a time here, each attach held open at that point.
        await using var acme = await LoopbackBroker.StartAsync();
        var options = Included(("acme", acme.Address, "Line 0."));

        await using var links = await AdapterLinks.StartAsync(options, TimeSpan.FromHours(1), Ct);
        var hold = new Hold();

        links.AfterAttach = _ => hold.PassAsync();

        try
        {
            await ChangeAndWithdrawWhileSettlingAsync(links, options, acme, hold);
        }
        finally
        {
            // An attach still held, and a leaked link holding its attach open, each keep the run from ending: let go here so
            // a failure is reported rather than hanging.
            hold.Release();

            foreach (var leaked in links.Unowned())
            {
                await leaked.DisposeAsync();
            }
        }
    }

    private async Task ChangeAndWithdrawWhileSettlingAsync(AdapterLinks links, ServerOptions options, LoopbackBroker acme, Hold hold)
    {
        for (var round = 1; round <= 20; round++)
        {
            var withdraws = round % 2 == 0;

            hold.Arm();
            _rig.Include(options.Identity, "acme", acme.Address, $"Line {round}.");

            var first = links.LookOnce();

            await hold.Reached.WaitAsync(Patience, Ct);
            Assert.Empty(links.Unowned());

            if (withdraws)
            {
                _rig.Withdraw(options.Identity, "acme");
            }
            else
            {
                _rig.Include(options.Identity, "acme", acme.Address, $"Line {round}, again.");
            }

            var second = links.LookOnce();

            Assert.Empty(links.Unowned());

            hold.Release();
            await Task.WhenAll([.. first, .. second]);

            Assert.Empty(links.Unowned());
            await Eventually(() => acme.Runtime.SessionsFor(Infra) == (withdraws ? 0 : 1));

            if (withdraws)
            {
                _rig.Include(options.Identity, "acme", acme.Address, "Line back.");
                await Task.WhenAll(links.LookOnce());
                await Eventually(() => acme.Runtime.SessionsFor(Infra) == 1);
            }
        }

        Assert.Empty(links.Unowned());
    }

    [Fact]
    public async Task A_broker_that_falls_silent_after_attaching_holds_up_no_read_across_projects()
    {
        // The collection and the roster asked each project in turn with no deadline, and a broker that went silent after its
        // attach held both for as long as the connection took to die, about 100 seconds a call (review, round 12).
        await using var acme = await LoopbackBroker.StartAsync();
        await using var beta = await LoopbackBroker.StartAsync();
        using var proxy = new CuttingProxy(beta.Address);
        var options = Included(("acme", acme.Address, null), ("beta", proxy.Address, null));

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);
        await using var ordersInAcme = await OrdersAsync(acme, "acme");

        Assert.All(links.Projects, project => Assert.Equal(LinkState.Attached, project.State));

        await new ParleyTools(ordersInAcme, OrdersOptions).RequestAsync(Infra.Value, "Which subnet?", cancellationToken: Ct);

        proxy.Swallow = true;

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var collected = await new ParleyTools(links).InboxAsync(cancellationToken: Ct);

        Assert.True(clock.Elapsed < ParleyTools.EachProjectWithin + TimeSpan.FromSeconds(3), $"the collection took {clock.Elapsed}");
        Assert.Equal("acme", Assert.Single(collected["messages"]!.AsArray())!["project"]!.GetValue<string>());

        var missed = Assert.Single(collected["projects_not_reached"]!.AsArray())!;

        Assert.Equal("beta", missed["project"]!.GetValue<string>());
        Assert.Equal("notreached", missed["refused"]!.GetValue<string>());

        clock.Restart();
        var roster = (await new ParleyTools(links).AgentsAsync(cancellationToken: Ct))["projects"]!.AsArray();

        Assert.True(clock.Elapsed < ParleyTools.EachProjectWithin + TimeSpan.FromSeconds(3), $"the roster took {clock.Elapsed}");
        Assert.NotNull(roster.Single(each => each!["project"]!.GetValue<string>() == "acme")!["agents"]);
        Assert.Equal(
            "notreached",
            roster.Single(each => each!["project"]!.GetValue<string>() == "beta")!["refused"]!.GetValue<string>());

        proxy.Dispose();
    }

    [Fact]
    public async Task A_drain_past_its_deadline_loses_nothing_an_earlier_project_handed_over()
    {
        // A drain that missed its deadline threw out of the collection, and a move notice an earlier project had already
        // handed over and had acknowledged never reached the agent (review, round 13). beta counts, then goes silent before
        // its drain; acme, drained first, has a move notice and nothing else.
        await using var acme = await LoopbackBroker.StartAsync();
        await using var beta = await LoopbackBroker.StartAsync();
        using var proxy = new CuttingProxy(beta.Address);
        var options = Included(("acme", acme.Address, null), ("beta", proxy.Address, null));

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);
        await using var ordersInAcme = await OrdersAsync(acme, "acme");
        await using var ordersInBeta = await OrdersAsync(beta, "beta");

        // An exchange in acme the agent collects, then one in beta it collects, so the next collection starts with acme.
        var asked = await new ParleyTools(ordersInAcme, OrdersOptions).RequestAsync(Infra.Value, "Which subnet?", cancellationToken: Ct);

        Assert.Equal(1, MessagesIn(await new ParleyTools(links).InboxAsync(cancellationToken: Ct)));

        await new ParleyTools(ordersInBeta, OrdersOptions).RequestAsync(Infra.Value, "Which zone?", cancellationToken: Ct);

        Assert.Equal(1, MessagesIn(await new ParleyTools(links).InboxAsync(cancellationToken: Ct)));

        // The person moves acme's exchange, which leaves the agent a move notice there.
        var move = new Transport.MoveExchangesRequest
        {
            Source = asked["conversation_id"]!.GetValue<string>(), Destination = "subnets", NewConversation = true,
        };

        move.Exchanges.Add(asked["exchange_id"]!.GetValue<long>());

        using (var channel = Grpc.Net.Client.GrpcChannel.ForAddress(acme.Address))
        {
            Assert.Equal(string.Empty, (await new Transport.Operators.OperatorsClient(channel).MoveExchangesAsync(move, cancellationToken: Ct)).Refused);
        }

        var tools = new ParleyTools(links)
        {
            BeforeDrain = project =>
            {
                proxy.Swallow = project == "beta";

                return Task.CompletedTask;
            },
        };

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var collected = await tools.InboxAsync(cancellationToken: Ct);

        Assert.True(clock.Elapsed < ParleyTools.EachProjectWithin + TimeSpan.FromSeconds(3), $"the collection took {clock.Elapsed}");
        Assert.Equal("acme", Assert.Single(collected["move_notices"]!.AsArray())!["project"]!.GetValue<string>());

        var missed = Assert.Single(collected["projects_not_reached"]!.AsArray())!;

        Assert.Equal("beta", missed["project"]!.GetValue<string>());
        Assert.Equal("notreached", missed["refused"]!.GetValue<string>());

        // The notice was handed over once: the next collection does not bring it again.
        Assert.Null((await new ParleyTools(links).InboxAsync(cancellationToken: Ct))["move_notices"]);

        proxy.Dispose();
    }

    [Fact]
    public async Task A_change_whose_new_attach_cannot_reach_its_broker_keeps_the_old_link_until_it_can()
    {
        // The old link was closed when the new attach failed, leaving the agent with no session in the project (review,
        // round 13). It stays, and the change is tried again at every look.
        await using var acme = await LoopbackBroker.StartAsync();
        var down = await LoopbackBroker.FreeAddressAsync();
        var options = Included(("acme", acme.Address, "Line 0."));

        await using var links = await AdapterLinks.StartAsync(options, Look, Ct);
        var held = links.Projects.Single().Link;

        _rig.Include(options.Identity, "acme", down, "Line 1.");

        // Past the connect timeout (two seconds; a refused loopback connect can take that long on Windows), several times.
        await Task.Delay(TimeSpan.FromSeconds(5), Ct);

        Assert.Same(held, links.Projects.Single().Link);
        Assert.Equal(LinkState.Attached, links.Projects.Single().State);
        Assert.Equal(1, acme.Runtime.SessionsFor(Infra));
        Assert.Empty(links.Unowned());

        // Put right, the change attaches and the old link goes.
        _rig.Include(options.Identity, "acme", acme.Address, "Line 2.");

        await Eventually(() => links.Projects.Single().Link is { } now && !ReferenceEquals(now, held));
        await Eventually(() => acme.Runtime.SessionsFor(Infra) == 1);
        Assert.Empty(links.Unowned());
    }

    /// <summary>Holds one attach open after it has recorded what it came to, until released.</summary>
    private sealed class Hold
    {
        private TaskCompletionSource _reached = New();
        private TaskCompletionSource _released = New();
        private int _armed;

        public Task Reached => _reached.Task;

        public void Arm()
        {
            _reached = New();
            _released = New();
            Volatile.Write(ref _armed, 1);
        }

        public void Release() => _released.TrySetResult();

        public async Task PassAsync()
        {
            if (Interlocked.Exchange(ref _armed, 0) == 1)
            {
                _reached.TrySetResult();
                await _released.Task;
            }
        }

        private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static int MessagesIn(JsonNode said) => said["messages"]?.AsArray().Count ?? 0;

    /// <summary>Changes infra's line in acme five times, each time waiting until the adapter has attached a new link.</summary>
    /// <remarks>
    /// Watched through the adapter, never the store: the test's own read of the broker's in-memory connection, while the
    /// broker writes it from its threads, is not safe, and on Linux it broke the broker's connection under load.
    /// </remarks>
    private async Task ChangeTheLineFiveTimesAsync(AdapterLinks links, ServerOptions options, LoopbackBroker acme)
    {
        for (var round = 1; round <= 5; round++)
        {
            var before = links.Projects.Single().Link;

            _rig.Include(options.Identity, "acme", acme.Address, $"Line {round}.");

            await Eventually(() => links.Projects.Single() is { State: LinkState.Attached, Link: { } now }
                && !ReferenceEquals(now, before));
        }
    }

    /// <summary>Waits until the broker holds one session for infra and has had a moment to record the last one closing.</summary>
    /// <remarks>Only then does a test read the store, for the reason <see cref="ChangeTheLineFiveTimesAsync"/> gives.</remarks>
    private static async Task QuietAsync(LoopbackBroker acme)
    {
        await Eventually(() => acme.Runtime.SessionsFor(Infra) == 1);
        await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);
    }

    private static ServerOptions OrdersOptions => new(AgentName.Create("orders@" + TestMachine.Name), "test-model", null);

    /// <summary>Attaches another agent, orders, in one project, as its own adapter would.</summary>
    private static Task<BrokerLink> OrdersAsync(LoopbackBroker broker, string project) =>
        BrokerLink.StartAsync(OrdersOptions, new LinkTarget(project, broker.Address, null), Ct);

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

    /// <summary>A loopback listener that takes every connection and never writes a byte: a broker that is up and silent.</summary>
    private sealed class SilentListener : IDisposable
    {
        private readonly System.Net.Sockets.TcpListener _listener = new(System.Net.IPAddress.Loopback, 0);
        private readonly List<System.Net.Sockets.Socket> _held = [];
        private readonly CancellationTokenSource _stop = new();

        public SilentListener()
        {
            _listener.Start();
            _ = Task.Run(AcceptAsync);
        }

        public string Address => $"http://127.0.0.1:{((System.Net.IPEndPoint)_listener.LocalEndpoint).Port}";

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();

            lock (_held)
            {
                foreach (var socket in _held)
                {
                    socket.Dispose();
                }
            }

            _stop.Dispose();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var socket = await _listener.AcceptSocketAsync(_stop.Token);

                    lock (_held)
                    {
                        _held.Add(socket);
                    }
                }
            }
            catch (Exception stopped) when (stopped is OperationCanceledException or System.Net.Sockets.SocketException
                                                or ObjectDisposedException)
            {
            }
        }
    }

    /// <summary>
    /// A loopback proxy in front of a broker that can stop passing the broker's answers back, as a connection lost after a
    /// call went loses them: what the client sends still arrives.
    /// </summary>
    private sealed class CuttingProxy : IDisposable
    {
        private readonly System.Net.Sockets.TcpListener _listener = new(System.Net.IPAddress.Loopback, 0);
        private readonly Uri _target;
        private readonly List<System.Net.Sockets.TcpClient> _held = [];
        private readonly CancellationTokenSource _stop = new();
        private volatile bool _swallow;

        public CuttingProxy(string target)
        {
            _target = new Uri(target);
            _listener.Start();
            _ = Task.Run(AcceptAsync);
        }

        public string Address => $"http://127.0.0.1:{((System.Net.IPEndPoint)_listener.LocalEndpoint).Port}";

        /// <summary>Sets a value indicating whether the broker's answers are thrown away from now on.</summary>
        public bool Swallow
        {
            set => _swallow = value;
        }

        public void Dispose()
        {
            if (_stop.IsCancellationRequested)
            {
                return;
            }

            _stop.Cancel();
            _listener.Stop();

            lock (_held)
            {
                foreach (var client in _held)
                {
                    client.Dispose();
                }
            }
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var inbound = await _listener.AcceptTcpClientAsync(_stop.Token);
                    var outbound = new System.Net.Sockets.TcpClient();

                    await outbound.ConnectAsync(_target.Host, _target.Port, _stop.Token);

                    lock (_held)
                    {
                        _held.Add(inbound);
                        _held.Add(outbound);
                    }

                    _ = PumpAsync(inbound.GetStream(), outbound.GetStream(), swallows: false);
                    _ = PumpAsync(outbound.GetStream(), inbound.GetStream(), swallows: true);
                }
            }
            catch (Exception stopped) when (stopped is OperationCanceledException or System.Net.Sockets.SocketException
                                                or ObjectDisposedException or IOException)
            {
            }
        }

        private async Task PumpAsync(Stream from, Stream to, bool swallows)
        {
            var buffer = new byte[16384];

            try
            {
                int read;

                while ((read = await from.ReadAsync(buffer, _stop.Token)) > 0)
                {
                    if (swallows && _swallow)
                    {
                        continue;
                    }

                    await to.WriteAsync(buffer.AsMemory(0, read), _stop.Token);
                }
            }
            catch (Exception stopped) when (stopped is OperationCanceledException or IOException or ObjectDisposedException)
            {
            }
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
            Assert.Equal(1, await Runtime.UseConnectionAsync((connection, _, ct) => new AgentRepository(connection).RetireAsync(agent, ct), Ct));

        public async Task ReinstateAsync(AgentName agent) =>
            Assert.Equal(1, await Runtime.UseConnectionAsync((connection, _, ct) => new AgentRepository(connection).ReinstateAsync(agent, ct), Ct));

        /// <summary>Attaches the agent once, so it has a row here, then retires it, as a person would.</summary>
        public async Task RegisterAndRetireAsync(ServerOptions options, string project = "beta")
        {
            await using (await BrokerLink.StartAsync(options, new LinkTarget(project, Address, null), Ct))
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

        /// <summary>How many messages this project's store holds, so a test can see that nothing was sent.</summary>
        public long MessageCount() => (long)Read("SELECT COUNT(*) FROM messages;", null)!;

        public string? OwnsOf(AgentName agent) => Read("SELECT owns FROM agents WHERE name = $name;", agent.Value) as string;

        // In the broker's own turn: it uses this one connection too, and a read beside it broke the connection's list of commands, which
        // showed only when the connection was closed.
        private object? Read(string sql, string? name) => Runtime.UseConnectionAsync(
            async (connection, _, ct) =>
            {
                await using var command = connection.CreateCommand();

                command.CommandText = sql;

                if (name is not null)
                {
                    command.Parameters.AddWithValue("$name", name);
                }

                return await command.ExecuteScalarAsync(ct);
            },
            Ct).GetAwaiter().GetResult();

        public async ValueTask DisposeAsync()
        {
            await _server.DisposeAsync();
            _connection.Dispose();
        }

        private static Task<ParleyServer> ServeAsync(SqliteConnection connection, string address) =>
            ParleyServer.StartAsync(BrokerRuntime.Over(connection, BrokerOptions.Default, TimeProvider.System), address, Ct);
    }
}
