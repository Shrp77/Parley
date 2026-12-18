using System.Collections.ObjectModel;
using Parley.Client.Views;
using Terminal.Gui.App;
using Terminal.Gui.ViewBase;

namespace Parley.Terminal;

/// <summary>
/// What to do when Claude cannot take turns on a machine, read-only (feature 049): the terminal's Sign in again.
/// </summary>
/// <remarks>
/// <para>
/// <b>The console's dialog, in lines</b>: for each machine and reason, why, who waits and for how much, what Claude said, and
/// the steps, the command on a line of its own so it can be selected and copied. The words are the shared ones
/// (<see cref="RunnerHolds"/>), so both surfaces say the same.
/// </para>
/// <para>
/// <b>Nothing to press.</b> The node starts the work again by itself once Claude answers; Parley never sees the sign-in.
/// Every line is passed through <see cref="Safe.Text"/>, as all text from elsewhere is: the runner's message is somebody
/// else's words.
/// </para>
/// </remarks>
internal sealed class RunnerHelpView : TableDialog<RunnerHelpView>, IKeyTable<RunnerHelpView>
{
    /// <summary>What the command that opens it is called.</summary>
    internal const string Heading = "Sign in again";

    private readonly ObservableCollection<string> _lines = [];

    internal RunnerHelpView(string title, IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        HotKeySpecifier = Plain.NoHotKey;
        Title = Safe.Text(title);
        Width = Dim.Percent(90);
        Height = Dim.Percent(80);

        foreach (var line in lines)
        {
            _lines.Add(Safe.Text(line));
        }

        var list = Lists.Filling();

        list.SetSource(_lines);

        Add(list);
    }

    /// <summary>Every line this dialog shows.</summary>
    internal IReadOnlyList<string> Shown => _lines;

    /// <summary>The lines for every machine and reason, one block each.</summary>
    /// <param name="holds">The banners.</param>
    /// <param name="zone">Where a time is said.</param>
    /// <returns>The lines.</returns>
    internal static IReadOnlyList<string> Lines(IReadOnlyList<RunnerHold> holds, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(holds);
        ArgumentNullException.ThrowIfNull(zone);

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
                lines.Add(RunnerHolds.DialogTitle(hold));
            }

            lines.Add("  " + RunnerHolds.Why(hold));
            lines.Add("  Waiting:");
            lines.AddRange(hold.Agents.Select(agent => $"    {agent.Role}: {RunnerHolds.Owes(agent)}"));

            if (hold.Since is { } since)
            {
                lines.Add($"  Since {RunnerHolds.At(since, zone)}.");
            }

            if (hold.Message.Length > 0)
            {
                lines.Add("  Claude said: " + hold.Message);
            }

            var (steps, command) = RunnerHolds.Steps(hold, zone);

            for (var i = 0; i < steps.Count; i++)
            {
                lines.Add($"  {i + 1}. {steps[i]}");

                if (i == 0 && command is { } run)
                {
                    lines.Add("       " + run);
                }
            }
        }

        if (lines.Count == 0)
        {
            lines.Add("Claude can take turns on every machine this project's agents run on.");
        }

        return lines;
    }

    /// <inheritdoc/>
    /// <remarks>No command of its own: read-only. Escape leaves through the toolkit; the lines take their own keys first.</remarks>
    static CommandManager<RunnerHelpView> IKeyTable<RunnerHelpView>.BuildTable() => new(
        [new(KeyContext.RunnerHelpDialog, [])],
        [],
        [
            .. ReservedKey.Moving(KeyContext.RunnerHelpDialog),
            .. ReservedKey.TakenBy(KeyContext.RunnerHelpDialog, () => Lists.Filling(), "the lines"),
        ]);

    /// <summary>Shows what to do.</summary>
    /// <param name="app">The application.</param>
    /// <param name="holds">The banners.</param>
    /// <returns>The dialog and its session.</returns>
    internal static (RunnerHelpView View, SessionToken? Token) Open(IApplication app, IReadOnlyList<RunnerHold> holds)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(holds);

        var view = new RunnerHelpView(
            holds.Count == 1 ? RunnerHolds.DialogTitle(holds[0]) : "What to do so Claude can work",
            Lines(holds, TimeZoneInfo.Local));

        return (view, Prompting.Open(app, view));
    }
}
