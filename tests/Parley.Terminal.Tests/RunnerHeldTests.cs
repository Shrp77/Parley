using Grpc.Net.Client;
using Parley.Client;
using Parley.Client.Views;
using Parley.Configuration;
using Parley.Core;
using Terminal.Gui.Input;
using Terminal.Gui.Views;
using Xunit;

namespace Parley.Terminal.Tests;

/// <summary>
/// The terminal when Claude cannot take turns on a machine (feature 049, FR-012): a line above the agents saying so, the
/// reason on each agent's row, and Alt+l for what to do.
/// </summary>
[Integration]
public sealed class RunnerHeldTests
{
    private static AgentRecord Agent(string name, TurnStanding turns) =>
        new AgentRecord(AgentName.Create(name), "mcp", AgentTier.Pull, "/srv", null, null, true, AgentStatus.Active,
            null, AgentPresence.Running) with { Turns = turns };

    private static TurnStanding SignedOut(string message = "OAuth token has expired") =>
        new(true, null, DateTimeOffset.UtcNow.AddMinutes(-1), false, 0,
            Problem: RunnerProblem.Create(RunnerProblemKind.SignedOut, message, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));

    private static IReadOnlyList<RunnerHold> Holds(params AgentRecord[] agents) =>
        RunnerHolds.From([("alpha", agents, [])]);

    [Fact]
    public void The_line_above_the_agents_says_the_machine_and_the_key_and_each_row_says_why()
    {
        var region = new AgentsRegion();
        var agents = new[] { Agent("billing@devbox", SignedOut()), Agent("orders@devbox", SignedOut()) };

        region.Holds = Holds(agents);
        region.Show(agents, NodeCatalogue.Empty, null);

        var rows = Drawn.Rows(region.List).Select(row => row.TrimEnd()).ToList();

        Assert.StartsWith("! Claude is signed out on devbox: billing and orders can't take a turn.", rows[0], StringComparison.Ordinal);
        Assert.EndsWith("Sign in again (Alt+l)", rows[0], StringComparison.Ordinal);
        Assert.Contains(rows, row => row.StartsWith("  [ ] billing@devbox  — can't sign in to Claude", StringComparison.Ordinal));

        // The line is no agent, so the cursor never rests on it.
        Assert.Equal("billing@devbox", region.Selected?.Name);
    }

    [Fact]
    public void An_agent_that_is_not_set_up_is_said_the_same_way_with_the_command_on_its_own_line()
    {
        var region = new AgentsRegion();
        var agent = Agent("billing@devbox", new TurnStanding(
            true, null, DateTimeOffset.UtcNow.AddMinutes(-1), true, 0,
            Setup: SetupProblem.Create(SetupProblemKind.OldFormat, "C:/src/billing/.mcp.json"))) with
        {
            Presence = AgentPresence.Startable,
        };
        var edge = new WaitingEdge(AgentName.Create("human-user@alpha"), agent.Name, 1);

        region.Holds = SetupHolds.From([("alpha", [agent], [edge])]);
        region.Show([agent], NodeCatalogue.Empty, null);

        var rows = Drawn.Rows(region.List).Select(row => row.TrimEnd()).ToList();

        Assert.StartsWith("! billing’s setup is out of date on devbox: billing can’t work until this is fixed.", rows[0], StringComparison.Ordinal);
        Assert.EndsWith("What to do (Alt+l)", rows[0], StringComparison.Ordinal);
        Assert.Contains("its setup is out of date", rows);
        Assert.Contains("  [ ] billing@devbox  — its setup is out of date · owes 1", rows);
        Assert.Contains("       parley repair billing", RunnerHelpView.Lines(region.Holds, Parley.Client.Rendering.PersonClock.Utc));
        Assert.Equal("parley repair billing", RunnerHelpView.OnlyCommand(region.Holds));

        // Two commands are for two machines or two reasons, so neither is copied as if it were the one.
        Assert.Null(RunnerHelpView.OnlyCommand([.. region.Holds, .. Holds(Agent("orders@laptop", SignedOut("expired")))]));
    }

    [Fact]
    public async Task Alt_l_opens_what_to_do_and_is_offered_only_while_a_machine_is_held()
    {
        using var driving = Driving.Open();
        using var directory = new BrokerDirectory(
            [new ProjectSettings(ProjectName.Create("alpha"), string.Empty, "http://127.0.0.1:1", null)],
            _ => GrpcChannel.ForAddress("http://127.0.0.1:1"));
        using var shell = new Shell(directory);

        driving.Show(shell);
        await Walking.GoAsync(shell, Viewing.Project);

        var working = Agent("billing@devbox", new TurnStanding(true, null, DateTimeOffset.UtcNow, true, 0));

        shell.Agents.Holds = [];
        shell.Agents.Show([working], NodeCatalogue.Empty, null);
        shell.Focus(2);

        Assert.DoesNotContain(shell.Actions(), a => a.Label == RunnerHelpView.Heading);

        var held = Agent("billing@devbox", SignedOut("expired‮\nrun /login"));

        shell.Agents.Holds = Holds(held);
        shell.Agents.Show([held], NodeCatalogue.Empty, null);

        Assert.Contains(shell.Actions(), a => a.Label == RunnerHelpView.Heading);

        driving.Press(Key.L.WithAlt);

        var view = Assert.IsType<RunnerHelpView>(shell.RunnerHelpShown);

        Assert.Equal("Sign in to Claude on devbox", view.Title);
        Assert.Contains("       " + RunnerHolds.SignInCommand, view.Shown);
        Assert.Contains("    billing: nothing waiting", view.Shown);

        // What Claude said is somebody else's words: on one line, with nothing that reorders it.
        var said = Assert.Single(view.Shown, line => line.StartsWith("  Claude said: ", StringComparison.Ordinal));
        Assert.DoesNotContain('‮', said);

        Prompting.Close(driving.App, shell.RunnerHelpSession);
    }

    [Theory]
    [InlineData(80)]
    [InlineData(120)]
    public void Every_word_of_a_step_is_drawn_however_narrow_the_terminal(int columns)
    {
        using var driving = Driving.Open(columns, 40);
        var hold = SetupHolds.Of(
            AgentName.Create("billing@devbox"), SetupProblem.Create(SetupProblemKind.FolderMissing, "C:/src/" + new string('b', 90)), 2);
        driving.Show(new Window());
        var (view, token) = RunnerHelpView.Open(driving.App, [hold], _ => { });

        driving.App.LayoutAndDraw();

        var drawn = string.Join(' ', driving.Text().Split('\n').Select(row => row.Trim().Trim('│', '║', '┃', ' ')));
        Assert.Contains(
            "in the folder where billing is now and run this.",
            string.Join(' ', drawn.Split(' ', StringSplitOptions.RemoveEmptyEntries)),
            StringComparison.Ordinal);
        Assert.Contains("       parley enroll .", view.Shown);

        Prompting.Close(driving.App, token);
    }

    [Fact]
    public void With_nothing_held_the_dialog_says_Claude_can_work()
    {
        Assert.Equal(
            ["Nothing to do: Claude can take turns, and every agent that is read is set up."],
            RunnerHelpView.Lines([], Parley.Client.Rendering.PersonClock.Utc));
    }
}
