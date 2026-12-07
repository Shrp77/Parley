using Parley.Client.Views;
using Parley.Core;
using Terminal.Gui.Input;
using Xunit;

namespace Parley.Terminal.Tests;

/// <summary>
/// That an agent's Request to the person is still offered a Result after each side has asked back once.
/// </summary>
/// <remarks>
/// Owner, exchange #178: Send result listed only the mail the seat had collected, and after a reply each way the agent's
/// latest word is a Clarify, so the Request the person still owed a Result on was no longer offered. The room, read from
/// who opened each exchange, now adds it; the person's own Request, which only the agent closes, stays out.
/// </remarks>
[Integration]
public sealed class AResultStaysOfferedAfterAskingBackTests
{
    private const string Ask = "which rounding mode should the invoices use?";
    private const string Back = "half up then: shall I switch it on?";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FormDialog TopForm(Seated seated) =>
        Assert.IsType<FormDialog>(seated.Session.App.TopRunnableView);

    /// <summary>The person replies through the terminal, and the agent asks back.</summary>
    private static async Task AskedBackAndForthAsync(Seated seated, long exchange)
    {
        await Walking.GoAsync(seated.Shell, Viewing.Conversation, Seated.Conversation);
        await seated.Shell.Settled;

        await seated.Shell.Clarify();
        var chooser = (ChoiceDialog)seated.Session.Find(Participation.ClarifyTitle);
        seated.Session.Row(chooser.Choices, Ask);
        chooser.Choices.InvokeCommand(Command.Accept);

        var form = TopForm(seated);
        form.Fill(0, "Half up, net of tax.");
        form.Finish(taken: true);
        await seated.Shell.Settled;

        await seated.ClarifiesAsync(Seated.Orders, exchange, Back, Ct);

        await Walking.GoAsync(seated.Shell, Viewing.Conversation, Seated.Conversation);
        await seated.Shell.Settled;
    }

    [Fact]
    public async Task An_agents_request_asked_back_and_forth_can_still_be_answered_with_a_result()
    {
        await using var seated = await Seated.OpenAsync(Ct);
        var exchange = await seated.AsksAsync(Seated.Orders, seated.Person, Ask, Seated.Conversation, Ct);

        await AskedBackAndForthAsync(seated, exchange);

        await seated.Shell.SendResult();
        await seated.Shell.Settled;

        var chooser = (ChoiceDialog)seated.Session.Find(Participation.ResultTitle);
        seated.Session.Row(chooser.Choices, Back);
        chooser.Choices.InvokeCommand(Command.Accept);
        await seated.Shell.Settled;

        var form = TopForm(seated);
        form.Fill(1, "Yes, switch it on.");
        form.Finish(taken: true);
        await seated.Shell.Settled;

        var export = await seated.Operators.ExportAsync(Seated.Conversation, Ct);
        Assert.Contains(export.Messages, m => m.ExchangeId == exchange && m.Type == MessageType.Result && m.From == seated.Person);
        Assert.Equal(ExchangeState.Closed, export.Exchanges.Single(e => e.ExchangeId == exchange).State);
    }

    [Fact]
    public async Task The_persons_own_request_asked_back_is_never_offered_a_result()
    {
        await using var seated = await Seated.OpenAsync(Ct);
        var exchange = await seated.AsksAsync(seated.Person, Seated.Orders, Ask, Seated.Conversation, Ct);

        await seated.ClarifiesAsync(Seated.Orders, exchange, Back, Ct);
        await Walking.GoAsync(seated.Shell, Viewing.Conversation, Seated.Conversation);
        await seated.Shell.Settled;

        await seated.Shell.SendResult();
        await seated.Shell.Settled;

        // The seat holds the fixture's own question from orders, so the picker may open; it must not offer this one.
        if (seated.Session.App.TopRunnableView is ChoiceDialog open)
        {
            Assert.Equal(Participation.ResultTitle, open.Title);
            Assert.DoesNotContain(
                open.Choices.Source?.ToList()?.Cast<object>().Select(row => row.ToString()) ?? [],
                row => row?.Contains(Back, StringComparison.Ordinal) == true);
        }
        else
        {
            Assert.Equal("You owe no result.", seated.Shell.Said);
        }
    }
}
