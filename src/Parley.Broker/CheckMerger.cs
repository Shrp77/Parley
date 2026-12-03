using System.Text;
using Microsoft.Data.Sqlite;
using Parley.Core;
using Parley.Store;

namespace Parley.Broker;

/// <summary>A roadmap check's merge the broker sent: the Request to the coordinator, in the person's name.</summary>
/// <param name="ConversationId">The check's conversation.</param>
/// <param name="ExchangeId">The merge Request's exchange.</param>
/// <param name="Coordinator">Who it went to, to be woken.</param>
public sealed record MergeSent(string ConversationId, long ExchangeId, AgentName Coordinator);

/// <summary>What became of asking for a check's merge now.</summary>
/// <param name="Sent">The merge, when it went.</param>
/// <param name="Problem">Why it did not, when that was the merge's own trouble.</param>
/// <param name="Refusal">Why it was not tried: no such check, merge off, or merged already.</param>
public sealed record MergeAttempt(MergeSent? Sent, CheckMergeProblem Problem, string? Refusal);

/// <summary>
/// Sends a roadmap check's merge to the project's coordinator once nothing the check asked is waited on (SPEC.md §5.7).
/// </summary>
/// <remarks>
/// <para>
/// <b>The person's Request, on the word they gave.</b> The person sent the check with the merge on and was shown the
/// words; this sends those words, then every answer quoted under its author's name, from the person's seat, attributed
/// <see cref="Responder.Merge"/>. That the answers are quoted unseen is a recorded reduction in the control (§16), decided
/// by the owner.
/// </para>
/// <para>
/// <b>Inside the transaction that ended the wait, and never at its cost.</b> A Result's transaction calls this, so a
/// merge needs no console open (FR-011). The Request is opened under a savepoint: a refusal, or storage refusing what
/// was written, rolls back the merge alone, records why, and leaves the Result standing, as a to-do never costs one.
/// </para>
/// <para>
/// <b>Admitted as any Request is</b>, under <see cref="BrokerOptions.ExchangePolicy"/>, so a merge gets no exemption from
/// the caps an agent's Request meets. The coordinator gets nothing from this but the Request.
/// </para>
/// </remarks>
/// <param name="connection">An open, migrated connection. Borrowed.</param>
/// <param name="options">The broker's options, for the exchange policy.</param>
internal sealed class CheckMerger(SqliteConnection connection, BrokerOptions options)
{
    private readonly SqliteConnection _connection = connection ?? throw new ArgumentNullException(nameof(connection));
    private readonly BrokerOptions _options = options ?? throw new ArgumentNullException(nameof(options));

    /// <summary>Sends every merge that is due and has not been tried, or only that check's.</summary>
    /// <param name="conversationId">One check's conversation, or <see langword="null"/> for every check.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="transaction">The transaction to join.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The merges sent.</returns>
    internal async Task<IReadOnlyList<MergeSent>> MergeDueAsync(
        string? conversationId,
        DateTimeOffset nowUtc,
        SqliteTransaction transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        var checks = new RoadmapCheckRepository(_connection);
        var sent = new List<MergeSent>();

        foreach (var due in await checks.DueAsync(conversationId, transaction, cancellationToken).ConfigureAwait(false))
        {
            var (merge, _) = await TrySendAsync(due, [], nowUtc, transaction, cancellationToken).ConfigureAwait(false);

            if (merge is not null)
            {
                sent.Add(merge);
            }
        }

        return sent;
    }

    /// <summary>Sends the check whose Request this exchange is, if that Request was the last it waited on.</summary>
    /// <param name="exchangeId">An exchange just closed.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="transaction">The transaction that closed it.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The merge, when one went.</returns>
    internal async Task<IReadOnlyList<MergeSent>> MergeAfterAsync(
        long exchangeId,
        DateTimeOffset nowUtc,
        SqliteTransaction transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        var check = await new RoadmapCheckRepository(_connection).CheckOfAsync(exchangeId, transaction, cancellationToken)
            .ConfigureAwait(false);

        return check is null ? [] : await MergeDueAsync(check, nowUtc, transaction, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Records a check the person just sent, and sends its merge at once if nothing it asked is still waited on.</summary>
    /// <param name="conversationId">The check's conversation, where its Requests went.</param>
    /// <param name="roadmapId">The roadmap asked about.</param>
    /// <param name="merge">Whether the coordinator merges the answers.</param>
    /// <param name="opening">The merge's words the person was shown; <see langword="null"/> when the merge is off.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>Why it was refused, and any merge sent.</returns>
    /// <remarks>
    /// One transaction, so an agent that answered between the sends and this is counted, and a check is never left recorded
    /// with its merge due and unsent.
    /// </remarks>
    internal async Task<(CheckRecordRefusal Refusal, IReadOnlyList<MergeSent> Merges)> BeginAsync(
        string conversationId,
        long roadmapId,
        bool merge,
        string? opening,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);

        using var scope = WriteScope.Begin(_connection, ambient: null);

        var person = await new AgentRepository(_connection).PersonAsync(scope.Transaction, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("This project has no person seat, so the person sent no check.");

        var refusal = await new RoadmapCheckRepository(_connection).RecordAsync(
            conversationId, roadmapId, merge, opening, person, nowUtc, scope.Transaction, cancellationToken).ConfigureAwait(false);

        IReadOnlyList<MergeSent> merges = refusal == CheckRecordRefusal.None
            ? await MergeDueAsync(conversationId, nowUtc, scope.Transaction, cancellationToken).ConfigureAwait(false)
            : [];

        scope.Complete();

        return (refusal, merges);
    }

    /// <summary>The person's Merge now, in a transaction of its own.</summary>
    /// <param name="conversationId">The check's conversation.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>What became of it.</returns>
    internal async Task<MergeAttempt> MergeNowAsync(
        string conversationId,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        using var scope = WriteScope.Begin(_connection, ambient: null);

        var attempt = await MergeNowAsync(conversationId, nowUtc, scope.Transaction, cancellationToken).ConfigureAwait(false);

        scope.Complete();

        return attempt;
    }

    /// <summary>The person's Merge now: sends the merge with the answers that are in, naming who has not answered.</summary>
    /// <param name="conversationId">The check's conversation.</param>
    /// <param name="nowUtc">The instant.</param>
    /// <param name="transaction">The transaction to join.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>What became of it.</returns>
    /// <remarks>Also how a merge that could not go is tried again, once the person has named a coordinator.</remarks>
    internal async Task<MergeAttempt> MergeNowAsync(
        string conversationId,
        DateTimeOffset nowUtc,
        SqliteTransaction transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);
        ArgumentNullException.ThrowIfNull(transaction);

        var check = await new RoadmapCheckRepository(_connection).GetAsync(conversationId, transaction, cancellationToken)
            .ConfigureAwait(false);

        if (check is null)
        {
            return new MergeAttempt(null, CheckMergeProblem.None, "That conversation holds no roadmap check.");
        }

        if (!check.Merge)
        {
            return new MergeAttempt(null, CheckMergeProblem.None,
                "This check was sent with the merge off. Merge its answers by hand, picking the agent.");
        }

        if (check.MergedExchange is { } merged)
        {
            return new MergeAttempt(null, CheckMergeProblem.None,
                $"This check was merged already, in exchange #{merged.ToString(System.Globalization.CultureInfo.InvariantCulture)}.");
        }

        var (sent, problem) = await TrySendAsync(conversationId, check.WaitingOn, nowUtc, transaction, cancellationToken)
            .ConfigureAwait(false);

        return new MergeAttempt(sent, problem, null);
    }

    private async Task<(MergeSent? Sent, CheckMergeProblem Problem)> TrySendAsync(
        string conversationId,
        IReadOnlyList<AgentName> notAnswered,
        DateTimeOffset nowUtc,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        var checks = new RoadmapCheckRepository(_connection);
        var problem = CheckMergeProblem.None;
        MergeSent? sent = null;

        var coordinator = await new CoordinatorRepository(_connection).GetAsync(transaction, cancellationToken).ConfigureAwait(false);
        var person = await new AgentRepository(_connection).PersonAsync(transaction, cancellationToken).ConfigureAwait(false);
        var open = await checks.TakesARequestAsync(conversationId, transaction, cancellationToken).ConfigureAwait(false);

        if (coordinator is not { } to || person is not { } from)
        {
            problem = CheckMergeProblem.NoCoordinator;
        }
        else if (!open)
        {
            problem = CheckMergeProblem.ConversationClosed;
        }
        else
        {
            var payload = await PayloadAsync(checks, conversationId, notAnswered, transaction, cancellationToken).ConfigureAwait(false);

            if (payload.Length > MessageLimits.MaxPayloadCharacters)
            {
                problem = CheckMergeProblem.TooLong;
            }
            else
            {
                (sent, problem) = await OpenAsync(conversationId, from, to, payload, nowUtc, transaction, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        if (problem != CheckMergeProblem.None)
        {
            await checks.RecordProblemAsync(conversationId, problem, transaction, cancellationToken).ConfigureAwait(false);
        }

        return (sent, problem);
    }

    private static async Task<string> PayloadAsync(
        RoadmapCheckRepository checks,
        string conversationId,
        IReadOnlyList<AgentName> notAnswered,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        var words = new StringBuilder(await checks.OpeningAsync(conversationId, transaction, cancellationToken).ConfigureAwait(false));

        foreach (var answer in await checks.AnswersAsync(conversationId, transaction, cancellationToken).ConfigureAwait(false))
        {
            _ = words.Append(MessageQuote.Of(answer, conversationId));
        }

        if (notAnswered.Count > 0)
        {
            _ = words.Append("Not answered yet: ").Append(string.Join(", ", notAnswered.Select(agent => agent.Value))).Append('.');
        }

        return new System.Text.Json.Nodes.JsonObject { ["ask"] = words.ToString().TrimEnd() }.ToJsonString();
    }

    private async Task<(MergeSent? Sent, CheckMergeProblem Problem)> OpenAsync(
        string conversationId,
        AgentName from,
        AgentName to,
        string payload,
        DateTimeOffset nowUtc,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        // Under a savepoint, so storage refusing what this writes undoes this alone and never the act that ended the wait.
        const string Savepoint = "check_merge";
        transaction.Save(Savepoint);

        try
        {
            var admission = await new ExchangeRepository(_connection).TryOpenAsync(
                from, to, nowUtc, MessageIdentity.ComputeRequest(from, to, payload), conversationId,
                _options.ExchangePolicy, requestGroup: null, transaction, cancellationToken).ConfigureAwait(false);

            if (!admission.Succeeded || admission.Exchange is not { } exchange)
            {
                transaction.Rollback(Savepoint);
                transaction.Release(Savepoint);

                return (null, admission.Rejection == RequestRejection.ConversationClosed
                    ? CheckMergeProblem.ConversationClosed
                    : CheckMergeProblem.Refused);
            }

            _ = await new MessageRepository(_connection).AppendAsync(
                exchange.Id, MessageType.Request, from, to, Responder.Merge, payload, nowUtc, transaction, cancellationToken)
                .ConfigureAwait(false);

            await new RoadmapCheckRepository(_connection).MarkMergedAsync(conversationId, exchange.Id, transaction, cancellationToken)
                .ConfigureAwait(false);

            transaction.Release(Savepoint);

            return (new MergeSent(conversationId, exchange.Id, to), CheckMergeProblem.None);
        }
        catch (SqliteException)
        {
            transaction.Rollback(Savepoint);
            transaction.Release(Savepoint);

            return (null, CheckMergeProblem.Refused);
        }
    }
}
