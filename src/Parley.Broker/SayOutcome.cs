using Parley.Core;

namespace Parley.Broker;

/// <summary>
/// What became of a Clarify or a Result: the message as stored, or why the exchange refused it.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Stored"/> is separate from <see cref="Succeeded"/> because a transport retry of a move
/// already applied is a success that wrote nothing (§13.1): the caller should carry on as though it sent,
/// because it did, once.
/// </para>
/// <para>
/// A refused exchange that does not exist is reported as not open, so identifiers cannot be probed for.
/// </para>
/// </remarks>
public sealed record SayOutcome
{
    private SayOutcome(Message? message, bool stored, TransitionError? error)
    {
        Message = message;
        Stored = stored;
        Error = error;
    }

    /// <summary>Gets each exchange a reply named in <c>settles</c> that it could not settle, and why.</summary>
    /// <value>On <see cref="TransitionError.CannotSettle"/>; empty otherwise. Nothing was stored (SPEC.md §5.6).</value>
    public IReadOnlyList<(long Exchange, SettleProblem Problem)> CannotSettle { get; private init; } = [];

    /// <summary>Gets why a closing note or a withdrawal could not close its exchange.</summary>
    /// <value>On <see cref="TransitionError.CannotAccept"/>; <see langword="null"/> otherwise. Nothing was stored (SPEC.md §5.6).</value>
    public AcceptProblem? CannotAccept { get; private init; }

    /// <summary>Gets a value indicating whether this message was a closing note that closed its exchange as accepted.</summary>
    /// <value><see langword="true"/> only when it was stored as one (SPEC.md §5.6). A retry finds the exchange closed and is refused.</value>
    public bool Accepted { get; private init; }

    /// <summary>Gets a value indicating whether this message was the reason that closed its exchange as withdrawn.</summary>
    /// <value><see langword="true"/> only when it was stored as one (SPEC.md §5.6). A retry finds the exchange closed and is refused.</value>
    public bool Withdrawn { get; private init; }

    /// <summary>The same outcome, marked as the message that ended its exchange without a Result.</summary>
    /// <param name="ending">How it ended: accepted or withdrawn.</param>
    /// <returns>The outcome.</returns>
    internal SayOutcome Ending(ExchangeOutcome ending) => this with
    {
        Accepted = ending == ExchangeOutcome.Accepted,
        Withdrawn = ending == ExchangeOutcome.Withdrawn
    };

    /// <summary>Gets the agent's own questions to the person this reply closed as settled.</summary>
    /// <value>Empty unless the reply named some and was stored.</value>
    public IReadOnlyList<long> Settled { get; private init; } = [];

    /// <summary>Gets the person's own Requests this reply handed back to the agent.</summary>
    /// <value>Empty unless the reply named some and was stored.</value>
    public IReadOnlyList<long> HandedBack { get; private init; } = [];

    /// <summary>Gets what a Result handed the person to do, one entry for each distinct line (SPEC.md §5.3).</summary>
    /// <value>Empty unless the Result carried to-dos and was stored.</value>
    public IReadOnlyList<TodoOpened> Todos { get; private init; } = [];

    /// <summary>Gets the sender's other Requests still waiting on the person in the conversation (SPEC.md §5.6).</summary>
    /// <value>None unless the Result opened a to-do. Never one <see cref="Todos"/> already names.</value>
    public StillWaiting Waiting { get; private init; } = StillWaiting.None;

    /// <summary>The same outcome, with what it handed the person to do.</summary>
    /// <param name="todos">The to-dos.</param>
    /// <param name="waiting">What else the sender has waiting on the person there.</param>
    /// <returns>The outcome.</returns>
    internal SayOutcome WithTodos(IReadOnlyList<TodoOpened> todos, StillWaiting waiting) =>
        this with { Todos = todos, Waiting = waiting };

    /// <summary>Gets what became of the steps held under each exchange this message ended (SPEC.md §5.3).</summary>
    /// <value>One entry for each that held any; empty when none did, or nothing was ended.</value>
    public IReadOnlyList<StepsAfter> Steps { get; private init; } = [];

    /// <summary>The same outcome, with what became of the steps held under what it ended.</summary>
    /// <param name="steps">One entry for each exchange that held any.</param>
    /// <returns>The outcome.</returns>
    internal SayOutcome WithSteps(IReadOnlyList<StepsAfter> steps) => this with { Steps = steps };

    /// <summary>The same outcome with the steps one reply carries, wherever in it they stand (SPEC.md §5.3).</summary>
    /// <returns>The outcome. What ended comes before what is held still, and what is left out is counted where it stood.</returns>
    /// <remarks>
    /// The to-dos are never cut, since each says what became of it. The record keeps every step that ended, and gives as many.
    /// </remarks>
    internal SayOutcome WithinOneReply()
    {
        var room = StepLines.Characters - Todos.Sum(todo => StepLines.SizeOf(todo.Line));
        IReadOnlyList<StepsAfter> steps = [.. Steps.Select(after => StepLines.Fit(after, ref room))];

        return this with { Steps = steps, Waiting = Waiting with { Requests = StepLines.Fit(Waiting.Requests, ref room) } };
    }

    /// <summary>Gets the roadmap check merges this Result sent, by being the last answer a check waited on (SPEC.md §5.7).</summary>
    /// <value>Empty unless it was; each coordinator is to be woken as any receiver is.</value>
    public IReadOnlyList<MergeSent> Merges { get; private init; } = [];

    /// <summary>The same outcome, with the merges it sent.</summary>
    /// <param name="merges">The merges.</param>
    /// <returns>The outcome.</returns>
    internal SayOutcome WithMerges(IReadOnlyList<MergeSent> merges) => this with { Merges = merges };

    /// <summary>Gets the message as stored, or the earlier identical one.</summary>
    /// <value>Non-null exactly when <see cref="Succeeded"/> is <see langword="true"/>.</value>
    public Message? Message { get; }

    /// <summary>Gets a value indicating whether this call wrote the message.</summary>
    /// <value><see langword="false"/> for a refusal and for a retry inside the deduplication window.</value>
    public bool Stored { get; }

    /// <summary>Gets why the move was refused.</summary>
    /// <value>The error, or <see langword="null"/> on success.</value>
    public TransitionError? Error { get; }

    /// <summary>Gets a value indicating whether the move was accepted.</summary>
    /// <value><see langword="true"/> when <see cref="Message"/> is populated.</value>
    public bool Succeeded => Message is not null;

    internal static SayOutcome Said(Message message, bool stored)
    {
        ArgumentNullException.ThrowIfNull(message);
        return new(message, stored, error: null);
    }

    internal static SayOutcome Said(Message message, IReadOnlyList<long> settled, IReadOnlyList<long> handedBack)
    {
        ArgumentNullException.ThrowIfNull(message);
        return new(message, stored: true, error: null) { Settled = settled, HandedBack = handedBack };
    }

    internal static SayOutcome RefusedToSettle(IReadOnlyList<(long Exchange, SettleProblem Problem)> problems) =>
        new(message: null, stored: false, TransitionError.CannotSettle) { CannotSettle = problems };

    internal static SayOutcome RefusedToAccept(AcceptProblem problem) =>
        new(message: null, stored: false, TransitionError.CannotAccept) { CannotAccept = problem };

    internal static SayOutcome Refused(TransitionError error) =>
        new(message: null, stored: false, error);
}

/// <summary>One thing a Result handed the person to do (SPEC.md §5.3).</summary>
/// <param name="ExchangeId">The exchange waiting on the person.</param>
/// <param name="Line">The line, as stored.</param>
/// <param name="AlreadyOpen">An identical Request to the person was already open, and this is that exchange.</param>
/// <param name="NotOpened">
/// Null when it is waiting on the person, or held; otherwise why it could not be, in a plain word, and the exchange is 0.
/// </param>
/// <param name="Held">
/// A step in order the person is not asked for yet: it is no exchange, and <paramref name="ExchangeId"/> is the one it is held
/// under.
/// </param>
/// <remarks>
/// One entry per distinct line, opened or not, so the agent always learns what became of each thing it handed over: a
/// line admission refused is named with why, and never costs the Result it came with (SPEC.md §5.3).
/// </remarks>
public sealed record TodoOpened(long ExchangeId, string Line, bool AlreadyOpen, string? NotOpened = null, bool Held = false);
