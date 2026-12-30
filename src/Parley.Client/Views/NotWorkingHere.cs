using System.Globalization;
using Parley.Client.Rendering;
using Parley.Core;

namespace Parley.Client.Views;

/// <summary>Why an agent that owes the person an answer is not working, as far as it decides what a person can do.</summary>
public enum RestReason
{
    /// <summary>Its turn ended, or nothing runs it, and it can be started.</summary>
    Stopped,

    /// <summary>Its last turn had a tool call refused for want of permission, which a start alone does not mend.</summary>
    Refused,

    /// <summary>The person stopped it, so nothing starts it until they do.</summary>
    ByThePerson,

    /// <summary>Parley keeps it from starting for a while of its own: its repository is being moved, or the broker restarts.</summary>
    Held,

    /// <summary>No node holds its machine, so nothing can start it.</summary>
    Unreachable,

    /// <summary>Nothing runs it, and a project could not be read, so it may be stopped there and it is not started.</summary>
    NotKnown,

    /// <summary>It is attached, and a project that could not be read may have given it a turn, so it is not known to be at rest.</summary>
    Unsure,

    /// <summary>Its runner cannot take turns (feature 049), so a start would do nothing; Parley starts it again by itself.</summary>
    Runner,

    /// <summary>Its checkout is not set up (feature 065), so a start can't help until a person puts that right.</summary>
    Setup,

    /// <summary>Its start or turn waits until its machine has memory (feature 078). It goes on by itself, or when the person says
    /// so.</summary>
    Memory,
}

/// <summary>A start the person asked for that began a turn, which ended with the work unfinished.</summary>
/// <param name="Asked">When they asked for it.</param>
/// <param name="Ended">When the agent's last turn since then ended.</param>
public readonly record struct StartEnded(DateTimeOffset Asked, DateTimeOffset Ended);

/// <summary>An agent that owes the person an answer in this conversation and is not working on anything: one that read the message,
/// or one whose checkout is not set up, which never can.</summary>
/// <param name="Agent">The agent, as this conversation names it.</param>
/// <param name="Read">When it collected the latest message it owes an answer to here; when the person sent the first it has not
/// collected, for one whose setup stops it collecting any.</param>
/// <param name="Reason">Why, as far as it decides what can be done.</param>
/// <param name="Refused">How many tool calls its last turn had refused.</param>
/// <param name="Start">Where a start is asked, or null where none is offered.</param>
/// <param name="Unknown">Which project could not be read, in words, when <see cref="RestReason.NotKnown"/> or <see cref="RestReason.Unsure"/>.</param>
/// <param name="LastTurn">When its last turn ended in any project, or null when no node said.</param>
/// <param name="Key">What makes it one agent in every project, so a start asked from one conversation is known in another.</param>
/// <param name="Runner">Why its runner cannot take turns, when <see cref="RestReason.Runner"/>.</param>
/// <param name="Setup">What is wrong with its checkout, when <see cref="RestReason.Setup"/>.</param>
/// <param name="Uncollected">How many messages to it here it has not collected, when <see cref="RestReason.Setup"/>.</param>
/// <param name="OwnRequest">The exchange, when the latest message it owes a word on is the person's reply on its own Request to them
/// (feature 073): it then owes the next word, not an answer.</param>
/// <remarks>
/// Not the same as work held up (<see cref="WorkNow.Stalled"/>): an agent that waits on somebody in another conversation is calm there,
/// and is still not working on what it read here.
/// </remarks>
public sealed record NotWorkingHere(
    AgentName Agent,
    DateTimeOffset Read,
    RestReason Reason,
    int Refused,
    ActIn? Start,
    string? Unknown,
    DateTimeOffset? LastTurn,
    string Key,
    RunnerProblem? Runner = null,
    SetupProblem? Setup = null,
    int Uncollected = 0,
    long? OwnRequest = null)
{
    /// <summary>Gets whether it is held because a person is moving its repository.</summary>
    public bool Moving { get; init; }

    /// <summary>Gets when the person stopped it, when <see cref="RestReason.ByThePerson"/>.</summary>
    public DateTimeOffset? StoppedUtc { get; init; }

    /// <summary>Gets the wait, when <see cref="RestReason.Memory"/>.</summary>
    public MemoryWait? Memory { get; init; }

    /// <summary>Gets the exchange it is said on: the one whose message <see cref="Read"/> is about.</summary>
    public required long Exchange { get; init; }

    /// <summary>Gets whether what it read there is a later message than the Request the exchange began with.</summary>
    public bool ReadReply { get; init; }

    /// <summary>How long an agent is given between two turns, or between collecting a message and its turn being reported, before it
    /// is said not to be working.</summary>
    /// <remarks>The conversation, the wait-for graph and each registry are read one after another, so an agent that answers
    /// between two of them would otherwise be said to have stopped for one draw.</remarks>
    public static readonly TimeSpan Settled = TimeSpan.FromSeconds(10);

    /// <summary>Each agent that owes the person an answer here and is known not to be working.</summary>
    /// <param name="export">The conversation.</param>
    /// <param name="waiting">The project's wait-for graph.</param>
    /// <param name="me">The person's seat in this project.</param>
    /// <param name="here">The project.</param>
    /// <param name="read">What every project said of its agents.</param>
    /// <param name="now">Now.</param>
    /// <returns>One entry for each agent, the one that read its message longest ago first.</returns>
    /// <remarks>
    /// <para>
    /// <b>Nothing is claimed where it is not known</b> (SPEC.md §11.6): an agent open outside Parley and one whose turns nobody reports are
    /// left out. So is an attached one with no turn known to have ended since it collected the message: a broker that restarted, or whose
    /// node joined again, has forgotten the turn that is answering it. So is one retired here: this project refuses it, so a
    /// start, which another project would still take, could never bring the answer.
    /// </para>
    /// <para>
    /// <b>A project that could not be read is said, not passed over.</b> A turn is reported only to the project that asked for it, so that
    /// project may be running an attached agent: it is then said that it may not be working, with no start. A broker that is stopped and one that
    /// is slow are not told apart, since a connection refused on Windows takes longer than the pages wait.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<NotWorkingHere> Of(
        ConversationExport export,
        IReadOnlyList<WaitingEdge> waiting,
        AgentName me,
        string here,
        RowsEverywhere read,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(export);
        ArgumentNullException.ThrowIfNull(read);

        var unread = read.Projects.Where(project => project.Agents is null).Select(project => project.Project)
            .Order(StringComparer.Ordinal).ToList();
        var found = new List<NotWorkingHere>();

        foreach (var owing in Owing(export, waiting, me))
        {
            var agent = owing.Agent;

            // **Whether or not it read the message** (feature 065): an agent whose checkout is not set up reads none.
            if (read.Rows.FirstOrDefault(row => row.Name == agent) is { } unready && Unready(unready) is { } setup)
            {
                found.Add(new NotWorkingHere(
                    agent, owing.Collected ?? owing.Sent, RestReason.Setup, 0, null, null, unready.Turns?.LastEnded, WorkNow.Key(unready),
                    Setup: setup, Uncollected: owing.Uncollected, OwnRequest: owing.OwnRequest)
                {
                    // Said of the message that waits for it, while one does.
                    Exchange = owing.NotCollected ?? owing.Exchange,
                    ReadReply = owing.ReadReply,
                });
                continue;
            }

            // Nor does one whose start waits for memory. Not one at work in another project, which its row here then says.
            if (read.Rows.FirstOrDefault(row => row.Name == agent) is { Turns: not { RunningSince: not null } } held
                && held.Status != AgentStatus.Retired
                && Waits(held) is { } waits)
            {
                found.Add(new NotWorkingHere(
                    agent, owing.Collected ?? owing.Sent, RestReason.Memory, 0, waits.At, null, held.Turns?.LastEnded, WorkNow.Key(held),
                    Uncollected: owing.Uncollected, OwnRequest: owing.OwnRequest)
                {
                    Memory = waits.Wait,
                    Exchange = owing.NotCollected ?? owing.Exchange,
                    ReadReply = owing.ReadReply,
                });
                continue;
            }

            // Nor does one the person stopped, wherever its stop is kept: every message waits until they start it (feature 079).
            if (read.Rows.FirstOrDefault(row => row.Name == agent) is { } mine && mine.Status != AgentStatus.Retired
                && StoppedByThePerson(mine) is { } stopped)
            {
                found.Add(new NotWorkingHere(
                    agent, owing.Collected ?? owing.Sent, RestReason.ByThePerson, 0, null, null, mine.Turns?.LastEnded, WorkNow.Key(mine),
                    Uncollected: owing.Uncollected, OwnRequest: owing.OwnRequest)
                {
                    StoppedUtc = stopped.StoppedUtc,
                    Exchange = owing.NotCollected ?? owing.Exchange,
                    ReadReply = owing.ReadReply,
                });
                continue;
            }

            if (owing.Collected is not { } collected)
            {
                continue;
            }

            // Its row here already carries a turn found in another project, on whatever row that project keeps, so an agent is never said
            // both to be working and to have stopped.
            if (now - collected < Settled
                || read.Rows.FirstOrDefault(row => row.Name == agent) is not { Turns: not { RunningSince: not null } } own
                || own.Status == AgentStatus.Retired)
            {
                continue;
            }

            var key = WorkNow.Key(own);
            var rows = read.Projects
                .SelectMany(project => (project.Agents ?? []).Select(row => (project.Project, Agent: row)))
                .Where(row => row.Agent.Status != AgentStatus.Retired && WorkNow.Key(row.Agent) == key)
                .ToList();

            if (WorkNow.AtRest(rows, here, unread, read.Unlisted, now) is not { } rest)
            {
                continue;
            }

            var last = rows.Select(row => row.Agent.Turns).OfType<TurnStanding>().Where(turns => turns.LastEnded is not null)
                .MaxBy(turns => turns.LastEnded);

            var attached = rows.Any(row => row.Agent.Presence == AgentPresence.Running);

            if ((last?.LastEnded is { } ended && now - ended < Settled)
                || (attached && !(last?.LastEnded > collected)))
            {
                continue;
            }

            // With no process attached there is no turn to miss, and only a stop is not known.
            if (attached && rest.Offers.Missing is { } missing)
            {
                found.Add(new NotWorkingHere(
                    agent, collected, RestReason.Unsure, 0, null, missing, last?.LastEnded, key, OwnRequest: owing.OwnRequest)
                {
                    Exchange = owing.Exchange,
                    ReadReply = owing.ReadReply,
                });
                continue;
            }

            // Its runner's hold, and the turn withheld for it, are WorkNow's, as on its held-up card.
            var runnerHeld = rest.Stall.Runner;
            var start = rest.Offers.Start ?? rest.Offers.Turn;
            var reason = rest.Offers.Held ? RestReason.Held
                : runnerHeld is not null ? RestReason.Runner
                : rows.All(row => row.Agent.Presence == AgentPresence.Stranded) ? RestReason.Unreachable
                : start is null ? RestReason.NotKnown
                : last is { LastPermissionDenials: > 0 } ? RestReason.Refused
                : RestReason.Stopped;

            found.Add(new NotWorkingHere(
                agent, collected, reason, last?.LastPermissionDenials ?? 0, start, rest.Offers.Unknown, last?.LastEnded, key,
                reason == RestReason.Runner ? runnerHeld : null,
                OwnRequest: owing.OwnRequest)
            {
                Moving = rest.Offers.Moving,
                Exchange = owing.Exchange,
                ReadReply = owing.ReadReply,
            });
        }

        return [.. found.OrderBy(entry => entry.Read).ThenBy(entry => entry.Agent.Value, StringComparer.Ordinal)];

        // One process in every project, so a wait in any of them is its wait; let through in the project that asked for the work.
        (MemoryWait Wait, ActIn At)? Waits(AgentRecord own) => read.Projects
            .SelectMany(project => (project.Agents ?? []).Select(row => (project.Project, Row: row)))
            .Where(at => WorkNow.Key(at.Row) == WorkNow.Key(own) && !at.Row.OpenOutside)
            .OrderBy(at => string.Equals(at.Project, here, StringComparison.Ordinal) ? 0 : 1)
            .Select(at => MemoryHolds.HeldBy(at.Row) is { } wait
                ? (wait, new ActIn(at.Project, at.Row.Name.Value))
                : ((MemoryWait, ActIn)?)null)
            .FirstOrDefault(found => found is not null);

        AgentEverywhere? StoppedByThePerson(AgentRecord own) => AgentEverywhere
            .Of(read.Projects.SelectMany(project => (project.Agents ?? []).Where(row => WorkNow.Key(row) == WorkNow.Key(own))
                .Select(row => new AgentIn(project.Project, row))))
            .FirstOrDefault(agent => agent.AtRest);

        SetupProblem? Unready(AgentRecord own) => own.Status == AgentStatus.Retired ? null : SetupHolds.HeldAcross(
            read.Projects.SelectMany(project => project.Agents ?? []).Where(row => WorkNow.Key(row) == WorkNow.Key(own)));
    }

    /// <summary>Whether any agent could have an entry, so a page reads the other projects only then.</summary>
    /// <param name="export">The conversation.</param>
    /// <param name="waiting">The project's wait-for graph.</param>
    /// <param name="me">The person's seat in this project.</param>
    /// <param name="roster">This project's agents.</param>
    /// <returns>True when an agent here owes the person an answer, and has read the message or is not set up to.</returns>
    public static bool Possible(
        ConversationExport export, IReadOnlyList<WaitingEdge> waiting, AgentName me, IReadOnlyList<AgentRecord> roster)
    {
        ArgumentNullException.ThrowIfNull(roster);

        return Owing(export, waiting, me).Any(owing =>
            owing.Collected is not null || roster.Any(row => row.Name == owing.Agent
                && (row.Stopped || SetupHolds.HeldBy(row) is not null || MemoryHolds.HeldBy(row) is not null)));
    }

    /// <summary>The notice's first line.</summary>
    /// <param name="asked">When a person asked for a start that has not yet begun a turn, or null.</param>
    /// <param name="name">What the surface calls the agent, or null for its full address.</param>
    /// <param name="ended">A start they asked for that began and ended with this unfinished, or null.</param>
    /// <param name="now">Now, for the times of <paramref name="ended"/>; null for the system's.</param>
    /// <param name="clock">The zone the times are shown in, or null for this machine's.</param>
    /// <returns>For example <c>billing@server-b has stopped, and still has work to do here.</c></returns>
    public string Head(
        DateTimeOffset? asked = null, string? name = null, StartEnded? ended = null, DateTimeOffset? now = null,
        PersonClock? clock = null) => (name ?? Agent.Value) + (asked, Reason) switch
    {
        (_, RestReason.Memory) when Memory is { } wait => $" is {MemoryHolds.State(wait, now, clock)}.",
        (_, RestReason.ByThePerson) => " is stopped, so this waits.",
        (not null, _) => " is not working yet.",
        (_, RestReason.Refused) => " is not working: "
            + (Refused == 1 ? "1 permission was refused." : $"{Refused.ToString(CultureInfo.InvariantCulture)} permissions were refused."),
        (_, RestReason.Stopped) when ended is { } ran =>
            $" started {When(ran.Asked, now ?? DateTimeOffset.UtcNow, clock)}, but stopped {When(ran.Ended, now ?? DateTimeOffset.UtcNow, clock)} without finishing this.",
        (_, RestReason.Stopped) => " has stopped, and still has work to do here.",
        (_, RestReason.Setup) when Setup is { } setup => $" is not working: {SetupHolds.Reason(setup.Kind)}.",
        (_, RestReason.Unsure) => " may not be working.",
        _ => " is not working, and can’t be started now.",
    };

    /// <summary>What the notice says under its first line.</summary>
    /// <param name="now">Now.</param>
    /// <param name="asked">When a person asked for a start that has not yet begun a turn, or null.</param>
    /// <param name="failed">When a person asked for a start that did not take, or null.</param>
    /// <param name="clock">The zone the times are shown in, or null for this machine's.</param>
    /// <param name="ended">A start they asked for that began and ended with this unfinished, or null.</param>
    /// <returns>What can be done, then when it read the message.</returns>
    public string Why(
        DateTimeOffset now, DateTimeOffset? asked = null, DateTimeOffset? failed = null, PersonClock? clock = null,
        StartEnded? ended = null)
    {
        if (Memory is { } wait)
        {
            return $"{MemoryHolds.Amounts(wait)} {MemoryHolds.Next}";
        }

        if (Reason == RestReason.ByThePerson)
        {
            return $"You stopped it{StopNotice.When(StoppedUtc, now, clock)}. Messages wait until you start it.";
        }

        if (asked is { } at)
        {
            return $"You asked for it to start {When(at, now, clock)}. It shows as working here once it begins.";
        }

        if (Reason == RestReason.Setup && Setup is { } setup)
        {
            return "Starting it can’t help until that is fixed. "
                + (SetupHolds.Mends(setup.Kind) ? $"One command on {Agent.Machine} fixes it and starts {Agent.Role}. " : string.Empty)
                + Uncollected switch
                {
                    0 => Owes(now, clock),
                    1 => "It has not collected your message yet. It is kept.",
                    var n => $"It has not collected your {n.ToString(CultureInfo.InvariantCulture)} messages yet. They are kept.",
                };
        }

        var did = Reason switch
        {
            // Nothing here knows which runner the agent has.
            RestReason.Refused => "Allow it in its Claude Code or Antigravity settings, then start it. ",
            RestReason.Held when Moving => $"Its repository is being moved. See the steps on {Agent.Role}’s page, or in its menu. ",
            RestReason.Held => "Parley is restarting. It can start once that is done. ",
            RestReason.Unreachable => $"Parley is not running on its machine, {Agent.Machine}. Check that {Agent.Machine} is on and Parley is "
                + "running there, then start it here. ",
            RestReason.Unsure => $"{Unknown}, so Parley can’t tell whether it is working there. ",
            RestReason.NotKnown => $"{Unknown ?? "A project could not be read, so it may be stopped there"}. ",
            RestReason.Runner when Runner is { } problem =>
                $"Claude can’t take its turns here: {RunnerHolds.State(problem, clock ?? PersonClock.Here)}. The banner at the "
                + "top says what to do, and Parley starts it again by itself once Claude works. ",
            _ => string.Empty,
        };

        return (failed is { } tried ? $"The start you asked for {When(tried, now, clock)} did not work. " : string.Empty)
            + did + Owes(now, clock)
            + (Reason == RestReason.Stopped && ended is not null
                ? " If it stops again, send it a message saying what you want next." : string.Empty);
    }

    /// <summary>When it read what it owes a word on, and which word: an answer, or the next word on its own request (SPEC.md §11.6).</summary>
    private string Owes(DateTimeOffset now, PersonClock? clock) => OwnRequest is { } exchange
        ? $"It read your reply on exchange #{exchange.ToString(CultureInfo.InvariantCulture)} {When(Read, now, clock)} and owes the next "
            + "word on its own request."
        : $"It read {(ReadReply ? "your reply" : "this")} {When(Read, now, clock)} and still owes you an answer.";

    /// <summary>One agent the person waits on here.</summary>
    /// <param name="Agent">The agent.</param>
    /// <param name="Collected">When it collected the latest message it owes an answer to, or null when it collected none.</param>
    /// <param name="Uncollected">How many messages to it on those exchanges it has not collected.</param>
    /// <param name="Sent">When the latest of them was sent.</param>
    /// <param name="OwnRequest">The exchange, when the latest of them is the person's reply on its own Request to them.</param>
    /// <param name="Exchange">The exchange <paramref name="Collected"/> is about; the latest one when it collected none.</param>
    /// <param name="NotCollected">The latest exchange with a message it has not collected, or null when it collected every one.</param>
    /// <param name="ReadReply">Whether what it collected there is a later message than the one the exchange began with.</param>
    private sealed record Owed(
        AgentName Agent, DateTimeOffset? Collected, int Uncollected, DateTimeOffset Sent, long? OwnRequest, long Exchange,
        long? NotCollected, bool ReadReply);

    /// <summary>Each agent the person waits on here, and what it has collected, unless it waits on somebody here.</summary>
    private static List<Owed> Owing(
        ConversationExport export, IReadOnlyList<WaitingEdge> waiting, AgentName me)
    {
        ArgumentNullException.ThrowIfNull(export);
        ArgumentNullException.ThrowIfNull(waiting);

        var open = export.Exchanges.Where(e => e.State == ExchangeState.Open).ToDictionary(e => e.ExchangeId);
        var here = waiting.Where(edge => open.ContainsKey(edge.ExchangeId)).ToList();

        // A to-do it left for the person is theirs to do, whenever they like: it does not hold up the answer it owes.
        var asking = here.Where(edge => !ResultTodos.IsTodo(open[edge.ExchangeId].RequestGroup)).Select(edge => edge.Waiter).ToHashSet();

        return
        [
            .. here
                .Where(edge => edge.Waiter == me && edge.WaitedOn != me && !asking.Contains(edge.WaitedOn))
                .Select(edge => (edge.WaitedOn, edge.ExchangeId, To: export.Messages
                    .Where(message => message.ExchangeId == edge.ExchangeId && message.To == edge.WaitedOn)
                    .OrderBy(message => message.Id)
                    .ToList()))
                .Where(entry => entry.To.Count > 0)
                .GroupBy(entry => entry.WaitedOn)
                .Select(agent =>
                {
                    var latest = agent.MaxBy(entry => entry.To[^1].Id);
                    var own = OwnRequestOf(latest);

                    // Said only of a reply it collected, and then with when it collected that reply: a reply still
                    // waiting for it, or the time it read something else, would make both halves untrue.
                    var read = own is not null ? latest
                        : agent.Where(entry => entry.To[^1].DeliveredUtc is not null)
                            .OrderByDescending(entry => entry.To[^1].DeliveredUtc).ThenByDescending(entry => entry.To[^1].Id)
                            .FirstOrDefault(latest);
                    var unread = agent.Where(entry => entry.To.Any(message => message.DeliveredUtc is null)).ToList();

                    return new Owed(
                        agent.Key,
                        read.To[^1].DeliveredUtc,
                        unread.Sum(entry => entry.To.Count(message => message.DeliveredUtc is null)),
                        agent.Max(entry => entry.To[^1].CreatedUtc),
                        own,
                        read.ExchangeId,
                        unread.Count == 0 ? null : unread.MaxBy(entry => entry.To[^1].Id).ExchangeId,
                        export.Messages.First(message => message.ExchangeId == read.ExchangeId).Id != read.To[^1].Id);
                }),
        ];

        // The latest it owes a word on is the person's reply on a Request of its own to them, and it collected it (feature 073).
        long? OwnRequestOf((AgentName WaitedOn, long ExchangeId, List<Message> To) latest) =>
            open[latest.ExchangeId].Requester == latest.WaitedOn && latest.To[^1].From == me && latest.To[^1].DeliveredUtc is not null
                ? latest.ExchangeId
                : null;
    }

    /// <summary>When, as short as it can be: the time of day today, with the day before it on any other.</summary>
    /// <param name="at">The instant.</param>
    /// <param name="now">Now.</param>
    /// <param name="clock">The zone, or null for this machine's.</param>
    /// <returns>For example <c>at 2:43 PM</c>.</returns>
    internal static string When(DateTimeOffset at, DateTimeOffset now, PersonClock? clock)
    {
        clock ??= PersonClock.Here;

        return (clock.DayOf(at) == clock.DayOf(now) ? "at " : "on " + LocalTime.DayMonth(at, clock) + " at ")
            + LocalTime.ShortClock(at, clock);
    }
}
