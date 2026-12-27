using Parley.Client.Views;
using Parley.Core;

namespace Parley.Client;

/// <summary>A project that serves an agent, and the agent's name there.</summary>
/// <param name="Project">The project.</param>
/// <param name="Agent">The agent's name in that project, which need not be the name it has where the person acted (SPEC.md §4.1.1).</param>
public sealed record ServedIn(string Project, AgentName Agent)
{
    /// <summary>Gets whether a person's move of its repository stands there (SPEC.md §14).</summary>
    public bool Moving { get; init; }

    /// <summary>Gets whether something else than a move keeps it from being started there.</summary>
    public bool Held { get; init; }

    /// <summary>Gets whether its machine does not start it there (<see cref="AgentRecord.NotStartedHere"/>), so a move has nothing to stop there.</summary>
    public bool NotStartedHere { get; init; }
}

/// <summary>Finds the projects that serve one agent, and its name in each.</summary>
/// <remarks>
/// <para>
/// <b>The same agent is the same identity, never the same name.</b> A repository's identifier is the agent and its name is only
/// what a project shows (SPEC.md §4.1.1), so one checkout may be <c>inv@pc</c> in one project and <c>stock@pc</c> in another,
/// and two unrelated repositories may share a name in two projects. Each project's row is found by the identity and the machine
/// of the row where the person acted, and acted on under that project's own name (review, lens 2 run A on 5de89187).
/// </para>
/// <para>
/// A project that cannot be reached is reported, never skipped: it may serve the agent, and its broker may still be running.
/// </para>
/// </remarks>
public static class AgentProjects
{
    /// <summary>What a project this machine could not list is called where the ones not read are named: nothing read says its name.</summary>
    /// <remarks>It may serve the agent, and its broker goes on working while its file cannot be read.</remarks>
    public const string Unlisted = "A project";

    /// <summary>Projects not read, named in the middle of a sentence.</summary>
    /// <param name="unread">The projects, with <see cref="Unlisted"/> for any that could not be listed.</param>
    /// <returns>For example <c>a project and warehouse</c>.</returns>
    public static string Named(IReadOnlyList<string> unread)
    {
        ArgumentNullException.ThrowIfNull(unread);

        return RunnerHolds.Names([.. unread.Select(name => name == Unlisted ? "a project" : name)]);
    }

    /// <summary>The projects that serve the agent the person acts on in one project, and its name in each.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="project">The project the person acts in, whose registry says which agent this is.</param>
    /// <param name="agent">The agent, by its name in that project.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>
    /// The projects and the agent's name in each, and those that could not be read, with why. When the acting project cannot be
    /// read nothing else is asked: without its row there is no telling which agent elsewhere is this one.
    /// </returns>
    public static async Task<(IReadOnlyList<ServedIn> Serving, IReadOnlyList<(string Project, string Problem)> Unreachable)> ServedByAsync(
        BrokerDirectory directory, string project, AgentName agent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(directory);

        var acting = directory.Find(project);

        if (acting is null)
        {
            return ([], [(project, $"This machine has no project named '{project}'.")]);
        }

        var read = await RegistryAsync(directory, acting, cancellationToken).ConfigureAwait(false);

        if (read.Value is not { } registry)
        {
            return ([], [(acting.Name.Value, read.Problem ?? "it did not answer")]);
        }

        // Its row whatever its standing here, so an agent retired in this project is still found where it is active.
        return registry.FirstOrDefault(a => a.Name == agent) is { } row
            ? await ServedByAsync(directory, acting, registry, row, cancellationToken).ConfigureAwait(false)
            : ([], []);
    }

    internal static async Task<(IReadOnlyList<ServedIn> Serving, IReadOnlyList<(string Project, string Problem)> Unreachable)> ServedByAsync(
        BrokerDirectory directory,
        ProjectSettings acting,
        IReadOnlyList<AgentRecord> actingRegistry,
        AgentRecord row,
        CancellationToken cancellationToken)
    {
        var serving = new List<ServedIn>();
        var unreachable = new List<(string, string)>();

        // The list and its problem from one look: a project left out of it may serve the agent, and its broker still runs.
        var (projects, unlisted) = directory.Read();

        if (unlisted is { Length: > 0 })
        {
            unreachable.Add((Unlisted, unlisted));
        }

        foreach (var project in projects)
        {
            IReadOnlyList<AgentRecord>? registry = string.Equals(project.Name.Value, acting.Name.Value, StringComparison.Ordinal)
                ? actingRegistry
                : null;
            string? problem = null;

            if (registry is null)
            {
                var read = await RegistryAsync(directory, project, cancellationToken).ConfigureAwait(false);

                registry = read.Value;
                problem = read.Problem;
            }

            if (registry is null)
            {
                unreachable.Add((project.Name.Value, problem ?? "it did not answer"));
            }
            else if (registry.FirstOrDefault(a => a.Status == AgentStatus.Active && IsTheSameAgent(row, a)) is { } match)
            {
                serving.Add(new ServedIn(project.Name.Value, match.Name)
                {
                    Moving = match.Move is not null,
                    Held = match.Move?.StaysStopped ?? match.Held,
                    NotStartedHere = match.NotStartedHere,
                });
            }
        }

        return (serving, unreachable);
    }

    /// <summary>Whether a row in some project is the agent the person acted on.</summary>
    /// <param name="acted">The agent's row in the project the person acted in.</param>
    /// <param name="candidate">A row in some project.</param>
    /// <returns>Whether they are one agent.</returns>
    /// <remarks>
    /// The identity and the machine, because the same identifier on another machine is another agent (SPEC.md §4.1.1). A row
    /// with no identity was registered by an adapter that presented none, which registers by name alone; for that row the name
    /// is all there is to match on, so it is matched by name, knowing that a name may be another repository's elsewhere.
    /// </remarks>
    private static bool IsTheSameAgent(AgentRecord acted, AgentRecord candidate) =>
        acted.Identity.Known
            ? candidate.Identity == acted.Identity
              && string.Equals(candidate.Name.Machine, acted.Name.Machine, StringComparison.Ordinal)
            : candidate.Name == acted.Name;

    internal static Task<ProjectRead<IReadOnlyList<AgentRecord>>> RegistryAsync(
        BrokerDirectory directory, ProjectSettings project, CancellationToken cancellationToken) =>
        BrokerDirectory.ReadAsync(async () =>
            await new BrokerClient(directory.ClientFor(project)).RegistryAsync(cancellationToken).ConfigureAwait(false));
}
