using System.Globalization;
using System.Text.Json;
using Parley.Core;

namespace Parley.Client.Rendering;

/// <summary>What kind of line this is, which decides how a surface draws it.</summary>
public enum LineKind
{
    /// <summary>The words of a message.</summary>
    /// <remarks>Zero, so an unclassified line is body text and never mistaken for a header.</remarks>
    Body = 0,

    /// <summary>Who said what to whom, when, and what became of it.</summary>
    Header = 1,

    /// <summary>One outcome of a Result.</summary>
    Point = 2,

    /// <summary>The surface's own note about who was not party to a message.</summary>
    Annotation = 3,

    /// <summary>Nothing, separating one message from the next.</summary>
    Blank = 4,
}

/// <summary>One line of a transcript.</summary>
/// <param name="Text">What it says, already indented for its kind.</param>
/// <param name="Kind">What kind of line it is.</param>
/// <param name="Colour">
/// The sender's colour slot on a header, null everywhere else. Decoration only: every header names its
/// sender in words, so a reader who sees no colour loses nothing.
/// </param>
/// <param name="Message">
/// The message this line belongs to, or <see langword="null"/> for a line the surface wrote itself.
/// </param>
/// <remarks>
/// <para>
/// <b><paramref name="Message"/> is what lets a surface put one message in front of a reader</b> — the room's
/// "waiting on you" list names a thing owed and a person should read the question in its context rather than
/// in a list. Carried on the line rather than worked out by counting messages, because a count would be a
/// second opinion about the layout that this type already decides.
/// </para>
/// <para>
/// Null on the blank line between messages and on the record §14 leaves behind: a line the surface wrote is
/// not part of anybody's message, and answering "which message is this" with a guess would scroll a reader to
/// somewhere nothing was said.
/// </para>
/// </remarks>
public sealed record TranscriptLine(string Text, LineKind Kind, int? Colour, long? Message = null);

/// <summary>
/// A conversation laid out for somebody to read, rather than run together into one blob.
/// </summary>
/// <remarks>
/// <para>
/// <b>Headers are distinguished structurally, not by colour.</b> A header sits at column zero and nothing
/// else does, which survives every colour being stripped.
/// </para>
/// <para>
/// <b>Times are local here and UTC in the export.</b> A screen is read by the person in front of it; a file
/// is read by somebody else, somewhere else.
/// </para>
/// <para>
/// <b>Nothing a participant wrote may become structure.</b> A payload's newlines produce body lines, and a
/// body line is indented — so nobody can write a line that arrives at column zero and reads as a header.
/// </para>
/// </remarks>
public static class Reading
{
    /// <summary>How far body text is indented, in spaces.</summary>
    public const int Indent = 4;

    /// <summary>What a destroyed conversation says instead of a transcript.</summary>
    /// <param name="destroyed">The record §14 left behind.</param>
    /// <returns>The lines, in the order they are read.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="destroyed"/> is null.</exception>
    /// <remarks>Composed once, because this is the only account of the event that will ever exist.</remarks>
    public static IReadOnlyList<string> Gone(DestroyedConversation destroyed)
    {
        ArgumentNullException.ThrowIfNull(destroyed);

        var participants = destroyed.Participants.Count == 0
            ? "nobody"
            : string.Join(", ", destroyed.Participants.Select(agent => agent.Value));

        return
        [
            $"{destroyed.Id} was destroyed on {LocalTime.Write(destroyed.DestroyedUtc)}.",
            $"It held {destroyed.Messages} message{(destroyed.Messages == 1 ? string.Empty : "s")}, between {participants}.",
            "Nothing of what was said was kept, and it cannot be undone.",
        ];
    }

    /// <summary>Lays out one conversation.</summary>
    /// <param name="messages">Its messages, in the order the broker recorded them.</param>
    /// <param name="clock">The zone to render times in, or null for the machine's own.</param>
    /// <returns>The lines, in order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="messages"/> is null.</exception>
    /// <remarks>
    /// <para>
    /// <b>A header is a time, a sender and a recipient, and nothing else.</b> Humans just talk; a header does
    /// not begin by saying "Inquiry" and "Response".
    /// </para>
    /// <para>
    /// <b>The facts left out are carried elsewhere.</b> The type is derivable from the conversation. The
    /// exchange's state is what the room column says per peer, in the form somebody can act on — "waiting on
    /// you", "owes you". <i>Collected</i> would mislead: it means the recipient drained its inbox, which for a
    /// person is a key they press. The export still records all of it (see <see cref="Transcript"/>), which is
    /// where a fact for somebody else, somewhere else, belongs.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<TranscriptLine> Lines(
        IReadOnlyList<Message> messages,
        PersonClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var lines = new List<TranscriptLine>();

        foreach (var message in messages)
        {
            if (lines.Count > 0)
            {
                lines.Add(new TranscriptLine(string.Empty, LineKind.Blank, null));
            }

            lines.Add(new TranscriptLine(
                Header(message, clock),
                LineKind.Header,
                Palette.SlotFor(message.From),
                message.Id));

            foreach (var line in Body(message.PayloadJson))
            {
                lines.Add(line with { Message = message.Id });
            }
        }

        return lines;
    }

    /// <summary>Lays a conversation out for reading, with what each reply settled beneath it (SPEC.md §5.6).</summary>
    /// <param name="export">The conversation: its messages and the state of its exchanges.</param>
    /// <param name="clock">The zone to render times in, or <see langword="null"/> for this machine's.</param>
    /// <param name="conversation">The conversation being read, for what moved in or out of it; <see langword="null"/> leaves that out.</param>
    /// <param name="files">
    /// The conversation's placed files, each drawn as a line where its placement time falls (SPEC.md §9.5); <see langword="null"/>
    /// leaves them out.
    /// </param>
    /// <returns>The transcript, line by line.</returns>
    /// <remarks>
    /// <b>From the record, never from the reply's words.</b> The person must see what an agent decided its words settled,
    /// and the broker cannot check that a model said so — so the list is drawn from the exchanges the reply closed, the
    /// way <see cref="Settled"/> finds them, beneath the reply that closed them.
    /// </remarks>
    public static IReadOnlyList<TranscriptLine> Lines(
        ConversationExport export, PersonClock? clock = null, string? conversation = null, IReadOnlyList<SharedFile>? files = null)
    {
        ArgumentNullException.ThrowIfNull(export);

        var lines = new List<TranscriptLine>();

        // By the placement record, never by a message's words (SPEC.md §9.5, §13).
        var placed = new Queue<SharedFile>(Files.Placements.InOrder(files ?? []));

        // Looked up by id once each, not searched for at every header: that was quadratic in the messages (lens 1 round 17).
        var byId = export.Messages.GroupBy(m => m.Id).ToDictionary(g => g.Key, g => g.First());
        var readsBy = (export.Reads ?? []).Where(r => r.ExchangeId is not null).ToLookup(r => r.ExchangeId!.Value);

        // A move's note sits where the entries are, or were, by its earliest message's place in the broker's order (SPEC.md §5.0).
        var moves = new Queue<MoveRecord>(
            conversation is null ? [] : (export.Moves ?? []).Where(m => m.FirstMessage is not null).OrderBy(m => m.FirstMessage));

        // Each goes straight after the message the agent last sent or received here (SPEC.md §5.0).
        var wrote = new Queue<WroteElsewhere>(
            conversation is null ? [] : (export.WroteElsewhere ?? []).OrderBy(w => w.AfterMessage).ThenBy(w => w.Message));

        // How a to-do ended shows on the to-do, so a message that says only that is not laid out (SPEC.md §5.3).
        var endings = TodoEndings.All(export);
        var held = export.Exchanges.Where(e => e.HeldSteps.Count > 0).DistinctBy(e => e.ExchangeId).ToDictionary(e => e.ExchangeId, e => e.HeldSteps);
        var shown = export.Messages.Where(m => !TodoEndings.Folds(m, export)).ToList();

        foreach (var line in Lines(shown, clock))
        {
            if (line.Kind == LineKind.Header && line.Message is { } at)
            {
                while (wrote.Count > 0 && wrote.Peek().AfterMessage < at)
                {
                    lines.Add(new TranscriptLine(Pad(ConversationWording.WroteElsewhereLine(wrote.Dequeue())), LineKind.Annotation, null));
                }

                while (moves.Count > 0 && moves.Peek().FirstMessage <= at)
                {
                    lines.Add(new TranscriptLine(Pad(ConversationWording.MoveLine(moves.Dequeue(), conversation!, clock)), LineKind.Annotation, null));
                }

                foreach (var file in Files.Placements.Before(placed, byId[at].CreatedUtc))
                {
                    lines.Add(new TranscriptLine(Pad(Files.Placements.Line(file, clock)), LineKind.Annotation, null));
                }
            }

            lines.Add(line);

            if (line.Kind != LineKind.Header || line.Message is not { } id)
            {
                continue;
            }

            var message = byId[id];

            if (Settled(message, export) is { Count: > 0 } settled)
            {
                lines.Add(new TranscriptLine(Pad(SettledLine(settled)), LineKind.Annotation, null, id));
            }

            if (ClosedByLine(message, export, clock) is { } closedBy)
            {
                lines.Add(new TranscriptLine(Pad(closedBy), LineKind.Annotation, null, id));
            }

            if (RoleRequest(message, export) is { } role)
            {
                lines.Add(new TranscriptLine(Pad(role), LineKind.Annotation, null, id));
            }

            // The steps that follow, all of them, beneath the Request they are held under (SPEC.md §5.3).
            if (message.Type == MessageType.Request && held.TryGetValue(message.ExchangeId, out var steps))
            {
                lines.AddRange(HeldStepWords.Whole(steps)
                    .Select(step => new TranscriptLine(Pad(step.Text), LineKind.Annotation, null, id)));
            }

            if (endings.TryGetValue(message.ExchangeId, out var ending) && TodoEndings.CarriesState(message, export))
            {
                lines.Add(new TranscriptLine(Pad(TodoEndings.Line(ending, clock)), LineKind.Annotation, null, id));
            }

            if (message.Type == MessageType.Request && readsBy[message.ExchangeId].ToList() is { Count: > 0 } ofExchange && ReadLine(ofExchange, clock) is { } read)
            {
                lines.Add(new TranscriptLine(Pad(read), LineKind.Annotation, null, id));
            }
        }

        foreach (var file in placed)
        {
            lines.Add(new TranscriptLine(Pad(Files.Placements.Line(file, clock)), LineKind.Annotation, null));
        }

        // What the project's agents searched the history for, for the person only (SPEC.md §5.8).
        foreach (var search in SearchLines(export.Reads))
        {
            lines.Add(new TranscriptLine(Pad("Searched the history: " + HistoryText.Neutralised(search)), LineKind.Annotation, null));
        }

        if (conversation is not null)
        {
            foreach (var left in wrote)
            {
                lines.Add(new TranscriptLine(Pad(ConversationWording.WroteElsewhereLine(left)), LineKind.Annotation, null));
            }

            foreach (var move in moves.Concat((export.Moves ?? []).Where(m => m.FirstMessage is null)))
            {
                lines.Add(new TranscriptLine(Pad(ConversationWording.MoveLine(move, conversation, clock)), LineKind.Annotation, null));
            }

            foreach (var pair in export.SettledElsewhere ?? [])
            {
                lines.Add(new TranscriptLine(Pad(ConversationWording.SettledLine(pair)), LineKind.Annotation, null));
            }
        }

        return lines;
    }

    /// <summary>
    /// The line beneath a Request that belongs to a group: where a Request to a role stands, beneath the first of its
    /// Requests (SPEC.md §5.5), or that a Request is a to-do and which Result handed it over (§5.3).
    /// </summary>
    /// <param name="message">A message in the conversation.</param>
    /// <param name="export">The conversation.</param>
    /// <returns>
    /// The sentence, or <see langword="null"/> for any message but the first Request of a Request to a role; beneath a
    /// to-do's Request, <see cref="TodoLine"/> instead.
    /// </returns>
    /// <remarks>
    /// Counted from how each member's exchange closed, not from the messages present, so a Result whose words retention
    /// pruned still counts as an answer. Said once per Request, beneath its first member, since every member's Request
    /// carries the same words.
    /// </remarks>
    public static string? RoleRequest(Message message, ConversationExport export)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(export);

        if (message.Type != MessageType.Request
            || export.Exchanges.FirstOrDefault(e => e.ExchangeId == message.ExchangeId)?.RequestGroup is not { } group)
        {
            return null;
        }

        // The to-dos one Result handed the person share a group too, and are no Request to a role (SPEC.md §5.3).
        if (ResultTodos.RaisedBy(group) is { } raisedBy)
        {
            return TodoLine(raisedBy);
        }

        if (!RequestGroups.IsRole(group))
        {
            return null;
        }

        var members = export.Exchanges.Where(e => e.RequestGroup == group).Select(e => e.ExchangeId).ToHashSet();
        var first = export.Messages.FirstOrDefault(m => m.Type == MessageType.Request && members.Contains(m.ExchangeId));

        if (first?.Id != message.Id)
        {
            return null;
        }

        var answered = export.Exchanges.Count(e => members.Contains(e.ExchangeId)
                                                    && e.Outcome is ExchangeOutcome.Complete or ExchangeOutcome.Blocked or ExchangeOutcome.Accepted);

        return RoleRequestLine(message.To.Role, members.Count, answered);
    }

    /// <summary>A Request to a role's standing, as one sentence.</summary>
    /// <param name="role">The role it went to.</param>
    /// <param name="asked">How many agents it reached.</param>
    /// <param name="answered">How many have answered.</param>
    /// <returns>The sentence.</returns>
    public static string RoleRequestLine(string role, int asked, int answered) =>
        $"Sent to every agent in role {role} ({asked}): {answered} of {asked} answered.";

    /// <summary>What a to-do is, as one sentence beneath its Request (SPEC.md §5.3).</summary>
    /// <param name="raisedBy">The exchange whose Result handed it over.</param>
    /// <returns>The sentence, naming that exchange in the form a surface draws as something to open.</returns>
    /// <remarks>
    /// Said from the broker's record of the exchange, so a Request that merely reads like a task never gets it, and one
    /// whose words retention pruned still does.
    /// </remarks>
    public static string TodoLine(long raisedBy) =>
        string.Create(CultureInfo.InvariantCulture, $"To do for the person, handed over with the Result of exchange #{raisedBy}.");

    /// <summary>Who read an exchange, as one sentence beneath its first message (SPEC.md §5.8).</summary>
    /// <param name="reads">What the export carries of what agents read.</param>
    /// <param name="exchangeId">The exchange.</param>
    /// <param name="clock">The zone the times are shown in, or <see langword="null"/> for this machine's.</param>
    /// <returns>For example <c>Read by billing@acme at 09:30</c>, or <see langword="null"/> when nobody read it.</returns>
    /// <remarks>
    /// Said to the person only: no agent can read who read what. At most five readers are named and the rest counted.
    /// </remarks>
    public static string? ReadLine(IReadOnlyList<HistoryRead>? reads, long exchangeId, PersonClock? clock) =>
        ReadLine((reads ?? []).Where(r => r.ExchangeId == exchangeId).ToList(), clock);

    /// <summary>The same line from the reads of one exchange already picked out.</summary>
    /// <param name="ofExchange">The tally rows of one exchange: one for each agent that read it.</param>
    /// <param name="clock">The zone the times are shown in, or <see langword="null"/> for this machine's.</param>
    /// <returns>The line, or <see langword="null"/> when nobody read it.</returns>
    /// <remarks>
    /// The store keeps one row for each agent and exchange with how often, so an agent reading a great deal is one entry and
    /// cannot push another out of the line. Callers drawing a long conversation pick the rows out once, by exchange, and
    /// call this for each request, so the cost does not grow with requests times rows.
    /// </remarks>
    public static string? ReadLine(IReadOnlyList<HistoryRead> ofExchange, PersonClock? clock)
    {
        ArgumentNullException.ThrowIfNull(ofExchange);

        if (ofExchange.Count == 0)
        {
            return null;
        }


        var readers = ofExchange.OrderBy(r => r.CreatedUtc).ToList();

        var named = readers.Take(HistoryLimits.ReadersNamed).Select(r =>
            $"{r.Reader.Value} at {LocalTime.DayMonthTime(r.CreatedUtc, clock)}"
            + (r.Count > 1 ? $" ({r.Count} times)" : string.Empty));

        return "Read by " + string.Join(", ", named) + (readers.Count > HistoryLimits.ReadersNamed ? $" and {readers.Count - HistoryLimits.ReadersNamed} more" : string.Empty);
    }

    /// <summary>What each agent searched the history for lately, one line for each (SPEC.md §5.8).</summary>
    /// <param name="reads">What the export carries of what agents read.</param>
    /// <returns>
    /// One line for each of the newest agents that searched, how many searches in all and the newest with its matches, and a last
    /// line counting the rest.
    /// </returns>
    /// <remarks>
    /// For the person only. The store keeps one row for each agent's searches, so an agent cannot make its searches vanish by
    /// making many; and the agents past those shown are counted, so none is dropped without a word. The words are the agent's own
    /// and are neutralised by whoever draws the line.
    /// </remarks>
    public static IReadOnlyList<string> SearchLines(IReadOnlyList<HistoryRead>? reads)
    {
        var searchers = (reads ?? []).Where(r => r.ExchangeId is null).OrderByDescending(r => r.CreatedUtc).ToList();

        var lines = searchers
            .Take(HistoryLimits.SearchersShown)
            .Select(r => $"{r.Reader.Value}: {r.Count} {(r.Count == 1 ? "search" : "searches")}, newest “{Unquoted(r.Words)}”"
                + $" ({r.Matches ?? 0} {(r.Matches == 1 ? "match" : "matches")})")
            .ToList();

        if (searchers.Count > HistoryLimits.SearchersShown)
        {
            lines.Add($"{searchers.Count - HistoryLimits.SearchersShown} more agents searched");
        }

        return lines;
    }

    /// <summary>An agent's words with the curly quotes that frame them in <see cref="SearchLines"/> made plain.</summary>
    /// <remarks>Otherwise words could close the frame and read as a second entry of the console's own.</remarks>
    private static string Unquoted(string? words) =>
        (words ?? string.Empty).Replace('“', '"').Replace('”', '"');

    /// <summary>What a reply settled, as one sentence beneath it.</summary>
    /// <param name="settled">The start of each question settled.</param>
    /// <returns>The sentence.</returns>
    public static string SettledLine(IReadOnlyList<string> settled)
    {
        ArgumentNullException.ThrowIfNull(settled);

        return "Settled: " + string.Join(", ", settled.Select(asked => "\u201C" + asked + "\u201D"));
    }

    /// <summary>The questions a reply settled, each as the start of what was asked (SPEC.md §5.6).</summary>
    /// <param name="message">The reply.</param>
    /// <param name="export">The conversation it is in.</param>
    /// <returns>The start of each question it settled, oldest first; empty for any other message.</returns>
    /// <remarks>
    /// A question was settled by this reply when it names the reply's exchange as what settled it, closed at the reply's
    /// own instant, and was asked by the reply's sender. The broker writes the reply and the settle in one transaction at
    /// one instant, and storage refuses a settle no reply stands beside, so the match is exact rather than a guess.
    /// Where retention has pruned a question's own words, the exchange is named instead.
    /// </remarks>
    public static IReadOnlyList<string> Settled(Message message, ConversationExport export)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(export);

        if (message.Type == MessageType.Request)
        {
            return [];
        }

        return [.. export.Exchanges
            .Where(e => e.Outcome == ExchangeOutcome.Settled
                && e.SettledBy == message.ExchangeId
                && e.ClosedUtc == message.CreatedUtc)
            .Select(e => (Exchange: e, Asked: export.Messages.FirstOrDefault(m => m.ExchangeId == e.ExchangeId)))
            .Where(q => q.Asked is null || q.Asked.From == message.From)
            .OrderBy(q => q.Exchange.ExchangeId)
            .Select(q => q.Asked is { } asked && PayloadShape.Spoken(asked.PayloadJson) is { Length: > 0 } said
                ? Short(said)
                : $"exchange {q.Exchange.ExchangeId}")];
    }

    /// <summary>The start of a question, short enough to list several on one line.</summary>
    /// <param name="said">The words.</param>
    /// <returns>The first sixty characters, on one line, with an ellipsis when cut.</returns>
    private static string Short(string said)
    {
        var flat = string.Join(' ', said.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        if (flat.Length <= 60)
        {
            return flat;
        }

        var at = char.IsHighSurrogate(flat[58]) ? 58 : 59;

        return string.Concat(flat.AsSpan(0, at), "\u2026");
    }

    /// <summary>The state of an exchange, as a header says it.</summary>
    /// <param name="snapshot">The exchange.</param>
    /// <returns>A short phrase: open, or how it closed.</returns>
    /// <remarks>
    /// The outcome is named because a closed exchange that was finished and one the person ended are
    /// opposite facts, and a transcript that said only "Closed" for both would hide the one that matters.
    /// </remarks>
    public static string State(ExchangeSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return snapshot.State == ExchangeState.Open
            ? "open"
            : snapshot.Outcome switch
            {
                ExchangeOutcome.Complete => "closed, complete",
                ExchangeOutcome.Blocked => "closed, blocked",
                ExchangeOutcome.Closed => "closed before it finished",
                ExchangeOutcome.Settled => $"settled by the agent that asked, in exchange {snapshot.SettledBy}",
                ExchangeOutcome.Accepted => $"closed by {Asker(snapshot)} after your reply",
                ExchangeOutcome.Withdrawn => $"withdrawn by {Asker(snapshot)}",
                _ => "closed"
            };
    }

    /// <summary>Who asked, as an accepted exchange names it: the requester's role, or a phrase when the record lacks it.</summary>
    /// <param name="snapshot">The exchange.</param>
    /// <returns>For example <c>orders</c>.</returns>
    public static string Asker(ExchangeSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return snapshot.Requester is { } requester ? requester.Role : "the agent that asked";
    }

    /// <summary>Whether a message is the closing note that closed its exchange as accepted (SPEC.md §5.6).</summary>
    /// <param name="message">A message.</param>
    /// <param name="export">The conversation it is in.</param>
    /// <returns>
    /// <see langword="true"/> for the requester's Clarify written at the instant its exchange closed <c>accepted</c>.
    /// </returns>
    /// <remarks>
    /// From the record, never the note's words: the broker writes the note and the close in one write at one instant,
    /// and storage refuses the outcome without the requester's Clarify at that instant, so the match is exact.
    /// </remarks>
    public static bool IsClosingNote(Message message, ConversationExport export) => Ended(message, export, ExchangeOutcome.Accepted);

    /// <summary>Whether a message is the note its agent withdrew the exchange with, saying why (SPEC.md §5.6).</summary>
    /// <param name="message">A message.</param>
    /// <param name="export">The conversation it is in.</param>
    /// <returns>
    /// <see langword="true"/> for the requester's Clarify written at the instant its exchange closed <c>withdrawn</c>.
    /// </returns>
    /// <remarks>From the record, never the note's words, for the reason <see cref="IsClosingNote"/> gives.</remarks>
    public static bool IsWithdrawal(Message message, ConversationExport export) => Ended(message, export, ExchangeOutcome.Withdrawn);

    /// <summary>Whether a message is the requester's Clarify that ended its exchange with this outcome.</summary>
    private static bool Ended(Message message, ConversationExport export, ExchangeOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(export);

        return message.Type == MessageType.Clarify
            && export.Exchanges.FirstOrDefault(e => e.ExchangeId == message.ExchangeId) is { ClosedUtc: { } closed } snapshot
            && snapshot.Outcome == outcome
            && closed == message.CreatedUtc
            && (snapshot.Requester is null || snapshot.Requester == message.From)
            && !PersonSeat.Is(message.From);
    }

    /// <summary>The line beneath a closing note: who closed the exchange, and when.</summary>
    /// <param name="message">A message.</param>
    /// <param name="export">The conversation it is in.</param>
    /// <param name="clock">The zone to show the time in, or <see langword="null"/> for this machine's.</param>
    /// <returns>
    /// For example <c>Closed by orders · 23 Dec 06:52</c>, beneath a closing note; <see langword="null"/> for any other
    /// message, and for a to-do's, whose ending is drawn on the to-do itself (<see cref="TodoEndings"/>).
    /// </returns>
    public static string? ClosedByLine(Message message, ConversationExport export, PersonClock? clock = null) =>
        ClosedBy(message, export) is { } closedBy ? $"{closedBy} · {LocalTime.DayMonthTime(message.CreatedUtc, clock)}" : null;

    /// <summary>Who closed the exchange beneath a closing note, without the time: the one rule every surface draws.</summary>
    /// <param name="message">A message.</param>
    /// <param name="export">The conversation it is in.</param>
    /// <returns>For example <c>Closed by orders</c>; <see langword="null"/> where <see cref="ClosedByLine"/> is.</returns>
    public static string? ClosedBy(Message message, ConversationExport export)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(export);

        if (!IsClosingNote(message, export)
            || export.Exchanges.First(e => e.ExchangeId == message.ExchangeId) is not { } snapshot
            || ResultTodos.IsTodo(snapshot.RequestGroup))
        {
            return null;
        }

        return $"Closed by {Asker(snapshot)}";
    }

    /// <summary>Who said this to whom, and when.</summary>
    /// <param name="message">The message.</param>
    /// <param name="clock">The zone to render the time in.</param>
    /// <returns>The header line.</returns>
    /// <remarks>
    /// <b>The recipient is in the header, unlike the type and the state.</b> A conversation is a set of pairwise
    /// exchanges (SPEC.md §5.0), so one line said to three agents is three messages — and which of them a
    /// message is addressed to is the one thing a reader cannot work out from the words.
    /// </remarks>
    private static string Header(Message message, PersonClock? clock) =>
        $"{LocalTime.Write(message.CreatedUtc, clock)}  {Speaker.From(message)} -> {Speaker.To(message)}";

    /// <summary>The words of a message, broken as its author wrote them.</summary>
    /// <param name="payloadJson">The payload, as the store holds it.</param>
    /// <returns>The body lines.</returns>
    private static IEnumerable<TranscriptLine> Body(string? payloadJson)
    {
        var payload = Payload.Read(payloadJson);

        if (payload.Raw is { } raw)
        {
            foreach (var line in Wrap(Pretty(raw)))
            {
                yield return new TranscriptLine(Pad(line), LineKind.Body, null);
            }

            yield break;
        }

        foreach (var line in Wrap(payload.Said))
        {
            yield return new TranscriptLine(Pad(line), LineKind.Body, null);
        }

        foreach (var point in payload.Points)
        {
            var first = true;

            foreach (var line in Wrap(Point(point)))
            {
                yield return new TranscriptLine(first ? Pad(line) : Pad("  " + line), LineKind.Point, null);
                first = false;
            }
        }
    }

    /// <summary>One outcome as a line of text.</summary>
    /// <param name="point">The outcome.</param>
    /// <returns>Its id, how it came out, and its words.</returns>
    public static string Point(PayloadPoint point)
    {
        ArgumentNullException.ThrowIfNull(point);

        var tag = point.Outcome switch
        {
            null => null,
            "blocked" when point.Blocker is { } blocker => $"blocked: {blocker.Replace('_', ' ')}",
            var outcome => outcome
        };

        var head = string.IsNullOrEmpty(tag) ? $"{point.Id}: {point.Text}" : $"{point.Id} ({tag}): {point.Text}";

        return point.Sources.Count == 0 ? head : $"{head} [relied on {string.Join(", ", point.Sources)}]";
    }

    /// <summary>Splits text on the breaks its author wrote.</summary>
    /// <param name="text">The text.</param>
    /// <returns>One entry per line, with blank lines kept.</returns>
    /// <remarks><b>Blank lines are kept, which is the whole of "paragraphs survive".</b></remarks>
    internal static IReadOnlyList<string> Wrap(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        // Every break .NET itself breaks at (CR, LF, CRLF, NEL, form feed, U+2028, U+2029), never only CR and LF: a surface
        // drawing these rows breaks them that way again, and text after a break this missed began a row with no indent,
        // where only a header may stand (review, lens 2 run 81).
        return text.ReplaceLineEndings("\n").Split('\n');
    }

    /// <summary>Lays a JSON document out over lines, or returns it unchanged.</summary>
    /// <param name="raw">The document.</param>
    /// <returns>The indented form, or the original when it is not JSON.</returns>
    /// <remarks>
    /// Only reached for a payload <see cref="Payload"/> could not read. Returns the original when it will
    /// not parse, because showing whatever is actually there is how somebody finds out that it was.
    /// </remarks>
    internal static string Pretty(string raw)
    {
        try
        {
            using var document = JsonDocument.Parse(raw);
            return JsonSerializer.Serialize(document.RootElement, PrettyOptions);
        }
        catch (JsonException)
        {
            return raw;
        }
    }

    private static readonly JsonSerializerOptions PrettyOptions = new() { WriteIndented = true };

    private static string Pad(string text) => new string(' ', Indent) + text;
}
