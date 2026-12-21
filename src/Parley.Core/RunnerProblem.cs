namespace Parley.Core;

/// <summary>Why an agent's runner could not take a turn at all (SPEC.md §11.6).</summary>
/// <remarks>
/// Only reasons that stop every turn until something outside Parley changes. Any other failed turn is an ordinary one.
/// </remarks>
public enum RunnerProblemKind
{
    /// <summary>The runner's sign-in on the machine is missing or has run out.</summary>
    SignedOut,

    /// <summary>The account the runner uses has no credit left.</summary>
    OutOfCredit,

    /// <summary>The account reached a usage limit, which clears by itself.</summary>
    UsageLimit,
}

/// <summary>What an agent's runner said stopped it taking a turn (SPEC.md §11.6).</summary>
/// <remarks>
/// <para>
/// <b>Made only by <see cref="Create"/></b>, so the message is bounded and neutralised wherever one exists. The node, the
/// broker and the client each make their own, and none takes another's word that it was done.
/// </para>
/// <para>
/// Operator-only, like the rest of an agent's turn standing: it never reaches an agent (§10.1).
/// </para>
/// </remarks>
public sealed record RunnerProblem
{
    /// <summary>The most characters of the runner's message kept.</summary>
    public const int LongestMessage = 200;

    /// <summary>How far off a usage limit's reset may be and still be believed.</summary>
    /// <remarks>The longest limit seen is a week. What this stops is a time no limit has, which would hold an agent's next
    /// try until then.</remarks>
    public static readonly TimeSpan FurthestReset = TimeSpan.FromDays(31);

    private RunnerProblem(RunnerProblemKind kind, string message, DateTimeOffset? resets, DateTimeOffset? since)
    {
        Kind = kind;
        Message = message;
        Resets = resets;
        Since = since;
    }

    /// <summary>Gets which reason it is.</summary>
    public RunnerProblemKind Kind { get; }

    /// <summary>Gets the runner's own words, on one line; empty when it gave none.</summary>
    public string Message { get; }

    /// <summary>Gets when a usage limit resets, or null when that is not known.</summary>
    public DateTimeOffset? Resets { get; }

    /// <summary>Gets when the broker first heard of it, or null before a broker has.</summary>
    public DateTimeOffset? Since { get; init; }

    /// <summary>Makes a problem, holding each part to its rules.</summary>
    /// <param name="kind">Which reason.</param>
    /// <param name="message">The runner's words, as given.</param>
    /// <param name="resets">When a usage limit resets; dropped for another reason, or when too far from now.</param>
    /// <param name="now">The time on the caller's clock.</param>
    /// <param name="since">When the broker first heard of it, if it has.</param>
    /// <returns>The problem.</returns>
    public static RunnerProblem Create(
        RunnerProblemKind kind,
        string? message,
        DateTimeOffset? resets,
        DateTimeOffset now,
        DateTimeOffset? since = null) =>
        new(
            kind,
            BackgroundTaskText.Bounded(message, LongestMessage).Text,
            kind == RunnerProblemKind.UsageLimit && resets is { } at && (at - now).Duration() <= FurthestReset ? at : null,
            since);
}
