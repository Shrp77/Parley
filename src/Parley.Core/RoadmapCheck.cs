namespace Parley.Core;

/// <summary>Why a roadmap check's merge was not sent when it was due (SPEC.md §5.7).</summary>
public enum CheckMergeProblem
{
    /// <summary>Nothing stopped it, or it was not due.</summary>
    None,

    /// <summary>The project has no coordinator to send it to.</summary>
    NoCoordinator,

    /// <summary>The answers quoted made it longer than a message may be.</summary>
    TooLong,

    /// <summary>The check's conversation is closed, so nothing more can be asked in it.</summary>
    ConversationClosed,

    /// <summary>The broker refused the Request, as it refuses any (an open-pair cap, for one).</summary>
    Refused,
}

/// <summary>What became of recording a check, or of the person's Merge now.</summary>
/// <param name="Check">How the check stands after, or <see langword="null"/> when there is none.</param>
/// <param name="Refused">Why it was not done, in a sentence, or <see langword="null"/>.</param>
/// <param name="SentExchange">The merge Request this act sent, if it sent one.</param>
public sealed record RoadmapCheckOutcome(RoadmapCheck? Check, string? Refused, long? SentExchange);

/// <summary>A roadmap check the person sent, as the broker holds it (SPEC.md §5.7).</summary>
/// <param name="ConversationId">The check's conversation.</param>
/// <param name="RoadmapId">The roadmap asked about.</param>
/// <param name="Merge">Whether the person turned the merge on.</param>
/// <param name="MergedExchange">The merge Request's exchange, once sent.</param>
/// <param name="Problem">Why it was not sent when it was due.</param>
/// <param name="Asked">Every agent the check asked, in name order.</param>
/// <param name="WaitingOn">The agents asked whose Request is still open and who are active, in name order.</param>
/// <remarks>
/// A check with the merge on is merged by the broker once <paramref name="WaitingOn"/> is empty, and at most once. Nothing
/// here is an agent's: no agent operation reads a check.
/// </remarks>
public sealed record RoadmapCheck(
    string ConversationId,
    long RoadmapId,
    bool Merge,
    long? MergedExchange,
    CheckMergeProblem Problem,
    IReadOnlyList<AgentName> Asked,
    IReadOnlyList<AgentName> WaitingOn)
{
    /// <summary>Whether nothing is waited on and the merge has not gone: the broker sends it, or says why it did not.</summary>
    public bool Due => Merge && MergedExchange is null && WaitingOn.Count == 0;

    /// <summary>The word storage keeps for a problem.</summary>
    /// <param name="problem">The problem.</param>
    /// <returns>The word, or <see langword="null"/> for none.</returns>
    public static string? Word(CheckMergeProblem problem) => problem switch
    {
        CheckMergeProblem.None => null,
        CheckMergeProblem.NoCoordinator => "no_coordinator",
        CheckMergeProblem.TooLong => "too_long",
        CheckMergeProblem.ConversationClosed => "conversation_closed",
        CheckMergeProblem.Refused => "refused",
        _ => throw new ArgumentOutOfRangeException(nameof(problem), problem, null),
    };

    /// <summary>Reads the word storage keeps for a problem.</summary>
    /// <param name="word">The word, or <see langword="null"/>.</param>
    /// <returns>The problem.</returns>
    public static CheckMergeProblem FromWord(string? word) => word switch
    {
        null or "" => CheckMergeProblem.None,
        "no_coordinator" => CheckMergeProblem.NoCoordinator,
        "too_long" => CheckMergeProblem.TooLong,
        "conversation_closed" => CheckMergeProblem.ConversationClosed,
        _ => CheckMergeProblem.Refused,
    };

    /// <summary>The problem in a sentence a person can act on.</summary>
    /// <param name="problem">The problem.</param>
    /// <returns>The sentence, or <see langword="null"/> for none.</returns>
    public static string? Sentence(CheckMergeProblem problem) => problem switch
    {
        CheckMergeProblem.None => null,
        CheckMergeProblem.NoCoordinator => "The project has no coordinator, so nobody was sent the answers to merge.",
        CheckMergeProblem.TooLong => "The answers quoted together are longer than a message may be, so nothing was sent.",
        CheckMergeProblem.ConversationClosed => "The check's conversation is closed, so nothing more can be asked in it.",
        _ => "The broker refused the merge Request, so nothing was sent.",
    };
}
