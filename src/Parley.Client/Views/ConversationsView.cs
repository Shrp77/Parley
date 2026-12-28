using Parley.Core;

namespace Parley.Client.Views;

/// <summary>How a conversations list is ordered.</summary>
public enum SortBy
{
    /// <summary>Most recently active first.</summary>
    /// <remarks>
    /// Zero, so the default order is the one a person opening a project almost always wants: what
    /// has been happening. It is also the order the broker returns, so the default costs nothing.
    /// </remarks>
    Activity = 0,

    /// <summary>By identifier, ordinally.</summary>
    Name = 1,
}

/// <summary>One conversation, as the list shows it.</summary>
/// <param name="Id">Its identifier, which is its name.</param>
/// <param name="LastActivityUtc">When the most recent message in it was written.</param>
/// <param name="Messages">How many it holds.</param>
/// <param name="Participants">Who is party to it.</param>
/// <param name="HasOpenExchange">Whether anything in it is still awaiting a resolution.</param>
/// <param name="Archived">Whether an operator has put it out of the way.</param>
/// <param name="ActiveSinceArchived">
/// Whether a message has arrived since it was archived. Always false when it is not archived.
/// </param>
/// <param name="Parent">The conversation it was spun off from or made out of (SPEC.md §5.0), or <see langword="null"/>.</param>
/// <param name="Working">The agents at work on it, or null for none.</param>
/// <param name="WaitsOnPerson">Whether the person has the next word on an open exchange in it.</param>
public sealed record ConversationRow(
    string Id,
    DateTimeOffset LastActivityUtc,
    int Messages,
    IReadOnlyList<AgentName> Participants,
    bool HasOpenExchange,
    bool Archived,
    bool ActiveSinceArchived,
    string? Parent = null,
    IReadOnlyList<AgentName>? Working = null,
    bool WaitsOnPerson = false)
{
    /// <summary>Gets the state it is in, as tags.</summary>
    public IReadOnlyList<StateTag> Tags => StateTags.Of(Working ?? [], WaitsOnPerson, HasOpenExchange, Participants);
}

/// <summary>
/// The conversations half of a project view: a list you can order, and a description of one.
/// </summary>
/// <remarks>
/// <para>
/// <b>Nothing here needs a new broker operation.</b> SPEC.md §10.2's <c>conversations()</c> already
/// returns the identifier, the participants, the message count, first and last activity and whether
/// anything is open, and leaves out and counts the archived ones and those between agents when asked — everything
/// the list and the detail panel ask for.
/// </para>
/// <para>
/// <b>The highlight is a conversation, never a row number.</b> Sorting a list by moving the rows
/// under a numeric selection moves the selection to a different conversation, which is the kind of
/// thing nobody notices in a test that sorts an empty list.
/// </para>
/// </remarks>
public static class ConversationsView
{
    /// <summary>What to say when a project holds no conversations.</summary>
    public const string Nothing = "No conversations here yet.";

    /// <summary>Orders a page of conversations.</summary>
    /// <param name="rows">The conversations.</param>
    /// <param name="by">How to order them.</param>
    /// <returns>The rows in that order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="rows"/> is null.</exception>
    /// <remarks>
    /// Ties break on the identifier in both orders, so the sort is total. Two conversations last
    /// active in the same millisecond are not rare — the Windows system clock ticks about every
    /// 15.6ms — and an unstable order would shuffle rows under a person on every redraw.
    /// </remarks>
    public static IReadOnlyList<ConversationRow> Sorted(
        IReadOnlyList<ConversationRow> rows, SortBy by)
    {
        ArgumentNullException.ThrowIfNull(rows);

        return by == SortBy.Name
            ? [.. rows.OrderBy(r => r.Id, StringComparer.Ordinal)]
            : [.. rows.OrderByDescending(r => r.LastActivityUtc)
                      .ThenBy(r => r.Id, StringComparer.Ordinal)];
    }

    /// <summary>Turns a page of summaries into rows.</summary>
    /// <param name="summaries">What the broker returned.</param>
    /// <returns>The rows.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="summaries"/> is null.</exception>
    /// <remarks>
    /// <c>ActiveSinceArchived</c> is left false here and set by whoever knows when the archiving
    /// happened. The summary does not carry that instant, and inventing it from the last activity
    /// would mark every archived conversation as busy.
    /// </remarks>
    public static IReadOnlyList<ConversationRow> Rows(IReadOnlyList<ConversationSummary> summaries)
    {
        ArgumentNullException.ThrowIfNull(summaries);

        return
        [
            .. summaries.Select(s => new ConversationRow(
                s.Id,
                s.LastActivityUtc,
                s.Messages,
                s.Participants,
                s.HasOpenExchange,
                s.Archived,
                ActiveSinceArchived: false,
                s.Parent,
                s.Working,
                s.WaitsOnPerson))
        ];
    }

    /// <summary>What brings back the conversations between agents only, where both kinds are left out.</summary>
    public const string ShowAgentOnly = "Show agent-to-agent";

    /// <summary>What brings back the archived ones, where both kinds are left out.</summary>
    public const string ShowArchived = "Show archived";

    /// <summary>What the list says about what it is not showing.</summary>
    /// <param name="omitted">What the broker left out.</param>
    /// <param name="with">The agent the list is narrowed to, or null.</param>
    /// <returns>The line, or empty when nothing was left out.</returns>
    /// <remarks>
    /// <b>Always present when anything is hidden.</b> Leaving a conversation out does not stop it receiving messages, and
    /// work between two agents reaches nobody's Inbox but theirs, so without this line a busy conversation is invisible
    /// with nothing saying so. That is also why it says how many are open. The counts are the broker's, over
    /// every page, so they are exact.
    /// </remarks>
    public static string Hidden(ConversationsOmitted omitted, AgentName? with = null)
    {
        ArgumentNullException.ThrowIfNull(omitted);

        var total = omitted.Total;

        if (total <= 0)
        {
            return string.Empty;
        }

        var named = With(with);

        if (omitted is { Archived: > 0, AgentOnly: > 0 })
        {
            var open = omitted.Open > 0 ? " " + SomeOpen(omitted.Open) : string.Empty;

            return $"{total} conversations{named} are not shown: {omitted.AgentOnly} agent-to-agent, {omitted.Archived} archived.{open}";
        }

        var kind = omitted.Archived > 0 ? "archived" : "agent-to-agent";

        return total == 1
            ? $"1 {kind} conversation{named} is not shown{(omitted.Open > 0 ? ", and it is open" : string.Empty)}."
            : $"{total} {kind} conversations{named} are not shown{(omitted.Open > 0 ? $", {omitted.Open} of them open" : string.Empty)}.";
    }

    private static string SomeOpen(int open) => $"{open} of them {(open == 1 ? "is" : "are")} open.";

    /// <summary>What takes the place of the list when everything in it was left out, a line at a time.</summary>
    /// <param name="omitted">What the broker left out.</param>
    /// <param name="with">The agent the list is narrowed to, or null.</param>
    /// <returns>The heading first, then why, then how many are open; empty when nothing was left out.</returns>
    /// <remarks>
    /// A different fact from a project nothing has ever discussed, and one a person can act on: saying "no conversations"
    /// to somebody whose agents have had twelve would read as having lost them.
    /// </remarks>
    public static IReadOnlyList<string> AllHidden(ConversationsOmitted omitted, AgentName? with = null)
    {
        ArgumentNullException.ThrowIfNull(omitted);

        const string Meaning = "agent-to-agent: agents talking to each other, without you.";
        var total = omitted.Total;

        if (total <= 0)
        {
            return [];
        }

        var one = total == 1;
        var they = one ? "It is" : "They are";

        var lines = new List<string>
        {
            $"{total} {(one ? "conversation" : "conversations")}{With(with)} {(one ? "is" : "are")} here, but not shown",
            omitted switch
            {
                { Archived: > 0, AgentOnly: > 0 } =>
                    $"{omitted.AgentOnly} {Are(omitted.AgentOnly)} {Meaning} {omitted.Archived} {Are(omitted.Archived)} archived.",
                { Archived: > 0 } => $"{they} archived.",
                _ => $"{they} {Meaning}",
            },
        };

        if (omitted.Open > 0)
        {
            lines.Add(one ? "It is open." : SomeOpen(omitted.Open));
        }

        return lines;

        static string Are(int count) => count == 1 ? "is" : "are";
    }

    private static string With(AgentName? agent) => agent is { } named ? $" with {named.Value}" : string.Empty;

    /// <summary>Who is in a conversation between agents, for its row.</summary>
    /// <param name="participants">Who is in it.</param>
    /// <returns><c>Between orders and billing</c>.</returns>
    /// <remarks>
    /// Roles alone, which is how a person speaks of them, except where two share one: then those two are given whole, or
    /// the row would read "Between orders and orders". Parley, which may ask an agent something itself, goes by its name.
    /// </remarks>
    public static string Between(IReadOnlyList<AgentName> participants)
    {
        ArgumentNullException.ThrowIfNull(participants);

        string[] said =
        [
            .. participants.Select(p => Facilitation.Is(p) ? Facilitation.DisplayName :
                participants.Count(other => string.Equals(other.Role, p.Role, StringComparison.Ordinal)) > 1 ? p.Value : p.Role)
        ];

        return said.Length switch
        {
            0 => string.Empty,
            1 => $"Only {said[0]} is in it",
            _ => $"Between {string.Join(", ", said[..^1])} and {said[^1]}",
        };
    }

    /// <summary>Describes the highlighted conversation.</summary>
    /// <param name="row">The conversation, or null when nothing is highlighted.</param>
    /// <returns>The lines of the detail panel.</returns>
    public static IReadOnlyList<string> Describe(ConversationRow? row)
    {
        if (row is null)
        {
            return [];
        }

        var lines = new List<string>
        {
            Rendering.ConversationWording.Listed(row.Id, row.Parent),
            $"{row.Messages} message{(row.Messages == 1 ? string.Empty : "s")}",
            row.Participants.Count == 0
                ? "nobody is party to it"
                : string.Join(", ", row.Participants.Select(p => p.Value)),
        };

        lines.AddRange(row.Tags.Select(tag => tag.Words));

        if (row.Archived)
        {
            lines.Add(row.ActiveSinceArchived
                ? "archived, and it has had messages since"
                : "archived");
        }

        return lines;
    }
}
