using Parley.Core;

namespace Parley.Client.Views;

/// <summary>One project's registry, read beside another's.</summary>
/// <param name="Project">The project.</param>
/// <param name="Agents">Its rows, or null when it could not be read.</param>
public sealed record ProjectRows(string Project, IReadOnlyList<AgentRecord>? Agents);

/// <summary>A project's rows, with what the other projects said of the same agents.</summary>
/// <param name="Rows">The project's rows, each with the turn another project reports for it.</param>
/// <param name="Projects">Every project read, the one asked about first, each with its own rows as read; only that one
/// when no other was asked.</param>
/// <param name="Unlisted">Whether the list of projects left one out because it could not be read.</param>
public sealed record RowsEverywhere(IReadOnlyList<AgentRecord> Rows, IReadOnlyList<ProjectRows> Projects, bool Unlisted);

/// <summary>Finds a turn another project asked for, running now, of an agent this one shows.</summary>
/// <remarks>
/// <para>
/// <b>One process serves an agent in every project it is in, and a turn is reported only to the project that asked for it</b>
/// (SPEC.md §11.6). An agent started by one project collects and answers another's messages in the same turn, and that other
/// project's page showed nothing at all happening (the person, exchange #225).
/// </para>
/// <para>
/// <b>Every agent attached here is looked for, whatever it owes</b>, so no two surfaces say different things about one agent.
/// </para>
/// <para>
/// <b>Only a running turn is taken</b>, never how another project's last one ended: whether an agent stopped with work still
/// owed here is judged by what it collected here.
/// </para>
/// </remarks>
public static class TurnsElsewhere
{
    /// <summary>How long the other projects are waited for, all together, so one that is down costs this read a second at
    /// most. The terminal's read of the other projects for Claude's banners (<see cref="RunnerReading.Glance"/>) is given the
    /// same: on the agents pane's refresh the two run together, so a project that is down costs a second; on opening a
    /// project they run one after the other, so it costs two.</summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(1);

    /// <summary>A project's rows, with each running turn the other projects report of the same agents.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="here">The project the rows are from.</param>
    /// <param name="rows">The rows a surface is about to show.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The rows, unchanged where there was nothing to find or nobody said.</returns>
    public static async Task<IReadOnlyList<AgentRecord>> AddAsync(
        BrokerDirectory directory,
        ProjectSettings here,
        IReadOnlyList<AgentRecord> rows,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);

        return rows.Any(Sought)
            ? (await ReadAsync(directory, here, rows, cancellationToken).ConfigureAwait(false)).Rows
            : rows;
    }

    /// <summary>The agents another project says are in a turn, to tell this project's broker, which cannot know it.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="here">The project asked about.</param>
    /// <param name="registry">Reads its rows; it is not caught when it throws.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>Their names, for <see cref="ArchiveChoice.WorkingElsewhere"/> and a listing.</returns>
    public static async Task<IReadOnlyList<AgentName>> NamesAsync(
        BrokerDirectory directory,
        ProjectSettings here,
        Func<CancellationToken, Task<IReadOnlyList<AgentRecord>>> registry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(registry);

        var rows = await registry(cancellationToken).ConfigureAwait(false);

        return Names(rows, await AddAsync(directory, here, rows, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>The agents whose turn came from another project.</summary>
    /// <param name="read">The rows as this project's broker gave them.</param>
    /// <param name="added">The same rows from <see cref="Merge"/>.</param>
    /// <returns>Their names.</returns>
    public static IReadOnlyList<AgentName> Names(IReadOnlyList<AgentRecord> read, IReadOnlyList<AgentRecord> added)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(added);

        var here = read.Where(row => row.Turns?.RunningSince is not null).Select(row => row.Name).ToHashSet();

        return [.. added.Where(row => row.Turns?.RunningSince is not null && !here.Contains(row.Name)).Select(row => row.Name)];
    }

    /// <summary>The same, keeping what each project said, for a surface that must know more of an agent than its turn.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="here">The project the rows are from.</param>
    /// <param name="rows">The rows a surface is about to show.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The rows, and every project's own.</returns>
    /// <remarks>Reads every other project, whether or not any row has a turn to look for.</remarks>
    public static async Task<RowsEverywhere> ReadAsync(
        BrokerDirectory directory,
        ProjectSettings here,
        IReadOnlyList<AgentRecord> rows,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(here);
        ArgumentNullException.ThrowIfNull(rows);

        var look = directory.Read();

        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(Patience);

        var reads = look.Projects
            .Where(project => project.Name != here.Name)
            .Select(project => RegistryOfAsync(directory, project, patience.Token))
            .ToList();

        var elsewhere = await Task.WhenAll(reads).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        return new RowsEverywhere(
            Merge(rows, [.. elsewhere.SelectMany(others => others.Agents ?? [])]),
            [new ProjectRows(here.Name.Value, rows), .. elsewhere],
            look.Problem is not null);
    }

    /// <summary>Puts the running turns other projects report on this project's rows, where they are the same agent.</summary>
    /// <param name="rows">This project's rows.</param>
    /// <param name="elsewhere">Every other project's rows.</param>
    /// <returns>The rows in their own order, each its own but for the turn.</returns>
    public static IReadOnlyList<AgentRecord> Merge(IReadOnlyList<AgentRecord> rows, IReadOnlyList<AgentRecord> elsewhere)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(elsewhere);

        // The earliest, so the same turn reads the same at every look however the projects are ordered.
        var running = elsewhere
            .Where(row => !row.OpenOutside && row.Turns?.RunningSince is not null)
            .GroupBy(WorkNow.Key, StringComparer.Ordinal)
            .ToDictionary(same => same.Key, same => same.Min(row => row.Turns!.RunningSince), StringComparer.Ordinal);

        return
        [
            .. rows.Select(row => running.TryGetValue(WorkNow.Key(row), out var since) && since is { } began
                ? AgentAtWork.WithTurnElsewhere(row, began)
                : row),
        ];
    }

    /// <summary>Whether an agent is attached here and not known to be working.</summary>
    /// <remarks>
    /// Attached here, because a process that has not joined this project cannot answer it in the turn it has: it reads as its
    /// own presence says, on every surface alike.
    /// </remarks>
    private static bool Sought(AgentRecord row) => AgentAtWork.MayTurnElsewhere(row);

    /// <summary>One project's registry, or nothing when it did not answer in time.</summary>
    private static async Task<ProjectRows> RegistryOfAsync(
        BrokerDirectory directory, ProjectSettings project, CancellationToken cancellationToken)
    {
        try
        {
            var read = await BrokerDirectory.ReadAsync(async () =>
                await new BrokerClient(directory.ClientFor(project))
                    .RegistryAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

            return new ProjectRows(project.Name.Value, read.Value);
        }
        catch (OperationCanceledException)
        {
            return new ProjectRows(project.Name.Value, null);
        }
    }
}
