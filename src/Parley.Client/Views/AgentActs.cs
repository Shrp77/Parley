using System.Globalization;
using Parley.Client.Rendering;
using Parley.Core;

namespace Parley.Client.Views;

/// <summary>What a person does to the agents they chose (SPEC.md §14).</summary>
public enum AgentAct
{
    /// <summary>Ends a stop, and starts the agent now.</summary>
    Start,

    /// <summary>Stops the agent until the person starts it.</summary>
    Stop,

    /// <summary>Stops the agent and starts it again at once.</summary>
    Restart,
}

/// <summary>An agent's row in one project.</summary>
/// <param name="Project">The project.</param>
/// <param name="Agent">The row.</param>
public sealed record AgentIn(string Project, AgentRecord Agent);

/// <summary>One agent, as every project that was read has it.</summary>
/// <param name="Name">What the surface calls it.</param>
/// <param name="In">Its row in each project that lists it and has not retired it; none for one that never ran, or is retired everywhere.</param>
/// <remarks>One process serves every project the agent is in (SPEC.md §11.6), so what it is doing is read from all its rows together.</remarks>
public sealed record AgentEverywhere(AgentName Name, IReadOnlyList<AgentIn> In)
{
    /// <summary>Gets whether every project that lists it has retired it.</summary>
    public bool Retired { get; init; }

    /// <summary>Gets whether the person stopped it. In one project is enough: its node then starts it for none.</summary>
    public bool Stopped => In.Any(at => at.Agent.Stopped);

    /// <summary>Gets since when it is stopped, or null when it is not.</summary>
    public DateTimeOffset? StoppedUtc => In.Where(at => at.Agent.Stopped).Min(at => at.Agent.HeldUtc);

    /// <summary>Gets whether its repository is being moved.</summary>
    public bool Moving => In.Any(at => at.Agent.Move is not null);

    /// <summary>Gets whether a node that is gone left it running, so nothing here holds its process.</summary>
    public bool Left => In.Any(at => at.Agent.Unsupervised);

    /// <summary>Gets whether somebody opened it in an editor, so Parley can neither end it nor give it turns.</summary>
    public bool Outside => !Left && In.Any(at => at.Agent.OpenOutside);

    /// <summary>Gets whether it is attached.</summary>
    public bool Running => In.Any(at => at.Agent.Presence == AgentPresence.Running);

    /// <summary>Gets when its turn began, or null when none runs.</summary>
    public DateTimeOffset? WorkingSince => In.Min(at => at.Agent.Turns?.RunningSince);

    /// <summary>Gets whether a node here holds a process of it: one attached, or one in a turn that has not attached.</summary>
    public bool HeldByANode => !Left && !Outside && (Running || WorkingSince is not null);

    /// <summary>Gets how many background tasks it runs.</summary>
    public int Background => In.Select(at => at.Agent.Turns?.BackgroundTasks ?? 0).DefaultIfEmpty(0).Max();

    /// <summary>Gets how many messages it has not collected, over every project.</summary>
    public int Messages => In.Sum(at => at.Agent.MessagesWaiting);

    /// <summary>Gets whether nothing can be asked of its machine: no node of it is joined, and the agent is not attached.</summary>
    public bool Away => In.Count > 0 && In.All(at => at.Agent.Presence == AgentPresence.Stranded);

    /// <summary>Gets whether it was stopped and still works, so it ends when its turn does.</summary>
    public bool Stopping => Stopped && !Moving && !Left && !Outside && WorkingSince is not null;

    /// <summary>Gets whether it was stopped and nothing of it runs.</summary>
    public bool AtRest => Stopped && !Moving && !Left && !Outside && WorkingSince is null;

    /// <summary>Whether a project's row is of this agent.</summary>
    /// <param name="row">The row.</param>
    /// <returns>True when it is, whatever that project calls it.</returns>
    public bool Is(AgentRecord row)
    {
        var key = WorkNow.Key(row);

        return In.Any(at => WorkNow.Key(at.Agent) == key);
    }

    /// <summary>Makes one entry of every agent the rows are of.</summary>
    /// <param name="rows">Every project's rows.</param>
    /// <param name="shownIn">The project whose name for an agent is used, or null for the first that lists it.</param>
    /// <returns>One entry for each agent, by name. The person's seat and Parley itself are no agents here.</returns>
    /// <remarks>By identity and machine, never by name: two repositories may share a name in two projects (SPEC.md §4.1.1).</remarks>
    public static IReadOnlyList<AgentEverywhere> Of(IEnumerable<AgentIn> rows, string? shownIn = null)
    {
        ArgumentNullException.ThrowIfNull(rows);

        return
        [
            .. rows
                .Where(at => !at.Agent.Facilitator && !PersonSeat.Is(at.Agent.Name))
                .GroupBy(at => WorkNow.Key(at.Agent), StringComparer.Ordinal)
                .Select(group =>
                {
                    var active = group.Where(at => at.Agent.Status != AgentStatus.Retired).ToList();
                    var shown = group.FirstOrDefault(at => string.Equals(at.Project, shownIn, StringComparison.Ordinal))
                        ?? active.FirstOrDefault() ?? group.First();

                    return new AgentEverywhere(shown.Agent.Name, active) { Retired = active.Count == 0 };
                })
                .OrderBy(agent => agent.Name.Value, StringComparer.Ordinal),
        ];
    }
}

/// <summary>What the mark beside an agent in the question says.</summary>
public enum ActMark
{
    /// <summary>It works, so it is waited for or cut off.</summary>
    Working,

    /// <summary>It does nothing, so it ends at once.</summary>
    Idle,

    /// <summary>It is open in an editor, which goes on.</summary>
    Editor,
}

/// <summary>An agent the act reaches, and what happens to it.</summary>
/// <param name="Agent">The agent.</param>
/// <param name="Mark">Its mark.</param>
/// <param name="Says">What happens to it, as sentences.</param>
/// <param name="Short">The same for the terminal's one line, in small letters.</param>
public sealed record ActOn(AgentEverywhere Agent, ActMark Mark, string Says, string Short)
{
    /// <summary>Gets the other projects it works in, as the end of a sentence about it, or null when there are none.</summary>
    /// <remarks>For a surface that draws <see cref="Short"/>, which has no room for it; <see cref="Says"/> holds it already.</remarks>
    public string? Also { get; init; }
}

/// <summary>An agent the act leaves alone, and why.</summary>
/// <param name="Agent">The agent.</param>
/// <param name="Why">The whole sentence, its name in it.</param>
public sealed record LeftAlone(AgentEverywhere Agent, string Why);

/// <summary>What one act does to the agents a person chose: whom it reaches, whom it leaves alone, and the question's words.</summary>
/// <param name="Act">The act.</param>
/// <param name="Who">The agents it reaches: those at work first, the longest first, then idle ones, then those open in an editor.</param>
/// <param name="Left">The agents it leaves alone.</param>
/// <remarks>
/// <b>One rule and one wording for the web console, the terminal and the command line</b> (feature 079, D7). A surface draws it from what
/// it read; <see cref="AgentActing"/> makes it again from what it reads when the act arrives, and says what was done.
/// </remarks>
public sealed record ActPlan(AgentAct Act, IReadOnlyList<ActOn> Who, IReadOnlyList<LeftAlone> Left)
{
    /// <summary>Gets those of <see cref="Who"/> that are at work, so are waited for or cut off.</summary>
    public IReadOnlyList<AgentEverywhere> Working => [.. Who.Where(on => on.Mark == ActMark.Working).Select(on => on.Agent)];

    private bool One => Who.Count == 1;

    private string Verb => Act.ToString();

    private string Counted => Who.Count.ToString(CultureInfo.InvariantCulture);

    private string Many => $"{Verb} {Counted} agents";

    /// <summary>Gets the question: <c>Stop 4 agents?</c>, or <c>Stop orders?</c> for one.</summary>
    public string Title => (One ? $"{Verb} {Who[0].Agent.Name.Role}" : Many) + "?";

    /// <summary>Says what the act means for them all.</summary>
    /// <param name="press">How this surface has a person start an agent: <c>press</c> or <c>choose</c>.</param>
    /// <returns>The sentences.</returns>
    public string Lead(string press = "press") => (Act, One) switch
    {
        (AgentAct.Stop, true) => $"It stays stopped until you {press} Start, even after an update. Messages are kept for it.",
        (AgentAct.Stop, _) => $"They stay stopped until you {press} Start, even after an update. Messages are kept for them.",
        (AgentAct.Restart, true) => "It stops and starts again fresh.",
        (AgentAct.Restart, _) => "Each one stops and starts again fresh.",
        _ => string.Empty,
    };

    /// <summary>What the switch is called that decides whether those at work are waited for.</summary>
    public const string FinishFirst = "Let agents finish first";

    /// <summary>Gets what happens to those at work while the switch is on; empty when nobody is at work.</summary>
    public string Waits => (Act, Working.Count) switch
    {
        (_, 0) => string.Empty,
        (AgentAct.Restart, 1) => "It restarts when its turn ends, however long that takes.",
        (AgentAct.Restart, _) => "Each one restarts when its own turn ends, however long that takes.",
        (_, _) => $"Parley waits for {AgentActs.Names(Working)}, however long it takes.",
    };

    /// <summary>Gets who is cut off while the switch is off; empty when nobody is at work.</summary>
    public string Cuts => Working.Count switch
    {
        0 => string.Empty,
        1 => $"{AgentActs.Names(Working)} is cut off after about 10 seconds.",
        _ => $"{AgentActs.Names(Working)} are cut off after about 10 seconds.",
    };

    /// <summary>Gets what those cut off lose.</summary>
    public string Loses => Working.Count == 1
        ? "What it is doing is lost. What it owes stays owed."
        : "What they are doing is lost. What they owe stays owed.";

    /// <summary>Says what the button is called.</summary>
    /// <param name="now">Whether those at work are cut off.</param>
    /// <returns><c>Stop 4</c>, or <c>Stop 4 now</c>.</returns>
    public string Button(bool now) => $"{Verb} {Counted}{(now ? " now" : string.Empty)}";
}

/// <summary>Which agents a start, a stop and a restart reach, and why the others are left alone (feature 079, D7).</summary>
public static class AgentActs
{
    /// <summary>The most names said one by one; past it the first three are, and how many more there are.</summary>
    public const int MostNames = 5;

    /// <summary>What one act does to the agents a person chose.</summary>
    /// <param name="act">The act.</param>
    /// <param name="agents">The agents.</param>
    /// <param name="now">Now.</param>
    /// <param name="project">The project the person acts in, so an agent that works in others too is said to; null when it is all of them.</param>
    /// <param name="cutOff">Whether the person chose not to wait, for agents whose stop waits already: these are then reached too.</param>
    /// <returns>Whom it reaches, and whom it does not, with why.</returns>
    public static ActPlan Plan(
        AgentAct act, IEnumerable<AgentEverywhere> agents, DateTimeOffset now, string? project = null, bool cutOff = false)
    {
        ArgumentNullException.ThrowIfNull(agents);

        var who = new List<ActOn>();
        var left = new List<LeftAlone>();

        foreach (var agent in agents)
        {
            if (Why(act, agent, cutOff) is { } why)
            {
                left.Add(new LeftAlone(agent, why));
            }
            else
            {
                who.Add(On(act, agent, now, project) with { Also = Also(act, agent, project) });
            }
        }

        return new ActPlan(
            act,
            [
                .. who.OrderBy(on => on.Mark)
                    .ThenBy(on => on.Mark == ActMark.Working ? on.Agent.WorkingSince ?? DateTimeOffset.MaxValue : DateTimeOffset.MinValue)
                    .ThenBy(on => on.Agent.Name.Value, StringComparer.Ordinal),
            ],
            [.. left.OrderBy(one => one.Agent.Name.Value, StringComparer.Ordinal)]);
    }

    /// <summary>Whether an act reaches an agent.</summary>
    /// <param name="act">The act.</param>
    /// <param name="agent">The agent.</param>
    /// <returns>True when it does.</returns>
    public static bool Reaches(AgentAct act, AgentEverywhere agent) => Why(act, agent, cutOff: false) is null;

    /// <summary>What the question calls an agent: its role, and its machine when that is another one.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="here">This machine, or null to leave machines out.</param>
    /// <returns><c>orders</c>, or <c>dispatch, on laptop</c>.</returns>
    public static string Called(AgentEverywhere agent, string? here)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return here is null || string.Equals(agent.Name.Machine, here, StringComparison.Ordinal)
            ? agent.Name.Role
            : $"{agent.Name.Role}, on {agent.Name.Machine}";
    }

    /// <summary>Names agents in a sentence.</summary>
    /// <param name="agents">The agents.</param>
    /// <returns><c>orders and billing</c>; past <see cref="MostNames"/>, <c>billing, dispatch, orders and 9 more</c>.</returns>
    /// <remarks>By role, which is how a person knows them; two of the same role are named with their machines.</remarks>
    public static string Names(IReadOnlyList<AgentEverywhere> agents)
    {
        ArgumentNullException.ThrowIfNull(agents);

        var roles = agents.GroupBy(agent => agent.Name.Role, StringComparer.Ordinal).Where(same => same.Count() > 1).Select(same => same.Key).ToHashSet(StringComparer.Ordinal);

        return Joined([.. agents.Select(agent => roles.Contains(agent.Name.Role) ? agent.Name.Value : agent.Name.Role)]);
    }

    /// <summary>Joins names in a sentence, as <see cref="Names"/> does.</summary>
    /// <param name="names">The names.</param>
    /// <returns>The words.</returns>
    public static string Joined(IReadOnlyList<string> names) => names.Count switch
    {
        0 => string.Empty,
        1 => names[0],
        <= MostNames => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1],
        _ => string.Join(", ", names.Take(3)) + $" and {(names.Count - 3).ToString(CultureInfo.InvariantCulture)} more",
    };

    /// <summary>Says how many messages wait for stopped agents.</summary>
    /// <param name="messages">How many.</param>
    /// <param name="agents">For how many agents.</param>
    /// <returns><c>3 messages wait for them.</c>, or empty when none waits.</returns>
    public static string Waiting(int messages, int agents)
    {
        var whom = agents == 1 ? "it" : "them";

        return messages switch
        {
            <= 0 => string.Empty,
            1 => $"1 message waits for {whom}.",
            _ => $"{messages.ToString(CultureInfo.InvariantCulture)} messages wait for {whom}.",
        };
    }

    // Null when the act reaches it. Decided in one order for every act, so that two reasons at once are said the same everywhere.
    private static string? Why(AgentAct act, AgentEverywhere agent, bool cutOff)
    {
        var name = agent.Name.Role;

        if (agent.Retired)
        {
            return $"{name} is retired.";
        }

        if (agent.In.Count == 0)
        {
            return act == AgentAct.Start
                ? $"{name} has never run. Open its folder once in Claude Code first."
                : $"{name} has never run, so there is nothing to {act.ToString().ToLowerInvariant()}.";
        }

        if (agent.Moving)
        {
            return $"{name}: its repository is being moved.";
        }

        if (agent.Left)
        {
            return $"{name} was left running by a node that is gone. End it with Kill process, on its own page.";
        }

        if (act == AgentAct.Stop && agent.Stopped && !(cutOff && agent.Stopping))
        {
            return agent.Stopping ? $"{name} is stopping already, when its turn ends." : $"{name} is stopped already.";
        }

        if (act == AgentAct.Restart && agent.Stopping)
        {
            return $"{name} is stopping. Press Start for it once it has.";
        }

        if (act == AgentAct.Restart && agent.Stopped)
        {
            return $"{name} is stopped. Press Start for it.";
        }

        if (act == AgentAct.Start && agent.Stopping)
        {
            return $"{name} still works, and stops when its turn ends.";
        }

        if (agent.Outside)
        {
            return act switch
            {
                AgentAct.Restart => $"{name} is open in an editor, so Parley cannot restart it.",

                // Ending the stop is all a start can do here, and nothing else would end it before the editor closes.
                AgentAct.Start when !agent.Stopped => $"{name} is open in an editor.",
                _ => null,
            };
        }

        if (agent.Away)
        {
            return $"{name}: its computer, {agent.Name.Machine}, is not connected. {act} it there.";
        }

        return act switch
        {
            AgentAct.Start when agent.HeldByANode && !agent.Stopped => $"{name} is running already.",
            AgentAct.Start when agent.In.All(at => at.Agent.NotStartedHere) => $"{name} has left this project on its computer.",
            AgentAct.Restart when agent.In.Any(at => at.Agent.Held) => $"{name} is held while Parley restarts.",
            AgentAct.Restart when !agent.HeldByANode => $"{name} is not running. Press Start for it.",
            _ => null,
        };
    }

    // One process serves every project, so an act in one ends its work in the others.
    private static string? Also(AgentAct act, AgentEverywhere agent, string? project)
    {
        List<string> others = project is null || act == AgentAct.Start ? [] : [.. agent.In
            .Select(at => at.Project)
            .Where(at => !string.Equals(at, project, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)];

        return others.Count == 0 ? null
            : $"also works in {Joined(others)}, and {(act == AgentAct.Restart ? "restarts" : "stops")} there too";
    }

    private static ActOn On(AgentAct act, AgentEverywhere agent, DateTimeOffset now, string? project)
    {
        var verb = act == AgentAct.Restart ? "Restarts" : "Stops";
        var also = Also(act, agent, project) is { } others ? " · " + others : string.Empty;
        var tasks = agent.Background switch
        {
            0 => string.Empty,
            1 => "1 background task",
            var n => $"{n.ToString(CultureInfo.InvariantCulture)} background tasks",
        };
        var ends = agent.Background == 1 ? "ends with it" : "end with it";

        if (act == AgentAct.Start)
        {
            return agent.Outside
                ? new ActOn(agent, ActMark.Editor, "Open in an editor. It is no longer stopped once you close it.", "open in an editor; no longer stopped once you close it")
                : new ActOn(
                    agent,
                    ActMark.Idle,
                    $"{(agent.Stopped ? "Stopped" : "Not running")}. Starts now.",
                    $"{(agent.Stopped ? "stopped" : "not running")}, starts now");
        }

        if (agent.Outside)
        {
            return new ActOn(
                agent,
                ActMark.Editor,
                "Open in an editor. That goes on. Nothing starts it once you close it.",
                "open in an editor, which goes on; nothing starts it after");
        }

        if (agent.WorkingSince is { } since)
        {
            var span = WorkNow.Waited(since, now);

            return new ActOn(
                agent,
                ActMark.Working,
                $"Working for {span}" + (tasks.Length > 0 ? $" · {tasks}, which {ends}" : string.Empty) + also,
                $"working for {span}" + (tasks.Length > 0 ? $", {tasks}, {ends}" : string.Empty));
        }

        if (!agent.HeldByANode)
        {
            return agent.In.Any(at => MemoryHolds.HeldBy(at.Agent) is not null)
                ? new ActOn(agent, ActMark.Idle, "Not running. Its start waits for memory. This takes that start back." + also, "waits for memory; its start is taken back")
                : new ActOn(agent, ActMark.Idle, "Not running. Nothing starts it." + also, "not running; nothing starts it");
        }

        return tasks.Length > 0
            ? new ActOn(agent, ActMark.Idle, $"Idle, with {tasks}, which {ends}. {verb} at once.{also}", $"idle, {verb.ToLowerInvariant()} at once; {tasks}, {ends}")
            : new ActOn(agent, ActMark.Idle, $"Idle. {verb} at once.{also}", $"idle, {verb.ToLowerInvariant()} at once");
    }
}

/// <summary>Who is stopping and who is stopped, as every surface says it (feature 079, US3).</summary>
/// <param name="Stopping">The agents that finish their turn first, the longest at work first.</param>
/// <param name="Stopped">The agents that are stopped, by name.</param>
/// <param name="Now">When this was read.</param>
public sealed record StopNotice(IReadOnlyList<AgentEverywhere> Stopping, IReadOnlyList<AgentEverywhere> Stopped, DateTimeOffset Now)
{
    /// <summary>Reads it from agents.</summary>
    /// <param name="agents">The agents.</param>
    /// <param name="now">Now.</param>
    /// <returns>The notice, with nobody in it when nobody is stopped.</returns>
    /// <remarks>One open in an editor is in neither: it goes on, so it is not stopped yet, and Parley does not end it.</remarks>
    public static StopNotice Of(IEnumerable<AgentEverywhere> agents, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(agents);

        var all = agents.ToList();

        return new StopNotice(
            [.. all.Where(agent => agent.Stopping).OrderBy(agent => agent.WorkingSince).ThenBy(agent => agent.Name.Value, StringComparer.Ordinal)],
            [.. all.Where(agent => agent.AtRest).OrderBy(agent => agent.Name.Role, StringComparer.Ordinal).ThenBy(agent => agent.Name.Machine, StringComparer.Ordinal)],
            now);
    }

    /// <summary>Gets how many messages wait for the stopped agents.</summary>
    public int Messages => Stopped.Sum(agent => agent.Messages);

    /// <summary>Gets <c>Stopping 2 agents</c>.</summary>
    public string StoppingTitle => Stopping.Count == 1 ? "Stopping 1 agent" : $"Stopping {Stopping.Count.ToString(CultureInfo.InvariantCulture)} agents";

    /// <summary>Gets <c>orders has worked for 14 minutes, billing for 5. Each stops when its turn ends.</c></summary>
    public string StoppingBody
    {
        get
        {
            if (Stopping.Count == 0)
            {
                return string.Empty;
            }

            var said = new List<string>();
            string? unit = null;

            foreach (var agent in Stopping.Count > AgentActs.MostNames ? Stopping.Take(3) : Stopping)
            {
                var span = WorkNow.Waited(agent.WorkingSince ?? Now, Now);
                var (number, of) = span.Split(' ') is [var first, var second] ? (first, second) : (span, null);

                said.Add(said.Count == 0 ? $"{agent.Name.Role} has worked for {span}"
                    : of is not null && string.Equals(of, unit, StringComparison.Ordinal) ? $"{agent.Name.Role} for {number}"
                    : $"{agent.Name.Role} for {span}");
                unit = of;
            }

            var more = Stopping.Count - said.Count;

            return string.Join(", ", said)
                + (more > 0 ? $" and {more.ToString(CultureInfo.InvariantCulture)} more. " : ". ")
                + (Stopping.Count == 1 ? "It stops when its turn ends." : "Each stops when its turn ends.");
        }
    }

    /// <summary>Gets <c>5 agents are stopped</c>.</summary>
    public string StoppedTitle => Stopped.Count == 1 ? "1 agent is stopped" : $"{Stopped.Count.ToString(CultureInfo.InvariantCulture)} agents are stopped";

    /// <summary>Gets <c>billing, dispatch, orders, returns and shipping. 3 messages wait for them.</c></summary>
    public string StoppedBody => Stopped.Count == 0 ? string.Empty
        : $"{AgentActs.Names(Stopped)}. {AgentActs.Waiting(Messages, Stopped.Count)}".TrimEnd();

    /// <summary>The terminal's one line, or null when nobody is stopped or stopping.</summary>
    /// <returns><c>5 agents are stopped. 3 messages wait for them. To start them: Enter</c>.</returns>
    public string? Line()
    {
        if (Stopping.Count > 0)
        {
            return $"Stopping {AgentActs.Names(Stopping)} when {(Stopping.Count == 1 ? "its turn ends" : "their turns end")}."
                + (Stopped.Count > 0 ? $" {StoppedTitle}." : string.Empty);
        }

        return Stopped.Count == 0 ? null
            : $"{StoppedTitle}. {AgentActs.Waiting(Messages, Stopped.Count)}".TrimEnd() + $" To start {(Stopped.Count == 1 ? "it" : "them")}: Enter";
    }

    /// <summary>How long a stopping agent has worked, and when it stops.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="now">Now.</param>
    /// <returns><c>Working for 14 minutes. It stops when its turn ends.</c></returns>
    public static string Ending(AgentEverywhere agent, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return $"Working for {WorkNow.Waited(agent.WorkingSince ?? now, now)}. It stops when its turn ends.";
    }

    /// <summary>When the person stopped an agent, and what waits for it.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="now">Now.</param>
    /// <param name="clock">The zone, or null for this machine's.</param>
    /// <returns><c>Stopped by you at 2:45 PM. 2 messages wait for it.</c></returns>
    public static string Of(AgentEverywhere agent, DateTimeOffset now, PersonClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return $"Stopped by you{When(agent.StoppedUtc, now, clock)}. {AgentActs.Waiting(agent.Messages, 1)}".TrimEnd();
    }

    /// <summary>When a stop was made, as the end of a sentence.</summary>
    /// <param name="stopped">When.</param>
    /// <param name="now">Now.</param>
    /// <param name="clock">The zone, or null for this machine's.</param>
    /// <returns><c> at 2:45 PM</c>, with the day when it is not today; empty when it is not known.</returns>
    public static string When(DateTimeOffset? stopped, DateTimeOffset now, PersonClock? clock = null)
    {
        if (stopped is not { } at)
        {
            return string.Empty;
        }

        clock ??= PersonClock.Here;

        return (clock.DayOf(at) == clock.DayOf(now) ? " at " : " on " + LocalTime.DayMonth(at, clock) + " at ") + LocalTime.ShortClock(at, clock);
    }
}
