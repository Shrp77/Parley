using Parley.Core;

namespace Parley.Client;

/// <summary>What holding an agent for a restart of Parley did in one project.</summary>
/// <param name="Project">The project.</param>
/// <param name="Changed">Whether nothing held it there before.</param>
/// <param name="Problem">Why it could not be done there, or null when it could.</param>
/// <param name="Named">The agent's name in this project, or null when the project could not be read (SPEC.md §4.1.1).</param>
public sealed record HeldIn(string Project, bool Changed, string? Problem, AgentName? Named = null);

/// <summary>What holding one agent did in every project that serves it.</summary>
/// <param name="Agent">The agent, by its name in the project it was found in.</param>
/// <param name="Projects">One entry per project.</param>
public sealed record HeldForRestart(AgentName Agent, IReadOnlyList<HeldIn> Projects);

/// <summary>What holding every agent of a project did.</summary>
/// <param name="Agents">One entry per agent that was held.</param>
/// <param name="Problem">Why the project's agents could not be read, so nothing was done, or null when they were read.</param>
/// <remarks>The problem is kept apart from an empty list, because "nobody needed holding" and "nobody was held" are opposites to a
/// person about to stop the broker.</remarks>
public sealed record ProjectHeldForRestart(IReadOnlyList<HeldForRestart> Agents, string? Problem);

/// <summary>Holds every agent while the broker restarts, so that no new work starts one, and lets them go when it is given up (SPEC.md §14).</summary>
/// <remarks>
/// <para>
/// <b>Never the person's stop.</b> The broker's next start ends this hold by itself, and an agent the person stopped is left as it is.
/// </para>
/// <para>
/// <b>The command loops, not the broker.</b> A broker knows one project, and one process serves every project an agent is in
/// (SPEC.md §11.6): held in one only, the next project's work would start it again.
/// </para>
/// </remarks>
public static class RestartHold
{
    /// <summary>Holds every agent a project lists, in every project that serves each.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="project">The project whose agents they are.</param>
    /// <param name="cancellationToken">Cancels the calls.</param>
    /// <returns>One entry per agent, and why the project could not be read when it could not.</returns>
    /// <remarks>
    /// The person's seat and the facilitator are left out: no node starts either. A retired agent is left out too, since nothing wakes
    /// it. Where a move of its repository stands it is held already, but a project the move has not reached can start it, and one that
    /// cannot be read may be such a project, so it is named.
    /// </remarks>
    public static async Task<ProjectHeldForRestart> HoldAllAsync(
        BrokerDirectory directory, string project, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(directory);

        if (directory.Find(project) is not { } settings)
        {
            return new ProjectHeldForRestart([], $"This machine has no project named '{project}'.");
        }

        var read = await AgentProjects.RegistryAsync(directory, settings, cancellationToken).ConfigureAwait(false);

        if (read.Value is not { } registry)
        {
            return new ProjectHeldForRestart([], read.Problem ?? "This project's broker did not answer.");
        }

        var held = new List<HeldForRestart>();

        foreach (var row in registry
            .Where(a => a.Status == AgentStatus.Active && !a.Facilitator && !PersonSeat.Is(a.Name))
            .Where(a => a.Move is not null || !a.Held))
        {
            var (serving, unreachable) = await AgentProjects.ServedByAsync(directory, settings, registry, row, cancellationToken)
                .ConfigureAwait(false);
            var projects = unreachable.Select(one => new HeldIn(one.Project, false, one.Problem)).ToList();

            foreach (var (name, named) in serving.Where(at => !at.Moving))
            {
                projects.Add(await HoldAsync(directory, name, named, cancellationToken).ConfigureAwait(false));
            }

            if (projects.Count > 0)
            {
                held.Add(new HeldForRestart(row.Name, [.. projects.OrderBy(p => p.Project, StringComparer.Ordinal)]));
            }
        }

        return new ProjectHeldForRestart(held, null);
    }

    private static async Task<HeldIn> HoldAsync(BrokerDirectory directory, string project, AgentName named, CancellationToken cancellationToken)
    {
        // Read again since it was listed, and a directory that follows the disk may not find it in the instant its file is replaced.
        if (directory.Find(project) is not { } settings)
        {
            return new HeldIn(project, false, "Its project could not be read just now.", named);
        }

        // Under this project's own name for it: a broker knows the agent by nothing else.
        var done = await BrokerDirectory.ReadAsync(async () =>
            await new BrokerClient(directory.ClientFor(settings)).HoldAsync(named, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

        return new HeldIn(project, done.Value is { Changed: true }, done.Value is null ? done.Problem : null, named);
    }

    /// <summary>Takes back what was held, in the projects where it was, and in no other.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="made">What was held.</param>
    /// <param name="only">The only projects to ask, or null for every one it was held in.</param>
    /// <param name="silent">Projects known not to answer, which are reported and not asked, or null.</param>
    /// <param name="cancellationToken">Cancels the calls.</param>
    /// <returns>Where it still stands, or may; null when there was nothing of it to take back.</returns>
    /// <remarks>
    /// One project that has gone silent does not keep the rest from being asked. Where the answer was lost it may have been held, or the
    /// person's own stop may have stood there before, so that project is reported and not asked.
    /// </remarks>
    public static async Task<IReadOnlyList<HeldIn>?> UndoAsync(
        BrokerDirectory directory, HeldForRestart made, IReadOnlyList<string>? only = null, IReadOnlyList<string>? silent = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(made);

        var mine = made.Projects
            .Where(p => p.Changed || (p.Problem is not null && p.Named is not null))
            .Where(p => only is null || only.Contains(p.Project, StringComparer.Ordinal))
            .ToList();
        var left = new List<HeldIn>();

        foreach (var each in mine)
        {
            if (!each.Changed
                || silent?.Contains(each.Project, StringComparer.Ordinal) == true
                || directory.Find(each.Project) is not { } settings
                || !await LetGoAsync(directory, settings, each.Named ?? made.Agent, cancellationToken).ConfigureAwait(false))
            {
                left.Add(each);
            }
        }

        return mine.Count == 0 ? null : left;
    }

    private static async Task<bool> LetGoAsync(
        BrokerDirectory directory, ProjectSettings project, AgentName agent, CancellationToken cancellationToken)
    {
        // Being moved since, which took the hold over (SPEC.md §14): the agent is still held.
        if ((await AgentProjects.RegistryAsync(directory, project, cancellationToken).ConfigureAwait(false)).Value?.Any(a => a.Name == agent && a.Move is not null) == true)
        {
            return false;
        }

        var released = await BrokerDirectory.ReadAsync(async () =>
            await new BrokerClient(directory.ClientFor(project)).ReleaseAsync(agent, cancellationToken).ConfigureAwait(false))
            .ConfigureAwait(false);

        if (!released.Reachable || released.Value)
        {
            return released.Reachable;
        }

        // Nothing to take back: somebody did already, or the agent was renamed since and is held under its new name.
        return (await AgentProjects.RegistryAsync(directory, project, cancellationToken).ConfigureAwait(false)).Value is { } registry
            && registry.Any(a => a.Name == agent && !a.Held);
    }
}
