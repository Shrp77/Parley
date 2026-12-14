using Parley.Core;

namespace Parley.Client.Views;

/// <summary>Finds a turn another project asked for, running now, of an agent this one shows.</summary>
/// <remarks>
/// <para>
/// <b>One process serves an agent in every project it is in, and a turn is reported only to the project that asked for it</b>
/// (SPEC.md §11.6). An agent started by one project collects and answers another's messages in the same turn, and that other
/// project's page showed nothing at all happening (the person, exchange #225).
/// </para>
/// <para>
/// <b>Only a running turn is taken</b>, never how another project's last one ended: whether an agent stopped with work still
/// owed here is judged by what it collected here.
/// </para>
/// </remarks>
public static class TurnsElsewhere
{
    /// <summary>How long the other projects are waited for, all together, so one that is down costs a page a second at most.</summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(1);

    /// <summary>The registry, with each running turn the other projects report of an agent that owes an answer in a conversation.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="here">The project the conversation is in.</param>
    /// <param name="registry">Its registry, or null when it could not be read.</param>
    /// <param name="export">The conversation.</param>
    /// <param name="waiting">The project's wait-for graph.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The registry, unchanged where there was nothing to find or nobody said.</returns>
    public static async Task<IReadOnlyList<AgentRecord>?> AddAsync(
        BrokerDirectory directory,
        ProjectSettings here,
        IReadOnlyList<AgentRecord>? registry,
        ConversationExport export,
        IReadOnlyList<WaitingEdge> waiting,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(export);
        ArgumentNullException.ThrowIfNull(waiting);

        var open = export.Exchanges
            .Where(exchange => exchange.State == ExchangeState.Open)
            .Select(exchange => exchange.ExchangeId)
            .ToHashSet();

        return registry is null
            ? null
            : await AddAsync(
                directory, here, registry,
                waiting.Where(edge => open.Contains(edge.ExchangeId)).Select(edge => edge.WaitedOn).ToHashSet(),
                cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The registry, with each running turn the other projects report of any agent in it: what a list of them shows.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="here">The project listed.</param>
    /// <param name="registry">Its registry.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The registry, unchanged where there was nothing to find or nobody said.</returns>
    public static Task<IReadOnlyList<AgentRecord>> AddAsync(
        BrokerDirectory directory,
        ProjectSettings here,
        IReadOnlyList<AgentRecord> registry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(registry);

        return AddAsync(directory, here, registry, Everybody(registry), cancellationToken);
    }

    /// <summary>The registry, with each running turn the other projects report of an agent that owes an answer here.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="here">The project the answers are owed in.</param>
    /// <param name="registry">Its registry.</param>
    /// <param name="owing">Who owes an answer in it.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The registry, unchanged where there was nothing to find or nobody said.</returns>
    public static async Task<IReadOnlyList<AgentRecord>> AddAsync(
        BrokerDirectory directory,
        ProjectSettings here,
        IReadOnlyList<AgentRecord> registry,
        IReadOnlySet<AgentName> owing,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(here);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(owing);

        if (!registry.Any(row => Sought(row, owing)))
        {
            return registry;
        }

        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(Patience);

        var reads = directory.Projects
            .Where(project => project.Name != here.Name)
            .Select(project => RegistryOfAsync(directory, project, patience.Token))
            .ToList();

        var elsewhere = await Task.WhenAll(reads).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        return Merge(registry, owing, [.. elsewhere.SelectMany(rows => rows)]);
    }

    /// <summary>Puts the running turns other projects report on this project's rows, for a surface that has read them all.</summary>
    /// <param name="registry">This project's registry.</param>
    /// <param name="elsewhere">Every other project's rows.</param>
    /// <returns>The registry in its own order, each row its own but for the turn.</returns>
    public static IReadOnlyList<AgentRecord> Merge(IReadOnlyList<AgentRecord> registry, IReadOnlyList<AgentRecord> elsewhere)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(elsewhere);

        return Merge(registry, Everybody(registry), elsewhere);
    }

    /// <summary>Puts the running turns of other projects' rows on this project's, where they are the same agent.</summary>
    /// <param name="registry">This project's registry.</param>
    /// <param name="wanted">Whose turns are looked for.</param>
    /// <param name="elsewhere">Every other project's rows.</param>
    /// <returns>The registry in its own order, each row its own but for the turn.</returns>
    internal static IReadOnlyList<AgentRecord> Merge(
        IReadOnlyList<AgentRecord> registry,
        IReadOnlySet<AgentName> wanted,
        IReadOnlyList<AgentRecord> elsewhere)
    {
        // The earliest, so the same turn reads the same at every look however the projects are ordered.
        var running = elsewhere
            .Where(row => !row.OpenOutside && row.Turns?.RunningSince is not null)
            .GroupBy(WorkNow.Key, StringComparer.Ordinal)
            .ToDictionary(rows => rows.Key, rows => rows.Min(row => row.Turns!.RunningSince), StringComparer.Ordinal);

        return
        [
            .. registry.Select(row => Sought(row, wanted) && running.TryGetValue(WorkNow.Key(row), out var since)
                ? row with { Turns = (row.Turns ?? TurnStanding.Unreported) with { Reported = true, RunningSince = since } }
                : row),
        ];
    }

    private static HashSet<AgentName> Everybody(IReadOnlyList<AgentRecord> registry) => registry.Select(row => row.Name).ToHashSet();

    /// <summary>Whether an agent's turn is looked for, it is attached here, and is not known to be working.</summary>
    /// <remarks>
    /// Attached here, because a process that has not joined this project cannot answer it in the turn it has: it reads as its
    /// own presence says, on every surface alike.
    /// </remarks>
    private static bool Sought(AgentRecord row, IReadOnlySet<AgentName> wanted) =>
        wanted.Contains(row.Name) && !PersonSeat.Is(row.Name) && !row.OpenOutside
        && row.Presence == AgentPresence.Running && row.Turns?.RunningSince is null;

    /// <summary>One project's registry, or nothing when it did not answer in time.</summary>
    private static async Task<IReadOnlyList<AgentRecord>> RegistryOfAsync(
        BrokerDirectory directory, ProjectSettings project, CancellationToken cancellationToken)
    {
        try
        {
            var read = await BrokerDirectory.ReadAsync(async () =>
                await new BrokerClient(directory.ClientFor(project))
                    .RegistryAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

            return read.Value ?? [];
        }
        catch (OperationCanceledException)
        {
            return [];
        }
    }
}
