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

    /// <summary>
    /// An ordinary question holds steps where its agent put more behind it, and closing it ends them: said in the list and before
    /// the close, and not said of a question that holds none (SPEC.md §5.3).
    /// </summary>
    [Fact]
    public async Task Closing_a_question_says_what_that_does_to_the_steps_after_it()
    {
        await using var seated = await Seated.OpenAsync(Ct, width: 100);
        var asked = await seated.AsksAsync(seated.Person, Seated.Orders, "fix the rounding", Seated.Conversation, Ct);
        var question = await seated.AsksAsync(Seated.Orders, seated.Person, "Merge orders PR #9", Seated.Conversation, Ct);
        var plain = await seated.AsksAsync(Seated.Orders, seated.Person, "Which rounding?", Seated.Conversation, Ct);
        await seated.ResultsWithTodosAsync(
            Seated.Orders, asked, ["Merge orders PR #9", "Merge orders PR #10", "Tell the shops"], Ct, inOrder: true);

        await Walking.GoAsync(seated.Shell, Viewing.Conversation, Seated.Conversation);
        await seated.Shell.Settled;

        foreach (var (exchange, holds) in new[] { (question, true), (plain, false) })
        {
            await seated.Shell.CloseRequest();
            var chooser = (ChoiceDialog)seated.Session.Find(ClosingARequest.Title);

            Assert.Equal(
                holds,
                chooser.Choices.Source!.ToList().Cast<object?>().Single(row => row!.ToString()!.StartsWith(Numbered(exchange), StringComparison.Ordinal))!
                    .ToString()!.EndsWith(", then 2 more steps", StringComparison.Ordinal));

            seated.Session.Row(chooser.Choices, Numbered(exchange));
            chooser.Choices.InvokeCommand(Command.Accept);
            seated.Session.App.LayoutAndDraw(true);

            var drawn = System.Text.RegularExpressions.Regex.Replace(seated.Session.Text(), @"[\s┃│]+", " ");

            // In two parts: the words wrap, and what is behind the dialog stands between the lines.
            Assert.Equal(holds, drawn.Contains("It ends the 2 steps after it too,", StringComparison.Ordinal));
            Assert.Equal(holds, drawn.Contains("and its agent is told which.", StringComparison.Ordinal));
            Assert.Contains("Reason (optional; they are told it):", drawn, StringComparison.Ordinal);

            Assert.IsType<TextDialog>(seated.Session.App.TopRunnableView).Finish(taken: false);
            await seated.Shell.Settled;
        }

        // Sending a result ends it too, and what that does turns on the outcome, so it is said where the outcome is chosen.
        foreach (var (exchange, holds) in new[] { (question, true), (plain, false) })
        {
            await seated.Shell.SendResult();
            var chooser = (ChoiceDialog)seated.Session.Find(Participation.ResultTitle);

            Assert.Equal(
                holds,
                chooser.Choices.Source!.ToList().Cast<object?>().Single(row => row!.ToString()!.StartsWith(Numbered(exchange), StringComparison.Ordinal))!
                    .ToString()!.EndsWith(", then 2 more steps", StringComparison.Ordinal));

            seated.Session.Row(chooser.Choices, Numbered(exchange));
            chooser.Choices.InvokeCommand(Command.Accept);
            await seated.Shell.Settled;
            seated.Session.App.LayoutAndDraw(true);

            var form = Assert.IsType<FormDialog>(seated.Session.App.TopRunnableView);
            var label = form.SubViews.OfType<global::Terminal.Gui.Views.Label>().First();

            Assert.Equal(
                Participation.OutcomeLabel(PayloadShape.WholeRequest) + (holds ? " " + Parley.Client.Rendering.HeldStepWords.ByOutcome(["", ""]) : string.Empty),
                label.Text);
            Assert.Equal(holds, seated.Session.Text().Contains("which then", StringComparison.Ordinal));

            form.Finish(taken: false);
            await seated.Shell.Settled;
        }
    }

    /// <summary>
    /// The words that say what an outcome does to the steps after it are drawn to their end on a narrow screen too, where they
    /// wrap onto more rows than the form guessed before it knew its width.
    /// </summary>
    [Theory]
    [InlineData(50)]
    [InlineData(60)]
    [InlineData(69)]
    public async Task What_an_outcome_does_to_the_steps_is_drawn_whole_on_a_narrow_screen(int width)
    {
        await using var seated = await Seated.OpenAsync(Ct, width: width);
        var asked = await seated.AsksAsync(seated.Person, Seated.Orders, "fix the rounding", Seated.Conversation, Ct);
        var question = await seated.AsksAsync(Seated.Orders, seated.Person, "Merge orders PR #9", Seated.Conversation, Ct);
        await seated.ResultsWithTodosAsync(
            Seated.Orders, asked, ["Merge orders PR #9", "Merge orders PR #10", "Tell the shops"], Ct, inOrder: true);

        await Walking.GoAsync(seated.Shell, Viewing.Conversation, Seated.Conversation);
        await seated.Shell.Settled;
        await seated.Shell.SendResult();

        var chooser = (ChoiceDialog)seated.Session.Find(Participation.ResultTitle);
        seated.Session.Row(chooser.Choices, Numbered(question));
        chooser.Choices.InvokeCommand(Command.Accept);
        await seated.Shell.Settled;
        seated.Session.App.LayoutAndDraw(true);

        var form = Assert.IsType<FormDialog>(seated.Session.App.TopRunnableView);
        var label = form.SubViews.OfType<global::Terminal.Gui.Views.Label>().First();

        Assert.True(
            label.Viewport.Height >= Prompting.WrappedRows(label.Text, label.Viewport.Width),
            $"{label.Viewport.Height} rows of {label.Viewport.Width} for: {label.Text}");
        Assert.Equal(label.Frame.Bottom, form.Field(0).Frame.Y);

        form.Finish(taken: false);
        await seated.Shell.Settled;
    }

    private static string Numbered(long exchange) =>
        "#" + exchange.ToString(System.Globalization.CultureInfo.InvariantCulture) + " ";
}
