using System.Collections.ObjectModel;
using Parley.Client.Views;
using Terminal.Gui.ViewBase;

namespace Parley.Terminal;

/// <summary>The steps of a person's move of a repository, as they stand (SPEC.md §14, feature 067).</summary>
/// <remarks>
/// <para>
/// <b>The console's page, in lines</b>: whether the folder may be moved, what it waits for, the three steps and the command. The
/// words are the shared ones (<see cref="Moves"/>), so both surfaces say the same.
/// </para>
/// <para>
/// <b>It follows the move while it is open.</b> The person is waiting for it to say that the folder is safe to move, so each read of
/// the projects shows it again (<see cref="Follow"/>), and a move that has ended says so here and offers nothing but to close.
/// </para>
/// </remarks>
internal sealed class MoveView : TableDialog<MoveView>, IKeyTable<MoveView>
{
    /// <summary>What the command that opens it is called.</summary>
    internal const string Heading = "Steps of the move";

    private const string CopyName = "Copy the command";
    private const string CloseName = "Close";

    private readonly ObservableCollection<string> _lines = [];
    private readonly PlainButton _copy;
    private readonly PlainButton _startThere;
    private readonly PlainButton _cancel;
    private IReadOnlyList<string> _whole = [];
    private RepositoryMove? _move;
    private int _width;

    /// <summary>Creates the dialog.</summary>
    /// <param name="move">The move.</param>
    internal MoveView(RepositoryMove move)
    {
        ArgumentNullException.ThrowIfNull(move);

        HotKeySpecifier = Plain.NoHotKey;
        Title = Safe.Text(Moves.Title(move));
        Width = Dim.Percent(90);
        Height = Dim.Percent(80);
        Key = move.Key;

        _copy = Choice(CopyName, () => Copying?.Invoke(this, EventArgs.Empty));
        _startThere = Choice(Moves.StartThere, () => StartingThere?.Invoke(this, EventArgs.Empty));
        _cancel = Choice(Moves.Cancel, () => Cancelling?.Invoke(this, EventArgs.Empty));

        var close = Choice(CloseName, () => Closing?.Invoke(this, EventArgs.Empty));
        var buttons = new ButtonRows(this, _copy, _startThere, _cancel, close);
        var list = Lists.Filling();

        list.Height = Dim.Fill(Dim.Func(_ => buttons.Height + 1));
        list.SetSource(_lines);
        list.ViewportChanged += (_, _) => Wrap(list.Viewport.Width);

        // Whether the folder may be moved is the one thing to see first, so its line has a colour as well as its words.
        Lists.Tint(list, row => row != 0 ? null : Ended || (_move is { } now && Moves.CanMove(now)) ? Colours.Good : Colours.Warn);

        Add(list, _copy, _startThere, _cancel, close);
        Follow(move);
    }

    /// <summary>Raised when the person asks for the command on the clipboard.</summary>
    internal event EventHandler? Copying;

    /// <summary>Raised when the person starts the move in the projects it has not started in.</summary>
    internal event EventHandler? StartingThere;

    /// <summary>Raised when the person cancels the move.</summary>
    internal event EventHandler? Cancelling;

    /// <summary>Raised when the person is done reading.</summary>
    internal event EventHandler? Closing;

    /// <summary>Which move it shows (<see cref="RepositoryMove.Key"/>).</summary>
    internal string Key { get; }

    /// <summary>The move as it last stood.</summary>
    internal RepositoryMove? Shows => _move;

    /// <summary>Whether the move has ended, so there is nothing left to do here.</summary>
    internal bool Ended { get; private set; }

    /// <summary>Every line this dialog shows.</summary>
    internal IReadOnlyList<string> Shown => _lines;

    private bool CanCopy => !Ended && _move is { } move && Moves.CanMove(move);

    private bool CanStartThere => !Ended && _move is { Wait: MoveWait.NotEverywhere };

    /// <summary>Shows the move as it stands now.</summary>
    /// <param name="move">The move.</param>
    internal void Follow(RepositoryMove move)
    {
        _move = move;
        Say(Lines(move, TimeZoneInfo.Local));
    }

    /// <summary>Says that the move has ended.</summary>
    /// <param name="said">How.</param>
    internal void End(string said)
    {
        Ended = true;
        Say(["  " + said]);
    }

    private void Say(IReadOnlyList<string> lines)
    {
        IReadOnlyList<string> safe = [.. lines.Select(line => Safe.Text(line))];

        _copy.Visible = CanCopy;
        _startThere.Visible = CanStartThere;
        _cancel.Visible = !Ended;

        // Unchanged lines are left alone, so a read every few seconds never moves what the person is reading.
        if (!safe.SequenceEqual(_whole, StringComparer.Ordinal))
        {
            _whole = safe;
            Wrap(_width, again: true);
        }

        SetNeedsLayout();
    }

    private void Wrap(int width, bool again = false)
    {
        if (width == _width && !again)
        {
            return;
        }

        _width = width;
        _lines.Clear();

        foreach (var line in RunnerHelpView.Wrapped(_whole, width))
        {
            _lines.Add(line);
        }
    }

    private static PlainButton Choice(string name, Action pressed)
    {
        // No default: Enter on the lines is not a press.
        var button = new PlainButton { Title = CommandTables.Of<MoveView>().Label(name), IsDefault = false };

        button.Accepting += (_, args) =>
        {
            args.Handled = true;
            pressed();
        };

        return button;
    }

    /// <summary>The lines for a move that stands.</summary>
    /// <param name="move">The move.</param>
    /// <param name="zone">Where a time is said.</param>
    /// <returns>The lines.</returns>
    internal static IReadOnlyList<string> Lines(RepositoryMove move, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(move);

        var (strong, then) = Moves.Why(move);
        var lines = new List<string> { "  " + Moves.Head(move).ToUpperInvariant(), "  " + $"{strong} {then}".Trim() };

        if (Moves.Since(move, zone) is { Length: > 0 } since)
        {
            lines.Add("  " + since);
        }

        lines.Add(string.Empty);

        foreach (var (step, number) in Moves.Steps(move, zone).Select((step, at) => (step, at + 1)))
        {
            lines.Add($"  {number}. {step.Title} — {step.Chip}");
            lines.Add("     " + step.Text);

            if (step.Command is { } command)
            {
                lines.Add(string.Empty);
                lines.Add("       " + command);
                lines.Add(string.Empty);
                lines.Add("     " + step.After);
            }
        }

        lines.Add(string.Empty);

        if (Moves.Copied(move) is { Length: > 0 } copied)
        {
            lines.Add("  " + copied);
        }

        lines.Add("  " + Moves.Cancelling(move));
        lines.Add("  " + Moves.Stays(move));

        return lines;
    }

    /// <inheritdoc/>
    static CommandManager<MoveView> IKeyTable<MoveView>.BuildTable() => new(
        [new(KeyContext.MoveDialog, [])],
        [
            new(KeyContext.MoveDialog, 'c', CopyName, KeyCommand.Doing<MoveView>(view => view.Copying?.Invoke(view, EventArgs.Empty)), view => view.CanCopy),
            new(KeyContext.MoveDialog, 's', Moves.StartThere, KeyCommand.Doing<MoveView>(view => view.StartingThere?.Invoke(view, EventArgs.Empty)), view => view.CanStartThere),
            new(KeyContext.MoveDialog, 'x', Moves.Cancel, KeyCommand.Doing<MoveView>(view => view.Cancelling?.Invoke(view, EventArgs.Empty)), view => !view.Ended),
            new(KeyContext.MoveDialog, default, CloseName, KeyCommand.Doing<MoveView>(view => view.Closing?.Invoke(view, EventArgs.Empty)), KeyCommand.Always, Chord: global::Terminal.Gui.Input.Key.Esc),
        ],
        [
            .. ReservedKey.Pressing(KeyContext.MoveDialog),
            .. ReservedKey.Moving(KeyContext.MoveDialog),
            .. ReservedKey.TakenBy(KeyContext.MoveDialog, () => Lists.Filling(), "the lines"),
        ]);
}
