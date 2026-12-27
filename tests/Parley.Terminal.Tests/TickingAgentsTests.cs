using Parley.Configuration;
using Parley.Client.Views;
using Parley.Core;
using Terminal.Gui.Input;

using Xunit;

namespace Parley.Terminal.Tests;

/// <summary>
/// That Space ticks agents and Enter is then about the ticked ones: the same acts, numbers and words as the web console's bar
/// (SPEC.md §14, feature 079). Every case presses the keys and reads the screen, the node or the broker.
/// </summary>
[Integration]
public sealed class TickingAgentsTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Space_ticks_the_row_and_takes_the_tick_off_and_the_line_says_how_many_and_what_Enter_does()
    {
        await using var seated = await Seated.OpenAsync(Ct);
        await OnAgentsAsync(seated);

        Assert.Contains("  [ ] orders@test", Drawn.Rows(seated.Shell.Agents.List));

        // A person is no agent, so their row has no box and the key does nothing there.
        var me = seated.Shell.Held!.Seat.Name.Value;
        Assert.Contains("  " + me, Drawn.Rows(seated.Shell.Agents.List).Select(row => row.TrimEnd()));
        seated.Session.Row(seated.Shell.Agents.List, me);
        seated.Session.Press(Key.Space);
        Assert.Empty(seated.Shell.Agents.Ticked);

        seated.Session.Row(seated.Shell.Agents.List, "orders@test");
        Assert.Contains(seated.Shell.Actions(), action => action.Label == Shell.TickTitle);
        seated.Session.Press(Key.Space);

        Assert.Contains("  [x] orders@test", seated.Session.Text(), StringComparison.Ordinal);
        Assert.Contains("1 ticked. Start, stop or restart it: Enter", seated.Session.Text(), StringComparison.Ordinal);
        Assert.Contains(seated.Shell.Actions(), action => action.Label == Shell.UntickTitle);

        // The cursor stays on the row, so the key takes its own tick off.
        seated.Session.Row(seated.Shell.Agents.List, "billing@test");
        seated.Session.Press(Key.Space);
        Assert.Contains("2 ticked. Start, stop or restart them: Enter", seated.Session.Text(), StringComparison.Ordinal);
        seated.Session.Press(Key.Space);
        Assert.Contains("  [ ] billing@test", seated.Session.Text(), StringComparison.Ordinal);
        Assert.Equal(["orders@test"], seated.Shell.Agents.Ticked.Select(agent => agent.Name.Value));
    }

    [Fact]
    public async Task Enter_offers_each_act_with_how_many_it_reaches_and_leaves_out_one_that_reaches_none()
    {
        await using var seated = await Seated.OpenAsync(Ct);
        await using var node = await JoinedNode.JoinAsync(seated.Address, Ct);
        using var orders = await node.RunsAsync("orders@test", Ct);
        Assert.True((await seated.Operators.StopAsync(Seated.Billing, "a test", cancellationToken: Ct)).Changed);
        await OnAgentsAsync(seated);
        Tick(seated, "orders@test", "billing@test");

        // The cursor is on the last ticked row, and what opens is about both.
        Assert.Equal(
            ["Start 1", "Stop 1", "Restart 1", "Add to a project", "Start a conversation", "Tick the stopped agent", "Clear the ticks"],
            Open(seated, "2 ticked agents"));

        await ChooseAsync(seated, "2 ticked agents", "Clear the ticks");
        Assert.Empty(seated.Shell.Agents.Ticked);

        Tick(seated, "billing@test");
        Assert.Equal(
            ["Start 1", "Add to a project", "Start a conversation", "Tick every agent", "Tick the stopped agent", "Clear the ticks"],
            Open(seated, "1 ticked agent"));
        await ChooseAsync(seated, "1 ticked agent", "Tick every agent");
        Assert.Equal(["billing@test", "orders@test"], seated.Shell.Agents.Ticked.Select(agent => agent.Name.Value).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Stopping_the_ticked_agents_names_whom_it_reaches_and_whom_it_leaves_and_stops_them_all()
    {
        await using var seated = await Seated.OpenAsync(Ct, width: 100, height: 30);
        await using var node = await JoinedNode.JoinAsync(seated.Address, Ct);
        await node.WorksUnattachedAsync("orders@test", Ct);
        Assert.True((await seated.Operators.StopAsync(Seated.Billing, "a test", cancellationToken: Ct)).Changed);
        await OnAgentsAsync(seated);
        Tick(seated, "orders@test", "billing@test");

        Open(seated, "2 ticked agents");
        await ChooseAsync(seated, "2 ticked agents", "Stop 1");

        var drawn = seated.Session.Text();

        Assert.Contains("It stays stopped until you choose Start, even after an update.", drawn, StringComparison.Ordinal);
        Assert.Contains("Messages are kept for it.", drawn, StringComparison.Ordinal);
        Assert.Contains("orders  working for ", drawn, StringComparison.Ordinal);
        Assert.Contains("Left alone: billing is stopped already.", drawn, StringComparison.Ordinal);

        ((ActQuestion)seated.Session.Find("Stop orders")).Choices.SelectedItem = 1;
        await seated.Session.PressThenSettleAsync(Key.Enter, () => seated.Shell.Settled);

        Assert.Equal(Parley.Transport.NodeCommand.CommandOneofCase.Stop, (await node.NextAsync(Patience, Ct)).CommandCase);
        Assert.All(await seated.Operators.RegistryAsync(Ct), agent => Assert.True(agent.Stopped || agent.Name.Role == PersonSeat.Role || agent.Facilitator));
        Assert.Equal("orders stops when its turn ends. billing is stopped already.", seated.Shell.Said);

        // Done, so nobody is ticked any more.
        Assert.Empty(seated.Shell.Agents.Ticked);
    }

    [Fact]
    public async Task Starting_the_ticked_agents_asks_nothing_and_ends_each_stop()
    {
        await using var seated = await Seated.OpenAsync(Ct);
        await using var node = await JoinedNode.JoinAsync(seated.Address, Ct);

        foreach (var agent in new[] { Seated.Orders, Seated.Billing })
        {
            Assert.True((await seated.Operators.StopAsync(agent, "a test", cancellationToken: Ct)).Changed);
        }

        await OnAgentsAsync(seated);
        Assert.StartsWith("2 agents are stopped.", seated.Shell.Shown[0], StringComparison.Ordinal);

        // From one of them, every stopped one is ticked at once.
        seated.Session.Row(seated.Shell.Agents.List, "orders@test");
        Open(seated, Seated.MenuOf(Seated.Orders));
        await ChooseAsync(seated, Seated.MenuOf(Seated.Orders), "Tick the 2 stopped agents");
        Open(seated, "2 ticked agents");
        await ChooseAsync(seated, "2 ticked agents", "Start 2");

        Assert.Equal("Started billing and orders.", seated.Shell.Said);
        Assert.DoesNotContain(await seated.Operators.RegistryAsync(Ct), agent => agent.Stopped);
        Assert.Equal(Parley.Transport.NodeCommand.CommandOneofCase.Start, (await node.NextAsync(Patience, Ct)).CommandCase);
        Assert.Equal(Parley.Transport.NodeCommand.CommandOneofCase.Start, (await node.NextAsync(Patience, Ct)).CommandCase);
    }

    [Fact]
    public async Task Ticks_are_for_the_project_shown_and_stay_while_its_agents_are_read_again()
    {
        await using var seated = await Seated.OpenAsync(Ct, withBeta: true);
        await OnAgentsAsync(seated);
        Tick(seated, "orders@test");

        await seated.Shell.GoAsync(ViewPlace.Into(Walking.Alpha));
        await seated.Shell.Settled;
        Assert.Single(seated.Shell.Agents.Ticked);

        await seated.Shell.RefreshAsync(Ct);
        seated.Shell.Agents.Show([Row("orders@test")], NodeCatalogue.Empty, null, "beta");
        Assert.Empty(seated.Shell.Agents.Ticked);
    }

    [Fact]
    public async Task An_agent_that_never_ran_and_one_that_is_retired_are_left_alone_with_the_reason()
    {
        using var machine = Catalogued.Offering("inventory");
        await using var seated = await Seated.OpenAsync(Ct);
        await OnAgentsAsync(seated);
        seated.Shell.Agents.Show([Row("orders@test") with { Status = AgentStatus.Retired }], machine.Catalogue, null, "alpha");

        Assert.Equal(["inventory", "orders"], seated.Shell.Agents.Tickable.Select(agent => agent.Name.Role).Order(StringComparer.Ordinal));
        Assert.All(
            seated.Shell.Agents.Tickable,
            agent => Assert.All(Enum.GetValues<AgentAct>(), act => Assert.False(AgentActs.Reaches(act, agent), $"{act} {agent.Name}")));
        Assert.Contains(AgentActs.Plan(AgentAct.Start, seated.Shell.Agents.Tickable, DateTimeOffset.UtcNow).Left, one => one.Why.Contains("has never run", StringComparison.Ordinal));
        Assert.Contains(AgentActs.Plan(AgentAct.Start, seated.Shell.Agents.Tickable, DateTimeOffset.UtcNow).Left, one => one.Why == "orders is retired.");
    }

    [Fact]
    public void A_question_about_more_agents_than_fit_names_as_many_as_do_and_keeps_its_choices_on_the_screen()
    {
        using var driving = Driving.Open(80, 24);
        var now = DateTimeOffset.UtcNow;
        var agents = Enumerable.Range(0, 40)
            .Select(n => Row($"agent-{n:00}@test") with { Presence = AgentPresence.Running, Turns = new TurnStanding(true, now.AddMinutes(-n - 1), null, true, 0) })
            .Select(row => new AgentEverywhere(row.Name, [new AgentIn("alpha", row)]))
            .ToList();
        var question = new ActQuestion(AgentActs.Plan(AgentAct.Stop, agents, now), []);

        _ = Prompting.Open(driving.App, question);
        driving.App.LayoutAndDraw(true);

        var drawn = driving.Text();

        Assert.Contains("agent-39  working for 40 minutes", drawn, StringComparison.Ordinal);
        Assert.Matches(@"and \d+ more", drawn);
        Assert.Contains("[x] Let agents finish first (Alt+f)", drawn, StringComparison.Ordinal);
        Assert.Contains("Not now", drawn, StringComparison.Ordinal);
        Assert.Contains("Stop 40 when they finish", drawn, StringComparison.Ordinal);
    }

    private static AgentRecord Row(string name) =>
        new(AgentName.Create(name), "claude-code", AgentTier.Pull, null, null, null, false, AgentStatus.Active, Presence: AgentPresence.Startable);

    private static void Tick(Seated seated, params string[] rows)
    {
        foreach (var row in rows)
        {
            seated.Session.Row(seated.Shell.Agents.List, row);
            seated.Session.Press(Key.Space);
        }
    }

    /// <summary>Presses Enter and reads what the menu of this title offers.</summary>
    private static IReadOnlyList<string> Open(Seated seated, string title)
    {
        seated.Session.Enter();

        return [.. ((ChoiceDialog)seated.Session.Find(title)).Choices.Source!.ToList().Cast<object?>().Select(choice => choice?.ToString() ?? string.Empty)];
    }

    private static async Task ChooseAsync(Seated seated, string title, string entry)
    {
        var menu = (ChoiceDialog)seated.Session.Find(title);

        menu.Choices.SelectedItem = menu.Choices.Source!.ToList().Cast<object?>().Select(choice => choice?.ToString()).ToList().IndexOf(entry);
        Assert.Equal(entry, menu.Chosen);

        await seated.Session.PressThenSettleAsync(Key.Enter, () => seated.Shell.Settled);
    }

    private static async Task OnAgentsAsync(Seated seated)
    {
        await seated.Shell.RefreshAsync(Ct);
        await seated.Shell.Settled;
        await Walking.GoAsync(seated.Shell, Viewing.Project);
        seated.Focus<AgentsRegion>();
    }
}
