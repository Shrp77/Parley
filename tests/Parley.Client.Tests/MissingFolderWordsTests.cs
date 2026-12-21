using Parley.Client.Rendering;
using Parley.Client.Views;
using Parley.Core;
using Xunit;

namespace Parley.Client.Tests;

/// <summary>What every surface says of an agent whose folder is not where it was, as the person approved it (feature 067).</summary>
[Unit]
public sealed class MissingFolderWordsTests
{
    private static readonly DateTimeOffset Found = new(2025, 11, 29, 14, 20, 0, TimeSpan.Zero);

    private static SetupHold Hold(int owes, params string[] agents) => new(
        "devbox", SetupProblemKind.FolderMissing,
        [.. agents.Select(name => new HeldAgent(name, owes, [new ActIn("shop", name + "@devbox"), new ActIn("warehouse", name + "@devbox")])
        {
            Setup = SetupProblem.Create(SetupProblemKind.FolderMissing, "C:/src/" + name, since: Found),
        })],
        Found,
        SetupProblem.Create(SetupProblemKind.FolderMissing, "C:/src/" + agents[0], since: Found));

    [Fact]
    public void The_banner_says_where_since_when_what_waits_and_that_one_command_puts_it_right()
    {
        var hold = Hold(3, "billing");

        Assert.Equal("billing’s folder on devbox is not where it was", hold.Title);
        Assert.Equal(
            "Parley looks for it in C:/src/billing, and first found it missing at 14:20 on 29 Nov 2025. 3 messages are waiting for billing. "
            + "Nothing is lost. If you moved the folder, one command puts this right.",
            hold.Body(PersonClock.Utc));
        Assert.Equal("Parley found billing’s folder again on devbox. Parley is starting it for its 3 messages.", hold.Done());
    }

    [Fact]
    public void The_question_puts_the_likeliest_answer_first_and_offers_to_retire_only_for_a_folder_deleted_on_purpose()
    {
        var question = Hold(3, "billing").Question(PersonClock.Utc)!;

        Assert.Equal("3 messages are waiting for billing.", question.Waiting);
        Assert.Equal(["Parley first found the folder missing at 14:20 on 29 Nov 2025. It may have moved before that."], question.FirstMissing);
        Assert.Equal(
            ["I moved it", "It is on a drive that is not connected", "I deleted it on purpose", "I moved it to another computer"],
            question.Answers.Select(answer => answer.Title));
        Assert.Equal("parley enroll .", question.Answers[0].Command);
        Assert.Contains(question.Answers[0].Strong, question.Answers[0].Text, StringComparison.Ordinal);
        Assert.Equal("That’s all. billing starts there and picks up its 3 messages. There is nothing to press here.", question.Answers[0].After);
        Assert.Equal([false, false, true, false], question.Answers.Select(answer => answer.Retires));
        Assert.Equal(
            "Retire billing in each project. Its history stays, and you can bring it back. The 3 messages stay open until you close them.",
            question.Answers[2].Text);
    }

    [Fact]
    public void With_nothing_waiting_it_never_says_that_messages_are()
    {
        var hold = Hold(0, "billing");
        var question = hold.Question(PersonClock.Utc)!;

        Assert.Equal("Nothing is waiting for billing.", question.Waiting);
        Assert.DoesNotContain("0 messages", hold.Body(PersonClock.Utc) + string.Concat(question.Answers.Select(answer => answer.Text + answer.After)), StringComparison.Ordinal);
    }

    [Fact]
    public void With_several_each_is_named_with_its_own_folder()
    {
        var hold = Hold(1, "billing", "orders");
        var question = hold.Question(PersonClock.Utc)!;

        Assert.Equal("The folders of billing and orders on devbox are not where they were", hold.Title);
        Assert.Equal(
            ["billing: C:/src/billing, first found missing at 14:20 on 29 Nov 2025", "orders: C:/src/orders, first found missing at 14:20 on 29 Nov 2025"],
            question.FirstMissing);
        Assert.Contains("run this in each", question.Answers[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void No_other_reason_asks_a_question() =>
        Assert.All(Enum.GetValues<SetupProblemKind>().Where(kind => kind != SetupProblemKind.FolderMissing), kind =>
            Assert.Null(SetupHolds.Of(AgentName.Create("billing@devbox"), SetupProblem.Create(kind, "C:/src/billing"), 1).Question(PersonClock.Utc)));
}
