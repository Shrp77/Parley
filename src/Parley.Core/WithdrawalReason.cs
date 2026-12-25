using System.Globalization;
using System.Text.Json;

namespace Parley.Core;

/// <summary>What an agent says when it takes back its own Request to the person: one line, with words in it (SPEC.md §5.6).</summary>
/// <remarks>
/// <para>
/// <b>Bounded as a to-do is</b> (<see cref="ResultTodos"/>), because it is the same kind of line: an agent's, drawn for the
/// person on the Request. Nobody is asked to answer it, so it is no place for a report, and without a limit it would be the
/// one message to the person that costs its sender nothing.
/// </para>
/// <para>
/// <b>The form is checked, never the meaning</b> (§13). The broker asks whether there is a line to read and how long it is,
/// and never what it says.
/// </para>
/// </remarks>
public static class WithdrawalReason
{
    /// <summary>The longest reason, in UTF-16 units as rule 8.4 counts: the limit a to-do has.</summary>
    public const int Longest = ResultTodos.LongestLine;

    /// <summary>Checks the words of a reason.</summary>
    /// <param name="words">The words as they would be stored.</param>
    /// <param name="problem">What is wrong, in a sentence that says the rule, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when they may be stored.</returns>
    /// <remarks>Refused and never cut: a reason with its end missing may say something else.</remarks>
    public static bool IsValid(string? words, out string? problem)
    {
        if (string.IsNullOrWhiteSpace(words) || HistoryText.Blank(words))
        {
            problem = "Say in one line why the person need not answer it any more. They see the reason on the request.";
            return false;
        }

        if (words.Length > Longest)
        {
            problem = string.Create(
                CultureInfo.InvariantCulture,
                $"The reason is {words.Length} characters; it is one line of at most {Longest}. Say in a few words why the person need not answer it any more.");
            return false;
        }

        if (PrintableLine.TryFindBreak(words, out _, out _))
        {
            problem = string.Create(
                CultureInfo.InvariantCulture,
                $"The reason holds a line break or a character that is not printable text. It is one line of at most {Longest} characters, drawn as exactly what it says.");
            return false;
        }

        problem = null;
        return true;
    }

    /// <summary>Checks the document a reason is sent in.</summary>
    /// <param name="payloadJson">The message's payload.</param>
    /// <param name="problem">What is wrong, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when it holds a valid reason and nothing else.</returns>
    /// <remarks>
    /// Its one member is <c>text</c>. Words in any other member would be stored and exported past the limit, with nothing
    /// showing them to the person.
    /// </remarks>
    public static bool IsValidPayload(string? payloadJson, out string? problem)
    {
        string? words = null;

        try
        {
            using var document = JsonDocument.Parse(payloadJson ?? string.Empty);

            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var member in document.RootElement.EnumerateObject())
                {
                    if (!member.NameEquals("text") || member.Value.ValueKind != JsonValueKind.String)
                    {
                        problem = "A reason for withdrawing is sent as text alone, with nothing beside it.";
                        return false;
                    }

                    words = member.Value.GetString();
                }
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // Not a document, or text that cannot be decoded: there are no words to show.
            words = null;
        }

        return IsValid(words, out problem);
    }
}
