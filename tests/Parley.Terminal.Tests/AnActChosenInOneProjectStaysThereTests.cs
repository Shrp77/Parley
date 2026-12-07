using Parley.Client.Views;
using Parley.Core;
using Terminal.Gui.Input;
using Xunit;

namespace Parley.Terminal.Tests;

/// <summary>
/// That what the person chose in one project is sent there, even when they move to another before the send runs.
/// </summary>
/// <remarks>
/// <para>
/// Every send from a dialog is queued work, and it read the project and seat in view when it ran. Moving to beta between
/// choosing and sending put the person's words on beta's exchange of the same number (lens 2, 8 runs in 8). Exchange
/// numbers are unique only within a project, so each test gives beta a question to the person under alpha's number.
/// </para>
/// <para>
/// Driven deterministically: the queue is held with a gate while the person moves, and released once beta is in view.
/// </para>
/// </remarks>
[Integration]
public sealed class AnActChosenInOneProjectStaysThereTests
{
    private const string Ask = "which rounding mode should the invoices use?";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Alpha's question to the person in view, and beta holding one under the same number.</summary>
    private static async Task<long> AskedInBothAsync(Seated seated)
    {
        var alpha = await seated.AsksAsync(Seated.Orders, seated.Person, Ask, Seated.Conversation, Ct);
        var betaPerson = await seated.BetaPersonAsync(Ct);
        long beta = 0;

        for (var n = 1; beta < alpha; n++)
        {
            beta = await seated.BetaAsksAsync(Seated.Orders, betaPerson, $"beta question {n}", "beta-talk", Ct);
        }

        Assert.Equal(alpha, beta);

        await Walking.GoAsync(seated.Shell, Viewing.Conversation, Seated.Conversation);
        await seated.Shell.Settled;

        return alpha;
    }

    /// <summary>Holds the queue, finishes the dialog, moves to beta, and lets the held send run there.</summary>
    private static async Task SentAfterMovingToBetaAsync(Seated seated, Action finish)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        seated.Shell.Queued(_ => gate.Task);
        finish();
        await seated.Shell.GoAsync(ViewPlace.Into(Seated.Beta));

        gate.SetResult();
        await seated.Shell.Settled;
    }

    private static FormDialog TopForm(Seated seated) =>
        Assert.IsType<FormDialog>(seated.Session.App.TopRunnableView);

    private static async Task AssertBetaUntouchedAsync(Seated seated, long exchange)
    {
        var beta = await seated.BetaOperators.ExportAsync("beta-talk", Ct);

        Assert.Single(beta.Messages, m => m.ExchangeId == exchange);
        Assert.Equal(ExchangeState.Open, beta.Exchanges.Single(e => e.ExchangeId == exchange).State);
    }

    [Fact]
    public async Task A_clarification_chosen_in_alpha_is_sent_in_alpha()
    {
        await using var seated = await Seated.OpenAsync(Ct, withBeta: true);
        var exchange = await AskedInBothAsync(seated);

        await seated.Shell.Clarify();
        var chooser = (ChoiceDialog)seated.Session.Find(Participation.ClarifyTitle);
        seated.Session.Row(chooser.Choices, Ask);
        chooser.Choices.InvokeCommand(Command.Accept);

        var form = TopForm(seated);
        form.Fill(0, "Net, rounded half up.");

        await SentAfterMovingToBetaAsync(seated, () => form.Finish(taken: true));

        await AssertBetaUntouchedAsync(seated, exchange);
        var alpha = await seated.Operators.ExportAsync(Seated.Conversation, Ct);
        Assert.Contains(alpha.Messages, m => m.ExchangeId == exchange && m.Type == MessageType.Clarify && m.From == seated.Person);
    }

    [Fact]
    public async Task A_result_chosen_in_alpha_is_sent_in_alpha()
    {
        await using var seated = await Seated.OpenAsync(Ct, withBeta: true);
        var exchange = await AskedInBothAsync(seated);

        await seated.Shell.SendResult();
        var chooser = (ChoiceDialog)seated.Session.Find(Participation.ResultTitle);
        seated.Session.Row(chooser.Choices, Ask);
        chooser.Choices.InvokeCommand(Command.Accept);
        await seated.Shell.Settled;

        var form = TopForm(seated);
        form.Fill(1, "Half up, net of tax.");

        await SentAfterMovingToBetaAsync(seated, () => form.Finish(taken: true));

        await AssertBetaUntouchedAsync(seated, exchange);
        var alpha = await seated.Operators.ExportAsync(Seated.Conversation, Ct);
        Assert.Contains(alpha.Messages, m => m.ExchangeId == exchange && m.Type == MessageType.Result && m.From == seated.Person);
    }

    [Fact]
    public async Task A_result_asked_for_while_moving_to_beta_never_closes_betas_exchange()
    {
        // Lens 1 on #136: Send result pressed while the move to beta was still under way offered alpha's mail, and the
        // Result went to beta's exchange of the same number, because the seat holding the mail was still alpha's.
        await using var seated = await Seated.OpenAsync(Ct, withBeta: true);
        var exchange = await AskedInBothAsync(seated);

        var moving = seated.Shell.GoAsync(ViewPlace.Into(Seated.Beta));
        await seated.Shell.SendResult();
        await moving;
        await seated.Shell.Settled;

        if (seated.Session.App.TopRunnableView is ChoiceDialog chooser)
        {
            seated.Session.Row(chooser.Choices, Ask);
            chooser.Choices.InvokeCommand(Command.Accept);
            await seated.Shell.Settled;

            if (seated.Session.App.TopRunnableView is FormDialog form)
            {
                form.Fill(1, "Half up, net of tax.");
                form.Finish(taken: true);
                await seated.Shell.Settled;
            }
        }

        await AssertBetaUntouchedAsync(seated, exchange);
    }

    [Fact]
    public async Task Mail_held_by_alphas_seat_is_never_offered_while_moving_to_beta()
    {
        // Lens 1 on #136: the test above is refused by the room's list, read for alpha, before the seat is looked at. Here
        // alpha's open conversation has nothing waiting, so the list is empty and only the seat check stands between
        // alpha's mail and beta's exchange of the same number. Send result and Clarify both offer that mail.
        foreach (var act in new Func<Shell, Task>[] { shell => shell.SendResult(), shell => shell.Clarify() })
        {
            await using var seated = await Seated.OpenAsync(Ct, withBeta: true);
            var exchange = await AskedInBothAsync(seated);

            _ = await seated.AsksAsync(seated.Person, Seated.Orders, "is the export ready?", "quiet-talk", Ct);
            await Walking.GoAsync(seated.Shell, Viewing.Conversation, "quiet-talk");
            await seated.Shell.Settled;
            Assert.Empty(seated.Shell.Room.Snapshot.Items);

            var moving = seated.Shell.GoAsync(ViewPlace.Into(Seated.Beta));
            await act(seated.Shell);
            await moving;
            await seated.Shell.Settled;

            if (seated.Session.App.TopRunnableView is ChoiceDialog chooser)
            {
                seated.Session.Row(chooser.Choices, Ask);
                chooser.Choices.InvokeCommand(Command.Accept);
                await seated.Shell.Settled;

                if (seated.Session.App.TopRunnableView is FormDialog form)
                {
                    form.Fill(0, "Half up, net of tax.");
                    form.Finish(taken: true);
                    await seated.Shell.Settled;
                }
            }

            await AssertBetaUntouchedAsync(seated, exchange);
        }
    }

    [Fact]
    public async Task A_request_written_in_alpha_is_sent_in_alpha()
    {
        await using var seated = await Seated.OpenAsync(Ct, withBeta: true);
        _ = await AskedInBothAsync(seated);
        const string question = "can the export carry the rounding mode?";

        seated.Focus<TranscriptRegion>();
        await seated.Session.PressThenSettleAsync(new Key('k').WithAlt, () => seated.Shell.Settled);

        var peers = (ChoiceDialog)seated.Session.Find(Participation.WhichPeer);
        seated.Session.Row(peers.Choices, Seated.Orders.Role);
        peers.Choices.InvokeCommand(Command.Accept);

        var form = TopForm(seated);
        form.Fill(0, question);

        await SentAfterMovingToBetaAsync(seated, () => form.Finish(taken: true));

        var beta = await seated.BetaOperators.ExportAsync(Seated.Conversation, Ct);
        Assert.DoesNotContain(beta.Messages, m => m.PayloadJson.Contains(question, StringComparison.Ordinal));
        var alpha = await seated.Operators.ExportAsync(Seated.Conversation, Ct);
        Assert.Contains(alpha.Messages, m => m.Type == MessageType.Request && m.PayloadJson.Contains(question, StringComparison.Ordinal));
    }
}
