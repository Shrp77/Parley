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

/// <summary>Which computers are connected (feature 083).</summary>
/// <remarks>A broker knows a computer by its agents. One with none is not known, and its page then says what to check.</remarks>
public static class NewComputers
{
    /// <summary>Asks every project.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>The computers with an agent that Parley can start there, or that is running, by name; and the projects that did not answer.</returns>
    public static async Task<(IReadOnlyList<ComputerThere> Connected, IReadOnlyList<string> Unread)> ReadAsync(
        BrokerDirectory directory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(directory);

        var asked = await Task.WhenAll(directory.Projects.Select(async project =>
        {
            var read = await BrokerDirectory.ReadAsync(() => new BrokerClient(directory.ClientFor(project)).RegistryAsync(cancellationToken)).ConfigureAwait(false);

            return (Project: project.Name.Value, Agents: read.Value ?? [], Failed: read.Problem is not null);
        })).ConfigureAwait(false);

        return (
            [
                .. asked.SelectMany(project => project.Agents
                        .Where(agent => !agent.Facilitator && agent.Status != AgentStatus.Retired && !PersonSeat.Is(agent.Name))
                        .Select(agent => new AgentThere(project.Project, agent)))
                    .GroupBy(there => there.Agent.Name.Machine, StringComparer.OrdinalIgnoreCase)
                    .Where(computer => computer.Any(there => there.Agent.Presence is AgentPresence.Startable or AgentPresence.Running))
                    .Select(computer => new ComputerThere(
                        computer.Key,
                        [.. computer.OrderBy(there => there.Project, StringComparer.Ordinal).ThenBy(there => there.Agent.Name.Value, StringComparer.Ordinal)]))
                    .OrderBy(computer => computer.Name, StringComparer.OrdinalIgnoreCase),
            ],
            [.. asked.Where(project => project.Failed).Select(project => project.Project)]);
    }
}
