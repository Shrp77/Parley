using System.Globalization;
using Parley.Client;
using Parley.Client.Rendering;
using Parley.Client.Seating;
using Parley.Core;
using Terminal.Gui.App;

namespace Parley.Terminal;

/// <summary>Marking done what an agent's Result handed the person to do (SPEC.md §5.3, spec 045).</summary>
/// <remarks>
/// <para>
/// <b>An ordinary Result from the person</b> (<see cref="SeatVoice.MarkDoneAsync"/>), so the agent collects it as any
/// Result. Its words, <see cref="ResultTodos.DoneWords"/>, go under the person's name, which is why the list says them.
/// </para>
/// <para>
/// A to-do is known from the broker's record of its exchange, read with the conversation (<see cref="WaitingQuestion.TodoFrom"/>),
/// never from its words, so a Request that merely reads like a task is never offered here.
/// </para>
/// </remarks>
internal sealed partial class Shell
{
    /// <summary>The key that marks a to-do done, with Alt, in a transcript and in the Inbox.</summary>
    internal const char MarkDoneKey = 'd';

    /// <summary>The command's name.</summary>
    internal const string MarkDoneTitle = "Mark a to-do done";

    /// <summary>What a list of to-dos says, with what the act does to the steps after one where any has them.</summary>
    /// <param name="says">What it always says.</param>
    /// <param name="ofSteps">What it says of steps.</param>
    /// <param name="todos">The to-dos listed.</param>
    /// <returns>The words.</returns>
    private static string SayingOfSteps(string says, string ofSteps, IReadOnlyList<(AgentName Peer, WaitingQuestion Todo)> todos) =>
        todos.Any(todo => todo.Todo.HeldSteps.Count > 0) ? $"{ofSteps} {says}" : says;

    /// <summary>What the list of to-dos says before the person picks one.</summary>
    private static readonly string MarkDoneSays =
        $"Which one did you do? It sends “{ResultTodos.DoneWords}” to its agent under your name, and closes it. {ResultTodos.AgreesToClose}";

    /// <summary>How a picker of what waits on the person marks one: a to-do in the Inbox's word, anything else as waiting.</summary>
    /// <param name="question">What waits.</param>
    /// <returns>The words in the brackets.</returns>
    private static string Waiting(WaitingQuestion question) =>
        question.TodoFrom is null ? "waiting" : $"waiting, {ResultTodos.Tag}";

    /// <summary>What a picker, with one line for each entry, says of the steps held under a question.</summary>
    /// <param name="question">What waits.</param>
    /// <returns><c>, then 2 more steps</c>, or nothing.</returns>
    private static string Followed(WaitingQuestion question) =>
        HeldStepWords.Counted(question.HeldSteps) is { } more ? $", {more}" : string.Empty;

    /// <summary>What closing a question does to the steps held under it.</summary>
    /// <param name="question">What waits, holding at least one.</param>
    /// <returns><c>It ends the 2 steps after it too, and its agent is told which.</c></returns>
    private static string EndingSteps(WaitingQuestion question) =>
        $"It {HeldStepWords.CloseEnds(question.HeldSteps)}, and its agent is told which.";

    /// <summary>Puts beside each line of a picker what the act does to steps held under its question.</summary>
    /// <param name="lines">The lines.</param>
    /// <param name="waiting">The room's list, which says what each question in it holds.</param>
    /// <param name="says">What the act does to the steps of a question that holds some.</param>
    /// <param name="unknown">What is said of a question the list does not have: mail from another conversation says nothing of steps.</param>
    /// <returns>The lines, with how many steps follow, and what to say before the act; nothing where none are held.</returns>
    /// <remarks>
    /// A question may hold steps as a to-do does, where its agent put more behind one the person was already asked (SPEC.md §5.3).
    /// </remarks>
    private static List<(string Label, long Exchange, string Shown, string OfSteps)> WithSteps(
        IEnumerable<(string Label, long Exchange, string Shown)> lines, WaitingList waiting, Func<WaitingQuestion, string> says, string unknown)
    {
        var here = waiting.Items.SelectMany(item => item.Questions).DistinctBy(q => q.Exchange).ToDictionary(q => q.Exchange);

        return
        [
            .. lines.Select(one => here.TryGetValue(one.Exchange, out var question)
                ? (one.Label + Followed(question), one.Exchange, one.Shown, question.HeldSteps.Count == 0 ? string.Empty : says(question))
                : (one.Label, one.Exchange, one.Shown, unknown))
        ];
    }

    /// <summary>What an act from the room's list says when that list was not read for what is open now.</summary>
    /// <remarks>
    /// Send result, Clarify and Close without answering say it too when the seat holding the mail is not this project's.
    /// </remarks>
    internal const string RoomFromElsewhere =
        "The list of what waits on you was read for another project or conversation, so nothing was done. Open the conversation again, then try once more.";

    /// <summary>Whether a list of what waits on the person was read for this project and the conversation open in it.</summary>
    /// <param name="waiting">The room's list, read once by the caller for both this check and what it then offers.</param>
    /// <param name="project">The project an act would go to.</param>
    /// <returns>True when the transcript open is in that project and the list was read from it and from that conversation.</returns>
    /// <remarks>
    /// Exchange numbers are unique only within a project, so an act taken from a list read in another would land on
    /// whatever has that number there (lens 2 reproduced a "Done." on another project's question). The transcript is
    /// held to the same check (<see cref="StillReading"/>, <see cref="TranscriptRegion.OpenIn"/>).
    /// </remarks>
    private bool ReadFor(WaitingList waiting, ProjectSettings project) =>
        Transcript.Open is { } conversation
        && StillReading(project, conversation)
        && string.Equals(waiting.Project, project.Name.Value, StringComparison.Ordinal)
        && string.Equals(waiting.Conversation, conversation, StringComparison.Ordinal);

    /// <summary>
    /// Whether an exchange number picked from the person's mail or the room's list means this project's exchange.
    /// </summary>
    /// <param name="waiting">The room's list, read once by the caller for both this check and what it then offers.</param>
    /// <param name="project">The project the act would go to.</param>
    /// <param name="hold">The seat whose mail would be offered.</param>
    /// <returns>True when the list, if it holds anything, was read here, and the seat is this project's.</returns>
    /// <remarks>
    /// Send result, Clarify and Close without answering all offer the mail and the list together, and all act by number in
    /// <paramref name="project"/>. While the person moves to another project, either one can still be another project's
    /// (lens 1 on #136), and a number from it would land on whatever has that number here.
    /// </remarks>
    private bool OfferedHere(WaitingList waiting, ProjectSettings project, SeatHold hold) =>
        (waiting.Items.Count == 0 || ReadFor(waiting, project))
        && VoiceIn(project) is { } here
        && ReferenceEquals(here.Holding, hold);

    /// <summary>A line for a picker from a question in the room's list.</summary>
    /// <param name="peer">The agent waiting.</param>
    /// <param name="question">What it waits on.</param>
    /// <returns>The line, its exchange, and the whole question to show above the form.</returns>
    private static (string Label, long Exchange, string Shown) RoomLine(AgentName peer, WaitingQuestion question) => (
        Safe.Text($"{peer.Value} ({Waiting(question)}): {Cut(question.Asked)}"),
        question.Exchange,
        $"From {Safe.Text(peer.Value)}:{Environment.NewLine}{Safe.Text(question.Asked)}");

    /// <summary>Puts each picker line's exchange number first.</summary>
    /// <param name="lines">The lines, one per exchange.</param>
    /// <returns>The same lines, each starting <c>#N </c>.</returns>
    /// <remarks>
    /// A picker finds the line chosen by its words, and a line holds only the start of what was asked, so two questions
    /// that start alike would read the same and the act would go to the first (lens 1 on #136 reproduced it in Clarify).
    /// The number first keeps every line distinct, where nothing an agent wrote can push it out of sight.
    /// </remarks>
    private static List<(string Label, long Exchange, string Shown)> Numbered(
        IEnumerable<(string Label, long Exchange, string Shown)> lines) =>
        [.. lines.Select(one => one with { Label = $"#{one.Exchange.ToString(CultureInfo.InvariantCulture)} {one.Label}" })];

    /// <summary>The to-dos waiting on the person in the conversation on screen, oldest first within each agent.</summary>
    internal IReadOnlyList<(AgentName Peer, WaitingQuestion Todo)> TodosWaiting => TodosIn(Room.Snapshot);

    /// <summary>The to-dos in one list of what waits on the person, oldest first within each agent.</summary>
    /// <param name="waiting">The list.</param>
    /// <returns>Each to-do with the agent that handed it over.</returns>
    private static IReadOnlyList<(AgentName Peer, WaitingQuestion Todo)> TodosIn(WaitingList waiting) =>
        [.. waiting.Items.SelectMany(item => item.Questions.Where(q => q.TodoFrom is not null).Select(q => (item.Peer, q)))];

    /// <summary>Lists the to-dos waiting on the person here, and marks the one picked done.</summary>
    /// <returns>When the list has been opened.</returns>
    internal Task MarkTodoDone()
    {
        if (App is not { } app || Current is not { } project)
        {
            return Task.CompletedTask;
        }

        // The list is drawn from a read, and a read can land after the person moved on: act only on one read for the project
        // and conversation open, as the transcript is checked (CLAUDE.md), or a done Result would go into the wrong project.
        // Read once, so the check and the list offered are the same read.
        var waiting = Room.Snapshot;

        if (TodosIn(waiting).Count > 0 && !ReadFor(waiting, project))
        {
            Said = RoomFromElsewhere;

            return Task.CompletedTask;
        }

        var todos = TodosIn(waiting)
            .Select((todo, at) => (
                Label: Safe.Text(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{at + 1}. {todo.Peer.Role}, exchange #{todo.Todo.Exchange}: {Cut(todo.Todo.Asked)}{Followed(todo.Todo)}")),
                todo.Todo.Exchange))
            .ToList();

        if (todos.Count == 0)
        {
            Said = "Nothing here is a to-do waiting on you.";

            return Task.CompletedTask;
        }

        var conversation = Transcript.Open;

        var choosing = Prompting.Choose(MarkDoneTitle, SayingOfSteps(MarkDoneSays, HeldStepWords.DoneInAList, TodosIn(waiting)), [.. todos.Select(t => t.Label)]);
        var token = Prompting.Open(app, choosing);

        choosing.Done += (_, picked) =>
        {
            Prompting.Close(app, token);

            if (todos.FirstOrDefault(t => string.Equals(t.Label, picked, StringComparison.Ordinal)) is not { Label: not null } chosen)
            {
                return;
            }

            Queue(async cancellationToken =>
            {
                Said = await MarkDoneAsync(project, chosen.Exchange, cancellationToken).ConfigureAwait(false);

                await RedrawAsync(project, conversation, cancellationToken).ConfigureAwait(false);
            });
        };

        return Task.CompletedTask;
    }

    /// <summary>Reads again what marking a to-do done changed: the project, and the conversation if it is still on screen.</summary>
    /// <param name="project">The project the to-do is in.</param>
    /// <param name="conversation">The conversation on screen when the key was pressed, or null.</param>
    /// <param name="cancellationToken">Stops the reads.</param>
    /// <returns>When both are drawn.</returns>
    /// <remarks>
    /// The room's list of what waits on the person is drawn from the conversation, so without the second read the done
    /// to-do stayed listed and the key stayed live. Drawn only while that conversation in that project is still the one on
    /// screen: a read can land after the person has moved on.
    /// </remarks>
    private async Task RedrawAsync(ProjectSettings project, string? conversation, CancellationToken cancellationToken)
    {
        if (Current?.Name != project.Name)
        {
            return;
        }

        await SelectAsync(project, cancellationToken).ConfigureAwait(false);

        if (conversation is not null && StillReading(project, conversation))
        {
            await OpenAsync(project, conversation, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Marks the to-do on an Inbox row done, from the Inbox's own project.</summary>
    /// <param name="app">The application.</param>
    /// <param name="project">The Inbox's project, never whatever is in view when the key is pressed.</param>
    /// <param name="row">The row.</param>
    /// <param name="session">The Inbox's session, closed once it is sent so its rows are never read stale.</param>
    /// <remarks>Raised only on a row that can be marked done: the Inbox's command is live on nothing else.</remarks>
    private void MarkDone(IApplication app, ProjectSettings project, InboxRow row, SessionToken? session)
    {
        Prompting.Close(app, session);

        Queue(async cancellationToken =>
        {
            Said = await MarkDoneAsync(project, row.Exchange, cancellationToken).ConfigureAwait(false);

            await RedrawAsync(project, Transcript.Open, cancellationToken).ConfigureAwait(false);
        });
    }

    /// <summary>The key that closes a to-do without an answer, with Alt, beside Mark done (exchange #251).</summary>
    /// <remarks>t, because c, w, o, n and d are taken in the transcript (the approved mockup).</remarks>
    internal const char CloseTodoKey = 't';

    /// <summary>The Close command's name.</summary>
    internal const string CloseTodoTitle = "Close a to-do without an answer";

    /// <summary>What the list of to-dos says before the person picks one to close.</summary>
    private static readonly string CloseTodoSays =
        $"Which one won't you do? It closes it without an answer, and its agent is told it was closed. {ResultTodos.AgreesToClose}";

    /// <summary>Lists the to-dos waiting on the person here, and closes the one picked without an answer.</summary>
    /// <returns>When the list has been opened.</returns>
    /// <remarks>Mark done's list and checks (<see cref="MarkTodoDone"/>), ending in <c>close_request</c> instead.</remarks>
    internal Task CloseTodo()
    {
        if (App is not { } app || Current is not { } project)
        {
            return Task.CompletedTask;
        }

        // As Mark done: act only on a list read for the project and conversation open, or the close would land on whatever
        // has that exchange number in another project.
        var waiting = Room.Snapshot;

        if (TodosIn(waiting).Count > 0 && !ReadFor(waiting, project))
        {
            Said = RoomFromElsewhere;

            return Task.CompletedTask;
        }

        var todos = TodosIn(waiting)
            .Select((todo, at) => (
                Label: Safe.Text(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{at + 1}. {todo.Peer.Role}, exchange #{todo.Todo.Exchange}: {Cut(todo.Todo.Asked)}{Followed(todo.Todo)}")),
                todo.Todo.Exchange))
            .ToList();

        if (todos.Count == 0)
        {
            Said = "Nothing here is a to-do waiting on you.";

            return Task.CompletedTask;
        }

        var conversation = Transcript.Open;

        var choosing = Prompting.Choose(CloseTodoTitle, SayingOfSteps(CloseTodoSays, HeldStepWords.CloseInAList, TodosIn(waiting)), [.. todos.Select(t => t.Label)]);
        var token = Prompting.Open(app, choosing);

        choosing.Done += (_, picked) =>
        {
            Prompting.Close(app, token);

            if (todos.FirstOrDefault(t => string.Equals(t.Label, picked, StringComparison.Ordinal)) is not { Label: not null } chosen)
            {
                return;
            }

            Queue(async cancellationToken =>
            {
                Said = await CloseTodoAsync(project, chosen.Exchange, cancellationToken).ConfigureAwait(false);

                await RedrawAsync(project, conversation, cancellationToken).ConfigureAwait(false);
            });
        };

        return Task.CompletedTask;
    }

    /// <summary>Closes the to-do on an Inbox row without an answer, from the Inbox's own project.</summary>
    /// <param name="app">The application.</param>
    /// <param name="project">The Inbox's project, never whatever is in view when the key is pressed.</param>
    /// <param name="row">The row.</param>
    /// <param name="session">The Inbox's session, closed once it is sent so its rows are never read stale.</param>
    /// <remarks>Raised only on a to-do row: the Inbox's command is live on nothing else.</remarks>
    private void CloseTodo(IApplication app, ProjectSettings project, InboxRow row, SessionToken? session)
    {
        Prompting.Close(app, session);

        Queue(async cancellationToken =>
        {
            Said = await CloseTodoAsync(project, row.Exchange, cancellationToken).ConfigureAwait(false);

            await RedrawAsync(project, Transcript.Open, cancellationToken).ConfigureAwait(false);
        });
    }

    /// <summary>Why a to-do must not be closed, judged from what the person owes as just read.</summary>
    /// <param name="owed">What waits on the person, read from the project's broker now, or why it could not be read.</param>
    /// <param name="exchange">The exchange the person chose.</param>
    /// <returns>The sentence the person is told, or null when it is still a to-do waiting on them.</returns>
    /// <remarks>The web's words, so both surfaces refuse alike.</remarks>
    private static string? RefusalToCloseTodo(ProjectRead<IReadOnlyList<Delivered>> owed, long exchange)
    {
        ArgumentNullException.ThrowIfNull(owed);

        if (owed.Problem is { } problem)
        {
            return $"Nothing was closed. {problem}";
        }

        return owed.Value?.Any(item => item.Message.ExchangeId == exchange && item.CanMarkDone) == true
            ? null
            : "That is not a to-do still waiting on you, so nothing was closed.";
    }

    /// <summary>Why the person's done Result must not be sent on an exchange, judged from what they owe as just read.</summary>
    /// <param name="owed">What waits on the person, read from the project's broker now, or why it could not be read.</param>
    /// <param name="exchange">The exchange the person chose.</param>
    /// <returns>The sentence the person is told, or null when it is still a to-do waiting on them.</returns>
    /// <remarks>The web's words, so both surfaces refuse alike. A read that failed sends nothing rather than guessing.</remarks>
    internal static string? RefusalToMarkDone(ProjectRead<IReadOnlyList<Delivered>> owed, long exchange)
    {
        ArgumentNullException.ThrowIfNull(owed);

        if (owed.Problem is { } problem)
        {
            return $"Nothing was marked done. {problem}";
        }

        return owed.Value?.Any(item => item.Message.ExchangeId == exchange && item.CanMarkDone) == true
            ? null
            : "That is not a to-do still waiting on you, so nothing was sent.";
    }

    /// <summary>Sends the person's done Result on one to-do.</summary>
    /// <param name="project">The project it is in.</param>
    /// <param name="exchange">The to-do's exchange.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    /// <returns>What happened, in a sentence.</returns>
    /// <remarks>
    /// <para>
    /// The seat is asked for when this runs, not when the key was pressed: a list stays open as long as a person takes.
    /// </para>
    /// <para>
    /// <b>What the person owes is read again from this project's broker first</b>, as the web's Mark done does, and nothing
    /// is sent unless the exchange is still a to-do waiting on them. "Done." goes under the person's name, so a list that
    /// went stale, or a number that means something else by now, must never put it on a question they did not choose.
    /// </para>
    /// </remarks>
    private async Task<string> MarkDoneAsync(ProjectSettings project, long exchange, CancellationToken cancellationToken)
    {
        if (Seats?.Held(project.Name.Value) is not { } projectHeld)
        {
            return "Marking it done answers as you, and you are not seated in this project.";
        }

        var owed = await OwedNowAsync(project, projectHeld.Seat.Name, cancellationToken).ConfigureAwait(false);

        if (RefusalToMarkDone(owed, exchange) is { } refused)
        {
            return refused;
        }

        var sent = await new SeatVoice(_directory.AgentsFor(project), projectHeld.Seat)
            .MarkDoneAsync(projectHeld, exchange, cancellationToken)
            .ConfigureAwait(false);

        return sent.Says;
    }
}
