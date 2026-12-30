using System.Runtime.CompilerServices;
using Grpc.Core;
using Parley.Core;

namespace Parley.Client.Finding;

/// <summary>Asks every project for what the person looks for, all at the same time (feature 084, FR-007).</summary>
/// <remarks>
/// No broker knows of another project (SPEC.md §4.1), so each is asked for itself and the answers are put together here, for
/// the web console and the terminal alike. Only operator reads are used: nothing is marked delivered and no seat is taken.
/// </remarks>
public static class FindReading
{
    /// <summary>How long one project is waited for.</summary>
    public static readonly TimeSpan Patience = Views.RunnerReading.ReadFor;

    /// <summary>Reads the projects one search has to ask.</summary>
    /// <param name="query">What is looked for.</param>
    /// <param name="projects">This machine's projects.</param>
    /// <returns>The one that is looked in; or those the numbers name; or all of them.</returns>
    public static IReadOnlyList<ProjectSettings> Asked(FindQuery query, IReadOnlyList<ProjectSettings> projects)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(projects);

        return query.Empty || query.Problem is not null ? []
            // A project that is named beside a number is asked even when another is looked in: it was typed.
            : [.. projects.Where(project => query.ByNumber
                ? query.Numbers.Any(number => IsIn(number, query, project.Name.Value))
                : query.Within is not { } within || string.Equals(within, project.Name.Value, StringComparison.Ordinal))];
    }

    /// <summary>Asks every project, and gives what is known after each answer.</summary>
    /// <param name="directory">This machine's projects.</param>
    /// <param name="query">What is looked for.</param>
    /// <param name="older">Where to go on in each project that has older messages, by its name; only those are asked. Null to begin.</param>
    /// <param name="brief">Whether the person is still typing.</param>
    /// <param name="atOnce">Whether to say who is asked before anybody has answered.</param>
    /// <param name="cancellationToken">Gives up, and stops the scans.</param>
    /// <returns>The result so far after each answer, and the last one with every project answered or named as missing. At least one.</returns>
    public static async IAsyncEnumerable<FindResult> AskProjectsAsync(
        BrokerDirectory directory,
        FindQuery query,
        IReadOnlyDictionary<string, long>? older = null,
        bool brief = false,
        bool atOnce = false,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(query);

        var (listed, unlisted) = directory.Read();
        var asked = Asked(query, listed);

        if (older is not null)
        {
            asked = [.. asked.Where(project => older.ContainsKey(project.Name.Value))];
        }

        var names = asked.Select(project => project.Name.Value).ToList();
        var answers = new List<ProjectFound>();
        var asking = asked
            .Select(project => OneAsync(directory, project, query, older?[project.Name.Value] ?? 0, brief, cancellationToken))
            .ToList();

        if (asking.Count == 0 || atOnce)
        {
            yield return new FindResult(query, names, answers, older is not null, unlisted);
        }

        while (asking.Count > 0)
        {
            var came = await Task.WhenAny(asking).ConfigureAwait(false);

            // Every answer that is there already comes with it, so four quick projects are one change on the screen and not four.
            foreach (var done in asking.Where(one => one == came || one.IsCompletedSuccessfully).ToList())
            {
                asking.Remove(done);
                answers.Add(await done.ConfigureAwait(false));
            }

            yield return new FindResult(query, names, answers, older is not null, unlisted);
        }
    }

    /// <summary>Asks one project.</summary>
    private static async Task<ProjectFound> OneAsync(
        BrokerDirectory directory, ProjectSettings project, FindQuery query, long before, bool brief, CancellationToken cancellationToken)
    {
        var name = project.Name.Value;

        using var guard = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        guard.CancelAfter(Patience);
        var token = guard.Token;

        // The guard inside gives why; what else can go wrong with an answer is held by the directory's own guard.
        var read = await BrokerDirectory.ReadAsync(async () =>
        {
            try
            {
                return await AnswerAsync(new BrokerClient(directory.ClientFor(project)), name, query, before, brief, token).ConfigureAwait(false);
            }
            catch (RpcException failure) when (!cancellationToken.IsCancellationRequested)
            {
                return Missed(name, failure.StatusCode switch
                {
                    StatusCode.Unavailable => FindMiss.NotRunning,
                    StatusCode.Unimplemented => FindMiss.Older,
                    _ => FindMiss.NoAnswer,
                });
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return Missed(name, FindMiss.NoAnswer);
            }
        }).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        return read.Value ?? Missed(name, FindMiss.NoAnswer);
    }

    private static async Task<ProjectFound> AnswerAsync(
        BrokerClient client, string project, FindQuery query, long before, bool brief, CancellationToken token)
    {
        if (query.ByNumber)
        {
            var found = await Task.WhenAll(query.Numbers
                .Where(number => IsIn(number, query, project))
                .Select(number => number.Exchange)
                .Distinct()
                .Select(number => client.FindAsync(FindAsk.Exchange(number), token))).ConfigureAwait(false);

            return new ProjectFound(project, FindMiss.None, FindPage.Nothing with { Lines = [.. found.SelectMany(page => page.Lines)] }, []);
        }

        // The agents' names are the registry's, which every page reads; going on is about older messages alone.
        var agents = before > 0 ? null : client.RegistryAsync(token);
        var page = await client.FindAsync(FindAsk.For(query.Words, before, brief), token).ConfigureAwait(false);
        var named = agents is null ? [] : await agents.ConfigureAwait(false);

        return new ProjectFound(project, FindMiss.None, page, [.. named
            .Where(agent => agent.Status != AgentStatus.Retired && !agent.Facilitator && !PersonSeat.Is(agent.Name))
            .Select(agent => agent.Name)
            .Where(agent => query.Words.All(word => HistoryText.AsciiLower(agent.Value).Contains(word, StringComparison.Ordinal)))]);
    }

    private static bool IsIn(FindNumber number, FindQuery query, string project) =>
        (number.Project ?? query.Within) is not { } within || string.Equals(within, project, StringComparison.Ordinal);

    private static ProjectFound Missed(string project, FindMiss why) => new(project, why, FindPage.Nothing, []);
}
