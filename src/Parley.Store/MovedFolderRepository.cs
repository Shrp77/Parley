using System.Globalization;
using Dapper;
using Microsoft.Data.Sqlite;
using Parley.Core;

namespace Parley.Store;

/// <summary>A move that stands on an agent's row.</summary>
/// <param name="Agent">The agent.</param>
/// <param name="Started">When the person started it.</param>
/// <param name="From">The folder it is leaving, as its machine's Agents registry had it.</param>
/// <param name="StaysFrozen">Whether the agent is frozen when it ends: the person had frozen it before they started it.</param>
public sealed record StoredMove(AgentName Agent, DateTimeOffset Started, string From, bool StaysFrozen = false);

/// <summary>When an agent's folder was first found missing, and a person's move of it (SPEC.md §14).</summary>
/// <param name="connection">The store.</param>
/// <remarks>
/// Both are columns of the agent's row, beside its freeze: a rename carries them and a purge takes them with nothing else to teach.
/// </remarks>
public sealed class MovedFolderRepository(SqliteConnection connection)
{
    /// <summary>Whether the freeze that stands is none, or one an earlier run of the broker made and did not keep, which has lapsed.</summary>
    private const string NotFrozen = "(frozen_utc IS NULL OR (keep_frozen = 0 AND frozen_run IS NOT @Run))";

    /// <summary>Whether the freeze that stands goes when the move ends: the move made it, or it has lapsed.</summary>
    private const string Goes = "(moving_froze = 1 OR " + NotFrozen + ")";

    private readonly SqliteConnection _connection = connection ?? throw new ArgumentNullException(nameof(connection));

    /// <summary>Records that an agent's folder is missing, and answers when it was first found so.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="folder">The folder looked for.</param>
    /// <param name="nowUtc">Now.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>The first time that same folder was found missing, or null when the agent is not registered.</returns>
    public async Task<DateTimeOffset?> MissingAsync(
        AgentName agent, string folder, DateTimeOffset nowUtc, CancellationToken cancellationToken = default)
    {
        var since = await _connection.ExecuteScalarAsync<string?>(
            new CommandDefinition(
                "UPDATE agents SET "
                + "folder_missing_utc = CASE WHEN folder_missing_path IS @Folder THEN folder_missing_utc ELSE @Now END, "
                + "folder_missing_path = @Folder WHERE name = @Name RETURNING folder_missing_utc;",
                new { Folder = folder, Now = Stamp(nowUtc), Name = agent.Value },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return Read(since);
    }

    /// <summary>Forgets that an agent's folder was missing: its node has found it, or looks in another now.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>One if one was recorded, zero otherwise.</returns>
    public Task<int> FoundAsync(AgentName agent, CancellationToken cancellationToken = default) =>
        _connection.ExecuteAsync(
            new CommandDefinition(
                "UPDATE agents SET folder_missing_utc = NULL, folder_missing_path = NULL "
                + "WHERE name = @Name AND folder_missing_utc IS NOT NULL;",
                new { Name = agent.Value },
                cancellationToken: cancellationToken));

    /// <summary>Starts a move: the agent is frozen until it ends, unless the person had frozen it already.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="from">The folder it is leaving.</param>
    /// <param name="nowUtc">Now.</param>
    /// <param name="run">The run of the broker, as for a freeze (<see cref="AgentRepository.FreezeAsync"/>).</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>The move, or null if one stands already or the agent is retired, unknown or no agent of a node's.</returns>
    /// <remarks>
    /// The move's freeze is kept through a start of the broker: the person may well restart the machine between the two. Written and
    /// answered by one statement, so a caller that gives up can't leave a move written that the broker never heard of.
    /// </remarks>
    public async Task<StoredMove?> BeginAsync(
        AgentName agent, string from, DateTimeOffset nowUtc, string run, CancellationToken cancellationToken = default)
    {
        var froze = await _connection.ExecuteScalarAsync<long?>(
            new CommandDefinition(
                "UPDATE agents SET moving_utc = @Now, moving_from = @From, "
                + "moving_froze = CASE WHEN " + NotFrozen + " THEN 1 ELSE 0 END, "
                + "frozen_run = CASE WHEN " + NotFrozen + " THEN @Run ELSE frozen_run END, "
                + "keep_frozen = CASE WHEN " + NotFrozen + " THEN 1 ELSE keep_frozen END, "
                + "frozen_utc = CASE WHEN " + NotFrozen + " THEN @Now ELSE frozen_utc END "
                + "WHERE name = @Name AND moving_utc IS NULL AND status <> 'retired' "
                + "AND adapter NOT IN ('parley-console', 'parley-facilitator') RETURNING moving_froze;",
                new { Now = Stamp(nowUtc), From = from, Run = run, Name = agent.Value },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return froze is null ? null : new StoredMove(agent, nowUtc, from, StaysFrozen: froze == 0);
    }

    /// <summary>Ends a move, finished or cancelled, and lifts the freeze it made.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="run">The run of the broker.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>Whether one stood, and whether the agent is frozen now.</returns>
    /// <remarks>
    /// A freeze the person had made before stays. One they had not asked to keep, made under an earlier run, would have lapsed at
    /// the broker's start had the move not stood (<see cref="AgentRepository.LapsedAsync"/>), so it goes with the move.
    /// </remarks>
    public async Task<(bool Ended, bool Frozen)> EndAsync(
        AgentName agent, string run, CancellationToken cancellationToken = default)
    {
        var frozen = await _connection.ExecuteScalarAsync<long?>(
            new CommandDefinition(
                "UPDATE agents SET "
                + "frozen_run = CASE WHEN " + Goes + " THEN NULL ELSE frozen_run END, "
                + "keep_frozen = CASE WHEN " + Goes + " THEN 0 ELSE keep_frozen END, "
                + "frozen_utc = CASE WHEN " + Goes + " THEN NULL ELSE frozen_utc END, "
                + "moving_utc = NULL, moving_from = NULL, moving_froze = NULL "
                + "WHERE name = @Name AND moving_utc IS NOT NULL RETURNING frozen_utc IS NOT NULL;",
                new { Run = run, Name = agent.Value },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return (frozen is not null, frozen is 1);
    }

    /// <summary>Every move that stands.</summary>
    /// <param name="run">The run of the broker.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The moves.</returns>
    public async Task<IReadOnlyList<StoredMove>> AllAsync(string run, CancellationToken cancellationToken = default)
    {
        var rows = await _connection.QueryAsync<(string Name, string Started, string From, bool Goes)>(
            new CommandDefinition(
                "SELECT name, moving_utc, moving_from, " + Goes + " FROM agents WHERE moving_utc IS NOT NULL ORDER BY name;",
                new { Run = run },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. rows.Select(row => new StoredMove(AgentName.Create(row.Name), Read(row.Started)!.Value, row.From, !row.Goes))];
    }

    private static string Stamp(DateTimeOffset at) =>
        at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static DateTimeOffset? Read(string? at) =>
        DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var read) ? read : null;
}
