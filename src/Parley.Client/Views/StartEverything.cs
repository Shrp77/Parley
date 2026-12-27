using System.Globalization;
using Parley.Core;

namespace Parley.Client.Views;

/// <summary>What one press of Start everything does to one held-up agent (feature 049, FR-010).</summary>
public enum StartWill
{
    /// <summary>It is started now, as its own Start it would.</summary>
    StartsNow,

    /// <summary>It starts once its runner can take turns again, which the node sees to by itself.</summary>
    WaitsForRunner,

    /// <summary>Its checkout is not set up (feature 065). Its node is asked all the same, and reads the setup again first.</summary>
    WaitsForSetup,

    /// <summary>It stays stopped, because the person stopped it.</summary>
    StaysStopped,

    /// <summary>It is open outside Parley or left running by a node that is gone, so Parley cannot start it.</summary>
    Outside,

    /// <summary>Nothing a start can do moves it, or a start is withheld; its line says why.</summary>
    LeftAlone,
}

/// <summary>One held-up agent, and what Start everything does to it.</summary>
/// <param name="Agent">The agent, as the held-up rule drew it.</param>
/// <param name="Will">What one press does.</param>
public sealed record StartLine(WorkingAgent Agent, StartWill Will)
{
    /// <summary>Gets where it is started, when it is asked for: one whose setup was wrong may have been put right since.</summary>
    public ActIn? StartIn => Will is StartWill.StartsNow or StartWill.WaitsForSetup ? Agent.Offers.Start : null;
}

/// <summary>What came of one start, as a surface says it.</summary>
/// <param name="Asked">Whether its node was asked, and did not answer that it cannot.</param>
/// <param name="Said">What happened, in a sentence.</param>
/// <param name="Setup">Why its checkout stopped it, when that did (feature 065).</param>
/// <param name="Memory">The wait, when the start waits until its machine has memory (feature 078).</param>
public sealed record StartSaid(bool Asked, string Said, SetupProblem? Setup = null, MemoryWait? Memory = null);

/// <summary>
/// Start everything that is held up (feature 049, exchange #196): each held-up agent's own Start it, asked for every one that
/// can start, and nothing else.
/// </summary>
/// <remarks>
/// <para>
/// <b>Decided by the held-up rule and the one decision about offers</b> (<see cref="WorkNow"/>, <see cref="AgentOffers"/>), so an
/// agent is started here only where its own card would offer Start it: never one open outside Parley, one that may be stopped in
/// a project that could not be read, or one whose process runs. One the person stopped is left stopped: they start it by name, on its
/// own card. One whose setup is wrong is asked too, so its node reads
/// the setup again and says what it found.
/// </para>
/// <para>
/// <b>Decided again when pressed</b> (FR-011): a surface plans from what it read when it drew the list, and starts from a
/// plan made at the press, so an agent that has started meanwhile is left alone.
/// </para>
/// <para>
/// <b>It sends, closes and moves nothing.</b> Each agent started takes a turn, which uses the person's Claude allowance, to collect what waits for it.
/// </para>
/// </remarks>
public static class StartEverything
{
    /// <summary>What one press does to each held-up agent, those it starts first.</summary>
    /// <param name="stalled">Every agent the held-up rule draws, alarmed or calm.</param>
    /// <returns>
    /// One line for each alarmed agent, and one for each agent open outside Parley or left running by a node that is gone, which is calm
    /// but owes work a press cannot move; in the order the rule drew them within each kind.
    /// </returns>
    public static IReadOnlyList<StartLine> Plan(IEnumerable<WorkingAgent> stalled)
    {
        ArgumentNullException.ThrowIfNull(stalled);

        return
        [
            .. stalled
                .Where(agent => agent.Stalled is { Alarm: true } or { Mark: Activities.OutsideMark })
                .Select(agent => new StartLine(agent, Will(agent)))
                .OrderBy(line => line.Will),
        ];
    }

    /// <summary>How many one press starts.</summary>
    /// <param name="plan">The plan.</param>
    /// <returns>The count.</returns>
    public static int Starts(IReadOnlyList<StartLine> plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        return plan.Count(line => line.Will == StartWill.StartsNow);
    }

    /// <summary>The button: <c>Start 1 agent now</c>, <c>Start 3 agents now</c>.</summary>
    /// <param name="starts">How many it starts.</param>
    /// <returns>The words.</returns>
    public static string Button(int starts) =>
        starts == 1 ? "Start 1 agent now" : $"Start {starts.ToString(CultureInfo.InvariantCulture)} agents now";

    /// <summary>What the card says above the lines.</summary>
    public const string Lead =
        "Starts each agent below that owes work and can start, so it collects what is waiting. Nothing is sent, closed or moved.";

    /// <summary>The projects whose agents could not be read, so nothing there is started.</summary>
    /// <param name="inputs">What was read of each project.</param>
    /// <returns>Their names, as read: the caller neutralises them for its surface.</returns>
    /// <remarks>
    /// Only a project whose registry was not read, the rule <see cref="WorkNow"/> withholds starts by. One whose owed work
    /// was cut short (more exchanges than are read, a failed graph) still has its agents known and started, so calling it
    /// unread told the person the opposite of what the press did (lens 1 on e987f1aa).
    /// </remarks>
    public static IReadOnlyList<string> UnreadProjects(IEnumerable<WorkInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);

        return [.. inputs.Where(input => input.Agents is null).Select(input => input.Project)];
    }

    /// <summary>What is said of the projects that could not be read or listed, whose agents nobody starts.</summary>
    /// <param name="unread">The projects that could not be read, each already neutralised.</param>
    /// <param name="unlisted">Whether the list of projects could not be read whole.</param>
    /// <returns>The sentence, or null when everything was read.</returns>
    /// <remarks>
    /// One sentence for the web console and the terminal, so both say the same of what they could not see. While one
    /// project's agents are not known no agent anywhere is started, since one process serves every project its agent is in
    /// and it may be stopped there (<see cref="AgentOffers"/>); saying only that project's were held back named the
    /// wrong reason for every other (lens 3 on 458b3b5d).
    /// </remarks>
    public static string? Unread(IReadOnlyList<string> unread, bool unlisted)
    {
        ArgumentNullException.ThrowIfNull(unread);

        var what = (unread.Count > 0, unlisted) switch
        {
            (true, true) => RunnerHolds.Names(unread) + " could not be read, and a project could not be listed",
            (true, false) => RunnerHolds.Names(unread) + " could not be read",
            (false, true) => "A project could not be listed",
            _ => null,
        };

        return what is null ? null : what + ", so this starts no agent: any of them may be stopped there.";
    }

    /// <summary>What is said when nothing is held up, of what could be read.</summary>
    /// <param name="unread">The projects that could not be read, each already neutralised.</param>
    /// <param name="unlisted">Whether the list of projects could not be read whole.</param>
    /// <returns>The sentence: never an all-clear about what was not seen.</returns>
    public static string NothingHeld(IReadOnlyList<string> unread, bool unlisted) =>
        Unread(unread, unlisted) is null ? "Nothing is held up." : "Nothing is held up in what could be read.";

    /// <summary>One line of the card, before the press: <c>website starts now (1 waiting).</c></summary>
    /// <param name="line">The line.</param>
    /// <returns>The words, the agent's name first.</returns>
    public static string Says(StartLine line)
    {
        ArgumentNullException.ThrowIfNull(line);

        var agent = line.Agent;
        var stall = agent.Stalled!;
        var name = HistoryText.Neutralised(agent.Name);
        var waiting = $"({stall.Owes.ToString(CultureInfo.InvariantCulture)}{(stall.Partial ? "+" : "")} waiting)";

        return line.Will switch
        {
            StartWill.StartsNow => $"{name} starts now {waiting}.",
            StartWill.WaitsForRunner => stall.Runner!.Kind switch
            {
                RunnerProblemKind.SignedOut => $"{name} starts once you sign in to Claude on {Machine(agent)} {waiting}.",
                RunnerProblemKind.OutOfCredit => $"{name} starts once Claude has credit on {Machine(agent)} {waiting}.",
                _ => $"{name} starts once Claude's usage limit resets {waiting}.",
            },
            StartWill.WaitsForSetup when stall.Setup is { Kind: SetupProblemKind.FolderMissing } => $"{name} starts once its folder is found {waiting}.",
            StartWill.WaitsForSetup => $"{name} starts once its setup is fixed {waiting}.",
            StartWill.StaysStopped => $"{name} stays stopped, as you asked. Start it on its own card.",
            StartWill.Outside => $"{name} is left alone: no node here runs its process {waiting}.",
            // Its start withheld for a project that could not be read says that, not what its row would otherwise say.
            _ when agent.Offers is { StartWithheld: true, Unknown: { } unknown } =>
                $"{name} is not started: {char.ToLowerInvariant(unknown[0])}{unknown[1..]} {waiting}.",
            _ => $"{name} is left alone: {stall.Reason} {waiting}.",
        };
    }

    /// <summary>Said of an agent whose node was asked to start it. A start reports that a node was asked, never that the agent
    /// runs: whether it attaches and registers is a different question.</summary>
    public const string NodeAsked = "Its node was asked to start it.";

    /// <summary>Said of an agent whose broker asked nothing of a node.</summary>
    public const string NothingAsked =
        "Nothing was asked: it is retired, so reinstate it first, or no node on its machine is running.";

    /// <summary>Said of an agent whose project left the list of projects between the plan and the press.</summary>
    public const string ProjectGone = "Nothing was asked: its project is no longer in this machine's list of projects.";

    /// <summary>A person's Start of one agent, and what it came to: for each agent Start everything starts (FR-011), and for
    /// the web console's Start it on an agent's card.</summary>
    /// <param name="broker">The agent's project's broker.</param>
    /// <param name="agent">The agent, by its name there.</param>
    /// <param name="because">Why, as the surface says it.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether its node was asked, what happened, in a sentence, and what is wrong when its setup stopped it.</returns>
    public static async Task<StartSaid> StartAsync(
        BrokerClient broker, AgentName agent, string because, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(broker);

        var answer = await broker.StartAsync(agent, because, cancellationToken).ConfigureAwait(false);

        return answer.Setup is { } setup ? new StartSaid(false, $"It was not started: {SetupHolds.Reason(setup.Kind)}.", setup)
            : answer.Memory is { } wait ? new StartSaid(true, $"{MemoryHolds.Says(HistoryText.Neutralised(agent.Role), wait)} {MemoryHolds.Next}", Memory: wait)
            : answer.Asked ? new StartSaid(true, NodeAsked)
            : new StartSaid(false, NothingAsked);
    }

    /// <summary>What one press does to one line of a plan made at the press: the one press, for every surface (FR-011).</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="line">The line.</param>
    /// <param name="because">Why, as the surface says it.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether its node was asked and what happened, or null for a line the press does not start, whose words
    /// stay <see cref="Says"/>.</returns>
    /// <remarks>A project gone from the list since the plan was made is said, never passed over or reported as started; a
    /// broker that refuses or does not answer says why.</remarks>
    public static async Task<StartSaid?> PressAsync(
        BrokerDirectory directory, StartLine line, string because, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(line);

        if (line.StartIn is not { } at || !AgentName.TryCreate(at.Name, out var agent))
        {
            return null;
        }

        if (directory.Find(at.Project) is not { } project)
        {
            return new StartSaid(false, ProjectGone);
        }

        var read = await BrokerDirectory.ReadAsync(() =>
            StartAsync(new BrokerClient(directory.ClientFor(project)), agent, because, cancellationToken)).ConfigureAwait(false);

        return read.Problem is { } problem ? new StartSaid(false, problem) : read.Value;
    }

    /// <summary>The machine an agent's name says it runs on.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The machine, neutralised.</returns>
    public static string Machine(WorkingAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return HistoryText.Neutralised(AgentName.TryCreate(agent.Name, out var name) ? name.Machine : agent.Name);
    }

    private static StartWill Will(WorkingAgent agent) => agent switch
    {
        // Ahead of what its own card offers: one press for everything never undoes a stop the person made by name.
        { Offers.Held: true } => StartWill.StaysStopped,
        { Stalled.Setup: not null, Offers.Start: not null } => StartWill.WaitsForSetup,
        { Offers.Start: not null } => StartWill.StartsNow,
        { Stalled.Runner: not null } => StartWill.WaitsForRunner,
        { Stalled.Mark: Activities.OutsideMark } => StartWill.Outside,
        _ => StartWill.LeftAlone,
    };
}
