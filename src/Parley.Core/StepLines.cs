using System.Text.Json;

namespace Parley.Core;

/// <summary>How many characters of held steps one reply carries (SPEC.md §5.3, §13).</summary>
/// <remarks>
/// <para>
/// One exchange holds few steps, but one Result may settle many exchanges, one collection may bring many endings, and an
/// agent's list of what waits on the person names the steps under each. Measured as JSON writes them, because that is what
/// arrives: a letter outside ASCII takes six.
/// </para>
/// <para>
/// <b>Everything that puts a step in a reply to an agent measures and cuts it here</b>, so no reply passes its bound for the
/// steps in it, and what is cut is counted.
/// </para>
/// </remarks>
public static class StepLines
{
    /// <summary>The most characters of steps one reply carries.</summary>
    /// <remarks>
    /// Room for every step one exchange holds (<see cref="ResultTodos.MostHeld"/>) at its longest, in any script, so only a
    /// message that ended several exchanges is ever cut.
    /// </remarks>
    public const int Characters = 40_000;

    /// <summary>What the words beside a list of steps, or of questions, add to a reply.</summary>
    private const int Beside = 700;

    /// <summary>What a question's number, time and names add to a reply, beside its words.</summary>
    private const int Entry = 150;

    /// <summary>How many characters a step takes where a reply lists it.</summary>
    /// <param name="line">The step.</param>
    /// <returns>Its length in JSON, with its quotes and a comma.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="line"/> is <see langword="null"/>.</exception>
    public static int SizeOf(string line)
    {
        ArgumentNullException.ThrowIfNull(line);

        return JsonEncodedText.Encode(line).EncodedUtf8Bytes.Length + 3;
    }

    /// <summary>How many characters what became of steps takes, whole, with the words beside it.</summary>
    /// <param name="after">What became of them, or <see langword="null"/>.</param>
    /// <returns>The characters; nought for <see langword="null"/>.</returns>
    public static int SizeOf(StepsAfter? after) => after is null
        ? 0
        : Beside + (after.NextLine is { } next ? SizeOf(next) : 0) + after.NotHandedOver.Sum(SizeOf);

    /// <summary>How many characters a list of an agent's questions takes before any step under them.</summary>
    /// <param name="questions">The questions, or <see langword="null"/>.</param>
    /// <returns>The characters; nought for none.</returns>
    public static int SizeOfQuestions(IReadOnlyList<SettleableQuestion>? questions) => questions is null or { Count: 0 }
        ? 0
        : Beside + questions.Sum(question => Entry + SizeOf(question.Asked));

    /// <summary>What became of steps, with those not handed over that fit.</summary>
    /// <param name="after">What became of them.</param>
    /// <param name="room">The characters left, as in <see cref="Fit(IReadOnlyList{string}, ref int)"/>. The next one is never cut.</param>
    /// <returns>The same, with how many are left out.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="after"/> is <see langword="null"/>.</exception>
    public static StepsAfter Fit(StepsAfter after, ref int room)
    {
        ArgumentNullException.ThrowIfNull(after);

        room -= after.NextLine is { } next ? SizeOf(next) : 0;

        var listed = Fit(after.NotHandedOver, ref room);

        return after with { NotHandedOver = listed, LeftOut = after.LeftOut + after.NotHandedOver.Count - listed.Count };
    }

    /// <summary>An agent's questions, with the steps under them that fit.</summary>
    /// <param name="questions">The questions; every one is kept, since their number and length are bounded (<see cref="Settling"/>).</param>
    /// <param name="room">The characters left for steps, as in <see cref="Fit(IReadOnlyList{string}, ref int)"/>.</param>
    /// <returns>The same, each with how many of its steps are left out.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="questions"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<SettleableQuestion> Fit(IReadOnlyList<SettleableQuestion> questions, ref int room)
    {
        ArgumentNullException.ThrowIfNull(questions);

        var fitted = new List<SettleableQuestion>(questions.Count);

        foreach (var question in questions)
        {
            var listed = Fit(question.HeldSteps, ref room);

            fitted.Add(question with { HeldSteps = listed, HeldLeftOut = question.HeldLeftOut + question.HeldSteps.Count - listed.Count });
        }

        return fitted;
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
