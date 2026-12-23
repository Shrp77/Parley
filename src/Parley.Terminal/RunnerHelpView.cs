using System.Collections.ObjectModel;
using Parley.Client.Views;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;

namespace Parley.Terminal;

/// <summary>
/// What to do when Claude cannot take turns on a machine, or an agent is not set up there, read-only (features 049 and 065).
/// </summary>
/// <remarks>
/// <para>
/// <b>The console's dialog, in lines</b>: for each machine and reason, why, who waits and for how much, what Claude said, and
/// the steps, the command on a line of its own so it can be selected and copied. The words are the shared ones
/// (<see cref="RunnerHolds"/>), so both surfaces say the same.
/// </para>
/// <para>
/// <b>Nothing to press but the copy.</b> The node starts the work again by itself once Claude answers; Parley never sees the sign-in.
/// Every line is passed through <see cref="Safe.Text"/>, as all text from elsewhere is: the runner's message is somebody
/// else's words.
/// </para>
/// </remarks>
internal sealed class RunnerHelpView : TableDialog<RunnerHelpView>, IKeyTable<RunnerHelpView>
{
    /// <summary>What the command that opens it is called.</summary>
    internal const string Heading = "What to do";

    /// <summary>What it is called when it says more than one thing.</summary>
    internal const string Several = "What to do so work can go on";

    private const string CopyName = "Copy the command";
    private const string CloseName = "Close";

    private readonly ObservableCollection<string> _lines = [];
    private readonly IReadOnlyList<string> _whole;
    private int _wrappedTo;

    /// <summary>Creates the dialog.</summary>
    /// <param name="title">What it is called.</param>
    /// <param name="lines">What it says.</param>
    /// <param name="command">The one command to copy, or null when there is none or there are several.</param>
    internal RunnerHelpView(string title, IReadOnlyList<string> lines, string? command = null)
    {
        ArgumentNullException.ThrowIfNull(lines);

        HotKeySpecifier = Plain.NoHotKey;
        Title = Safe.Text(title);
        Command = command;
        Width = Dim.Percent(90);
        Height = Dim.Percent(80);

        _whole = [.. lines.Select(line => Safe.Text(line))];
        Wrap(0);

        var copy = Choice(CopyName, () => Copying?.Invoke(this, EventArgs.Empty));
        var close = Choice(CloseName, () => Closing?.Invoke(this, EventArgs.Empty));
        var buttons = command is null ? new ButtonRows(this, close) : new ButtonRows(this, copy, close);
        var list = Lists.Filling();

        list.Height = Dim.Fill(Dim.Func(_ => buttons.Height + 1));
        list.SetSource(_lines);
        list.ViewportChanged += (_, _) => Wrap(list.Viewport.Width);

        Add(list);

        if (command is not null)
        {
            Add(copy);
        }

        Add(close);
    }

    /// <summary>Raised when the person asks for the command on the clipboard.</summary>
    internal event EventHandler? Copying;

    /// <summary>Raised when the person is done reading.</summary>
    internal event EventHandler? Closing;

    /// <summary>The command the button copies, or null when there is none.</summary>
    internal string? Command { get; }

    /// <summary>The command every banner gives, or null when they give none or not the same one.</summary>
    /// <param name="holds">The banners.</param>
    /// <returns>The command.</returns>
    /// <remarks>Two are not joined: each may be for another machine.</remarks>
    internal static string? OnlyCommand(IReadOnlyList<WorkHold> holds)
    {
        var commands = holds.Select(hold => hold.Steps(Parley.Client.Rendering.PersonClock.Here).Command).OfType<string>().Distinct(StringComparer.Ordinal).ToList();

        return commands.Count == 1 ? commands[0] : null;
    }

    /// <summary>Breaks every line to a width: a list draws a row as far as its edge, and what a step says past it was lost.</summary>
    private void Wrap(int width)
    {
        if (width == _wrappedTo && _lines.Count > 0)
        {
            return;
        }

        _wrappedTo = width;
        _lines.Clear();

        foreach (var line in Wrapped(_whole, width))
        {
            _lines.Add(line);
        }
    }

    /// <summary>Lines broken to a width, what follows a step's number standing under its words.</summary>
    /// <param name="lines">The lines.</param>
    /// <param name="width">The width.</param>
    /// <returns>The lines as drawn.</returns>
    internal static IEnumerable<string> Wrapped(IReadOnlyList<string> lines, int width)
    {
        ArgumentNullException.ThrowIfNull(lines);

        foreach (var line in lines)
        {
            var said = line.TrimStart(' ');
            var lead = line.Length - said.Length;

            var under = lead + (said is [>= '1' and <= '9', '.', ' ', ..] ? 3 : 0);
            var pieces = width - under > 0 ? TranscriptRegion.Wrap(said, width - under) : [said];

            for (var i = 0; i < pieces.Count; i++)
            {
                yield return new string(' ', i == 0 ? lead : under) + pieces[i];
            }
        }
    }

    private static PlainButton Choice(string name, Action pressed)
    {
        // No default: Enter on the lines is not a press.
        var button = new PlainButton { Title = CommandTables.Of<RunnerHelpView>().Label(name), IsDefault = false };

        button.Accepting += (_, args) =>
        {
            args.Handled = true;
            pressed();
        };

        return button;
    }

    /// <summary>Every line this dialog shows.</summary>
    internal IReadOnlyList<string> Shown => _lines;

    /// <summary>The lines for every machine and reason, one block each.</summary>
    /// <param name="holds">The banners.</param>
    /// <param name="clock">Where a time is said.</param>
    /// <returns>The lines.</returns>
    internal static IReadOnlyList<string> Lines(IReadOnlyList<WorkHold> holds, Parley.Client.Rendering.PersonClock clock)
    {
        ArgumentNullException.ThrowIfNull(holds);
        ArgumentNullException.ThrowIfNull(clock);

        var lines = new List<string>();

        foreach (var hold in holds)
        {
            if (lines.Count > 0)
            {
                lines.Add(string.Empty);
            }

            // With one, the dialog's title already says it.
            if (holds.Count > 1)
            {
                lines.Add(hold.DialogTitle);
            }

            lines.Add("  " + hold.Why);

            if (hold.Question(clock) is { } question)
            {
                Ask(lines, hold, question);

                continue;
            }

            lines.Add("  Waiting:");
            lines.AddRange(hold.Agents.Select(agent => $"    {agent.Role}: {RunnerHolds.Owes(agent)}"));

            if (hold.Standing(clock) is { Length: > 0 } standing)
            {
                lines.Add("  " + standing);
            }

            if (hold.Quoted.Length > 0)
            {
                lines.Add("  Claude said: " + hold.Quoted);
            }

            var (steps, command) = hold.Steps(clock);

            for (var i = 0; i < steps.Count; i++)
            {
                lines.Add($"  {i + 1}. {steps[i]}");

                if (i == 0 && command is { } run)
                {
                    lines.Add("       " + run);
                }
            }

            if (hold.Keep is { } keep)
            {
                lines.Add("  " + keep);
            }
        }

        if (lines.Count == 0)
        {
            lines.Add("Nothing to do: Claude can take turns, and every agent that is read is set up.");
        }

        return lines;
    }

    /// <summary>A missing folder's question: what waits, then each answer to where the folder is, with what to do.</summary>
    private static void Ask(List<string> lines, WorkHold hold, FolderQuestion question)
    {
        lines.Add(string.Empty);
        lines.Add($"  {question.Waiting} {question.Kept}");
        lines.AddRange(question.FirstMissing.Select(line => "  " + line));

        foreach (var answer in question.Answers)
        {
            lines.Add(string.Empty);
            lines.Add("  " + answer.Title);
            lines.Add("    " + answer.Text);

            if (answer.Command is { } command)
            {
                lines.Add("       " + command);
                lines.Add("    " + answer.After);
            }

            if (answer.Retires)
            {
                var projects = hold.Agents.SelectMany(agent => agent.Projects.Select(at => at.Project)).Distinct(StringComparer.Ordinal).ToList();

                lines.Add($"    To do that, close this and choose {Withdrawing.Title} in the Agent menu{(projects.Count == 0 ? "" : $", in {RunnerHolds.Names(projects)}")}.");
            }
        }
    }

    /// <inheritdoc/>
    /// <remarks>Read-only: one command copies and one closes; the lines take their own keys first.</remarks>
    static CommandManager<RunnerHelpView> IKeyTable<RunnerHelpView>.BuildTable() => new(
        [new(KeyContext.RunnerHelpDialog, [])],
        [
            new(KeyContext.RunnerHelpDialog, 'c', CopyName, KeyCommand.Doing<RunnerHelpView>(view => view.Copying?.Invoke(view, EventArgs.Empty)), view => view.Command is not null),
            new(KeyContext.RunnerHelpDialog, default, CloseName, KeyCommand.Doing<RunnerHelpView>(view => view.Closing?.Invoke(view, EventArgs.Empty)), KeyCommand.Always, Chord: Key.Esc),
        ],
        [
            .. ReservedKey.Pressing(KeyContext.RunnerHelpDialog),
            .. ReservedKey.Moving(KeyContext.RunnerHelpDialog),
            .. ReservedKey.TakenBy(KeyContext.RunnerHelpDialog, () => Lists.Filling(), "the lines"),
        ]);

    /// <summary>Shows what to do.</summary>
    /// <param name="app">The application.</param>
    /// <param name="holds">The banners.</param>
    /// <param name="copy">Puts a command on the clipboard, and says whether it did.</param>
    /// <returns>The dialog and its session.</returns>
    internal static (RunnerHelpView View, SessionToken? Token) Open(IApplication app, IReadOnlyList<WorkHold> holds, Action<string> copy)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(holds);

        var view = new RunnerHelpView(
            holds.Count == 1 ? holds[0].DialogTitle : Several,
            Lines(holds, Parley.Client.Rendering.PersonClock.Here),
            OnlyCommand(holds));
        var session = Prompting.Open(app, view);

        view.Copying += (_, _) => copy(view.Command!);
        view.Closing += (_, _) => Prompting.Close(app, session);

        return (view, session);
    }
}
