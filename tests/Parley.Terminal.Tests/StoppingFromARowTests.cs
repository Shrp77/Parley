using Parley.Client.Views;
using Terminal.Gui.Input;
using Terminal.Gui.Views;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Terminal.Tests;

/// <summary>
/// That stopping, restarting and killing an agent from its row are each described first, do nothing until the second
/// choice is taken, and then ask the agent's node for exactly that (SPEC.md §10.2 <c>stop</c>, <c>restart</c>,
/// <c>kill</c>; §11.1).
/// </summary>
/// <remarks>
/// <para>
/// <b>Every case presses the keys and reads what the node was sent.</b> A node is joined to the fixture's broker for the
/// agents' machine, and the agent is attached as a process that node started (or, for a kill, as one a node that is gone
/// left running), so what the choice asks for arrives as a command and is read there.
/// </para>
/// <para>
/// <b>"Nothing was asked" is held by what arrives next, not by waiting.</b> After the choice that changes nothing, the
/// node is asked to start the fixture's other agent; commands arrive in the order the broker sent them, so that start being
/// the first one read says no stop or kill went before it.
/// </para>
/// </remarks>
[Integration]
public sealed class StoppingFromARowTests
{
    private const string KeepItRunning = "Keep it running";
    private const string NotNow = "Not now";
    private const long ProcessId = 4242;

    private static readonly string Menu = Seated.MenuOf(Seated.Orders);
    private static readonly string Kill = "Kill process of " + Seated.Orders.Value;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Stop", "Stop it", "idle, stops at once")]
    [InlineData("Restart", "Restart it", "idle, restarts at once")]
    public async Task Stopping_is_described_and_not_now_asks_its_node_for_nothing(string act, string go, string says)
    {
        await using var seated = await Seated.OpenAsync(Ct);
        await using var node = await JoinedNode.JoinAsync(seated.Address, Ct);
        using var agent = await node.RunsAsync(Seated.Orders.Value, Ct);

        await OnAgentsAsync(seated);

        var offered = Open(seated, Seated.Orders.Value);

        Assert.Contains("Stop", offered);
        Assert.Contains("Restart", offered);
        Assert.DoesNotContain("Start", offered);
        Assert.DoesNotContain(Kill, offered);

        await ChooseAsync(seated, offered, act);

        var asking = (ActQuestion)seated.Session.Find(act + " orders");

        Assert.Equal([NotNow, go], Choices(asking.Choices));
        Assert.Contains($"{Menu}  {says}", seated.Session.Text(), StringComparison.Ordinal);

        // Nobody is at work, so there is nobody to wait for.
        Assert.DoesNotContain("Let agents finish first", seated.Session.Text(), StringComparison.Ordinal);

        // The first choice is the one the cursor opens on, and it is the one that does nothing.
        Assert.Equal(0, asking.Choices.SelectedItem);

        await seated.Session.PressThenSettleAsync(Key.Enter, () => seated.Shell.Settled);

        Assert.False(seated.Session.Has(act + " orders"), "the question stayed open");
        await AssertNothingWasAskedAsync(seated, node);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Choosing_the_stop_asks_its_node_to_stop_it_and_to_start_it_again_only_for_a_restart(bool restart)
    {
        await using var seated = await Seated.OpenAsync(Ct);
        await using var node = await JoinedNode.JoinAsync(seated.Address, Ct);
        using var agent = await node.RunsAsync(Seated.Orders.Value, Ct);
        var act = restart ? "Restart" : "Stop";

        await OnAgentsAsync(seated);
        await ChooseAsync(seated, Open(seated, Seated.Orders.Value), act);
        await GoAsync(seated, act + " orders");

        var command = await node.NextAsync(Patience, Ct);

        Assert.Equal(Wire.NodeCommand.CommandOneofCase.Stop, command.CommandCase);
        Assert.Equal(Seated.Orders.Value, command.Stop.Agent);
        Assert.Equal(restart, command.Stop.Restart);
        Assert.Equal(restart ? "Restarted orders." : "Stopped orders.", seated.Shell.Said);
        Assert.Equal(!restart, await StoppedAsync(seated.Operators));
    }

    // Nothing of it runs, and a stop takes its start back (SPEC.md §10.2).
    [Fact]
    public async Task One_whose_start_waits_for_memory_offers_stop_and_says_that_it_takes_the_start_back()
    {
        await using var seated = await Seated.OpenAsync(Ct);
        await using var node = await JoinedNode.JoinAsync(seated.Address, Ct);
        await node.WaitsForMemoryAsync(Seated.Orders.Value, Ct);

        await OnAgentsAsync(seated);

        var offered = Open(seated, Seated.Orders.Value, running: false);

        Assert.DoesNotContain("Restart", offered);
        Assert.DoesNotContain("Start", offered);
        Assert.Contains(MemoryHolds.Act, offered);
        await ChooseAsync(seated, offered, "Stop");
        Assert.Contains("waits for memory; its start is taken back", seated.Session.Text(), StringComparison.Ordinal);
        await GoAsync(seated, "Stop orders");

        Assert.Equal(Wire.NodeCommand.CommandOneofCase.ForgetWaiting, (await node.NextAsync(Patience, Ct)).CommandCase);
    }

    // The words are MemoryWords', held by the client's own tests. This holds that the row opens them, for the agent's own computer.
    [Fact]
    public async Task A_row_opens_how_the_memory_of_its_computer_stands()
    {
        await using var seated = await Seated.OpenAsync(Ct);

        await OnAgentsAsync(seated);
        await ChooseAsync(seated, Open(seated, Seated.Orders.Value, running: false), MemoryHolds.See);

        _ = seated.Session.Find($"Memory on {Seated.Orders.Machine}");
        Assert.Contains($"{Seated.Orders.Machine} is not connected", seated.Session.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_a_computer_measured_of_a_kind_of_work_is_forgotten_from_there()
    {
        await using var seated = await Seated.OpenAsync(Ct);
        await using var node = await JoinedNode.JoinAsync(seated.Address, Ct);
        var report = new Wire.MemoryReport
        {
            AtUtc = DateTimeOffset.UtcNow.ToString("O"), Count = Wire.MemoryCount.Promised, LimitBytes = 64L << 30, LeftBytes = 40L << 30,
            RamBytes = 64L << 30, AvailableBytes = 40L << 30, HoldBelowBytes = 6L << 30, ReleaseAtBytes = 8L << 30, GuessBytes = 3L << 30, RunsNeeded = 3,
        };
        report.Kinds.Add(new Wire.MemoryKind { Kind = "go test", Repository = "billing", SetsAsideBytes = 2L << 30, Runs = 3, Known = true });

        await OnAgentsAsync(seated);
        var asks = ChooseAsync(seated, Open(seated, Seated.Orders.Value, running: false), MemoryHolds.See);
        _ = await node.AnswersMemoryAsync(report, Patience, Ct);
        await asks;

        await TakeAsync($"Memory on {Seated.Orders.Machine}", "What work usually takes");
        var forgets = TakeAsync($"What work usually takes on {Seated.Orders.Machine}", "go test in billing: 2.0 GB. Measured in its last 3 runs.");
        var asked = (await node.AnswersMemoryAsync(report: null, Patience, Ct)).ForgetMemory;
        await forgets;

        Assert.Equal(("go test", "billing"), (asked.Kind, asked.Repository));
        Assert.Contains("forgot what go test takes in billing", seated.Session.Text(), StringComparison.Ordinal);

        async Task TakeAsync(string title, string entry)
        {
            var dialog = (ChoiceDialog)seated.Session.Find(title);

            dialog.Choices.SelectedItem = Choices(dialog.Choices).ToList().IndexOf(entry);
            Assert.Equal(entry, dialog.Chosen);
            await seated.Session.PressThenSettleAsync(Key.Enter, () => seated.Shell.Settled);
        }
    }

    // Its process works on with no session attached (SPEC.md §10.2).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_at_work_is_waited_for_unless_the_person_takes_the_tick_off(bool finish)
    {
        await using var seated = await Seated.OpenAsync(Ct);
        await using var node = await JoinedNode.JoinAsync(seated.Address, Ct);
        await node.WorksUnattachedAsync(Seated.Orders.Value, Ct);

        await OnAgentsAsync(seated);
        await ChooseAsync(seated, Open(seated, Seated.Orders.Value, running: false), "Stop");

        var asking = (ActQuestion)seated.Session.Find("Stop orders");

        Assert.Contains("[x] Let agents finish first (Alt+f)", seated.Session.Text(), StringComparison.Ordinal);
        Assert.Contains("    Parley waits for orders, however long it takes.", seated.Session.Text(), StringComparison.Ordinal);
        Assert.Equal([NotNow, "Stop it when it finishes"], Choices(asking.Choices));

        if (!finish)
        {
            // The cursor goes back to the choice that does nothing: what the other one does has just changed.
            asking.Choices.SelectedItem = 1;
            seated.Session.Press(Key.F.WithAlt);

            Assert.Contains("[ ] Let agents finish first (Alt+f)", seated.Session.Text(), StringComparison.Ordinal);
            Assert.Contains("    orders is cut off after about 10 seconds.", seated.Session.Text(), StringComparison.Ordinal);
            Assert.Contains("    What it is doing is lost. What it owes stays owed.", seated.Session.Text(), StringComparison.Ordinal);
            Assert.Equal([NotNow, "Stop it now"], Choices(asking.Choices));
            Assert.Equal(0, asking.Choices.SelectedItem);
        }

        await GoAsync(seated, "Stop orders");

        var command = await node.NextAsync(Patience, Ct);

        Assert.Equal(Wire.NodeCommand.CommandOneofCase.Stop, command.CommandCase);
        Assert.Equal(!finish, command.Stop.Now);
        Assert.Equal(finish ? "orders stops when its turn ends." : "orders ends in about 10 seconds.", seated.Shell.Said);
    }

    [Fact]
    public async Task One_that_is_stopping_is_let_carry_on_or_cut_off_and_asked_nothing_else_about()
    {
        await using var seated = await Seated.OpenAsync(Ct);
        await using var node = await JoinedNode.JoinAsync(seated.Address, Ct);
        await node.WorksUnattachedAsync(Seated.Orders.Value, Ct);
        Assert.True((await seated.Operators.StopAsync(Seated.Orders, "a test", cancellationToken: Ct)).Changed);
        _ = await node.NextAsync(Patience, Ct);

        await OnAgentsAsync(seated);

        Assert.Equal(["Stopping orders when its turn ends."], seated.Shell.Shown);

        var offered = Open(seated, Seated.Orders.Value, running: false);

        Assert.Equal(Standing.Stopping, seated.Shell.Agents.SelectedStanding!.Standing);
        Assert.Equal(["Let it carry on", "Stop it now (what it is doing is lost)"], offered.Take(2));
        Assert.DoesNotContain(offered, label => label is "Start" or "Stop" or "Restart");
        Assert.Contains("It stops when its turn ends.", ((ChoiceDialog)seated.Session.Find(Menu)).Described, StringComparison.Ordinal);

        // Asked once more, with no switch: the person chose already not to wait.
        await ChooseAsync(seated, offered, "Stop it now (what it is doing is lost)");
        Assert.DoesNotContain("Let agents finish first", seated.Session.Text(), StringComparison.Ordinal);
        Assert.Contains("orders is cut off after about 10 seconds.", seated.Session.Text(), StringComparison.Ordinal);
        await GoAsync(seated, "Stop orders");
        Assert.True((await node.NextAsync(Patience, Ct)).Stop.Now);

        await ChooseAsync(seated, Open(seated, Seated.Orders.Value, running: false), "Let it carry on");
        Assert.Equal("orders carries on.", seated.Shell.Said);
        Assert.False(await StoppedAsync(seated.Operators));
    }

    [Fact]
    public async Task A_stopped_one_says_since_when_and_what_waits_and_start_ends_the_stop_in_every_project()
    {
        await using var seated = await Seated.OpenAsync(Ct, withBeta: true);
        await using var node = await JoinedNode.JoinAsync(seated.Address, Ct);

        Assert.True((await seated.Operators.StopAsync(Seated.Orders, "a test", cancellationToken: Ct)).Changed);
        Assert.True((await seated.BetaOperators.StopAsync(Seated.Orders, "a test", cancellationToken: Ct)).Changed);
        await OnAgentsAsync(seated);

        Assert.StartsWith("1 agent is stopped.", seated.Shell.Shown[0], StringComparison.Ordinal);
        Assert.EndsWith("To start it: Enter", seated.Shell.Shown[0], StringComparison.Ordinal);

        var offered = Open(seated, Seated.Orders.Value, running: false);

        Assert.Equal(Standing.Stopped, seated.Shell.Agents.SelectedStanding!.Standing);
        Assert.Equal("Start", offered[0]);
        Assert.DoesNotContain(offered, label => label is "Stop" or "Restart" || label.StartsWith("Tick", StringComparison.Ordinal));
        Assert.StartsWith("Stopped by you at ", ((ChoiceDialog)seated.Session.Find(Menu)).Described, StringComparison.Ordinal);

        await ChooseAsync(seated, offered, "Start");

        Assert.Equal(Wire.NodeCommand.CommandOneofCase.Start, (await node.NextAsync(Patience, Ct)).CommandCase);
        Assert.Equal("Started orders.", seated.Shell.Said);
        Assert.False(await StoppedAsync(seated.Operators));
        Assert.False(await StoppedAsync(seated.BetaOperators));
    }

    [Fact]
    public async Task One_stopped_in_another_project_alone_reads_as_stopped_here_too()
    {
        await using var seated = await Seated.OpenAsync(Ct, withBeta: true);
        await using var node = await JoinedNode.JoinAsync(seated.Address, Ct);

        Assert.True((await seated.BetaOperators.StopAsync(Seated.Orders, "a test", cancellationToken: Ct)).Changed);
        await OnAgentsAsync(seated);

        Assert.Equal("Start", Open(seated, Seated.Orders.Value, running: false).FirstOrDefault(label => label is "Start" or "Stop"));
        Assert.Equal(Standing.Stopped, seated.Shell.Agents.SelectedStanding!.Standing);
    }

    [Fact]
    public async Task The_question_says_where_else_the_agent_works_and_a_stop_reaches_there()
    {
        await using var seated = await Seated.OpenAsync(Ct, withBeta: true);
        await using var node = await JoinedNode.JoinAsync(seated.Address, Ct);
        using var agent = await node.RunsAsync(Seated.Orders.Value, Ct);

        await OnAgentsAsync(seated);
        await ChooseAsync(seated, Open(seated, Seated.Orders.Value), "Stop");

        Assert.Contains($"{Menu} also works in beta, and stops there too.", seated.Session.Text(), StringComparison.Ordinal);
        await GoAsync(seated, "Stop orders");

        Assert.True(await StoppedAsync(seated.Operators));
        Assert.True(await StoppedAsync(seated.BetaOperators));
    }

    [Fact]
    public async Task The_question_does_not_open_over_a_project_the_person_moved_to_while_it_was_being_read()
    {
        // The queue is held here as a slow read holds it, and the person goes to the other project meanwhile.
        await using var seated = await Seated.OpenAsync(Ct, withBeta: true);
        await using var node = await JoinedNode.JoinAsync(seated.Address, Ct);
        using var agent = await node.RunsAsync(Seated.Orders.Value, Ct);
        await OnAgentsAsync(seated);

        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        seated.Shell.Queued(_ => held.Task);

        var offered = Open(seated, Seated.Orders.Value);
        var menu = (ChoiceDialog)seated.Session.Find(Menu);

        menu.Choices.SelectedItem = offered.ToList().IndexOf("Stop");
        seated.Session.Enter();
        Assert.False(seated.Session.Has("Stop orders"), "the question opened before its read, so this test holds nothing back");

        await seated.Shell.GoAsync(ViewPlace.Into(Seated.Beta));
        held.SetResult();
        await seated.Shell.Settled;

        Assert.False(seated.Session.Has("Stop orders"), "the stop was asked about over a project the person had moved to");
        Assert.False(await StoppedAsync(seated.Operators));
    }

    [Fact]
    public async Task Killing_a_process_a_node_left_running_is_described_and_keeping_it_running_asks_for_nothing()
    {
        await using var seated = await Seated.OpenAsync(Ct);
        await using var node = await JoinedNode.JoinAsync(seated.Address, Ct);
        using var left = await node.LeftRunningAsync(Seated.Orders.Value, ProcessId, Ct);

        await OnAgentsAsync(seated);

        var offered = Open(seated, Seated.Orders.Value);

        // Ended, not stopped: nothing holds it to wait for the end of its turn.
        Assert.Equal(Standing.Left, seated.Shell.Agents.SelectedStanding!.Standing);
        Assert.Contains(Kill, offered);
        Assert.DoesNotContain(offered, label => label is "Start" or "Stop" or "Restart");

        await ChooseAsync(seated, offered, Kill);

        var describing = (ChoiceDialog)seated.Session.Find(Kill);

        Assert.Equal([KeepItRunning, Kill], Choices(describing.Choices));
        Assert.Equal(KeepItRunning, describing.Chosen);

        await seated.Session.PressThenSettleAsync(Key.Enter, () => seated.Shell.Settled);

        Assert.False(seated.Session.Has(Kill), "the description stayed open");
        await AssertNothingWasAskedAsync(seated, node);
    }

    [Fact]
    public async Task Choosing_the_kill_tells_the_node_which_process_to_end()
    {
        await using var seated = await Seated.OpenAsync(Ct);
        await using var node = await JoinedNode.JoinAsync(seated.Address, Ct);
        using var left = await node.LeftRunningAsync(Seated.Orders.Value, ProcessId, Ct);

        await OnAgentsAsync(seated);
        await ChooseAsync(seated, Open(seated, Seated.Orders.Value), Kill);

        var describing = (ChoiceDialog)seated.Session.Find(Kill);

        seated.Session.Row(describing.Choices, Kill);
        Assert.Equal(Kill, describing.Chosen);

        await seated.Session.PressThenSettleAsync(Key.Enter, () => seated.Shell.Settled);

        var command = await node.NextAsync(Patience, Ct);

        Assert.Equal(Wire.NodeCommand.CommandOneofCase.Kill, command.CommandCase);
        Assert.Equal(Seated.Orders.Value, command.Kill.Agent);
        Assert.Equal(ProcessId, command.Kill.ProcessId);
        Assert.Equal(Parley.Client.Rendering.StoppingWords.KillOutcome(Seated.Orders.Value, asked: true), seated.Shell.Said);
    }

    /// <summary>Holds that the node has been sent nothing, by asking it for something else and reading that first.</summary>
    private static async Task AssertNothingWasAskedAsync(Seated seated, JoinedNode node)
    {
        Assert.True((await seated.Operators.StartAsync(Seated.Billing, "to see what the node was sent before this", Ct)).Asked);

        var first = await node.NextAsync(Patience, Ct);

        Assert.True(
            first.CommandCase == Wire.NodeCommand.CommandOneofCase.Start,
            $"the choice that changes nothing asked the node for {first.CommandCase}");
        Assert.Equal(Seated.Billing.Value, first.Start.Agent);
    }

    /// <summary>Reads the registry again, now that an agent is attached, and puts the cursor in the agents pane.</summary>
    private static async Task OnAgentsAsync(Seated seated)
    {
        await seated.Shell.RefreshAsync(Ct);
        await seated.Shell.Settled;
        await Walking.GoAsync(seated.Shell, Viewing.Project);
        seated.Focus<AgentsRegion>();
    }

    /// <summary>Puts the cursor on a row, presses Enter, and reads what the menu offers.</summary>
    private static IReadOnlyList<string> Open(Seated seated, string row, bool running = true)
    {
        seated.Session.Row(seated.Shell.Agents.List, row);

        Assert.True(seated.Shell.Agents.SelectedStanding!.Running == running, "the fixture's agent does not read as the test needs");

        seated.Session.Enter();

        return Choices(((ChoiceDialog)seated.Session.Find(Menu)).Choices);
    }

    /// <summary>Presses Enter on one entry of the open row menu, by its whole label, and waits for what that starts.</summary>
    private static async Task ChooseAsync(Seated seated, IReadOnlyList<string> offered, string entry)
    {
        var menu = (ChoiceDialog)seated.Session.Find(Menu);

        menu.Choices.SelectedItem = offered.ToList().IndexOf(entry);
        Assert.Equal(entry, menu.Chosen);

        await seated.Session.PressThenSettleAsync(Key.Enter, () => seated.Shell.Settled);
    }

    /// <summary>Takes the second choice of the question that is open.</summary>
    private static async Task GoAsync(Seated seated, string title)
    {
        ((ActQuestion)seated.Session.Find(title)).Choices.SelectedItem = 1;

        await seated.Session.PressThenSettleAsync(Key.Enter, () => seated.Shell.Settled);
    }

    private static async Task<bool> StoppedAsync(Parley.Client.BrokerClient project) =>
        (await project.RegistryAsync(Ct)).Single(agent => agent.Name == Seated.Orders).Stopped;

    private static IReadOnlyList<string> Choices(ListView choices) =>
        [.. choices.Source!.ToList().Cast<object?>().Select(choice => choice?.ToString() ?? string.Empty)];
}
