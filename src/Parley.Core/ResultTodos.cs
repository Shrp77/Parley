using System.Globalization;

namespace Parley.Core;

/// <summary>What a Result may hand the person to do, and how such an exchange is known (SPEC.md §5.3).</summary>
/// <remarks>
/// <para>
/// <b>A to-do is an ordinary exchange</b>, from the agent whose Result handed it over to the person, owed by the person.
/// What marks it is its group, <c>todo-&lt;N&gt;</c>, N the exchange the Result closed. The broker writes the group and no
/// agent operation can set one, so nothing about a to-do is ever read out of a payload (§13). A Request to a role's group
/// is sixteen hexadecimal digits, so it can never start <c>todo-</c>.
/// </para>
/// <para>
/// <b>The bounds are the broker's</b>, not the schema's: each to-do is a Request and keeps the message cap and the
/// distinctness index in storage, while the count and the line's length are held here, because a rule needing a table
/// rebuild was not worth the migration another feature had reserved.
/// </para>
/// </remarks>
public static class ResultTodos
{
    /// <summary>The most to-dos one Result may carry.</summary>
    /// <remarks>A list a person reads at a glance, and far past the cases that asked for this.</remarks>
    public const int Most = 10;

    /// <summary>The longest line, in UTF-16 units as rule 8.4 counts.</summary>
    /// <remarks>The bound already set for the other line an agent writes for the person to read, a background task's description.</remarks>
    public const int LongestLine = 300;

    /// <summary>The most steps held under one exchange, over every Result that ordered some behind it.</summary>
    /// <remarks>
    /// One Result holds at most nine. More gather only when an agent keeps ordering new steps behind a first one that is open
    /// already, and every write that ends an exchange reads what it holds, so there is a bound.
    /// </remarks>
    public const int MostHeld = 20;

    /// <summary>Why a step past <see cref="MostHeld"/> is not held, as the reply names it.</summary>
    public const string TooManyHeld = "too_many_held";

    /// <summary>What a Result is refused with when it says its to-dos come in order and there are not two of them.</summary>
    public const string OrderNeedsTwo =
        "todos_in_order needs at least two different to-dos: the first is handed over, and each of the others when the one before it is done.";

    /// <summary>How an agent hands over later the steps that still come after others, as every text that says so ends (SPEC.md §5.3).</summary>
    /// <remarks>
    /// A Result closes its exchange, so an agent often owes none when the last step before these is done. A Request to the person
    /// is always open to it, and carries no order, so those go one at a time.
    /// </remarks>
    public const string RestInOrder =
        "in todos of a parley_result you owe then (todos_in_order if two or more); owing none, by parley_request to the person, " +
        "one at a time, each when the one before it is done.";

    /// <summary>What every to-do's group starts with.</summary>
    /// <remarks>
    /// A prefix a role's group can never have, since that is sixteen hexadecimal digits, so the store can tell the two
    /// apart in a query and every reader can ask <see cref="RequestGroups.IsRole"/> rather than guess.
    /// </remarks>
    public const string GroupPrefix = "todo-";

    /// <summary>The word every surface marks a to-do with, in a list of what waits on the person.</summary>
    /// <remarks>
    /// One word in one place, so the web Inbox, the terminal Inbox, the room and its pickers mark a to-do the same way and
    /// a person learns it once (FR-007).
    /// </remarks>
    public const string Tag = "to do";

    /// <summary>What a person pressing Mark done says, under their own name.</summary>
    /// <remarks>
    /// Fixed and short because it goes out in the person's voice without their typing it: every surface shows these exact
    /// words beside the button, so nothing is said for them that they did not see first.
    /// </remarks>
    public const string DoneWords = "Done.";

    /// <summary>What every Mark done says beside the words it sends, before the person presses it.</summary>
    /// <remarks>
    /// The last to-do in a conversation marked done, when the person owes and is owed nothing else there, is their yes to a
    /// vote to close it that is waiting on them
    /// (SPEC.md §5.0, owner 2026-12-01), so pressing it can close the conversation. One sentence, so the surfaces say the same.
    /// </remarks>
    public const string AgreesToClose =
        "If it is the last thing you owe or are owed in its conversation and a vote to close the conversation is waiting on you, it also votes yes.";

    /// <summary><see cref="AgreesToClose"/> said short enough for a few rows of a narrow terminal, the vote first.</summary>
    /// <remarks>
    /// The terminal Inbox's hint has a few rows under its list, beside both keys that end a to-do, and the vote is the part
    /// a person must not miss. Mark done and Close both cast it (SPEC.md §5.0, exchange #251).
    /// </remarks>
    public const string AgreesToCloseShort =
        "Ending the last thing you owe or are owed here, done or closed, also votes yes to a vote to close that waits on you.";

    /// <summary>The group of the to-dos one Result handed over.</summary>
    /// <param name="resultExchange">The exchange the Result closed.</param>
    /// <returns>The group.</returns>
    public static string GroupFor(long resultExchange) =>
        GroupPrefix + resultExchange.ToString(CultureInfo.InvariantCulture);

    /// <summary>Whether a group is a to-do's.</summary>
    /// <param name="group">An exchange's group, or null.</param>
    /// <returns>True for a to-do.</returns>
    public static bool IsTodo(string? group) => RaisedBy(group) is not null;

    /// <summary>The exchange whose Result handed a to-do over.</summary>
    /// <param name="group">An exchange's group, or null.</param>
    /// <returns>The exchange, or null when the group is not a to-do's.</returns>
    public static long? RaisedBy(string? group) =>
        group is not null
        && group.Length > GroupPrefix.Length
        && group.StartsWith(GroupPrefix, StringComparison.Ordinal)
        && long.TryParse(group.AsSpan(GroupPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id)
        && id > 0
            ? id
            : null;

    /// <summary>Checks what a Result would hand over, and gives the lines to open.</summary>
    /// <param name="todos">The lines as given, or null for none.</param>
    /// <param name="lines">Each line trimmed, repeats once, in the order given; empty when there is a problem.</param>
    /// <param name="problem">What is wrong, in a sentence naming the line, or null.</param>
    /// <param name="inOrder">Whether each waits for the one before it, so what is said of too many never puts two to the person at once.</param>
    /// <returns>True when every line may be opened.</returns>
    /// <remarks>
    /// Checked before anything is stored, so a bad line refuses the whole Result and the agent can send it again put right.
    /// One pass with a set, stopping at the first distinct line past <see cref="Most"/>: the wire carries any number of
    /// lines, and reading them must not cost the broker the square of how many there are.
    /// </remarks>
    public static bool TryRead(IReadOnlyList<string>? todos, out IReadOnlyList<string> lines, out string? problem, bool inOrder = false)
    {
        lines = [];
        problem = null;

        if (todos is null || todos.Count == 0)
        {
            return true;
        }

        var kept = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (var at = 0; at < todos.Count; at++)
        {
            var line = (todos[at] ?? string.Empty).Trim();
            var which = string.Create(CultureInfo.InvariantCulture, $"To-do {at + 1}");

            if (line.Length == 0)
            {
                problem = $"{which} is empty. Each to-do is one line saying what the person must do.";
                return false;
            }

            if (line.Length > LongestLine)
            {
                problem = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{which} is {line.Length} characters; a to-do is at most {LongestLine}. Say the act in a few words and put the detail in the Result's text.");
                return false;
            }

            if (!OwnershipStatement.IsValid(line, out _))
            {
                problem = $"{which} holds a line break or a character that is not printable text. A to-do is one line, drawn as exactly what it says.";
                return false;
            }

            if (seen.Add(line))
            {
                kept.Add(line);
            }

            // Stops at the first line past the cap: any number may arrive on the wire, and the answer is already no.
            if (kept.Count > Most)
            {
                var more = string.Create(CultureInfo.InvariantCulture, $"A Result hands the person at most {Most} to-dos; this one has more. ");

                problem = more + (inOrder
                    ? string.Create(
                        CultureInfo.InvariantCulture,
                        $"Send the first {Most} in order, and say in text what comes after them. Hand over the rest only when the last of those is done: {RestInOrder}")
                    : "Send the rest as a parley_request to the person.");
                return false;
            }
        }

        lines = kept;
        return true;
    }
}
