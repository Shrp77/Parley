using System.Globalization;
using Parley.Core;

namespace Parley.Client.Views;

/// <summary>A Request in a conversation, and the message that is its entry there.</summary>
/// <param name="Exchange">The exchange.</param>
/// <param name="Entry">The exchange's first message in this conversation: its Request.</param>
/// <param name="Closed">Whether the exchange has closed.</param>
public readonly record struct RequestHere(long Exchange, long Entry, bool Closed = false);

/// <summary>How many agents are at work, or are not, in the parts a narrow surface may shorten.</summary>
/// <param name="Count">How many.</param>
/// <param name="Agents">For example <c>agents are</c>, which may be left out of sight where there is no room.</param>
/// <param name="Doing">For example <c>not working</c>, which with the count is always shown.</param>
public readonly record struct AgentCount(int Count, string Agents, string Doing)
{
    /// <inheritdoc/>
    public override string ToString() => $"{Count.ToString(CultureInfo.InvariantCulture)} {Agents} {Doing}";
}

/// <summary>What one agent is doing about a Request of a conversation, said on that Request.</summary>
/// <param name="Agent">The agent, as this conversation names it.</param>
/// <param name="On">The Request it is said on, or null when the agent named only the conversation: that is said above the message box
/// and on no Request.</param>
/// <param name="Also">The other open Requests here that it holds, oldest first.</param>
/// <param name="Busy">What it has running for this, or null when it is not at work.</param>
/// <param name="Resting">That it owes a word and is not working, or null while it is at work.</param>
/// <remarks>
/// <para>
/// <b>One entry for each Request an agent linked its background work to, open or closed</b>, because the agent said so itself. A turn, and
/// work with no link, say nothing of which Request they are for (SPEC.md §11.6): such an agent is shown on the newest it holds, with the
/// others named, rather than claimed for each.
/// </para>
/// <para>
/// <b>Where an agent is at work is <see cref="ConversationWork"/>'s, and whether it has stopped with a word owed is
/// <see cref="NotWorkingHere"/>'s.</b> This only says on which Request, for both surfaces.
/// </para>
/// </remarks>
public sealed record WorkHere(
    AgentName Agent, RequestHere? On, IReadOnlyList<RequestHere> Also, Activity? Busy, NotWorkingHere? Resting)
{
    /// <summary>Gets whether the agent itself said the work is for this, with a task's link, so it is no guess.</summary>
    public bool Linked { get; init; }

    /// <summary>Gets how many sub-agents and commands it has running, of those said on this entry.</summary>
    public int Helpers => Busy?.BackgroundTasks ?? 0;

    /// <summary>Gets what follows the agent's name while it is at work: on a closed Request, that it still is.</summary>
    public string Says => On is { Closed: true } ? IsStillWorking : IsWorking;

    /// <summary>Gets what its work here is, for an entry on no Request: the one task's name, or how many there are; otherwise empty.</summary>
    /// <remarks>The name is the agent's own words, neutralised when the broker's row was read: draw it as text.</remarks>
    public string What => On is not null ? string.Empty
        : Busy?.Tasks is [{ Name.Length: > 0 } only] ? only.Name
        : Helpers > 0 ? HelpersSay(Helpers)
        : string.Empty;

    /// <summary>Who is at work on this conversation, and who owes a word on a Request in it and is not working.</summary>
    /// <param name="conversation">The conversation's identifier.</param>
    /// <param name="export">The conversation.</param>
    /// <param name="waiting">The project's wait-for graph.</param>
    /// <param name="activity">What each agent is doing, from <see cref="Activities.Of"/>.</param>
    /// <param name="resting">Who is not working, from <see cref="NotWorkingHere.Of"/>.</param>
    /// <param name="rows">This project's agents, with the turns other projects report of them; null when they could not be read, and then
    /// nobody is said to be at work.</param>
    /// <returns>The entries, in the order of the Requests they are said on, those on none last.</returns>
    /// <remarks>
    /// The same agent, with the same helpers, is said in every conversation where it holds a Request.
    /// </remarks>
    public static IReadOnlyList<WorkHere> Of(
        string conversation,
        ConversationExport export,
        IReadOnlyList<WaitingEdge> waiting,
        IReadOnlyDictionary<AgentName, Activity> activity,
        IReadOnlyList<NotWorkingHere> resting,
        IReadOnlyList<AgentRecord>? rows)
    {
        ArgumentNullException.ThrowIfNull(export);
        ArgumentNullException.ThrowIfNull(waiting);
        ArgumentNullException.ThrowIfNull(activity);
        ArgumentNullException.ThrowIfNull(resting);

        var requests = RequestsOf(export);
        var held = HeldRequest.Of(OpenIn(conversation, export, waiting));
        var places = ConversationWork
            .Of((rows ?? []).Select(AgentAtWork.Of), held, number => requests.ContainsKey(number) ? conversation : null)
            .Where(place => string.Equals(place.Conversation, conversation, StringComparison.Ordinal))
            .ToLookup(place => place.Agent);

        // As they stand in the conversation, so the last is the newest here: an exchange may have moved in with a lower number.
        List<RequestHere> HeldBy(AgentName agent) =>
            [.. held.Where(request => request.Agent == agent).Select(request => requests[request.Exchange]).OrderBy(request => request.Entry)];

        var found = new List<WorkHere>();

        foreach (var row in rows ?? [])
        {
            if (!places.Contains(row.Name))
            {
                continue;
            }

            var tasks = row.Turns?.Named ?? [];
            var doing = activity.GetValueOrDefault(row.Name);
            var holds = HeldBy(row.Name);
            var linked = places[row.Name].Where(place => place.Linked)
                .Select(place => place.Exchange is { } number ? requests[number] : (RequestHere?)null)
                .ToList();

            found.AddRange(linked.Select(on =>
            {
                List<BackgroundTask> its = [.. tasks.Where(task => task.Link is { } link && Names(link, on, conversation))];

                return new WorkHere(
                    row.Name,
                    on,
                    on is { Closed: false } ? [.. holds.Where(other => other.Exchange != on.Value.Exchange && !linked.Contains(other))] : [],
                    new Activity(
                        doing?.Doing == Doing.Working ? Doing.Working : Doing.Background, doing?.Since, BackgroundTasks: its.Count, Tasks: its),
                    null) { Linked = true };
            }));

            // What the agent did not say itself goes on the newest it holds, unless it named one of those.
            if (doing?.Doing is Doing.Working or Doing.Background && holds.Count > 0 && !holds.Exists(request => linked.Contains(request)))
            {
                List<BackgroundTask> others = [.. tasks.Where(task => !linked.Exists(on => task.Link is { } link && Names(link, on, conversation)))];
                var count = doing.BackgroundTasks - (tasks.Count - others.Count);

                if (doing.Doing == Doing.Working || count > 0)
                {
                    found.Add(new WorkHere(row.Name, holds[^1], holds[..^1], doing with { BackgroundTasks = count, Tasks = others }, null));
                }
            }
        }

        // One read may still find an agent resting while another has it at work: what it is doing wins. Not over a start that waits for
        // memory for another Request: both are so.
        found.AddRange(resting
            .Where(rest => requests.ContainsKey(rest.Exchange) && found.TrueForAll(entry => entry.Agent != rest.Agent
                || (rest.Reason == RestReason.Memory && entry.Linked && entry.On?.Exchange != rest.Exchange)))
            .Select(rest => new WorkHere(
                rest.Agent,
                requests[rest.Exchange],
                [.. HeldBy(rest.Agent).Where(request => request.Exchange != rest.Exchange)],
                null,
                rest))
            .ToList());

        return
        [
            .. found.OrderBy(entry => entry.On?.Entry ?? long.MaxValue).ThenBy(entry => entry.Agent.Value, StringComparer.Ordinal),
        ];
    }

    /// <summary>Whether a task's link names this Request, or for none the conversation.</summary>
    private static bool Names(TaskLink link, RequestHere? on, string conversation) => on is { } request
        ? ConversationWork.ExchangeOf(link) == request.Exchange
        : link.Kind == TaskLinkKind.Conversation && string.Equals(link.Target, conversation, StringComparison.Ordinal);

    /// <summary>Each exchange that has a message here, by its number.</summary>
    /// <param name="export">The conversation.</param>
    /// <returns>The exchanges.</returns>
    internal static IReadOnlyDictionary<long, RequestHere> RequestsOf(ConversationExport export)
    {
        var closed = export.Exchanges.Where(exchange => exchange.State != ExchangeState.Open).Select(exchange => exchange.ExchangeId).ToHashSet();

        return export.Messages.GroupBy(message => message.ExchangeId)
            .ToDictionary(thread => thread.Key, thread => new RequestHere(thread.Key, thread.Min(message => message.Id), closed.Contains(thread.Key)));
    }

    /// <summary>The conversation's open exchanges, as the broker reads them from its store to list conversations.</summary>
    /// <param name="conversation">The conversation's identifier.</param>
    /// <param name="export">The conversation.</param>
    /// <param name="waiting">The project's wait-for graph.</param>
    /// <returns>One for each open exchange that began with a Request.</returns>
    internal static IReadOnlyList<OpenWork> OpenIn(string conversation, ConversationExport export, IReadOnlyList<WaitingEdge> waiting)
    {
        var open = export.Exchanges.Where(exchange => exchange.State == ExchangeState.Open).Select(exchange => exchange.ExchangeId).ToHashSet();
        var owed = waiting.Where(edge => open.Contains(edge.ExchangeId))
            .GroupBy(edge => edge.ExchangeId)
            .ToDictionary(edges => edges.Key, edges => edges.First().WaitedOn);

        return
        [
            .. export.Messages.Where(message => open.Contains(message.ExchangeId))
                .GroupBy(message => message.ExchangeId)
                .Select(thread => thread.OrderBy(message => message.Id).ToList())
                .Where(thread => thread[0].Type == MessageType.Request)
                .Select(thread => new OpenWork(
                    thread[0].ExchangeId,
                    conversation,
                    thread[0].From,
                    thread[0].To,
                    owed.GetValueOrDefault(thread[0].ExchangeId, thread[0].To),
                    thread[0].DeliveredUtc is not null,
                    thread.FindLast(message => message.To == thread[0].From) is { DeliveredUtc: not null })),
        ];
    }

    /// <summary>What follows the agent's name while it is at work on an open Request.</summary>
    public const string IsWorking = "is working on this";

    /// <summary>What follows the agent's name while it is at work on a Request that has closed.</summary>
    public const string IsStillWorking = "is still working on this";

    /// <summary>How many agents are at work, or are not, as said before their names.</summary>
    /// <param name="alike">What is said of them, all at work or all resting. Not empty. An agent there twice is counted once.</param>
    /// <returns>For example <c>2 agents are working</c> or <c>1 agent is not working</c>, in its parts.</returns>
    /// <remarks>Where it is not known that one has stopped, it claims no more than that agent's own notice does.</remarks>
    public static AgentCount AgentsSay(IReadOnlyList<WorkHere> alike)
    {
        ArgumentNullException.ThrowIfNull(alike);

        var count = alike.Select(entry => entry.Agent).Distinct().Count();
        var agents = count == 1 ? "agent" : "agents";
        var are = count == 1 ? "agent is" : "agents are";

        return alike.All(entry => entry.Busy is not null) ? new(count, are, "working")
            : alike.Any(entry => entry.Resting?.Reason == RestReason.Unsure) ? new(count, agents, "may not be working")
            : alike.All(entry => entry.Resting?.Reason == RestReason.Memory) ? new(count, are, MemoryHolds.Reason)
            // One that waits for memory has work and goes on by itself, so it is never counted as not working.
            : alike.Any(entry => entry.Resting?.Reason == RestReason.Memory) ? new(count, are, "held up")
            : new(count, are, "not working");
    }

    /// <summary>What is said before the numbers of the other Requests an agent holds.</summary>
    /// <param name="others">How many others.</param>
    /// <returns>For example <c>It also holds exchange</c>, which its number follows.</returns>
    public static string AlsoHolds(int others) => others == 1 ? "It also holds exchange" : "It also holds exchanges";

    /// <summary>What is said after the other Requests an agent at work holds, unless it said itself which one it is on.</summary>
    /// <param name="others">How many others.</param>
    /// <returns>The sentence.</returns>
    public static string CannotTell(int others) =>
        others == 1 ? "Parley can’t tell which one it is on." : "Parley can’t tell which of them it is on.";

    /// <summary>How many helpers, as the button that lists them says it.</summary>
    /// <param name="helpers">How many.</param>
    /// <returns>For example <c>3 helpers</c>.</returns>
    public static string HelpersSay(int helpers) =>
        helpers == 1 ? "1 helper" : helpers.ToString(CultureInfo.InvariantCulture) + " helpers";

    /// <summary>What an agent at work is said to be doing, on a surface that writes it in lines.</summary>
    /// <param name="name">The agent's name, as the surface shows it.</param>
    /// <param name="now">Now, for how long its turn has run.</param>
    /// <returns>For example <c>◆ orders is working on this with 3 helpers, 6m</c>, then a line for the others it holds.</returns>
    /// <remarks>Only for an entry on a Request whose <see cref="Busy"/> is not null; none for any other.</remarks>
    public IReadOnlyList<string> Lines(string name, DateTimeOffset now)
    {
        if (Busy is not { } busy || On is null)
        {
            return [];
        }

        var first = $"{Activities.Mark(busy)} {name} {Says}"
            + (Helpers > 0 ? $" with {HelpersSay(Helpers)}" : string.Empty)
            + (busy is { Doing: Doing.Working, Since: { } since } ? $", {Activities.For(since, now)}" : string.Empty);

        return Also.Count == 0
            ? [first]
            : [first, $"{AlsoHolds(Also.Count)} {Numbers(Also.Select(other => other.Exchange))}{(Linked ? "." : ", above. " + CannotTell(Also.Count))}"];
    }

    /// <summary>Exchange numbers in a sentence.</summary>
    /// <param name="exchanges">The exchanges.</param>
    /// <returns>For example <c>#3, #5 and #8</c>.</returns>
    internal static string Numbers(IEnumerable<long> exchanges)
    {
        var numbers = exchanges.Select(exchange => "#" + exchange.ToString(CultureInfo.InvariantCulture)).ToList();

        return numbers.Count == 1 ? numbers[0] : string.Join(", ", numbers[..^1]) + " and " + numbers[^1];
    }
}
