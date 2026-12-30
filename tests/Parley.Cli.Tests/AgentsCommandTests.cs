using Grpc.Net.Client;
using Parley.Client;
using Parley.Configuration;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>That <c>parley agents</c> treats an agent as one thing across projects, and does nothing on a name it is unsure of.</summary>
[Integration]
public sealed class AgentsCommandTests : IDisposable
{
    private const string One = "11111111-1111-4111-8111-111111111111";
    private const string Two = "22222222-2222-4222-8222-222222222222";

    private readonly Dictionary<string, ScriptedBroker> _brokers = new(StringComparer.Ordinal)
    {
        ["alpha"] = new ScriptedBroker(),
        ["beta"] = new ScriptedBroker(),
    };

    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    private ScriptedBroker Alpha => _brokers["alpha"];

    private ScriptedBroker Beta => _brokers["beta"];

    private Task<int> RunAsync(params string[] arguments) => RunAsync(false, arguments);

    private NodeCatalogue _catalogue = NodeCatalogue.Empty;

    private AgentIdentity _checkout;

    private bool _keepsStops;

    private TimeSpan _settling = AgentsCommand.Settling;

    // A folder nobody makes, so no store has an owner file unless a test writes one. A bare name is read from the folder the tests
    // run in, where another class serves a real alpha.db, whose fresh owner file says its broker started a moment ago.
    private string _stores =
        Path.Combine(Path.GetTempPath(), "parley-agents-none-" + Guid.NewGuid().ToString("N")) + Path.DirectorySeparatorChar;

    private Task<int> RunAsync(bool agent, params string[] arguments) =>
        new AgentsCommand(
            () => new BrokerDirectory(
                [.. _brokers.Keys.Select(name => new ProjectSettings(ProjectName.Create(name), _stores + name + ".db", "http://" + name, null))],
                address => GrpcChannel.ForAddress(address, new GrpcChannelOptions
                {
                    HttpHandler = _brokers[new Uri(address).Host],
                    DisposeHttpClient = false,
                })),
            _catalogue,
            _output,
            _error,
            _settling) { Checkout = _checkout, KeepsStops = _keepsStops }.RunAsync(
                [.. arguments.Where(a => a != AgentsCommand.Everyone)],
                arguments.Contains(AgentsCommand.Everyone),
                agent,
                TestContext.Current.CancellationToken);

    [Fact]
    public async Task An_agent_in_two_projects_is_listed_once_with_what_it_owes_in_both()
    {
        var row = Alpha.Add("orders@pc", running: true, identity: One);
        row.TurnsReported = true;
        row.TurnRunningSinceUtc = "2026-12-13T09:00:00.0000000Z";
        _ = Beta.Add("shop@pc", running: true, identity: One);
        Alpha.Owed = 2;
        Beta.Owed = 1;

        Assert.Equal(0, await RunAsync());

        var line = Assert.Single(_output.ToString().Split(Environment.NewLine), l => l.StartsWith("orders@pc", StringComparison.Ordinal));

        Assert.Contains("working", line, StringComparison.Ordinal);
        Assert.Contains("  3  ", line, StringComparison.Ordinal);
        Assert.Contains("alpha, beta as shop@pc", line, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_start_that_follows_a_repair_leaves_an_agent_the_person_stopped_stopped(bool stopped)
    {
        // `parley repair` started it beside the person who had stopped it to work there, and said nothing (review, round 3 lens 3).
        _ = Alpha.Add("orders@pc", running: false, identity: One);
        var there = Beta.Add("shop@pc", running: false, stopped: stopped, identity: One);
        _keepsStops = true;

        Assert.Equal(0, await RunAsync("start", "orders@pc"));

        Assert.Equal(stopped, there.HeldFor is Wire.HoldReason.Person);
        Assert.Equal(stopped, _output.ToString().Contains(
            "orders@pc: You stopped it, so it was not started, and it stays stopped until you start it.", StringComparison.Ordinal));
        Assert.Equal(!stopped, _output.ToString().Contains("Started", StringComparison.Ordinal));
        Assert.Equal(string.Empty, _error.ToString());
    }

    [Fact]
    public async Task One_that_is_not_set_up_says_why_in_the_list_and_gives_the_command_on_its_own_line()
    {
        var row = Alpha.Add("billing@devbox", running: false, identity: One);
        row.TurnsReported = true;
        row.SetupProblem = new Wire.SetupProblem { Kind = Wire.SetupProblemKind.OldFormat, Path = "C:/src/billing/.mcp.json" };
        Alpha.Owed = 5;

        Assert.Equal(0, await RunAsync());

        var lines = _output.ToString().Split(Environment.NewLine);

        Assert.Contains(lines, l => l.StartsWith("billing@devbox  its setup is out of date  5 ", StringComparison.Ordinal));
        Assert.Contains("billing@devbox: its setup is out of date, so it can’t collect its messages. On devbox, run:", lines);
        Assert.Contains("    parley repair billing", lines);
    }

    [Fact]
    public async Task One_whose_runner_has_no_server_file_is_given_a_command_to_run_in_its_own_folder()
    {
        var row = Alpha.Add("billing@devbox", running: false, identity: One);
        row.TurnsReported = true;
        row.SetupProblem = new Wire.SetupProblem
        {
            Kind = Wire.SetupProblemKind.FileMissing, Path = "C:/src/billing/.agents/mcp_config.json",
        };

        Assert.Equal(0, await RunAsync());

        var lines = _output.ToString().Split(Environment.NewLine);

        Assert.Contains(lines, l => l.Contains("C:/src/billing/.agents/mcp_config.json", StringComparison.Ordinal)
            && l.Contains("open a terminal in billing’s folder and run this.", StringComparison.Ordinal));
        Assert.Contains("    parley enroll .", lines);
    }

    [Fact]
    public async Task The_command_for_one_retired_in_another_project_comes_from_the_row_that_is_not()
    {
        Alpha.Add("shop@devbox", running: false, stopped: true, identity: One).Status = Wire.AgentStatus.Retired;
        var row = Beta.Add("billing@devbox", running: false, identity: One);
        row.TurnsReported = true;
        row.SetupProblem = new Wire.SetupProblem { Kind = Wire.SetupProblemKind.OldFormat, Path = "C:/src/billing/.mcp.json" };

        Assert.Equal(0, await RunAsync());
        Assert.Contains("    parley repair billing", _output.ToString().Split(Environment.NewLine));

        // Its state is the one where it is active, so the project it is retired in says so itself.
        Assert.Contains("alpha as shop@devbox (retired), beta", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_renamed_on_this_machine_is_repaired_and_started_by_the_name_it_has_here()
    {
        var row = Alpha.Add($"billing@{NodeCatalogue.Machine}", running: false, identity: One);
        row.TurnsReported = true;
        row.SetupProblem = new Wire.SetupProblem { Kind = Wire.SetupProblemKind.OldFormat, Path = "C:/src/billing/.mcp.json", CalledThere = "invoicing" };

        Assert.Equal(0, await RunAsync());
        Assert.Contains("    parley repair invoicing", _output.ToString().Split(Environment.NewLine));
        Assert.Contains($"On {NodeCatalogue.Machine}, run this. billing is now called invoicing there.", _output.ToString(), StringComparison.Ordinal);

        await IncludeAsync("""{ "alpha": {} }""", "invoicing");
        row.SetupProblem = null;

        Assert.Equal(0, await RunAsync("start", $"invoicing@{NodeCatalogue.Machine}"));
        Assert.Single(Alpha.Asked);
    }

    [Fact]
    public async Task After_a_repair_the_checkout_repaired_is_started_and_not_another_of_its_name()
    {
        _ = Alpha.Add($"billing@{NodeCatalogue.Machine}", running: false, identity: Two);
        _ = Beta.Add($"orders@{NodeCatalogue.Machine}", running: false, identity: One);
        _checkout = AgentIdentity.Read(One);

        Assert.Equal(0, await RunAsync("start", $"billing@{NodeCatalogue.Machine}"));

        Assert.Empty(Alpha.Asked);
        Assert.Single(Beta.Asked);
    }

    [Fact]
    public async Task After_a_repair_another_checkout_of_its_name_is_not_started_when_its_own_row_was_not_read()
    {
        _ = Alpha.Add($"billing@{NodeCatalogue.Machine}", running: false, identity: Two);
        _checkout = AgentIdentity.Read(One);

        Assert.Equal(69, await RunAsync("start", $"billing@{NodeCatalogue.Machine}"));
        Assert.Empty(Alpha.Asked);
    }

    [Fact]
    public async Task Starting_one_that_is_not_set_up_fails_and_says_what_to_run()
    {
        _ = Alpha.Add("billing@devbox", running: false, identity: One);
        _ = Beta.Add("billing@devbox", running: false, identity: One);
        Alpha.NotSetUp = new Wire.SetupProblem { Kind = Wire.SetupProblemKind.OldFormat, Path = "C:/src/billing/.mcp.json" };
        Beta.NotSetUp = Alpha.NotSetUp;

        Assert.Equal(69, await RunAsync("start", "billing"));

        // One folder serves both projects, so the second broker is not asked to have the same file read again.
        Assert.Single(Alpha.Asked);
        Assert.Empty(Beta.Asked);
        Assert.Equal(
            string.Join(
                Environment.NewLine,
                "billing@devbox: it was not started: its setup is out of date. No turn was used. On devbox, run:",
                "    parley repair billing",
                "That puts it right and starts it. Nothing it owes is lost."),
            (_output.ToString() + _error).Trim());
    }

    [Fact]
    public async Task One_whose_folder_is_gone_is_told_where_to_run_the_command()
    {
        _ = Alpha.Add("billing@devbox", running: false, identity: One);
        Alpha.NotSetUp = new Wire.SetupProblem { Kind = Wire.SetupProblemKind.FolderMissing, Path = "C:/src/billing" };

        Assert.Equal(69, await RunAsync("start", "billing"));

        var said = _output.ToString() + _error;
        Assert.Contains("Parley looks for billing in C:/src/billing on devbox. That folder is not there", said, StringComparison.Ordinal);
        Assert.Contains("I moved it: On devbox, open a terminal in the folder where billing is now and run this.", said, StringComparison.Ordinal);
        Assert.Contains(Environment.NewLine + "I deleted it on purpose: Retire billing", said, StringComparison.Ordinal);
        Assert.Contains(Environment.NewLine + "    parley enroll ." + Environment.NewLine, said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_list_says_whether_a_folder_being_moved_may_be_moved_and_gives_the_command_only_then()
    {
        foreach (var broker in new[] { Alpha, Beta })
        {
            broker.Add("billing@devbox", running: false, stopped: true, identity: One).Move = Move(Wire.MoveStep.Safe);
        }

        Assert.Equal(0, await RunAsync("list"));
        Assert.Contains("moving", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("billing@devbox: safe to move its folder now.", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains(Environment.NewLine + "    parley enroll ." + Environment.NewLine, _output.ToString(), StringComparison.Ordinal);

        // One project whose broker has not heard it stop is enough to keep the folder where it is.
        Beta.Rows[0].Move = Move(Wire.MoveStep.Stopping);
        _output.GetStringBuilder().Clear();

        Assert.Equal(0, await RunAsync("list"));
        Assert.Contains("billing@devbox: don’t move its folder yet: waiting for it to stop.", _output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("parley enroll", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_folder_safe_to_move_names_a_project_on_another_broker_that_can_still_start_the_agent()
    {
        // Review, lens 3 run 2 on 5a24f95d.
        await IncludeAsync("""{ "alpha": {}, "gamma": { "broker": "http://127.0.0.1:1" } }""");
        Alpha.Add($"orders@{NodeCatalogue.Machine}", running: false, stopped: true, identity: One).Move = Move(Wire.MoveStep.Safe);

        Assert.Equal(0, await RunAsync("list"));
        Assert.Contains("orders is also in gamma, on another broker: work from there can still start it.", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_folder_is_not_called_safe_to_move_while_a_project_did_not_answer()
    {
        Alpha.Add("billing@devbox", running: false, stopped: true, identity: One).Move = Move(Wire.MoveStep.Safe);
        Beta.Down = true;

        Assert.Equal(69, await RunAsync("list"));
        Assert.Contains("billing@devbox: don’t move its folder yet: beta can’t be read just now.", _output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("start")]
    [InlineData("stop")]
    [InlineData("restart")]
    public async Task Nothing_starts_or_ends_the_move_of_one_whose_repository_is_being_moved(string action)
    {
        Alpha.Add("billing@devbox", running: false, stopped: true, identity: One).Move = Move(Wire.MoveStep.Safe);

        Assert.Equal(69, await RunAsync(action, AgentsCommand.Everyone));

        Assert.Empty(Alpha.Asked);
        Assert.Contains("billing: its repository is being moved.", _error.ToString(), StringComparison.Ordinal);
    }

    private static Wire.AgentMove Move(Wire.MoveStep step) =>
        new() { StartedUtc = "2026-12-20T09:14:00.0000000+00:00", From = "C:/src/billing", Step = step };

    [Theory]
    [InlineData("stop", true)]
    [InlineData("restart", false)]
    public async Task A_running_agent_is_asked_once_whichever_name_is_used_and_a_stop_is_recorded_in_every_project(string action, bool everywhere)
    {
        _ = Alpha.Add("orders@pc", running: true, identity: One);
        _ = Beta.Add("shop@pc", running: true, identity: One);

        Assert.Equal(0, await RunAsync(action, "shop,orders"));

        Assert.Equal([$"{action} orders@pc"], Alpha.Asked);
        Assert.Equal(everywhere ? [$"{action} shop@pc"] : Array.Empty<string>(), Beta.Asked);
        Assert.Contains(action == "stop" ? "Stopped orders." : "Restarted orders.", _output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("orders", "bilings")]
    [InlineData("orders", "shared")]
    public async Task A_name_nobody_has_or_two_agents_share_does_nothing_to_anyone(params string[] names)
    {
        _ = Alpha.Add("orders@pc", running: true, identity: One);
        _ = Alpha.Add("shared@pc", running: true, identity: Two);
        _ = Beta.Add("shared@laptop", running: true, identity: Two);

        Assert.Equal(69, await RunAsync(["stop", .. names]));

        Assert.Empty(Alpha.Asked);
        Assert.Empty(Beta.Asked);
        Assert.Contains("nothing was done", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stopping_everyone_reaches_every_project_and_leaves_the_person_and_the_retired_alone()
    {
        _ = Alpha.Add("orders@pc", running: true, identity: One);
        _ = Beta.Add("shop@pc", running: true, identity: One);
        _ = Alpha.Add("human-user@alpha", running: false);
        Alpha.Add("old@pc", running: false, identity: Two).Status = Wire.AgentStatus.Retired;

        Assert.Equal(0, await RunAsync("stop", "--all"));

        Assert.Equal(["orders@pc"], Alpha.Stopped);
        Assert.Equal(["shop@pc"], Beta.Stopped);
    }

    [Theory]
    [InlineData("orders")]
    [InlineData("--all")]
    public async Task A_start_ends_the_persons_stop_in_every_project_and_starts_the_agent_once(string named)
    {
        _ = Alpha.Add("orders@pc", running: false, stopped: true, identity: One);
        _ = Beta.Add("shop@pc", running: false, stopped: true, identity: One);

        Assert.Equal(0, await RunAsync("start", named));
        Assert.Equal(["end-stop shop@pc", "start orders@pc"], Beta.Asked.Concat(Alpha.Asked));
        Assert.Contains("Started orders.", _output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("restart", false, "orders is stopped. Press Start for it.")]
    [InlineData("start", true, "orders still works, and stops when its turn ends.")]
    [InlineData("restart", true, "orders is stopping. Press Start for it once it has.")]
    public async Task One_the_person_stopped_is_left_alone_with_the_reason(string action, bool works, string why)
    {
        var row = Alpha.Add("orders@pc", running: works, stopped: true);
        row.TurnsReported = true;
        row.TurnRunningSinceUtc = works ? "2026-12-13T09:00:00.0000000Z" : string.Empty;

        Assert.Equal(69, await RunAsync(action, "orders"));
        Assert.Empty(Alpha.Asked);
        Assert.Contains(why, _error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("stop", false, true, "orders is stopped already.")]
    [InlineData("start", true, false, "orders is running already.")]
    public async Task One_that_is_as_the_act_wants_it_is_no_failure(string action, bool running, bool stopped, string why)
    {
        _ = Alpha.Add("orders@pc", running, stopped);

        Assert.Equal(0, await RunAsync(action, "orders"));
        Assert.Empty(Alpha.Asked);
        Assert.Contains(why, _output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("freeze", "parley agents stop <agent>")]
    [InlineData("unfreeze", "parley agents start <agent>")]
    public async Task A_word_there_is_no_longer_says_what_to_type_in_its_place(string word, string instead)
    {
        _ = Alpha.Add("orders@pc", running: true);

        Assert.Equal(64, await RunAsync(word, "orders"));
        Assert.Empty(Alpha.Asked);
        Assert.Contains(instead, _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_a_dead_node_left_running_is_not_called_fine()
    {
        var row = Alpha.Add("orders@pc", running: true);
        row.OpenOutside = true;
        row.Unsupervised = true;

        Assert.Equal(69, await RunAsync("start", "orders"));
        Assert.Contains("left running by a node that is gone", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_act_just_after_a_broker_start_waits_for_agents_already_open_to_connect_again()
    {
        var folder = Directory.CreateTempSubdirectory("parley-agents-").FullName;

        try
        {
            _stores = folder + Path.DirectorySeparatorChar;
            _settling = TimeSpan.FromSeconds(4); // One second had gone before the look on a slow computer, and nothing was waited for.
            var open = Alpha.Add("orders@pc", running: false, identity: One);
            await File.WriteAllTextAsync(_stores + "alpha.db" + StoreFiles.Owner, "pid=1", TestContext.Current.CancellationToken);

            var starting = RunAsync("start", "--all");
            open.Connected = true;
            open.OpenOutside = true;

            Assert.Equal(0, await starting);
            Assert.Empty(Alpha.Asked);
            Assert.Contains("started a moment ago", _output.ToString(), StringComparison.Ordinal);
            Assert.Contains("orders is open in an editor.", _output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_broker_that_starts_after_the_command_began_is_waited_for()
    {
        var folder = Directory.CreateTempSubdirectory("parley-agents-").FullName;

        try
        {
            _stores = folder + Path.DirectorySeparatorChar;
            _settling = TimeSpan.FromSeconds(1);

            var requests = 0;
            _brokers["alpha"] = new ScriptedBroker
            {
                Answering = () =>
                {
                    if (++requests == 1)
                    {
                        File.WriteAllText(_stores + "alpha.db" + StoreFiles.Owner, "pid=1");
                    }
                    else
                    {
                        (Alpha.Rows[1].Connected, Alpha.Rows[1].OpenOutside) = (true, true);
                    }

                    return true;
                },
            };
            _ = Alpha.Add("billing@pc", running: false, identity: Two);
            _ = Alpha.Add("orders@pc", running: false, identity: One);

            Assert.Equal(0, await RunAsync("start", "--all"));
            Assert.Equal(["start billing@pc"], Alpha.Asked);
            Assert.Contains("orders is open in an editor.", _output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_stop_just_after_a_broker_start_is_made_at_once()
    {
        var folder = Directory.CreateTempSubdirectory("parley-agents-").FullName;

        try
        {
            _stores = folder + Path.DirectorySeparatorChar;
            _ = Alpha.Add("orders@pc", running: false, identity: One);
            await File.WriteAllTextAsync(_stores + "alpha.db" + StoreFiles.Owner, "pid=1", TestContext.Current.CancellationToken);

            Assert.Equal(0, await RunAsync("stop", "orders"));
            Assert.Equal(["orders@pc"], Alpha.Stopped);
            Assert.DoesNotContain("started a moment ago", _output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <remarks>A call can wait out a restart and reach the next broker, which refuses a start that names another run.</remarks>
    [Fact]
    public async Task A_start_names_the_run_of_the_broker_that_was_read()
    {
        _ = Alpha.Add("orders@pc", running: false, identity: One);
        Alpha.Run = "the run that was read";

        Assert.Equal(0, await RunAsync("start", "orders"));
        Assert.Equal(["the run that was read"], Alpha.StartedFrom);
    }

    [Fact]
    public async Task A_start_that_is_refused_says_the_brokers_reason_and_no_other_project_is_asked()
    {
        _ = Alpha.Add("orders@pc", running: false, identity: One);
        _ = Beta.Add("orders@pc", running: false, identity: One);
        Alpha.RefusesAStart = "it is already open outside Parley.";

        Assert.Equal(69, await RunAsync("start", "orders"));
        Assert.Empty(Beta.Asked);
        Assert.Contains("it is already open outside Parley.", _error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("orders")]
    [InlineData("--all")]
    public async Task One_finishing_a_turn_with_no_session_attached_is_asked_to_stop(string named)
    {
        // Its process works on with no session attached, and its node may be about to replace it.
        var row = Alpha.Add("orders@pc", running: false, identity: One);
        row.TurnRunningSinceUtc = "2026-12-13T09:00:00.0000000Z";

        Assert.Equal(0, await RunAsync("stop", named));
        Assert.Equal(["stop orders@pc"], Alpha.Asked);
    }

    [Fact]
    public async Task A_stop_one_project_could_not_pass_on_is_asked_of_the_next()
    {
        _ = Alpha.Add("orders@pc", running: true, identity: One);
        _ = Beta.Add("orders@pc", running: true, identity: One);
        Alpha.HoldsNoNode = true;

        Assert.Equal(0, await RunAsync("stop", "orders"));
        Assert.Equal(["stop orders@pc"], Beta.Asked);
    }

    [Theory]
    [InlineData("stop", false)]
    [InlineData("stop", true)]
    [InlineData("start-anyway", false)]
    public async Task Each_project_is_asked_about_its_own_start_that_waits_for_memory(string action, bool running)
    {
        foreach (var broker in _brokers.Values)
        {
            broker.Add("orders@pc", running: running && broker == Alpha, identity: One).MemoryWait = Waits;
        }

        Assert.Equal(0, await RunAsync(action, "orders"));
        Assert.Equal([$"{action} orders@pc"], Alpha.Asked);
        Assert.Equal([$"{action} orders@pc"], Beta.Asked);
    }

    [Fact]
    public async Task A_wait_for_memory_in_any_project_is_what_the_list_says()
    {
        _ = Alpha.Add("orders@pc", running: false, identity: One);
        var row = Beta.Add("orders@pc", running: false, identity: One);
        row.TurnsReported = true;
        row.MemoryWait = Waits;

        Assert.Equal(0, await RunAsync("list"));
        Assert.Contains("waiting for memory", _output.ToString(), StringComparison.Ordinal);
    }

    private static Wire.MemoryWait Waits => new()
    {
        SinceUtc = "2026-12-13T09:00:00.0000000Z", FreeBytes = 2L << 30, NeedsBytes = 8L << 30,
    };

    [Fact]
    public async Task Starting_everyone_gives_no_turn_to_those_running()
    {
        _ = Alpha.Add("orders@pc", running: true, identity: One);
        _ = Alpha.Add("billing@pc", running: false, identity: Two);

        Assert.Equal(0, await RunAsync("start", "--all"));
        Assert.Equal(["start billing@pc"], Alpha.Asked);
    }

    [Fact]
    public async Task Two_agents_of_one_whole_name_are_not_told_to_use_that_name()
    {
        _ = Alpha.Add("orders@pc", running: true, identity: One);
        _ = Beta.Add("orders@pc", running: true, identity: Two);

        Assert.Equal(69, await RunAsync("stop", "orders@pc"));
        Assert.Contains("No name tells them apart", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task It_is_called_what_it_is_called_where_it_is_active()
    {
        Alpha.Add("old@pc", running: false, identity: One).Status = Wire.AgentStatus.Retired;
        _ = Beta.Add("orders@pc", running: true, identity: One);

        Assert.Equal(0, await RunAsync());
        Assert.Contains($"{Environment.NewLine}orders@pc", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_on_another_broker_is_named_by_a_list_and_after_a_start()
    {
        await IncludeAsync("""{ "alpha": {}, "beta": { "broker": "http://beta" }, "gamma": { "broker": "http://127.0.0.1:1" } }""");
        _ = Alpha.Add($"orders@{NodeCatalogue.Machine}", running: false, identity: One);

        Assert.Equal(0, await RunAsync());
        Assert.Contains("gamma is on another broker", _error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("beta is on another", _error.ToString(), StringComparison.Ordinal);

        Assert.Equal(0, await RunAsync("start", "orders"));
        Assert.Single(Alpha.Asked);
        Assert.Contains($"orders@{NodeCatalogue.Machine} is also in gamma, on another broker. If you stopped it there, it stays stopped", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Everyone_names_an_agent_only_another_broker_has()
    {
        await IncludeAsync("""{ "alpha": {}, "gamma": { "broker": "http://127.0.0.1:1" } }""");
        Alpha.Add($"orders@{NodeCatalogue.Machine}", running: false, identity: One).Status = Wire.AgentStatus.Retired;

        Assert.Equal(69, await RunAsync("stop", "--all"));
        Assert.Contains("orders: it is in gamma", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_terminal_pointed_at_another_broker_is_refused()
    {
        var (code, _, error) = ToolProcess.RunFully([("PARLEY_BROKER", "http://127.0.0.1:1")], "agents", "stop", "orders");

        Assert.Equal(64, code);
        Assert.Contains("PARLEY_BROKER points this terminal at a broker of its own", error, StringComparison.Ordinal);
    }

    /// <remarks>
    /// The variable is set so that a lost refusal is still refused, and <c>log</c> only reads: no run of this test can reach an
    /// agent or a broker of the machine it is on.
    /// </remarks>
    [Theory]
    [InlineData("`parley agents` takes no --none or --describe", "agents", "stop", "--all", "--describe")]
    [InlineData("`parley agents` takes no --none or --describe", "agents", "stop", "--none")]
    [InlineData("`parley broker` takes no --all, --none or --describe", "broker", "log", "--all")]
    [InlineData("`parley broker` takes no --all, --none or --describe", "broker", "log", "--describe")]
    public void An_option_of_enrolments_is_refused(string refusal, params string[] arguments)
    {
        var (code, _, error) = ToolProcess.RunFully([("PARLEY_BROKER", "http://127.0.0.1:1")], arguments);

        Assert.Equal(64, code);
        Assert.Contains(refusal, error, StringComparison.Ordinal);
    }

    private async Task IncludeAsync(string projects, string name = "orders")
    {
        var folder = Directory.CreateTempSubdirectory("parley-agents-").FullName;

        try
        {
            var path = Path.Combine(folder, NodeCatalogue.DefaultFileName);
            var agent = $$"""{ "name": "{{name}}", "command": "x", "workspace": {{System.Text.Json.JsonSerializer.Serialize(folder)}}, "projects": {{projects}} }""";

            await File.WriteAllTextAsync(path, $$"""{ "agents": { "{{One}}": {{agent}} } }""", TestContext.Current.CancellationToken);
            _catalogue = NodeCatalogue.ReadFrom(path);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_stop_of_one_open_in_an_editor_is_kept_for_when_it_is_closed_and_that_is_said()
    {
        Alpha.Add("orders@pc", running: true).OpenOutside = true;

        Assert.Equal(0, await RunAsync("stop", "orders"));
        Assert.Equal(["orders@pc"], Alpha.Stopped);
        Assert.Contains("orders is open in an editor. Nothing starts it once you close it.", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_that_does_not_answer_is_named_and_the_rest_still_done()
    {
        _ = Alpha.Add("orders@pc", running: false);
        Beta.Down = true;

        Assert.Equal(69, await RunAsync("start", "orders"));

        Assert.Equal(["start orders@pc"], Alpha.Asked);
        Assert.Contains("beta is left out", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agent_parley_started_may_list_and_not_act()
    {
        _ = Alpha.Add("orders@pc", running: true);

        Assert.Equal(69, await RunAsync(true, "stop", "orders"));
        Assert.Equal(0, await RunAsync(true, "list"));
        Assert.Empty(Alpha.Asked);
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("stop", "orders", "--all")]
    [InlineData("list", "orders")]
    [InlineData("purge", "orders")]
    [InlineData("kill", "orders")]
    public async Task Anything_else_is_a_usage_error(params string[] arguments)
    {
        _ = Alpha.Add("orders@pc", running: true);

        Assert.Equal(64, await RunAsync(arguments));
        Assert.Empty(Alpha.Asked);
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
    }
}
