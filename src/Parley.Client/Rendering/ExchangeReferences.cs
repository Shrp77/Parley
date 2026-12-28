using System.Globalization;
using System.Text.RegularExpressions;

namespace Parley.Client.Rendering;

/// <summary>One reference to a numbered exchange in a message's text.</summary>
/// <param name="Exchange">The exchange's number.</param>
/// <param name="Start">Where it starts in the text: at its <c>#</c>, or at the project's name when it gives one.</param>
/// <param name="Length">How long <c>#N</c>, or <c>alpha#N</c>, is.</param>
/// <param name="Project">The project it names, as this machine spells it, or <see langword="null"/> for the message's own.</param>
public sealed record ExchangeReference(long Exchange, int Start, int Length, string? Project = null);

/// <summary>Finds the references to numbered exchanges in a message (SPEC.md §5.6).</summary>
/// <remarks>
/// <para>
/// <b>An exchange of the message's own project</b> (owner, 2026-11-06) is <c>exchange #351</c>, or for several
/// <c>exchanges #349, #350 and #351</c>, separated by commas, "and" or "or", ignoring case. Agents are told to write it. The
/// fixed word before the <c>#</c> is what keeps ordinary numbers out: "16,000 characters", "2026", "on 351" and a bare
/// "#351" are not references.
/// </para>
/// <para>
/// <b>An exchange of another project</b> (owner, 2026-12-28) is that project's name and the number, <c>alpha#351</c>, with no
/// word before it. The name takes the place of the word: it counts only when it is a project this machine knows, so
/// "C#1" and an issue written "orders/api#12" stay words.
/// </para>
/// <para>
/// <b>Display only.</b> A surface draws a reference as something the person can open. The broker never reads one, nothing is
/// addressed by one, and the number grants nothing: opening it is an operator's read of their own deployment.
/// </para>
/// </remarks>
public static partial class ExchangeReferences
{
    /// <summary>The longest number read: past it, it is not an exchange this store could hold.</summary>
    private const int Digits = 18;

    [GeneratedRegex(
        """(?<![\w#])(?:exchange\s+(?<n>#[1-9]\d{0,17})(?!\d)|exchanges\s+(?<n>#[1-9]\d{0,17})(?!\d)(?:(?:\s*,\s*(?:(?:and|or)\s+)?|\s+(?:and|or)\s+)(?<n>#[1-9]\d{0,17})(?!\d))*)(?!\w)""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex Form();

    // The name is a project's (ProjectName) in any letter case, whole: not the end of an address, a path or a longer word.
    [GeneratedRegex(
        """(?<![\w#/\\@.:-])(?<p>[a-z][a-z0-9-]{0,31})(?<n>#[1-9]\d{0,17})(?!\w)""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex InAProject();

    /// <summary>Every reference in a text, in order.</summary>
    /// <param name="text">What somebody wrote.</param>
    /// <param name="projectNamed">
    /// Gives a project's name as this machine spells it, or <see langword="null"/> when there is no such project. Left out,
    /// only the message's own exchanges are found.
    /// </param>
    /// <returns>One entry per <c>#N</c>, empty when there is none.</returns>
    public static IReadOnlyList<ExchangeReference> Find(string? text, Func<string, string?>? projectNamed = null)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf('#', StringComparison.Ordinal) < 0)
        {
            return [];
        }

        var found = new List<ExchangeReference>();

        try
        {
            foreach (Match match in Form().Matches(text))
            {
                foreach (Capture number in match.Groups["n"].Captures)
                {
                    if (Number(number) is { } id)
                    {
                        found.Add(new ExchangeReference(id, number.Index, number.Length));
                    }
                }
            }

            if (projectNamed is not null)
            {
                foreach (Match match in InAProject().Matches(text))
                {
                    if (Number(match.Groups["n"]) is { } id && projectNamed(match.Groups["p"].Value) is { } project)
                    {
                        found.Add(new ExchangeReference(id, match.Index, match.Length, project));
                    }
                }

                // No two overlap: the first form has a space or a comma before its #, and this one a name.
                found.Sort((one, other) => one.Start.CompareTo(other.Start));
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // Somebody else's text: a pathological one is drawn as plain words, never a page that hangs.
            return [];
        }

        return found;
    }

    private static long? Number(Capture number) =>
        number.Length - 1 <= Digits
        && long.TryParse(number.ValueSpan[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? id
            : null;
}
