using System.Globalization;
using System.Text.RegularExpressions;
using Parley.Core;

namespace Parley.Client.Rendering;

/// <summary>One line of the steps held under a Request to the person.</summary>
/// <param name="Place">
/// <see cref="HeldStepWords.Next"/> for the first, <see cref="HeldStepWords.Then"/> for each after it, or
/// <see langword="null"/> for the line that only counts the rest.
/// </param>
/// <param name="Words">What it says, safe to draw, with every address shortened.</param>
public sealed record HeldStepLine(string? Place, string Words)
{
    /// <summary>Gets the line for a surface that draws text alone.</summary>
    /// <value>The place and the words.</value>
    public string Text => Place is null ? Words : $"{Place}: {Words}";
}

/// <summary>How every surface draws the steps held under a Request to the person, and who is held up (SPEC.md §5.3).</summary>
/// <remarks>
/// <para>
/// <b>A held step is nothing to act on yet</b>, so it is drawn as words under the Request it follows, never as an entry, and
/// an address in it is drawn as its last two parts (<c>pull/155</c>): there is nothing to follow or copy too early. That is
/// drawing only (§13). <c>export</c> and <c>read_exchange</c> give the line whole.
/// </para>
/// </remarks>
public static partial class HeldStepWords
{
    /// <summary>What marks the step that opens when the Request it is held under is done.</summary>
    public const string Next = "Next";

    /// <summary>What marks each step after that one.</summary>
    public const string Then = "Then";

    /// <summary>The most steps a list shows under one entry; the message shows all of them.</summary>
    public const int MostInAList = 3;

    private const string Stays = "stays";

    private const string Ends = "ends";

    /// <summary>The most agents named as held up before the rest are counted.</summary>
    private const int MostNamed = 2;

    /// <summary>The steps as a message shows them: all of them.</summary>
    /// <param name="held">The steps, in their order.</param>
    /// <returns>One line for each.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="held"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<HeldStepLine> Whole(IReadOnlyList<string> held)
    {
        ArgumentNullException.ThrowIfNull(held);

        return [.. held.Select((step, at) => new HeldStepLine(at == 0 ? Next : Then, Shown(step)))];
    }

    /// <summary>The steps as a list shows them under an entry: at most <see cref="MostInAList"/>, then how many more.</summary>
    /// <param name="held">The steps, in their order.</param>
    /// <returns>The lines.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="held"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<HeldStepLine> Listed(IReadOnlyList<string> held)
    {
        ArgumentNullException.ThrowIfNull(held);

        return held.Count <= MostInAList
            ? Whole(held)
            : [.. Whole([.. held.Take(MostInAList)]), new HeldStepLine(null, $"and {Number(held.Count - MostInAList)} more")];
    }

    /// <summary>The steps in a few words, for a list that has one line for each entry.</summary>
    /// <param name="held">The steps.</param>
    /// <returns><c>then 2 more steps</c>, or <see langword="null"/> when there are none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="held"/> is <see langword="null"/>.</exception>
    public static string? Counted(IReadOnlyList<string> held)
    {
        ArgumentNullException.ThrowIfNull(held);

        return held.Count switch
        {
            0 => null,
            1 => "then 1 more step",
            var many => $"then {Number(many)} more steps"
        };
    }

    /// <summary>What Mark done does more where steps are held, after what it always does.</summary>
    /// <remarks>
    /// Said before the press, on every surface: another thing then waits on the person, and Close ends steps they may never have
    /// looked at (SPEC.md §5.3). Not where it is or that it is new: they may have been asked for that step already.
    /// </remarks>
    public const string DoneOpens = "goes on to the next step, which then waits on you";

    /// <summary>What a list of several to-dos says of Mark done, where some have steps after them.</summary>
    public const string DoneInAList = "Where more steps follow, done goes on to the next one, which then waits on you.";

    /// <summary>What a list of several to-dos says of Close, where some have steps after them.</summary>
    public const string CloseInAList = "Where more steps follow, closing ends them too, and its agent is told which.";

    /// <summary><see cref="DoneInAList"/> and <see cref="CloseInAList"/> in one line, for a few rows of a narrow terminal.</summary>
    public const string BothInAList = "Where more steps follow, done goes on to the next; closing ends them all.";

    /// <summary>What closing a conversation does to steps held under anything open in it.</summary>
    public const string ConversationEnds = "Steps an agent put in order behind one of them end with it, and that agent is told which.";

    /// <summary>What Close does more where steps are held, after what it always does.</summary>
    /// <param name="held">The steps; at least one.</param>
    /// <returns><c>ends the 2 steps after it too</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="held"/> is <see langword="null"/>.</exception>
    public static string CloseEnds(IReadOnlyList<string> held)
    {
        ArgumentNullException.ThrowIfNull(held);

        return held.Count == 1 ? "ends the step after it too" : $"ends the {Number(held.Count)} steps after it too";
    }

    /// <summary>What answering a Request in words does where steps are held, by the outcome the person picks.</summary>
    /// <param name="held">The steps; at least one.</param>
    /// <returns><c>As Blocked, it ends the 2 steps after it too; as anything else, it goes on to the next step, which then waits on you.</c></returns>
    /// <remarks>Only beside a choice that ends the Request: where leaving it open is offered too, <see cref="Chosen"/> says each.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="held"/> is <see langword="null"/>.</exception>
    public static string ByOutcome(IReadOnlyList<string> held) => $"As Blocked, it {CloseEnds(held)}; as anything else, it {DoneOpens}.";

    /// <summary><see cref="ByOutcome"/> for a Request whose steps are not known here.</summary>
    public const string ByOutcomeInAList =
        "Where more steps follow, as Blocked it ends them too; as anything else it goes on to the next one, which then waits on you.";

    /// <summary>What a reply does to the steps after a Request, for the one choice selected beside it.</summary>
    /// <param name="outcome">The outcome as <see cref="Parley.Client.Seating.SeatVoice.Outcomes"/> writes it, or empty where the Request is left open.</param>
    /// <param name="held">The steps; at least one.</param>
    /// <returns>One sentence.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static string Chosen(string outcome, IReadOnlyList<string> held) => EffectOf(outcome) switch
    {
        Stays => held.Count == 1 ? "This stays open, and the step after it still waits." : $"This stays open, and the {Number(held.Count)} steps after it still wait.",
        Ends => $"This {CloseEnds(held)}, and its agent is told which.",
        _ => $"This {DoneOpens}."
    };

    /// <summary>What a choice does to held steps, as a page's script names it: one word for every choice that does the same.</summary>
    /// <param name="outcome">As in <see cref="Chosen"/>.</param>
    /// <returns><c>stays</c>, <c>ends</c> or <c>goes</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="outcome"/> is <see langword="null"/>.</exception>
    public static string EffectOf(string outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        return outcome.Length == 0 ? Stays : outcome.StartsWith("blocked", StringComparison.Ordinal) ? Ends : "goes";
    }

    /// <summary>Which agents wait on one that waits on the person.</summary>
    /// <param name="heldUp">The agents held up.</param>
    /// <param name="on">The agent they wait for.</param>
    /// <returns><c>billing waits for orders</c>, or <see langword="null"/> when nobody is held up.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="heldUp"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// It names the agent waited for and never the Request, because Parley does not know that the one waits for the other.
    /// </remarks>
    public static string? WhoWaits(IReadOnlyList<AgentName> heldUp, AgentName on)
    {
        ArgumentNullException.ThrowIfNull(heldUp);

        if (heldUp.Count == 0)
        {
            return null;
        }

        var names = heldUp.Take(MostNamed).Select(agent => agent.Role).ToList();

        if (heldUp.Count > MostNamed)
        {
            names.Add($"{Number(heldUp.Count - MostNamed)} more");
        }

        var said = names.Count == 1 ? names[0] : $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}";

        return $"{said} {(heldUp.Count == 1 ? "waits" : "wait")} for {on.Role}";
    }

    /// <summary>One step's words, safe to draw, with every address in them shortened to its last two parts.</summary>
    /// <param name="step">The step as its agent wrote it.</param>
    /// <returns>The words.</returns>
    private static string Shown(string step) => Address().Replace(HistoryText.Neutralised(step), Shortened);

    private static string Shortened(Match address)
    {
        // Punctuation that ends a sentence or closes a bracket is not part of the address.
        var found = address.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '}');
        var after = address.Value[found.Length..];
        var place = found[(found.IndexOf("//", StringComparison.Ordinal) + 2)..];

        if (place.IndexOfAny(['?', '#']) is >= 0 and var end)
        {
            place = place[..end];
        }

        // The host counts as a part, so an address with one part or none still says where it goes.
        return string.Join('/', place.Split('/', StringSplitOptions.RemoveEmptyEntries).TakeLast(2)) + after;
    }

    private static string Number(int count) => count.ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex(@"https?://[^\s<>""']+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Address();
}
