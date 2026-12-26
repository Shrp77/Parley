using Dapper;
using Microsoft.Data.Sqlite;
using Parley.Core;

namespace Parley.Store;

/// <summary>One step held under an open Request to the person (SPEC.md §5.3).</summary>
/// <param name="Line">The step.</param>
/// <param name="ResultExchange">The exchange whose Result handed it over, which names its group once it is opened.</param>
public sealed record HeldStep(string Line, long ResultExchange);

/// <summary>
/// The steps a Result handed over in order that are not asked for yet, and what a message tells their agent about them
/// (SPEC.md §5.3, §9.2).
/// </summary>
/// <param name="connection">The open, migrated database.</param>
/// <remarks>
/// A held step is no exchange: nobody owes it and nothing counts it. Every write here belongs to a write that opens or closes
/// an exchange, so each takes that transaction and none begins one. Storage refuses to close an exchange that still holds a
/// step, so a path that closes one and forgets its steps fails rather than losing them.
/// </remarks>
public sealed class HeldStepRepository(SqliteConnection connection)
{
    private readonly SqliteConnection _connection =
        connection ?? throw new ArgumentNullException(nameof(connection));

    /// <summary>Holds steps under an open exchange, after any it holds already.</summary>
    /// <param name="exchangeId">The exchange they wait for.</param>
    /// <param name="steps">The steps, in order.</param>
    /// <param name="transaction">The write that opened the exchange, or found it open.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>The steps there was no room for, past <see cref="ResultTodos.MostHeld"/>; normally none.</returns>
    /// <remarks>
    /// A step it holds already is not held a second time: an agent that sends the same Result again finds the first step open
    /// and would otherwise double every step after it.
    /// </remarks>
    public async Task<IReadOnlyList<HeldStep>> HoldAsync(
        long exchangeId,
        IReadOnlyList<HeldStep> steps,
        SqliteTransaction transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(steps);

        if (steps.Count == 0)
        {
            return [];
        }

        var held = (await RowsAsync([exchangeId], transaction, cancellationToken).ConfigureAwait(false)).ToList();
        var known = held.Select(row => row.Line).ToHashSet(StringComparer.Ordinal);
        var position = held.Count == 0 ? 0 : held[^1].Position;
        var rows = new List<object>(steps.Count);
        var over = new List<HeldStep>();

        foreach (var step in steps.Where(step => known.Add(step.Line)))
        {
            if (held.Count + rows.Count >= ResultTodos.MostHeld)
            {
                over.Add(step);
                continue;
            }

            position++;
            rows.Add(new { Exchange = exchangeId, Position = position, step.Line, step.ResultExchange });
        }

        await _connection.ExecuteAsync(
            new CommandDefinition(
                """
                INSERT INTO held_steps (exchange_id, position, line, result_exchange)
                VALUES (@Exchange, @Position, @Line, @ResultExchange);
                """,
                rows,
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return over;
    }

    /// <summary>Takes every step held under an exchange, which then holds none and may close.</summary>
    /// <param name="exchangeId">The exchange about to close.</param>
    /// <param name="transaction">The write that closes it.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>The steps, in order; empty when it held none.</returns>
    public async Task<IReadOnlyList<HeldStep>> TakeAsync(
        long exchangeId, SqliteTransaction? transaction, CancellationToken cancellationToken = default)
    {
        var rows = await RowsAsync([exchangeId], transaction, cancellationToken).ConfigureAwait(false);

        if (rows.Count > 0)
        {
            await _connection.ExecuteAsync(
                new CommandDefinition(
                    "DELETE FROM held_steps WHERE exchange_id = @Exchange;",
                    new { Exchange = exchangeId },
                    transaction,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        return [.. rows.Select(row => new HeldStep(row.Line, row.ResultExchange))];
    }

    /// <summary>The lines held under each of some exchanges.</summary>
    /// <param name="exchanges">The exchanges.</param>
    /// <param name="transaction">The transaction to read within, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>For each exchange that holds any, its lines in order.</returns>
    public async Task<ILookup<long, string>> LinesAsync(
        IReadOnlyCollection<long> exchanges, SqliteTransaction? transaction = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exchanges);

        var rows = exchanges.Count == 0
            ? []
            : await RowsAsync(exchanges, transaction, cancellationToken).ConfigureAwait(false);

        return rows.ToLookup(row => row.ExchangeId, row => row.Line);
    }

    /// <summary>Records on the message that ended an exchange what became of the steps its exchange held.</summary>
    /// <param name="messageId">The message that ended it, or that tells the agent it ended.</param>
    /// <param name="after">What became of them.</param>
    /// <param name="transaction">The write that ended it.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when it is recorded.</returns>
    /// <remarks>
    /// Kept with the message because the agent collects it later, when the steps themselves are gone. The message's own words
    /// are the person's or the broker's and say nothing of steps. On a message the agent sent itself it is what
    /// <c>read_exchange</c> gives an agent whose reply was lost.
    /// </remarks>
    public async Task NoteAsync(
        long messageId, StepsAfter after, SqliteTransaction? transaction, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(after);

        var lines = after.NextLine is { } next
            ? after.NotHandedOver.Prepend(next)
            : after.NotHandedOver;

        await _connection.ExecuteAsync(
            new CommandDefinition(
                """
                INSERT INTO step_notes (message_id, position, line, opened_exchange)
                VALUES (@Message, @Position, @Line, @Opened);
                """,
                lines.Select((line, at) => new
                {
                    Message = messageId,
                    Position = at + 1,
                    Line = line,
                    Opened = at == 0 ? after.NextExchange : null
                }),
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <summary>What a message tells its agent about the steps its exchange held.</summary>
    /// <param name="message">The message.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>What became of them, or <see langword="null"/> when the message says nothing of steps.</returns>
    public async Task<StepsAfter?> NotedAsync(Message message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        var rows = (await _connection.QueryAsync<NoteRow>(
            new CommandDefinition(
                """
                SELECT line AS Line, opened_exchange AS Opened
                  FROM step_notes
                 WHERE message_id = @Message
                 ORDER BY position;
                """,
                new { Message = message.Id },
                cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        return After(message.ExchangeId, rows);
    }

    /// <summary>What became of the steps held under an exchange, or under others a reply in it settled, when a message in it ended them.</summary>
    /// <param name="exchangeId">The exchange whose message carries the note.</param>
    /// <param name="transaction">The transaction to read within, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>What became of them, or <see langword="null"/> when no message in it says anything of steps.</returns>
    /// <remarks>
    /// One result for them all: only an exchange an agent opened holds steps, which one message ends, and only the person's own
    /// takes a reply that settles others.
    /// </remarks>
    public async Task<StepsAfter?> EndedInAsync(
        long exchangeId, SqliteTransaction? transaction, CancellationToken cancellationToken = default) =>
        After(exchangeId, [.. await _connection.QueryAsync<NoteRow>(
            new CommandDefinition(
                """
                SELECT n.line AS Line, n.opened_exchange AS Opened
                  FROM step_notes AS n
                  JOIN messages AS m ON m.id = n.message_id
                 WHERE m.exchange_id = @Exchange
                 ORDER BY n.message_id, n.position;
                """,
                new { Exchange = exchangeId },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false)]);

    private static StepsAfter? After(long exchangeId, IReadOnlyList<NoteRow> rows)
    {
        if (rows.Count == 0)
        {
            return null;
        }

        var next = rows.FirstOrDefault(row => row.Opened is not null);

        return new StepsAfter(
            exchangeId, next?.Opened, next?.Line, [.. rows.Where(row => row.Opened is null).Select(row => row.Line)]);
    }

    private async Task<IReadOnlyList<HeldRow>> RowsAsync(
        IReadOnlyCollection<long> exchanges, SqliteTransaction? transaction, CancellationToken cancellationToken) =>
        [.. await _connection.QueryAsync<HeldRow>(
            new CommandDefinition(
                """
                SELECT exchange_id AS ExchangeId, position AS Position, line AS Line, result_exchange AS ResultExchange
                  FROM held_steps
                 WHERE exchange_id IN @Exchanges
                 ORDER BY exchange_id, position;
                """,
                new { Exchanges = exchanges },
                transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false)];

    private sealed class HeldRow
    {
        public long ExchangeId { get; init; }

        public long Position { get; init; }

        public string Line { get; init; } = string.Empty;

        public long ResultExchange { get; init; }
    }

    private sealed class NoteRow
    {
        public string Line { get; init; } = string.Empty;

        public long? Opened { get; init; }
    }
}
