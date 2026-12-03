using Parley.Client;
using Parley.Client.Rendering;
using Parley.Core;

namespace Parley.Web.Pages;

/// <summary>Naming and clearing a project's coordinator (SPEC.md §5.7), as every page of the console does it.</summary>
/// <remarks>
/// One place, because the agent's page (through <c>Act</c>) and the project's Agents grid both do it, and a clear that
/// checked who it unnamed on one and not the other would be two behaviours for one act.
/// </remarks>
internal static class CoordinatorActs
{
    /// <summary>Names the agent the project's coordinator, replacing any other.</summary>
    /// <param name="broker">The project's broker.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="token">Cancels the call.</param>
    /// <returns>What to tell the person, and whether the broker refused.</returns>
    public static async Task<(string Said, bool Refused)> NameAsync(BrokerClient broker, AgentName agent, CancellationToken token) =>
        await broker.SetCoordinatorAsync(agent, token).ConfigureAwait(false) is { } refusal
            ? (refusal, true)
            : (CoordinatorWords.Named(agent.Value), false);

    /// <summary>Clears the coordinator, only while it is still the agent the page showed.</summary>
    /// <param name="broker">The project's broker.</param>
    /// <param name="agent">The agent the person saw as the coordinator.</param>
    /// <param name="token">Cancels the call.</param>
    /// <returns>What to tell the person, and whether nothing was cleared.</returns>
    /// <remarks>
    /// A page drawn before somebody else was named must not unname them, so the coordinator is read first. The read and the
    /// clear are two calls; a name given between them is cleared, which is the narrow gap the agent's page has always had.
    /// </remarks>
    public static async Task<(string Said, bool Refused)> ClearAsync(BrokerClient broker, AgentName agent, CancellationToken token)
    {
        if (await broker.CoordinatorAsync(token).ConfigureAwait(false) != agent)
        {
            return (CoordinatorWords.NotTheCoordinator(agent.Value), true);
        }

        return await broker.SetCoordinatorAsync(null, token).ConfigureAwait(false) is { } refusal
            ? (refusal, true)
            : (CoordinatorWords.Cleared(agent.Value), false);
    }
}
