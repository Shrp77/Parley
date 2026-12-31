using System.Globalization;
using Parley.Client.Finding;
using Parley.Client.Rendering;
using Parley.Core;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Parley.Terminal;

/// <summary>What the window asks its surface to look for.</summary>
/// <param name="Typed">The words or the number.</param>
/// <param name="AsWords">Whether a number is looked for in the messages.</param>
/// <param name="Older">Where to go on in each project whose older messages were not read, or null to begin.</param>
internal sealed record FindAsked(string Typed, bool AsWords = false, IReadOnlyDictionary<string, long>? Older = null);

/// <summary>Where a line leads.</summary>
/// <param name="Project">The project.</param>
/// <param name="Conversation">The conversation, or null for an agent.</param>
/// <param name="Message">The message to arrive at, or 0 for the conversation's end.</param>
/// <param name="Agent">The agent, or null for a conversation.</param>
internal sealed record FindTarget(string Project, string? Conversation, long Message, AgentName? Agent);

/// <summary><i>Find in all projects</i>: one line to type in and one list, over every project of this machine (feature 084).</summary>
/// <remarks>
/// <para>
/// <b>The terminal's half of the console's search</b>, from the same reader, the same order and the same sentences
/// (<see cref="FindReading"/>, <see cref="FindResult"/>, <see cref="FindWords"/>). It looks when Enter is pressed and not while typing.
/// </para>
/// <para>
/// What is said of a search stands above the lines it found, as lines of the same list that the cursor passes over, so an
/// answer that comes in is drawn in one step. Every line is passed through <see cref="Safe.Text"/>.
/// </para>
/// </remarks>
internal sealed class FindWindow : TableDialog<FindWindow>, IKeyTable<FindWindow>
{
    /// <summary>The key that looks for a number in the messages, with Alt.</summary>
    private const char MessagesKey = 'm';

    /// <summary>The key that asks again, with Alt.</summary>
    private const char AgainKey = 'a';

    /// <summary>The key that goes on with older messages, with Alt.</summary>
    private const char FurtherKey = 'o';

    private const string MessagesTitle = "Look for the number in the messages";
    private const string AgainTitle = "Ask again";
    private const string FurtherTitle = "Look further back";
    /// <summary>What fits in the list when the terminal is 80 columns wide.</summary>
    private const int LineWidth = 66;

    private const string Looking = "Looking…";
    private const string Keys = "Enter looks, and opens the line the cursor is on. Tab goes to the list. Escape closes.";

    private readonly TextField _field = new() { HotKeySpecifier = Plain.NoHotKey, X = 17, Y = 0, Width = Dim.Fill(1) };
    private readonly GuardedList _list = Lists.Filling();
    private IReadOnlyList<FindTarget?> _targets = [];
    private FindAsked? _asked;

    internal FindWindow()
    {
        HotKeySpecifier = Plain.NoHotKey;
        Title = FindWords.Title;
        Width = Dim.Percent(90);
        Height = Dim.Percent(80);

        var label = new Plain { Text = FindWords.Hint + ":", X = 0, Y = 0, Width = 17 };
        var keys = new Plain { Text = Keys, X = 0, Y = Pos.AnchorEnd(2), Width = Dim.Fill(), Height = 2 };

        keys.TextFormatter.WordWrap = true;
        _list.Y = 2;
        _list.Height = Dim.Fill(2);
        _list.Skip = row => row >= _targets.Count || _targets[row] is null;
        _list.Accepting += (_, args) =>
        {
            args.Handled = true;
            Open();
        };
        _field.Accepting += (_, args) =>
        {
            args.Handled = true;
            Enter();
        };

        Add(label, _field, _list, keys);
        var help = Wrapped(FindWords.Help).ToList();
        Draw(help, [.. help.Select(_ => (FindTarget?)null)]);
    }

    /// <summary>Raised with what to look for.</summary>
    internal event EventHandler<FindAsked>? Asking;

    /// <summary>Raised with the line that was opened.</summary>
    internal event EventHandler<FindTarget>? Chosen;

    /// <summary>Raised when the person leaves.</summary>
    internal event EventHandler? Closing;

    /// <summary>What was found, or null before that.</summary>
    internal FindResult? Found { get; private set; }

    /// <summary>Every line the list shows.</summary>
    internal IReadOnlyList<string> Shown { get; private set; } = [];

    /// <summary>Where the line under the cursor leads, or null when it leads nowhere.</summary>
    internal FindTarget? Selected => _list.SelectedItem is int at && at >= 0 && at < _targets.Count ? _targets[at] : null;

    /// <summary>What is typed.</summary>
    internal string Typed => _field.Text;

    /// <summary>Draws what was found so far.</summary>
    /// <param name="asked">What it answers. An answer to what is no longer looked for is dropped.</param>
    /// <param name="result">What was found.</param>
    internal void Show(FindAsked asked, FindResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (!ReferenceEquals(asked, _asked))
        {
            return;
        }

        var lines = Lines(result);

        Found = result;
        Draw([.. lines.Select(line => line.Text)], [.. lines.Select(line => line.Target)]);
    }

    /// <summary>Lets what was asked be asked again, after a search that ended in an error the surface says itself.</summary>
    /// <param name="asked">What was asked. Another search begun since is left alone.</param>
    internal void Failed(FindAsked asked)
    {
        if (ReferenceEquals(asked, _asked))
        {
            _asked = null;
            Found = null;
            Draw([], []);
        }
    }

    /// <summary>The lines for a result: what is said of it, then three for each thing found.</summary>
    /// <param name="result">The result.</param>
    /// <returns>Each line, made inert, and where it leads, or null where it leads nowhere.</returns>
    internal static IReadOnlyList<(string Text, FindTarget? Target)> Lines(FindResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var lines = new List<(string, FindTarget?)>();

        void Say(string? text)
        {
            if (!string.IsNullOrEmpty(text))
            {
                lines.Add((Safe.Text(text), null));
            }
        }

        // The list cuts a long line off at its edge, so what must be read to its end stands on as many lines as it needs.
        void Tell(string? text) => lines.AddRange(Wrapped(text).Select(line => (line, (FindTarget?)null)));

        void Group(string? heading, IEnumerable<(string Head, string About, string Words, FindTarget Target)> found)
        {
            var first = true;

            foreach (var (head, about, words, target) in found)
            {
                if (first && lines.Count > 0)
                {
                    lines.Add((string.Empty, null));
                }

                if (first)
                {
                    Say(heading);
                }

                first = false;
                lines.Add((Safe.Text("  " + head), target));
                Say("      " + about);
                Say(words.Length > 0 ? "      " + words : null);
            }
        }

        Say(FindWords.Heading(result));

        if (FindWords.None(result) is { } none)
        {
            Tell(none.Title);

            foreach (var line in none.Lines)
            {
                Tell(line);
            }
        }

        if (FindWords.Missing(result) is { } missing)
        {
            Tell($"! {missing.Title}.");
            Tell(missing.Detail);
            Say(Named(AgainTitle));
        }

        Say(FindWords.Asking(result) is { } asking ? asking + "…" : null);

        if (FindWords.Further(result) is not null)
        {
            Say("Messages were looked through this far:");

            foreach (var (project, reach) in FindWords.Reach(result))
            {
                Say($"  {project}: {reach}");
            }

            Say(Named(FurtherTitle));
        }

        Tell(FindWords.NotThere(result));
        Tell(FindWords.More(result));
        Say(FindWords.InMessages(result.Query) is null ? null : Named(MessagesTitle));

        Group("Conversations, by name", result.Conversations.Select(one => (
            one.Found.Id + State(one.Found.WaitsOnPerson ? FindWords.WaitingOnYou : one.Found.HasOpenExchange ? "Open" : "Closed", one.Found.Archived),
            string.Join(", ", new[] { one.Project, FindWords.Who(one.Found), LocalTime.DayTime(one.Found.AtUtc) }.Where(part => part.Length > 0)),
            string.Empty,
            new FindTarget(one.Project, one.Found.Id, 0, null))));

        Group("Agents, by name", result.Agents.Select(one => (one.Agent.Value, one.Project, string.Empty, new FindTarget(one.Project, null, 0, one.Agent))));

        Group(result.Query.ByNumber ? null : FindWords.Messages(result), result.Hits.Select(hit => (
            string.Create(CultureInfo.InvariantCulture, $"{hit.Project}#{hit.Line.ExchangeId}")
                + State(hit.Line.WaitsOnPerson ? FindWords.WaitingOnYou : hit.Standing.Word, hit.Line.Archived) + hit.Line.ConversationId,
            $"{FindWords.Who(hit.Line)}, {LocalTime.DayTime(hit.Line.AtUtc)}",
            FindWords.Near(hit.Line.Snippet, result.Query.Words),
            new FindTarget(hit.Project, hit.Line.ConversationId, hit.Line.MessageId, null))));

        return lines;
    }

    private static string State(string words, bool archived) => $"  [{words}{(archived ? ", archived" : string.Empty)}]  ";

    /// <summary>A text on as many lines as it needs, none wider than the list in the narrowest usual terminal.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The lines, made inert.</returns>
    private static IEnumerable<string> Wrapped(string? text)
    {
        var line = string.Empty;

        foreach (var word in Safe.Text(text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > LineWidth)
            {
                yield return line;
                line = string.Empty;
            }

            line = line.Length == 0 ? word : $"{line} {word}";
        }

        if (line.Length > 0)
        {
            yield return line;
        }
    }

    private static string Named(string title) => KeyCommand.Label(Commands, title);

    /// <summary>Enter in the line: looks for what is typed; pressed again, opens the only match or goes to the list.</summary>
    private void Enter()
    {
        var typed = _field.Text.Trim();

        if (typed.Length == 0)
        {
            return;
        }

        if (_asked is not { } asked || !string.Equals(asked.Typed, typed, StringComparison.Ordinal))
        {
            Ask(new FindAsked(typed));
        }
        else if (Found is not { } result)
        {
            // Still looking for just this: asking again would begin anew.
            return;
        }
        else if (result.OneMarked)
        {
            Open();
        }
        else if (Selected is not null)
        {
            _list.SetFocus();
        }
    }

    private void Ask(FindAsked asked)
    {
        _asked = asked;
        Found = null;
        Draw([Looking], [null]);
        Asking?.Invoke(this, asked);
    }

    private void Open()
    {
        if (Selected is { } target)
        {
            Chosen?.Invoke(this, target);
        }
    }

    // The cursor stays on what it was on when an answer that came later puts lines before it.
    private void Draw(IReadOnlyList<string> lines, IReadOnlyList<FindTarget?> targets) => _list.Replace(
        lines,
        () =>
        {
            var was = Selected;
            var at = was is null ? -1 : targets.ToList().IndexOf(was);
            at = at < 0 ? targets.ToList().FindIndex(target => target is not null) : at;

            return at < 0 ? null : at;
        },
        () => (_targets, Shown) = (targets, lines),
        static () => true);

    private static readonly IReadOnlyList<KeyCommand<FindWindow>> Commands =
    [
        new(KeyContext.FindDialog, default, Prompting.Cancel, KeyCommand.Doing<FindWindow>(dialog => dialog.Closing?.Invoke(dialog, EventArgs.Empty)), KeyCommand.Always, Chord: Key.Esc),
        new(
            KeyContext.FindDialog,
            MessagesKey,
            MessagesTitle,
            KeyCommand.Doing<FindWindow>(dialog =>
            {
                if (dialog.Found is { } result && FindWords.InMessages(result.Query) is not null)
                {
                    var number = result.Query.Numbers[0].Exchange.ToString(CultureInfo.InvariantCulture);
                    dialog._field.Text = number;
                    dialog.Ask(new FindAsked(number, AsWords: true));
                }
            }),
            dialog => dialog.Found is { } result && FindWords.InMessages(result.Query) is not null),
        new(
            KeyContext.FindDialog,
            AgainKey,
            AgainTitle,
            KeyCommand.Doing<FindWindow>(dialog =>
            {
                if (dialog._asked is { } asked)
                {
                    dialog.Ask(asked with { });
                }
            }),
            dialog => dialog.Found is { } result && FindWords.Missing(result) is not null),
        new(
            KeyContext.FindDialog,
            FurtherKey,
            FurtherTitle,
            KeyCommand.Doing<FindWindow>(dialog =>
            {
                if (dialog is { Found: { } result, _asked: { } asked })
                {
                    dialog.Ask(asked with { Older = result.Unread.ToDictionary(one => one.Project, one => one.Page.NextBefore, StringComparer.Ordinal) });
                }
            }),
            dialog => dialog.Found is { Unread.Count: > 0 }),
    ];

    /// <inheritdoc/>
    static CommandManager<FindWindow> IKeyTable<FindWindow>.BuildTable() => new(
        [new(KeyContext.FindDialog, [])],
        Commands,
        [
            new(KeyContext.FindDialog, Key.Enter, "look for what is typed, or open the line"),
            .. ReservedKey.Moving(KeyContext.FindDialog),
            .. ReservedKey.TakenBy(KeyContext.FindDialog, () => new TextField { HotKeySpecifier = Plain.NoHotKey }, "the line"),
            .. ReservedKey.TakenBy(KeyContext.FindDialog, () => Lists.Filling(), "the results"),
            .. ReservedKey.Typing(KeyContext.FindDialog, "the line"),
        ]);

    /// <summary>Shows the window.</summary>
    /// <param name="app">The application.</param>
    /// <returns>The dialog and its session.</returns>
    internal static (FindWindow View, SessionToken? Token) Open(IApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var view = new FindWindow();

        return (view, Prompting.Open(app, view));
    }
}
