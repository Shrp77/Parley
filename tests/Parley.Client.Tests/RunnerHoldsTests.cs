using Parley.Client.Seating;
using Parley.Client.Rendering;
using Parley.Client.Views;
using Parley.Core;
using Xunit;

namespace Parley.Client.Tests;

/// <summary>
/// When Claude cannot take turns on a machine, every surface says it the same way: one banner a machine and reason, the
/// reason as the agent's held-up state, and what Start everything does to each held-up agent (feature 049).
/// </summary>
[Unit]
public sealed class RunnerHoldsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    private static TurnStanding Held(RunnerProblemKind kind, string message = "", DateTimeOffset? resets = null) =>
        new(true, null, Now.AddMinutes(-5), false, 0, Problem: RunnerProblem.Create(kind, message, resets, Now, Now.AddMinutes(-10)));

    private static TurnStanding Idle => new(true, null, Now.AddMinutes(-30), true, 0);

    private static AgentRecord Agent(
        string name,
        TurnStanding? turns,
        AgentPresence presence = AgentPresence.Running,
        AgentStatus status = AgentStatus.Active,
        DateTimeOffset? stopped = null,
        string adapter = "claude-code",
        AgentIdentity identity = default) =>
        new(AgentName.Create(name), adapter, AgentTier.Full, null, null, null, true, status,
            Presence: presence, Turns: turns, HeldUtc: stopped, HeldFor: stopped is null ? null : HoldReason.Person, Identity: identity);

    private static WaitingEdge Edge(string waiter, string waitedOn, long exchange) =>
        new(AgentName.Create(waiter), AgentName.Create(waitedOn), exchange);

    // Everything each edge's agent owes, read, so what it owes is known in full.
    private static OwedWork[] Read(params WaitingEdge[] edges) =>
        [.. edges.Select(e => new OwedWork(e.ExchangeId, e.WaitedOn, "returns", "Refund the order", Now.AddMinutes(-e.ExchangeId), true, Request: e.ExchangeId * 10))];

    [Fact]
    public void Agents_held_for_one_reason_on_one_machine_are_one_banner_counting_what_waits_for_them()
    {
        var holds = RunnerHolds.From(
        [
            ("shop",
             [Agent("billing@devbox", Held(RunnerProblemKind.SignedOut, "OAuth token has expired")),
              Agent("orders@devbox", Held(RunnerProblemKind.SignedOut)),
              Agent("stock@devbox", Idle)],
             [Edge("human-user@shop", "billing@devbox", 7), Edge("human-user@shop", "billing@devbox", 9), Edge("website@devbox", "orders@devbox", 4)]),
        ]);

        var hold = Assert.Single(holds);

        Assert.Equal("devbox", hold.Machine);
        Assert.Equal(RunnerProblemKind.SignedOut, hold.Kind);
        Assert.Equal(["billing@devbox", "orders@devbox"], hold.Agents.Select(agent => agent.Name));
        Assert.Equal(3, hold.Waiting);
        Assert.Equal("OAuth token has expired", hold.Message);
        Assert.Equal(Now.AddMinutes(-10), hold.Since);
        Assert.Equal("Claude is signed out on devbox", RunnerHolds.Title(hold));
        Assert.Equal(
            "billing and orders can't take a turn. 3 messages are waiting for them. Nothing is lost. Sign in again on devbox, and Parley starts the work again.",
            RunnerHolds.Body(hold, PersonClock.Utc));
        Assert.Equal("Sign in again", RunnerHolds.Act(hold));
    }

    [Fact]
    public void Each_machine_and_reason_is_its_own_banner()
    {
        var holds = RunnerHolds.From(
        [
            ("shop",
             [Agent("billing@devbox", Held(RunnerProblemKind.SignedOut)),
              Agent("orders@server", Held(RunnerProblemKind.UsageLimit, resets: Now.AddHours(2))),
              Agent("stock@server", Held(RunnerProblemKind.OutOfCredit))],
             []),
        ]);

        Assert.Equal(
            ["SignedOut@devbox", "OutOfCredit@server", "UsageLimit@server"],
            holds.Select(hold => hold.Key));
        Assert.Equal("Claude reached a usage limit on server", RunnerHolds.Title(holds[2]));
        Assert.EndsWith("14:00. Nothing needs doing.", RunnerHolds.Body(holds[2], PersonClock.Utc), StringComparison.Ordinal);
        Assert.Contains("Add credit to the account Claude uses on server", RunnerHolds.Body(holds[1], PersonClock.Utc), StringComparison.Ordinal);
    }

    [Fact]
    public void An_agent_several_projects_serve_is_named_once_and_owes_what_it_owes_in_each()
    {
        var identity = AgentIdentity.TryRead("0f8fad5b-d9cb-469f-a165-70867728950e", out var read) ? read : default;

        var hold = Assert.Single(RunnerHolds.From(
        [
            ("alpha", [Agent("billing@devbox", Held(RunnerProblemKind.SignedOut), identity: identity)], [Edge("human-user@alpha", "billing@devbox", 1)]),
            ("beta", [Agent("billing@devbox", Held(RunnerProblemKind.SignedOut), identity: identity)], [Edge("human-user@beta", "billing@devbox", 1)]),
        ]));

        var agent = Assert.Single(hold.Agents);

        Assert.Equal(2, agent.Owes);
        Assert.Equal(["alpha", "beta"], agent.Projects.Select(project => project.Project));
    }

    [Fact]
    public void The_person_Parley_and_a_retired_agent_are_never_in_a_banner()
    {
        Assert.Empty(RunnerHolds.From(
        [
            ("shop",
             [Agent("billing@devbox", Held(RunnerProblemKind.SignedOut), status: AgentStatus.Retired),
              Agent("parley-facilitator@shop", Held(RunnerProblemKind.SignedOut), adapter: "parley-facilitator")],
             []),
        ]));
    }

    [Fact]
    public void What_the_runner_said_is_drawn_on_one_line_with_nothing_that_reorders_it()
    {
        var hold = Assert.Single(RunnerHolds.From(
            [("shop", [Agent("billing@devbox", Held(RunnerProblemKind.SignedOut, "expired‮niged\nrun /login"))], [])]));

        Assert.DoesNotContain('‮', hold.Message);
        Assert.DoesNotContain('\n', hold.Message);
    }

    [Fact]
    public void A_held_agent_reads_by_its_reason_ahead_of_refused_permissions_and_after_a_stop()
    {
        var owed = Edge("human-user@shop", "billing@devbox", 5);

        var held = Assert.Single(WorkNow.Build(
            [new WorkInput("shop", [Agent("billing@devbox", Held(RunnerProblemKind.SignedOut) with { LastPermissionDenials = 2 })], Read(owed), null, [owed])],
            Now).Working);

        Assert.Equal("can't sign in to Claude", held.Stalled!.Reason);
        Assert.True(held.Stalled.Alarm);
        Assert.Equal(RunnerProblemKind.SignedOut, held.Stalled.Runner!.Kind);
        Assert.Equal("OWES 1 · CAN'T SIGN IN", held.Stalled.Tag);

        // A turn would fail the same way, and Parley starts it again by itself once Claude works.
        Assert.Null(held.Offers.Turn);
        Assert.NotNull(Assert.Single(WorkNow.Build(
            [new WorkInput("shop", [Agent("billing@devbox", Held(RunnerProblemKind.SignedOut) with { Problem = null })], Read(owed), null, [owed])],
            Now).Working).Offers.Turn);

        var stopped = Assert.Single(WorkNow.Build(
            [new WorkInput("shop", [Agent("billing@devbox", Held(RunnerProblemKind.SignedOut), stopped: Now)], [], null, [owed])],
            Now).Working);

        Assert.Equal("stopped by you", stopped.Stalled!.Reason);
        Assert.Null(stopped.Stalled.Runner);
    }

    [Fact]
    public void The_reason_is_the_agents_state_on_every_list()
    {
        Assert.Equal("■ can't sign in to Claude", Activities.Now(Agent("billing@devbox", Held(RunnerProblemKind.SignedOut)), Now).Words);
        Assert.Equal("■ Claude is out of credit", Activities.Now(Agent("billing@devbox", Held(RunnerProblemKind.OutOfCredit)), Now).Words);

        // A turn running now is the proof that the runner works, whatever an older report said.
        Assert.True(Activities.Now(Agent("billing@devbox", Held(RunnerProblemKind.SignedOut) with { RunningSince = Now }), Now).Working);
    }

    [Fact]
    public void Start_everything_starts_only_what_can_start_and_says_what_becomes_of_the_rest()
    {
        var owed = new[]
        {
            Edge("human-user@shop", "website@devbox", 1),
            Edge("human-user@shop", "billing@devbox", 2),
            Edge("human-user@shop", "inventory@devbox", 3),
        };
        var stalled = WorkNow.Stalled(
            [new WorkInput(
                "shop",
                [Agent("website@devbox", Idle, AgentPresence.Startable),
                 Agent("billing@devbox", Held(RunnerProblemKind.SignedOut)),
                 Agent("inventory@devbox", Idle, AgentPresence.Startable, stopped: Now)],
                Read(owed),
                null,
                owed)],
            Now);

        var plan = StartEverything.Plan(stalled);

        Assert.Equal(
            [("website@devbox", StartWill.StartsNow), ("billing@devbox", StartWill.WaitsForRunner), ("inventory@devbox", StartWill.StaysStopped)],
            plan.Select(line => (line.Agent.Name, line.Will)));
        Assert.Equal(1, StartEverything.Starts(plan));
        Assert.Equal("Start 1 agent now", StartEverything.Button(1));
        Assert.Equal("website@devbox starts now (1 waiting).", StartEverything.Says(plan[0]));
        Assert.Equal("billing@devbox starts once you sign in to Claude on devbox (1 waiting).", StartEverything.Says(plan[1]));
        Assert.Equal("inventory@devbox stays stopped, as you asked. Start it on its own card.", StartEverything.Says(plan[2]));
        Assert.Equal(new ActIn("shop", "website@devbox"), plan[0].StartIn);
        Assert.Null(plan[1].StartIn);
    }

    [Fact]
    public async Task A_press_whose_project_has_left_the_list_says_nothing_was_asked_and_a_line_it_does_not_start_is_left_to_its_words()
    {
        // Must fail against the press passing over a project it cannot find (PressAsync returning null there): the terminal
        // then said the line's own words, "website@devbox starts now", of an agent nothing was asked to start (lens 3 on
        // 221e785f).
        var owed = new[] { Edge("human-user@shop", "website@devbox", 1), Edge("human-user@shop", "billing@devbox", 2) };
        var plan = StartEverything.Plan(WorkNow.Stalled(
            [new WorkInput(
                "shop",
                [Agent("website@devbox", Idle, AgentPresence.Startable), Agent("billing@devbox", Held(RunnerProblemKind.SignedOut))],
                Read(owed),
                null,
                owed)],
            Now));
        using var directory = new BrokerDirectory(
            [new ProjectSettings(ProjectName.Create("warehouse"), string.Empty, "http://127.0.0.1:1", null)],
            _ => throw new InvalidOperationException("No broker is reached for a project that has left the list."));

        var gone = await StartEverything.PressAsync(directory, plan[0], "a test", TestContext.Current.CancellationToken);
        var held = await StartEverything.PressAsync(directory, plan[1], "a test", TestContext.Current.CancellationToken);

        Assert.Equal(new StartSaid(false, StartEverything.ProjectGone), gone);
        Assert.Null(held);
    }

    [Fact]
    public void Start_everything_lists_an_agent_running_outside_Parley_as_left_alone_and_starts_nothing_of_it()
    {
        var owed = new[]
        {
            Edge("human-user@shop", "website@devbox", 1),
            Edge("human-user@shop", "inventory@devbox", 2),
            Edge("human-user@shop", "orders@devbox", 3),
        };
        var stalled = WorkNow.Stalled(
            [new WorkInput(
                "shop",
                [Agent("website@devbox", Idle, AgentPresence.Startable),
                 Agent("inventory@devbox", Idle) with { OpenOutside = true },
                 Agent("orders@devbox", Idle) with { Unsupervised = true }],
                Read(owed),
                null,
                owed)],
            Now);

        var plan = StartEverything.Plan(stalled);

        Assert.Equal(
            [("website@devbox", StartWill.StartsNow), ("inventory@devbox", StartWill.Outside), ("orders@devbox", StartWill.Outside)],
            plan.Select(line => (line.Agent.Name, line.Will)));
        Assert.Equal(1, StartEverything.Starts(plan));
        Assert.Equal(
            "inventory@devbox is left alone: no node here runs its process (1 waiting).",
            StartEverything.Says(plan[1]));
        Assert.Null(plan[1].StartIn);
    }

    [Fact]
    public void A_reason_held_for_an_agent_that_is_not_running_is_no_banner_and_the_agent_is_offered_its_start()
    {
        // The person stopped billing, and the turn that failed while the stop waited reported the reason again; stock was
        // stopped with its reason still held.
        var billing = Agent("billing@devbox", Held(RunnerProblemKind.SignedOut), AgentPresence.Startable);
        var stock = Agent("stock@devbox", Held(RunnerProblemKind.SignedOut), stopped: Now);
        var owed = new[] { Edge("human-user@shop", "billing@devbox", 1) };

        Assert.Empty(RunnerHolds.From([("shop", [billing, stock], owed)]));
        Assert.Null(RunnerHolds.HeldBy(billing));
        Assert.Null(RunnerHolds.HeldBy(stock));
        Assert.NotNull(RunnerHolds.HeldBy(Agent("orders@devbox", Held(RunnerProblemKind.SignedOut))));

        var line = Assert.Single(StartEverything.Plan(WorkNow.Stalled([new WorkInput("shop", [billing], Read(owed), null, owed)], Now)));

        Assert.Equal(StartWill.StartsNow, line.Will);
        Assert.Null(line.Agent.Stalled?.Runner);
    }

    [Fact]
    public void Only_an_agent_whose_node_reports_it_working_with_nothing_holding_it_works_again()
    {
        Assert.True(RunnerHolds.WorksAgain(Agent("billing@devbox", Idle)));

        // Its node went, taking the reason with it: still attached, but nobody reports its turns.
        Assert.False(RunnerHolds.WorksAgain(Agent("billing@devbox", Idle with { Reported = false })));
        Assert.False(RunnerHolds.WorksAgain(Agent("billing@devbox", null)));
        Assert.False(RunnerHolds.WorksAgain(Agent("billing@devbox", Held(RunnerProblemKind.SignedOut))));
        Assert.False(RunnerHolds.WorksAgain(Agent("billing@devbox", Idle, AgentPresence.Startable)));
        Assert.False(RunnerHolds.WorksAgain(Agent("billing@devbox", Idle, stopped: Now)));

        // Retired, which takes the reason away and leaves the process running: not Claude working again.
        Assert.False(RunnerHolds.WorksAgain(Agent("billing@devbox", Idle, status: AgentStatus.Retired)));
    }

    [Fact]
    public void The_line_after_a_banner_goes_names_who_were_restarted()
    {
        var hold = Assert.Single(RunnerHolds.From(
            [("shop", [Agent("billing@devbox", Held(RunnerProblemKind.SignedOut)), Agent("orders@devbox", Held(RunnerProblemKind.SignedOut))],
              [Edge("human-user@shop", "billing@devbox", 1), Edge("human-user@shop", "orders@devbox", 2), Edge("human-user@shop", "orders@devbox", 3)])]));

        Assert.Equal(
            "Signed in on devbox. billing and orders were restarted and are collecting their 3 messages.",
            RunnerHolds.Done(hold));
    }

    // SPEC.md §11.6: a running agent whose runner cannot take turns says that reason instead of anything but working. The
    // terminal's group headings and `parley agents` read it from Standing.Join, which said "idle" (review, lens 1 run 3 on
    // cb0a8bd1).
    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, 0)]
    [InlineData(0, 1)]
    public void A_list_gives_a_held_agent_its_runners_reason_whatever_its_last_turn_left(int background, int refused)
    {
        var turns = Held(RunnerProblemKind.UsageLimit, resets: Now.AddHours(2)) with
        {
            BackgroundTasks = background,
            LastPermissionDenials = refused,
        };

        var row = Assert.Single(Standing.Join([Agent("billing@devbox", turns)], new HashSet<string>(), "parley-console", "devbox"));

        // No reset time in it, so the agents one reason holds share one heading; the row beside it says when.
        Assert.Equal(RunnerHolds.UsageLimitReason, row.Standing);
        Assert.True(row.Held);
    }

    [Fact]
    public void A_list_says_working_of_a_held_agent_whose_turn_runs_and_says_no_reason_of_a_stopped_one()
    {
        var working = Held(RunnerProblemKind.SignedOut) with { RunningSince = Now.AddMinutes(-1) };

        var rows = Standing.Join(
            [Agent("billing@devbox", working), Agent("orders@devbox", Held(RunnerProblemKind.SignedOut), stopped: Now)],
            new HashSet<string>(),
            "parley-console",
            "devbox");

        Assert.Equal(Standing.Working, rows.Single(r => r.Name == "billing@devbox").Standing);
        Assert.False(rows.Single(r => r.Name == "billing@devbox").Held);
        Assert.Equal(Standing.Freezing, rows.Single(r => r.Name == "orders@devbox").Standing);
        Assert.False(rows.Single(r => r.Name == "orders@devbox").Held);
    }

    // The Inbox chip on both surfaces said "Idle" or "Background work ... carries on when that work finishes" of an agent
    // Claude could not run (review, lens 1 run 1 on 22906267).
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void The_inbox_chip_says_claude_cannot_work_and_why(int background)
    {
        var turns = Held(RunnerProblemKind.OutOfCredit) with { BackgroundTasks = background };

        var standing = InFlightStanding.From(Agent("billing@devbox", turns), [], 1);

        Assert.Equal(AgentState.CannotWork, standing.State);
        Assert.Equal("Claude is out of credit", standing.Chip);
        Assert.Contains(RunnerHolds.OutOfCreditReason, standing.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("carries on", standing.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void The_inbox_chip_says_working_while_a_turn_runs_and_says_nothing_of_a_stopped_agents_runner()
    {
        var working = Held(RunnerProblemKind.SignedOut) with { RunningSince = Now.AddMinutes(-1) };

        Assert.Equal(AgentState.Working, InFlightStanding.From(Agent("billing@devbox", working), [], 1).State);
        Assert.Equal(
            AgentState.Stopped,
            InFlightStanding.From(Agent("billing@devbox", Held(RunnerProblemKind.SignedOut), stopped: Now), [], 1).State);
    }

    // A project whose owed work was cut short was called unread, so the page said its agents were not started while the press
    // started them (lens 1 on e987f1aa). Only one whose agents could not be read is.
    [Fact]
    public void Only_a_project_whose_agents_could_not_be_read_is_named_as_unread()
    {
        var inputs = new[]
        {
            new WorkInput("shop", [Agent("billing@devbox", Held(RunnerProblemKind.SignedOut))], [], "Only 100 of the 150 exchanges were read."),
            new WorkInput("depot", null, [], "The broker did not answer."),
            new WorkInput("yard", [], [], null),
        };

        Assert.Equal(["depot"], StartEverything.UnreadProjects(inputs));
    }

    // While one project's agents are not known no agent anywhere is started, and the plan said only that project's were held
    // back, giving every other agent its row's reason instead (lens 3 on 458b3b5d).
    [Fact]
    public void Start_everything_says_an_agent_is_not_started_because_a_project_could_not_be_read()
    {
        var owed = Edge("human-user@shop", "website@devbox", 1);
        var plan = StartEverything.Plan(WorkNow.Stalled(
            [new WorkInput("shop", [Agent("website@devbox", Idle, AgentPresence.Startable)], Read(owed), null, [owed]),
             new WorkInput("depot", null, [], "The broker did not answer.")],
            Now));

        var line = Assert.Single(plan);

        Assert.Equal(0, StartEverything.Starts(plan));
        Assert.Equal("website@devbox is not started: depot could not be read, so it may be stopped there (1 waiting).", StartEverything.Says(line));
        Assert.Equal(
            "depot could not be read, so this starts no agent: any of them may be stopped there.",
            StartEverything.Unread(StartEverything.UnreadProjects([new WorkInput("depot", null, [], "x")]), unlisted: false));
    }
}
