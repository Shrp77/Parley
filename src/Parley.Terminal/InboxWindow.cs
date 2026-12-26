using System.Collections.ObjectModel;
using System.Globalization;
using Parley.Client.Rendering;
using Parley.Client.Seating;
using Parley.Core;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Parley.Terminal;

/// <summary>
/// The terminal's Inbox: what waits on the person, what is in flight, and what closed within the window (spec 036).
/// </summary>
/// <remarks>
/// <para>
/// <b>The console's three views, from the same derivation</b> (<see cref="Inbox"/>), so the two surfaces list the same
/// exchanges in the same views with the same words. Here they are three sections of one list rather than three pages.
/// </para>
/// <para>
/// Enter on a row opens its conversation at its last message; the follow-up command asks for words and sends the row's
/// agent a new Request in the row's conversation. Every line is passed through <see cref="Safe.Text"/>: a message is
/// somebody else's words.
/// </para>
/// </remarks>
internal sealed class InboxWindow : TableDialog<InboxWindow>, IKeyTable<InboxWindow>
{
    /// <summary>What the dialog is called.</summary>
    internal const string Heading = "Inbox";

    /// <summary>The follow-up command's key, with Alt.</summary>
    internal const char FollowUpKey = 'u';

    /// <summary>The follow-up command's name.</summary>
    internal const string FollowUpTitle = "Follow up: a new request to this agent";

    private readonly ObservableCollection<string> _lines = [];

    private readonly List<InboxRow?> _rows = [];

    private readonly ListView _list = Lists.Filling();

    /// <summary>The rows under the list that say what marking a to-do done or closing it sends and agrees to.</summary>
    private const int HintRows = 5;

    /// <summary>The rows more they take to say what each does to the steps that follow, where any follow.</summary>
    private const int StepHintRows = 2;

    internal InboxWindow(string project, InboxReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);

        HotKeySpecifier = Plain.NoHotKey;
        Title = $"{Heading}: {Safe.Text(project)}";
        Width = Dim.Percent(90);
        Height = Dim.Percent(80);

        foreach (var (line, row) in Lines(reading))
        {
            _lines.Add(line);
            _rows.Add(row);
        }

        var steps = reading.In(Parley.Client.Seating.InboxView.WaitingOnYou).Any(row => row.CanMarkDone && row.HeldSteps.Count > 0);
        var hintRows = steps ? HintRows + StepHintRows : HintRows;

        _list.SetSource(_lines);
        _list.Height = Dim.Fill(hintRows);
        _list.Accepting += (_, args) =>
        {
            args.Handled = true;

            if (Selected is { } row)
            {
                Chosen?.Invoke(this, row);
            }
        };

        // Alt+d and Alt+t act at once, with no list to describe them, so what each sends and agrees to is said here, before the
        // press: on the last thing the person owes there it is their yes to a vote to close (SPEC.md §5.0). The vote comes
        // first and the whole fits its rows at sixty columns, so a narrow terminal cuts nothing a person must read.
        var hint = new Plain
        {
            Text = $"{ResultTodos.AgreesToCloseShort} {(steps ? HeldStepWords.BothInAList + " " : string.Empty)}{Table.Label(MarkDoneTitle)} {Table.Label(CloseTodoTitle)}",
            X = 0,
            Y = Pos.AnchorEnd(hintRows),
            Width = Dim.Fill(),
            Height = hintRows,
        };

        hint.TextFormatter.WordWrap = true;

        Add(_list, hint);
    }

    /// <summary>Raised with the row Enter was pressed on.</summary>
    internal event EventHandler<InboxRow>? Chosen;

    /// <summary>Raised with the row a follow-up is asked for on.</summary>
    internal event EventHandler<InboxRow>? FollowingUp;

    /// <summary>Raised with the to-do row the person marks done.</summary>
    internal event EventHandler<InboxRow>? MarkingDone;

    /// <summary>Raised with the to-do row the person closes without an answer (exchange #251).</summary>
    internal event EventHandler<InboxRow>? ClosingTodo;

    /// <summary>The mark-done command's name here, saying what it sends, since there is no list to say it.</summary>
    internal static readonly string MarkDoneTitle = $"Mark this to-do done (sends “{ResultTodos.DoneWords}”)";

    /// <summary>The Close command's name here, saying what it does, since there is no list to say it.</summary>
    internal const string CloseTodoTitle = "Close this to-do without an answer";

    /// <summary>Every line this dialog shows.</summary>
    internal IReadOnlyList<string> Shown => _lines;

    /// <summary>The row the cursor is on, or null on a heading or a blank line.</summary>
    internal InboxRow? Selected => _list.SelectedItem is int at && at >= 0 && at < _rows.Count ? _rows[at] : null;

    /// <summary>Puts the cursor on a line, as a person moving to it would.</summary>
    /// <param name="line">The line.</param>
    internal void Select(int line) => _list.SelectedItem = line;

    /// <summary>The lines for a reading: a heading for each view, then a line for each of its rows.</summary>
    /// <param name="reading">The three views.</param>
    /// <returns>Each line, made inert, with the row it is for or null for a heading or a blank line.</returns>
    internal static IReadOnlyList<(string Line, InboxRow? Row)> Lines(InboxReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);

        var lines = new List<(string, InboxRow?)>();

        foreach (var view in new[] { Parley.Client.Seating.InboxView.WaitingOnYou, Parley.Client.Seating.InboxView.InFlight, Parley.Client.Seating.InboxView.Closed })
        {
            var rows = reading.In(view);
            var heading = view switch
            {
                Parley.Client.Seating.InboxView.WaitingOnYou => "Waiting on you",
                Parley.Client.Seating.InboxView.InFlight => "In flight",
                _ => $"Closed in the last {reading.Days} {(reading.Days == 1 ? "day" : "days")}",
            };

            if (lines.Count > 0)
            {
                lines.Add((string.Empty, null));
            }

            lines.Add(($"{heading} ({rows.Count})", null));

            if (rows.Count == 0)
            {
                lines.Add(("  Nothing.", null));
            }

            foreach (var row in rows)
            {
                lines.Add((Safe.Text(Line(row)), row));
                lines.AddRange(Under(row).Select(line => (Safe.Text("      " + line), (InboxRow?)null)));
            }
        }

        return lines;
    }

    /// <summary>What stands under a row: who waits on its agent, and the steps held under it.</summary>
    /// <param name="row">The row.</param>
    /// <returns>The lines, none of them a row to act on.</returns>
    private static IEnumerable<string> Under(InboxRow row)
    {
        if (HeldStepWords.WhoWaits(row.HeldUp, row.Agent) is { } waits)
        {
            yield return waits;
        }

        foreach (var step in HeldStepWords.Listed(row.HeldSteps))
        {
            yield return Cut(step.Text);
        }
    }

    /// <summary>The start of a line a list has no room for whole; the transcript shows it whole.</summary>
    /// <param name="text">The line.</param>
    /// <returns>At most 100 characters of it, with an ellipsis when cut.</returns>
    internal static string Cut(string text) => text.Length > 100 ? HistoryText.Cut(text, 100) + "…" : text;

    private static string Line(InboxRow row)
    {
        var where = row.Standing is { } standing
            ? standing.Chip + (standing.FlagWords is { } flag ? $", {flag}" : string.Empty)
            : row.Ended is { } ended ? ended.Words
            : row.TodoFrom is { } raisedBy ? $"to do for you, from the Result of exchange #{raisedBy.ToString(CultureInfo.InvariantCulture)}"
            : "owes you an answer";

        var said = row.Last is { } last ? Preview(last.PayloadJson) : "its words were removed by retention";
        var when = Parley.Client.Rendering.LocalTime.DayMonthTime(row.MovedUtc);

        return $"  exchange #{row.Exchange} {row.Agent.Value} in {row.Conversation}, {when}: {where}. {said}";
    }

    private static string Preview(string json)
    {
        var payload = Payload.Read(json);
        var text = payload.Said is { Length: > 0 } said ? said
            : payload.Points.Count > 0 ? string.Join(" / ", payload.Points.Select(point => point.Text))
            : payload.Raw ?? string.Empty;

        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        return text.Length > 100 ? text[..100] + "…" : text;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Enter on a row opens its conversation, taken by the list itself. The follow-up is offered only on a row it can go
    /// to: never the facilitator, which is never given work. Escape leaves through the toolkit.
    /// </remarks>
    static CommandManager<InboxWindow> IKeyTable<InboxWindow>.BuildTable() => new(
        [new(KeyContext.InboxDialog, [])],
        [
            new(
                KeyContext.InboxDialog,
                FollowUpKey,
                FollowUpTitle,
                KeyCommand.Doing<InboxWindow>(dialog =>
                {
                    if (dialog.Selected is { FollowUp: true } row)
                    {
                        dialog.FollowingUp?.Invoke(dialog, row);
                    }
                }),
                dialog => dialog.Selected is { FollowUp: true }),
            new(
                KeyContext.InboxDialog,
                Shell.MarkDoneKey,
                MarkDoneTitle,
                KeyCommand.Doing<InboxWindow>(dialog =>
                {
                    if (dialog.Selected is { CanMarkDone: true } row)
                    {
                        dialog.MarkingDone?.Invoke(dialog, row);
                    }
                }),
                dialog => dialog.Selected is { CanMarkDone: true }),
            new(
                KeyContext.InboxDialog,
                Shell.CloseTodoKey,
                CloseTodoTitle,
                KeyCommand.Doing<InboxWindow>(dialog =>
                {
                    if (dialog.Selected is { CanMarkDone: true } row)
                    {
                        dialog.ClosingTodo?.Invoke(dialog, row);
                    }
                }),
                dialog => dialog.Selected is { CanMarkDone: true }),
        ],
        [
            new(KeyContext.InboxDialog, Key.Enter, "open its conversation"),
            .. ReservedKey.Moving(KeyContext.InboxDialog),
            .. ReservedKey.TakenBy(KeyContext.InboxDialog, () => Lists.Filling(), "the rows"),
        ]);

    /// <summary>Shows the three views.</summary>
    /// <param name="app">The application.</param>
    /// <param name="project">The project they are of.</param>
    /// <param name="reading">The three views.</param>
    /// <returns>The dialog and its session.</returns>
    internal static (InboxWindow View, SessionToken? Token) Open(IApplication app, string project, InboxReading reading)
    {
        ArgumentNullException.ThrowIfNull(app);

        var view = new InboxWindow(project, reading);

        return (view, Prompting.Open(app, view));
    }
}
