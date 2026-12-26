using System.Globalization;
using Parley.Core;

namespace Parley.Client.Rendering;

/// <summary>How a to-do ended, as its entry shows it (SPEC.md §5.3).</summary>
public enum TodoEndKind
{
    /// <summary>The person marked it done.</summary>
    Done,

    /// <summary>The person answered it in words, outcome <c>answered</c>.</summary>
    Answered,

    /// <summary>The person answered it in words, outcome <c>acknowledged</c>.</summary>
    Acknowledged,

    /// <summary>The person closed it without an answer (<c>close_request</c>).</summary>
    Closed,

    /// <summary>Its conversation was closed while it was open.</summary>
    ClosedWithConversation,

    /// <summary>The agent settled it as its own question to the person (SPEC.md §5.6).</summary>
    Settled,

    /// <summary>The agent closed it with its note after the person's words on it (SPEC.md §5.6).</summary>
    Accepted,

    /// <summary>The agent took it back while it waited on the person, with its reason (SPEC.md §5.6).</summary>
    Withdrawn,

    /// <summary>It closed blocked. No surface lets the person send that today; drawn honestly if a store holds one.</summary>
    Blocked,
}

/// <summary>How one to-do, or one request its agent withdrew, ended and when.</summary>
/// <param name="Kind">How.</param>
/// <param name="AtUtc">When its exchange closed.</param>
/// <param name="SettledBy">For <see cref="TodoEndKind.Settled"/>, the exchange that settled it; otherwise <see langword="null"/>.</param>
/// <param name="Agent">The agent that handed it over, when the record says.</param>
/// <param name="Reason">
/// For <see cref="TodoEndKind.Withdrawn"/>, the agent's note, to be drawn beneath the ending; <see langword="null"/> once
/// retention has taken it, while the note is an entry of its own, and for any other ending.
/// </param>
public sealed record TodoEnding(
    TodoEndKind Kind, DateTimeOffset AtUtc, long? SettledBy = null, AgentName? Agent = null, Message? Reason = null)
{
    /// <summary>Gets the step that opened when this one was done (SPEC.md §5.3).</summary>
    /// <value><see langword="null"/> when none did, or when it is no longer in this conversation.</value>
    public NextStep? Next { get; init; }
}

/// <summary>The step that opened when the one before it was done.</summary>
/// <param name="Exchange">Its exchange.</param>
/// <param name="Message">The Request that asks for it, or <see langword="null"/> once retention has taken that.</param>
/// <param name="Open">Whether it still waits.</param>
public sealed record NextStep(long Exchange, long? Message, bool Open)
{
    /// <summary>Gets what the entry marked done says of it, since it opened far below, at the end.</summary>
    /// <value><c>The next step is open: exchange #12</c>, or <c>The next step was exchange #12</c>.</value>
    public string Says => string.Create(
        CultureInfo.InvariantCulture, $"The next step {(Open ? "is open:" : "was")} exchange #{Exchange}");
}

/// <summary>
/// How each to-do in a conversation ended, and each request its agent withdrew, and which messages say nothing more than
/// that (SPEC.md §5.3, §5.6), for every surface that draws a conversation for the person.
/// </summary>
/// <remarks>
/// <para>
/// <b>The end of a to-do is a fact about the to-do</b> (owner, exchange #251). Mark done can come days later, far below the
/// to-do, so the web console and the terminal show how it ended on the to-do's own entry, and draw no entry for the message
/// that only said so. One rule here, so the two surfaces cannot fold different messages.
/// </para>
/// <para>
/// <b>A withdrawal is a fact about the request</b>, a to-do or not (SPEC.md §5.6). What the person needs to know when they
/// come to it is that nothing is owed and why, so the ending and the agent's reason show on the request, and the note that
/// carried the reason is not an entry of its own.
/// </para>
/// <para>
/// <b>From the broker's record, never a peer's words</b> (§13). A to-do is known by its group, which only the broker writes;
/// a broker notice by its responder, which only the broker may write (§9.3). The only words compared are the person's own
/// Result's, against Mark done's fixed words, and a broker notice's, against the broker's own fixed sentence.
/// </para>
/// <para>
/// <b>Drawing only.</b> Exports, <c>read_exchange</c> and every delivery keep every message: a record is not a view.
/// </para>
/// </remarks>
public static class TodoEndings
{
    /// <summary>
    /// How a to-do ended, or a request its agent withdrew; <see langword="null"/> while it is open and for any other exchange.
    /// </summary>
    /// <param name="snapshot">The exchange.</param>
    /// <param name="export">The conversation it is in, for the message that ended it.</param>
    /// <returns>The ending.</returns>
    public static TodoEnding? Of(ExchangeSnapshot snapshot, ConversationExport export)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(export);

        if (snapshot.State == ExchangeState.Open || snapshot.ClosedUtc is not { } at)
        {
            return null;
        }

        if (snapshot.Outcome == ExchangeOutcome.Withdrawn)
        {
            var reason = export.Messages.FirstOrDefault(m => m.ExchangeId == snapshot.ExchangeId && Reading.IsWithdrawal(m, export));

            return new TodoEnding(
                TodoEndKind.Withdrawn, at, null, snapshot.Requester, reason is not null && Folds(reason, export) ? reason : null);
        }

        if (!ResultTodos.IsTodo(snapshot.RequestGroup))
        {
            return null;
        }

        var kind = snapshot.Outcome switch
        {
            ExchangeOutcome.Complete => CompleteKind(snapshot.ExchangeId, export),
            ExchangeOutcome.Closed => ClosedKind(snapshot.ExchangeId, export),
            ExchangeOutcome.Settled => TodoEndKind.Settled,
            ExchangeOutcome.Accepted => TodoEndKind.Accepted,
            ExchangeOutcome.Blocked => TodoEndKind.Blocked,
            // A closed exchange with no outcome is a store older than outcomes; the person's Result is all that closes a to-do.
            _ => TodoEndKind.Done,
        };

        return new TodoEnding(kind, at, kind == TodoEndKind.Settled ? snapshot.SettledBy : null, snapshot.Requester)
        {
            Next = snapshot.Outcome is ExchangeOutcome.Complete or ExchangeOutcome.Accepted ? NextOf(snapshot, at, export) : null
        };
    }

    /// <summary>The step that opened when a to-do was done.</summary>
    /// <param name="ended">The to-do.</param>
    /// <param name="at">When it closed.</param>
    /// <param name="export">The conversation.</param>
    /// <returns>The step, or <see langword="null"/>.</returns>
    /// <remarks>
    /// <b>Known by its instant.</b> One write closes the one and opens the other (SPEC.md §5.3), so both carry the same time,
    /// and nothing else that closes a to-do as done opens one. The group is no help: steps from another Result may have been
    /// held behind this one.
    /// </remarks>
    private static NextStep? NextOf(ExchangeSnapshot ended, DateTimeOffset at, ConversationExport export) =>
        export.Exchanges.FirstOrDefault(e =>
            e.OpenedUtc == at
            && e.ExchangeId > ended.ExchangeId
            && e.Requester == ended.Requester
            && ResultTodos.IsTodo(e.RequestGroup)) is { } next
            ? new NextStep(
                next.ExchangeId,
                export.Messages.FirstOrDefault(m => m.ExchangeId == next.ExchangeId && m.Type == MessageType.Request)?.Id,
                next.State == ExchangeState.Open)
            : null;

    /// <summary>Every to-do in a conversation that has ended and every request withdrawn in it, by exchange.</summary>
    /// <param name="export">The conversation.</param>
    /// <returns>Each one's ending.</returns>
    public static IReadOnlyDictionary<long, TodoEnding> All(ConversationExport export)
    {
        ArgumentNullException.ThrowIfNull(export);

        var endings = new Dictionary<long, TodoEnding>();

        foreach (var snapshot in export.Exchanges)
        {
            if (Of(snapshot, export) is { } ending)
            {
                endings[snapshot.ExchangeId] = ending;
            }
        }

        return endings;
    }

    /// <summary>Whether a message is not drawn as an entry, because its request's state already says all it says.</summary>
    /// <param name="message">A message of the conversation.</param>
    /// <param name="export">The conversation.</param>
    /// <returns>
    /// <see langword="true"/> for the person's one-press Mark done Result and the broker's <c>closed</c> Results, on a to-do
    /// that has ended, and for the note an agent withdrew any request with, whose words are drawn beneath that state.
    /// </returns>
    /// <remarks>
    /// A Result carrying any other words of the person's is drawn, as every answer is: those words are something said, not a
    /// state (FR-003), and so is a broker notice carrying the reason the person gave for closing. Nothing folds once
    /// retention has taken the to-do's Request: what is left is drawn, and the state sits on the first of it
    /// (<see cref="CarriesState"/>).
    /// </remarks>
    public static bool Folds(Message message, ConversationExport export)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(export);

        var withdrawal = Reading.IsWithdrawal(message, export);

        if ((!withdrawal && !EndsTodo(message, export))
            // The state is drawn on the exchange's own Request; once retention has taken that, what is left is all that shows.
            || !export.Messages.Any(m => m.ExchangeId == message.ExchangeId && m.Type == MessageType.Request))
        {
            return false;
        }

        if (withdrawal)
        {
            return true;
        }

        // The broker's notice, unless it carries the reason the person gave: those are their words, and they are drawn.
        if (string.Equals(message.ResponderModel, Responder.Broker, StringComparison.Ordinal))
        {
            return !PayloadShape.Spoken(message.PayloadJson).Contains(ClosedWords.Reason, StringComparison.Ordinal);
        }

        return PersonSeat.Is(message.From) && IsMarkDone(message.PayloadJson);
    }

    /// <summary>
    /// Whether a message is the one its to-do's state is drawn on: the to-do's Request, or, once retention has taken that,
    /// the first of its messages that is left (SPEC.md §5.3).
    /// </summary>
    /// <param name="message">A message of the conversation.</param>
    /// <param name="export">The conversation.</param>
    /// <returns><see langword="true"/> for the earliest message of its exchange here.</returns>
    public static bool CarriesState(Message message, ConversationExport export)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(export);

        return !export.Messages.Any(m => m.ExchangeId == message.ExchangeId && m.Id < message.Id);
    }

    /// <summary>
    /// The ending as one line: how, then when, in the reader's own time, then the reason or the step that opened next, when
    /// there is one.
    /// </summary>
    /// <param name="ending">The ending.</param>
    /// <param name="clock">The zone to show the time in, or <see langword="null"/> for this machine's.</param>
    /// <returns>For example <c>Done · 16 Dec 14:40</c>, or <c>Withdrawn by orders · 25 Dec 09:14: PR 152 is merged.</c></returns>
    /// <remarks>
    /// The reason is an agent's words on a line the surface speaks, so it is held to that line: its breaks become spaces and
    /// what could hide or reorder text is neutralised (SPEC.md §13).
    /// </remarks>
    public static string Line(TodoEnding ending, PersonClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(ending);

        var line = $"{Label(ending)} · {LocalTime.DayMonthTime(ending.AtUtc, clock)}";
        var reason = ending.Reason is { } note
            ? string.Join(' ', PayloadShape.Spoken(note.PayloadJson).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            : string.Empty;

        return reason.Length > 0 ? $"{line}: {HistoryText.Neutralised(reason)}"
            : ending.Next is { } next ? $"{line}. {next.Says}"
            : line;
    }

    /// <summary>How a to-do ended, in words, without the time.</summary>
    /// <param name="ending">The ending.</param>
    /// <returns>The words.</returns>
    public static string Label(TodoEnding ending)
    {
        ArgumentNullException.ThrowIfNull(ending);

        return ending.Kind switch
        {
            TodoEndKind.Done => "Done",
            TodoEndKind.Answered => "Answered",
            TodoEndKind.Acknowledged => "Acknowledged",
            TodoEndKind.Closed => "Closed",
            TodoEndKind.ClosedWithConversation => "Closed with the conversation",
            TodoEndKind.Settled when ending.SettledBy is { } by => ending.Agent is { } agent
                ? string.Create(CultureInfo.InvariantCulture, $"Settled by {agent.Value} in exchange #{by}")
                : string.Create(CultureInfo.InvariantCulture, $"Settled in exchange #{by}"),
            TodoEndKind.Settled => "Settled",
            TodoEndKind.Accepted => ending.Agent is { } closer ? $"Closed by {closer.Role}" : "Closed by the agent",
            TodoEndKind.Withdrawn => ending.Agent is { } withdrawer ? $"Withdrawn by {withdrawer.Role}" : "Withdrawn by the agent",
            _ => "Blocked",
        };
    }

    /// <summary>Whether a message is a Result on a to-do that has ended.</summary>
    private static bool EndsTodo(Message message, ConversationExport export) =>
        message.Type == MessageType.Result
        && export.Exchanges.FirstOrDefault(e => e.ExchangeId == message.ExchangeId) is { State: not ExchangeState.Open } snapshot
        && ResultTodos.IsTodo(snapshot.RequestGroup);

    /// <summary>Whether a Result is Mark done's: one outcome, <c>done</c>, and the fixed words or none.</summary>
    /// <param name="payloadJson">The Result's payload.</param>
    /// <returns><see langword="true"/> for Mark done's shape.</returns>
    private static bool IsMarkDone(string payloadJson)
    {
        if (!PayloadShape.TryReadOutcomes(payloadJson, out var outcomes) || outcomes is not [{ Outcome: Outcome.Done }])
        {
            return false;
        }

        var said = PayloadShape.Spoken(payloadJson);

        return said.Length == 0 || string.Equals(said, ResultTodos.DoneWords, StringComparison.Ordinal);
    }

    /// <summary>How a to-do that completed ended, from the person's Result.</summary>
    private static TodoEndKind CompleteKind(long exchangeId, ConversationExport export)
    {
        var result = export.Messages.LastOrDefault(m =>
            m.ExchangeId == exchangeId && m.Type == MessageType.Result && PersonSeat.Is(m.From)
            && !string.Equals(m.ResponderModel, Responder.Broker, StringComparison.Ordinal));

        // Pruned by retention: the record still says it completed, and only the person's Result completes a to-do.
        if (result is null || !PayloadShape.TryReadOutcomes(result.PayloadJson, out var outcomes) || outcomes.Count == 0)
        {
            return TodoEndKind.Done;
        }

        return outcomes[0].Outcome switch
        {
            Outcome.Answered => TodoEndKind.Answered,
            Outcome.Acknowledged => TodoEndKind.Acknowledged,
            _ => TodoEndKind.Done,
        };
    }

    /// <summary>Whether a to-do that closed was the person's Close or went with its conversation.</summary>
    private static TodoEndKind ClosedKind(long exchangeId, ConversationExport export)
    {
        var notice = export.Messages.LastOrDefault(m =>
            m.ExchangeId == exchangeId && m.Type == MessageType.Result
            && string.Equals(m.ResponderModel, Responder.Broker, StringComparison.Ordinal));

        // Pruned by retention: Close is the one way the person ends a to-do without an answer, so say that.
        return notice is null || PayloadShape.Spoken(notice.PayloadJson).StartsWith(ClosedWords.Request, StringComparison.Ordinal)
            ? TodoEndKind.Closed
            : TodoEndKind.ClosedWithConversation;
    }
}
