using System.Net;
using System.Net.Http.Headers;
using Google.Protobuf;
using Grpc.Net.Client;
using Parley.Client;
using Parley.Configuration;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>That <c>parley broker</c> stops and starts the entry it was told to, and that safe means nobody is cut off.</summary>
/// <remarks>
/// <b>Never against this machine's own entry.</b> The supervisor and the brokers are both scripted: a test that reached the real
/// one would stop the broker of whoever ran it.
/// </remarks>
[Unit]
public sealed class BrokerCommandTests : IDisposable
{
    private readonly ScriptedEntry _entry = new();
    private readonly Dictionary<string, ScriptedBroker> _brokers = new(StringComparer.Ordinal);
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();
    private readonly CancellationTokenSource _ctrlC = new();
    private readonly HashSet<string> _unread = new(StringComparer.Ordinal);
    private readonly List<ReachedProject> _reached = [];
    private readonly List<string> _unclear = [];
    private string? _registryProblem;
    private Action _onPause = () => { };
    private Action _onLook = () => { };

    private ScriptedBroker Serve(string project)
    {
        var broker = new ScriptedBroker { Entry = _entry };
        _brokers.Add(project, broker);

        return broker;
    }

    // A project another machine's broker serves, in which this machine's node runs billing.
    private ScriptedBroker Reach(string project, out Wire.RegistryRow billing)
    {
        var broker = Serve(project);
        broker.ByHand = true;
        var identity = AgentIdentity.Mint();
        billing = broker.Add($"billing@{NodeCatalogue.Machine}", running: true);
        billing.Identity = identity.ToString();
        billing.TurnsReported = true;
        _reached.Add(new ReachedProject(
            new ProjectSettings(ProjectName.Create(project), string.Empty, "http://" + project, null),
            new Dictionary<AgentIdentity, string> { [identity] = "billing" }));

        return broker;
    }

    private Task<int> RunAsync(params string[] arguments) => RunAsAsync(false, arguments);

    private Task<int> RunAsAsync(bool agent, params string[] arguments) =>
        new BrokerCommand(
            _entry,
            () => new BrokerDirectory(
                () =>
                {
                    _onLook();

                    return new ProjectsRead(
                        [.. _brokers.Keys.Where(name => !_unread.Contains(name) && !_reached.Any(r => r.Project.Name.Value == name))
                            .Select(name => new ProjectSettings(ProjectName.Create(name), name + ".db", "http://" + name, null))],
                        null);
                },
                address => GrpcChannel.ForAddress(address, new GrpcChannelOptions
                {
                    HttpHandler = _brokers[new Uri(address).Host],
                    DisposeHttpClient = false,
                })),
            "parley-broker.log",
            _output,
            _error,
            () => (_registryProblem is null ? _reached : [], _unclear, _registryProblem),
            (_, cancellation) =>
            {
                _onPause();

                return cancellation.IsCancellationRequested ? Task.FromCanceled(cancellation) : Task.CompletedTask;
            }).RunAsync(arguments, agent, _ctrlC.Token);

    [Fact]
    public async Task A_safe_restart_freezes_waits_for_the_turn_then_stops_and_starts()
    {
        _ = Serve("alpha").Add("orders@pc", running: true);
        _ = Serve("beta").Add("orders@pc", running: true);
        var looks = 0;

        _onPause = () =>
        {
            // The looks after the stop are for another broker, not for agents, so they are not counted.
            if (_entry.Acts.Count > 0)
            {
                return;
            }


            // The turn ends on the third look, and the one process leaves both projects.
            if (++looks == 3)
            {
                foreach (var broker in _brokers.Values)
                {
                    broker.Rows[0].Connected = false;
                }
            }
        };

        Assert.Equal(0, await RunAsync("restart", "--safe"));

        Assert.Equal(["stop", "start"], _entry.Acts);
        Assert.Equal(3 + BrokerCommand.Quiet - 1, looks);
        Assert.Equal(["orders@pc"], _brokers["alpha"].Frozen);
        Assert.Equal(["orders@pc"], _brokers["beta"].Frozen);
        Assert.False(_brokers["alpha"].KeptFrozen);
        Assert.Empty(_brokers["alpha"].Unfrozen);
        Assert.Contains("Waiting for orders@pc.", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("answers for alpha, beta", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Giving_up_the_wait_stops_nothing_and_unfreezes_only_what_this_froze()
    {
        var alpha = Serve("alpha");
        _ = alpha.Add("orders@pc", running: true);
        _ = alpha.Add("billing@pc", running: false, frozen: true);
        _onPause = _ctrlC.Cancel;

        Assert.Equal(130, await RunAsync("stop", "--safe"));

        Assert.Empty(_entry.Acts);
        Assert.Equal(["orders@pc"], alpha.Unfrozen);
        Assert.Contains("Nothing was stopped", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("Wait until it is done", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_safe_stop_is_refused_before_anything_is_frozen_when_a_project_does_not_answer()
    {
        var alpha = Serve("alpha");
        _ = alpha.Add("orders@pc", running: true);
        Serve("beta").Down = true;

        Assert.Equal(69, await RunAsync("stop", "--safe"));

        Assert.Empty(_entry.Acts);
        Assert.Empty(alpha.Frozen);
    }

    [Fact]
    public async Task A_project_missing_from_some_looks_still_has_its_agents_waited_for()
    {
        // A project.json that cannot be read leaves its project out of the look, and here for longer than nobody working takes.
        var alpha = Serve("alpha");
        _ = alpha.Add("orders@pc", running: true);
        var looks = 0;

        _onPause = () =>
        {
            // The looks after the stop are for another broker, not for agents, so they are not counted.
            if (_entry.Acts.Count > 0)
            {
                return;
            }

            looks++;
            _ = looks is >= 2 and < 2 + BrokerCommand.Quiet + 2 ? _unread.Add("alpha") : _unread.Remove("alpha");
            alpha.Rows[0].Connected = looks < 20;
        };

        Assert.Equal(0, await RunAsync("stop", "--safe"));
        Assert.Equal(20 + BrokerCommand.Quiet - 1, looks);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(BrokerCommand.Quiet - 2)]
    public async Task An_agent_that_was_just_being_started_is_waited_for(int before)
    {
        // Asked of its node before the freeze, so it reads as at rest until the node has it up.
        var alpha = Serve("alpha");
        _ = alpha.Add("orders@pc", running: false);
        var looks = 0;

        _onPause = () =>
        {
            // The looks after the stop are for another broker, not for agents, so they are not counted.
            if (_entry.Acts.Count > 0)
            {
                return;
            }

            alpha.Rows[0].Connected = ++looks > before && looks < before + 20;
        };

        Assert.Equal(0, await RunAsync("restart", "--safe"));
        Assert.Equal(["stop", "start"], _entry.Acts);
        Assert.Equal(before + 20 + BrokerCommand.Quiet - 1, looks);
    }

    [Fact]
    public async Task A_retired_agent_is_asked_to_stop_and_waited_for_until_it_has_gone()
    {
        // Retiring does not end a turn, and nothing freezes it. Its node then joins again and the broker forgets the turn.
        var alpha = Serve("alpha");
        var row = alpha.Add("orders@pc", running: true);
        row.Status = Wire.AgentStatus.Retired;
        row.TurnsReported = true;
        row.TurnRunningSinceUtc = "2026-12-13T09:00:00.0000000Z";
        var looks = 0;

        _onPause = () =>
        {
            // The looks after the stop are for another broker, not for agents, so they are not counted.
            if (_entry.Acts.Count > 0)
            {
                return;
            }

            row.TurnRunningSinceUtc = ++looks < 2 ? row.TurnRunningSinceUtc : string.Empty;
            row.Connected = looks < 4;
        };

        Assert.Equal(0, await RunAsync("stop", "--safe"));
        Assert.Equal(4 + BrokerCommand.Quiet - 1, looks);
        Assert.Equal(["orders@pc"], alpha.Stopped);
        Assert.Empty(alpha.Frozen);
        Assert.Contains("orders@pc (retired)", _output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("alpha", "beta")]
    [InlineData("beta", "alpha")]
    public async Task An_agent_is_unfrozen_where_a_broker_answers_whichever_of_its_projects_went_silent(string silent, string answering)
    {
        _ = Serve("alpha").Add("orders@pc", running: true);
        _ = Serve("beta").Add("orders@pc", running: true);
        _onPause = () => _brokers[silent].Down = true;

        Assert.Equal(69, await RunAsync("stop", "--safe"));

        Assert.Equal(["orders@pc"], _brokers[answering].Unfrozen);
        Assert.Contains($"Still frozen, or may be: orders@pc in {silent}.", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_freeze_the_person_had_made_in_one_project_stands_and_the_one_made_in_the_other_is_lifted()
    {
        _ = Serve("alpha").Add("orders@pc", running: true);
        _ = Serve("beta").Add("orders@pc", running: true, frozen: true);
        _onPause = _ctrlC.Cancel;

        Assert.Equal(130, await RunAsync("stop", "--safe"));

        Assert.Equal(["orders@pc"], _brokers["alpha"].Unfrozen);
        Assert.Empty(_brokers["beta"].Unfrozen);
        Assert.DoesNotContain("Still frozen", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agent_renamed_during_the_wait_is_named_as_still_frozen()
    {
        var row = Serve("alpha").Add("orders@pc", running: true);

        _onPause = () =>
        {
            row.Name = "sales@pc";
            _ctrlC.Cancel();
        };

        Assert.Equal(130, await RunAsync("stop", "--safe"));
        Assert.Contains("Still frozen, or may be: orders@pc in alpha.", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agent_no_node_reports_on_is_said_to_risk_its_turn()
    {
        // As a person's retirement leaves one that was working: the node rejoins without it and its turn is forgotten.
        var row = Serve("alpha").Add("orders@pc", running: true);
        row.Status = Wire.AgentStatus.Retired;
        row.OpenOutside = true;
        row.Unsupervised = true;

        Assert.Equal(0, await RunAsync("stop", "--safe"));
        Assert.Contains("may be cut off: orders@pc.", _output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("They attach again", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_safe_stop_that_finds_no_project_stops_nothing()
    {
        // A moved root reads as no project and no problem, and its agents may be in the middle of a turn.
        Assert.Equal(69, await RunAsync("stop", "--safe"));
        Assert.Empty(_entry.Acts);
        Assert.Contains("No project was found", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("Without --safe", _error.ToString(), StringComparison.Ordinal);

        Assert.Equal(0, await RunAsync("stop"));
        Assert.Equal(["stop"], _entry.Acts);
    }

    [Fact]
    public async Task A_project_that_does_not_answer_is_said_without_speaking_of_a_page()
    {
        Serve("alpha").Down = true;

        Assert.Equal(69, await RunAsync("stop", "--safe"));
        Assert.Contains("No answer from alpha, so nobody can say whether the agents there are working. Nothing was stopped.", _error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("page", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_start_of_one_that_runs_and_never_answers_is_not_called_done()
    {
        // As a broker that ends at once and is started again for ever reads to its supervisor.
        Serve("alpha").Down = true;

        Assert.Equal(69, await RunAsync("start"));
        Assert.Empty(_entry.Acts);
        Assert.Contains("alpha has not answered yet", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agent_working_here_for_a_project_on_another_broker_is_asked_to_stop_and_waited_for_and_never_frozen()
    {
        // The broker's process runs it too (SPEC.md 4.1.2), so it would end in the middle of its turn. No turn is reported, as after
        // its node joins that broker again: only its going says that it is over.
        _ = Serve("alpha").Add("orders@pc", running: false);
        var beta = Reach("beta", out var billing);

        // Another machine's agent in the same project is not this one's to wait for.
        var inventory = beta.Add("inventory@elsewhere", running: true);
        inventory.TurnsReported = true;
        inventory.TurnRunningSinceUtc = "2026-12-13T09:00:00.0000000Z";
        var looks = 0;

        _onPause = () =>
        {
            if (_entry.Acts.Count == 0)
            {
                billing.Connected = ++looks < 4;
            }
        };

        Assert.Equal(0, await RunAsync("restart", "--safe"));
        Assert.Equal(4 + BrokerCommand.Quiet - 1, looks);
        Assert.Equal(["stop", "start"], _entry.Acts);
        Assert.Empty(beta.Frozen);
        Assert.Equal([$"billing@{NodeCatalogue.Machine}"], beta.Stopped);
        Assert.Contains($"Waiting for billing@{NodeCatalogue.Machine} in beta at http://beta.", _output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("inventory", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_broker_that_does_not_answer_is_named_with_who_may_be_cut_off_and_does_not_hold_the_stop()
    {
        _ = Serve("alpha").Add("orders@pc", running: false);
        Reach("beta", out _).Down = true;

        Assert.Equal(0, await RunAsync("stop", "--safe"));
        Assert.Contains("beta at http://beta does not answer", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("a turn may be cut off: billing.", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agents_registry_nobody_can_read_stops_nothing()
    {
        var alpha = Serve("alpha");
        _ = alpha.Add("orders@pc", running: false);
        _registryProblem = "a comma is missing";

        Assert.Equal(69, await RunAsync("stop", "--safe"));
        Assert.Empty(_entry.Acts);
        Assert.Empty(alpha.Frozen);
        Assert.Contains("a comma is missing", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_machine_whose_agents_all_work_for_other_brokers_can_be_stopped_safely()
    {
        _ = Reach("beta", out var billing);
        billing.Connected = false;

        Assert.Equal(0, await RunAsync("stop", "--safe"));
        Assert.Equal(["stop"], _entry.Acts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_withdrawn_while_it_works_for_another_broker_is_still_waited_for_then_named(bool seenLeft)
    {
        _ = Serve("alpha").Add("orders@pc", running: false);
        _ = Reach("beta", out var billing);
        var looks = 0;

        _onPause = () =>
        {
            // Its project leaves the registry at once; its node then joins again without it, and reports on it no more.
            _reached.Clear();
            _unread.Add("beta");
            // Its adapter, which reads the registry too, leaves by itself, at times before a look has seen it without its node.
            looks++;
            billing.OpenOutside = billing.Unsupervised = seenLeft && looks > 3;
            billing.Connected = looks < (seenLeft ? 8 : 4);
        };

        Assert.Equal(0, await RunAsync("stop", "--safe"));
        Assert.Contains($"may be cut off: billing@{NodeCatalogue.Machine}.", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_that_cannot_be_asked_to_stop_is_named_and_does_not_hold_the_stop()
    {
        _ = Serve("alpha").Add("orders@pc", running: false);
        Reach("beta", out _).RefusesToStop = true;

        Assert.Equal(0, await RunAsync("stop", "--safe"));
        Assert.Contains($"may be cut off: billing@{NodeCatalogue.Machine}.", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_whose_node_is_joining_the_other_broker_again_is_waited_for_and_asked_when_it_is_back()
    {
        _ = Serve("alpha").Add("orders@pc", running: false);
        var beta = Reach("beta", out var billing);
        var looks = 0;

        _onPause = () =>
        {
            // A tunnel that dropped in its turn: no answer, then an agent attached with no node, then its node again.
            looks++;
            beta.Down = looks is > 2 and < 8;
            billing.OpenOutside = billing.Unsupervised = looks is >= 8 and < 35;
            billing.Connected = looks < 45;
        };

        Assert.Equal(0, await RunAsync("stop", "--safe"));
        Assert.True(looks >= 45, $"stopped after {looks} looks");
        Assert.Equal(2, beta.Stopped.Count);
        Assert.DoesNotContain("may be cut off", _output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Wire.AgentStatus.Active)]
    [InlineData(Wire.AgentStatus.Retired)]
    public async Task One_still_here_long_after_it_was_asked_is_asked_again(Wire.AgentStatus status)
    {
        // Retired in that project's own console it works on here, and its broker may have forgotten the turn.
        _ = Serve("alpha").Add("orders@pc", running: false);
        var beta = Reach("beta", out var billing);

        billing.Status = status;
        _onPause = () => billing.Connected = beta.Stopped.Count < 2;

        Assert.Equal(0, await RunAsync("stop", "--safe"));
        Assert.Equal(2, beta.Stopped.Count);
    }

    [Fact]
    public async Task Giving_up_says_who_was_asked_to_stop()
    {
        _ = Serve("alpha").Add("orders@pc", running: false);
        _ = Reach("beta", out _);
        _onPause = _ctrlC.Cancel;

        Assert.Equal(130, await RunAsync("stop", "--safe"));
        Assert.Contains(
            $"Asked to stop, and started again by their next work, or by a person in that project's console: billing@{NodeCatalogue.Machine} in beta at http://beta.",
            _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_recorded_at_two_addresses_is_said_to_risk_a_turn()
    {
        _ = Serve("alpha").Add("orders@pc", running: false);
        _unclear.Add("beta: agents here reach it at different addresses.");

        Assert.Equal(0, await RunAsync("stop", "--safe"));
        Assert.Contains("beta: agents here reach it at different addresses. So nobody can say", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agent_purged_while_it_worked_is_said_to_risk_its_turn()
    {
        var alpha = Serve("alpha");
        _ = alpha.Add("orders@pc", running: true);
        _onPause = alpha.Rows.Clear;

        Assert.Equal(0, await RunAsync("stop", "--safe"));
        Assert.Contains("may be cut off: orders@pc.", _output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(14)]
    [InlineData(15)]
    public async Task Each_project_another_broker_serves_is_unfrozen_though_one_look_misses_it(int missed)
    {
        _ = Serve("alpha").Add("orders@pc", running: false);
        var looks = 1;

        foreach (var name in new[] { "beta", "gamma" })
        {
            var broker = Serve(name);
            broker.ByHand = true;
            _ = broker.Add(name + "@pc", running: false);
        }

        _onPause = () =>
        {
            if (_entry.Acts.Count > 0)
            {
                looks++;
            }

            _brokers["gamma"].Down = _entry.Acts.Count > 0 && looks == missed;
        };

        Assert.Equal(0, await RunAsync("stop", "--safe"));
        Assert.Equal(["beta@pc"], _brokers["beta"].Unfrozen);
        Assert.True(_brokers["gamma"].Unfrozen.Count == 1 || _error.ToString().Contains("gamma@pc in gamma", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_freeze_whose_answer_was_lost_in_one_project_is_named_there_though_it_was_undone_in_the_other()
    {
        _ = Serve("alpha").Add("orders@pc", running: true);
        var beta = Serve("beta");
        _ = beta.Add("orders@pc", running: true);
        beta.LosesTheFreeze = true;

        Assert.Equal(69, await RunAsync("stop", "--safe"));

        Assert.Empty(_entry.Acts);
        Assert.Equal(["orders@pc"], _brokers["alpha"].Unfrozen);
        Assert.Contains("Still frozen, or may be: orders@pc in beta.", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_broker_starts_beside_another_that_serves_one_project()
    {
        _entry.Running = false;
        _ = Serve("alpha");
        Serve("beta").ByHand = true;

        Assert.Equal(0, await RunAsync("start"));
        Assert.Equal(["start"], _entry.Acts);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task A_project_missing_at_any_read_of_the_freeze_never_leaves_an_agent_frozen_for_nothing(int missing)
    {
        var alpha = Serve("alpha");
        _ = alpha.Add("orders@pc", running: true);
        var reads = 0;

        _onLook = () => _ = ++reads == missing ? _unread.Add("alpha") : _unread.Remove("alpha");
        _onPause = () => alpha.Rows[0].Connected = false;

        var exit = await RunAsync("stop", "--safe");

        Assert.Equal(exit == 0 ? ["stop"] : [], _entry.Acts);
        Assert.True(exit == 0 || alpha.Frozen.Count == alpha.Unfrozen.Count);
    }

    [Fact]
    public async Task A_project_that_goes_on_not_answering_ends_the_wait_with_nothing_stopped()
    {
        var alpha = Serve("alpha");
        var beta = Serve("beta");
        _ = alpha.Add("orders@pc", running: true);
        _ = beta.Add("billing@pc", running: true);
        _onPause = () => beta.Down = true;

        Assert.Equal(69, await RunAsync("stop", "--safe"));

        Assert.Empty(_entry.Acts);
        Assert.Equal(["orders@pc"], alpha.Unfrozen);
        Assert.Contains("beta has stopped answering", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("billing@pc", _error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("stop", "stop")]
    [InlineData("restart", "stop,start")]
    public async Task A_project_another_broker_serves_is_named_and_its_agents_unfrozen(string action, string acts)
    {
        _ = Serve("alpha").Add("orders@pc", running: false);
        var beta = Serve("beta");
        _ = beta.Add("billing@pc", running: false);
        beta.ByHand = true;

        Assert.Equal(0, await RunAsync(action, "--safe"));

        Assert.Equal(acts, string.Join(',', _entry.Acts));
        Assert.Equal(["billing@pc"], beta.Unfrozen);
        Assert.Empty(_brokers["alpha"].Unfrozen);
        Assert.Contains("left alone: beta", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agent_open_in_an_editor_is_named_and_not_waited_for()
    {
        var alpha = Serve("alpha");
        alpha.Add("orders@pc", running: true).OpenOutside = true;
        alpha.Process = "open_outside";

        Assert.Equal(0, await RunAsync("stop", "--safe"));

        Assert.Equal(["stop"], _entry.Acts);
        Assert.Contains("not waited for: orders@pc", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_broker_that_will_not_stop_is_reported_and_its_agents_unfrozen()
    {
        var alpha = Serve("alpha");
        _ = alpha.Add("orders@pc", running: false);
        _entry.Refuses = "Access is denied.";

        Assert.Equal(69, await RunAsync("restart", "--safe"));

        Assert.Equal(["stop"], _entry.Acts);
        Assert.Equal(["orders@pc"], alpha.Unfrozen);
        Assert.Contains("Access is denied.", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_safe_nothing_is_frozen()
    {
        var alpha = Serve("alpha");
        _ = alpha.Add("orders@pc", running: true);

        Assert.Equal(0, await RunAsync("restart"));

        Assert.Equal(["stop", "start"], _entry.Acts);
        Assert.Empty(alpha.Frozen);
    }

    [Theory]
    [InlineData("start", true, 0, "")]
    [InlineData("stop", false, 0, "")]
    [InlineData("start", false, 0, "start")]
    [InlineData("restart", false, 0, "start")]
    public async Task What_is_already_so_is_said_and_not_done(string action, bool running, int code, string acts)
    {
        _ = Serve("alpha");
        _entry.Running = running;

        Assert.Equal(code, await RunAsync(action));
        Assert.Equal(acts, string.Join(',', _entry.Acts));
    }

    [Theory]
    [InlineData("start")]
    [InlineData("stop")]
    [InlineData("restart")]
    public async Task A_broker_started_by_hand_is_left_alone(string action)
    {
        Serve("alpha").ByHand = true;
        _entry.Running = false;

        Assert.Equal(69, await RunAsync(action));
        Assert.Empty(_entry.Acts);
        Assert.Contains("Stop it where it was started", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_started_broker_that_does_not_answer_is_not_called_running()
    {
        Serve("alpha").Down = true;
        _entry.Running = false;

        Assert.Equal(69, await RunAsync("start"));
        Assert.Contains("parley-broker.log", _error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("is running", _output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("restart")]
    [InlineData("restart", "--safe")]
    public async Task An_agent_parley_started_may_not_stop_the_broker(params string[] arguments)
    {
        _ = Serve("alpha").Add("orders@pc", running: true);

        Assert.Equal(69, await RunAsAsync(true, arguments));
        Assert.Empty(_entry.Acts);
        Assert.Empty(_brokers["alpha"].Frozen);
    }

    [Fact]
    public async Task A_machine_with_no_entry_is_told_how_to_get_one()
    {
        _entry.Registered = false;

        Assert.Equal(69, await RunAsync("restart"));
        Assert.Contains("autostart install", _error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData]
    [InlineData("pause")]
    [InlineData("start", "--safe")]
    [InlineData("stop", "now")]
    public async Task Anything_else_is_a_usage_error_and_does_nothing(params string[] arguments)
    {
        Assert.Equal(64, await RunAsync(arguments));
        Assert.Empty(_entry.Acts);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        foreach (var broker in _brokers.Values)
        {
            broker.Dispose();
        }

        _output.Dispose();
        _error.Dispose();
        _ctrlC.Dispose();
    }

    private sealed class ScriptedEntry : IBrokerEntry
    {
        public List<string> Acts { get; } = [];

        public bool Registered { get; set; } = true;

        public bool Running { get; set; } = true;

        public string? Refuses { get; set; }

        public string Description => "a scripted entry";

        public bool Exists() => Registered;

        public Task<bool> RunningAsync(CancellationToken cancellationToken) => Task.FromResult(Running);

        public Task<string?> StartAsync(CancellationToken cancellationToken)
        {
            Acts.Add("start");
            Running = true;

            return Task.FromResult<string?>(null);
        }

        public Task<string?> StopAsync(CancellationToken cancellationToken)
        {
            Acts.Add("stop");
            Running = Refuses is not null;

            return Task.FromResult(Refuses);
        }
    }

    /// <summary>One project's broker, answering while its entry runs.</summary>
    private sealed class ScriptedBroker : HttpMessageHandler
    {
        public required ScriptedEntry Entry { get; init; }

        public List<Wire.RegistryRow> Rows { get; } = [];

        public List<string> Frozen { get; } = [];

        public List<string> Unfrozen { get; } = [];

        public List<string> Stopped { get; } = [];

        public bool RefusesToStop { get; set; }

        public bool KeptFrozen { get; private set; }

        public bool Down { get; set; }

        /// <summary>Whether it goes down on a freeze, having made it and said nothing.</summary>
        public bool LosesTheFreeze { get; set; }

        public bool ByHand { get; set; }

        public string Process { get; set; } = "stopping";

        public Wire.RegistryRow Add(string agent, bool running, bool frozen = false)
        {
            var row = new Wire.RegistryRow
            {
                Name = agent,
                Adapter = "claude-code",
                Tier = Wire.AgentTier.Full,
                Status = Wire.AgentStatus.Active,
                Connected = running,
                FrozenUtc = frozen ? "2026-12-13T09:00:00.0000000Z" : string.Empty,
            };

            Rows.Add(row);

            return row;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Down || !(Entry.Running || ByHand))
            {
                throw new HttpRequestException("Nothing is listening.", new System.Net.Sockets.SocketException(10061));
            }

            var body = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
            var payload = body[5..];

            IMessage reply = request.RequestUri!.AbsolutePath.Split('/')[^1] switch
            {
                "Implements" => new Wire.ImplementsReply { ProtocolVersion = "0.26", BrokerVersion = "0.0.0" },
                "DescribeRegistry" => new Wire.RegistryReply { Rows = { Rows } },
                "Freeze" => Freeze(Wire.FreezeRequest.Parser.ParseFrom(payload)),
                "Stop" => Stop(Wire.StopRequest.Parser.ParseFrom(payload)),
                "Unfreeze" => Unfreeze(Wire.AgentRequest.Parser.ParseFrom(payload)),
                var other => throw new InvalidOperationException($"{other} is not something this command asks."),
            };

            var message = reply.ToByteArray();
            var content = new ByteArrayContent(
                [0, .. BitConverter.GetBytes(IPAddress.HostToNetworkOrder(message.Length)), .. message]);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");

            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Version = HttpVersion.Version20,
                RequestMessage = request,
                Content = content,
            };
            response.TrailingHeaders.Add("grpc-status", "0");

            return response;
        }

        private Wire.DidItReply Stop(Wire.StopRequest asked)
        {
            if (!RefusesToStop)
            {
                Stopped.Add(asked.Agent);
            }

            return new Wire.DidItReply { Changed = !RefusesToStop };
        }

        private Wire.FreezeReply Freeze(Wire.FreezeRequest asked)
        {
            var row = Rows.Single(r => r.Name == asked.Agent);
            var changed = row.FrozenUtc.Length == 0;
            row.FrozenUtc = "2026-12-13T09:00:00.0000000Z";
            Frozen.Add(asked.Agent);
            KeptFrozen |= asked.KeepFrozen;

            if (LosesTheFreeze)
            {
                Down = true;

                throw new HttpRequestException("The answer was lost.");
            }

            return new Wire.FreezeReply { Changed = changed, Process = Process };
        }

        private Wire.DidItReply Unfreeze(Wire.AgentRequest asked)
        {
            var row = Rows.SingleOrDefault(r => r.Name == asked.Agent && r.FrozenUtc.Length > 0);

            if (row is not null)
            {
                row.FrozenUtc = string.Empty;
                Unfrozen.Add(asked.Agent);
            }

            return new Wire.DidItReply { Changed = row is not null };
        }
    }
}
