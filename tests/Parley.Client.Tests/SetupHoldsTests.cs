using Parley.Client.Seating;
using Parley.Client.Rendering;
using Parley.Client.Views;
using Parley.Core;
using Xunit;

namespace Parley.Client.Tests;

/// <summary>
/// When an agent's checkout is not set up, every surface says why, in the words the owner approved, and the one thing that
/// fixes it (feature 065).
/// </summary>
[Unit]
public sealed class SetupHoldsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 9, 20, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Since = new(2026, 12, 16, 9, 41, 0, TimeSpan.Zero);

    private const string File = "C:/src/billing/.mcp.json";

    private static SetupProblem Wrong(SetupProblemKind kind = SetupProblemKind.OldFormat, string path = File, string detail = "") =>
        SetupProblem.Create(kind, path, detail, Since);

    private static AgentRecord Agent(
        string name,
        SetupProblem? setup,
        AgentPresence presence = AgentPresence.Startable,
        DateTimeOffset? stopped = null,
        AgentStatus status = AgentStatus.Active,
        AgentIdentity identity = default,
        bool read = true) =>
        new(AgentName.Create(name), "mcp", AgentTier.Full, null, null, null, presence == AgentPresence.Running, status,
            Presence: presence, Turns: new TurnStanding(true, null, Now.AddHours(-1), true, 0, Setup: setup, SetupRight: read && setup is null), HeldUtc: stopped, HeldFor: stopped is null ? null : HoldReason.Person, Identity: identity);

    private static WaitingEdge Edge(string waitedOn, long exchange, string waiter = "human-user@shop") =>
        new(AgentName.Create(waiter), AgentName.Create(waitedOn), exchange);

    private static WaitingEdge[] Five(string agent = "billing@devbox") => [.. Enumerable.Range(1, 5).Select(id => Edge(agent, id))];

    private static OwedWork[] Read(params WaitingEdge[] edges) =>
        [.. edges.Select(e => new OwedWork(e.ExchangeId, e.WaitedOn, "returns", "Refund the order", Now.AddMinutes(-e.ExchangeId), false, Request: e.ExchangeId * 10))];

    private static WorkingAgent Stalled(AgentRecord agent, params WaitingEdge[] edges) =>
        Assert.Single(WorkNow.Stalled([new WorkInput("shop", [agent], Read(edges), null, edges)], Now));

    [Fact]
    public void One_renamed_on_its_machine_is_repaired_by_the_name_it_has_there_and_the_steps_say_so()
    {
        var renamed = SetupProblem.Create(SetupProblemKind.OldFormat, File, since: Since, calledThere: "invoicing");
        var hold = Assert.Single(SetupHolds.From([("shop", [Agent("billing@devbox", renamed), Agent("orders@devbox", Wrong())], Five())]));
        var (steps, command) = hold.Steps(PersonClock.Utc);

        Assert.Equal("parley repair invoicing orders", command);
        Assert.EndsWith("billing is now called invoicing there.", steps[0], StringComparison.Ordinal);
        Assert.Equal(
            "On devbox, run `parley repair invoicing`. billing is now called invoicing there.",
            SetupHolds.InOneLine(AgentName.Create("billing@devbox"), renamed));

        // A command is made of it, so what is not a name is not taken.
        Assert.Empty(SetupProblem.Create(SetupProblemKind.OldFormat, File, calledThere: "x; rm -rf").CalledThere);
    }

    [Fact]
    public void The_banner_and_its_steps_say_what_the_owner_approved()
    {
        var hold = Assert.Single(SetupHolds.From([("shop", [Agent("billing@devbox", Wrong())], Five())]));
        var (steps, command) = hold.Steps(PersonClock.Utc);

        Assert.Equal("billing’s setup is out of date on devbox", hold.Title);
        Assert.Equal(
            "billing can’t work until this is fixed. 5 messages are waiting for it. Nothing is lost. Run one command on devbox, "
            + "and Parley starts the work again.",
            hold.Body(PersonClock.Utc));
        Assert.Equal("What to do", hold.Act);
        Assert.Equal("Fix billing’s setup on devbox", hold.DialogTitle);
        Assert.Equal(
            $"The file {File} is in an old format that Parley no longer accepts, so billing can’t collect its messages.", hold.Why);
        Assert.Equal([File], hold.Paths);
        Assert.Equal("Since 09:41 on 16 Dec. Nothing is lost: Parley keeps all 5 until billing answers them.", hold.Standing(PersonClock.Utc));
        Assert.Equal(
            [
                "On devbox, open a terminal and run this. It puts the file right, then starts billing.",
                "That’s all. billing picks up its 5 messages. There is nothing to press here.",
            ],
            steps);
        Assert.Equal("parley repair billing", command);
        Assert.Equal(
            "To keep it fixed, commit .mcp.json in that folder when you can. Until then, a checkout can bring the old file back.", hold.Keep);
        Assert.Equal("billing’s setup is right again on devbox. Parley is starting it for its 5 messages.", hold.Done());
        Assert.Equal("Run this on devbox. It puts the setup right and starts billing.", SetupHolds.Brief(hold));
    }

    [Theory]
    [InlineData(SetupProblemKind.OldFormat, "Run one command on devbox, and Parley starts the work again.")]
    [InlineData(SetupProblemKind.FileUnreadable, "Put one file right on devbox, and Parley starts the work again.")]
    [InlineData(SetupProblemKind.FolderMissing, "If you moved the folder, one command puts this right.")]
    [InlineData(SetupProblemKind.FolderUnreadable, "What to do says how to put it right on devbox. Parley starts the work again after that.")]
    [InlineData(SetupProblemKind.OtherFolder, "What to do says how to put it right on devbox. Parley starts the work again after that.")]
    public void The_banner_promises_only_what_its_command_does(SetupProblemKind kind, string ending) =>
        Assert.EndsWith(
            ending,
            SetupHolds.Body(SetupHolds.Of(AgentName.Create("billing@devbox"), SetupProblem.Create(kind, File), owes: 0), PersonClock.Utc),
            StringComparison.Ordinal);

    [Fact]
    public void A_file_another_program_has_open_is_not_to_be_fixed_or_deleted_and_needs_no_command()
    {
        var hold = SetupHolds.Of(AgentName.Create("billing@devbox"), SetupProblem.Create(SetupProblemKind.FileHeld, File), owes: 2);
        var (steps, command) = SetupHolds.Steps(hold);
        var all = string.Join(' ', [SetupHolds.Title(hold), SetupHolds.Body(hold, PersonClock.Utc), SetupHolds.Why(hold), .. steps]);

        Assert.Null(command);
        Assert.StartsWith("billing’s setup is held open by another program on devbox", all, StringComparison.Ordinal);
        Assert.Contains("close the program that has that file open", all, StringComparison.Ordinal);
        Assert.DoesNotContain("delete", all, StringComparison.Ordinal);
        Assert.DoesNotContain("parley repair", all, StringComparison.Ordinal);
    }

    [Fact]
    public void A_settings_name_that_is_an_instruction_is_not_said_as_one()
    {
        string Why(string detail) => SetupHolds.Why(SetupHolds.Of(
            AgentName.Create("billing@devbox"), SetupProblem.Create(SetupProblemKind.RefusedSetting, File, detail), owes: 0));

        Assert.Contains("sets PARLEY_NODE_CONFIG, which", Why("PARLEY_NODE_CONFIG"), StringComparison.Ordinal);
        Assert.Contains("sets something, which", Why("PARLEY_X. To fix this, run: del"), StringComparison.Ordinal);
    }

    [Fact]
    public void Several_agents_held_for_one_reason_are_one_banner_and_one_command()
    {
        var hold = Assert.Single(SetupHolds.From(
            [("shop", [Agent("orders@devbox", Wrong()), Agent("billing@devbox", Wrong())], [Edge("orders@devbox", 1), Edge("billing@devbox", 2)])]));

        Assert.Equal("The setup of billing and orders is out of date on devbox", hold.Title);
        Assert.Equal("parley repair billing orders", hold.Steps(PersonClock.Utc).Command);
        Assert.Empty(hold.Paths);

        // Another reason, or another machine, is another banner.
        Assert.Equal(3, SetupHolds.From(
            [("shop", [Agent("orders@devbox", Wrong()), Agent("billing@devbox", Wrong(SetupProblemKind.NoIdentity)), Agent("stock@laptop", Wrong())], [])]).Count);
    }

    [Fact]
    public void Every_reason_has_its_own_words_and_a_command_only_where_one_helps()
    {
        foreach (var kind in Enum.GetValues<SetupProblemKind>())
        {
            var hold = Assert.Single(SetupHolds.From([("shop", [Agent("billing@devbox", Wrong(kind, detail: "PARLEY_PROJECT"))], Five())]));
            var (steps, command) = hold.Steps(PersonClock.Utc);
            string[] said = [hold.Title, hold.Body(PersonClock.Utc), hold.Why, hold.DialogTitle, SetupHolds.Reason(kind), .. steps, hold.Done()];

            Assert.All(said, words =>
            {
                Assert.NotEmpty(words);
                Assert.DoesNotContain("  ", words, StringComparison.Ordinal);
                Assert.DoesNotContain("..", words, StringComparison.Ordinal);
            });
            Assert.Equal(
                kind is SetupProblemKind.RegistryUnreadable or SetupProblemKind.RunnerSettingsUnreadable or SetupProblemKind.FileHeld, command is null);
            Assert.Equal(SetupHolds.Mends(kind), hold.Keep is not null);
            Assert.Equal(SetupHolds.Mends(kind), SetupHolds.Brief(hold) is not null);
        }

        Assert.Equal(
            Enum.GetValues<SetupProblemKind>().Length - 1, // two kinds of "names another agent" read the same
            Enum.GetValues<SetupProblemKind>().Select(SetupHolds.Reason).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void It_is_never_said_of_an_agent_that_runs_is_stopped_or_is_retired()
    {
        Assert.NotNull(SetupHolds.HeldBy(Agent("billing@devbox", Wrong())));
        Assert.NotNull(SetupHolds.HeldBy(Agent("billing@devbox", Wrong(), AgentPresence.Stranded)));
        Assert.Null(SetupHolds.HeldBy(Agent("billing@devbox", Wrong(), AgentPresence.Running)));
        Assert.Null(SetupHolds.HeldBy(Agent("billing@devbox", Wrong(), stopped: Now)));
        Assert.Null(SetupHolds.HeldBy(Agent("billing@devbox", Wrong(), status: AgentStatus.Retired)));

        // One process serves every project: attached in one, it took its name there, and works.
        Assert.Null(SetupHolds.HeldAcross([Agent("billing@devbox", Wrong()), Agent("billing@devbox", null, AgentPresence.Running)]));
        Assert.Null(SetupHolds.HeldAcross([Agent("billing@devbox", Wrong()), Agent("billing@devbox", null, stopped: Now)]));

        // Retired in one project with a stop still on that row, it is held by its setup in the other.
        Assert.NotNull(SetupHolds.HeldAcross(
            [Agent("billing@devbox", Wrong()), Agent("billing@devbox", null, stopped: Now, status: AgentStatus.Retired)]));
    }

    [Fact]
    public void An_agent_in_two_projects_is_held_once_and_owes_what_waits_in_both()
    {
        var identity = AgentIdentity.Mint();
        var hold = Assert.Single(SetupHolds.From(
        [
            ("shop", [Agent("billing@devbox", Wrong(), identity: identity)], [Edge("billing@devbox", 1)]),
            ("warehouse", [Agent("invoices@devbox", Wrong(), identity: identity)], [Edge("invoices@devbox", 1), Edge("invoices@devbox", 2)]),
        ]));

        Assert.Equal(3, hold.Waiting);
        Assert.Equal(2, Assert.Single(hold.Agents).Projects.Count);
    }

    [Fact]
    public void The_graph_says_the_reason_and_that_there_is_something_to_do()
    {
        var agent = Stalled(Agent("billing@devbox", Wrong()), Five());

        Assert.Equal("its setup is out of date", agent.Stalled?.Reason);
        Assert.Equal("OWES 5 · SEE WHAT TO DO", agent.Stalled?.Tag);
        Assert.True(agent.Stalled?.Alarm);
        Assert.NotNull(agent.Stalled?.Setup);

        // A stop is the person's own, and is said first.
        Assert.Null(Stalled(Agent("billing@devbox", Wrong(), stopped: Now), Five()).Stalled?.Setup);
    }

    [Fact]
    public void Start_everything_says_it_waits_for_its_setup_and_asks_for_it_all_the_same()
    {
        var line = Assert.Single(StartEverything.Plan([Stalled(Agent("billing@devbox", Wrong()), Five())]));

        Assert.Equal(StartWill.WaitsForSetup, line.Will);
        Assert.Equal("billing@devbox starts once its setup is fixed (5 waiting).", StartEverything.Says(line));

        var missing = line.Agent.Stalled! with { Setup = SetupProblem.Create(SetupProblemKind.FolderMissing, "C:/src/billing") };
        Assert.Equal(
            "billing@devbox starts once its folder is found (5 waiting).",
            StartEverything.Says(line with { Agent = line.Agent with { Stalled = missing } }));

        // Its file may have been put right since it was read, and the node reads it again.
        Assert.NotNull(line.StartIn);
        Assert.Equal(0, StartEverything.Starts([line]));
    }

    [Fact]
    public void Every_list_says_the_reason_and_the_chip_does_too()
    {
        var agent = Agent("billing@devbox", Wrong());

        Assert.Equal($"{Activities.StoppedMark} its setup is out of date", Activities.Now(agent, Now).Words);

        var chip = InFlightStanding.From(agent, [], 1);
        Assert.Equal(AgentState.CannotWork, chip.State);
        Assert.Equal("Its setup is out of date", chip.Chip);
        Assert.Contains("The banner at the top says what to do", chip.Detail, StringComparison.Ordinal);

        Assert.Equal(AgentState.NotRunning, InFlightStanding.From(Agent("billing@devbox", null), [], 1).State);
    }

    [Fact]
    public void It_is_past_it_once_a_node_says_the_setup_is_right_and_not_because_it_was_stopped()
    {
        var hold = Assert.Single(SetupHolds.From([("shop", [Agent("billing@devbox", Wrong())], Five())]));
        var billing = Assert.Single(hold.Agents);

        Assert.True(SetupHolds.IsRight(Agent("billing@devbox", null)));
        Assert.False(SetupHolds.IsRight(Agent("billing@devbox", Wrong())));

        // A node that has only just joined has read nothing, which is not the same as nothing being wrong.
        Assert.False(SetupHolds.IsRight(Agent("billing@devbox", null, read: false)));
        Assert.False(SetupHolds.IsRight(Agent("billing@devbox", null, stopped: Now)));
        Assert.True(hold.PastIt(billing, new HashSet<string>([RunnerReading.SetUp("shop", "billing@devbox")], StringComparer.Ordinal)));
        Assert.False(hold.PastIt(billing, new HashSet<string>([RunnerReading.Working("shop", "billing@devbox")], StringComparer.Ordinal)));
    }

    [Theory]
    [InlineData(SetupProblemKind.OldFormat, "On devbox, run `parley repair billing`.")]
    [InlineData(SetupProblemKind.FileUnreadable, "On devbox, fix the file C:/src/billing/.mcp.json, or delete it if nothing else in it matters, and then run `parley repair billing`.")]
    [InlineData(SetupProblemKind.FileHeld, "On devbox, close the program that has the file C:/src/billing/.mcp.json open.")]
    [InlineData(SetupProblemKind.RegistryUnreadable, "On devbox, fix the file C:/src/billing/.mcp.json, or put back a copy that works.")]
    [InlineData(SetupProblemKind.FolderMissing, "or run `parley enroll .` in the folder where it is now.")]
    public void A_restart_that_was_not_made_names_what_to_do_for_that_reason(SetupProblemKind kind, string act)
    {
        var said = SetupHolds.NotRestarted(AgentName.Create("billing@devbox"), Wrong(kind));

        Assert.StartsWith($"billing was not restarted: {SetupHolds.Reason(kind)}, so it could not have worked again.", said, StringComparison.Ordinal);
        Assert.Contains(act, said, StringComparison.Ordinal);
    }

    [Fact]
    public void Settings_that_Antigravity_would_drop_are_one_file_to_fix_for_every_agent_there()
    {
        const string Settings = "C:/Users/someone/.gemini/antigravity-cli/settings.json";
        SetupProblem Dropped() => SetupProblem.Create(
            SetupProblemKind.RunnerSettingsUnreadable, Settings, "the mistake is on line 3 or just before it", since: Since);
        var hold = Assert.Single(SetupHolds.From(
            [("shop", [Agent("orders@devbox", Dropped()), Agent("billing@devbox", Dropped())], [Edge("billing@devbox", 1)])]));
        var (steps, command) = hold.Steps(PersonClock.Utc);

        Assert.Equal("Antigravity’s settings file on devbox can’t be used", hold.Title);
        Assert.Equal(
            "billing and orders can’t work until this is fixed. 1 message is waiting for them. Nothing is lost. "
            + "Put one file right on devbox, and Parley starts the work again.",
            hold.Body(PersonClock.Utc));
        Assert.Equal(
            $"The file {Settings} can’t be used (the mistake is on line 3 or just before it). Antigravity would ignore all of it, your "
            + "permission rules too, and say nothing, so Parley does not start billing and orders.",
            hold.Why);
        Assert.Null(command);
        Assert.Contains("one \\ where a Windows path needs two", steps[0], StringComparison.Ordinal);
        Assert.Contains("offers to overwrite the file, say no", steps[0], StringComparison.Ordinal);
        Assert.Equal(
            "billing was not started: Antigravity’s settings file can’t be used.",
            SetupHolds.NotStarted(AgentName.Create("billing@devbox"), Dropped()));
        Assert.Contains(
            "so it would have worked without your permission rules", SetupHolds.NotRestarted(AgentName.Create("billing@devbox"), Dropped()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("C:/src/billing/.agents/mcp_config.json")]
    [InlineData("C:\\src\\billing\\.agents\\mcp_config.json")]
    public void A_runners_own_file_that_is_missing_is_fixed_by_enrolling_in_the_agents_folder(string file)
    {
        var name = AgentName.Create("billing@devbox");
        var problem = SetupProblem.Create(SetupProblemKind.FileMissing, file, since: Since, calledThere: "invoicing");
        var hold = SetupHolds.Of(name, problem, owes: 2);
        var (steps, command) = SetupHolds.Steps(hold);

        Assert.Equal("parley enroll .", command);
        Assert.Equal($"The file {file} is not there, so billing can’t collect its messages.", hold.Why);

        // The command names no agent, so the name it has on its machine is no part of it.
        Assert.Equal(
            "On devbox, open a terminal in billing’s folder and run this. It writes the file, and Parley starts billing.", steps[0]);
        Assert.Equal("On devbox, run `parley enroll .` in billing’s folder.", SetupHolds.InOneLine(name, problem));
        Assert.Equal("Run this on devbox, in billing’s folder. It puts the setup right and starts billing.", SetupHolds.Brief(hold));
        Assert.Equal(
            "To keep it fixed, commit .agents/mcp_config.json in that folder when you can. Until then, a new checkout will not have it.",
            hold.Keep);
    }

    [Fact]
    public void A_runners_own_file_that_cannot_be_used_is_never_to_be_repaired_or_deleted()
    {
        const string RunnerFile = "C:/src/billing/.agents/mcp_config.json";
        var name = AgentName.Create("billing@devbox");
        var problem = Wrong(SetupProblemKind.FileUnreadable, RunnerFile, "it has no parley server with a command");
        var hold = SetupHolds.Of(name, problem, owes: 0);
        var (steps, command) = SetupHolds.Steps(hold);

        Assert.Equal("parley enroll .", command);
        Assert.Equal(
            $"The file {RunnerFile} can’t be used (it has no parley server with a command), so billing can’t collect its messages.", hold.Why);
        Assert.Equal(
            "On devbox, open a terminal in billing’s folder and run this. It puts the file right, or says what to change in it. "
            + "Once it is right, Parley starts billing.",
            steps[0]);
        Assert.Equal(
            $"On devbox, run `parley enroll .` in billing’s folder, which puts the file {RunnerFile} right or says what to change in it.",
            SetupHolds.InOneLine(name, problem));

        // The file reads well. A list and a notice have only the kind to go by, so their words must be true of it too.
        Assert.Equal("billing was not started: its setup file can’t be used.", SetupHolds.NotStarted(name, problem));
    }

    [Fact]
    public void A_runners_own_file_and_the_usual_one_are_two_banners_with_a_command_each()
    {
        var usual = Wrong(SetupProblemKind.FileMissing);
        var own = Wrong(SetupProblemKind.FileMissing, "C:/src/orders/.agents/mcp_config.json");
        var holds = SetupHolds.From([("shop", [Agent("orders@devbox", own), Agent("billing@devbox", usual)], [])]);

        Assert.Equal(["parley repair billing", "parley enroll ."], holds.Select(hold => hold.Steps(PersonClock.Utc).Command));

        // Every button that opens one is made of the same key.
        Assert.Equal([SetupHolds.KeyFor(usual, "devbox"), SetupHolds.KeyFor(own, "devbox")], holds.Select(hold => hold.Key));
        Assert.NotEqual(holds[0].Key, holds[1].Key);

        var both = Assert.Single(SetupHolds.From([("shop", [Agent("orders@devbox", own), Agent("billing@devbox", own)], [])]));

        Assert.StartsWith("The .agents/mcp_config.json of each of these agents is not there", both.Why, StringComparison.Ordinal);
        Assert.Contains("in the folder of each of them", both.Steps(PersonClock.Utc).Steps[0], StringComparison.Ordinal);
    }

    [Fact]
    public void A_path_that_carries_controls_is_one_neutral_line()
    {
        var hold = SetupHolds.Of(
            AgentName.Create("billing@devbox"), Wrong(path: "C:/src/\u202Egnillib\n/.mcp.json", detail: "bad\u001b[31m"), 1);

        Assert.DoesNotContain(hold.Why, c => char.IsControl(c) || c == '\u202E');
    }
}
