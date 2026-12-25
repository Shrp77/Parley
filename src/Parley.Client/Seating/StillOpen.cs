using Parley.Core;

namespace Parley.Client.Seating;

/// <summary>What one round of asking which questions are still open came to.</summary>
/// <param name="Asks">Every ask of the round: sent, kept from an earlier round still waiting on its reply, or refused.</param>
/// <param name="Asked">How many Requests went.</param>
/// <param name="About">How many questions they listed.</param>
/// <param name="Already">How many Requests were not sent again, one an agent and conversation, because an earlier ask is still waiting on its reply.</param>
/// <param name="Problems">Each Request that did not go, with why.</param>
public sealed record StillOpenRound(
    IReadOnlyList<StillOpenAsk> Asks, int Asked, int About, int Already, IReadOnlyList<string> Problems);

/// <summary>The Request a person sends an agent to ask which of its questions to them are still open.</summary>
/// <remarks>
/// <para>
/// <b>An ordinary Request, and no new protocol</b> (SPEC.md §5.6). The agent, never the broker or a surface, decides a
/// question is answered: it names the settled ones in <c>settles</c> on its reply, and the broker closes those. The
/// surface only lists what is open; it infers nothing from what anybody said.
/// </para>
/// <para>
/// <b>One a conversation for each agent</b>, because a reply can settle only exchanges in its own conversation. The
/// words are fixed and shown to the person before they send them, since they go out under the person's name.
/// </para>
/// </remarks>
public static class StillOpen
{
    /// <summary>What the Request says before it lists the questions.</summary>
    public const string Opening =
        "Are these questions still waiting on me? I may have answered them somewhere else, or they may no longer " +
        "matter. Name each one that is settled in settles and say so. For each one still open, say what you still need " +
        "from me.";

    /// <summary>What the Request says when the person asks in one conversation, about to-dos as well as questions.</summary>
    /// <remarks>
    /// It names the two ways an agent has to take back what no longer needs the person (SPEC.md §5.6): withdrawing, while
    /// they have not replied, and <c>settles</c>, once they have.
    /// </remarks>
    public const string OpeningHere =
        "Do these still need me? I may have done or answered them already, or they may no longer matter. Take back each one " +
        "that no longer needs me: withdraw it, or, where I have replied on it, name it in settles. For each one that is " +
        "left, say what you still need from me.";

    /// <summary>How much of each question is quoted back, so the agent can tell which one is meant.</summary>
    public const int Quoted = 200;

    /// <summary>The state of an ask that was not sent.</summary>
    public const string NotSent = "Not sent";

    /// <summary>The state of an ask whose conversation could not be read.</summary>
    public const string CouldNotBeRead = "Could not be read";

    /// <summary>The state of an ask the agent has answered.</summary>
    public const string Replied = "Replied";

    /// <summary>The state of an ask closed without the agent's reply: by the person, or with its conversation.</summary>
    /// <remarks>An agent's own Result never ends an exchange <see cref="ExchangeOutcome.Closed"/>, so that outcome is how
    /// it is told from a reply. It marks no item, since the agent said nothing, but the line still counts what it
    /// listed (<see cref="Banner"/>).</remarks>
    public const string ClosedUnanswered = "Closed without its reply";

    /// <summary>The state of an ask the agent asked the person something back on.</summary>
    public const string AskedBack = "Asked you something back";

    /// <summary>The state of an ask still waiting on the agent.</summary>
    public const string Waiting = "Waiting for its reply";

    /// <summary>What the latest asks did to one item still waiting on the person, if they asked about it.</summary>
    /// <param name="standings">Where each of the latest asks stands, from <see cref="StandingAsync"/>.</param>
    /// <param name="project">The item's project.</param>
    /// <param name="exchange">The item's exchange.</param>
    /// <returns>The mark, or <see langword="null"/> when no sent ask listed the item.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    /// <b>Only what the record says</b> (SPEC.md §5.6). The item is still waiting, so whatever the agent replied, it did not
    /// settle this one: a reply means it is still open. Nothing is read from the reply's words.
    /// </para>
    /// <para>
    /// An item two asks listed takes the later one, since an ask is sent again only when a new question joined it.
    /// </para>
    /// </remarks>
    public static StillOpenMark? MarkFor(IReadOnlyList<StillOpenStanding> standings, string project, long exchange)
    {
        ArgumentNullException.ThrowIfNull(standings);
        ArgumentNullException.ThrowIfNull(project);

        var standing = standings.LastOrDefault(row =>
            row.Ask.Exchange is not null
            && row.State is not (CouldNotBeRead or ClosedUnanswered)
            && string.Equals(row.Ask.Project, project, StringComparison.Ordinal)
            && row.Ask.Questions.Contains(exchange));

        return standing is { Ask.Exchange: { } ask }
            ? new StillOpenMark(standing.State == Replied, ask)
            : null;
    }

    /// <summary>The one line the Inbox shows above its list after a press, if anything was asked.</summary>
    /// <param name="standings">Where each of the latest asks stands, from <see cref="StandingAsync"/>.</param>
    /// <param name="stillWaits">Whether an item, by project and exchange, still waits on the person: what the list shows.
    /// An item in a project whose list could not be read should answer yes.</param>
    /// <returns>The line, or <see langword="null"/> when nothing was sent or nothing sent can be read as answered or
    /// waiting (each ask closed without its reply, moved, or not read).</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    /// Counted over the asks that went (owner, exchange #152): while any agent has still to reply it says who was asked and
    /// that closed items leave the list; once every one has, how many closed and how many still need the person.
    /// </para>
    /// <para>
    /// <b>Counted from the list, not from the asks' conversations.</b> Whether an item was closed is whether it has left
    /// what waits on the person, so an item moved to another conversation, closed by the person, or listed by two asks is
    /// counted once and as it stands; reading each ask's conversation guessed wrong about moved items both ways (gate
    /// rounds 5 and 6 on #132). An ask closed without its reply, moved, or not read still counts what it listed; it only
    /// has nobody left to wait on. Such asks alone draw no line: nobody said anything that can be read.
    /// </para>
    /// </remarks>
    public static StillOpenBanner? Banner(IReadOnlyList<StillOpenStanding> standings, Func<string, long, bool> stillWaits)
    {
        ArgumentNullException.ThrowIfNull(standings);
        ArgumentNullException.ThrowIfNull(stillWaits);

        var sent = standings.Where(row => row.Ask.Exchange is not null).ToList();

        if (sent.All(row => row.State is ClosedUnanswered or CouldNotBeRead))
        {
            return null;
        }

        var listed = sent
            .SelectMany(row => row.Ask.Questions.Select(question => (row.Ask.Project, Exchange: question)))
            .Distinct()
            .ToList();
        var about = listed.Count;
        var left = listed.Count(item => stillWaits(item.Project, item.Exchange));
        var closed = about - left;
        var agents = sent.Select(row => row.Ask.Agent).Distinct().Count();
        var key = string.Join(',', sent.Select(row => string.Create(
            System.Globalization.CultureInfo.InvariantCulture, $"{row.Ask.Project}/{row.Ask.Exchange}")));

        if (sent.Any(row => row.State is Waiting or AskedBack))
        {
            return new StillOpenBanner(
                $"Asked {agents} {(agents == 1 ? "agent" : "agents")} about {about} {(about == 1 ? "item" : "items")}. " +
                "Items they close leave this list.",
                Finished: false,
                key);
        }

        return new StillOpenBanner(
            left == 0
                ? $"{closed} of {about} closed. Nothing they were asked about still needs you."
                : $"{closed} of {about} closed. {left} still {(left == 1 ? "needs" : "need")} you.",
            Finished: true,
            key);
    }

    /// <summary>Writes the Request for one agent's questions in one conversation.</summary>
    /// <param name="questions">Each open exchange and what the agent last said on it.</param>
    /// <param name="here">Whether it asks in one conversation, in <see cref="OpeningHere"/>'s words.</param>
    /// <returns>The words of the Request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="questions"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// The exchange is named because <c>settles</c> takes exchanges; the quote is so the agent knows what each was without
    /// reading back. It is flattened to one line so a question cannot break the list it sits in.
    /// </remarks>
    public static string Ask(IEnumerable<(long Exchange, string Said)> questions, bool here = false)
    {
        ArgumentNullException.ThrowIfNull(questions);

        var lines = questions.Select(question => $"- exchange #{question.Exchange}: {Quote(question.Said)}");

        return (here ? OpeningHere : Opening) + "\n\n" + string.Join('\n', lines);
    }

    /// <summary>Whether something waiting on the person is what one conversation's ask asks about.</summary>
    /// <param name="from">Who waits.</param>
    /// <returns><see langword="true"/> for an agent's question or to-do; the facilitator receives nobody's work.</returns>
    public static bool AsksAbout(AgentName from) => !Facilitation.Is(from);

    /// <summary>Asks each agent in one project which of its questions to the person are still open.</summary>
    /// <param name="broker">The project's broker.</param>
    /// <param name="voice">The person's seat in it, which the Requests go out under.</param>
    /// <param name="project">The project's name.</param>
    /// <param name="earlier">What this surface asked before, so an agent still to reply is not asked twice.</param>
    /// <param name="conversation">
    /// The one conversation to ask in and about, to-dos included, or <see langword="null"/> for every one, questions only.
    /// </param>
    /// <param name="cancellationToken">Cancels the reads and sends.</param>
    /// <returns>Every ask of the round, sent, kept from before, or refused, and how many of each.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    /// <b>One implementation for every surface</b> (owner, 2026-11-06), so the console and the terminal ask the same agents
    /// the same thing. What is asked about is read from the broker here, never from what a surface last drew, so a screen
    /// left open cannot ask about a question already closed. Parley's own questions are left out: the facilitator receives
    /// nobody's work.
    /// </para>
    /// <para>
    /// <b>To-dos are asked about in one conversation, and not in every one.</b> Asked across every conversation, agents with
    /// nothing else to do would be set to work over a step that is the person's to take (owner, exchange #152). In the
    /// conversation the person has open, they ask on purpose, and its agent may since have seen a step done and can take it
    /// back (owner, exchange #394).
    /// </para>
    /// <para>
    /// <b>A second press does not ask twice.</b> An agent is asked again only once it has replied, or when a question has
    /// arrived since that its earlier ask did not list; then the new ask lists them all.
    /// </para>
    /// </remarks>
    public static async Task<StillOpenRound> AskAsync(
        BrokerClient broker,
        SeatVoice voice,
        string project,
        IReadOnlyList<StillOpenAsk> earlier,
        string? conversation = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(broker);
        ArgumentNullException.ThrowIfNull(voice);
        ArgumentNullException.ThrowIfNull(earlier);

        var me = voice.Name;
        var owed = await WaitingOnThePerson.ReadAsync(broker, me, cancellationToken).ConfigureAwait(false);
        var edges = await broker.WaitingAsync(cancellationToken).ConfigureAwait(false);
        var openNow = edges.Select(edge => edge.ExchangeId).ToHashSet();

        var asks = new List<StillOpenAsk>();
        var problems = new List<string>();
        var (asked, about, already) = (0, 0, 0);

        var groups = owed
            .Where(item => item.Message.ConversationId is { Length: > 0 } && AsksAbout(item.Message.From))
            .Where(item => conversation is null
                ? !item.CanMarkDone
                : string.Equals(item.Message.ConversationId, conversation, StringComparison.Ordinal))
            .GroupBy(item => (item.Message.From, Conversation: item.Message.ConversationId!));

        foreach (var group in groups)
        {
            var questions = group.Select(item => item.Message.ExchangeId).ToList();

            if (Pending(earlier, project, group.Key.From, group.Key.Conversation, questions, openNow) is { } waiting)
            {
                asks.Add(waiting);
                already++;
                continue;
            }

            // **What this surface remembers is not the whole record.** Another surface, or this one before a restart,
            // may have asked already: the broker holds that ask as the person's open Request to this agent, so it is
            // read from there before anything is sent.
            var mine = edges
                .Where(edge => edge.Waiter == me && edge.WaitedOn == group.Key.From)
                .Select(edge => edge.ExchangeId)
                .ToHashSet();

            if (mine.Count > 0
                && await AskedBeforeAsync(broker, me, project, group.Key.From, group.Key.Conversation, questions, mine, cancellationToken)
                    .ConfigureAwait(false) is { } recorded)
            {
                asks.Add(recorded);
                already++;
                continue;
            }

            var ask = Ask(group.Select(item => (item.Message.ExchangeId, PayloadShape.Spoken(item.Message.PayloadJson))), here: conversation is not null);
            var opened = await voice
                .RequestOpeningAsync(group.Key.From, ask, group.Key.Conversation, cancellationToken)
                .ConfigureAwait(false);

            asks.Add(new StillOpenAsk(
                project, group.Key.From, group.Key.Conversation, questions, opened.Exchange, opened.Reached ?? opened.Says));

            if (opened.Sent)
            {
                asked++;
                about += questions.Count;
            }
            else
            {
                problems.Add($"{group.Key.From.Value} in {group.Key.Conversation}: {opened.Says}");
            }
        }

        return new StillOpenRound(asks, asked, about, already, problems);
    }

    /// <summary>An earlier ask that still covers these questions and is still waiting on its reply, if there is one.</summary>
    /// <param name="earlier">What was asked last.</param>
    /// <param name="project">The project.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="conversation">The conversation.</param>
    /// <param name="questions">The questions open now.</param>
    /// <param name="openNow">Every exchange open in the project now.</param>
    /// <returns>The earlier ask, or <see langword="null"/> to ask again.</returns>
    internal static StillOpenAsk? Pending(
        IReadOnlyList<StillOpenAsk> earlier,
        string project,
        AgentName agent,
        string conversation,
        IReadOnlyCollection<long> questions,
        IReadOnlySet<long> openNow) =>
        earlier.FirstOrDefault(ask =>
            ask.Exchange is { } exchange
            && openNow.Contains(exchange)
            && ask.Project == project
            && ask.Agent == agent
            && ask.Conversation == conversation
            && questions.All(ask.Questions.Contains));

    /// <summary>An ask the broker holds open, from any surface, that already lists every one of these questions.</summary>
    /// <param name="broker">The project's broker.</param>
    /// <param name="me">The person's seat.</param>
    /// <param name="project">The project.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="conversation">The conversation.</param>
    /// <param name="questions">The questions open now.</param>
    /// <param name="open">The person's exchanges waiting on this agent.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The ask, or <see langword="null"/> when none covers them.</returns>
    /// <remarks>
    /// Recognised by the words it opens with and the exchanges it lists, both this class's own: an ask is the person's
    /// Request, so nothing else in the record marks it. A Request the person wrote that happens to begin the same way
    /// and list the same exchanges asks the same thing, so treating it as the ask is right.
    /// </remarks>
    private static async Task<StillOpenAsk?> AskedBeforeAsync(
        BrokerClient broker,
        AgentName me,
        string project,
        AgentName agent,
        string conversation,
        IReadOnlyCollection<long> questions,
        IReadOnlySet<long> open,
        CancellationToken cancellationToken)
    {
        var export = await broker.ExportAsync(conversation, cancellationToken).ConfigureAwait(false);

        return AskedIn(export, project, conversation, me)
            .LastOrDefault(asked => asked.Ask.Agent == agent
                && asked.Ask.Exchange is { } exchange && open.Contains(exchange)
                && questions.All(asked.Ask.Questions.Contains))?.Ask;
    }

    /// <summary>Every ask a conversation's record holds, from any surface, for this conversation alone or for every one.</summary>
    /// <param name="export">The conversation.</param>
    /// <param name="project">The project.</param>
    /// <param name="conversation">The conversation's name.</param>
    /// <param name="me">The person's seat.</param>
    /// <returns>Each ask with when it was sent, oldest first.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="export"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// Read from the record and not from what a surface remembers, so what was asked is still said after a restart and on
    /// another device.
    /// </remarks>
    public static IReadOnlyList<StillOpenAsked> AskedIn(
        ConversationExport export, string project, string conversation, AgentName me)
    {
        ArgumentNullException.ThrowIfNull(export);

        var asks = new List<StillOpenAsked>();

        foreach (var request in export.Messages.Where(m => m.Type == MessageType.Request && m.From == me).OrderBy(m => m.Id))
        {
            var said = PayloadShape.Spoken(request.PayloadJson);

            if (!said.StartsWith(Opening, StringComparison.Ordinal) && !said.StartsWith(OpeningHere, StringComparison.Ordinal))
            {
                continue;
            }

            var listed = System.Text.RegularExpressions.Regex
                .Matches(said, @"^- exchange #(\d+):", System.Text.RegularExpressions.RegexOptions.Multiline, TimeSpan.FromSeconds(1))
                .Select(match => long.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : -1)
                .Where(number => number > 0)
                .ToList();

            asks.Add(new StillOpenAsked(
                new StillOpenAsk(project, request.To, conversation, listed, request.ExchangeId, request.To.Value), request.CreatedUtc));
        }

        return asks;
    }

    /// <summary>What a surface says after asking.</summary>
    /// <param name="round">The round, or several summed.</param>
    /// <param name="here">Whether it asked in one conversation, where it asks about to-dos too.</param>
    /// <returns>The sentence.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="round"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <b>Requests, never agents</b>: an agent is asked once in each conversation it has questions in, so one agent may hold
    /// several asks, and a sentence that called them agents disagreed with the Inbox's own count of agents (exchange #157).
    /// </remarks>
    public static string Says(StillOpenRound round, bool here = false)
    {
        ArgumentNullException.ThrowIfNull(round);

        var sent = round.Asked == 0
            ? round.Already > 0 ? "Nothing new was sent." : "Nobody was asked."
            : $"Asked about {round.About} {(here ? "item" : "question")}{(round.About == 1 ? string.Empty : "s")} in {round.Asked} " +
              $"{(round.Asked == 1 ? "request" : "requests")}. Each agent closes the ones " +
              $"{(here ? "that no longer need you" : "already answered")} when it replies.";

        if (round.Already > 0)
        {
            sent += round.Already == 1
                ? " One request is still waiting on its reply, so it was not sent again."
                : $" {round.Already} requests are still waiting on their replies, so they were not sent again.";
        }

        return round.Problems.Count == 0 ? sent : sent + " Not sent: " + string.Join(" ", round.Problems);
    }

    /// <summary>Where each ask stands now, read from its conversation.</summary>
    /// <param name="asks">What was asked.</param>
    /// <param name="brokerFor">The broker of a project by name, or <see langword="null"/> when it is no longer known.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>One standing for each ask, in the order asked.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <remarks>One read per conversation, all at once.</remarks>
    public static async Task<IReadOnlyList<StillOpenStanding>> StandingAsync(
        IReadOnlyList<StillOpenAsk> asks,
        Func<string, BrokerClient?> brokerFor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asks);
        ArgumentNullException.ThrowIfNull(brokerFor);

        if (asks.Count == 0)
        {
            return [];
        }

        var reads = asks
            .Where(ask => ask.Exchange is not null)
            .Select(ask => (ask.Project, ask.Conversation))
            .Distinct()
            .ToDictionary(
                key => key,
                key => brokerFor(key.Project) is { } broker
                    ? BrokerDirectory.ReadAsync(async () =>
                        await broker.ExportAsync(key.Conversation, cancellationToken).ConfigureAwait(false))
                    : Task.FromResult(ProjectRead<ConversationExport>.Unreachable($"{key.Project} is no longer on this machine.")));

        await Task.WhenAll(reads.Values).ConfigureAwait(false);

        var rows = new List<StillOpenStanding>();

        foreach (var ask in asks)
        {
            if (ask.Exchange is not { } exchange)
            {
                rows.Add(new StillOpenStanding(ask, 0, NotSent, ask.Said));
                continue;
            }

            var read = await reads[(ask.Project, ask.Conversation)].ConfigureAwait(false);

            rows.Add(read.Value is { } export
                ? Standing(ask, exchange, export)
                : new StillOpenStanding(ask, 0, CouldNotBeRead, read.Problem ?? string.Empty));
        }

        return rows;
    }

    /// <summary>Where one ask stands, from its conversation.</summary>
    /// <param name="ask">What was asked.</param>
    /// <param name="exchange">The exchange the Request opened.</param>
    /// <param name="export">Its conversation as it stands.</param>
    /// <returns>The standing.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <remarks>
    /// The Request's exchange says whether the agent has replied, unless it was closed without a reply, and each
    /// question's says whether it is still open, whoever closed it. Only what is in the conversation is read: an
    /// exchange moved out of it is neither replied nor closed.
    /// </remarks>
    public static StillOpenStanding Standing(StillOpenAsk ask, long exchange, ConversationExport export)
    {
        ArgumentNullException.ThrowIfNull(ask);
        ArgumentNullException.ThrowIfNull(export);

        var open = export.Exchanges
            .Where(snapshot => snapshot.State == ExchangeState.Open)
            .Select(snapshot => snapshot.ExchangeId)
            .ToHashSet();

        var here = export.Exchanges.Select(snapshot => snapshot.ExchangeId).ToHashSet();

        // A move takes an exchange out of this conversation (SPEC.md §5.0), so absence says nothing about a reply or a
        // close: an ask moved away is not read, and a question moved away is not counted closed (gate round 5 on #132).
        if (!here.Contains(exchange))
        {
            return new StillOpenStanding(ask, 0, CouldNotBeRead, export.Destroyed is null
                ? "It was moved to another conversation."
                : "Its conversation was destroyed.");
        }

        var closed = ask.Questions.Count(question => here.Contains(question) && !open.Contains(question));
        var stillOpen = ask.Questions.Count - closed;

        if (export.Exchanges.Any(snapshot => snapshot.ExchangeId == exchange && snapshot.Outcome == ExchangeOutcome.Closed))
        {
            return new StillOpenStanding(ask, closed, ClosedUnanswered, "Closed before the agent replied.");
        }

        if (!open.Contains(exchange))
        {
            return new StillOpenStanding(ask, closed, Replied,
                stillOpen == 0 ? "Every question is closed." : $"{stillOpen} still open.");
        }

        var last = export.Messages.LastOrDefault(message => message.ExchangeId == exchange);

        return last is { Type: MessageType.Clarify } && last.From == ask.Agent
            ? new StillOpenStanding(ask, closed, AskedBack, "Answer it where it was asked.")
            : new StillOpenStanding(ask, closed, Waiting, ask.Said);
    }

    private static string Quote(string said)
    {
        var text = string.Join(' ', (said ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        return text.Length > Quoted ? text[..Quoted] + "…" : text;
    }
}
