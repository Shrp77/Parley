using Parley.Core;

namespace Parley.Client.Views;

/// <summary>What is known of the work still open in the archived conversations a list leaves out.</summary>
/// <param name="Open">How many of those seen hold work still open.</param>
/// <param name="CountedAll">Whether every archived one was seen, so <paramref name="Open"/> is exact.</param>
/// <remarks>
/// Archiving files a conversation out of the list and a message does not bring it back, and work two agents start in a
/// filed conversation reaches nobody's Inbox but theirs. So the line saying how many are archived also says how many
/// hold work, and says plainly when it could not see them all: a line that only gave the count would read as "none".
/// Null, where one is taken, means the count could not be read at all.
/// </remarks>
public sealed record ArchivedWork(int Open, bool CountedAll)
{
    /// <summary>The most listing pages read to count, so a list stays quick to draw.</summary>
    public const int MostPages = 10;

    /// <summary>Counts the archived conversations that hold work still open.</summary>
    /// <param name="broker">The project's broker.</param>
    /// <param name="participant">The list's filter, the one its archived count was made with.</param>
    /// <param name="archived">How many archived conversations the list left out.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>What was found, or null when the broker could not be read at all.</returns>
    /// <remarks>
    /// The broker lists most recently active first, so a filed conversation that took new work is near the front. It
    /// stops once it has seen as many archived ones as the list left out, or after <see cref="MostPages"/> pages, and a
    /// read that fails after the first keeps what was found and says it did not see them all.
    /// </remarks>
    public static async Task<ArchivedWork?> CountAsync(
        BrokerClient broker, AgentName? participant, int archived, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(broker);

        if (archived <= 0)
        {
            return new ArchivedWork(0, CountedAll: true);
        }

        int seen = 0, open = 0;
        string? next = null;

        for (var pages = 0; pages < MostPages; pages++)
        {
            var page = await BrokerDirectory.ReadAsync(async () =>
                await broker.ConversationsAsync(participant, pageToken: next, includeArchived: true, cancellationToken: cancellationToken)
                    .ConfigureAwait(false)).ConfigureAwait(false);

            if (page.Value is null)
            {
                return pages == 0 ? null : new ArchivedWork(open, CountedAll: false);
            }

            seen += page.Value.Items.Count(c => c.Archived);
            open += page.Value.Items.Count(c => c.Archived && c.HasOpenExchange);
            next = page.Value.NextPageToken;

            if (next is null || seen >= archived)
            {
                return new ArchivedWork(open, CountedAll: true);
            }
        }

        return new ArchivedWork(open, CountedAll: false);
    }
}
