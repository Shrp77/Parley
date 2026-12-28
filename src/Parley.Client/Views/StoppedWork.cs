using Parley.Client.Rendering;
using Parley.Core;

namespace Parley.Client.Views;

/// <summary>That an agent stopped working for a Request here and has sent nothing here since that work began.</summary>
/// <param name="Agent">The agent, as this conversation names it.</param>
/// <param name="On">The Request the work was for.</param>
/// <param name="Stopped">When it stopped.</param>
/// <param name="StillOpen">The exchanges open in the conversation now, in their order.</param>
/// <remarks>
/// <b>It says that the agent stopped and never that it finished its work</b> (SPEC.md §11.6): Parley saw the first and cannot see the
/// second. It is a line on the Request: no tag, no flag and no notification.
/// </remarks>
public sealed record StoppedWork(AgentName Agent, RequestHere On, DateTimeOffset Stopped, IReadOnlyList<long> StillOpen)
{
    /// <summary>What is said at the end of a conversation in which nothing is left to happen.</summary>
    public const string Finished = "Finished. Nothing is open in this conversation, and no agent is working on it.";

    /// <summary>How many open exchanges are named before the rest are counted.</summary>
    private const int MostNamed = 3;

    /// <summary>Each agent that stopped working for a Request here with nothing sent, each on its latest one.</summary>
    /// <param name="export">The conversation.</param>
    /// <param name="work">Who is at work here and who owes a word, from <see cref="WorkHere.Of"/>.</param>
    /// <param name="rows">This project's agents, or null when they could not be read.</param>
    /// <returns>The lines, in the order of the Requests they are said on.</returns>
    /// <remarks>
    /// <para>
    /// It goes when the agent next sends something here or works here again: a turn it has ended since, while it holds a Request here,
    /// was that. Where the Request already says that the agent owes a word and is not working, that says it, and more.
    /// </para>
    /// <para>
    /// Nothing is said of work for the conversation alone, which names no Request.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<StoppedWork> Of(
        ConversationExport export, IReadOnlyList<WorkHere> work, IReadOnlyList<AgentRecord>? rows)
    {
        ArgumentNullException.ThrowIfNull(export);
        ArgumentNullException.ThrowIfNull(work);

        var requests = WorkHere.RequestsOf(export);
        List<long> open = [.. requests.Values.Where(request => !request.Closed).OrderBy(request => request.Entry).Select(request => request.Exchange)];
        var held = HeldRequest.Of(WorkHere.OpenIn(string.Empty, export, [])).Select(request => request.Agent).ToHashSet();
        var found = new List<StoppedWork>();

        foreach (var row in rows ?? [])
        {
            var last = (row.Turns?.Ended ?? [])
                .Where(ended => ended.Stopped is not null)
                .Select(ended => (Work: ended, Number: ConversationWork.ExchangeOf(ended.Link)))
                .Where(ended => ended.Number is { } number && requests.ContainsKey(number))
                .OrderByDescending(ended => ended.Work.Stopped)
                .ThenByDescending(ended => ended.Number)
                .Select(ended => (ended.Work, On: requests[ended.Number!.Value]))
                .FirstOrDefault();

            if (last.Work is not { Stopped: { } stopped } ended
                || export.Messages.Any(message => message.From == row.Name && message.CreatedUtc >= ended.Began)
                || work.Any(entry => entry.Agent == row.Name
                    && (entry.Busy is not null || entry.Resting?.Exchange == last.On.Exchange))
                || (held.Contains(row.Name) && row.Turns?.LastEnded > stopped))
            {
                continue;
            }

            found.Add(new StoppedWork(row.Name, last.On, stopped, open));
        }

        return [.. found.OrderBy(line => line.On.Entry).ThenBy(line => line.Agent.Value, StringComparer.Ordinal)];
    }

    /// <summary>Whether a conversation had Requests, none of them is open, and nobody is at work on it.</summary>
    /// <param name="export">The conversation.</param>
    /// <param name="work">Who is at work here, from <see cref="WorkHere.Of"/>.</param>
    /// <param name="rows">This project's agents, or null when they could not be read.</param>
    /// <returns>True when a surface says <see cref="Finished"/>; false as well when nobody can say whether an agent in it is at work, or
    /// one runs background work that it did not say the place of.</returns>
    public static bool IsFinished(ConversationExport export, IReadOnlyList<WorkHere> work, IReadOnlyList<AgentRecord>? rows)
    {
        ArgumentNullException.ThrowIfNull(export);
        ArgumentNullException.ThrowIfNull(work);

        if (rows is null
            || export.Exchanges.Count == 0
            || export.Exchanges.Any(exchange => exchange.State == ExchangeState.Open)
            || work.Any(entry => entry.Busy is not null))
        {
            return false;
        }

        var parties = export.Messages.SelectMany(message => new[] { message.From, message.To }).ToHashSet();

        return !rows.Any(row => parties.Contains(row.Name) && MayWorkHereUnseen(row));
    }

    /// <summary>Whether an agent may be at work here with nobody able to say so.</summary>
    /// <remarks>A turn alone is no reason: it is claimed nowhere, and nearly every agent has one now and then.</remarks>
    private static bool MayWorkHereUnseen(AgentRecord row) => AgentAtWork.BusyOf(row) switch
    {
        Busy.No => false,
        Busy.Unknown => true,

        // The count is what the runner said and the list is bounded, so a task that is not listed has no known place either.
        _ => row.Turns is { } turns && turns.BackgroundTasks > turns.Named.Count(task => LinkedWork.Places(task.Link)),
    };

    /// <summary>The line.</summary>
    /// <param name="name">The agent's name, as the surface shows it.</param>
    /// <param name="now">Now, or null for the system's.</param>
    /// <param name="clock">The zone, or null for this machine's.</param>
    /// <returns>For example <c>orders stopped working at 2:43 PM and sent nothing after that. Nothing is open here now.</c></returns>
    public string Says(string name, DateTimeOffset? now = null, PersonClock? clock = null)
    {
        var stopped = $"{name} stopped working {NotWorkingHere.When(Stopped, now ?? DateTimeOffset.UtcNow, clock)}";

        return StillOpen.Count == 0
            ? $"{stopped} and sent nothing after that. Nothing is open here now."
            : $"{stopped}. Nothing new has come from it yet. {Open()}";
    }

    private string Open()
    {
        if (StillOpen.Count == 1)
        {
            return $"Exchange {WorkHere.Numbers(StillOpen)} is still open.";
        }

        var more = StillOpen.Count - MostNamed;

        return more <= 0
            ? $"Exchanges {WorkHere.Numbers(StillOpen)} are still open."
            : $"Exchanges {string.Join(", ", StillOpen.Take(MostNamed).Select(number => WorkHere.Numbers([number])))} and {more.ToString(System.Globalization.CultureInfo.InvariantCulture)} more are still open.";
    }
}
