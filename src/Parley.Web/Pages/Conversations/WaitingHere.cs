using Parley.Client.Rendering;
using Parley.Client.Seating;
using Parley.Core;

namespace Parley.Web.Pages.Conversations;

/// <summary>One thing waiting on the person in a conversation, at its place among them.</summary>
/// <param name="From">The agent that waits.</param>
/// <param name="Question">What it waits for.</param>
/// <param name="Place">Its place by age, 1 the oldest, however a list of them is sorted.</param>
/// <param name="Asked">What asking whether it is still open came to, when it was asked.</param>
public sealed record WaitingEntry(AgentName From, WaitingQuestion Question, int Place, AskedMark? Asked);

/// <summary>That an agent was asked whether one thing is still open, from the conversation's record.</summary>
/// <param name="AtUtc">When.</param>
/// <param name="Replied">Whether it has replied; the thing still waits, so it said this one is still open.</param>
/// <param name="Answer">The message it replied with, when it is held here.</param>
public sealed record AskedMark(DateTimeOffset AtUtc, bool Replied, long? Answer);

/// <summary>An agent asked which of its things are still open that has not answered yet.</summary>
/// <param name="Agent">The agent.</param>
/// <param name="AtUtc">When it was asked.</param>
public sealed record AskedAgent(AgentName Agent, DateTimeOffset AtUtc);

/// <summary>
/// Everything waiting on the person in one conversation, as one list in the conversation's order, with who can be asked
/// whether it is still open and who was (feature 075).
/// </summary>
/// <remarks>
/// <b>Who was asked is read from the conversation, never from what this console remembers</b>, so it is still said after a
/// restart, on another device, and when the terminal or the Inbox asked.
/// </remarks>
public sealed class WaitingHere
{
    /// <summary>The most agents a sentence names before it only counts them.</summary>
    private const int MostNamed = 3;

    private readonly Dictionary<long, WaitingEntry> _byExchange;

    private WaitingHere(IReadOnlyList<WaitingEntry> entries, IReadOnlyList<AgentName> toAsk, IReadOnlyList<AskedAgent> asked)
    {
        Entries = entries;
        ToAsk = toAsk;
        Asked = asked;
        _byExchange = entries.ToDictionary(entry => entry.Question.Exchange);
    }

    /// <summary>Gets a conversation where nothing waits.</summary>
    public static WaitingHere Nothing { get; } = new([], [], []);

    /// <summary>Gets each thing waiting, the oldest first.</summary>
    public IReadOnlyList<WaitingEntry> Entries { get; }

    /// <summary>Gets the agents a press would ask: each with something here that no unanswered ask of it covers.</summary>
    public IReadOnlyList<AgentName> ToAsk { get; }

    /// <summary>Gets the agents asked about something here that have not answered yet, the one asked first first.</summary>
    public IReadOnlyList<AskedAgent> Asked { get; }

    /// <summary>Reads what waits out of a conversation.</summary>
    /// <param name="export">The conversation.</param>
    /// <param name="waiting">What waits on the person in it, by agent.</param>
    /// <param name="project">The project.</param>
    /// <param name="conversation">The conversation's name.</param>
    /// <param name="me">The person's seat.</param>
    /// <returns>The list.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static WaitingHere Of(
        ConversationExport export, IReadOnlyList<WaitingOn> waiting, string project, string conversation, AgentName me)
    {
        ArgumentNullException.ThrowIfNull(export);
        ArgumentNullException.ThrowIfNull(waiting);

        var asks = StillOpen.AskedIn(export, project, conversation, me)
            .Select(asked => (asked.AtUtc, Standing: StillOpen.Standing(asked.Ask, asked.Ask.Exchange!.Value, export)))
            .ToList();
        var standings = asks.Select(ask => ask.Standing).ToList();

        AskedMark? MarkOf(long exchange)
        {
            if (StillOpen.MarkFor(standings, project, exchange) is not { } mark)
            {
                return null;
            }

            var answer = mark.Replied
                ? export.Messages.LastOrDefault(message => message.ExchangeId == mark.Ask && message.Type == MessageType.Result)
                : null;

            return new AskedMark(asks.First(ask => ask.Standing.Ask.Exchange == mark.Ask).AtUtc, mark.Replied, answer?.Id);
        }

        // By the message each is asked in, which is where it is on the page. One whose message is not held here is older than
        // every one that is, or was asked elsewhere, so it comes first.
        List<WaitingEntry> entries =
        [
            .. waiting
                .SelectMany(on => on.Questions.Select(question => (on.Peer, Question: question)))
                .OrderBy(entry => entry.Question.At ?? 0)
                .ThenBy(entry => entry.Question.Exchange)
                .Select((entry, at) => new WaitingEntry(entry.Peer, entry.Question, at + 1, MarkOf(entry.Question.Exchange)))
        ];

        var toAsk = new List<AgentName>();
        var asked = new List<AskedAgent>();

        // The round's own rule (StillOpen.AskAsync): an agent is asked again only when it has replied, or when something has
        // come since that the ask it has not answered did not list.
        foreach (var mine in entries.Where(entry => StillOpen.AsksAbout(entry.From)).GroupBy(entry => entry.From))
        {
            var open = asks.LastOrDefault(ask =>
                ask.Standing.Ask.Agent == mine.Key
                && ask.Standing.State is StillOpen.Waiting or StillOpen.AskedBack
                && mine.All(entry => ask.Standing.Ask.Questions.Contains(entry.Question.Exchange)));

            if (open.Standing is null)
            {
                toAsk.Add(mine.Key);
            }
            else
            {
                asked.Add(new AskedAgent(mine.Key, open.AtUtc));
            }
        }

        return new WaitingHere(entries, toAsk, [.. asked.OrderBy(agent => agent.AtUtc)]);
    }

    /// <summary>The thing one exchange is, when it waits on the person.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <returns>The entry, or <see langword="null"/>.</returns>
    public WaitingEntry? Entry(long exchange) => _byExchange.GetValueOrDefault(exchange);

    /// <summary>The nearest thing waiting above or below one on the page, whatever order the list is in.</summary>
    /// <param name="from">The entry to go from.</param>
    /// <param name="step">-1 for the one above, 1 for the one below.</param>
    /// <returns>The message it is asked in, or <see langword="null"/> at either end.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="from"/> is <see langword="null"/>.</exception>
    public long? Beside(WaitingEntry from, int step)
    {
        ArgumentNullException.ThrowIfNull(from);

        for (var at = from.Place - 1 + step; at >= 0 && at < Entries.Count; at += step)
        {
            if (Entries[at].Question.At is { } message && message != from.Question.At)
            {
                return message;
            }
        }

        return null;
    }

    /// <summary>What the foot of the list says a press will do, or why there is no pressing.</summary>
    /// <param name="named">How the page names an agent.</param>
    /// <param name="now">When it is said.</param>
    /// <returns>One sentence for what has been asked and one for what a press asks, each only when there is something to say.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="named"/> is <see langword="null"/>.</exception>
    public IReadOnlyList<string> AskSays(Func<AgentName, string> named, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(named);

        if (Entries.Count == 0)
        {
            return ["Nothing waits on you here, so there is nobody to ask."];
        }

        if (ToAsk.Count == 0 && Asked.Count == 0)
        {
            return ["Only Parley itself waits on you here, so there is nobody to ask."];
        }

        var says = new List<string>();

        // Those asked in one press are asked within one minute, so they are one sentence.
        foreach (var round in Asked.GroupBy(agent => LocalTime.ShortMoment(agent.AtUtc, now: now)))
        {
            var many = round.Count() > 1;

            says.Add($"Asked {Names(round.Select(agent => named(agent.Agent)))} at {round.Key}. "
                + $"{(many ? "They have" : "It has")} not answered yet.");
        }

        if (ToAsk.Count > 0)
        {
            says.Add($"Asks {Names(ToAsk.Select(named))}, only in this conversation. "
                + $"{(ToAsk.Count > 1 ? "They close" : "It closes")} what no longer needs you.");
        }

        return says;
    }

    private static string Names(IEnumerable<string> names)
    {
        var all = names.Order(StringComparer.Ordinal).ToList();

        return all.Count switch
        {
            1 => all[0],
            <= MostNamed => $"{string.Join(", ", all.SkipLast(1))} and {all[^1]}",
            var many => $"{many} agents"
        };
    }
}
