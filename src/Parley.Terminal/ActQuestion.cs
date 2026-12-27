using System.Collections.ObjectModel;
using System.Globalization;
using Parley.Client.Views;
using Parley.Core;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Parley.Terminal;

/// <summary>Whether to stop or restart agents: who they are, what happens to each, and whether those at work finish first (SPEC.md §14).</summary>
/// <remarks>
/// <para>
/// <b>A dialog of its own and not a <see cref="ChoiceDialog"/></b>, because it holds a switch: Alt+f takes the tick off, and the words under
/// it and the last choice then say what that costs. The switch always starts ticked, and turning it puts the cursor back on the choice
/// that changes nothing, so no Enter meant for one of them takes the other.
/// </para>
/// <para>
/// <b>As many agents as fit, and how many more there are</b>: a person can tick more than a screen holds, and the choices have to stay on
/// it. What fits is asked at layout, as <see cref="TickDialog"/> asks, so a window made smaller names fewer.
/// </para>
/// </remarks>
internal sealed class ActQuestion : TableDialog<ActQuestion>, IKeyTable<ActQuestion>
{
    /// <summary>The choice that changes nothing.</summary>
    internal const string NotNow = Adding.NotNow;

    private const string CancelName = "Cancel";

    /// <summary>What the dialog keeps of its own rows and columns: a frame and its shadow.</summary>
    private const int Edges = 3;

    private const int MostReasons = 3;

    private const string Indent = "    ";

    private readonly ActPlan _plan;
    private readonly IReadOnlyList<string> _notes;
    private readonly bool _cutOff;
    private readonly Plain _said;
    private readonly ListView _choices;
    private bool _finish = true;
    private (int Across, int Room, bool Finish) _drawnFor;
    private IReadOnlyList<string> _lines = [];

    /// <summary>Asks about a plan.</summary>
    /// <param name="plan">Whom the act reaches, and whom it does not.</param>
    /// <param name="notes">What could not be read, a sentence each.</param>
    /// <param name="cutOff">Whether the person already chose to cut off those at work, so there is no switch.</param>
    internal ActQuestion(ActPlan plan, IReadOnlyList<string> notes, bool cutOff = false)
    {
        HotKeySpecifier = Plain.NoHotKey;
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(notes);

        _plan = plan;
        _notes = notes;
        _cutOff = cutOff;

        Title = Safe.Text(TitleOf(plan));
        Width = Dim.Percent(75);
        Height = Dim.Func(view => Drawn(view).Count + 2 + Edges, this);

        _said = new Plain { X = 1, Y = 0, Width = Dim.Fill(1), Height = Dim.Func(view => Drawn(view).Count, this) };

        _choices = new ListView
        {
            HotKeySpecifier = Plain.NoHotKey,
            X = 1,
            Y = Pos.Bottom(_said),
            Width = Dim.Fill(1),
            Height = Dim.Fill(),
        };

        _choices.Accepting += (_, args) =>
        {
            args.Handled = true;
            Done?.Invoke(this, _choices.SelectedItem == 1 ? Now : null);
        };

        Offer();
        Add(_said, _choices);
    }

    /// <summary>Raised when the person has chosen: whether those at work are cut off, or null when nothing is to be done.</summary>
    internal event EventHandler<bool?>? Done;

    /// <summary>What the dialog asking about a plan is called.</summary>
    /// <param name="plan">The plan.</param>
    /// <returns><c>Stop 4 agents</c>.</returns>
    internal static string TitleOf(ActPlan plan) => plan.Title.TrimEnd('?');

    /// <summary>The choices, so a test can pick one.</summary>
    internal ListView Choices => _choices;

    /// <summary>What it says, as it is drawn.</summary>
    internal string Described => string.Join('\n', Drawn(this));

    private bool Offered => !_cutOff && _plan.Working.Count > 0;

    private bool Now => _cutOff || (Offered && !_finish);

    /// <summary>What the second choice is called.</summary>
    private string Go => (_plan.Who.Count == 1 ? $"{_plan.Act} it{(Now ? " now" : string.Empty)}" : _plan.Button(Now))
        + (Offered && _finish ? _plan.Who.Count == 1 ? " when it finishes" : " when they finish" : string.Empty);

    /// <summary>Turns the switch.</summary>
    internal void Turn()
    {
        _finish = !_finish;
        Offer();
        SetNeedsLayout();
    }

    private void Offer()
    {
        _choices.SetSource(new ObservableCollection<string>([NotNow, Go]));
        _choices.SelectedItem = 0;
    }

    private IReadOnlyList<string> Drawn(View? view)
    {
        var screen = App?.Screen ?? view?.App?.Screen;
        var across = Math.Max(20, ((screen is { Width: > 0 } wide ? wide.Width : 100) * 75 / 100) - Edges - 2);
        var room = Math.Max(6, (screen is { Height: > 0 } tall ? tall.Height : 40) - Edges - 2);

        if (_drawnFor != (across, room, _finish) || _lines.Count == 0)
        {
            _drawnFor = (across, room, _finish);
            _lines = Lines(across, room);
            _said.Text = string.Join('\n', _lines);
        }

        return _lines;
    }

    /// <summary>What it says, in as many rows as there are.</summary>
    /// <param name="across">How many columns.</param>
    /// <param name="room">How many rows.</param>
    /// <returns>The lines, none wider than <paramref name="across"/>.</returns>
    private List<string> Lines(int across, int room)
    {
        var lead = Wrapped(Sentences(_plan.Lead("choose")), across);
        var left = Wrapped(LeftAlone(), across);
        var ends = Wrapped(Switch(), across);
        var width = _plan.Who.Max(on => Name(on).Length) + 2;
        var who = _plan.Who
            .Select(on => Wrapped([Name(on).PadRight(width) + on.Short, .. on.Also is { } also ? [$"{Name(on)} {also}."] : Array.Empty<string>()], across))
            .ToList();

        // The blank rows go before a name does.
        var fixedRows = lead.Count + left.Count + ends.Count;
        var blank = fixedRows + who.Sum(one => one.Count) + 4 <= room || fixedRows + 6 <= room;
        var gaps = blank ? 2 + (left.Count > 0 ? 1 : 0) + (ends.Count > 0 ? 1 : 0) : 0;
        var rows = Math.Max(1, room - fixedRows - gaps);
        var shown = new List<string>();
        var named = 0;

        foreach (var one in who)
        {
            // The last row is kept for how many more, unless this is the last of them.
            if (shown.Count + one.Count > rows - (named < who.Count - 1 ? 1 : 0))
            {
                break;
            }

            shown.AddRange(one);
            named++;
        }

        if (named < who.Count)
        {
            shown.Add($"{(named == 0 ? string.Empty : "and ")}{(who.Count - named).ToString(CultureInfo.InvariantCulture)} {(named == 0 ? "agents" : "more")}");
        }

        List<string> gap = blank ? [string.Empty] : [];

        return
        [
            .. lead,
            .. gap,
            .. shown,
            .. left.Count > 0 ? [.. gap, .. left] : Array.Empty<string>(),
            .. ends.Count > 0 ? [.. gap, .. ends] : Array.Empty<string>(),
            .. gap,
        ];
    }

    private static string Name(ActOn on) => AgentActs.Called(on.Agent, MachineName.Current);

    private IReadOnlyList<string> LeftAlone()
    {
        var why = _plan.Left.Take(MostReasons).Select(one => one.Why).ToList();

        if (_plan.Left.Count > MostReasons)
        {
            why.Add($"And {(_plan.Left.Count - MostReasons).ToString(CultureInfo.InvariantCulture)} more.");
        }

        return [.. why.Count > 0 ? ["Left alone: " + string.Join(' ', why)] : Array.Empty<string>(), .. _notes];
    }

    private IReadOnlyList<string> Switch()
    {
        if (_plan.Working.Count == 0)
        {
            return [];
        }

        IReadOnlyList<string> lost = [_plan.Cuts, _plan.Loses];

        return !Offered ? lost :
        [
            $"[{(_finish ? 'x' : ' ')}] {KeyCommand.Label(Commands, ActPlan.FinishFirst)}",
            .. (_finish ? [_plan.Waits] : lost).Select(line => Indent + line),
        ];
    }

    private static IEnumerable<string> Sentences(string text) =>
        text.Replace(". ", ".\n", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Wraps lines, keeping the indent of each, with whatever somebody else wrote made inert.</summary>
    private static List<string> Wrapped(IEnumerable<string> lines, int across) =>
    [
        .. lines.SelectMany(line =>
        {
            var indent = line.StartsWith(Indent, StringComparison.Ordinal) ? Indent : string.Empty;

            return TranscriptRegion.Wrap(Safe.Text(line[indent.Length..]), across - indent.Length).Select(piece => indent + piece);
        }),
    ];

    /// <inheritdoc/>
    /// <remarks>Escape declines, as everywhere; the list takes its own keys first, and Enter on it is the choice.</remarks>
    static CommandManager<ActQuestion> IKeyTable<ActQuestion>.BuildTable() => new(
        [new(KeyContext.ActDialog, [])],
        Commands,
        [
            new(KeyContext.ActDialog, Key.Enter, "choose the row"),
            .. ReservedKey.Moving(KeyContext.ActDialog),
            .. ReservedKey.TakenBy(KeyContext.ActDialog, () => new ListView { HotKeySpecifier = Plain.NoHotKey, KeystrokeNavigator = null }, "the choices"),
        ]);

    private static IReadOnlyList<KeyCommand<ActQuestion>> Commands =>
    [
        new(KeyContext.ActDialog, default, CancelName, KeyCommand.Doing<ActQuestion>(dialog => dialog.Done?.Invoke(dialog, null)), KeyCommand.Always, Chord: Key.Esc),
        new(KeyContext.ActDialog, 'f', ActPlan.FinishFirst, KeyCommand.Doing<ActQuestion>(dialog => dialog.Turn()), dialog => dialog.Offered),
    ];
}
