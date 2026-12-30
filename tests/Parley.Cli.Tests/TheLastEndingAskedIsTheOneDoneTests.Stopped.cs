using System.Collections.Concurrent;
using Grpc.Core.Interceptors;
using Grpc.Net.Client;
using Parley.Configuration;
using Parley.Core;
using Parley.Headless;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>
/// That an agent the person stopped in one project is given nothing by any of them, that what was asked meanwhile is done once no
/// project says stopped, and that a stop taken back in time leaves the process as it was (SPEC.md §11.1, §14).
/// </summary>
public sealed partial class TheLastEndingAskedIsTheOneDoneTests
{
    private const string Beta = "beta";

    [Fact]
    public async Task A_start_from_one_project_is_not_made_while_another_says_stopped_and_is_made_once_none_does()
    {
        var (catalogue, identity, _) = Catalogued("docs", seconds: 0);
        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        var said = new Said();
        var told = new SetupsSaid();
        using var channel = GrpcChannel.ForAddress("http://127.0.0.1:1");
        var reporter = new TurnReporter(new Wire.Nodes.NodesClient(channel.Intercept(told)), "alpha", TextWriter.Null);

        try
        {
            NodeCommand.TakeStopped(Named(identity), catalogue, "alpha", residents);
            NodeCommand.TakeStopped(Named(identity), catalogue, Beta, residents);
            await NodeCommand.StartAsync(StartOf(identity), catalogue, "alpha", residents, said.Writer, Ct, reporter);

            Assert.Empty(residents);
            Assert.Contains("not started, because the person stopped it in alpha", said.Text, StringComparison.Ordinal);

            // Its broker would otherwise wait for a start that is not coming.
            Assert.True(Assert.Single(told.Setups) is { Starting: false, Kept: true });

            // One of the two lets go, and the other still says stopped.
            NodeCommand.TakeStopped(new Wire.StoppedAgents(), catalogue, "alpha", residents);
            await Task.Delay(TimeSpan.FromSeconds(4), Ct);
            Assert.Empty(residents);

            NodeCommand.TakeStopped(null, catalogue, Beta, residents);
            await UntilAsync(() => residents.TryGetValue(identity, out var now) && now.ResultsGiven == 1);

            Assert.Equal(1, Assert.Single(residents).Value.ResultsGiven);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    [Fact]
    public async Task One_stopped_in_another_project_while_it_is_being_launched_does_not_go_on_running()
    {
        // The word comes after the look for a stop, and that project's broker had seen no process to ask an ending of.
        var (catalogue, identity, _) = Catalogued("docs", seconds: 0);
        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        using var output = new Interrupting("started (", () => NodeCommand.TakeStopped(Named(identity), catalogue, Beta, residents));

        try
        {
            await NodeCommand.StartAsync(StartOf(identity), catalogue, "alpha", residents, output, Ct);
            await UntilAsync(() => residents.IsEmpty);

            Assert.True(residents.IsEmpty, $"it runs though it is stopped. The node said: {output}");
            Assert.Contains("because the person stopped it in beta meanwhile", output.ToString(), StringComparison.Ordinal);

            // What asked for it is kept, as what is declined before a launch is.
            NodeCommand.TakeStopped(null, catalogue, Beta, residents);
            await UntilAsync(() => residents.TryGetValue(identity, out var now) && now.ResultsGiven == 1);
            Assert.Equal(1, Assert.Single(residents).Value.ResultsGiven);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    /// <summary>Has something happen the first time a line is said.</summary>
    private sealed class Interrupting(string at, Action happens) : StringWriter(System.Globalization.CultureInfo.InvariantCulture)
    {
        private bool _happened;

        public override Task WriteLineAsync(string? value)
        {
            if (!_happened && value?.Contains(at, StringComparison.Ordinal) == true)
            {
                _happened = true;
                happens();
            }

            return base.WriteLineAsync(value);
        }
    }

    [Fact]
    public async Task A_start_kept_while_it_was_stopped_is_not_made_beside_a_session_somebody_opened_since()
    {
        // Two models in one checkout (SPEC.md §11.7; review, lens 2 run 2 on ff24de61).
        var (catalogue, identity, _) = Catalogued("docs", seconds: 0);
        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        var said = new Said();
        var start = StartOf(identity);

        try
        {
            NodeCommand.TakeStopped(Named(identity), catalogue, Beta, residents);
            await NodeCommand.StartAsync(start, catalogue, "alpha", residents, said.Writer, Ct);

            Assert.True(NodeCommand.ForgetDeclined(new Wire.ForgetWaiting { Agent = start.Agent, StartOnly = true }, catalogue, "alpha", residents));

            NodeCommand.TakeStopped(null, catalogue, Beta, residents);
            await Task.Delay(TimeSpan.FromSeconds(4), Ct);
            Assert.Empty(residents);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    [Theory]
    [InlineData(false, 1)] // it waits like any start, and is not made
    [InlineData(true, 0)] // the person's own start came first, and itself waits: nothing else does
    public async Task A_start_kept_while_it_was_stopped_passes_no_queue_for_memory(bool personFirst, int waits)
    {
        // It came up two seconds after the person was told that the agent waits (review, lens 1 run 1 on ff24de61).
        var (catalogue, identity, _) = Catalogued("docs", seconds: 0);
        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        var said = new Said();
        var gate = MemoryGate.For(residents);
        gate.Read = static () => new MachineMemory(1L << 30, 64L << 30);

        try
        {
            NodeCommand.TakeStopped(Named(identity), catalogue, Beta, residents);
            await NodeCommand.StartAsync(StartOf(identity), catalogue, "alpha", residents, said.Writer, Ct);
            NodeCommand.TakeStopped(null, catalogue, Beta, residents);

            if (personFirst)
            {
                NodeCommand.ReplaceDeclined(StartOf(identity), catalogue, "alpha", residents);
            }

            await Task.Delay(TimeSpan.FromSeconds(4), Ct);

            Assert.Empty(residents);
            Assert.Equal(waits, gate.Waiting.Count);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    [Fact]
    public async Task What_was_asked_before_the_person_stopped_it_again_is_not_made_when_that_stop_ends()
    {
        var (catalogue, identity, _) = Catalogued("docs", seconds: 0);
        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        var said = new Said();

        try
        {
            NodeCommand.TakeStopped(Named(identity), catalogue, Beta, residents);
            await NodeCommand.StartAsync(StartOf(identity), catalogue, "alpha", residents, said.Writer, Ct);

            // Started and stopped again within the moment a declined start waits.
            NodeCommand.TakeStopped(null, catalogue, Beta, residents);
            NodeCommand.TakeStopped(Named(identity), catalogue, Beta, residents);
            NodeCommand.TakeStopped(null, catalogue, Beta, residents);
            await Task.Delay(TimeSpan.FromSeconds(4), Ct);

            Assert.Empty(residents);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    [Fact]
    public async Task The_persons_own_start_takes_the_place_of_the_one_that_was_declined()
    {
        var (catalogue, identity, _) = Catalogued("docs", seconds: 0);
        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        var said = new Said();

        try
        {
            NodeCommand.TakeStopped(Named(identity), catalogue, Beta, residents);
            await NodeCommand.StartAsync(StartOf(identity), catalogue, "alpha", residents, said.Writer, Ct);
            NodeCommand.TakeStopped(null, catalogue, Beta, residents);
            await NodeCommand.StartAsync(StartOf(identity), catalogue, Beta, residents, said.Writer, Ct);

            await UntilAsync(() => residents.TryGetValue(identity, out var now) && now.ResultsGiven > 0);
            await Task.Delay(TimeSpan.FromSeconds(4), Ct);

            // One turn, and not a second one bought by the start that was declined.
            Assert.Equal(1, Assert.Single(residents).Value.ResultsGiven);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    [Fact]
    public async Task The_word_of_a_project_the_agent_was_taken_out_of_stops_nothing()
    {
        var (catalogue, identity, _) = Catalogued("docs", seconds: 0);
        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        var said = new Said();

        try
        {
            var registry = Path.Combine(_workspace, "node.json");
            NodeCommand.TakeStopped(Named(identity), catalogue, Beta, residents);

            // In alpha alone from here on, so nobody can start it in beta to lift this.
            var entry = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(registry, Ct))!;
            Assert.True(entry["agents"]![identity.ToString()]!["projects"]!.AsObject().Remove(Beta));
            await File.WriteAllTextAsync(registry, entry.ToJsonString(), Ct);

            // Set up as enrolment leaves a checkout, which a start that knows the registry looks for.
            await File.WriteAllTextAsync(
                Path.Combine(_workspace, LaunchConfiguration.FileName),
                $$"""{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "{{LaunchConfiguration.IdentityMember}}": "{{identity}}" }""",
                Ct);

            await NodeCommand.StartAsync(StartOf(identity), catalogue, "alpha", residents, said.Writer, Ct, catalogueFile: registry);

            await UntilAsync(() => residents.TryGetValue(identity, out var now) && now.ResultsGiven == 1);
            Assert.True(residents.TryGetValue(identity, out var started), said.Text);
            Assert.Equal(1, started.ResultsGiven);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    [Fact]
    public async Task A_running_agent_is_given_no_turn_from_one_project_while_another_says_stopped()
    {
        var (catalogue, identity, residents, old, turn, said) = await HoldingATurnAsync(seconds: 1);

        try
        {
            NodeCommand.TakeStopped(Named(identity), catalogue, Beta, residents);
            await NodeCommand.TurnAsync(
                new Wire.GiveTurn { Agent = Agent, Identity = identity.ToString(), Because = "mail" }, catalogue, "alpha", residents, said.Writer, Ct);

            _ = await turn;
            await Task.Delay(TimeSpan.FromSeconds(3), Ct);
            Assert.Equal(1, old.ResultsGiven);
            Assert.Contains("given no turn, because the person stopped it in beta", said.Text, StringComparison.Ordinal);

            NodeCommand.TakeStopped(null, catalogue, Beta, residents);
            await UntilAsync(() => old.ResultsGiven == 2);
            Assert.Equal(2, old.ResultsGiven);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    [Fact]
    public async Task A_restart_in_one_project_starts_nothing_again_once_another_says_stopped()
    {
        var (catalogue, identity, residents, old, turn, said) = await HoldingATurnAsync();

        try
        {
            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked", Restart = true },
                catalogue, "alpha", residents, said.Writer, Ct);

            // After the restart was asked, and before the process it ends has gone.
            NodeCommand.TakeStopped(Named(identity), catalogue, Beta, residents);

            _ = await turn;
            await UntilAsync(() => !old.IsAlive && residents.IsEmpty);
            await Task.Delay(TimeSpan.FromSeconds(2), Ct);

            Assert.False(old.IsAlive);
            Assert.True(residents.IsEmpty, $"something was started. The node said: {said.Text}");
            Assert.Contains("not started again, because the person stopped it in beta", said.Text, StringComparison.Ordinal);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    [Fact]
    public async Task A_restart_asked_in_one_project_while_another_says_stopped_is_refused()
    {
        var (catalogue, identity, residents, old, turn, said) = await HoldingATurnAsync(seconds: 1);

        try
        {
            NodeCommand.TakeStopped(Named(identity), catalogue, Beta, residents);
            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked", Restart = true },
                catalogue, "alpha", residents, said.Writer, Ct);

            _ = await turn;
            await Task.Delay(TimeSpan.FromSeconds(2), Ct);

            Assert.True(old.IsAlive, said.Text);
            Assert.Contains("not restarted, because the person stopped it in beta", said.Text, StringComparison.Ordinal);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_stop_taken_back_while_the_turn_runs_leaves_the_agent_as_it_was(bool startedMeanwhile)
    {
        var (catalogue, identity, residents, old, turn, said) = await HoldingATurnAsync();

        try
        {
            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked" }, catalogue, "alpha", residents, said.Writer, Ct);

            if (startedMeanwhile)
            {
                await NodeCommand.StartAsync(StartOf(identity), catalogue, "alpha", residents, said.Writer, Ct);
            }

            await NodeCommand.CarryOnAsync(CarryOnOf(identity), catalogue, "alpha", residents, said.Writer, Ct);

            Assert.True((await turn).Succeeded, "its turn was cut short");
            await Task.Delay(TimeSpan.FromSeconds(6), Ct);

            Assert.True(old.IsAlive, $"it was stopped all the same. The node said: {said.Text}");
            Assert.Same(old, Assert.Single(residents).Value);
            Assert.Equal(startedMeanwhile ? 2 : 1, old.ResultsGiven);

            // The waiter went with the stop that was taken back, so a later stop has one of its own.
            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked" }, catalogue, "alpha", residents, said.Writer, Ct);
            await UntilAsync(() => !old.IsAlive && residents.IsEmpty);
            Assert.False(old.IsAlive);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Carrying_on_takes_back_no_ending_but_a_stop_that_still_waits(bool now, bool restart)
    {
        var (catalogue, identity, residents, old, turn, said) = await HoldingATurnAsync(patience: TimeSpan.FromSeconds(60));

        try
        {
            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Agent, Identity = identity.ToString(), Because = "asked", Now = now, Restart = restart },
                catalogue, "alpha", residents, said.Writer, Ct);
            await NodeCommand.CarryOnAsync(CarryOnOf(identity), catalogue, "alpha", residents, said.Writer, Ct);

            _ = await turn;
            await UntilAsync(() => !old.IsAlive && residents.IsEmpty == !restart);

            Assert.False(old.IsAlive, $"it was not ended. The node said: {said.Text}");
            Assert.Equal(!restart, residents.IsEmpty);
        }
        finally
        {
            await DisposeAllAsync(residents);
        }
    }

    private static Wire.StoppedAgents Named(AgentIdentity identity) =>
        new() { Agents = { new Wire.StoppedAgent { Agent = Agent, Identity = identity.ToString() } } };

    private static Wire.StartAgent StartOf(AgentIdentity identity) =>
        new() { Agent = Agent, Identity = identity.ToString(), Because = "asked" };

    private static Wire.CarryOn CarryOnOf(AgentIdentity identity) => new() { Agent = Agent, Identity = identity.ToString() };
}
