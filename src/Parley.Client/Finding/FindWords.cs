using System.Globalization;
using Parley.Client.Rendering;
using Parley.Core;

namespace Parley.Client.Finding;

/// <summary>What is said of projects that did not answer.</summary>
/// <param name="Title">Which.</param>
/// <param name="Detail">What that means for what was found.</param>
/// <param name="Again">What asks them again.</param>
public sealed record FindMissing(string Title, string Detail, string Again);

/// <summary>What is said when nothing was found.</summary>
/// <param name="Title">In one line.</param>
/// <param name="Lines">What was asked, and what was not.</param>
public sealed record FindNone(string Title, IReadOnlyList<string> Lines);

/// <summary>Every sentence of <i>Find in all projects</i>, for the web console and the terminal alike (feature 084).</summary>
/// <remarks>
/// <b>A plain "no" is said only when it is true</b> (FR-008): with a project that did not answer, or messages that were not
/// looked through, the words say so. Text somebody typed or wrote is returned as it is, on one line; a surface encodes it.
/// </remarks>
public static class FindWords
{
    /// <summary>What the search is called, everywhere.</summary>
    public const string Title = "Find in all projects";

    /// <summary>What the field says when it is empty and its name stands beside it.</summary>
    public const string Hint = "Number or words";

    /// <summary>What may be typed, in one line.</summary>
    public const string Help = "A number, such as 351 or alpha#351. Or words from a message, a conversation’s name or an agent’s name.";

    /// <summary>Said when this machine has no project.</summary>
    public const string NoProjects = "There is no project yet.";

    /// <summary>The state of an exchange whose next word is the person's.</summary>
    public const string WaitingOnYou = "Waiting on you";

    /// <summary>The order of the exchanges.</summary>
    public const string Order = "Waiting on you first, then open, then newest";

    /// <summary>The heading over the exchanges, or null when there are none.</summary>
    /// <param name="result">What was found.</param>
    /// <returns><c>4 projects have an exchange #351</c>, or <c>One match</c>.</returns>
    public static string? Heading(FindResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return !result.Query.ByNumber || result.Hits.Count == 0 ? null
            : result.Hits.Count == 1 ? "One match"
            : result.Query.Numbers.Count == 1 ? $"{result.Hits.Count} projects have an exchange {Number(result.Query)}"
            : $"{result.Hits.Count} matches";
    }

    /// <summary>What is still asked, or null when every project answered.</summary>
    /// <param name="result">What was found.</param>
    /// <returns><c>Still asking beta</c>.</returns>
    public static string? Asking(FindResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return result.Waiting switch
        {
            [] => null,
            [var one] => $"Still asking {one}",
            var several => $"Still asking {several.Count} projects",
        };
    }

    /// <summary>What is said of the projects that did not answer, or null when all did.</summary>
    /// <param name="result">What was found.</param>
    /// <returns>The words.</returns>
    public static FindMissing? Missing(FindResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        switch (result.Missing)
        {
            case []:
                return result.Unlisted is { } problem
                    ? new FindMissing("Some projects could not be listed", problem, "Try again")
                    : null;
            case [{ Miss: FindMiss.NotRunning } one]:
                return new FindMissing($"{one.Project} is not running", $"So it could not be asked. {May(result, "It")}", $"Ask {one.Project} again");
            case [{ Miss: FindMiss.Older } one]:
                return new FindMissing($"{one.Project} can’t be searched yet", "Its computer has an older Parley. Update it there.", $"Ask {one.Project} again");
            case [var one]:
                return new FindMissing($"{one.Project} did not answer", May(result, "It"), $"Ask {one.Project} again");
            case var several:
                return new FindMissing(
                    $"{several.Count} projects did not answer",
                    $"{Listed([.. several.Select(one => one.Project)])}. {May(result, "They")}",
                    "Ask them again");
        }
    }

    /// <summary>Whether only a project the person named was asked, so that the others may have what this one has not.</summary>
    /// <param name="result">What was found by number.</param>
    /// <returns>True for <c>alpha#351</c>, and while one project is looked in.</returns>
    public static bool OnlyNamed(FindResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return result.Query.Within is not null || result.Query.Numbers.All(number => number.Project is not null);
    }

    /// <summary>What is said when nothing was found, or null while something was or a project is still asked.</summary>
    /// <param name="result">What was found.</param>
    /// <returns>The words.</returns>
    public static FindNone? None(FindResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.Count > 0 || result.Waiting.Count > 0 || result.Query.Empty)
        {
            return null;
        }

        if (result.Query.Problem is { } problem)
        {
            return new FindNone(problem, []);
        }

        var missing = result.Missing.Select(one => one.Project).ToList();
        var asked = result.Asked.Count - missing.Count;

        if (result.Asked.Count == 0)
        {
            // An address somebody kept or wrote, whose projects are not here.
            if (result.Older && result.Unlisted is null)
            {
                return new FindNone("There is nothing to go on with here", ["Search again from the newest."]);
            }

            return result.Unlisted is null ? new FindNone(NoProjects, []) : new FindNone("No project could be asked", []);
        }

        if (asked == 0)
        {
            return new FindNone("No project answered", ["So nothing could be looked for."]);
        }

        if (result.Query.ByNumber)
        {
            if (result.Asked is [var only] && OnlyNamed(result))
            {
                return new FindNone($"{only} has no exchange {Number(result.Query)}", [Deleted]);
            }

            if (missing.Count > 0 || result.Unlisted is not null)
            {
                IReadOnlyList<string> unasked = result.Unlisted is null ? missing : [.. missing, missing.Count > 0 ? "other projects" : "Some projects"];

                return new FindNone($"No exchange {Number(result.Query)} in {Projects(asked)}", [$"{Listed(unasked)} could not be asked, so it may be there."]);
            }

            return new FindNone($"No exchange {Number(result.Query)}", [OnlyNamed(result) ? $"{Listed(result.Asked)} were asked." : $"{All(asked)} asked.", Deleted]);
        }

        var words = $"“{result.Query.Text}”";

        if (result.Older)
        {
            return new FindNone(
                $"Nothing older found for {words}",
                result.Unread.Count > 0 ? [$"{OlderIn(result)}, so it may still be there."]

                    // Only what this page asked: a project that was missing before is not in it, and one that is missing now is named beside this.
                    : missing.Count > 0 ? []
                    : [$"All older messages in {Listed(result.Asked)} were looked through now."]);
        }

        return result.Whole
            ? new FindNone($"Nothing found for {words}", [result.Asked is [var one] ? $"All messages in {one} were looked through." : $"All messages in {Projects(asked)} were looked through."])
            : new FindNone($"Nothing found so far for {words}",
                [.. result.Unread.Count > 0 ? [$"{OlderIn(result)}, so it may still be there."] : Array.Empty<string>()]);
    }

    /// <summary>How far back each project's messages were read.</summary>
    /// <param name="result">What was found by words.</param>
    /// <param name="clock">Whose time.</param>
    /// <returns>Each project that answered, and <c>all messages</c> or <c>back to Nov 12, 2026</c>.</returns>
    public static IReadOnlyList<(string Project, string Reach)> Reach(FindResult result, PersonClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(result);

        return result.Query.ByNumber ? [] : [.. result.Answers
            .Where(answer => answer.Miss == FindMiss.None)
            .Select(answer => (answer.Project, answer.Page.ReadBackToUtc is { } back && answer.Page.NextBefore > 0
                ? $"back to {LocalTime.DayMonthYear(back, clock)}"
                : "all messages"))];
    }

    /// <summary>What goes on with older messages, or null when all were read.</summary>
    /// <param name="result">What was found.</param>
    /// <returns><c>Look further back in storefront</c>, or without the name when there are several.</returns>
    public static string? Further(FindResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return result.Unread switch
        {
            [] => null,
            [var one] => $"Look further back in {one.Project}",
            _ => "Look further back",
        };
    }

    /// <summary>What looks for a number as a word instead, or null when that says nothing.</summary>
    /// <param name="query">What was looked for.</param>
    /// <returns><c>Look for “351” in the messages</c>.</returns>
    public static string? InMessages(FindQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        return query.Numbers is [var one] ? $"Look for “{Plain(one.Exchange)}” in the messages" : null;
    }

    /// <summary>Which of several numbers no project has, or null when each was found or a project may still have it.</summary>
    /// <param name="result">What was found by number.</param>
    /// <returns><c>No exchange #9999.</c></returns>
    public static string? NotThere(FindResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.Hits.Count == 0 || result.Waiting.Count > 0 || result.Missing.Count > 0 || result.Unlisted is not null)
        {
            return null;
        }

        var gone = result.Query.Numbers
            .Where(number => !result.Hits.Any(hit => hit.Line.ExchangeId == number.Exchange && (number.Project is null || hit.Project == number.Project)))
            .Select(number => $"{number.Project}#{Plain(number.Exchange)}")
            .ToList();

        return gone.Count == 0 ? null : $"No exchange {Listed(gone, "or")}.";
    }

    /// <summary>What says that more conversations have the words than are listed, or null when none do.</summary>
    /// <param name="result">What was found by words.</param>
    /// <returns><c>3 more conversations have these words in the name. Add a word to see fewer.</c></returns>
    public static string? More(FindResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return result.Answers.Sum(answer => answer.Page.ConversationsNotShown) switch
        {
            0 => null,
            1 => "One more conversation has these words in the name. Add a word to see fewer.",
            var many => $"{many} more conversations have these words in the name. Add a word to see fewer.",
        };
    }

    /// <summary>The heading over the messages.</summary>
    /// <param name="result">What was found by words.</param>
    /// <returns>The words.</returns>
    public static string Messages(FindResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return result.Older ? "Older messages, newest first" : "Messages, newest first";
    }

    /// <summary>What a screen reader is told once, when the answers are in.</summary>
    /// <param name="result">What was found.</param>
    /// <param name="opens">Whether Enter opens the one match, as in the list under the field. On the page it does not.</param>
    /// <returns><c>4 results. beta did not answer.</c></returns>
    public static string Status(FindResult result, bool opens)
    {
        ArgumentNullException.ThrowIfNull(result);

        var found = result.Query.Empty ? string.Empty
            : None(result) is { } none ? none.Title.TrimEnd('.') + "."
            : result.Count switch
            {
                0 => string.Empty,
                1 => !result.OneMarked ? "One result." : opens ? "One match. Enter opens it." : "One match.",
                var many => $"{many} results.",
            };

        return string.Join(' ', new[] { found, NotThere(result), Missing(result) is { } missing ? missing.Title + "." : null, Asking(result) is { } asking ? asking + "." : null }
            .Where(part => !string.IsNullOrEmpty(part)));
    }

    /// <summary>A message's words from just before the match, for a place that shows only one line of them.</summary>
    /// <param name="snippet">The words the broker gave, with the match in the middle.</param>
    /// <param name="words">The words looked for; the snippet was cut round the first.</param>
    /// <returns>The words, so that the match is in sight; all of them when it is near the beginning, or nothing was looked for by words.</returns>
    public static string Near(string snippet, IReadOnlyList<string> words)
    {
        ArgumentNullException.ThrowIfNull(snippet);
        ArgumentNullException.ThrowIfNull(words);

        const int Before = 24;
        var at = words.Count == 0 ? -1 : HistoryText.AsciiLower(snippet).IndexOf(words[0], StringComparison.Ordinal);

        if (at <= Before)
        {
            return snippet;
        }

        var space = snippet.IndexOf(' ', at - Before, Before);

        return "… " + snippet[(space < 0 ? at : space + 1)..];
    }

    /// <summary>Takes a text apart where the words occur, so that a surface can mark them.</summary>
    /// <param name="text">The text, already neutralised.</param>
    /// <param name="words">The words, lower-cased as the search has them.</param>
    /// <returns>The pieces, in order, which together are the text; and whether each is a match.</returns>
    /// <remarks>Pieces and never a replace in what was drawn, so no word can become markup.</remarks>
    public static IReadOnlyList<(string Text, bool Match)> Pieces(string text, IReadOnlyList<string> words)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(words);

        var folded = HistoryText.AsciiLower(text);
        var marked = new bool[text.Length];

        foreach (var word in words.Where(word => word.Length > 0))
        {
            for (var at = folded.IndexOf(word, StringComparison.Ordinal); at >= 0; at = folded.IndexOf(word, at + 1, StringComparison.Ordinal))
            {
                Array.Fill(marked, true, at, word.Length);
            }
        }

        var pieces = new List<(string, bool)>();

        for (var start = 0; start < text.Length;)
        {
            var end = start + 1;

            while (end < text.Length && marked[end] == marked[start])
            {
                end++;
            }

            pieces.Add((text[start..end], marked[start]));
            start = end;
        }

        return pieces;
    }

    /// <summary>Who wrote to whom, by their short names.</summary>
    /// <param name="line">The message.</param>
    /// <returns><c>orders to you</c>.</returns>
    public static string Who(FoundLine line)
    {
        ArgumentNullException.ThrowIfNull(line);

        return $"{Short(line.From, line.To)} to {Short(line.To, line.From)}";
    }

    /// <summary>Who takes part in a conversation, by their short names.</summary>
    /// <param name="found">The conversation.</param>
    /// <returns><c>billing, inventory and you</c>; empty when nobody does yet.</returns>
    public static string Who(FoundConversation found)
    {
        ArgumentNullException.ThrowIfNull(found);

        return Listed([.. found.Participants
            .OrderBy(PersonSeat.Is)
            .Select(agent => Short(agent, [.. found.Participants.Where(other => other != agent)]))]);
    }

    private const string Deleted = "An exchange in a conversation that was deleted can’t be found.";

    /// <summary>An agent's role, or its full name where the role alone would mislead.</summary>
    private static string Short(AgentName agent, params AgentName[] beside) =>
        PersonSeat.Is(agent) ? "you"
        : Facilitation.Is(agent) ? Facilitation.DisplayName
        : string.Equals(agent.Role, "you", StringComparison.OrdinalIgnoreCase)
            || string.Equals(agent.Role, Facilitation.DisplayName, StringComparison.OrdinalIgnoreCase)
            || beside.Any(other => string.Equals(other.Role, agent.Role, StringComparison.OrdinalIgnoreCase)) ? agent.Value
        : agent.Role;

    private static string May(FindResult result, string who) =>
        result.Query.ByNumber
            ? result.Query.Numbers.Count == 1 ? $"{who} may have an exchange {Number(result.Query)} too." : $"{who} may have some of these numbers too."
            : $"{who} may have messages with these words too.";

    private static string OlderIn(FindResult result) =>
        $"Older messages in {Listed([.. result.Unread.Select(one => one.Project)])} were not looked through yet";

    private static string Number(FindQuery query) => Listed([.. query.Numbers.Select(number => "#" + Plain(number.Exchange)).Distinct()], "or");

    private static string Plain(long number) => number.ToString(CultureInfo.InvariantCulture);

    private static string Projects(int count) => count == 1 ? "1 project" : $"{count} projects";

    private static string All(int count) => count == 1 ? "The one project was" : count == 2 ? "Both projects were" : $"All {count} projects were";

    private static string Listed(IReadOnlyList<string> names, string last = "and") => names switch
    {
        [] => string.Empty,
        [var one] => one,
        _ => $"{string.Join(", ", names.Take(names.Count - 1))} {last} {names[^1]}",
    };
}
