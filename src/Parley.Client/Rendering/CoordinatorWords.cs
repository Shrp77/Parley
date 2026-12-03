using Parley.Core;

namespace Parley.Client.Rendering;

/// <summary>What a project's coordinator is and what a roadmap check's merge does, in the words both surfaces use (SPEC.md §5.7).</summary>
/// <remarks>
/// One place, as <see cref="FreezingWords"/> is, so the web console and the terminal cannot describe the same act differently.
/// Short sentences in ordinary words: the person reads these before agreeing.
/// </remarks>
public static class CoordinatorWords
{
    /// <summary>What the coordinator does, in one line, for an agent's page or row.</summary>
    public const string WhatItDoes = "Merges what the agents answer to a roadmap check into one proposal for you.";

    /// <summary>Says what naming an agent the coordinator does, before the person agrees.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="project">The project.</param>
    /// <returns>The sentences.</returns>
    public static string Naming(string agent, string project) =>
        $"'{agent}' becomes the coordinator of '{project}'. When you ask the agents how a roadmap stands, their answers are "
        + "sent to it once all are in, and it proposes one revised roadmap. Nothing changes until you confirm that proposal. "
        + "It gets no other power: it cannot start items, send work, or change a roadmap. Any other coordinator stops being one.";

    /// <summary>Says what clearing the coordinator does, before the person agrees.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="project">The project.</param>
    /// <returns>The sentences.</returns>
    public static string Clearing(string agent, string project) =>
        $"'{agent}' stops being the coordinator of '{project}'. Roadmap checks are then merged by hand, from the check's "
        + "Merge page, until you name another.";

    /// <summary>What a surface says once an agent was named.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The sentence.</returns>
    public static string Named(string agent) => $"Done. '{agent}' is the coordinator now.";

    /// <summary>What a surface says once the coordinator was cleared.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The sentence.</returns>
    public static string Cleared(string agent) => $"Done. '{agent}' is no longer the coordinator. Nobody is.";

    /// <summary>What a surface says when the agent it was asked to clear is not the coordinator.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The sentence.</returns>
    public static string NotTheCoordinator(string agent) => $"Nothing changed: '{agent}' is not the coordinator.";

    /// <summary>What the check page says will happen to the answers.</summary>
    /// <param name="coordinator">The coordinator.</param>
    /// <returns>The sentence.</returns>
    public static string WillMerge(AgentName coordinator) =>
        $"When every agent has answered, their answers go to {coordinator.Value}, the coordinator, to merge into one proposal. "
        + "You will see the answers in this conversation, but not before they are sent. Nothing changes until you confirm the proposal.";

    /// <summary>What the check page says with no coordinator named.</summary>
    public const string NoCoordinator =
        "This project has no coordinator, so the answers are not merged by themselves. Merge them by hand from the check, "
        + "or name a coordinator: on the web, in the Coordinator column of the project's Agents list; in the terminal, from an "
        + "agent's row menu.";

    /// <summary>How a check stands, in one line.</summary>
    /// <param name="check">The check.</param>
    /// <returns>The sentence.</returns>
    public static string Standing(RoadmapCheck check)
    {
        ArgumentNullException.ThrowIfNull(check);

        if (check.MergedExchange is { } merged)
        {
            return $"Merged: the answers were sent to the coordinator in exchange #{merged.ToString(System.Globalization.CultureInfo.InvariantCulture)}.";
        }

        if (!check.Merge)
        {
            return "Sent with the merge off: merge the answers by hand.";
        }

        if (RoadmapCheck.Sentence(check.Problem) is { } problem)
        {
            return "Ready to merge by hand. " + problem;
        }

        return check.WaitingOn.Count == 0
            ? "Every agent has answered. The merge is being sent."
            : $"Waiting on {string.Join(", ", check.WaitingOn.Select(agent => agent.Value))}. The merge goes when all have answered.";
    }
}
