using System.Globalization;
using System.Text.RegularExpressions;
using Parley.Client.Rendering;
using Parley.Core;

namespace Parley.Client.Finding;

/// <summary>One exchange somebody looks for by its number.</summary>
/// <param name="Exchange">The number.</param>
/// <param name="Project">The project it was named in (<c>alpha#351</c>), as this machine spells it, or <see langword="null"/> for every one.</param>
public sealed record FindNumber(long Exchange, string? Project);

/// <summary>What the person typed in <i>Find in all projects</i>, read (feature 084, FR-002).</summary>
/// <param name="Text">What was typed, on one line, for the field and the sentences.</param>
/// <param name="Numbers">The exchanges, in the order typed; empty when words are looked for.</param>
/// <param name="Words">The words; empty when exchanges are looked for.</param>
/// <param name="Within">The one project to look in, or <see langword="null"/> for all.</param>
/// <param name="Problem">Why nothing can be looked for, or <see langword="null"/>.</param>
/// <remarks>
/// <c>351</c>, <c>#351</c>, <c>exchange 351</c> and <c>exchange #351</c> are that exchange. <c>alpha#351</c> is it in alpha,
/// read by the reader messages use (<see cref="ExchangeReferences"/>), so a form is never known in one place and not in the
/// other. Several are taken when each has its <c>#</c>. Everything else is words.
/// </remarks>
public sealed partial record FindQuery(
    string Text, IReadOnlyList<FindNumber> Numbers, IReadOnlyList<string> Words, string? Within, string? Problem)
{
    /// <summary>The most exchanges looked for at once.</summary>
    public const int MostNumbers = 10;

    /// <summary>How many characters must be typed before words are looked for while typing.</summary>
    public const int FewestTyped = 3;

    /// <summary>Gets whether what was typed names an exchange and is looked for as words all the same.</summary>
    public bool AsWords { get; private init; }

    /// <summary>Gets whether nothing was typed.</summary>
    public bool Empty => Numbers.Count == 0 && Words.Count == 0 && Problem is null;

    /// <summary>Gets whether exchanges are looked for by number.</summary>
    public bool ByNumber => Numbers.Count > 0;

    /// <summary>Reads what was typed.</summary>
    /// <param name="typed">The text.</param>
    /// <param name="projectNamed">A project's name as this machine spells it, or null when it has none by that name.</param>
    /// <param name="within">The project to look in, or null or empty for all. One this machine does not have is all.</param>
    /// <param name="asWords">Whether a number is looked for as a word in the messages.</param>
    /// <returns>What to look for.</returns>
    public static FindQuery Read(string? typed, Func<string, string?> projectNamed, string? within = null, bool asWords = false)
    {
        ArgumentNullException.ThrowIfNull(projectNamed);

        // Characters nobody sees are taken for spaces, as they are in what is searched, so a pasted text finds what it shows.
        var text = Spaces().Replace(HistoryText.Neutralised(typed ?? string.Empty), " ").Trim();
        var home = string.IsNullOrEmpty(within) ? null : projectNamed(within);

        if (text.Length > HistoryLimits.WordsCharacters)
        {
            return new(HistoryText.Cut(text, HistoryLimits.WordsCharacters), [], [], home,
                $"That is too long. Look for at most {HistoryLimits.WordsCharacters} characters.");
        }

        var numbers = Exchanges(text, projectNamed);

        if (!asWords && numbers.Count > 0)
        {
            return numbers.Count > MostNumbers
                ? new(text, [], [], home, $"Look for at most {MostNumbers} exchanges at a time.")
                : new(text, numbers, [], home, null);
        }

        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(HistoryText.AsciiLower).Distinct(StringComparer.Ordinal).ToList();

        return words.Count > FindLimits.Words
            ? new(text, [], [], home, $"Look for at most {FindLimits.Words} different words.")
            : new(text, [], words, home, null) { AsWords = numbers.Count > 0 };
    }

    private static List<FindNumber> Exchanges(string text, Func<string, string?> projectNamed)
    {
        // The brackets, full stop or comma of the sentence it was copied from are no part of it.
        var rest = Said().Replace(text.TrimStart('('), string.Empty, 1).TrimStart('(').TrimEnd('.', ',', ';', ':', '!', '?', ')');
        var parts = Between().Split(rest);
        var found = new List<FindNumber>();

        foreach (var part in parts)
        {
            // One number may stand alone; of several each has its #, so "2026 12" stays words.
            if ((parts.Length == 1 ? Number() : Hashed()).Match(part) is { Success: true } plain
                && long.TryParse(plain.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                found.Add(new FindNumber(number, null));
            }
            else if (ExchangeReferences.Find(part, projectNamed) is [{ Project: { } project, Start: 0 } named] && named.Length == part.Length)
            {
                found.Add(new FindNumber(named.Exchange, project));
            }
            else
            {
                return [];
            }
        }

        return [.. found.Distinct()];
    }

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^exchanges?\s+(?=\S*\d)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Said();

    [GeneratedRegex(@"\s*,\s*(?:(?:and|or)\s+)?|\s+(?:and|or)\s+|\s+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex Between();

    [GeneratedRegex(@"^#?([1-9][0-9]{0,17})\z", RegexOptions.CultureInvariant)]
    private static partial Regex Number();

    [GeneratedRegex(@"^#([1-9][0-9]{0,17})\z", RegexOptions.CultureInvariant)]
    private static partial Regex Hashed();
}
