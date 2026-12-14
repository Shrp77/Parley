using Parley.Configuration;
using Parley.Core;

namespace Parley.Cli;

/// <summary>A project another broker serves, in which this machine's node runs agents.</summary>
/// <param name="Project">The project, at the address this machine reaches it at.</param>
/// <param name="Agents">What this machine calls each agent it includes there, by identity.</param>
/// <remarks>
/// <b>The broker's process runs these agents too</b> (SPEC.md §4.1.2): its node joins every project this machine's Agents registry
/// reaches by address, so whoever stops the broker ends them as surely as the agents of the projects it serves.
/// </remarks>
internal sealed record ReachedProject(ProjectSettings Project, IReadOnlyDictionary<AgentIdentity, string> Agents)
{
    /// <summary>The project and where it is, which tells it apart from one of the same name that this machine serves.</summary>
    public string Name => $"{Project.Name.Value} at {Inert.Line(Project.Endpoint)}";

    /// <summary>Reads which they are from this machine's Agents registry.</summary>
    /// <param name="registry">The registry the broker's node reads.</param>
    /// <param name="local">The projects this machine describes.</param>
    /// <returns>
    /// One per project reached by address, what the registry says of those it names in a way the node joins neither of, and why it
    /// could not be read, or null.
    /// </returns>
    /// <remarks>Through <see cref="MachineNode.Projects"/>, which is what decides where the node itself joins.</remarks>
    public static (IReadOnlyList<ReachedProject> Reached, IReadOnlyList<string> Unclear, string? Problem) Read(string registry, IReadOnlyList<ProjectSettings> local)
    {
        if (!NodeCatalogue.TryReadFrom(registry, out var catalogue, out var problem))
        {
            return ([], [], problem ?? "it is not a registry this build reads");
        }

        var reached = new List<ReachedProject>();
        var projects = MachineNode.Projects(catalogue, local);

        foreach (var reach in projects)
        {
            if (reach is { ByAddress: true, Endpoint: { } endpoint } && ProjectName.TryCreate(reach.Project, out var name))
            {
                reached.Add(new ReachedProject(new ProjectSettings(name, string.Empty, endpoint, null), catalogue.NamesIn(reach.Project)));
            }
        }

        return (reached, [.. projects.Where(reach => reach.ByAddress).Select(reach => reach.Problem).OfType<string>()], null);
    }
}
