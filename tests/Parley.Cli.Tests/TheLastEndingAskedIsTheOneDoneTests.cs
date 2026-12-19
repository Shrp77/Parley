using System.Collections.Concurrent;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Grpc.Net.Client;
using Parley.Configuration;
using Parley.Core;
using Parley.Headless;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>
/// That when two endings are asked of one agent during one turn, the later is the one the node does (SPEC.md §11.1).
/// </summary>
/// <remarks>
/// <para>
/// Review, lens 1 run C, 3 of 3 in each order: a person's stop then restart, or a restart then a stop, kept the first and
/// dropped the second without a word. The web said it had asked for a
/// restart and nothing ran afterwards; after a restart then a stop the process kept running.
/// </para>
/// <para>
/// Driven with a stand-in agent whose turn takes three seconds, so both endings are asked while the first waits for it.
/// Each case is a three-second turn plus a three-second wait for anything still to come: about 20 seconds a run, so it
/// stays out of the smoke run.
/// </para>
/// </remarks>
[Integration]
[Slow]
public sealed class TheLastEndingAskedIsTheOneDoneTests : IDisposable
{
    private const string Agent = "docs@alpha";

    private readonly string _workspace = Directory.CreateTempSubdirectory("parley-last-ending").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_workspace, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task A_stop_then_a_restart_leaves_one_new_process_running()
    {
        var (residents, identity, old, said) = await DuringOneTurnAsync(
            (catalogue, residents, output) => NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Because = "stuck" }, catalogue, "alpha", residents, output, Ct),
            (catalogue, residents, output) => NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Because = "stuck", Restart = true }, catalogue, "alpha", residents, output, Ct));

        try
        {
            Assert.True(residents.TryGetValue(identity, out var now), $"nothing is running. The node said: {said.Text}");
            Assert.NotSame(old, now);
            Assert.True(now.IsAlive, "the restarted process is not running");
            Assert.False(old.IsAlive, "the old process is still running");
            Assert.Single(residents);
            Assert.Contains("restarted once its turn was over, as a person asked", said.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("stopped once its turn was over", said.Text, StringComparison.Ordinal);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    [Fact]
    public async Task A_restart_then_a_stop_leaves_nothing_running()
    {
        var (residents, _, old, said) = await DuringOneTurnAsync(
            (catalogue, residents, output) => NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Because = "stuck", Restart = true }, catalogue, "alpha", residents, output, Ct),
            (catalogue, residents, output) => NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Because = "stuck" }, catalogue, "alpha", residents, output, Ct));

        try
        {
            Assert.False(old.IsAlive, "the old process is still running");
            Assert.True(residents.IsEmpty, $"something is running. The node said: {said.Text}");
            Assert.Contains("stopped once its turn was over, as a person asked", said.Text, StringComparison.Ordinal);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    // `parley serve` keeps one residents table for every project, each with its own node loop. Review, lens 1 run B on
    // 5de89187, 2 of 2: the waiter ran on the first asker's token, so when that project's node stopped, a later ending from
    // another project was dropped after the node had said it was what is done, and the old process ran on.
    [Fact]
    public async Task A_later_ending_from_another_project_is_done_when_the_first_askers_node_stops()
    {
        var (catalogue, identity, residents, old, turn, said) = await HoldingATurnAsync();

        try
        {
            using var projectA = new CancellationTokenSource();   // the first asker's node loop, which then stops
            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Because = "stuck" }, catalogue, "alpha", residents, said.Writer, projectA.Token);
            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Because = "stuck", Restart = true }, catalogue, "alpha", residents, said.Writer, Ct);
            await projectA.CancelAsync();

            _ = await turn;

            await UntilAsync(() => !old.IsAlive
                && residents.TryGetValue(identity, out var now) && now.IsAlive && !ReferenceEquals(now, old));

            Assert.False(old.IsAlive, $"the old process still runs. The node said: {said.Text}");
            Assert.True(
                residents.TryGetValue(identity, out var restarted) && restarted.IsAlive && !ReferenceEquals(restarted, old),
                $"nothing new is running. The node said: {said.Text}");
            Assert.Single(residents);
            Assert.Contains("restarted once its turn was over, as a person asked", said.Text, StringComparison.Ordinal);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_stop_or_a_freeze_asked_while_a_moved_agent_waits_to_be_replaced_leaves_nothing_running(bool freeze)
    {
        var (catalogue, identity, residents, old, turn, said) = await HoldingATurnAsync();
        var start = new Wire.StartAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked" };
        var registry = await MoveAsync(identity);

        try
        {
            // Twice, as two projects ask: the second finds the replacement waiting.
            await NodeCommand.StartAsync(start, catalogue, "alpha", residents, said.Writer, Ct, catalogueFile: registry);
            await NodeCommand.StartAsync(start, catalogue, "alpha", residents, said.Writer, Ct, catalogueFile: registry);
            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked", Freeze = freeze },
                catalogue, "alpha", residents, said.Writer, Ct, catalogueFile: registry);

            _ = await turn;
            await said.UntilAsync("stopped once its turn was over");
            await Task.Delay(1000, Ct);

            Assert.False(old.IsAlive);
            Assert.True(residents.IsEmpty, $"something was started after the person's word. The node said: {said.Text}");
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    // The start is a turn given to a process the restart ends, so once the restart is undone nothing is coming for it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_project_whose_start_waited_on_a_restart_is_told_that_a_stop_undid_both(bool freeze)
    {
        var (catalogue, identity, residents, old, turn, said) = await HoldingATurnAsync();
        var stop = new Wire.StopAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked", Restart = true };
        var toBeta = new SetupsSaid();

        using var channel = GrpcChannel.ForAddress("http://127.0.0.1:1");
        var beta = new TurnReporter(new Wire.Nodes.NodesClient(channel.Intercept(toBeta)), "alpha", TextWriter.Null);

        try
        {
            await NodeCommand.StopAsync(stop, catalogue, "alpha", residents, said.Writer, Ct);
            await NodeCommand.StartAsync(
                new Wire.StartAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked" },
                catalogue, "beta", residents, said.Writer, Ct, beta);
            Assert.Empty(toBeta.Setups);

            (stop.Restart, stop.Freeze) = (false, freeze);
            await NodeCommand.StopAsync(stop, catalogue, "alpha", residents, said.Writer, Ct);

            Assert.False(Assert.Single(toBeta.Setups).Starting);

            _ = await turn;
            await said.UntilAsync("stopped once its turn was over");
            await Task.Delay(1000, Ct);
            Assert.False(old.IsAlive);
            Assert.True(residents.IsEmpty, $"something was started after the person's word. The node said: {said.Text}");
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    // Not told, its broker took the start as still coming and asked for no other for two minutes, whatever arrived there.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task The_other_project_is_told_that_the_start_it_asked_for_was_undone_by_a_stop(bool freeze, bool stoppedBefore)
    {
        var (catalogue, identity, residents, _, turn, said) = await HoldingATurnAsync();
        var stop = new Wire.StopAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked", Freeze = freeze };
        var registry = await MoveAsync(identity);
        var (toAlpha, toBeta) = (new SetupsSaid(), new SetupsSaid());

        // A reporter for each command, as a node loop makes them.
        using var channel = GrpcChannel.ForAddress("http://127.0.0.1:1");
        TurnReporter Alpha() => new(new Wire.Nodes.NodesClient(channel.Intercept(toAlpha)), "alpha", TextWriter.Null);
        TurnReporter Beta() => new(new Wire.Nodes.NodesClient(channel.Intercept(toBeta)), "alpha", TextWriter.Null);

        try
        {
            if (stoppedBefore)
            {
                await NodeCommand.StopAsync(stop, catalogue, "alpha", residents, said.Writer, Ct, Alpha(), registry);
            }

            var start = new Wire.StartAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked" };
            await NodeCommand.StartAsync(start, catalogue, "alpha", residents, said.Writer, Ct, Alpha(), registry);
            await NodeCommand.StartAsync(start, catalogue, "beta", residents, said.Writer, Ct, Beta(), registry);

            Assert.DoesNotContain(toBeta.Setups, setup => !setup.Starting);

            await NodeCommand.StopAsync(stop, catalogue, "alpha", residents, said.Writer, Ct, Alpha(), registry);

            var told = toBeta.Setups.Last();
            Assert.False(told.Starting);
            Assert.Null(told.SetupProblem);
            Assert.DoesNotContain(toAlpha.Setups, setup => !setup.Starting);

            _ = await turn;
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    // The stop goes with the loop that asked it, and the process still has no tools for the start asked since.
    [Fact]
    public async Task A_start_kept_past_a_dropped_stop_replaces_an_agent_that_was_started_without_Parley()
    {
        var (catalogue, identity, _) = Catalogued("docs");
        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        var start = new Wire.StartAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked" };
        var launch = Path.Combine(_workspace, LaunchConfiguration.FileName);
        var setUp = await File.ReadAllTextAsync(launch, Ct);
        var said = new Said();

        try
        {
            await File.WriteAllTextAsync(launch, $$"""{ "{{LaunchConfiguration.IdentityMember}}": "{{identity}}" }""", Ct);
            await NodeCommand.StartAsync(start, catalogue, "alpha", residents, said.Writer, Ct);
            Assert.True(residents.TryGetValue(identity, out var old), said.Text);
            await UntilAsync(() => old.IsAtWork);
            await File.WriteAllTextAsync(launch, setUp, Ct);

            using var first = new CancellationTokenSource();
            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked" },
                catalogue, "alpha", residents, said.Writer, first.Token);
            await NodeCommand.StartAsync(start, catalogue, "beta", residents, said.Writer, Ct);
            await first.CancelAsync();

            await UntilAsync(() => residents.TryGetValue(identity, out var now) && !ReferenceEquals(now, old));
            Assert.True(residents.TryGetValue(identity, out var replacement), said.Text);
            Assert.NotSame(old, replacement);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    // Started without Parley, the process waits to be replaced for the first start asked since its setup was put right; the
    // second start waits with it.
    [Fact]
    public async Task Every_project_is_told_that_a_stop_undid_the_start_of_an_agent_that_was_started_without_Parley()
    {
        var (catalogue, identity, _) = Catalogued("docs");
        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        var start = new Wire.StartAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked" };
        var stop = new Wire.StopAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked" };
        var launch = Path.Combine(_workspace, LaunchConfiguration.FileName);
        var setUp = await File.ReadAllTextAsync(launch, Ct);
        var said = new Said();
        var (toBeta, toGamma) = (new SetupsSaid(), new SetupsSaid());

        using var channel = GrpcChannel.ForAddress("http://127.0.0.1:1");
        var beta = new TurnReporter(new Wire.Nodes.NodesClient(channel.Intercept(toBeta)), "alpha", TextWriter.Null);
        var gamma = new TurnReporter(new Wire.Nodes.NodesClient(channel.Intercept(toGamma)), "alpha", TextWriter.Null);

        try
        {
            await File.WriteAllTextAsync(launch, $$"""{ "{{LaunchConfiguration.IdentityMember}}": "{{identity}}" }""", Ct);
            await NodeCommand.StartAsync(start, catalogue, "alpha", residents, said.Writer, Ct);
            Assert.True(residents.TryGetValue(identity, out var old), said.Text);
            await UntilAsync(() => old.IsAtWork);

            await File.WriteAllTextAsync(launch, setUp, Ct);
            await NodeCommand.StartAsync(start, catalogue, "beta", residents, said.Writer, Ct, beta);
            await NodeCommand.StartAsync(start, catalogue, "gamma", residents, said.Writer, Ct, gamma);
            Assert.Empty(toBeta.Setups);

            await NodeCommand.StopAsync(stop, catalogue, "alpha", residents, said.Writer, Ct);

            Assert.False(Assert.Single(toBeta.Setups).Starting);
            Assert.False(Assert.Single(toGamma.Setups).Starting);

            await said.UntilAsync("stopped once its turn was over");
            await Task.Delay(1000, Ct);
            Assert.True(residents.IsEmpty, $"something was started after the person's word. The node said: {said.Text}");
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    // The process has been told to end and takes seconds over it, which is when the start is asked.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task A_start_asked_while_the_process_is_exiting_is_made_or_its_project_is_told_that_a_stop_undid_it(
        bool stoppedAgain, bool theFirstNodeStops)
    {
        var (catalogue, identity, residents, old, turn, said) = await HoldingATurnAsync(seconds: 1, exits: 4);
        var stop = new Wire.StopAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked" };

        // Moved, the replacement would do for a start whose first asker's loop ended.
        var registry = theFirstNodeStops ? null : await MoveAsync(identity);
        var toBeta = new SetupsSaid();

        using var channel = GrpcChannel.ForAddress("http://127.0.0.1:1");
        var beta = new TurnReporter(new Wire.Nodes.NodesClient(channel.Intercept(toBeta)), "alpha", TextWriter.Null);

        try
        {
            using var first = new CancellationTokenSource();
            await NodeCommand.StopAsync(stop, catalogue, "alpha", residents, said.Writer, first.Token, catalogueFile: registry);
            _ = await turn;
            await UntilAsync(() => old.IsStopping);

            await NodeCommand.StartAsync(
                new Wire.StartAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked" },
                catalogue, "beta", residents, said.Writer, Ct, beta, registry);
            Assert.True(old.IsAlive, "the process had gone before the start was asked, so this shows nothing");

            if (theFirstNodeStops)
            {
                await first.CancelAsync();
            }

            if (stoppedAgain)
            {
                await NodeCommand.StopAsync(stop, catalogue, "alpha", residents, said.Writer, Ct, catalogueFile: registry);

                Assert.False(Assert.Single(toBeta.Setups).Starting);
                await said.UntilAsync("stopped once its turn was over");
                await Task.Delay(1000, Ct);
                Assert.True(residents.IsEmpty, $"something was started after the person's word. The node said: {said.Text}");
            }
            else
            {
                await UntilAsync(() => residents.TryGetValue(identity, out var now) && !ReferenceEquals(now, old));
                Assert.True(residents.TryGetValue(identity, out var replacement), said.Text);
                Assert.NotSame(old, replacement);
                Assert.Equal(theFirstNodeStops ? _workspace : Path.Combine(_workspace, "moved"), replacement.Workspace);
            }
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    [Fact]
    public async Task A_moved_agent_still_at_work_past_its_turns_time_is_replaced_only_once_it_is_done()
    {
        var (catalogue, identity, residents, old, turn, said) = await HoldingATurnAsync(patience: TimeSpan.FromMilliseconds(500));
        var registry = await MoveAsync(identity);

        try
        {
            await NodeCommand.StartAsync(
                new Wire.StartAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked" },
                catalogue, "alpha", residents, said.Writer, Ct, catalogueFile: registry);

            Assert.True((await turn).TimedOut);

            // Told to end, its input is closed at once, though it may still give its result within the grace.
            await UntilAsync(() =>
            {
                var stopping = old.IsStopping;
                var done = old.ResultsGiven > 0;
                Assert.True(done || !stopping, "it was told to end while it was at work");

                return done;
            });

            await UntilAsync(() => residents.TryGetValue(identity, out var now) && !ReferenceEquals(now, old));

            Assert.Equal(1, old.ResultsGiven);
            Assert.True(residents.TryGetValue(identity, out var replacement), said.Text);
            Assert.Equal(Path.Combine(_workspace, "moved"), replacement.Workspace);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    [Fact]
    public async Task A_moved_agent_a_second_project_asked_for_is_replaced_though_the_first_ones_node_stops()
    {
        var (catalogue, identity, residents, old, turn, said) = await HoldingATurnAsync();
        var start = new Wire.StartAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked" };
        var registry = await MoveAsync(identity);

        try
        {
            using var first = new CancellationTokenSource();
            await NodeCommand.StartAsync(start, catalogue, "alpha", residents, said.Writer, first.Token, catalogueFile: registry);
            await NodeCommand.StartAsync(start, catalogue, "alpha", residents, said.Writer, Ct, catalogueFile: registry);
            await first.CancelAsync();

            _ = await turn;
            await UntilAsync(() => residents.TryGetValue(identity, out var now) && !ReferenceEquals(now, old));

            Assert.True(residents.TryGetValue(identity, out var replacement), said.Text);
            Assert.Equal(Path.Combine(_workspace, "moved"), replacement.Workspace);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    // Its session keeps the agent until its process ends, so waiting for the next message would shut the new folder out.
    [Fact]
    public async Task A_moved_agent_nobody_asks_for_is_replaced_once_its_turn_is_over_and_given_a_turn()
    {
        var (_, identity, residents, old, turn, said) = await HoldingATurnAsync();
        var registry = await MoveAsync(identity);

        try
        {
            // As often as the registry is looked at while the turn runs.
            await LookAsync();
            await LookAsync();

            Assert.True((await turn).Succeeded, "its turn was cut short");
            await UntilAsync(() => residents.TryGetValue(identity, out var now) && !ReferenceEquals(now, old) && now.ResultsGiven > 0);

            Assert.True(residents.TryGetValue(identity, out var replacement), said.Text);
            Assert.Equal(Path.Combine(_workspace, "moved"), replacement.Workspace);
            Assert.Equal(1, replacement.ResultsGiven);

            // Where it belongs now, it is left alone.
            await LookAsync();
            await Task.Delay(1000, Ct);
            Assert.True(residents.TryGetValue(identity, out var kept) && ReferenceEquals(kept, replacement) && kept.IsAlive, said.Text);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }

        Task LookAsync() => NodeCommand.ReplaceMovedAsync(
            NodeCatalogue.ReadFrom(registry), "alpha", residents, said.Writer, Ct, reporter: null, registry);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_moved_agent_nobody_asks_for_stays_stopped_when_it_was_frozen_meanwhile(bool frozenFirst)
    {
        var (catalogue, identity, residents, old, turn, said) = await HoldingATurnAsync();
        var freeze = new Wire.StopAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked", Freeze = true };
        var registry = await MoveAsync(identity);

        try
        {
            if (!frozenFirst)
            {
                await LookAsync();
            }

            await NodeCommand.StopAsync(freeze, catalogue, "alpha", residents, said.Writer, Ct, catalogueFile: registry);
            await LookAsync();

            _ = await turn;
            await said.UntilAsync("stopped once its turn was over");
            await LookAsync();
            await Task.Delay(1000, Ct);

            Assert.False(old.IsAlive);
            Assert.True(residents.IsEmpty, $"something was started after the freeze. The node said: {said.Text}");
        }
        finally
        {
            await DisposeAllAsync(residents);
        }

        Task LookAsync() => NodeCommand.ReplaceMovedAsync(
            NodeCatalogue.ReadFrom(registry), "alpha", residents, said.Writer, Ct, reporter: null, registry);
    }

    private static void LetTimePass(string registry) =>
        File.SetLastWriteTimeUtc(registry, DateTime.UtcNow - NodeCommand.OthersLetGoWithin);

    // A session somebody opened in the old folder has not let go yet, and would keep the new process out of its one turn.
    [Fact]
    public async Task A_moved_agent_goes_on_as_it_was_until_others_have_let_go_of_the_old_folder()
    {
        var (catalogue, identity, residents, old, turn, said) = await HoldingATurnAsync();
        var registry = await MoveAsync(identity, lately: true);

        try
        {
            await LookAsync();
            await NodeCommand.StartAsync(
                new Wire.StartAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked" },
                catalogue, "alpha", residents, said.Writer, Ct, catalogueFile: registry);

            _ = await turn;
            await UntilAsync(() => old.ResultsGiven == 2);
            await LookAsync();
            await Task.Delay(500, Ct);

            Assert.Equal(2, old.ResultsGiven);
            Assert.False(old.IsStopping, said.Text);

            LetTimePass(registry);
            await LookAsync();
            await UntilAsync(() => residents.TryGetValue(identity, out var now) && !ReferenceEquals(now, old));

            Assert.True(residents.TryGetValue(identity, out var replacement), said.Text);
            Assert.Equal(Path.Combine(_workspace, "moved"), replacement.Workspace);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }

        Task LookAsync() => NodeCommand.ReplaceMovedAsync(
            NodeCatalogue.ReadFrom(registry), "alpha", residents, said.Writer, Ct, reporter: null, registry);
    }

    // A turn often ends with work handed to the background, and the agent begins a turn of its own once that is done.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_moved_agent_with_background_work_is_replaced_only_once_that_is_taken_up(bool askedInTheTurnBefore)
    {
        const string OneTask = """{"type":"system","subtype":"background_tasks_changed","tasks":[{"id":"b1"}]}""";
        const string NoTasks = """{"type":"system","subtype":"background_tasks_changed","tasks":[]}""";
        const string TakenUp = """{"type":"result","subtype":"success","is_error":false,"result":"DONE","num_turns":1,"total_cost_usd":2,"permission_denials":[],"origin":{"kind":"task-notification","producer":"session-task"}}""";

        var (catalogue, identity, _) = Catalogued("docs");
        var finish = Path.Combine(_workspace, "finish");
        var command = Parley.Headless.Tests.StubRunner.Scripted(
            Path.Combine(_workspace, "runner"),
            [
                Parley.Headless.Tests.StubRunner.Pause(2), OneTask, Parley.Headless.Tests.StubRunner.Result,
                Parley.Headless.Tests.StubRunner.Until(finish),
                NoTasks, Parley.Headless.Tests.StubRunner.Pause(1), Parley.Headless.Tests.StubRunner.Init,
                Parley.Headless.Tests.StubRunner.Pause(1), TakenUp,
            ],
            [Parley.Headless.Tests.StubRunner.Result]);
        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        var said = new Said();
        var old = ResidentAgent.Start(AgentName.Create(Agent), InvocationCommand.Parse(command), _workspace, TimeProvider.System);
        residents[identity] = old;
        var registry = await MoveAsync(identity);

        try
        {
            var turn = old.TakeTurnAsync("do the work", TimeSpan.FromSeconds(30), () => Task.CompletedTask, Ct);

            if (askedInTheTurnBefore)
            {
                await Task.Delay(200, Ct);
                await LookAsync();
                await NodeCommand.StartAsync(
                    new Wire.StartAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked" },
                    catalogue, "alpha", residents, said.Writer, Ct, catalogueFile: registry);
            }

            Assert.True((await turn).Succeeded, "its turn was cut short");

            for (var looks = 0; looks < 20; looks++)
            {
                await LookAsync();
                await Task.Delay(100, Ct);
            }

            Assert.False(old.IsStopping, "it was told to end while its background work ran");
            await File.WriteAllTextAsync(finish, string.Empty, Ct);

            for (var looks = 0; looks < 200 && residents.TryGetValue(identity, out var now) && ReferenceEquals(now, old); looks++)
            {
                await LookAsync();
                var stopping = old.IsStopping;
                Assert.True(old.ResultsGiven >= 2 || !stopping, "it was told to end before it took its background work up");
                await Task.Delay(100, Ct);
            }

            await UntilAsync(() => residents.TryGetValue(identity, out var now) && !ReferenceEquals(now, old));

            // The turn, the one of its own, and one for whoever asked meanwhile.
            Assert.Equal(askedInTheTurnBefore ? 3 : 2, old.ResultsGiven);
            Assert.True(residents.TryGetValue(identity, out var replacement), said.Text);
            Assert.Equal(Path.Combine(_workspace, "moved"), replacement.Workspace);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }

        Task LookAsync() => NodeCommand.ReplaceMovedAsync(
            NodeCatalogue.ReadFrom(registry), "alpha", residents, said.Writer, Ct, reporter: null, registry);
    }

    [Fact]
    public void The_wait_after_a_move_is_longer_than_an_adapter_takes_to_look_again() =>
        Assert.True(NodeCommand.OthersLetGoWithin >= 2 * Parley.Mcp.AdapterLinks.LookEvery);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_moved_agent_whose_new_folder_is_not_set_up_is_left_running_and_given_its_turns(bool askedForATurn)
    {
        var (catalogue, identity, residents, old, turn, said) = await HoldingATurnAsync(seconds: 1);
        var registry = await MoveAsync(identity);
        File.Delete(Path.Combine(_workspace, "moved", LaunchConfiguration.FileName));

        try
        {
            await NodeCommand.ReplaceMovedAsync(
                NodeCatalogue.ReadFrom(registry), "alpha", residents, said.Writer, Ct, reporter: null, registry);

            _ = await turn;
            await Task.Delay(1000, Ct);

            Assert.True(old.IsAlive, said.Text);
            Assert.Same(old, residents[identity]);
            Assert.DoesNotContain("not started", said.Text, StringComparison.Ordinal);

            if (askedForATurn)
            {
                await NodeCommand.TurnAsync(
                    new Wire.GiveTurn { Agent = Agent, Identity = identity.ToString() },
                    catalogue, "alpha", residents, said.Writer, Ct, catalogueFile: registry);
            }
            else
            {
                await NodeCommand.StartAsync(
                    new Wire.StartAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked" },
                    catalogue, "alpha", residents, said.Writer, Ct, catalogueFile: registry);
            }

            await UntilAsync(() => old.ResultsGiven == 2);
            Assert.Equal(2, old.ResultsGiven);
            Assert.Same(old, residents[identity]);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    // Its adapter is configured for the person and not in the file, so the file starts none and it has its tools all the same.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_moved_agent_whose_tools_are_configured_elsewhere_is_given_its_turns_too(bool newFolderStartsAnAdapter)
    {
        var (_, identity, _) = Catalogued("docs", seconds: 1);
        await File.WriteAllTextAsync(
            Path.Combine(_workspace, LaunchConfiguration.FileName), $$"""{ "{{LaunchConfiguration.IdentityMember}}": "{{identity}}" }""", Ct);
        var registry = Path.Combine(_workspace, "node.json");
        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        var said = new Said();

        using var store = Parley.Store.ParleyDatabase.OpenInMemory();
        await new Parley.Store.AgentRepository(store).UpsertAsync(
            new AgentRecord(AgentName.Create(Agent), "mcp", AgentTier.Pull, null, null, null, false, AgentStatus.Active), Ct);
        await using var broker = LoopbackOperator.Start(store);
        using var channel = GrpcChannel.ForAddress(broker.Address);
        var nodes = new Wire.Nodes.NodesClient(channel);
        using var join = nodes.Join(
            new Wire.JoinRequest
            {
                ProtocolVersion = ProtocolVersion.Current, Machine = AgentName.Create(Agent).Machine,
                StartableRoles = { AgentName.Create(Agent).Role }, ReportsTurns = true,
            },
            cancellationToken: Ct);
        Assert.True(await join.ResponseStream.MoveNext(Ct), "the node was not acknowledged");
        var reporter = new TurnReporter(nodes, AgentName.Create(Agent).Machine, TextWriter.Null);

        try
        {
            await NodeCommand.StartAsync(
                new Wire.StartAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked" },
                NodeCatalogue.ReadFrom(registry), "alpha", residents, said.Writer, Ct, reporter, registry);
            Assert.True(residents.TryGetValue(identity, out var old), said.Text);
            await UntilAsync(() => old.ResultsGiven == 1);

            _ = await MoveAsync(identity);
            var file = Path.Combine(_workspace, "moved", LaunchConfiguration.FileName);

            if (newFolderStartsAnAdapter)
            {
                await File.WriteAllTextAsync(
                    file, (await File.ReadAllTextAsync(file, Ct)).Replace(identity.ToString(), AgentIdentity.Mint().ToString(), StringComparison.Ordinal), Ct);
            }
            else
            {
                File.Delete(file);
            }

            await NodeCommand.TurnAsync(
                new Wire.GiveTurn { Agent = Agent, Identity = identity.ToString() },
                NodeCatalogue.ReadFrom(registry), "alpha", residents, said.Writer, Ct, reporter, registry);
            await UntilAsync(() => old.ResultsGiven == 2);

            Assert.Equal(2, old.ResultsGiven);
            Assert.True(old.IsAlive, said.Text);
            Assert.Same(old, residents[identity]);
            Assert.Contains("goes on as it is", said.Text, StringComparison.Ordinal);

            // Told that the setup is wrong, the broker would take no turn as coming and ask again at every message.
            Assert.Null(Assert.Single(await new Parley.Client.BrokerClient(broker.Operators).RegistryAsync(Ct), agent => agent.Name.Value == Agent).Turns?.Setup);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    // TurnAsync saw the move, and before its turn came to be given the answer changed: the registry was written again, or the
    // agent began work in the background. It has its tools, so it is not replaced for want of them.
    [Fact]
    public async Task A_moved_agent_whose_replacement_has_to_wait_after_all_is_given_the_turn_and_not_ended()
    {
        var (_, identity, _) = Catalogued("docs", seconds: 1);
        await File.WriteAllTextAsync(
            Path.Combine(_workspace, LaunchConfiguration.FileName), $$"""{ "{{LaunchConfiguration.IdentityMember}}": "{{identity}}" }""", Ct);
        var registry = Path.Combine(_workspace, "node.json");
        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        var said = new Said();

        Task AskAsync(bool asATurn) => NodeCommand.StartAsync(
            new Wire.StartAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked" },
            NodeCatalogue.ReadFrom(registry), "alpha", residents, said.Writer, Ct, catalogueFile: registry, asATurn: asATurn);

        try
        {
            await AskAsync(asATurn: false);
            Assert.True(residents.TryGetValue(identity, out var old), said.Text);
            await UntilAsync(() => old.ResultsGiven == 1);

            _ = await MoveAsync(identity, lately: true);
            await AskAsync(asATurn: true);
            await UntilAsync(() => old.ResultsGiven == 2);

            Assert.Equal(2, old.ResultsGiven);
            Assert.True(old.IsAlive, said.Text);
            Assert.Same(old, residents[identity]);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    [Fact]
    public async Task A_moved_agent_nobody_asks_for_is_replaced_by_the_nodes_own_look_at_the_registry()
    {
        var (_, identity, residents, old, turn, said) = await HoldingATurnAsync();
        using var store = Parley.Store.ParleyDatabase.OpenInMemory();
        await using var broker = LoopbackOperator.Start(store);
        using var channel = GrpcChannel.ForAddress(broker.Address);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var node = NodeCommand.RunAsync(
            channel, broker.Address, Path.Combine(_workspace, "node.json"), said.Writer, "alpha", residents, stopping.Token);

        try
        {
            _ = await turn;
            _ = await MoveAsync(identity);
            await UntilAsync(() => residents.TryGetValue(identity, out var now) && !ReferenceEquals(now, old));

            Assert.True(residents.TryGetValue(identity, out var replacement), said.Text);
            Assert.Equal(Path.Combine(_workspace, "moved"), replacement.Workspace);
        }
        finally
        {
            await stopping.CancelAsync();
            _ = await node;
            await DisposeAllAsync(residents);
        }
    }

    // The new process is started in the name of a project that asked for it, and given its turn by that project's loop.
    [Fact]
    public async Task A_moved_agent_two_projects_asked_for_gets_its_turn_though_the_second_ones_node_stops()
    {
        var (catalogue, identity, residents, old, turn, said) = await HoldingATurnAsync();
        var start = new Wire.StartAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked" };
        var registry = await MoveAsync(identity);

        try
        {
            using var second = new CancellationTokenSource();
            await NodeCommand.StartAsync(start, catalogue, "alpha", residents, said.Writer, Ct, catalogueFile: registry);
            await NodeCommand.StartAsync(start, catalogue, "alpha", residents, said.Writer, second.Token, catalogueFile: registry);
            await second.CancelAsync();

            _ = await turn;
            await UntilAsync(() => residents.TryGetValue(identity, out var now) && !ReferenceEquals(now, old) && now.ResultsGiven > 0);

            Assert.True(residents.TryGetValue(identity, out var replacement), said.Text);
            Assert.Equal(1, replacement.ResultsGiven);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    // A start is asked after one project's stop, whose node loop then ends and takes that stop with it.
    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_start_kept_past_a_dropped_stop_is_made_unless_a_person_stops_or_freezes_the_agent_again(bool? freeze)
    {
        var (catalogue, identity, residents, old, turn, said) = await HoldingATurnAsync();
        var start = new Wire.StartAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked" };
        var stop = new Wire.StopAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked" };
        var registry = await MoveAsync(identity);

        try
        {
            using var first = new CancellationTokenSource();
            await NodeCommand.StopAsync(stop, catalogue, "alpha", residents, said.Writer, first.Token, catalogueFile: registry);
            await NodeCommand.StartAsync(start, catalogue, "alpha", residents, said.Writer, Ct, catalogueFile: registry);
            await first.CancelAsync();

            if (freeze is { } again)
            {
                // Once the ended loop's stop has been dropped, or just before: the person's word is the last either way.
                await Task.Delay(500, Ct);
                stop.Freeze = again;
                await NodeCommand.StopAsync(stop, catalogue, "alpha", residents, said.Writer, Ct, catalogueFile: registry);
            }

            _ = await turn;

            if (freeze is null)
            {
                await UntilAsync(() => residents.TryGetValue(identity, out var now) && !ReferenceEquals(now, old));
                Assert.True(residents.TryGetValue(identity, out var replacement), said.Text);
                Assert.Equal(Path.Combine(_workspace, "moved"), replacement.Workspace);
            }
            else
            {
                await said.UntilAsync("stopped once its turn was over");
                await Task.Delay(1000, Ct);
                Assert.True(residents.IsEmpty, $"something was started after the person's word. The node said: {said.Text}");
            }
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    // Given to the process as a turn, the start would be lost with it when it ends.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task A_start_asked_after_a_stop_or_a_freeze_that_still_waits_is_made(bool freeze, bool theStopIsDropped)
    {
        var (catalogue, identity, residents, old, turn, said) = await HoldingATurnAsync();

        try
        {
            using var first = new CancellationTokenSource();
            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Because = "asked", Freeze = freeze }, catalogue, "alpha", residents, said.Writer, first.Token);
            await NodeCommand.StartAsync(
                new Wire.StartAgent { Agent = Agent, Because = "asked" }, catalogue, "alpha", residents, said.Writer, Ct);

            if (theStopIsDropped)
            {
                await first.CancelAsync();
            }

            _ = await turn;

            var results = theStopIsDropped ? 2 : 1;
            await UntilAsync(() => residents.TryGetValue(identity, out var now)
                && ReferenceEquals(now, old) == theStopIsDropped && now.ResultsGiven >= results);

            Assert.True(residents.TryGetValue(identity, out var running), said.Text);
            Assert.Equal(theStopIsDropped, ReferenceEquals(running, old));
            Assert.Equal(results, running.ResultsGiven);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    // Has the registry name another folder for the agent, set up as enrolment leaves one, and returns the registry's path.
    // Long enough ago that the node acts on it, unless told otherwise.
    private async Task<string> MoveAsync(AgentIdentity identity, bool lately = false)
    {
        var registry = Path.Combine(_workspace, "node.json");
        var moved = Directory.CreateDirectory(Path.Combine(_workspace, "moved")).FullName;

        await File.WriteAllTextAsync(
            Path.Combine(moved, LaunchConfiguration.FileName),
            $$"""{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "{{LaunchConfiguration.IdentityMember}}": "{{identity}}" }""",
            Ct);

        var entry = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(registry, Ct))!;
        entry["agents"]![identity.ToString()]!["workspace"] = moved;
        await File.WriteAllTextAsync(registry, entry.ToJsonString(), Ct);

        if (!lately)
        {
            LetTimePass(registry);
        }

        return registry;
    }

    [Fact]
    public async Task A_later_stop_from_another_project_is_done_when_the_first_askers_node_stops()
    {
        var (catalogue, _, residents, old, turn, said) = await HoldingATurnAsync();

        try
        {
            using var projectA = new CancellationTokenSource();   // the first asker's node loop, which then stops
            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Because = "stuck", Restart = true }, catalogue, "alpha", residents, said.Writer, projectA.Token);
            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Because = "stuck" }, catalogue, "alpha", residents, said.Writer, Ct);
            await projectA.CancelAsync();

            _ = await turn;

            await UntilAsync(() => !old.IsAlive && residents.IsEmpty
                && said.Text.Contains("stopped once its turn was over", StringComparison.Ordinal));

            Assert.False(old.IsAlive, $"the old process still runs. The node said: {said.Text}");
            Assert.True(residents.IsEmpty, $"something is running. The node said: {said.Text}");
            Assert.Contains("stopped once its turn was over, as a person asked", said.Text, StringComparison.Ordinal);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    // Review, lens 3 run A on 81b6a1a7: with the waiter keeping its first asker after a later ending replaced it, every test
    // stayed green, since each asked from one node: the later ending was done in the first asker's name, with its catalogue,
    // and reported to its node rather than to the one that asked it.
    [Fact]
    public async Task A_later_ending_from_another_project_is_reported_to_that_projects_node()
    {
        var (catalogue, _, residents, _, turn, first) = await HoldingATurnAsync();
        var second = new Said();

        try
        {
            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Because = "stuck" }, catalogue, "alpha", residents, first.Writer, Ct);
            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Because = "stuck", Restart = true }, catalogue, "alpha", residents, second.Writer, Ct);

            _ = await turn;

            await second.UntilAsync("restarted once its turn was over, as a person asked");

            Assert.DoesNotContain("once its turn was over", first.Text, StringComparison.Ordinal);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    // Review, lens 3 run A on 81b6a1a7: a waiter whose only asker's node stopped was handed on to that same stopped asker, or
    // left recorded with nobody waiting, with every test green; a stop asked afterwards was taken for one already waiting, and
    // either went nowhere or kept the node spinning.
    [Fact]
    public async Task A_waiter_whose_only_askers_node_stops_lets_go_and_a_later_stop_waits_afresh()
    {
        var (catalogue, _, residents, old, turn, said) = await HoldingATurnAsync();

        try
        {
            using var projectA = new CancellationTokenSource();   // the only asker's node loop, which then stops
            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Because = "stuck" }, catalogue, "alpha", residents, said.Writer, projectA.Token);
            await projectA.CancelAsync();

            // Long enough for the waiter to see its node stop; the turn still has two seconds to run.
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);

            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Because = "stuck" }, catalogue, "alpha", residents, said.Writer, Ct);

            Assert.DoesNotContain("asked again", said.Text, StringComparison.Ordinal);

            _ = await turn;

            await said.UntilAsync("stopped once its turn was over, as a person asked");
            await UntilAsync(() => !old.IsAlive && residents.IsEmpty);

            Assert.False(old.IsAlive, $"the old process still runs. The node said: {said.Text}");
            Assert.True(residents.IsEmpty, $"something is running. The node said: {said.Text}");
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    // A freeze waits for a turn however long it runs, so without this a stuck agent somebody froze could not be ended.
    [Fact]
    public async Task A_stop_ends_an_agent_that_a_freeze_still_waits_for_past_its_turns_time()
    {
        var (catalogue, _, residents, old, turn, said) = await HoldingATurnAsync(seconds: 60, patience: TimeSpan.FromSeconds(1));

        try
        {
            Assert.True((await turn).TimedOut);

            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Because = "frozen", Freeze = true }, catalogue, "alpha", residents, said.Writer, Ct);

            // Past the ten seconds a node gives an agent it has told to end, so one wrongly told is gone by now.
            await Task.Delay(TimeSpan.FromSeconds(13), Ct);

            Assert.True(old.IsAlive, $"the freeze ended a working agent. The node said: {said.Text}");
            Assert.DoesNotContain("stopped once its turn was over", said.Text, StringComparison.Ordinal);

            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Because = "stuck" }, catalogue, "alpha", residents, said.Writer, Ct);

            await said.UntilAsync("stopped once its turn was over, as a person asked");

            Assert.Equal(0, old.ResultsGiven);
            Assert.True(residents.IsEmpty, $"something is running. The node said: {said.Text}");
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    // Review, round 15 lens 3 on 8dcb7895: a person stops a stuck agent and freezes it so that nothing starts it again, and the
    // freeze took the stop's place and waited for a turn that never ends.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_freeze_asked_after_a_stop_or_a_restart_still_ends_a_turn_past_its_time(bool restart)
    {
        var (catalogue, _, residents, old, turn, said) = await HoldingATurnAsync(seconds: 60, patience: TimeSpan.FromSeconds(3));

        try
        {
            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Because = "stuck", Restart = restart }, catalogue, "alpha", residents, said.Writer, Ct);
            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Because = "frozen", Freeze = true }, catalogue, "alpha", residents, said.Writer, Ct);

            Assert.True((await turn).TimedOut);

            await said.UntilAsync("stopped once its turn was over, as a person asked");

            Assert.Equal(0, old.ResultsGiven);
            Assert.True(residents.IsEmpty, $"something is running. The node said: {said.Text}");
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    // Starts the agent and begins a turn, returning once the turn is under way.
    private async Task<(NodeCatalogue Catalogue, AgentIdentity Identity, ConcurrentDictionary<AgentIdentity, ResidentAgent> Residents, ResidentAgent Old, Task<TurnOutcome> Turn, Said Said)>
        HoldingATurnAsync(int seconds = 3, TimeSpan? patience = null, int exits = 0)
    {
        var (catalogue, identity, command) = Catalogued("docs", seconds, exits);
        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        var old = ResidentAgent.Start(
            AgentName.Create(Agent), InvocationCommand.Parse(command), _workspace, TimeProvider.System);
        residents[identity] = old;

        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var turn = old.TakeTurnAsync(
            "do the work",
            patience ?? TimeSpan.FromSeconds(30),
            () =>
            {
                holding.TrySetResult();
                return Task.CompletedTask;
            },
            Ct);

        await holding.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);

        return (catalogue, identity, residents, old, turn, new Said());
    }

    // Polls until the condition holds or twenty seconds pass; the assertions that follow say what was not so.
    private static async Task UntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);

        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }
    }

    private delegate Task Asking(
        NodeCatalogue catalogue, ConcurrentDictionary<AgentIdentity, ResidentAgent> residents, TextWriter output);

    // Starts the agent, begins a three-second turn, asks for both endings while it runs, and waits until the node has done
    // whatever it is going to do.
    private async Task<(ConcurrentDictionary<AgentIdentity, ResidentAgent> Residents, AgentIdentity Identity, ResidentAgent Old, Said Said)>
        DuringOneTurnAsync(Asking first, Asking second)
    {
        var (catalogue, identity, command) = Catalogued("docs");
        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        var old = ResidentAgent.Start(
            AgentName.Create(Agent), InvocationCommand.Parse(command), _workspace, TimeProvider.System);
        residents[identity] = old;
        var said = new Said();

        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var turn = old.TakeTurnAsync(
            "do the work",
            TimeSpan.FromSeconds(30),
            () =>
            {
                holding.TrySetResult();
                return Task.CompletedTask;
            },
            Ct);

        await holding.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);

        await first(catalogue, residents, said.Writer);
        await second(catalogue, residents, said.Writer);

        var finished = await turn;

        Assert.True(finished.Succeeded, finished.Describe());

        await said.UntilAsync("once its turn was over");

        // Long enough for an ending that was not dropped to have been done as well.
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);

        return (residents, identity, old, said);
    }

    private static async Task DisposeAllAsync(ConcurrentDictionary<AgentIdentity, ResidentAgent> residents)
    {
        foreach (var resident in residents.Values)
        {
            await resident.DisposeAsync();
        }
    }

    /// <summary>Answers every report at once, keeping what each said of a checkout's setup.</summary>
    private sealed class SetupsSaid : Interceptor
    {
        public ConcurrentQueue<Wire.SetupStanding> Setups { get; } = [];

        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
            TRequest request,
            ClientInterceptorContext<TRequest, TResponse> context,
            AsyncUnaryCallContinuation<TRequest, TResponse> continuation)
        {
            if (request is Wire.TurnReport { Setup: { } setup })
            {
                Setups.Enqueue(setup);
            }

            return new AsyncUnaryCall<TResponse>(
                Task.FromResult((TResponse)(object)new Wire.Empty()),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => [],
                () => { });
        }
    }

    /// <summary>What the node said, read safely while it is still writing.</summary>
    private sealed class Said
    {
        private readonly StringWriter _written = new();

        public Said() => Writer = TextWriter.Synchronized(_written);

        public TextWriter Writer { get; }

        public string Text
        {
            get
            {
                lock (Writer)
                {
                    return _written.ToString();
                }
            }
        }

        public async Task UntilAsync(string text)
        {
            for (var waited = 0; waited < 300 && !Text.Contains(text, StringComparison.Ordinal); waited++)
            {
                await Task.Delay(100, Ct);
            }

            Assert.Contains(text, Text, StringComparison.Ordinal);
        }
    }

    private (NodeCatalogue Catalogue, AgentIdentity Identity, string Command) Catalogued(string role, int seconds = 3, int exits = 0)
    {
        var stub = Path.Combine(_workspace, "stub.ps1");

        // A turn that takes three seconds unless told otherwise, so both endings are asked while the first is waiting for it.
        File.WriteAllLines(stub,
        [
            "[Console]::Out.WriteLine('{\"type\":\"system\",\"subtype\":\"init\",\"session_id\":\"s\",\"model\":\"stub\"}'); [Console]::Out.Flush()",
            "while ($null -ne ($line = [Console]::In.ReadLine())) {",
            $"  Start-Sleep -Seconds {seconds}",
            "  [Console]::Out.WriteLine('{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"ok\",\"num_turns\":1,\"total_cost_usd\":0,\"session_id\":\"s\",\"permission_denials\":[]}'); [Console]::Out.Flush()",
            "}",
            $"Start-Sleep -Seconds {exits}",
        ]);

        var command = "pwsh -NoProfile -NonInteractive -File \"" + stub + "\" --input-format stream-json";
        var identity = AgentIdentity.Mint();

        File.WriteAllText(
            Path.Combine(_workspace, LaunchConfiguration.FileName),
            $$"""
            {
              "mcpServers": {
                "parley-alpha": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "{{role}}" } }
              },
              "{{LaunchConfiguration.IdentityMember}}": "{{identity}}"
            }
            """);

        var path = Path.Combine(_workspace, "node.json");

        File.WriteAllText(
            path,
            $$"""
            {
              "agents": {
                "{{identity}}": {
                  "name": "{{role}}",
                  "command": {{System.Text.Json.JsonSerializer.Serialize(command)}},
                  "workspace": {{System.Text.Json.JsonSerializer.Serialize(_workspace)}},
                  "projects": { "alpha": {} }
                }
              }
            }
            """);

        var catalogue = NodeCatalogue.ReadFrom(path);
        Assert.True(catalogue.TryResolve(role, "alpha", out var resolved, out _));

        return (catalogue, resolved, command);
    }
}
