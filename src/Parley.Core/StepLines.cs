using System.Text.Json;

namespace Parley.Core;

/// <summary>How many characters of held steps one reply carries (SPEC.md §5.3, §13).</summary>
/// <remarks>
/// One exchange holds few steps, but one Result may settle many exchanges, and every step of each is then named in its reply
/// and in the record. Measured as JSON writes them, because that is what arrives: a letter outside ASCII takes six.
/// </remarks>
public static class StepLines
{
    /// <summary>The most characters of steps one reply carries.</summary>
    /// <remarks>
    /// Room for every step one exchange holds (<see cref="ResultTodos.MostHeld"/>) at its longest, in any script, so only a
    /// message that ended several exchanges is ever cut.
    /// </remarks>
    public const int Characters = 40_000;

    /// <summary>How many characters a step takes where a reply lists it.</summary>
    /// <param name="line">The step.</param>
    /// <returns>Its length in JSON, with its quotes and a comma.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="line"/> is <see langword="null"/>.</exception>
    public static int SizeOf(string line)
    {
        ArgumentNullException.ThrowIfNull(line);

        return JsonEncodedText.Encode(line).EncodedUtf8Bytes.Length + 3;
    }

    /// <summary>The steps that fit, whole and from the first; none after one that does not.</summary>
    /// <param name="lines">The steps, in order.</param>
    /// <param name="room">The characters left, which what fits is taken from; nothing is left once a step did not fit.</param>
    /// <returns>The steps to list. The caller says how many it left out.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="lines"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<string> Fit(IReadOnlyList<string> lines, ref int room)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var kept = new List<string>(lines.Count);

        foreach (var line in lines)
        {
            var size = SizeOf(line);

            if (size > room)
            {
                room = 0;
                break;
            }

            room -= size;
            kept.Add(line);
        }

        return kept;
    }
}
