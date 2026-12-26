using System.Globalization;
using Parley.Client;
using Parley.Client.Seating;
using Terminal.Gui.App;

namespace Parley.Terminal;

/// <summary>Closes a Request waiting on the person without answering it (SPEC.md §10.2, <c>close_request</c>).</summary>
/// <remarks>
/// <c>CloseRequestAsync</c> lives here and nowhere else in this surface, carrying its door: the person picks which one,
/// reads what will happen and may say why. Nothing typed back, unlike closing a conversation: it ends one request, loses
/// no words, and the agent can ask again.
/// </remarks>
internal static class ClosingARequest
{
    /// <summary>The action's name, on the status line and in the menu.</summary>
    internal const string Title = "Close a request without answering";

    private const string Why = "Close it without answering. The conversation stays open, and they are told it was closed.";

    private const string Reason = "\n\nReason (optional; they are told it):";

    /// <summary>The longest reason the broker keeps.</summary>
    private const int ReasonLimit = 1000;

    /// <summary>Opens the dialogs that close one.</summary>
    /// <param name="app">The application the dialogs open in.</param>
    /// <param name="client">The operator's client for this project.</param>
    /// <param name="hold">The person's seat, which stops holding what is closed.</param>
    /// <param name="choices">What is waiting on the person, with what the close does to steps held under it, or nothing.</param>
    /// <param name="queue">Runs the close off the loop.</param>
    /// <param name="refusal">
    /// Why the one chosen must not be closed here, read fresh just before it is, or null to close it: no to-do is closed
    /// here, whoever owes its next move, since its close can agree to close the conversation (SPEC.md §5.0) and this
    /// dialog says it stays open. A to-do has its own Close, which says so, while it waits on the person.
    /// </param>
    /// <param name="done">Says what happened.</param>
    /// <returns>When the first dialog has been opened.</returns>
    internal static Task OpenAsync(
        IApplication app,
        BrokerClient client,
        SeatHold hold,
        IReadOnlyList<(string Label, long Exchange, string OfSteps)> choices,
        Action<Func<CancellationToken, Task>> queue,
        Func<long, CancellationToken, Task<string?>> refusal,
        Func<string, Task> done)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(refusal);
        ArgumentNullException.ThrowIfNull(hold);
        ArgumentNullException.ThrowIfNull(choices);
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(done);

        var choosing = Prompting.Choose(Title, "Which one?", [.. choices.Select(c => c.Label)]);
        var picking = Prompting.Open(app, choosing);

        choosing.Done += (_, picked) =>
        {
            Prompting.Close(app, picking);

            var chosen = choices.FirstOrDefault(c => c.Label == picked);

            if (chosen.Label is null)
            {
                _ = done(string.Empty);

                return;
            }

            var asking = Prompting.Text(
                Title,
                (chosen.OfSteps.Length > 0 ? $"{Why} {chosen.OfSteps}" : Why) + Reason,
                problem: said => said.Length > ReasonLimit
                    ? string.Create(CultureInfo.InvariantCulture, $"At most {ReasonLimit} characters.")
                    : null);

            var asked = Prompting.Open(app, asking);

            asking.Done += (_, reason) =>
            {
                Prompting.Close(app, asked);

                if (reason is null)
                {
                    _ = done("Left open.");

                    return;
                }

                queue(async token =>
                {
                    if (await refusal(chosen.Exchange, token).ConfigureAwait(false) is { } refused)
                    {
                        await done(refused).ConfigureAwait(false);

                        return;
                    }

                    await CloseAsync(
                        client, hold, chosen.Exchange, string.IsNullOrWhiteSpace(reason) ? null : reason, token, done)
                        .ConfigureAwait(false);
                });
            };
        };

        return Task.CompletedTask;
    }

    /// <summary>Closes one to-do without an answer, with no reason: the terminal's Close (SPEC.md §5.3, exchange #251).</summary>
    /// <param name="client">The operator's client for the to-do's project.</param>
    /// <param name="hold">The person's seat, which stops holding it once it is closed.</param>
    /// <param name="exchange">The to-do's exchange, already checked to be a to-do still waiting on the person.</param>
    /// <param name="cancellationToken">Cancels the close.</param>
    /// <returns>What happened, in a sentence.</returns>
    /// <remarks>
    /// One press like Mark done, so no reason is asked: the press is the person's choice not to do it, and the broker's own
    /// sentence tells the agent. Here because every <c>CloseRequestAsync</c> of this surface is.
    /// </remarks>
    internal static async Task<string> CloseTodoAsync(
        BrokerClient client,
        SeatHold hold,
        long exchange,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(hold);

        var outcome = await BrokerDirectory.ReadAsync(
            async () => await client.CloseRequestAsync(exchange, null, cancellationToken).ConfigureAwait(false))
            .ConfigureAwait(false);

        if (!outcome.Reachable)
        {
            return outcome.Problem!;
        }

        if (outcome.Value)
        {
            hold.Forget(exchange);
        }

        return outcome.Value ? "Closed, and the agent is told." : "That to-do is not open, so nothing changed.";
    }

    /// <summary>Closes it and says what happened.</summary>
    private static async Task CloseAsync(
        BrokerClient client,
        SeatHold hold,
        long exchange,
        string? reason,
        CancellationToken cancellationToken,
        Func<string, Task> done)
    {
        var outcome = await BrokerDirectory.ReadAsync(
            async () => await client.CloseRequestAsync(exchange, reason, cancellationToken).ConfigureAwait(false))
            .ConfigureAwait(false);

        if (!outcome.Reachable)
        {
            await done(outcome.Problem!).ConfigureAwait(false);

            return;
        }

        if (outcome.Value)
        {
            hold.Forget(exchange);
        }

        await done(outcome.Value ? "Closed, and they have been told." : "That request is not open, so nothing changed.")
            .ConfigureAwait(false);
    }
}
