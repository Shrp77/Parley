using Parley.Client;
using Parley.Core;

namespace Parley.Web.AddComputer;

/// <summary>An agent of a computer that Parley reaches, and the project it is in.</summary>
/// <param name="Project">The project.</param>
/// <param name="Agent">Its row there.</param>
public sealed record AgentThere(string Project, AgentRecord Agent);

/// <summary>A computer that Parley reaches.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Agents">Its agents, by project and name.</param>
public sealed record ComputerThere(string Name, IReadOnlyList<AgentThere> Agents);

/// <summary>What the projects say of their computers.</summary>
/// <param name="Connected">Those with an agent that Parley can start there, or that is running, by name.</param>
/// <param name="Away">The names of those that Parley knows and does not reach now.</param>
/// <param name="Unread">The projects that did not answer, whose computers may be missing.</param>
public sealed record Reached(IReadOnlyList<ComputerThere> Connected, IReadOnlyList<string> Away, IReadOnlyList<string> Unread);

/// <summary>Which computers are connected (feature 083).</summary>
/// <remarks>A broker knows a computer by its agents. One with none is not known, and its page then says what to check.</remarks>
public static class NewComputers
{
    /// <summary>How long one broker may take. A slow one would hold every step, and most of them need no broker.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(6);

    /// <summary>Asks every project.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>What they say.</returns>
    public static async Task<Reached> ReadAsync(BrokerDirectory directory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(directory);

        var asked = await Task.WhenAll(directory.Projects.Select(async project =>
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(Patience);

            try
            {
                var read = await BrokerDirectory.ReadAsync(() => new BrokerClient(directory.ClientFor(project)).RegistryAsync(limit.Token)).ConfigureAwait(false);

                return (Project: project.Name.Value, Agents: read.Value ?? [], Failed: read.Problem is not null);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return (Project: project.Name.Value, Agents: [], Failed: true);
            }
        })).ConfigureAwait(false);

        var known = asked.SelectMany(project => project.Agents
                .Where(agent => !agent.Facilitator && agent.Status != AgentStatus.Retired && !PersonSeat.Is(agent.Name))
                .Select(agent => new AgentThere(project.Project, agent)))
            .GroupBy(there => there.Agent.Name.Machine, StringComparer.OrdinalIgnoreCase)
            .Select(computer => new ComputerThere(
                computer.Key,
                [.. computer.OrderBy(there => there.Project, StringComparer.Ordinal).ThenBy(there => there.Agent.Name.Value, StringComparer.Ordinal)]))
            .OrderBy(computer => computer.Name, StringComparer.OrdinalIgnoreCase)
            .ToLookup(computer => computer.Agents.Any(there => there.Agent.Presence is AgentPresence.Startable or AgentPresence.Running));

        return new Reached([.. known[true]], [.. known[false].Select(computer => computer.Name)], [.. asked.Where(project => project.Failed).Select(project => project.Project)]);
    }
}
