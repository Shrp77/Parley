using Parley.Client.Views;
using Parley.Core;
using Terminal.Gui.Input;
using Xunit;

namespace Parley.Terminal.Tests;

/// <summary>
/// That what the person sends or closes goes on the exchange they picked when two questions in a picker start alike.
/// </summary>
/// <remarks>
/// Lens 1 on #136 reproduced it in Clarify: a picker finds the line chosen by its words, and a line holds only the start
/// of what was asked, so two alike lines sent the person's words to the first of them. Each line now starts with its
/// exchange number, as Send result's do.
/// </remarks>
[Integration]
public sealed class TwoQuestionsThatStartAlikeTests
{
    private const string Shared =
        "Before I change the invoice rounding I need to know which of the two options you would rather have, ";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_clarification_goes_on_the_second_of_two_alike_questions_when_the_second_is_picked()
    {
        await using var seated = await Seated.OpenAsync(Ct);
        var first = await seated.AsksAsync(Seated.Orders, seated.Person, Shared + "the first.", Seated.Conversation, Ct);
        var second = await seated.AsksAsync(Seated.Orders, seated.Person, Shared + "the second.", Seated.Conversation, Ct);

        await Walking.GoAsync(seated.Shell, Viewing.Conversation, Seated.Conversation);
        await seated.Shell.Settled;

        await seated.Shell.Clarify();
        var chooser = (ChoiceDialog)seated.Session.Find(Participation.ClarifyTitle);
        seated.Session.Row(chooser.Choices, Numbered(second));
        chooser.Choices.InvokeCommand(Command.Accept);

        var form = Assert.IsType<FormDialog>(seated.Session.App.TopRunnableView);
        form.Fill(0, "The second, please.");
        form.Finish(taken: true);
        await seated.Shell.Settled;

        var export = await seated.Operators.ExportAsync(Seated.Conversation, Ct);
        Assert.Contains(export.Messages, m => m.ExchangeId == second && m.Type == MessageType.Clarify && m.From == seated.Person);
        Assert.DoesNotContain(export.Messages, m => m.ExchangeId == first && m.From == seated.Person);
    }

    [Fact]
    public async Task Closing_the_second_of_two_alike_requests_closes_the_second()
    {
        // Lens 1 on #136 reproduced it here too: Close without answering offers the same list and found the line by its words.
        await using var seated = await Seated.OpenAsync(Ct);
        var first = await seated.AsksAsync(Seated.Orders, seated.Person, Shared + "the first.", Seated.Conversation, Ct);
        var second = await seated.AsksAsync(Seated.Orders, seated.Person, Shared + "the second.", Seated.Conversation, Ct);

        await Walking.GoAsync(seated.Shell, Viewing.Conversation, Seated.Conversation);
        await seated.Shell.Settled;

        await seated.Shell.CloseRequest();
        var chooser = (ChoiceDialog)seated.Session.Find(ClosingARequest.Title);
        seated.Session.Row(chooser.Choices, Numbered(second));
        chooser.Choices.InvokeCommand(Command.Accept);

        var reason = Assert.IsType<TextDialog>(seated.Session.App.TopRunnableView);
        reason.Finish(taken: true);
        await seated.Shell.Settled;

        var export = await seated.Operators.ExportAsync(Seated.Conversation, Ct);
        Assert.Equal(ExchangeState.Closed, export.Exchanges.Single(e => e.ExchangeId == second).State);
        Assert.Equal(ExchangeState.Open, export.Exchanges.Single(e => e.ExchangeId == first).State);
    }

    private static string Numbered(long exchange) =>
        "#" + exchange.ToString(System.Globalization.CultureInfo.InvariantCulture) + " ";
}
