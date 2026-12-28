namespace Parley.Core;

/// <summary>Which conversations to archive.</summary>
/// <param name="Ids">The conversations, or empty with <paramref name="AllClosed"/>.</param>
/// <param name="AllClosed">Whether to archive every conversation that holds no open exchange, whatever listing is shown.</param>
/// <param name="WorkingElsewhere">The agents another project's broker says are in a turn (SPEC.md §11.6), or null for none. A broker knows
/// only its own project, so whoever asks finds them.</param>
public sealed record ArchiveChoice(
    IReadOnlyList<string> Ids, bool AllClosed = false, IReadOnlyCollection<AgentName>? WorkingElsewhere = null)
{
    /// <summary>The most conversations one act names, so a forged request cannot hold the broker for minutes.</summary>
    public const int MostNamed = 500;

    /// <summary>One conversation.</summary>
    /// <param name="id">It.</param>
    /// <returns>The choice.</returns>
    public static ArchiveChoice One(string id) => new([id]);

    /// <summary>Every conversation that holds no open exchange.</summary>
    public static ArchiveChoice EveryClosed { get; } = new([], AllClosed: true);
}

/// <summary>A conversation that was not archived because of who is at work on it.</summary>
/// <param name="Id">The conversation.</param>
/// <param name="Agents">The agents.</param>
/// <param name="Unknown">Whether nobody can say if these agents are at work, rather than that they are.</param>
public sealed record ConversationLeft(string Id, IReadOnlyList<AgentName> Agents, bool Unknown = false);

/// <summary>What archiving came to.</summary>
/// <param name="Archived">How many were archived.</param>
/// <param name="AgentOnly">How many of those are between agents only (<see cref="ConversationSummary.AgentOnly"/>).</param>
/// <param name="Unchanged">How many that were named are not there, or were archived already.</param>
/// <param name="Left">Those left where they are.</param>
public sealed record ArchiveOutcome(int Archived, int AgentOnly, int Unchanged, IReadOnlyList<ConversationLeft> Left);
