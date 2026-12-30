using Parley.Core;

namespace Parley.Client.Views;

/// <summary>What a state tag says.</summary>
public enum StateKind
{
    /// <summary>An agent is at work on the conversation.</summary>
    Working,

    /// <summary>The person has the next word on an open exchange in it.</summary>
    WaitingOnYou,

    /// <summary>Something in it is open, and neither of the others is so.</summary>
    Open,
}

/// <summary>One tag.</summary>
/// <param name="Kind">What it says.</param>
/// <param name="Words">The words, which carry the state without any colour.</param>
public readonly record struct StateTag(StateKind Kind, string Words);

/// <summary>The state a conversation is in, as every surface words it.</summary>
/// <remarks>
/// One place, so a list, a conversation's page and the terminal cannot disagree. Which agents are at work is
/// <see cref="ConversationWork"/>'s to say.
/// </remarks>
public static class StateTags
{
    /// <summary>How many agents are named before the rest are counted.</summary>
    private const int MostNamed = 2;

    /// <summary>A listed conversation's tags.</summary>
    /// <param name="conversation">The conversation.</param>
    /// <returns>As the other overload says.</returns>
    public static IReadOnlyList<StateTag> Of(ConversationSummary conversation)
    {
        ArgumentNullException.ThrowIfNull(conversation);

        return Of(conversation.AtWork, conversation.WaitsOnPerson, conversation.HasOpenExchange, conversation.Participants);
    }

    /// <summary>A conversation's tags.</summary>
    /// <param name="working">The agents at work on it.</param>
    /// <param name="waitsOnPerson">Whether the person has the next word on an open exchange in it.</param>
    /// <param name="open">Whether any exchange in it is open.</param>
    /// <param name="participants">Everyone in it, so two agents of one role are told apart.</param>
    /// <returns><c>Working: orders</c>, <c>Waiting on you</c>, <c>Open</c>, in that order, <c>Open</c> only alone. None when all is
    /// closed.</returns>
    public static IReadOnlyList<StateTag> Of(
        IReadOnlyList<AgentName> working, bool waitsOnPerson, bool open, IReadOnlyList<AgentName> participants)
    {
        ArgumentNullException.ThrowIfNull(working);
        ArgumentNullException.ThrowIfNull(participants);

        var tags = new List<StateTag>();

        if (working.Count > 0)
        {
            tags.Add(new StateTag(StateKind.Working, "Working: " + Names([.. working.OrderBy(agent => agent.Value, StringComparer.Ordinal)], participants)));
        }

        if (waitsOnPerson)
        {
            tags.Add(new StateTag(StateKind.WaitingOnYou, "Waiting on you"));
        }

        if (open && tags.Count == 0)
        {
            tags.Add(new StateTag(StateKind.Open, "Open"));
        }

        return tags;
    }

    /// <summary>Several agents' names in few words.</summary>
    /// <param name="agents">The agents. Not empty.</param>
    /// <param name="among">Everyone they are told apart from.</param>
    /// <returns><c>orders</c>, <c>orders and billing</c>, or <c>orders, billing and 2 more</c>: a role alone, unless two share it.</returns>
    internal static string Names(IReadOnlyList<AgentName> agents, IReadOnlyList<AgentName> among)
    {
        var said = agents.Select(agent => among.Concat(agents)
            .Any(other => other != agent && string.Equals(other.Role, agent.Role, StringComparison.Ordinal))
                ? agent.Value
                : agent.Role).ToList();

        return said.Count switch
        {
            1 => said[0],
            2 => $"{said[0]} and {said[1]}",
            var many => $"{string.Join(", ", said.Take(MostNamed))} and {many - MostNamed} more",
        };
    }
}
