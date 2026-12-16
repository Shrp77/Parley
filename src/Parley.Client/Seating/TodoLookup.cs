using Parley.Core;

namespace Parley.Client.Seating;

/// <summary>Whether an exchange is a to-do (SPEC.md §5.3), read from the exchange itself.</summary>
/// <remarks>
/// <para>
/// <b>From its group, whoever owes the next move.</b> The broker counts the close of the person's last to-do as their yes to
/// a waiting poll (SPEC.md §5.0) by the exchange's group alone, so a check made from what waits on the person misses a to-do
/// the person has asked back on: the agent owes that move, and the close still votes (lens 1 and 3, exchange #251). A close
/// that must not vote asks this first.
/// </para>
/// <para>
/// Two operator reads: where the exchange is now, then that conversation's exchange states. An open to-do still holds the
/// Request that opened it, so its state is in the export.
/// </para>
/// </remarks>
public static class TodoLookup
{
    /// <summary>Whether the exchange is a to-do, open or ended.</summary>
    /// <param name="client">The project's broker.</param>
    /// <param name="exchangeId">The exchange, by number.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns><see langword="false"/> for an exchange that is not a to-do, or that the store does not have.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="client"/> is <see langword="null"/>.</exception>
    public static async Task<bool> IsTodoAsync(IParleyBrokerClient client, long exchangeId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);

        if (await client.LocateExchangeAsync(exchangeId, cancellationToken).ConfigureAwait(false) is not { } conversation)
        {
            return false;
        }

        var export = await client.ExportAsync(conversation, cancellationToken, latestOnly: true).ConfigureAwait(false);

        return ResultTodos.IsTodo(export.Exchanges.FirstOrDefault(e => e.ExchangeId == exchangeId)?.RequestGroup);
    }
}
