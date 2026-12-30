using System.Globalization;
using Parley.Client.Rendering;
using Parley.Core;

namespace Parley.Client.Views;

/// <summary>What a participant is doing, as far as the broker can say.</summary>
public enum Doing
{
    /// <summary>Nothing is running it.</summary>
    NotRunning = 1,

    /// <summary>Running, and none of the states below.</summary>
    Running = 2,

    /// <summary>A turn is running for it right now (SPEC.md §11.6).</summary>
    Working = 3,

    /// <summary>It asked another participant something in this conversation and is waiting for the answer, or its start or turn
    /// waits until its machine has memory for it (feature 078).</summary>
    Waiting = 4,

    /// <summary>The person stopped it, or its last turn ended after it picked up work in this conversation that it still owes.</summary>
    Stopped = 5,

    /// <summary>
    /// Running only as a process Parley did not start — somebody opened it in an editor — so no node can give it a turn
    /// (SPEC.md §11.7). It reads what is waiting when somebody prompts it there.
    /// </summary>
    Outside = 6,

    /// <summary>
    /// Its turn ended while sub-agents or commands it started in the background still run (SPEC.md §11.6). Not idle: it
    /// begins a turn of its own when one finishes.
    /// </summary>
    Background = 7,

    /// <summary>Its runner cannot take turns: Claude is signed out, out of credit or at its usage limit (SPEC.md §11.6,
    /// feature 049), or its checkout is not set up (feature 065). Said instead of anything but working.</summary>
    Held = 8,
}

/// <summary>One participant's activity.</summary>
/// <param name="Doing">What it is doing.</param>
/// <param name="Since">When that began: the turn's start when working, its end when stopped; null otherwise.</param>
/// <param name="PermissionDenials">Tool calls its last turn had refused for want of permission, when stopped.</param>
/// <param name="WaitingOn">Who it is waiting on, when waiting.</param>
/// <param name="BackgroundTasks">How many background tasks it has running, when working or waiting on its own background work.</param>
/// <param name="Problem">When <see cref="Doing.Held"/>: why its runner cannot take turns.</param>
/// <param name="Setup">When <see cref="Doing.Held"/>: what is wrong with its checkout, when that is the reason instead.</param>
/// <param name="Left">
/// When <see cref="Doing.Outside"/>: a node that is gone started it, rather than somebody opening it in an editor (SPEC.md §11.1).
/// </param>
/// <param name="Tasks">Each of those background tasks that its node named, or null when it has none running.</param>
/// <param name="Memory">When <see cref="Doing.Waiting"/>: the memory it waits for, when it waits on that and not on somebody.</param>
/// <param name="ByYou">When <see cref="Doing.Stopped"/>: the person stopped it, rather than its turn ending with work still owed.</param>
public sealed record Activity(
    Doing Doing,
    DateTimeOffset? Since = null,
    int PermissionDenials = 0,
    AgentName? WaitingOn = null,
    int BackgroundTasks = 0,
    bool Left = false,
    RunnerProblem? Problem = null,
    SetupProblem? Setup = null,
    IReadOnlyList<BackgroundTask>? Tasks = null,
    MemoryWait? Memory = null,
    bool ByYou = false);

/// <summary>What a list of agents says about one.</summary>
/// <param name="Words">What it is doing.</param>
/// <param name="Rank">Where it sorts, lower first: working, then stopped, then the rest.</param>
/// <param name="Working">Whether a turn is running for it.</param>
/// <param name="Mark">
/// The mark that stands for what it is doing, whether or not <paramref name="Words"/> begins with it: the web console's
/// agents list draws the mark alone where the words do not fit (feature 042), so a state is never told by its wording.
/// </param>
/// <param name="AsAsked">Whether it is stopped because the person stopped it, which is no trouble to draw their eye to.</param>
public sealed record AgentNow(string Words, int Rank, bool Working = false, string Mark = Activities.NotRunningMark, bool AsAsked = false);

/// <summary>
/// Derives what each participant in a conversation is doing, and how both surfaces say it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Working means a turn is running, and nothing else.</b> "Picked up and not answered" is what an agent mid-task and an
/// agent that has stopped both look like; the node knows the difference and says so (§11.6). An agent whose turns nobody reports is never shown as working
/// or stopped on the strength of a guess: it is shown by presence alone. <b>Waiting is not stopped</b>: an
/// agent that asked somebody and ended its turn to wait is doing exactly what it should.
/// </para>
/// <para>
/// <b>Here rather than in either surface</b>, because the terminal's room and the web UI's conversation page describe the
/// same agents, and two derivations would come to describe one agent two ways.
/// </para>
/// </remarks>
public static class Activities
{
    /// <summary>The mark for an agent with a turn running.</summary>
    public const string WorkingMark = "◆";

    /// <summary>The mark for an agent running and doing none of the other things.</summary>
    public const string RunningMark = "●";

    /// <summary>The mark for an agent that stopped with work still owed.</summary>
    public const string StoppedMark = "■";

    /// <summary>The mark for an agent nothing is running.</summary>
    public const string NotRunningMark = "○";

    /// <summary>The mark for an agent open outside Parley, which Parley cannot give a turn.</summary>
    public const string OutsideMark = "◇";

    /// <summary>The mark for an agent whose turn ended while background work it started still runs.</summary>
    public const string BackgroundMark = "◈";

    /// <summary>What an agent waiting on its own background work is said to be doing.</summary>
    /// <param name="tasks">How many tasks.</param>
    /// <returns>For example <c>waiting on 2 background tasks</c>.</returns>
    /// <remarks>One sentence in one place, so the agents list, the room and the Inbox say it the same way.</remarks>
    public static string WaitingOnBackground(int tasks) =>
        tasks == 1
            ? "waiting on 1 background task"
            : $"waiting on {tasks.ToString(CultureInfo.InvariantCulture)} background tasks";

    /// <summary>What the marks mean, said once beside them.</summary>
    public static IReadOnlyList<string> Legend { get; } =
    [
        $"{RunningMark} running",
        $"{WorkingMark} working on a turn",
        $"{BackgroundMark} background work running",
        $"{StoppedMark} stopped, or held up",
        $"{NotRunningMark} not running",
        $"{OutsideMark} open outside Parley",
    ];

    /// <summary>What each participant is doing.</summary>
    /// <param name="export">The conversation.</param>
    /// <param name="waiting">The wait-for graph, deployment-wide.</param>
    /// <param name="registry">The registry, or null when it could not be read.</param>
    /// <returns>An entry for every agent the registry names, or none at all when it could not be read.</returns>
    public static IReadOnlyDictionary<AgentName, Activity> Of(
        ConversationExport export,
        IReadOnlyList<WaitingEdge> waiting,
        IReadOnlyList<AgentRecord>? registry)
    {
        ArgumentNullException.ThrowIfNull(export);
        ArgumentNullException.ThrowIfNull(waiting);

        var result = new Dictionary<AgentName, Activity>();

        if (registry is null)
        {
            return result;
        }

        var open = export.Exchanges
            .Where(exchange => exchange.State == ExchangeState.Open)
            .Select(exchange => exchange.ExchangeId)
            .ToHashSet();

        var here = waiting.Where(edge => open.Contains(edge.ExchangeId)).ToList();

        foreach (var agent in registry)
        {
            result[agent.Name] = Derive(agent, export, here);
        }

        return result;
    }

    /// <summary>The word after a participant's name, or nothing.</summary>
    /// <param name="activity">What it is doing.</param>
    /// <param name="now">Now, for how long.</param>
    /// <returns>For example <c>working 4m</c>, <c>waiting on orders</c> or <c>stopped 2h48m — 1 permission refused</c>.</returns>
    public static string Says(Activity activity, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(activity);

        return activity switch
        {
            { Doing: Doing.Working, Since: { } since } => "working " + For(since, now),
            { Doing: Doing.Waiting, Memory: { } wait } => MemoryHolds.State(wait, now),
            { Doing: Doing.Waiting, WaitingOn: { } on } => "waiting on " + on.Role,
            { Doing: Doing.Stopped, ByYou: true } => "stopped by you",
            { Doing: Doing.Stopped, Since: { } since, PermissionDenials: > 0 } =>
                $"stopped {For(since, now)} — {Refused(activity.PermissionDenials)}",
            { Doing: Doing.Stopped, Since: { } since } => "stopped " + For(since, now),
            { Doing: Doing.Outside, Left: true } => LeftRunning,
            { Doing: Doing.Outside } => Outside,
            { Doing: Doing.Background } => WaitingOnBackground(activity.BackgroundTasks),
            { Doing: Doing.Held, Problem: { } problem } => RunnerHolds.State(problem, PersonClock.Here),
            { Doing: Doing.Held, Setup: { } setup } => SetupHolds.Reason(setup.Kind),
            _ => string.Empty,
        };
    }

    /// <summary>The mark in front of a participant.</summary>
    /// <param name="activity">What it is doing, or null when nothing is known.</param>
    /// <returns>One character; a space when nothing is known, so nothing is claimed.</returns>
    public static string Mark(Activity? activity) => activity?.Doing switch
    {
        Doing.Working => WorkingMark,
        Doing.Stopped or Doing.Held => StoppedMark,
        Doing.Running or Doing.Waiting => RunningMark,
        Doing.NotRunning => NotRunningMark,
        Doing.Outside => OutsideMark,
        Doing.Background => BackgroundMark,
        _ => " ",
    };

    /// <summary>How long, in the fewest characters that still read as a duration.</summary>
    /// <param name="since">When it started.</param>
    /// <param name="now">Now.</param>
    /// <returns>For example <c>&lt;1m</c>, <c>3m</c> or <c>2h05m</c>.</returns>
    public static string For(DateTimeOffset since, DateTimeOffset now)
    {
        var span = now - since;

        if (span < TimeSpan.FromMinutes(1))
        {
            return "<1m";
        }

        return span < TimeSpan.FromHours(1)
            ? ((int)span.TotalMinutes).ToString(CultureInfo.InvariantCulture) + "m"
            : ((int)span.TotalHours).ToString(CultureInfo.InvariantCulture) + "h"
                + span.Minutes.ToString("00", CultureInfo.InvariantCulture) + "m";
    }

    /// <summary>What both surfaces say about work stopped by a refused permission (SPEC.md §6).</summary>
    /// <param name="waitingOn">The agent that stopped.</param>
    /// <param name="waiting">Who is waiting on it.</param>
    /// <param name="since">When its turn ended, already written for the surface.</param>
    /// <returns>The sentence, ending with what a person can do about it.</returns>
    /// <remarks>
    /// One sentence in one place, so the terminal's Health and the web UI's health page cannot come to describe one flag two
    /// ways. It names the remedy because the flag exists for exactly one reason: only a person can get the agent past it.
    /// Nothing here knows which runner the agent has, so it names both.
    /// </remarks>
    public static string RefusedFlag(AgentName waitingOn, AgentName waiting, string since) =>
        $"{waitingOn.Value} stopped on {waiting.Value}'s request at {since}: a tool call it needed was refused for want of " +
        "permission. Allow it in that agent's Claude Code or Antigravity settings, then start the agent again.";

    private static string Refused(int count) =>
        count == 1 ? "1 permission refused" : count.ToString(CultureInfo.InvariantCulture) + " permissions refused";

    /// <summary>What a list of agents says one is doing now, in no conversation in particular.</summary>
    /// <param name="agent">The agent, as the registry described it.</param>
    /// <param name="now">Now.</param>
    /// <returns>Its words, and where it sorts: working first, then stopped, then the rest.</returns>
    /// <remarks>
    /// <para>
    /// The answer to "which of my agents are working?", which a list saying <c>running</c> cannot give: that word covers a
    /// busy agent and one attached with nothing to do.
    /// </para>
    /// <para>
    /// <b>Nothing is claimed for an agent whose turns nobody reports</b> (SPEC.md §11.6). It reads by its presence, so
    /// <c>running</c> still means "attached, and whether it is working is not known". A turn does not say which conversation
    /// it is for, so neither does this.
    /// </para>
    /// </remarks>
    public static AgentNow Now(AgentRecord agent, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(agent);

        var presence = agent.Presence.ToString().ToLowerInvariant();
        var turns = agent.Turns ?? TurnStanding.Unreported;

        if (agent.Status == AgentStatus.Retired)
        {
            return new AgentNow("retired", 3);
        }

        // Ahead of what holds its process: the person is moving its folder, and the steps say what that waits for (SPEC.md §14).
        if (agent.Move is not null)
        {
            return turns is { Reported: true, RunningSince: not null }
                ? new AgentNow($"{WorkingMark} {Moves.State}", 0, Working: true, Mark: WorkingMark)
                : new AgentNow($"{NotRunningMark} {Moves.State}", 1);
        }

        if (agent.Unsupervised)
        {
            return new AgentNow("left running by a node that is gone", 2, Mark: OutsideMark);
        }

        if (agent.OpenOutside && agent.Stopped)
        {
            return new AgentNow($"{OutsideMark} open, then stops", 2, Mark: OutsideMark);
        }

        if (agent.OpenOutside)
        {
            return MemoryHolds.HeldBy(agent) is { } held
                ? new AgentNow($"{OutsideMark} {MemoryHolds.State(held, now)}", 1, Mark: OutsideMark)
                : new AgentNow("open outside Parley", 2, Mark: OutsideMark);
        }

        // Whatever else is wrong with it, nothing starts it until the person does (SPEC.md §14).
        if (agent.Stopped)
        {
            return turns is { Reported: true, RunningSince: { } ending }
                ? new AgentNow($"{WorkingMark} stopping, {For(ending, now)}", 0, Working: true, Mark: WorkingMark)
                : new AgentNow($"{StoppedMark} stopped", 1, Mark: StoppedMark, AsAsked: true);
        }

        if (!turns.Reported)
        {
            // An older node reports no turns: running is all that is known, never stopped.
            return agent.Presence == AgentPresence.Running ? new AgentNow(presence, 2, Mark: RunningMark) : new AgentNow(presence, 3);
        }

        if (turns.RunningSince is { } running)
        {
            return new AgentNow($"{WorkingMark} working {For(running, now)}", 0, Working: true, Mark: WorkingMark);
        }

        // Its runner cannot take turns (feature 049): first among the stopped, since nothing runs until the cause has gone.
        if (RunnerHolds.HeldBy(agent) is { } problem)
        {
            return new AgentNow($"{StoppedMark} {RunnerHolds.State(problem, PersonClock.Here)}", 1, Mark: StoppedMark);
        }

        if (SetupHolds.HeldBy(agent) is { } setup)
        {
            return new AgentNow($"{StoppedMark} {SetupHolds.Reason(setup.Kind)}", 1, Mark: StoppedMark);
        }

        // It has work and goes on by itself, so neither stopped nor idle.
        if (MemoryHolds.HeldBy(agent) is { } wait)
        {
            return new AgentNow($"{RunningMark} {MemoryHolds.State(wait, now)}", 1, Mark: RunningMark);
        }

        if (turns.BackgroundTasks > 0 && agent.Presence == AgentPresence.Running)
        {
            return new AgentNow($"{BackgroundMark} {WaitingOnBackground(turns.BackgroundTasks)}", 0, Mark: BackgroundMark);
        }

        if (turns.LastEnded is { } ended && turns.LastPermissionDenials > 0)
        {
            return new AgentNow($"{StoppedMark} stopped {For(ended, now)} — {Refused(turns.LastPermissionDenials)}", 1, Mark: StoppedMark);
        }

        return agent.Presence == AgentPresence.Running
            ? new AgentNow($"{RunningMark} idle", 2, Mark: RunningMark)
            : new AgentNow(presence, 3);
    }

    /// <summary>What an agent open outside Parley is said to be doing.</summary>
    /// <remarks>It names what follows from it, because that is what a person needs: Parley cannot hand it work.</remarks>
    public const string Outside = "open outside Parley — no turns from Parley";

    /// <summary>What an agent left running by a node that is gone is said to be doing (SPEC.md §11.1).</summary>
    public const string LeftRunning = "left running by a node that is gone — no turns from Parley";

    private static Activity Derive(AgentRecord agent, ConversationExport export, List<WaitingEdge> here)
    {
        // First: whatever the node last reported for this name describes a different process (SPEC.md §11.7).
        if (agent.OpenOutside)
        {
            return new Activity(Doing.Outside, Left: agent.Unsupervised);
        }

        var presence = agent.Presence == AgentPresence.Running ? Doing.Running : Doing.NotRunning;
        var turns = agent.Turns ?? TurnStanding.Unreported;

        // The person's own stop, which is known whether or not anybody reports its turns; one that still works says so below.
        if (agent.Stopped && turns.RunningSince is null)
        {
            return new Activity(Doing.Stopped, agent.HeldUtc, ByYou: true);
        }

        // Nobody reports this agent's turns, so working and stopped would both be guesses.
        if (!turns.Reported)
        {
            return new Activity(presence);
        }

        // Whether it is busy is the broker's rule and the list's too, so no surface says otherwise (SPEC.md §11.6).
        var busy = AgentAtWork.BusyOf(agent);

        if (busy == Busy.Turn && turns.RunningSince is { } running)
        {
            return agent.Presence == AgentPresence.Running
                ? new Activity(Doing.Working, running, BackgroundTasks: turns.BackgroundTasks, Tasks: turns.Named)
                : new Activity(Doing.Working, running);
        }

        // Its runner cannot take turns: that reason, instead of anything but working (SPEC.md §11.6).
        if (RunnerHolds.HeldBy(agent) is { } problem)
        {
            return new Activity(Doing.Held, Problem: problem);
        }

        if (SetupHolds.HeldBy(agent) is { } setup)
        {
            return new Activity(Doing.Held, Setup: setup);
        }

        if (MemoryHolds.HeldBy(agent) is { } wait)
        {
            return new Activity(Doing.Waiting, Memory: wait);
        }

        // Its turn ended but work it started runs on, and it takes that up on its own: neither stopped nor idle.
        if (busy == Busy.Background)
        {
            return new Activity(Doing.Background, BackgroundTasks: turns.BackgroundTasks, Tasks: turns.Named);
        }

        // Asked somebody and waiting is not stopped, whatever else it owes.
        if (here.FirstOrDefault(edge => edge.Waiter == agent.Name) is { } asked)
        {
            return new Activity(Doing.Waiting, WaitingOn: asked.WaitedOn);
        }

        if (turns.LastEnded is { } ended && PickedUpBefore(agent.Name, ended, export, here))
        {
            return new Activity(Doing.Stopped, ended, turns.LastPermissionDenials);
        }

        return new Activity(presence);
    }

    /// <summary>Whether the agent picked up work here it still owes, before its last turn ended.</summary>
    private static bool PickedUpBefore(
        AgentName agent, DateTimeOffset ended, ConversationExport export, List<WaitingEdge> here) =>
        here.Where(edge => edge.WaitedOn == agent).Any(edge =>
            export.Messages
                .Where(message => message.ExchangeId == edge.ExchangeId && message.To == agent)
                .OrderBy(message => message.Id)
                .LastOrDefault()?.DeliveredUtc is { } picked
            && picked <= ended);
}
