using Parley.Client.Rendering;
using Parley.Client.Views;
using Parley.Core;
using Xunit;

namespace Parley.Client.Tests.Views;

/// <summary>Whom a start, a stop and a restart reach, and the words every surface says it in (feature 079, D7).</summary>
/// <remarks>The scene is the approved boards': who is ticked on 412-1, and what each picture says of them.</remarks>
[Unit]
public sealed class AgentActsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 14, 31, 10, TimeSpan.Zero);

    private static AgentRecord Row(
        string name,
        AgentPresence presence = AgentPresence.Startable,
        int? works = null,
        int tasks = 0,
        bool stopped = false,
        bool outside = false,
        bool left = false,
        bool moving = false,
        AgentStatus status = AgentStatus.Active,
        int messages = 0) =>
        new(AgentName.Create(name), "claude-code", AgentTier.Full, null, null, null, true, status,
            Presence: presence,
            Turns: new TurnStanding(true, works is { } minutes ? Now.AddMinutes(-minutes) : null, null, true, 0, tasks),
            HeldUtc: stopped ? Now.AddMinutes(-2) : null,
            HeldFor: stopped ? HoldReason.Person : null,
            OpenOutside: outside || left,
            Unsupervised: left,
            Move: moving ? new AgentMove(Now, "C:/src/a", MoveStep.Stopping) : null)
        {
            MessagesWaiting = messages,
        };

    private static AgentRecord Orders => Row("orders@workstation", AgentPresence.Running, works: 12, tasks: 1);

    private static AgentRecord Billing => Row("billing@workstation", AgentPresence.Running, works: 3);

    private static AgentRecord Shipping => Row("shipping@workstation", AgentPresence.Running);

    private static AgentRecord Inventory => Row("inventory@workstation", AgentPresence.Running, outside: true);

    private static AgentRecord Returns => Row("returns@workstation", stopped: true);

    private static IReadOnlyList<AgentEverywhere> Of(params AgentRecord[] rows) =>
        AgentEverywhere.Of(rows.Select(row => new AgentIn("storefront", row)));

    private static ActPlan Plan(AgentAct act, params AgentRecord[] rows) => AgentActs.Plan(act, Of(rows), Now);

    private static string Why(AgentAct act, AgentRecord row) => Assert.Single(Plan(act, row).Left).Why;

    [Fact]
    public void Each_button_counts_the_ticked_agents_it_reaches_as_the_first_board_has_it()
    {
        var ticked = Of(Orders, Billing, Shipping, Inventory, Returns);

        Assert.Equal(
            [1, 4, 3],
            new[] { AgentAct.Start, AgentAct.Stop, AgentAct.Restart }.Select(act => ticked.Count(agent => AgentActs.Reaches(act, agent))));
    }

    [Fact]
    public void Stopping_says_what_happens_to_each_and_who_is_left_alone()
    {
        var plan = Plan(AgentAct.Stop, Returns, Inventory, Shipping, Billing, Orders);

        Assert.Equal("Stop 4 agents?", plan.Title);
        Assert.Equal("They stay stopped until you press Start, even after an update. Messages are kept for them.", plan.Lead());
        Assert.Equal(
            [
                ("orders", ActMark.Working, "Working for 12 minutes · 1 background task, which ends with it"),
                ("billing", ActMark.Working, "Working for 3 minutes"),
                ("shipping", ActMark.Idle, "Idle. Stops at once."),
                ("inventory", ActMark.Editor, "Open in an editor. That goes on. Nothing starts it once you close it."),
            ],
            plan.Who.Select(on => (on.Agent.Name.Role, on.Mark, on.Says)));
        Assert.Equal(["returns is stopped already."], plan.Left.Select(one => one.Why));
        Assert.Equal("Parley waits for orders and billing, however long it takes.", plan.Waits);
        Assert.Equal("orders and billing are cut off after about 10 seconds.", plan.Cuts);
        Assert.Equal("What they are doing is lost. What they owe stays owed.", plan.Loses);
        Assert.Equal(("Stop 4", "Stop 4 now"), (plan.Button(now: false), plan.Button(now: true)));
    }

    [Fact]
    public void The_terminals_line_for_each_is_the_fourth_boards()
    {
        Assert.Equal(
            [
                "working for 12 minutes, 1 background task, ends with it",
                "working for 3 minutes",
                "idle, stops at once",
                "open in an editor, which goes on; nothing starts it after",
            ],
            Plan(AgentAct.Stop, Orders, Billing, Shipping, Inventory).Who.Select(on => on.Short));
    }

    [Fact]
    public void Restarting_leaves_a_stopped_one_to_start_and_one_open_in_an_editor_alone()
    {
        var plan = Plan(AgentAct.Restart, Orders, Billing, Shipping, Inventory, Returns);

        Assert.Equal("Restart 3 agents?", plan.Title);
        Assert.Equal("Each one stops and starts again fresh.", plan.Lead());
        Assert.Equal("Idle. Restarts at once.", plan.Who[2].Says);
        Assert.Equal(
            ["inventory is open in an editor, so Parley cannot restart it.", "returns is stopped. Press Start for it."],
            plan.Left.Select(one => one.Why));
        Assert.Equal("Each one restarts when its own turn ends, however long that takes.", plan.Waits);
    }

    [Fact]
    public void Starting_reaches_every_ticked_agent_that_is_not_running_with_work_waiting_or_not()
    {
        var plan = Plan(AgentAct.Start, Returns, Row("dispatch@workstation"), Orders, Shipping, Inventory);

        Assert.Equal(["dispatch", "returns"], plan.Who.Select(on => on.Agent.Name.Role));
        Assert.Equal(
            ["inventory is open in an editor.", "orders is running already.", "shipping is running already."],
            plan.Left.Select(one => one.Why));
    }

    [Fact]
    public void Starting_says_what_each_was_and_what_the_start_does()
    {
        var plan = Plan(AgentAct.Start, Returns, Row("packing@workstation"), Row("inventory@workstation", AgentPresence.Running, stopped: true, outside: true));

        Assert.Equal(
            ["Not running. Starts now.", "Stopped. Starts now.", "Open in an editor. It is no longer stopped once you close it."],
            plan.Who.Select(on => on.Says));
    }

    [Fact]
    public void Starting_one_stopped_in_an_editor_reaches_it_because_nothing_else_ends_its_stop()
    {
        Assert.Single(Plan(AgentAct.Start, Inventory with { HeldUtc = Now, HeldFor = HoldReason.Person }).Who);
    }

    [Theory]
    [InlineData(AgentAct.Start, "shipping: its computer, office, is not connected. Start it there.")]
    [InlineData(AgentAct.Stop, "shipping: its computer, office, is not connected. Stop it there.")]
    [InlineData(AgentAct.Restart, "shipping: its computer, office, is not connected. Restart it there.")]
    public void One_whose_computer_is_not_connected_is_left_alone_and_said(AgentAct act, string why) =>
        Assert.Equal(why, Why(act, Row("shipping@office", AgentPresence.Stranded)));

    [Theory]
    [InlineData(AgentAct.Start)]
    [InlineData(AgentAct.Stop)]
    [InlineData(AgentAct.Restart)]
    public void One_that_is_retired_moving_or_left_by_a_node_that_is_gone_is_left_alone(AgentAct act)
    {
        Assert.Equal("orders is retired.", Why(act, Row("orders@workstation", status: AgentStatus.Retired)));
        Assert.Equal("orders: its repository is being moved.", Why(act, Row("orders@workstation", moving: true, stopped: true)));
        Assert.Equal(
            "orders was left running by a node that is gone. End it with Kill process.",
            Why(act, Row("orders@workstation", AgentPresence.Running, left: true)));
        Assert.StartsWith(
            act == AgentAct.Start ? "orders has never run. Open its folder once in Claude Code or Antigravity first." : "orders has never run",
            Assert.Single(AgentActs.Plan(act, [new AgentEverywhere(AgentName.Create("orders@workstation"), [])], Now).Left).Why,
            StringComparison.Ordinal);
    }

    [Fact]
    public void One_that_waits_for_memory_is_not_running_so_it_can_be_started_and_stopped()
    {
        var waits = Row("orders@workstation") with { Turns = new TurnStanding(true, null, null, true, 0, Memory: new MemoryWait(Now, 1, 2)) };

        Assert.Single(Plan(AgentAct.Start, waits).Who);
        Assert.Single(Plan(AgentAct.Stop, waits).Who);
        Assert.Empty(Plan(AgentAct.Restart, waits).Who);
    }

    [Fact]
    public void A_stop_in_one_project_is_the_agents_and_a_turn_in_another_is_its_work()
    {
        var agent = Assert.Single(AgentEverywhere.Of(
        [
            new AgentIn("storefront", Row("orders@workstation", AgentPresence.Running, stopped: true, messages: 2)),
            new AgentIn("warehouse", Row("orders@workstation", AgentPresence.Running, works: 14, messages: 1)),
        ]));

        Assert.True(agent.Stopping);
        Assert.Equal(3, agent.Messages);
        Assert.Equal("orders is stopping already, when its turn ends.", Assert.Single(AgentActs.Plan(AgentAct.Stop, [agent], Now).Left).Why);

        // Stop now on the notice asks for those that stop already, to cut them off.
        Assert.Single(AgentActs.Plan(AgentAct.Stop, [agent], Now, cutOff: true).Who);
    }

    [Fact]
    public void In_one_project_it_says_where_else_the_agent_stops()
    {
        var agents = AgentEverywhere.Of([new AgentIn("storefront", Billing), new AgentIn("warehouse", Billing)], "storefront");

        Assert.Equal(
            "Working for 3 minutes · also works in warehouse, and stops there too",
            Assert.Single(AgentActs.Plan(AgentAct.Stop, agents, Now, "storefront").Who).Says);
        Assert.Equal("Working for 3 minutes", Assert.Single(AgentActs.Plan(AgentAct.Stop, agents, Now).Who).Says);
    }

    [Fact]
    public void Two_repositories_that_share_a_name_are_two_agents_and_one_under_two_names_is_one()
    {
        AgentIdentity Id(char last) => AgentIdentity.TryRead($"6f0c3a52-8f4e-4f7b-9d7a-0a1b2c3d4e5{last}", out var id) ? id : default;

        Assert.Equal(2, AgentEverywhere.Of(
            [new AgentIn("a", Orders with { Identity = Id('1') }), new AgentIn("b", Orders with { Identity = Id('2') })]).Count);

        var one = Assert.Single(AgentEverywhere.Of(
            [new AgentIn("a", Orders with { Identity = Id('1') }), new AgentIn("b", Billing with { Identity = Id('1') })], "b"));

        Assert.Equal("billing", one.Name.Role);
    }

    [Fact]
    public void One_agent_is_asked_about_by_name()
    {
        var plan = Plan(AgentAct.Stop, Orders);

        Assert.Equal("Stop orders?", plan.Title);
        Assert.Equal("It stays stopped until you press Start, even after an update. Messages are kept for it.", plan.Lead());
        Assert.Equal("orders is cut off after about 10 seconds.", plan.Cuts);
        Assert.Equal("What it is doing is lost. What it owes stays owed.", plan.Loses);
    }

    [Fact]
    public void More_than_five_names_are_three_and_how_many_more()
    {
        var agents = Of([.. new[] { "billing", "dispatch", "orders", "returns", "shipping", "stock" }.Select(role => Row(role + "@workstation"))]);

        Assert.Equal("billing, dispatch, orders and 3 more", AgentActs.Names(agents));
        Assert.Equal("billing, dispatch, orders, returns and shipping", AgentActs.Names([.. agents.Take(5)]));
    }

    [Fact]
    public void Two_of_one_role_are_named_with_their_machines()
    {
        Assert.Equal("orders@laptop and orders@workstation", AgentActs.Names(Of(Orders, Row("orders@laptop"))));
    }

    [Fact]
    public void Another_computers_agent_is_said_to_be_there()
    {
        Assert.Equal("dispatch, on laptop", AgentActs.Called(Of(Row("dispatch@laptop"))[0], "workstation"));
        Assert.Equal("orders", AgentActs.Called(Of(Orders)[0], "workstation"));
    }

    [Fact]
    public void The_notice_of_those_stopping_is_the_second_boards()
    {
        AgentRecord Stopping(string role, int minutes) => Row(role + "@workstation", AgentPresence.Running, works: minutes, stopped: true);

        var notice = StopNotice.Of(Of(Stopping("billing", 5), Stopping("orders", 14), Returns), Now);

        Assert.Equal("Stopping 2 agents", notice.StoppingTitle);
        Assert.Equal("orders has worked for 14 minutes, billing for 5. Each stops when its turn ends.", notice.StoppingBody);
        Assert.Equal("Stopping orders and billing when their turns end. 1 agent is stopped.", notice.Line());
    }

    [Fact]
    public void The_notice_of_those_stopped_counts_what_waits_and_leaves_out_one_open_in_an_editor()
    {
        AgentRecord Stopped(string role, int messages) => Row(role + "@workstation", stopped: true, messages: messages);

        var notice = StopNotice.Of(
            Of(
                Stopped("shipping", 0), Stopped("returns", 0), Stopped("orders", 2), Stopped("dispatch", 0), Stopped("billing", 1),
                Inventory with { HeldUtc = Now, HeldFor = HoldReason.Person, MessagesWaiting = 9 }),
            Now);

        Assert.Equal("5 agents are stopped", notice.StoppedTitle);
        Assert.Equal("billing, dispatch, orders, returns and shipping. 3 messages wait for them.", notice.StoppedBody);
        Assert.Equal("5 agents are stopped. 3 messages wait for them. To start them: Enter", notice.Line());
    }

    [Fact]
    public void Nobody_stopped_is_no_notice()
    {
        var notice = StopNotice.Of(Of(Orders, Shipping, Inventory), Now);

        Assert.Empty(notice.Stopping);
        Assert.Empty(notice.Stopped);
        Assert.Null(notice.Line());
    }

    [Fact]
    public void An_opened_row_says_when_it_was_stopped_and_what_waits()
    {
        var agent = Of(Row("orders@workstation", stopped: true, messages: 2))[0];

        Assert.Equal("Stopped by you at 14:29. 2 messages wait for it.", StopNotice.Of(agent, Now, PersonClock.Utc));
        Assert.StartsWith("Stopped by you on ", StopNotice.Of(agent, Now.AddDays(1), PersonClock.Utc), StringComparison.Ordinal);
    }
}
