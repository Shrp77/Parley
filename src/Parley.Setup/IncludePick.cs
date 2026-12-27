using Parley.Core;

namespace Parley.Setup;

/// <summary>One agent a person ticked to add to a project, and whether it can be.</summary>
/// <param name="Name">The name ticked, as it was given.</param>
/// <param name="Agent">This machine's registry entry for it, when there is exactly one that can be used.</param>
/// <param name="Why">Why it cannot be included, or null when it can.</param>
public sealed record IncludePick(string Name, RegisteredAgent? Agent, string? Why)
{
    private const string SharedName = "More than one agent on this machine has that name. Include it on its own.";

    /// <summary>Whether one ticked name can be included in a project, by this machine's registry alone.</summary>
    /// <param name="name">The name ticked.</param>
    /// <param name="registered">What this machine's registry holds (<see cref="EnrollCommand.Registered"/>).</param>
    /// <param name="project">The project it is to join, or null while none is chosen.</param>
    /// <returns>The pick, with why not when it cannot be.</returns>
    /// <remarks>
    /// An agent on another machine is said and never included: no surface writes for an agent whose machine is not this one. Nor is one of
    /// several entries that share a name, since the name does not say which.
    /// </remarks>
    public static IncludePick Of(string name, IReadOnlyList<RegisteredAgent> registered, string? project)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(registered);

        if (!AgentName.TryCreate(name, out var agent))
        {
            return new IncludePick(name, null, "That is not an agent's name.");
        }

        if (!string.Equals(agent.Machine, MachineName.Current, StringComparison.Ordinal))
        {
            return new IncludePick(name, null, $"It is on another machine, {agent.Machine}. Include it from there: nothing is written here for another machine.");
        }

        return registered.Where(entry => string.Equals(entry.Name, agent.Role, StringComparison.Ordinal)).ToList() switch
        {
            [] => new IncludePick(name, null, "This machine's agent list has no agent of that name."),
            [{ Problem: { } problem }] => new IncludePick(name, null, $"This machine cannot use its entry: {problem}"),
            [{ Row: null }] => new IncludePick(name, null, "This machine cannot use its entry."),
            [var one] when project is not null && one.Projects.Contains(project, StringComparer.Ordinal) =>
                new IncludePick(name, one, $"It is already in {project}."),
            [var one] => new IncludePick(name, one, null),
            _ => new IncludePick(name, null, SharedName),
        };
    }
}
