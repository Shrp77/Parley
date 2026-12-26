using Parley.Client.Views;
using Parley.Core;
using Xunit;

namespace Parley.Client.Tests;

/// <summary>The picture draws an agent that owes work nothing is doing, first and plainly (feature 044).</summary>
/// <remarks>
/// <para>
/// The owner opened the graph on a stall and saw it empty: only agents in a turn or with background work were drawn, so an
/// agent owing three exchanges and not running was counted as hidden.
/// </para>
/// <para>
/// <b>It says why in words that claim nothing unknown</b> (SPEC.md §11.6): one open outside Parley is never called stopped,
/// and one waiting on somebody else, or whose turns nobody reports, is drawn without the alarm.
/// </para>
/// </remarks>
[Unit]
public sealed class WorkNowStallTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static TurnStanding Working => new(true, Now.AddMinutes(-4), null, true, 0);

    private static TurnStanding Idle => new(true, null, Now.AddMinutes(-30), true, 0);

    private static AgentRecord Agent(
        string name,
        TurnStanding? turns = null,
        AgentPresence presence = AgentPresence.Running,
        DateTimeOffset? stopped = null,
        bool outside = false,
        bool unsupervised = false,
        AgentStatus status = AgentStatus.Active) =>
        new(AgentName.Create(name), "claude-code", AgentTier.Full, null, null, null, true, status,
            Presence: presence, Turns: turns, HeldUtc: stopped, HeldFor: stopped is null ? null : HoldReason.Person, OpenOutside: outside, Unsupervised: unsupervised);

    private static WaitingEdge Edge(string waiter, string waitedOn, long exchange) =>
        new(AgentName.Create(waiter), AgentName.Create(waitedOn), exchange);

    private static OwedWork Owed(long exchange, string owner, bool collected, long request) =>
        new(exchange, AgentName.Create(owner), "returns", "Refund the order", Now.AddMinutes(-exchange), collected, Request: request);

    private static WorkingAgent Only(AgentRecord agent, params WaitingEdge[] edges) =>
        Assert.Single(WorkNow.Build([new WorkInput("shop", [agent], [], null, edges)], Now).Working);

    [Fact]
    public void An_agent_that_owes_work_and_is_not_running_is_drawn_first_with_what_it_owes()
    {
        var picture = WorkNow.Build(
            [new WorkInput(
                "shop",
                [Agent("billing@pc", Working), Agent("orders@pc", Idle, AgentPresence.Startable), Agent("stock@pc", Idle)],
                [Owed(5, "orders@pc", collected: true, request: 50), Owed(6, "orders@pc", collected: false, request: 60)],
                null,
                [Edge("billing@pc", "orders@pc", 5), Edge("billing@pc", "orders@pc", 6)])],
            Now);

        Assert.Equal(["orders@pc", "billing@pc"], picture.Working.Select(a => a.Name));
        Assert.Equal(1, picture.Hidden);

        var stalled = picture.Working[0];
        Assert.NotNull(stalled.Stalled);
        Assert.True(stalled.Stalled!.Alarm);
        Assert.Equal(2, stalled.Stalled.Owes);
        Assert.Equal("not running", stalled.Stalled.Reason);
        Assert.Equal("OWES 2 · NOT BEING WORKED ON", stalled.Stalled.Tag);
        Assert.Equal("■ not running — owes 2 exchanges, not being worked on", stalled.Now.Words);
        Assert.Equal(50, Assert.Single(stalled.Current).Request);
        Assert.Equal(60, Assert.Single(stalled.Queued).Request);

        // Its box is taller, for the line that says what it owes, and it draws no "nothing it holds" box.
        Assert.Equal(78, picture.Boxes.Single(b => b.Kind == WorkBoxKind.Agent && b.Agent == 0).Height);
        Assert.Single(picture.Boxes, b => b.Kind == WorkBoxKind.Now && b.Agent == 0);
        Assert.Null(picture.Working[1].Stalled);
    }

    [Fact]
    public void A_stalled_agent_with_nothing_collected_draws_no_empty_box_for_what_it_holds()
    {
        var picture = WorkNow.Build(
            [new WorkInput("shop", [Agent("orders@pc", Idle, AgentPresence.Startable)], [Owed(6, "orders@pc", false, 60)], null,
                [Edge("billing@pc", "orders@pc", 6)])],
            Now);

        Assert.DoesNotContain(picture.Boxes, b => b.Kind == WorkBoxKind.Now);
        Assert.Single(picture.Boxes, b => b.Kind == WorkBoxKind.Queued);
    }

    [Fact]
    public void An_agent_that_owes_nothing_and_is_not_at_work_is_still_hidden()
    {
        var picture = WorkNow.Build(
            [new WorkInput("shop", [Agent("orders@pc", Idle)], [], null, [Edge("orders@pc", "billing@pc", 5)])],
            Now);

        Assert.Empty(picture.Working);
        Assert.Equal(1, picture.Hidden);
    }

    [Fact]
    public void Each_reason_is_said_in_the_consoles_words_and_only_the_known_stalls_raise_the_alarm()
    {
        var owed = Edge("billing@pc", "orders@pc", 5);

        Assert.Equal(("stopped by you", true), Reason(Only(Agent("orders@pc", Idle, stopped: Now), owed)));
        Assert.Equal(("idle", true), Reason(Only(Agent("orders@pc", Idle), owed)));
        Assert.Equal(("not running", true), Reason(Only(Agent("orders@pc", Idle, AgentPresence.Startable), owed)));
        Assert.Equal(("stranded, its machine's node is gone", true), Reason(Only(Agent("orders@pc", null, AgentPresence.Stranded), owed)));
        Assert.Equal(("stopped, 2 permissions refused", true), Reason(Only(Agent("orders@pc", Idle with { LastPermissionDenials = 2 }), owed)));

        // No node gives these a turn, so whether they are working is not known: said so, and never a stall (SPEC.md §11.6).
        Assert.Equal(("open outside Parley, Parley cannot tell whether it is working", false), Reason(Only(Agent("orders@pc", null, outside: true), owed)));
        Assert.Equal(("left running by a node that is gone, Parley cannot tell whether it is working", false), Reason(Only(Agent("orders@pc", null, unsupervised: true), owed)));

        // Stopped as well changes neither: a stop ends only what a node starts, so it is said, and still no alarm.
        Assert.Equal(("stopped by you, open outside Parley, Parley cannot tell whether it is working", false), Reason(Only(Agent("orders@pc", null, stopped: Now, outside: true), owed)));
        Assert.Equal(("stopped by you, left running by a node that is gone, Parley cannot tell whether it is working", false), Reason(Only(Agent("orders@pc", null, stopped: Now, unsupervised: true), owed)));

        // Turns nobody reports: running is all that is known, never stopped and never a stall.
        Assert.Equal(("running, whether it is working is not known", false), Reason(Only(Agent("orders@pc", TurnStanding.Unreported), owed)));

        // Waiting on somebody else is doing what it should, where everything it owes was read and collected.
        Assert.Equal(("waiting on stock", false), Reason(AllRead(Agent("orders@pc", Idle), owed, Edge("orders@pc", "stock@pc", 7))));
        Assert.Equal(("waiting on you", false), Reason(AllRead(Agent("orders@pc", Idle), owed, Edge("orders@pc", "human-user@shop", 8))));
    }

    /// <summary>The one agent drawn, with every exchange it owes read as collected, as WorkReading reads a drawn agent's.</summary>
    private static WorkingAgent AllRead(AgentRecord agent, params WaitingEdge[] edges) =>
        Assert.Single(WorkNow.Build(
            [new WorkInput(
                "shop",
                [agent],
                [.. edges.Where(e => e.WaitedOn == agent.Name).Select(e => Owed(e.ExchangeId, agent.Name.Value, collected: true, request: e.ExchangeId * 10))],
                null,
                edges)],
            Now).Working);

    [Theory]
    [InlineData("stopped")]
    [InlineData("stranded")]
    [InlineData("refused")]
    public void A_reason_only_the_person_can_clear_wins_over_waiting_on_somebody(string reason)
    {
        // The agent also waits on stock, and all it owes was read and collected, so waiting alone would be calm. A stop, a
        // machine whose node is gone, or a turn that stopped on refused permissions is moved only by the person, so each is
        // an alarmed stall (the owner's decision, lens 1 on PR 120).
        var agent = reason switch
        {
            "stopped" => Agent("orders@pc", Idle, stopped: Now),
            "stranded" => Agent("orders@pc", Idle, AgentPresence.Stranded),
            _ => Agent("orders@pc", Idle with { LastPermissionDenials = 2 }),
        };

        var drawn = AllRead(agent, Edge("billing@pc", "orders@pc", 5), Edge("orders@pc", "stock@pc", 7));
        var expected = reason switch
        {
            "stopped" => "stopped by you",
            "stranded" => "stranded, its machine's node is gone",
            _ => "stopped, 2 permissions refused",
        };

        Assert.Equal((expected, true), Reason(drawn));
        Assert.Single(WorkNow.Stalled(
            [new WorkInput("shop", [agent], [Owed(5, "orders@pc", collected: true, request: 50)], null, [Edge("billing@pc", "orders@pc", 5), Edge("orders@pc", "stock@pc", 7)])],
            Now), a => a.Stalled is { Alarm: true });
    }

    [Fact]
    public void An_agent_waiting_on_somebody_whose_owed_work_was_not_all_read_loses_the_calm_of_waiting()
    {
        // It owes exchanges 5 and 6; only 5 was read (the read was bounded, or 6 could not be found), collected. Exchange 6 may
        // wait uncollected, which waiting would not explain, so waiting no longer makes it calm and the reasons after it
        // decide: idle is a stall, and says it owes 2, not all read (lens 1 on PR 120).
        var read = WorkNow.Build(
            [new WorkInput("shop", [Agent("orders@pc", Idle)], [Owed(5, "orders@pc", collected: true, request: 50)], "Only 100 of …",
                [Edge("billing@pc", "orders@pc", 5), Edge("billing@pc", "orders@pc", 6), Edge("orders@pc", "stock@pc", 7)])],
            Now);
        var stall = Assert.Single(read.Working).Stalled!;

        Assert.True(stall.Alarm);
        Assert.True(stall.Partial);
        Assert.Equal("idle", stall.Reason);
        Assert.Equal("owes 2 exchanges, not all read", stall.OwesWords);
        Assert.Equal("■ idle — owes 2 exchanges, not all read, not being worked on", stall.Words);
        Assert.Equal("OWES 2+ · NOT BEING WORKED ON", stall.Tag);
        Assert.True(Assert.Single(read.Working).PartlyRead);
        Assert.Contains(read.Boxes, b => b.Kind == WorkBoxKind.NotRead);

        // Every one read, the same agent waits calmly.
        var whole = AllRead(Agent("orders@pc", Idle), Edge("billing@pc", "orders@pc", 5), Edge("billing@pc", "orders@pc", 6), Edge("orders@pc", "stock@pc", 7));
        Assert.False(whole.Stalled!.Alarm);
        Assert.Equal("owes 2 exchanges", whole.Stalled.OwesWords);
    }

    [Fact]
    public void What_an_agent_owes_in_a_project_whose_wait_for_graph_could_not_be_read_is_unknown_not_none()
    {
        // In alpha it owes exchange 5, read and collected, and waits on stock. Beta's registry answered and its wait-for graph
        // did not, so what it owes there is not known: waiting no longer makes it calm (lens 1 on PR 120).
        var identity = AgentIdentity.Mint();
        Parley.Client.Views.WorkInput[] Inputs(string? betaProblem) =>
        [
            new WorkInput("alpha", [Agent("orders@pc", Idle) with { Identity = identity }], [Owed(5, "orders@pc", collected: true, request: 50)], null,
                [Edge("billing@pc", "orders@pc", 5), Edge("orders@pc", "stock@pc", 7)]),
            new WorkInput("beta", [Agent("orders@pc", Idle) with { Identity = identity }], [], betaProblem, null),
        ];

        var unknown = Assert.Single(WorkNow.Build(Inputs("the wait-for graph could not be read"), Now).Working).Stalled!;
        var known = Assert.Single(WorkNow.Build(Inputs(null), Now).Working).Stalled!;

        Assert.Equal(("idle", true, true), (unknown.Reason, unknown.Alarm, unknown.Partial));
        Assert.Equal(("waiting on stock", false, false), (known.Reason, known.Alarm, known.Partial));
    }

    [Theory]
    [InlineData("not running", "not running", true)]
    [InlineData("stopped", "stopped by you", true)]
    [InlineData("left running", "left running by a node that is gone, Parley cannot tell whether it is working", false)]
    [InlineData("open outside", "open outside Parley, Parley cannot tell whether it is working", false)]
    [InlineData("stranded", "stranded, its machine's node is gone", true)]
    [InlineData("refused", "stopped, 2 permissions refused", true)]
    public void Every_reason_says_not_all_read_where_not_all_it_owes_was_read(string reason, string words, bool alarm)
    {
        // It owes exchanges 5 and 6 and only 5 was read: whatever the reason, the words say so (lens 3 on PR 120).
        var agent = reason switch
        {
            "not running" => Agent("orders@pc", Idle, AgentPresence.Startable),
            "stopped" => Agent("orders@pc", Idle, stopped: Now),
            "left running" => Agent("orders@pc", null, unsupervised: true),
            "open outside" => Agent("orders@pc", null, outside: true),
            "stranded" => Agent("orders@pc", Idle, AgentPresence.Stranded),
            _ => Agent("orders@pc", Idle with { LastPermissionDenials = 2 }),
        };

        var stall = Assert.Single(WorkNow.Build(
            [new WorkInput("shop", [agent], [Owed(5, "orders@pc", collected: true, request: 50)], "bounded",
                [Edge("billing@pc", "orders@pc", 5), Edge("billing@pc", "orders@pc", 6)])],
            Now).Working).Stalled!;

        Assert.Equal((words, alarm, true), (stall.Reason, stall.Alarm, stall.Partial));
        Assert.Equal("owes 2 exchanges, not all read", stall.OwesWords);
    }

    [Fact]
    public void What_was_not_read_in_a_project_the_filter_leaves_out_still_counts()
    {
        // orders serves alpha and beta. In alpha all it owes was read and it waits on stock; in beta exchange 6 was not read.
        // Filtered to alpha, the verdict is the agent's, across every project: not all read, so waiting is not calm.
        var identity = AgentIdentity.Mint();
        var inputs = new[]
        {
            new WorkInput("alpha", [Agent("orders@pc", Idle) with { Identity = identity }], [Owed(5, "orders@pc", collected: true, request: 50)], null,
                [Edge("billing@pc", "orders@pc", 5), Edge("orders@pc", "stock@pc", 7)]),
            new WorkInput("beta", [Agent("orders@pc", Idle) with { Identity = identity }], [], "bounded", [Edge("billing@pc", "orders@pc", 6)]),
        };

        foreach (var filter in new string[][] { [], ["alpha"], ["beta"] })
        {
            var drawn = Assert.Single(WorkNow.Build(inputs, Now, projects: filter.Length > 0 ? filter : null).Working);

            Assert.Equal(("idle", true, true), (drawn.Stalled!.Reason, drawn.Stalled.Alarm, drawn.Stalled.Partial));
            Assert.True(drawn.PartlyRead);
        }
    }

    [Fact]
    public void An_agent_whose_turns_nobody_reports_stays_calm_when_not_all_it_owes_was_read()
    {
        // Waiting no longer explains it, but whether it is working is not known, so it is never drawn stopped (SPEC.md §11.6):
        // calm, with the words that say not all it owes was read.
        var stall = Assert.Single(WorkNow.Build(
            [new WorkInput("shop", [Agent("orders@pc", TurnStanding.Unreported)], [Owed(5, "orders@pc", collected: true, request: 50)], "Only 100 of …",
                [Edge("billing@pc", "orders@pc", 5), Edge("billing@pc", "orders@pc", 6), Edge("orders@pc", "stock@pc", 7)])],
            Now).Working).Stalled!;

        Assert.False(stall.Alarm);
        Assert.Equal("running, whether it is working is not known", stall.Reason);
        Assert.Equal("owes 2 exchanges, not all read", stall.OwesWords);
    }

    [Fact]
    public void Waiting_on_somebody_does_not_explain_work_left_uncollected()
    {
        var picture = WorkNow.Build(
            [new WorkInput("shop", [Agent("orders@pc", Idle)], [Owed(9, "orders@pc", collected: false, request: 90)], null,
                [Edge("billing@pc", "orders@pc", 9), Edge("orders@pc", "stock@pc", 3)])],
            Now);

        Assert.Equal(("idle", true), Reason(Assert.Single(picture.Working)));
    }

    [Fact]
    public void No_words_for_an_agent_whose_turns_nobody_reports_call_it_stopped_but_by_the_person()
    {
        var owed = Edge("billing@pc", "orders@pc", 5);

        foreach (var agent in new[]
        {
            Agent("orders@pc", null, outside: true), Agent("orders@pc", null, unsupervised: true), Agent("orders@pc", TurnStanding.Unreported),
            Agent("orders@pc", null, stopped: Now, outside: true), Agent("orders@pc", null, stopped: Now, unsupervised: true),
        })
        {
            var drawn = Only(agent, owed);
            Assert.DoesNotMatch("(?i)stopped(?! by you)", drawn.Now.Words);
            Assert.NotEqual(Activities.StoppedMark, drawn.Now.Mark);
        }
    }

    [Fact]
    public void A_stopped_agent_parley_cannot_see_sorts_after_work_under_way_and_is_not_held_up()
    {
        var inputs = new[]
        {
            new WorkInput(
                "shop",
                [Agent("a-outside@pc", null, stopped: Now, outside: true), Agent("b-works@pc", Working), Agent("c-left@pc", null, stopped: Now, unsupervised: true)],
                [],
                null,
                [Edge("x@pc", "a-outside@pc", 1), Edge("x@pc", "c-left@pc", 2)]),
        };

        Assert.Equal(["b-works@pc", "a-outside@pc", "c-left@pc"], WorkNow.Build(inputs, Now).Working.Select(a => a.Name));
        Assert.DoesNotContain(WorkNow.Stalled(inputs, Now), a => a.Stalled!.Alarm);
    }

    [Fact]
    public void An_agent_at_work_in_one_project_is_not_a_stall_where_the_project_filter_shows_what_it_owes_in_another()
    {
        var identity = AgentIdentity.Mint();
        var inputs = new[]
        {
            new WorkInput("alpha", [Agent("orders@pc", Idle) with { Identity = identity }], [Owed(5, "orders@pc", true, 50)], null, [Edge("billing@pc", "orders@pc", 5)]),
            new WorkInput("beta", [Agent("orders@pc", Working) with { Identity = identity }], [], null, []),
        };

        var drawn = Assert.Single(WorkNow.Build(inputs, Now, projects: ["alpha"]).Working);

        Assert.Null(drawn.Stalled);
        Assert.True(drawn.Now.Working);
        Assert.Equal("alpha", Assert.Single(drawn.Current).Project);
        Assert.Empty(WorkNow.Stalled(inputs, Now, ["alpha"]));
    }

    [Fact]
    public void An_agent_at_work_in_a_project_the_filter_leaves_out_is_drawn_at_work_never_counted_as_not_working()
    {
        // orders is one process serving alpha and beta; its turn runs in beta. Filtered to alpha, where it owes nothing, it is
        // at work all the same: drawn so, holding nothing in what is chosen, and never in the count of agents not working
        // (lens 3, round 17 on PR 120).
        var identity = AgentIdentity.Mint();
        var inputs = new[]
        {
            new WorkInput("alpha", [Agent("orders@pc", Idle) with { Identity = identity }, Agent("stock@pc", Idle)], [], null, []),
            new WorkInput("beta", [Agent("orders@pc", Working) with { Identity = identity }], [], null, []),
        };

        var picture = WorkNow.Build(inputs, Now, projects: ["alpha"]);
        var drawn = Assert.Single(picture.Working);

        Assert.Equal("orders@pc", drawn.Name);
        Assert.Null(drawn.Stalled);
        Assert.True(drawn.FilterHidesRows);
        Assert.Equal(1, picture.Hidden);
    }

    [Fact]
    public void An_agent_at_work_under_another_name_is_not_a_stall_where_the_agent_filter_names_it()
    {
        var identity = AgentIdentity.Mint();
        var inputs = new[]
        {
            new WorkInput("alpha", [Agent("orders@pc", Idle) with { Identity = identity }], [], null, [Edge("billing@pc", "orders@pc", 5)]),
            new WorkInput("beta", [Agent("sales@pc", Working) with { Identity = identity }], [], null, []),
        };

        var drawn = Assert.Single(WorkNow.Build(inputs, Now, agents: ["orders@pc"]).Working);

        Assert.Null(drawn.Stalled);
        Assert.Equal("orders@pc", drawn.Name);

        // The filter chooses what is drawn; what is offered is every project's, the one it is drawn under first.
        Assert.Equal(["alpha", "beta"], drawn.Posts.Select(p => p.Project));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_agent_stopped_in_one_project_is_offered_its_start_whatever_the_filter(bool filtered)
    {
        // orders serves alpha and beta as one process, is stopped in beta, and owes work in alpha, where its row is startable.
        // Its start ends the stop in every project (SPEC.md §14), so the one offered is asked where the person is looking.
        var identity = AgentIdentity.Mint();
        var inputs = new[]
        {
            new WorkInput("alpha", [Agent("orders@pc", Idle, AgentPresence.Startable) with { Identity = identity }], [], null, [Edge("billing@pc", "orders@pc", 5)]),
            new WorkInput("beta", [Agent("orders@pc", Idle, AgentPresence.Startable, stopped: Now) with { Identity = identity }], [], null, []),
        };

        var drawn = Assert.Single(WorkNow.Build(inputs, Now, projects: filtered ? ["alpha"] : null).Working);

        Assert.Equal("stopped by you", drawn.Stalled!.Reason);
        Assert.Equal("alpha", drawn.Offers.Start?.Project);
        Assert.Null(drawn.Offers.Stop);
        Assert.Equal(["alpha", "beta"], drawn.Posts.Select(p => p.Project));
    }

    [Fact]
    public void An_agent_waiting_on_somebody_in_a_project_left_out_is_calm_where_it_owes_work_in_the_chosen_one()
    {
        // Why it is stalled is decided across every project first; the filter only chooses what is drawn (spec.md, edge cases).
        var identity = AgentIdentity.Mint();
        var inputs = new[]
        {
            new WorkInput("alpha", [Agent("orders@pc", Idle) with { Identity = identity }], [Owed(5, "orders@pc", true, 50)], null, [Edge("billing@pc", "orders@pc", 5)]),
            new WorkInput("beta", [Agent("orders@pc", Idle) with { Identity = identity }], [], null, [Edge("orders@pc", "stock@pc", 8)]),
        };

        var drawn = Assert.Single(WorkNow.Build(inputs, Now, projects: ["alpha"]).Working);

        Assert.Equal(("waiting on stock", false), Reason(drawn));
    }

    [Fact]
    public void A_stop_recorded_only_in_a_project_left_out_is_still_why_the_agent_is_stalled()
    {
        var identity = AgentIdentity.Mint();
        var inputs = new[]
        {
            new WorkInput("alpha", [Agent("orders@pc", Idle) with { Identity = identity }], [], null, [Edge("billing@pc", "orders@pc", 5)]),
            new WorkInput("beta", [Agent("orders@pc", Idle, stopped: Now) with { Identity = identity }], [], null, []),
        };

        Assert.Equal(("stopped by you", true), Reason(Assert.Single(WorkNow.Build(inputs, Now, projects: ["alpha"]).Working)));
    }

    [Fact]
    public void Background_work_a_project_left_out_reports_is_counted_under_the_filter()
    {
        // One process, so its background tasks are the same in every project; the node reported them to beta only.
        var identity = AgentIdentity.Mint();
        var inputs = new[]
        {
            new WorkInput("alpha", [Agent("orders@pc", Idle) with { Identity = identity }], [], null, [Edge("billing@pc", "orders@pc", 5)]),
            new WorkInput("beta", [Agent("orders@pc", Idle with { BackgroundTasks = 2 }) with { Identity = identity }], [], null, []),
        };

        Assert.Equal(2, Assert.Single(WorkNow.Build(inputs, Now, projects: ["alpha"]).Working).Background);
    }

    [Fact]
    public void Background_tasks_named_in_a_project_left_out_are_drawn_by_name_and_linked_there()
    {
        var identity = AgentIdentity.Mint();
        var task = new BackgroundTask("t1", TaskKind.Agent, "Checking VAT", Said: true);
        var inputs = new[]
        {
            new WorkInput("alpha", [Agent("orders@pc", Idle with { BackgroundTasks = 1 }) with { Identity = identity }], [], null, [Edge("billing@pc", "orders@pc", 5)]),
            new WorkInput("beta", [Agent("orders@pc", Idle with { BackgroundTasks = 1, Tasks = [task] }) with { Identity = identity }], [], null, []),
        };

        var drawn = Assert.Single(WorkNow.Build(inputs, Now, projects: ["alpha"]).Working);

        Assert.Equal(["Checking VAT"], drawn.Tasks!.Select(t => t.Name));
        Assert.Equal("beta", drawn.TasksProject);
    }

    [Fact]
    public void An_agent_open_outside_parley_in_one_project_is_offered_no_start_in_another()
    {
        var identity = AgentIdentity.Mint();
        var inputs = new[]
        {
            new WorkInput("alpha", [Agent("orders@pc", Idle, AgentPresence.Startable) with { Identity = identity }], [], null, [Edge("billing@pc", "orders@pc", 5)]),
            new WorkInput("beta", [Agent("orders@pc", null, outside: true) with { Identity = identity }], [], null, []),
        };

        Assert.Null(Assert.Single(WorkNow.Build(inputs, Now).Working).Offers.Start);
    }

    [Fact]
    public void An_agent_whose_every_row_is_free_is_offered_a_start_in_a_chosen_project_before_one_left_out()
    {
        var identity = AgentIdentity.Mint();
        var inputs = new[]
        {
            new WorkInput("alpha", [Agent("orders@pc", Idle, AgentPresence.Startable) with { Identity = identity }], [], null, []),
            new WorkInput("beta", [Agent("orders@pc", Idle, AgentPresence.Startable) with { Identity = identity }], [], null, [Edge("billing@pc", "orders@pc", 5)]),
        };

        var drawn = Assert.Single(WorkNow.Build(inputs, Now, projects: ["beta"]).Working);

        Assert.Equal(["beta", "alpha"], drawn.Posts.Select(p => p.Project));
        Assert.Equal("beta", drawn.Offers.Start?.Project);
    }

    [Fact]
    public void A_project_filter_lists_only_the_stalled_agents_that_owe_work_there_and_counts_only_that()
    {
        var identity = AgentIdentity.Mint();
        var inputs = new[]
        {
            new WorkInput("alpha", [Agent("orders@pc", Idle, AgentPresence.Startable) with { Identity = identity }], [], null, [Edge("billing@pc", "orders@pc", 5)]),
            new WorkInput("beta", [Agent("orders@pc", Idle, AgentPresence.Startable) with { Identity = identity }], [], null, [Edge("billing@pc", "orders@pc", 6), Edge("billing@pc", "orders@pc", 7)]),
            new WorkInput("gamma", [Agent("orders@pc", Idle, AgentPresence.Startable) with { Identity = identity }], [], null, []),
        };

        Assert.Equal(3, Assert.Single(WorkNow.Stalled(inputs, Now)).Stalled!.Owes);
        Assert.Equal(2, Assert.Single(WorkNow.Stalled(inputs, Now, ["beta"])).Stalled!.Owes);
        Assert.Empty(WorkNow.Stalled(inputs, Now, ["gamma"]));
    }

    [Fact]
    public void An_exchange_an_agent_waits_on_itself_for_is_not_waiting_on_somebody()
    {
        // An edge from the agent to itself is the work it owes, never somebody it waits on.
        Assert.Equal(("idle", true), Reason(Only(Agent("orders@pc", Idle), Edge("orders@pc", "orders@pc", 5))));
    }

    [Fact]
    public void The_alarmed_stalls_come_first_then_work_under_way_then_work_owed_while_waiting()
    {
        var picture = WorkNow.Build(
            [new WorkInput(
                "shop",
                [Agent("a-waits@pc", Idle), Agent("b-works@pc", Working), Agent("c-stalls@pc", Idle)],
                [Owed(1, "a-waits@pc", collected: true, request: 10), Owed(3, "c-stalls@pc", collected: true, request: 30)],
                null,
                [Edge("x@pc", "a-waits@pc", 1), Edge("a-waits@pc", "x@pc", 2), Edge("x@pc", "c-stalls@pc", 3)])],
            Now);

        Assert.Equal(["c-stalls@pc", "b-works@pc", "a-waits@pc"], picture.Working.Select(a => a.Name));
    }

    [Fact]
    public void An_agent_owing_work_in_one_project_is_read_in_every_project_that_serves_it()
    {
        var identity = AgentIdentity.Mint();
        var here = Agent("orders@pc", Idle) with { Identity = identity };
        var there = Agent("sales@pc", Idle) with { Identity = identity };

        var drawn = WorkNow.DrawnByProject(
            [("shop", [here, Agent("stock@pc", Idle)], [Edge("billing@pc", "orders@pc", 5)]), ("store", [there], [])],
            Now);

        Assert.Equal(["orders@pc"], drawn["shop"]);
        Assert.Equal(["sales@pc"], drawn["store"]);
    }

    [Fact]
    public void A_stopped_agent_is_not_offered_stop_and_one_parley_started_is()
    {
        var owed = Edge("billing@pc", "orders@pc", 5);

        Assert.Null(Only(Agent("orders@pc", Idle, stopped: Now), owed).Offers.Stop);
        Assert.Null(Only(Agent("orders@pc", null, outside: true), owed).Offers.Stop);
        Assert.Null(Only(Agent("orders@pc", null, unsupervised: true), owed).Offers.Stop);
        Assert.Null(Only(Agent("orders@pc", Idle, AgentPresence.Startable), owed).Offers.Stop);
        Assert.Equal("shop", Only(Agent("orders@pc", Idle), owed).Offers.Stop?.Project);
        Assert.Equal("shop", Only(Agent("orders@pc", Idle), owed).Offers.Restart?.Project);
    }

    [Fact]
    public void A_start_is_offered_only_where_one_can_be_asked_and_carried_out()
    {
        var owed = Edge("billing@pc", "orders@pc", 5);

        Assert.Equal("shop", Only(Agent("orders@pc", Idle, AgentPresence.Startable), owed).Offers.Start?.Project);

        // One the person stopped is started again by them, attached still or not; never while it works, or is held by a restart of Parley.
        Assert.Equal("shop", Only(Agent("orders@pc", Idle, AgentPresence.Startable, stopped: Now), owed).Offers.Start?.Project);
        Assert.Equal("shop", Only(Agent("orders@pc", Idle, stopped: Now), owed).Offers.Start?.Project);
        Assert.Null(Only(Agent("orders@pc", Working, stopped: Now), owed).Offers.Start);
        var restarting = Only(Agent("orders@pc", Idle, AgentPresence.Startable, stopped: Now) with { HeldFor = HoldReason.Restart }, owed);
        Assert.Null(restarting.Offers.Start);
        Assert.Equal(("held while Parley restarts", true), Reason(restarting));

        // The broker refuses a start for one open outside Parley; a stranded one has no node to start it; one running needs none.
        Assert.Null(Only(Agent("orders@pc", null, AgentPresence.Startable, outside: true), owed).Offers.Start);
        Assert.Null(Only(Agent("orders@pc", null, AgentPresence.Startable, stopped: Now, outside: true), owed).Offers.Start);
        Assert.Null(Only(Agent("orders@pc", Idle, AgentPresence.Stranded, stopped: Now), owed).Offers.Start);
        Assert.Null(Only(Agent("orders@pc", Idle, AgentPresence.Stranded), owed).Offers.Start);
        Assert.Null(Only(Agent("orders@pc", Idle), owed).Offers.Start);

        // Waiting on somebody else with everything it owes collected and read is calm, not stalled: starting it would only
        // have it wait again, so no start is offered (lens 3 on PR 120).
        var calm = AllRead(Agent("orders@pc", Idle, AgentPresence.Startable), owed, Edge("orders@pc", "stock@pc", 7));
        Assert.False(calm.Stalled!.Alarm);
        Assert.Null(calm.Offers.Start);
    }

    /// <summary>orders serves alpha and beta as one running process Parley started, owes work in both, and is stopped in
    /// beta only.</summary>
    private static WorkInput[] StoppedInBetaOnly(TurnStanding turns, AgentPresence presence = AgentPresence.Running)
    {
        var identity = AgentIdentity.Mint();

        return
        [
            new WorkInput("alpha", [Agent("orders@pc", turns, presence) with { Identity = identity }], [], null, [Edge("billing@pc", "orders@pc", 5)]),
            new WorkInput("beta", [Agent("orders@pc", turns, presence, stopped: Now) with { Identity = identity }], [], null, [Edge("billing@pc", "orders@pc", 6)]),
        ];
    }

    [Theory]
    [InlineData("")]
    [InlineData("alpha")]
    [InlineData("beta")]
    public void An_agent_stopped_in_one_project_is_offered_start_alone_whatever_the_filter(string filter)
    {
        // Alpha's broker would accept a restart, since only beta's row is stopped, and the one process would run against the
        // person's stop (SPEC.md §14).
        var drawn = Assert.Single(WorkNow.Build(StoppedInBetaOnly(Idle), Now, projects: filter.Length > 0 ? [filter] : null).Working);

        Assert.True(drawn.Offers.Held);
        Assert.Null(drawn.Offers.Restart);
        Assert.NotNull(drawn.Offers.Start);
        Assert.Null(drawn.Offers.Stop);
    }

    [Theory]
    [InlineData("")]
    [InlineData("alpha")]
    [InlineData("beta")]
    public void An_agent_that_stops_when_its_turn_ends_is_offered_nothing_whatever_the_filter(string filter)
    {
        var drawn = Assert.Single(WorkNow.Build(StoppedInBetaOnly(Working), Now, projects: filter.Length > 0 ? [filter] : null).Working);

        Assert.Null(drawn.Stalled);
        Assert.Null(drawn.Offers.Restart);
        Assert.Null(drawn.Offers.Start);
        Assert.Null(drawn.Offers.Stop);
    }

    [Theory]
    [InlineData("")]
    [InlineData("alpha")]
    [InlineData("beta")]
    public void An_agent_stopped_in_one_project_and_not_running_is_offered_start_whatever_the_filter(string filter)
    {
        var drawn = Assert.Single(
            WorkNow.Build(StoppedInBetaOnly(Idle, AgentPresence.Startable), Now, projects: filter.Length > 0 ? [filter] : null).Working);

        Assert.NotNull(drawn.Stalled);
        Assert.NotNull(drawn.Offers.Start);
        Assert.Null(drawn.Offers.Stop);
        Assert.Null(drawn.Offers.Restart);
    }

    [Theory]
    [InlineData("", "alpha")]
    [InlineData("alpha", "alpha")]
    [InlineData("beta", "beta")]
    public void Its_links_open_in_a_project_the_filter_leaves_where_its_work_is(string filter, string home)
    {
        var drawn = Assert.Single(WorkNow.Build(StoppedInBetaOnly(Idle), Now, projects: filter.Length > 0 ? [filter] : null).Working);

        Assert.Equal(home, drawn.Offers.Home.Project);
        Assert.Equal(home, drawn.Posts[0].Project);
        Assert.Equal($" in {home}", drawn.Offers.In(drawn.Offers.Home));
    }

    [Fact]
    public void Where_its_home_cannot_ask_a_start_one_is_asked_in_another_chosen_project_before_one_left_out()
    {
        // Three projects, two chosen. Its home, alpha, cannot ask a start (its node there is gone), so the chosen gamma is
        // offered it ahead of beta, which the filter left out (lens 3 on #120: only this tier picks between them).
        var identity = AgentIdentity.Mint();
        var inputs = new[]
        {
            new WorkInput("alpha", [Agent("orders@pc", Idle, AgentPresence.Stranded) with { Identity = identity }], [], null, [Edge("billing@pc", "orders@pc", 5)]),
            new WorkInput("beta", [Agent("orders@pc", Idle, AgentPresence.Startable) with { Identity = identity }], [], null, []),
            new WorkInput("gamma", [Agent("orders@pc", Idle, AgentPresence.Startable) with { Identity = identity }], [], null, []),
        };

        var drawn = Assert.Single(WorkNow.Build(inputs, Now, projects: ["alpha", "gamma"]).Working);

        Assert.Equal("alpha", drawn.Offers.Home.Project);
        Assert.Equal(["alpha", "gamma", "beta"], drawn.Posts.Select(p => p.Project));
        Assert.Equal("gamma", drawn.Offers.Start?.Project);
    }

    [Theory]
    [InlineData("")]
    [InlineData("alpha")]
    [InlineData("beta")]
    public void An_agents_key_is_its_identity_and_machine_whatever_the_filter_so_its_fold_holds(string filter)
    {
        // Named differently in each project, so the name drawn changes with the filter; the fold must not.
        var identity = AgentIdentity.Mint();
        var inputs = new[]
        {
            new WorkInput("alpha", [Agent("orders@pc", Idle) with { Identity = identity }], [], null, [Edge("billing@pc", "orders@pc", 5)]),
            new WorkInput("beta", [Agent("sales@pc", Idle) with { Identity = identity }], [], null, [Edge("billing@pc", "sales@pc", 6)]),
        };
        var key = $"{identity}@pc";

        var drawn = Assert.Single(WorkNow.Build(inputs, Now, projects: filter.Length > 0 ? [filter] : null, folded: [key]).Working);

        Assert.Equal(key, drawn.Key);
        Assert.True(drawn.Folded);
        Assert.True(WorkNow.IsAgentKey(key));
        Assert.True(WorkNow.IsAgentKey("orders@pc"));
        Assert.False(WorkNow.IsAgentKey($"{identity}@PC"));
        Assert.False(WorkNow.IsAgentKey($"{{{identity}}}@pc"));
        Assert.False(WorkNow.IsAgentKey("@pc"));
    }

    /// <summary>orders, one identity, in alpha as <paramref name="alpha"/> owing exchange 5, and in beta as
    /// <paramref name="beta"/>.</summary>
    private static WorkingAgent AcrossTwo(AgentRecord alpha, AgentRecord beta, params WorkInput[] more)
    {
        var identity = AgentIdentity.Mint();

        return Assert.Single(WorkNow.Build(
            [
                new WorkInput("alpha", [alpha with { Identity = identity }], [], null, [Edge("billing@pc", "orders@pc", 5)]),
                new WorkInput("beta", [beta with { Identity = identity }], [], null, []),
                .. more,
            ],
            Now).Working);
    }

    [Fact]
    public void A_process_one_project_says_is_left_running_by_a_gone_node_is_offered_no_stop_in_another()
    {
        // Alpha's row says a node holds it; beta's says the node that started it is gone. Nothing would stop it at its turn's
        // end, so no Stop is offered anywhere; the agent's page offers Kill.
        var drawn = AcrossTwo(Agent("orders@pc", Idle), Agent("orders@pc", Idle, unsupervised: true));

        Assert.Null(drawn.Offers.Stop);
        Assert.Null(drawn.Offers.Restart);
    }

    [Fact]
    public void A_process_one_project_says_is_open_outside_parley_is_offered_no_stop_in_another()
    {
        // Alpha's row says a node holds it; beta's says somebody opened it themselves. That process is theirs, not a node's.
        var drawn = AcrossTwo(Agent("orders@pc", Idle), Agent("orders@pc", Idle, outside: true));

        Assert.Null(drawn.Offers.Stop);
        Assert.Null(drawn.Offers.Restart);
    }

    [Fact]
    public void A_process_one_project_says_is_open_outside_parley_is_offered_no_start_where_another_says_one_can_be_asked()
    {
        var drawn = AcrossTwo(
            Agent("orders@pc", Idle, AgentPresence.Startable), Agent("orders@pc", Idle, AgentPresence.Startable, outside: true));

        Assert.NotNull(drawn.Stalled);
        Assert.Null(drawn.Offers.Start);
    }

    [Fact]
    public void Its_links_open_where_a_turn_runs_before_where_background_work_runs_or_it_owes_more()
    {
        // A turn and background work both rank first on presence; the turn is where it is working.
        var identity = AgentIdentity.Mint();
        var inputs = new[]
        {
            new WorkInput("alpha", [Agent("orders@pc", Idle with { BackgroundTasks = 1 }) with { Identity = identity }], [], null, [Edge("billing@pc", "orders@pc", 5)]),
            new WorkInput("beta", [Agent("orders@pc", Working) with { Identity = identity }], [], null, []),
        };

        Assert.Equal("beta", Assert.Single(WorkNow.Build(inputs, Now).Working).Offers.Home.Project);
    }

    [Fact]
    public void An_agent_at_work_is_offered_no_start_in_the_decision_itself_though_a_row_says_one_can_be_asked()
    {
        // A turn is reported to its broker while that broker's row reads no process connected, as a row read a moment before
        // the adapter attached does. The agent is at work, so not stalled, and the decision offers no start; GraphMenus.Start
        // asks the same, but the decision does not lean on it (lens 3, round 7 on #120).
        var drawn = Only(Agent("orders@pc", Working, AgentPresence.Startable), Edge("billing@pc", "orders@pc", 5));

        Assert.Null(drawn.Stalled);
        Assert.Null(drawn.Offers.Start);
    }

    [Fact]
    public void A_process_running_under_a_node_in_one_project_is_offered_no_start_where_another_says_one_can_be_asked()
    {
        // Rows are read from two brokers at different moments: alpha says a start can be asked, beta that its process runs.
        var drawn = AcrossTwo(Agent("orders@pc", Idle, AgentPresence.Startable), Agent("orders@pc", Idle));

        Assert.NotNull(drawn.Stalled);
        Assert.Null(drawn.Offers.Start);
    }

    [Fact]
    public void A_process_one_project_says_is_left_running_is_offered_no_start_where_another_says_one_can_be_asked()
    {
        // Beta's row says left running by a node that is gone, read when beta no longer counts it connected; a start asked in
        // alpha would put a second model in the checkout.
        var drawn = AcrossTwo(
            Agent("orders@pc", Idle, AgentPresence.Startable), Agent("orders@pc", Idle, AgentPresence.Startable, unsupervised: true));

        Assert.NotNull(drawn.Stalled);
        Assert.Null(drawn.Offers.Start);
    }

    [Fact]
    public void Its_links_open_where_it_owes_the_most_when_nothing_else_tells_its_rows_apart()
    {
        var identity = AgentIdentity.Mint();
        var inputs = new[]
        {
            new WorkInput("alpha", [Agent("orders@pc", Idle) with { Identity = identity }], [], null, [Edge("billing@pc", "orders@pc", 5)]),
            new WorkInput(
                "beta",
                [Agent("orders@pc", Idle) with { Identity = identity }],
                [],
                null,
                [Edge("billing@pc", "orders@pc", 6), Edge("billing@pc", "orders@pc", 7), Edge("billing@pc", "orders@pc", 8), Edge("billing@pc", "orders@pc", 9)]),
        };

        Assert.Equal("beta", Assert.Single(WorkNow.Build(inputs, Now).Working).Offers.Home.Project);
    }

    [Fact]
    public void While_a_projects_registry_cannot_be_read_no_start_or_restart_is_offered_and_stop_is()
    {
        // A stop is kept in the registry, and gamma's could not be read, so one there is not known (lens 1, round 4 on #120).
        var gamma = new WorkInput("gamma", null, [], "the broker did not answer", null);

        var idle = AcrossTwo(Agent("orders@pc", Idle), Agent("orders@pc", Idle), gamma);
        var startable = AcrossTwo(Agent("orders@pc", Idle, AgentPresence.Startable), Agent("orders@pc", Idle, AgentPresence.Startable), gamma);

        Assert.Null(idle.Offers.Restart);
        Assert.Equal("alpha", idle.Offers.Stop?.Project);
        Assert.Null(startable.Offers.Start);
        Assert.Equal(["gamma"], idle.Offers.Unread);
        Assert.Equal("gamma could not be read, so it may be stopped there", idle.Offers.Unknown);

        // Read in full, both are offered and nothing is said.
        var read = AcrossTwo(Agent("orders@pc", Idle), Agent("orders@pc", Idle));
        Assert.Equal("alpha", read.Offers.Restart?.Project);
        Assert.Null(read.Offers.Unknown);
        Assert.Equal("alpha", AcrossTwo(Agent("orders@pc", Idle, AgentPresence.Startable), Agent("orders@pc", Idle, AgentPresence.Startable)).Offers.Start?.Project);
    }

    [Theory]
    [InlineData("Only 100 of the 101 exchanges its agents owe are shown: those of agents whose state depends on them first, then other agents not at work, then agents at work, so some agents may show none of their work.")]
    [InlineData("the broker did not answer")]
    public void A_read_of_work_that_was_bounded_or_failed_withholds_nothing(string problem)
    {
        // The registry answered, so every stop is known; one busy agent with 101 open exchanges, or a failed read of a
        // conversation, says nothing about a stop (lens 1, round 5 on #120).
        var identity = AgentIdentity.Mint();
        var inputs = new[]
        {
            new WorkInput("alpha", [Agent("orders@pc", Idle, AgentPresence.Startable) with { Identity = identity }], [], problem, [Edge("billing@pc", "orders@pc", 5)]),
            new WorkInput("beta", [Agent("billing@pc", Idle)], [], problem, [Edge("orders@pc", "billing@pc", 6)]),
        };

        var picture = WorkNow.Build(inputs, Now);
        var orders = Assert.Single(picture.Working, a => a.Name == "orders@pc");
        var billing = Assert.Single(picture.Working, a => a.Name == "billing@pc");

        Assert.Equal("alpha", orders.Offers.Start?.Project);
        Assert.Equal("beta", billing.Offers.Restart?.Project);
        Assert.Empty(orders.Offers.Unread);
        Assert.Null(orders.Offers.Unknown);
    }

    [Fact]
    public void A_project_the_list_of_projects_left_out_withholds_start_and_restart_and_says_so()
    {
        // beta's project.json is broken, so the console lists alpha only; orders may be stopped in beta.
        var inputs = new[] { new WorkInput("alpha", [Agent("orders@pc", Idle, AgentPresence.Startable), Agent("billing@pc", Idle)], [], null, [Edge("billing@pc", "orders@pc", 5), Edge("orders@pc", "billing@pc", 6)]) };

        var listed = WorkNow.Build(inputs, Now);
        var unlisted = WorkNow.Build(inputs, Now, unlisted: true);

        Assert.NotNull(Assert.Single(listed.Working, a => a.Name == "orders@pc").Offers.Start);
        Assert.NotNull(Assert.Single(listed.Working, a => a.Name == "billing@pc").Offers.Restart);

        var orders = Assert.Single(unlisted.Working, a => a.Name == "orders@pc");
        var billing = Assert.Single(unlisted.Working, a => a.Name == "billing@pc");
        Assert.Null(orders.Offers.Start);
        Assert.Null(billing.Offers.Restart);
        Assert.Equal("alpha", billing.Offers.Stop?.Project);
        Assert.Equal("A project, or more than one, could not be listed, so it may be stopped there", orders.Offers.Unknown);
        Assert.Equal("A project, or more than one, could not be listed, so it may be stopped there", billing.Offers.Unknown);
        Assert.Single(WorkNow.Stalled(inputs, Now, unlisted: true), a => a.Name == "orders@pc" && a.Offers.Start is null);
    }

    [Fact]
    public void Only_an_agent_that_would_have_been_offered_start_or_restart_is_told_why_not()
    {
        var gamma = new WorkInput("gamma", null, [], "down", null);

        // Stopped, open outside Parley, or with no process a node holds and nothing to start: nothing was withheld.
        Assert.Null(AcrossTwo(Agent("orders@pc", Idle, AgentPresence.Startable, stopped: Now), Agent("orders@pc", Idle, AgentPresence.Startable), gamma).Offers.Unknown);
        Assert.Null(AcrossTwo(Agent("orders@pc", null, outside: true), Agent("orders@pc", null, outside: true), gamma).Offers.Unknown);
        Assert.Null(AcrossTwo(Agent("orders@pc", Idle, AgentPresence.Stranded), Agent("orders@pc", Idle, AgentPresence.Stranded), gamma).Offers.Unknown);

        // Every unread project is still listed, for whoever reads it.
        Assert.Equal(["gamma"], AcrossTwo(Agent("orders@pc", Idle, AgentPresence.Stranded), Agent("orders@pc", Idle, AgentPresence.Stranded), gamma).Offers.Unread);

        // Would have been offered Start, or Restart: told.
        Assert.NotNull(AcrossTwo(Agent("orders@pc", Idle, AgentPresence.Startable), Agent("orders@pc", Idle, AgentPresence.Startable), gamma).Offers.Unknown);
        Assert.NotNull(AcrossTwo(Agent("orders@pc", Idle), Agent("orders@pc", Idle), gamma).Offers.Unknown);
    }

    [Fact]
    public void The_line_naming_what_could_not_be_read_is_neutralised()
    {
        var offers = new AgentOffers(new ActIn("alpha", "orders@pc"), null, null, null, false, 1, ["be" + (char)0x202E + "ta"], Unlisted: true, Withheld: true);

        Assert.Equal("be ta could not be read and a project, or more than one, could not be listed, so it may be stopped there", offers.Unknown);
    }

    [Fact]
    public void Several_projects_that_cannot_be_read_are_named_in_one_line()
    {
        var drawn = AcrossTwo(
            Agent("orders@pc", Idle),
            Agent("orders@pc", Idle),
            new WorkInput("gamma", null, [], "down", null),
            new WorkInput("delta", null, [], "down", null),
            new WorkInput("epsilon", null, [], "down", null));

        Assert.Equal("delta, epsilon and gamma could not be read, so it may be stopped there", drawn.Offers.Unknown);
    }

    [Fact]
    public void A_key_is_read_back_only_as_it_is_written()
    {
        var identity = AgentIdentity.Mint().ToString();

        Assert.True(WorkNow.IsAgentKey($"{identity}@pc"));

        // An identity read leniently would find no agent and keep a fold that cannot be undone from the picture.
        Assert.False(WorkNow.IsAgentKey($"{identity.ToUpperInvariant()}@pc"));
        Assert.False(WorkNow.IsAgentKey($"{identity}@"));
        Assert.False(WorkNow.IsAgentKey(null));
    }

    [Fact]
    public void A_conversations_name_is_drawn_with_its_control_characters_neutralised_and_kept_whole_for_its_link()
    {
        var item = new WorkItem("shop", "returns" + (char)0x202E + "txt", 5, "", "", Now, false);

        Assert.Equal("returns txt", item.ConversationShown);
        Assert.Equal("returns" + (char)0x202E + "txt", item.Conversation);
    }

    [Fact]
    public void Held_up_work_is_the_pictures_stalled_agents_and_never_an_agent_at_work()
    {
        var stalled = WorkNow.Stalled(
            [new WorkInput(
                "shop",
                [Agent("billing@pc", Working), Agent("orders@pc", Idle, AgentPresence.Startable), Agent("stock@pc", Idle)],
                [Owed(5, "orders@pc", collected: false, request: 50) with { From = AgentName.Create("human-user@shop") }],
                null,
                [Edge("human-user@shop", "orders@pc", 5), Edge("orders@pc", "billing@pc", 6)])],
            Now);

        // billing owes exchange 6 but is at work; stock owes nothing.
        var orders = Assert.Single(stalled);
        Assert.Equal("orders@pc", orders.Name);
        Assert.Equal("human-user@shop", Assert.Single(orders.Queued).From?.Value);
    }

    [Theory]
    [InlineData(20, "under a minute")]
    [InlineData(60, "1 minute")]
    [InlineData(59 * 60, "59 minutes")]
    [InlineData(3600, "1 hour")]
    [InlineData((3 * 3600) + 1800, "3 hours")]
    [InlineData(86400, "1 day")]
    [InlineData((50 * 3600) + 180, "2 days")]
    public void How_long_work_has_waited_is_said_in_whole_units(int seconds, string said) =>
        Assert.Equal(said, WorkNow.Waited(Now.AddSeconds(-seconds), Now));

    [Fact]
    public void The_gist_of_an_ask_is_cut_short_with_its_spaces_made_one()
    {
        Assert.Equal("Refund the order now", WorkNow.Gist("Refund  the   order now"));

        var cut = WorkNow.Gist(new string('a', 500));
        Assert.Equal(WorkNow.GistShown, cut.Length);
        Assert.EndsWith("…", cut, StringComparison.Ordinal);
    }

    private static (string Reason, bool Alarm) Reason(WorkingAgent agent) => (agent.Stalled!.Reason, agent.Stalled.Alarm);
}
