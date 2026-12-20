using Grpc.Core;
using Parley.Client.Views;
using Parley.Core;

namespace Parley.Client;

/// <summary>What starting or cancelling a move did in one project.</summary>
/// <param name="Project">The project.</param>
/// <param name="Changed">Whether a move was started there, or one that stood was ended.</param>
/// <param name="Problem">Why it could not be done there, or null when it could.</param>
public sealed record MovedIn(string Project, bool Changed, string? Problem);

/// <summary>What starting or cancelling a move did, in every project that lists the agent.</summary>
/// <param name="Agent">The agent, by its name in the project the person acted in.</param>
/// <param name="Projects">One entry per project.</param>
public sealed record RepositoryMoveOutcome(AgentName Agent, IReadOnlyList<MovedIn> Projects)
{
    /// <summary>Gets whether it was done in every project.</summary>
    public bool Complete => Projects.Count > 0 && Projects.All(project => project.Problem is null);

    /// <summary>Gets whether it was done in any project.</summary>
    public bool Any => Projects.Any(project => project.Problem is null);

    /// <summary>Gets where it was not done and why, on one line; empty when it was done everywhere.</summary>
    public string NotDone => string.Join(' ', Projects
        .Where(project => project.Problem is not null)
        .Select(project => $"{project.Project}: {HistoryText.Neutralised(project.Problem!)}"));
}

/// <summary>What a person reads before they start a move.</summary>
/// <param name="Agent">The agent's row in the project in view.</param>
/// <param name="Projects">The projects that list it, in name order.</param>
/// <param name="Unread">The projects that could not be read, which may list it too.</param>
/// <param name="Owes">How many open exchanges wait on it, across the projects read.</param>
public sealed record MoveReach(AgentRecord Agent, IReadOnlyList<string> Projects, IReadOnlyList<string> Unread, int Owes)
{
    /// <summary>Gets the projects where the person has frozen it, which a move leaves frozen.</summary>
    public IReadOnlyList<string> FrozenIn { get; init; } = [];
}

/// <summary>Starts and cancels a move of an agent's repository in every project that lists the agent (SPEC.md §14).</summary>
/// <remarks>
/// The surface loops, not the broker, for the reasons <see cref="AgentFreezing"/> gives, whose reading of which projects serve the
/// agent this uses: a folder free in one project's eyes is not free while another's work can start the agent in it.
/// </remarks>
public static class AgentMoving
{
    /// <summary>Starts a move, or asks again for one that stands: each broker then has the agent stopped once its turn ends.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="project">The project the person acts in.</param>
    /// <param name="agent">The agent, by its name in that project.</param>
    /// <param name="cancellationToken">Cancels the acts.</param>
    /// <returns>What happened in each project.</returns>
    public static Task<RepositoryMoveOutcome> StartMoveAsync(
        BrokerDirectory directory, string project, AgentName agent, CancellationToken cancellationToken = default) =>
        ActAsync(directory, project, agent, (broker, named, token) => broker.StartMoveAsync(named, token), cancellationToken, WhereStarted);

    /// <summary>Cancels a move: the freeze it made is lifted, and the agent starts if work waits for it.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="project">The project the person acts in.</param>
    /// <param name="agent">The agent, by its name in that project.</param>
    /// <param name="cancellationToken">Cancels the acts.</param>
    /// <returns>What happened in each project.</returns>
    public static Task<RepositoryMoveOutcome> CancelMoveAsync(
        BrokerDirectory directory, string project, AgentName agent, CancellationToken cancellationToken = default) =>
        ActAsync(directory, project, agent, (broker, named, token) => broker.CancelMoveAsync(named, token), cancellationToken);

    /// <summary>Reads what a move of an agent's repository would reach.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="project">The project the person acts in.</param>
    /// <param name="agent">The agent's row in that project.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The projects and what waits there.</returns>
    public static async Task<MoveReach> ReachAsync(
        BrokerDirectory directory, string project, AgentRecord agent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(agent);

        var (listing, unreachable) = await AgentFreezing.ServedByAsync(directory, project, agent.Name, cancellationToken).ConfigureAwait(false);
        var serving = WhereStarted(listing);
        var owes = await Task.WhenAll(serving.Select(async at => directory.Find(at.Project) is not { } settings
            ? 0
            : (await BrokerDirectory.ReadAsync(async () => WorkNow.Owes(
                await new BrokerClient(directory.ClientFor(settings)).WaitingAsync(cancellationToken).ConfigureAwait(false), at.Agent))
                .ConfigureAwait(false)).Value)).ConfigureAwait(false);

        return new MoveReach(
            agent,
            [.. serving.Select(at => at.Project).Order(StringComparer.Ordinal)],
            [.. unreachable.Select(one => one.Project).Order(StringComparer.Ordinal)],
            owes.Sum())
        {
            FrozenIn = [.. serving.Where(at => at.Frozen).Select(at => at.Project).Order(StringComparer.Ordinal)],
        };
    }

    // Without each project whose node does not start it, where there is nothing to stop. When it is every one, each says so itself.
    private static IReadOnlyList<ServedIn> WhereStarted(IReadOnlyList<ServedIn> serving) =>
        serving.All(at => at.NotStartedHere) ? serving : [.. serving.Where(at => !at.NotStartedHere)];

    private static async Task<RepositoryMoveOutcome> ActAsync(
        BrokerDirectory directory,
        string project,
        AgentName agent,
        Func<BrokerClient, AgentName, CancellationToken, Task<bool>> act,
        CancellationToken cancellationToken,
        Func<IReadOnlyList<ServedIn>, IReadOnlyList<ServedIn>>? among = null)
    {
        ArgumentNullException.ThrowIfNull(directory);

        var (serving, unreachable) = await AgentFreezing.ServedByAsync(directory, project, agent, cancellationToken).ConfigureAwait(false);
        var done = unreachable.Select(one => new MovedIn(one.Project, false, one.Problem)).ToList();

        foreach (var (name, named) in among?.Invoke(serving) ?? serving)
        {
            if (directory.Find(name) is not { } settings)
            {
                done.Add(new MovedIn(name, false, "Its project could not be read just now."));

                continue;
            }

            var answer = await BrokerDirectory.ReadAsync(async () =>
            {
                try
                {
                    return new MovedIn(name, await act(new BrokerClient(directory.ClientFor(settings)), named, cancellationToken).ConfigureAwait(false), null);
                }
                catch (RpcException refused) when (refused.StatusCode is StatusCode.FailedPrecondition or StatusCode.NotFound)
                {
                    // The broker's own sentence, which is written for the person: never "could not be read".
                    return new MovedIn(name, false, refused.Status.Detail);
                }
            }).ConfigureAwait(false);

            done.Add(answer.Value ?? new MovedIn(name, false, answer.Problem));
        }

        return new RepositoryMoveOutcome(agent, [.. done.OrderBy(one => one.Project, StringComparer.Ordinal)]);
    }
}
