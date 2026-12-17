using System.Globalization;
using Parley.Core;

namespace Parley.Client.Views;

/// <summary>Why an agent that owes the person an answer is not working, as far as it decides what a person can do.</summary>
public enum RestReason
{
    /// <summary>Its turn ended, or nothing runs it, and it can be started.</summary>
    Stopped,

    /// <summary>Its last turn had a tool call refused for want of permission, which a start alone does not mend.</summary>
    Refused,

    /// <summary>A person froze it, so nothing starts it.</summary>
    Frozen,

    /// <summary>No node holds its machine, so nothing can start it.</summary>
    Unreachable,

    /// <summary>Nothing runs it, and a project could not be read, so a freeze there is not known and it is not started.</summary>
    NotKnown,

    /// <summary>It is attached, and a project that could not be read may have given it a turn, so it is not known to be at rest.</summary>
    Unsure,

    /// <summary>Its runner cannot take turns (feature 049), so a start would do nothing; Parley starts it again by itself.</summary>
    Runner,
}

/// <summary>An agent that read the person's message in this conversation, owes the answer, and is not working on anything.</summary>
/// <param name="Agent">The agent, as this conversation names it.</param>
/// <param name="Read">When it collected the latest message it owes an answer to here.</param>
/// <param name="Reason">Why, as far as it decides what can be done.</param>
/// <param name="Refused">How many tool calls its last turn had refused.</param>
/// <param name="Start">Where a start is asked, or null where none is offered.</param>
/// <param name="Unknown">Which project could not be read, in words, when <see cref="RestReason.NotKnown"/> or <see cref="RestReason.Unsure"/>.</param>
/// <param name="LastTurn">When its last turn ended in any project, or null when no node said.</param>
/// <param name="Key">What makes it one agent in every project, so a start asked from one conversation is known in another.</param>
/// <param name="FrozenIn">The other project it is frozen in, when <see cref="RestReason.Frozen"/> and it is not frozen in this one.</param>
/// <param name="Runner">Why its runner cannot take turns, when <see cref="RestReason.Runner"/>.</param>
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
    string? FrozenIn = null,
    RunnerProblem? Runner = null)
{
    /// <summary>How long an agent is given between two turns, or between collecting a message and its turn being reported, before it
    /// is said not to be working.</summary>
    /// <remarks>The conversation, the wait-for graph and each registry are read one after another, so an agent that answers
    /// between two of them would otherwise be said to have stopped for one draw.</remarks>
    public static readonly TimeSpan Settled = TimeSpan.FromSeconds(10);

    /// <summary>Each agent that read the person's message here, owes the answer, and is known not to be working.</summary>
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

        foreach (var (agent, collected) in Owing(export, waiting, me))
        {
            // Its row here already carries a turn found in another project, on whatever row that project keeps, so the notice and the
            // working tile never show together.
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

            // With no process attached there is no turn to miss, and only a freeze is not known.
            if (attached && rest.Offers.Missing is { } missing)
            {
                found.Add(new NotWorkingHere(agent, collected, RestReason.Unsure, 0, null, missing, last?.LastEnded, key));
                continue;
            }

            // As its held-up card does (RunnerHolds.HeldBy): a start would only meet the same refusal, and the banner says
            // what to do.
            var held = rows.Select(row => RunnerHolds.HeldBy(row.Agent)).FirstOrDefault(problem => problem is not null);
            var start = held is null ? rest.Offers.Start ?? rest.Offers.Turn : null;
            var reason = rest.Offers.Frozen ? RestReason.Frozen
                : held is not null ? RestReason.Runner
                : rows.All(row => row.Agent.Presence == AgentPresence.Stranded) ? RestReason.Unreachable
                : start is null ? RestReason.NotKnown
                : last is { LastPermissionDenials: > 0 } ? RestReason.Refused
                : RestReason.Stopped;

            found.Add(new NotWorkingHere(
                agent, collected, reason, last?.LastPermissionDenials ?? 0, start, rest.Offers.Unknown, last?.LastEnded, key,
                own.Frozen ? null : rows.FirstOrDefault(row => row.Agent.Frozen).Project,
                reason == RestReason.Runner ? held : null));
        }

        return [.. found.OrderBy(entry => entry.Read).ThenBy(entry => entry.Agent.Value, StringComparer.Ordinal)];
    }

    /// <summary>Whether any agent could have an entry, so a page reads the other projects only then.</summary>
    /// <param name="export">The conversation.</param>
    /// <param name="waiting">The project's wait-for graph.</param>
    /// <param name="me">The person's seat in this project.</param>
    /// <returns>True when an agent here has read the person's message and owes the answer.</returns>
    public static bool Possible(ConversationExport export, IReadOnlyList<WaitingEdge> waiting, AgentName me) =>
        Owing(export, waiting, me).Count > 0;

    /// <summary>The notice's first line.</summary>
    /// <param name="asked">When a person asked for a start that has not yet begun a turn, or null.</param>
    /// <returns>For example <c>billing@server-b is not working.</c></returns>
    public string Head(DateTimeOffset? asked = null) => (asked, Reason) switch
    {
        (not null, _) => $"{Agent.Value} is not working yet.",
        (_, RestReason.Refused) => $"{Agent.Value} is not working: "
            + (Refused == 1 ? "1 permission was refused." : $"{Refused.ToString(CultureInfo.InvariantCulture)} permissions were refused."),
        (_, RestReason.Stopped) => $"{Agent.Value} is not working.",
        (_, RestReason.Unsure) => $"{Agent.Value} may not be working.",
        _ => $"{Agent.Value} is not working, and can’t be started now.",
    };

    /// <summary>What the notice says under its first line.</summary>
    /// <param name="now">Now.</param>
    /// <param name="asked">When a person asked for a start that has not yet begun a turn, or null.</param>
    /// <param name="failed">When a person asked for a start that did not take, or null.</param>
    /// <param name="zone">The zone the times are shown in, or null for this machine's.</param>
    /// <returns>What can be done, then when it read the message.</returns>
    public string Why(DateTimeOffset now, DateTimeOffset? asked = null, DateTimeOffset? failed = null, TimeZoneInfo? zone = null)
    {
        if (asked is { } at)
        {
            return $"You asked for it to start {When(at, now, zone)}. It shows as working here once it begins.";
        }

        var did = Reason switch
        {
            RestReason.Refused => "Allow it in that repository’s settings, then start it. ",
            RestReason.Frozen when FrozenIn is { } other => $"It is frozen in {other}. Unfreeze it in that project’s Agents list first. ",
            RestReason.Frozen => "It is frozen. Unfreeze it in this project’s Agents list first. ",
            RestReason.Unreachable => $"Parley is not running on its machine, {Agent.Machine}. Check that {Agent.Machine} is on and Parley is "
                + "running there, then start it here. ",
            RestReason.Unsure => $"{Unknown}, so Parley can’t tell whether it is working there. ",
            RestReason.NotKnown => $"{Unknown ?? "A project could not be read, so a freeze there is not known"}. ",
            RestReason.Runner when Runner is { } problem =>
                $"It is held: {RunnerHolds.State(problem, zone ?? TimeZoneInfo.Local)}. The banner at the top says what to do, "
                + "and Parley starts it again by itself once Claude works. ",
            _ => string.Empty,
        };

        return (failed is { } tried ? $"The start you asked for {When(tried, now, zone)} did not work. " : string.Empty)
            + did + $"It read this {When(Read, now, zone)} and still owes you an answer.";
    }

    /// <summary>Each agent the person waits on here that collected the latest message, with when, unless it waits on somebody here.</summary>
    private static List<(AgentName Agent, DateTimeOffset Collected)> Owing(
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
                .Select(edge => (edge.WaitedOn, Collected: export.Messages
                    .Where(message => message.ExchangeId == edge.ExchangeId && message.To == edge.WaitedOn)
                    .MaxBy(message => message.Id)?.DeliveredUtc))
                .Where(entry => entry.Collected is not null)
                .GroupBy(entry => entry.WaitedOn)
                .Select(agent => (agent.Key, agent.Max(entry => entry.Collected!.Value))),
        ];
    }

    /// <summary>When, as short as it can be: the time of day today, with the day before it on any other.</summary>
    private static string When(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo? zone)
    {
        var local = TimeZoneInfo.ConvertTime(at, zone ?? TimeZoneInfo.Local);
        var today = TimeZoneInfo.ConvertTime(now, zone ?? TimeZoneInfo.Local);

        return local.Date == today.Date
            ? "at " + local.ToString("HH:mm", CultureInfo.InvariantCulture)
            : "on " + local.ToString("d MMM", CultureInfo.InvariantCulture) + " at " + local.ToString("HH:mm", CultureInfo.InvariantCulture);
    }
}
