namespace Parley.Core;

/// <summary>Background work that an agent linked to an exchange or a conversation, and that has ended (SPEC.md §11.6).</summary>
/// <param name="Link">What the agent said it was for: an exchange or a conversation of its project.</param>
/// <param name="Began">When the broker first heard of the work.</param>
/// <param name="Stopped">When the agent stopped working on it, or null while the turn that reads its result has not ended: the
/// agent is then still at work on it.</param>
/// <remarks>
/// A link is the agent's own claim. It decides only what is drawn, what archiving leaves and what a filter shows. The broker keeps
/// this in memory, for a bounded number of links, and forgets it when it restarts. Operator-only, like the tasks themselves.
/// </remarks>
public sealed record LinkedWork(TaskLink Link, DateTimeOffset Began, DateTimeOffset? Stopped = null)
{
    /// <summary>The most links kept for one agent whose turn has not ended.</summary>
    public const int MostUnread = 50;

    /// <summary>The most links kept for one agent after it stopped, the oldest dropped first.</summary>
    public const int MostStopped = 20;

    /// <summary>Whether a link says which conversation work is for: only an exchange or a conversation does.</summary>
    /// <param name="link">The link, or null.</param>
    /// <returns>True when it does.</returns>
    public static bool Places(TaskLink? link) => link?.Kind is TaskLinkKind.Exchange or TaskLinkKind.Conversation;
}
