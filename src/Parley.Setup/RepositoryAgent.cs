using Parley.Configuration;
using Parley.Core;

namespace Parley.Setup;

/// <summary>One project the agent a repository is is in on this machine, and where its broker is.</summary>
/// <param name="Project">The project's name, as the registry keys it.</param>
/// <param name="Endpoint">Where its broker listens, or null when this machine cannot say.</param>
public sealed record RepositoryInclusion(string Project, string? Endpoint);

/// <summary>
/// The agent the repository a command is run in is on this machine, and the projects it is in: what its adapter would be,
/// read the way the adapter reads it.
/// </summary>
/// <param name="Agent">Its whole name, the registry's role completed with this machine.</param>
/// <param name="Projects">Each project it is in, in order.</param>
/// <remarks>
/// <para>
/// <b>For the plugin's waiting hook, which cannot read the registry itself.</b> A repository's <c>.mcp.json</c> says only
/// which agent it is (SPEC.md §4.1.2); its name and its projects are this machine's, in the Agents registry. The hook is a
/// script in another language with none of the registry's rules, so it asks <c>parley waiting</c> from the repository and
/// this is how the tool finds whom to ask about. A second reader of the registry in Python would be a second set of rules
/// for which agent a folder is, and the first to drift would make a session deaf with nothing said.
/// </para>
/// <para>
/// <b>The same answer the adapter gives, or none.</b> The folder is found as the adapter finds it
/// (<see cref="LaunchConfiguration.Find"/>), a file from before the registry names nothing, an entry making a
/// <c>PARLEY_</c> setting the adapter refuses (<see cref="LaunchConfiguration.Refused"/>) names nothing, and a checkout whose identity
/// the registry holds at another folder is a copy and names nothing, so a copied file can never make a session report
/// another agent's mail.
/// </para>
/// </remarks>
public sealed record RepositoryAgent(AgentName Agent, IReadOnlyList<RepositoryInclusion> Projects)
{
    /// <summary>Reads the agent the repository containing a directory is on this machine.</summary>
    /// <param name="workingDirectory">Where the command is being run, or null.</param>
    /// <param name="registryPath">This machine's Agents registry, or null when none is known.</param>
    /// <param name="projects">The projects this machine describes, which say where an inclusion with no address is.</param>
    /// <param name="why">Why there is none, in words for a person, when the result is null.</param>
    /// <returns>The agent and its projects, or null when the folder is not an agent enrolled here.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="projects"/> is null.</exception>
    public static RepositoryAgent? Read(
        string? workingDirectory,
        string? registryPath,
        IReadOnlyList<ProjectSettings> projects,
        out string why)
    {
        ArgumentNullException.ThrowIfNull(projects);

        if (string.IsNullOrWhiteSpace(workingDirectory) || LaunchConfiguration.Find(workingDirectory) is not { } folder)
        {
            why = $"No {LaunchConfiguration.FileName} was found here, so this is not a checkout enrolled with Parley.";

            return null;
        }

        if (!LaunchConfiguration.TryRead(folder, out var declared, out var unreadable))
        {
            why = $"{Path.Combine(folder, LaunchConfiguration.FileName)} could not be read: {unreadable}";

            return null;
        }

        string? Held(AgentIdentity identity) =>
            !string.IsNullOrWhiteSpace(registryPath) && NodeCatalogue.TryReadFrom(registryPath, out var held, out _)
                ? held.NameAt(identity, folder)
                : null;

        if (declared.IsOld)
        {
            why = $"{Path.Combine(folder, LaunchConfiguration.FileName)} is from before the Agents registry. " +
                (Held(declared.Identity) is { } old ? $"Run 'parley repair {old}'." : "Run 'parley enroll --move'.");

            return null;
        }

        // The adapter's rule, read from the same list: the three settings it refuses to start from are in it too, and an
        // adapter that took no name has no mail for the hook to report.
        if (declared.Refused is { } set)
        {
            why = $"The '{LaunchConfiguration.EntryKey}' entry in {Path.Combine(folder, LaunchConfiguration.FileName)} " +
                $"sets {set}, which Parley refuses. " +
                (Held(declared.Identity) is { } refused
                    ? $"A person runs 'parley repair {refused}'."
                    : "A person removes it from the entry.");

            return null;
        }

        if (!declared.Identity.Known)
        {
            why = $"{Path.Combine(folder, LaunchConfiguration.FileName)} holds no {LaunchConfiguration.IdentityMember}, " +
                "so this checkout is not enrolled.";

            return null;
        }

        if (string.IsNullOrWhiteSpace(registryPath))
        {
            why = ProjectResolution.NoRegistry;

            return null;
        }

        if (!NodeCatalogue.TryReadFrom(registryPath, out var registry, out var problem))
        {
            why = $"This machine's Agents registry, {registryPath}, could not be read. {problem}";

            return null;
        }

        var identity = declared.Identity;

        if (registry.NameOf(identity) is not { } role
            || !LocalFolder.Same(registry.WorkspaceFor(identity), folder)
            || !MachineName.TryNameHere(role, out var agent))
        {
            why = $"This checkout ({folder}) is not an agent enrolled on this machine.";

            return null;
        }

        why = string.Empty;

        var inclusions = registry.ProjectsOf(identity)
            .OrderBy(each => each.Key, StringComparer.Ordinal)
            .Select(each => new RepositoryInclusion(
                each.Key,
                each.Value.Broker
                    ?? projects.FirstOrDefault(p => string.Equals(p.Name.Value, each.Key, StringComparison.Ordinal))?.Endpoint))
            .ToList();

        return new RepositoryAgent(agent, inclusions);
    }
}
