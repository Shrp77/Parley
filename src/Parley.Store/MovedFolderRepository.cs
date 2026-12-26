using System.Globalization;
using Dapper;
using Microsoft.Data.Sqlite;
using Parley.Core;

namespace Parley.Store;

/// <summary>A move that stands on an agent's row.</summary>
/// <param name="Agent">The agent.</param>
/// <param name="Started">When the person started it.</param>
/// <param name="From">The folder it is leaving, as its machine's Agents registry had it.</param>
/// <param name="StaysStopped">Whether the agent is still stopped when it ends, because the person stopped it.</param>
public sealed record StoredMove(AgentName Agent, DateTimeOffset Started, string From, bool StaysStopped = false);

/// <summary>When an agent's folder was first found missing, and a person's move of it (SPEC.md §14).</summary>
/// <param name="connection">The store.</param>
/// <remarks>
/// Both are columns of the agent's row, beside why it is held: a rename carries them and a purge takes them with nothing else to teach.
/// </remarks>
public sealed class MovedFolderRepository(SqliteConnection connection)
{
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

    /// <summary>Starts a move: the agent is held until it ends, unless the person has stopped it.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="from">The folder it is leaving.</param>
    /// <param name="nowUtc">Now.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>The move, or null if one stands already or the agent is retired, unknown or no agent of a node's.</returns>
    /// <remarks>
    /// The hold outlasts a start of the broker: the person may well restart the machine between the two. It takes the place of a safe
    /// restart's, which would end too soon. Written and answered by one statement, so a caller that gives up can't leave a move
    /// written that the broker never heard of.
    /// </remarks>
    public async Task<StoredMove?> BeginAsync(
        AgentName agent, string from, DateTimeOffset nowUtc, CancellationToken cancellationToken = default)
    {
        var heldFor = await _connection.ExecuteScalarAsync<string?>(
            new CommandDefinition(
                "UPDATE agents SET moving_utc = @Now, moving_from = @From, held_run = NULL, "
                + "held_utc = CASE WHEN held_for IS 'person' THEN held_utc ELSE @Now END, "
                + "held_for = CASE WHEN held_for IS 'person' THEN 'person' ELSE 'move' END "
                + "WHERE name = @Name AND moving_utc IS NULL AND status <> 'retired' "
                + "AND adapter NOT IN ('parley-console', 'parley-facilitator') RETURNING held_for;",
                new { Now = Stamp(nowUtc), From = from, Name = agent.Value },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return heldFor is null ? null : new StoredMove(agent, nowUtc, from, StaysStopped: heldFor == "person");
    }

    /// <summary>Ends a move, finished or cancelled, and the hold it made.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>Whether one stood, and whether the agent is still stopped, by the person.</returns>
    /// <remarks>
    /// The start that the move put off is recorded as owed, which is no hold, until it has been asked for
    /// (<see cref="AgentRepository.ClearOwedAsync"/>), so a broker that stops in between still owes it.
    /// </remarks>
    public async Task<(bool Ended, bool Stopped)> EndAsync(AgentName agent, CancellationToken cancellationToken = default)
    {
        var stopped = await _connection.ExecuteScalarAsync<long?>(
            new CommandDefinition(
                "UPDATE agents SET held_for = CASE WHEN held_for IS 'move' THEN 'owed' ELSE held_for END, "
                + "moving_utc = NULL, moving_from = NULL "
                + "WHERE name = @Name AND moving_utc IS NOT NULL RETURNING held_for IS 'person';",
                new { Name = agent.Value },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return (stopped is not null, stopped is 1);
    }

    /// <summary>Every move that stands.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The moves.</returns>
    public async Task<IReadOnlyList<StoredMove>> AllAsync(CancellationToken cancellationToken = default)
    {
        var rows = await _connection.QueryAsync<(string Name, string Started, string From, bool Stopped)>(
            new CommandDefinition(
                "SELECT name, moving_utc, moving_from, held_for IS 'person' FROM agents WHERE moving_utc IS NOT NULL ORDER BY name;",
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. rows.Select(row => new StoredMove(AgentName.Create(row.Name), Read(row.Started)!.Value, row.From, row.Stopped))];
    }

    private static string Stamp(DateTimeOffset at) =>
        at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static DateTimeOffset? Read(string? at) =>
        DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var read) ? read : null;
}
