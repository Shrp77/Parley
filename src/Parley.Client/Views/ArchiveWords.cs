using Parley.Core;

namespace Parley.Client.Views;

/// <summary>What archiving came to, in words every surface uses.</summary>
/// <remarks>A conversation's name holds no space and no control character (<see cref="ConversationId"/>), so none can imitate the words
/// around it.</remarks>
public static class ArchiveWords
{
    /// <summary>How many conversations that were left are named before they are counted instead.</summary>
    private const int MostNamed = 3;

    /// <summary>All of it.</summary>
    /// <param name="outcome">What it came to.</param>
    /// <returns>For example <c>2 conversations archived. spring-prices was left, because orders is working on it.</c></returns>
    public static string Say(ArchiveOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        return string.Join(' ', [Archived(outcome.Archived, outcome.AgentOnly), .. Left(outcome.Left)]);
    }

    /// <summary>What was archived.</summary>
    /// <param name="archived">How many.</param>
    /// <param name="agentOnly">How many of those are between agents only.</param>
    /// <returns>For example <c>3 conversations archived. 1 of them was agent-to-agent.</c></returns>
    public static string Archived(int archived, int agentOnly) =>
        archived switch
        {
            <= 0 => "Nothing was archived.",
            1 => "1 conversation archived.",
            _ => $"{archived} conversations archived.",
        }
        + (agentOnly <= 0 || archived <= 0 ? string.Empty
            : archived == 1 ? " It was agent-to-agent."
            : $" {agentOnly} of them {(agentOnly == 1 ? "was" : "were")} agent-to-agent.");

    /// <summary>What was left, and why.</summary>
    /// <param name="left">The conversations.</param>
    /// <returns>A sentence for each, or their number when there are more than three; empty when none was left.</returns>
    public static IReadOnlyList<string> Left(IReadOnlyList<ConversationLeft> left)
    {
        ArgumentNullException.ThrowIfNull(left);

        if (left.Count <= MostNamed)
        {
            return [.. left.Select(one =>
            {
                var doing = $"{StateTags.Names(one.Agents, one.Agents)} {(one.Agents.Count == 1 ? "is" : "are")} working on it.";

                return $"{one.Id} was left, because {(one.Unknown ? "Parley can’t tell whether " : string.Empty)}{doing}";
            })];
        }

        var unknown = left.Count(one => one.Unknown);
        var known = left.Count - unknown;
        var said = new List<string>();

        if (known > 0)
        {
            said.Add(known == 1
                ? "1 was left, because an agent is working on it."
                : $"{known} were left, because agents are working on them.");
        }

        if (unknown > 0)
        {
            said.Add(unknown == 1
                ? "1 was left, because Parley can’t tell whether an agent is working on it."
                : $"{unknown} were left, because Parley can’t tell whether agents are working on them.");
        }

        return said;
    }
}
