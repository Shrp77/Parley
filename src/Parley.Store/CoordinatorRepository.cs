using Dapper;
using Microsoft.Data.Sqlite;
using Parley.Core;

namespace Parley.Store;

/// <summary>Why naming a coordinator was refused (SPEC.md §5.7).</summary>
public enum CoordinatorRefusal
{
    /// <summary>It was named.</summary>
    None,

    /// <summary>Nothing is registered under that name.</summary>
    NotRegistered,

    /// <summary>The agent is retired.</summary>
    Retired,

    /// <summary>The person's own seat, who does not send themselves the merge.</summary>
    Person,

    /// <summary>Parley, which receives nobody's work.</summary>
    Facilitator,
}

/// <summary>The project's coordinator: the one agent the person named to merge roadmap check answers (SPEC.md §5.7).</summary>
/// <remarks>
/// <para>
/// <b>At most one, held by the table.</b> The row's key can only be 1, and the triggers refuse an agent that is retired,
/// the person or Parley, so a writer that skips these checks is refused by storage. The checks here exist to say why in
/// words a person can act on.
/// </para>
/// <para>
/// <b>Nothing an agent does reads this.</b> The coordinator is given no operation; the merge Request is the only thing
/// that reaches it.
/// </para>
/// </remarks>
/// <param name="connection">An open connection to the Parley database, already migrated.</param>
public sealed class CoordinatorRepository(SqliteConnection connection)
{
    private readonly SqliteConnection _connection =
        connection ?? throw new ArgumentNullException(nameof(connection));

    /// <summary>The coordinator, or <see langword="null"/> when none is named.</summary>
    /// <param name="transaction">A transaction to join, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The agent.</returns>
    public async Task<AgentName?> GetAsync(SqliteTransaction? transaction = null, CancellationToken cancellationToken = default)
    {
        var name = await _connection.ExecuteScalarAsync<string?>(
            new CommandDefinition(
                "SELECT agent FROM coordinator WHERE id = 1;",
                transaction: transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return name is null ? null : AgentName.Create(name);
    }

    /// <summary>Names the coordinator, replacing any other.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="nowUtc">When it was named.</param>
    /// <param name="transaction">A transaction to join, or <see langword="null"/> to own one.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>Why it was refused, or <see cref="CoordinatorRefusal.None"/>.</returns>
    public async Task<CoordinatorRefusal> SetAsync(
        AgentName agent,
        DateTimeOffset nowUtc,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        using var scope = WriteScope.Begin(_connection, transaction);

        var row = (await _connection.QueryAsync<(string Role, string Status)>(
            new CommandDefinition(
                "SELECT role, status FROM agents WHERE name = @Name;",
                new { Name = agent.Value },
                scope.Transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var refusal = row switch
        {
            [] => CoordinatorRefusal.NotRegistered,
            [{ Role: PersonSeat.Role }] => CoordinatorRefusal.Person,
            [{ Role: Facilitation.Role }] => CoordinatorRefusal.Facilitator,
            [{ Status: not "active" }] => CoordinatorRefusal.Retired,
            _ => CoordinatorRefusal.None,
        };

        if (refusal == CoordinatorRefusal.None)
        {
            _ = await _connection.ExecuteAsync(
                new CommandDefinition(
                    """
                    INSERT INTO coordinator (id, agent, named_utc) VALUES (1, @Name, @When)
                    ON CONFLICT (id) DO UPDATE SET agent = excluded.agent, named_utc = excluded.named_utc
                     WHERE agent <> excluded.agent;
                    """,
                    new { Name = agent.Value, When = ExchangeRow.FormatTimestamp(nowUtc) },
                    scope.Transaction,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        scope.Complete();

        return refusal;
    }

    /// <summary>Clears the coordinator.</summary>
    /// <param name="transaction">A transaction to join, or <see langword="null"/> to own one.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>Whether one was named.</returns>
    public async Task<bool> ClearAsync(SqliteTransaction? transaction = null, CancellationToken cancellationToken = default) =>
        await _connection.ExecuteAsync(
            new CommandDefinition(
                "DELETE FROM coordinator;",
                transaction: transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false) > 0;
}
