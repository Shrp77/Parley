using Delivered = Parley.Client.Seating.Delivered;
using Parley.Client.Rendering;
using Parley.Client.Views;
using Parley.Core;
using Terminal.Gui.Input;
using Xunit;

namespace Parley.Terminal.Tests;

/// <summary>Marking done what an agent's Result handed the person, from a transcript and from the Inbox (spec 045).</summary>
/// <remarks>
/// Pressed as a person presses it, and held by what the broker recorded: a done Result from the person, with the words the
/// list said it would send. The fixture's own question from orders waits on the person too, and is never offered: it is
/// a question, not a to-do.
/// </remarks>
[Integration]
public sealed class MarkingATodoDoneOnTheTerminalTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(Seated Seated, long Todo)> HandedATodoAsync(int width = 140)
    {
        var seated = await Seated.OpenAsync(Ct, width: width);
        var asked = await seated.AsksAsync(seated.Person, Seated.Orders, "fix the rounding", Seated.Conversation, Ct);
        var todo = Assert.Single(await seated.ResultsWithTodosAsync(Seated.Orders, asked, ["Merge orders PR #9"], Ct));

        await Walking.GoAsync(seated.Shell, Viewing.Conversation, Seated.Conversation);
        await seated.Shell.Settled;

        return (seated, todo);
    }

    private static async Task AssertMarkedDoneAsync(Seated seated, long todo)
    {
        var export = await seated.Operators.ExportAsync(Seated.Conversation, Ct);
        var done = Assert.Single(export.Messages, m => m.ExchangeId == todo && m.Type == MessageType.Result);

        Assert.Equal(seated.Person, done.From);
        Assert.Contains("\"outcome\":\"done\"", done.PayloadJson, StringComparison.Ordinal);
        Assert.Contains(ResultTodos.DoneWords, done.PayloadJson, StringComparison.Ordinal);
        Assert.Equal(ExchangeOutcome.Complete, export.Exchanges.Single(e => e.ExchangeId == todo).Outcome);
    }

    [Fact]
    public async Task The_transcript_key_lists_only_the_todos_and_marks_the_one_picked_done()
    {
        var (seated, todo) = await HandedATodoAsync();
        await using var _ = seated;

        Assert.Single(seated.Shell.TodosWaiting);
        Assert.Contains(seated.Shell.Actions(), a => a.Label == Shell.MarkDoneTitle);

        seated.Focus<TranscriptRegion>();
        await seated.Session.PressThenSettleAsync(new Key(Shell.MarkDoneKey).WithAlt, () => seated.Shell.Settled);

        var list = (ChoiceDialog)seated.Session.Find(Shell.MarkDoneTitle);
        var offered = list.Choices.Source!.ToList().Cast<object?>().Select(choice => choice?.ToString() ?? string.Empty).ToList();

        Assert.Contains(ResultTodos.DoneWords, list.Described, StringComparison.Ordinal);
        Assert.Contains(ResultTodos.AgreesToClose, list.Described, StringComparison.Ordinal);
        Assert.DoesNotContain(HeldStepWords.DoneInAList, list.Described, StringComparison.Ordinal);
        var only = Assert.Single(offered);
        Assert.Contains("Merge orders PR #9", only, StringComparison.Ordinal);

        seated.Session.Row(list.Choices, "Merge orders PR #9");
        list.Choices.InvokeCommand(Command.Accept);
        await seated.Shell.Settled;

        await AssertMarkedDoneAsync(seated, todo);
        Assert.Empty(seated.Shell.TodosWaiting);
        Assert.DoesNotContain(seated.Shell.Actions(), a => a.Label == Shell.MarkDoneTitle);
    }

    /// <summary>Done opens the next step at the end and Close ends them all, so each list says so before the pick (SPEC.md §5.3).</summary>
    [Theory]
    [InlineData(Shell.MarkDoneKey, Shell.MarkDoneTitle, HeldStepWords.DoneInAList)]
    [InlineData(Shell.CloseTodoKey, Shell.CloseTodoTitle, HeldStepWords.CloseInAList)]
    public async Task Each_list_says_what_it_does_to_the_steps_that_follow(char key, string title, string says)
    {
        await using var seated = await Seated.OpenAsync(Ct, width: 140);
        var asked = await seated.AsksAsync(seated.Person, Seated.Orders, "fix the rounding", Seated.Conversation, Ct);
        await seated.ResultsWithTodosAsync(Seated.Orders, asked, ["Merge orders PR #9", "Merge orders PR #10"], Ct, inOrder: true);

        await Walking.GoAsync(seated.Shell, Viewing.Conversation, Seated.Conversation);
        await seated.Shell.Settled;
        seated.Focus<TranscriptRegion>();
        await seated.Session.PressThenSettleAsync(new Key(key).WithAlt, () => seated.Shell.Settled);

        var list = (ChoiceDialog)seated.Session.Find(title);

        Assert.Contains(says, list.Described, StringComparison.Ordinal);
        Assert.Contains("then 1 more step", Assert.Single(list.Choices.Source!.ToList().Cast<object?>())?.ToString(), StringComparison.Ordinal);
    }

    private static async Task AssertClosedAsync(Seated seated, long todo)
    {
        var export = await seated.Operators.ExportAsync(Seated.Conversation, Ct);

        Assert.Equal(ExchangeOutcome.Closed, export.Exchanges.Single(e => e.ExchangeId == todo).Outcome);
        Assert.All(
            export.Messages.Where(m => m.ExchangeId == todo && m.Type == MessageType.Result),
            notice => Assert.Equal(Responder.Broker, notice.ResponderModel));
    }

    [Fact]
    public async Task The_transcript_key_closes_the_todo_picked_and_the_transcript_says_so_on_the_todo()
    {
        // Close beside Mark done (exchange #251): one press, no words, and no entry below the to-do for it.
        var (seated, todo) = await HandedATodoAsync();
        await using var _ = seated;

        Assert.Contains(seated.Shell.Actions(), a => a.Label == Shell.CloseTodoTitle);

        seated.Focus<TranscriptRegion>();
        await seated.Session.PressThenSettleAsync(new Key(Shell.CloseTodoKey).WithAlt, () => seated.Shell.Settled);

        var list = (ChoiceDialog)seated.Session.Find(Shell.CloseTodoTitle);

        Assert.Contains(ResultTodos.AgreesToClose, list.Described, StringComparison.Ordinal);

        seated.Session.Row(list.Choices, "Merge orders PR #9");
        list.Choices.InvokeCommand(Command.Accept);
        await seated.Shell.Settled;

        await AssertClosedAsync(seated, todo);
        Assert.Empty(seated.Shell.TodosWaiting);
        Assert.DoesNotContain(seated.Shell.Actions(), a => a.Label == Shell.CloseTodoTitle);

        // The transcript as laid out: the state under the to-do, and no entry for the broker's notice.
        var written = seated.Shell.Transcript.Written;
        Assert.Contains("Closed · ", written, StringComparison.Ordinal);
        Assert.DoesNotContain(Parley.Core.ClosedWords.Request, written, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_todo_its_agent_withdrew_says_so_with_the_reason_and_waits_no_more()
    {
        // SPEC.md §5.6: the ending and the reason on the to-do itself, on one line, and nothing left to mark done.
        var (seated, todo) = await HandedATodoAsync();
        await using var _ = seated;

        Assert.Single(seated.Shell.TodosWaiting);

        await seated.WithdrawsAsync(Seated.Orders, todo, "It is merged.", Ct);
        await seated.Shell.RefreshAsync(Ct);
        await Walking.GoAsync(seated.Shell, Viewing.Conversation, Seated.Conversation);
        await seated.Shell.Settled;

        var said = Assert.Single(
            seated.Shell.Transcript.Written.Split('\n'), line => line.Contains("It is merged.", StringComparison.Ordinal));

        Assert.StartsWith("Withdrawn by orders · ", said.Trim(), StringComparison.Ordinal);
        Assert.EndsWith(": It is merged.", said.Trim(), StringComparison.Ordinal);
        Assert.Empty(seated.Shell.TodosWaiting);

        seated.Focus<RoomRegion>();
        await seated.Session.PressThenSettleAsync(new Key(Shell.InboxKey).WithAlt, () => seated.Shell.Settled);

        var row = Assert.Single(
            Assert.IsType<InboxWindow>(seated.Shell.InboxShown).Shown, line => line.Contains("It is merged.", StringComparison.Ordinal));

        Assert.Contains("Withdrawn by orders", row, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_inbox_key_closes_a_todo_row_and_is_not_live_on_a_question()
    {
        var (seated, todo) = await HandedATodoAsync();
        await using var _ = seated;

        seated.Focus<RoomRegion>();
        await seated.Session.PressThenSettleAsync(new Key(Shell.InboxKey).WithAlt, () => seated.Shell.Settled);

        var inbox = Assert.IsType<InboxWindow>(seated.Shell.InboxShown);
        var lines = inbox.Shown.ToList();

        // The fixture's question offers no Close: its Alt+t does nothing.
        inbox.Select(lines.FindIndex(line => line.Contains(Seated.Orders.Value, StringComparison.Ordinal) && !line.Contains("to do", StringComparison.Ordinal)));
        inbox.NewKeyDownEvent(new Key(Shell.CloseTodoKey).WithAlt);
        await seated.Shell.Settled;
        Assert.Single(seated.Shell.TodosWaiting);

        inbox.Select(lines.FindIndex(line => line.Contains("Merge orders PR #9", StringComparison.Ordinal)));
        inbox.NewKeyDownEvent(new Key(Shell.CloseTodoKey).WithAlt);
        await seated.Shell.Settled;

        await AssertClosedAsync(seated, todo);
        Assert.Empty(seated.Shell.TodosWaiting);
    }

    [Fact]
    public async Task The_inbox_says_a_row_is_a_todo_and_its_key_marks_it_done()
    {
        var (seated, todo) = await HandedATodoAsync();
        await using var _ = seated;

        seated.Focus<RoomRegion>();
        await seated.Session.PressThenSettleAsync(new Key(Shell.InboxKey).WithAlt, () => seated.Shell.Settled);

        var inbox = Assert.IsType<InboxWindow>(seated.Shell.InboxShown);
        var lines = inbox.Shown.ToList();
        var at = lines.FindIndex(line => line.Contains("Merge orders PR #9", StringComparison.Ordinal));

        Assert.True(at >= 0, string.Join('\n', lines));
        Assert.Contains("to do for you", lines[at], StringComparison.Ordinal);

        // Alt+d sends at once, so the drawn dialog says beforehand that on the last to-do it also votes yes (SPEC.md §5.0).
        var drawn = System.Text.RegularExpressions.Regex.Replace(seated.Session.Text(), @"[\s┃│]+", " ");
        Assert.Contains(ResultTodos.AgreesToCloseShort, drawn, StringComparison.Ordinal);
        Assert.Contains(ResultTodos.DoneWords, drawn, StringComparison.Ordinal);

        // The fixture's question is a row too, and offers no mark done.
        inbox.Select(lines.FindIndex(line => line.Contains(Seated.Orders.Value, StringComparison.Ordinal) && !line.Contains("to do", StringComparison.Ordinal)));
        Assert.False(inbox.Selected!.CanMarkDone);

        inbox.Select(at);
        Assert.True(inbox.Selected!.CanMarkDone);

        inbox.NewKeyDownEvent(new Key(Shell.MarkDoneKey).WithAlt);
        await seated.Shell.Settled;

        await AssertMarkedDoneAsync(seated, todo);
        Assert.Empty(seated.Shell.TodosWaiting);
    }

    [Fact]
    public async Task The_room_and_the_list_its_row_opens_say_which_is_a_todo()
    {
        var (seated, _) = await HandedATodoAsync();
        await using var _ = seated;

        seated.Lay();
        seated.Focus<RoomRegion>();

        // The room's row counts the agent's questions and says how many are to-dos, in the Inbox's word.
        var room = System.Text.RegularExpressions.Regex.Replace(seated.Session.Text(), @"[\s┃│]+", " ");
        Assert.Contains($"(2, 1 {ResultTodos.Tag})", room, StringComparison.Ordinal);

        seated.Row(seated.Shell.Room.List, $"(2, 1 {ResultTodos.Tag})");
        seated.Shell.Room.List.NewKeyDownEvent(Key.Enter);

        var listing = (ChoiceDialog)seated.Session.Find(RoomRegion.ListTitle(Seated.Orders.Value));
        var offered = listing.Choices.Source!.ToList().Cast<object?>().Select(choice => choice?.ToString() ?? string.Empty).ToList();

        Assert.Single(offered, line => line.Contains("Merge orders PR #9", StringComparison.Ordinal) && line.Contains($"({ResultTodos.Tag})", StringComparison.Ordinal));
        Assert.Single(offered, line => !line.Contains($"({ResultTodos.Tag})", StringComparison.Ordinal));

        var drawn = System.Text.RegularExpressions.Regex.Replace(seated.Session.Text(), @"[\s┃│]+", " ");
        Assert.Contains($"Merge orders PR #9 ({ResultTodos.Tag})", drawn, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_inbox_hint_keeps_its_vote_words_at_sixty_columns()
    {
        // The rows under the list: at 199 characters the vote was cut below 80 columns (lens 3). The screen is set to sixty
        // columns after the surface is open, and the drawn lines are measured, so the width is what is drawn (lens 3 found
        // the harness drawing wider than asked).
        var (seated, _) = await HandedATodoAsync();
        await using var _ = seated;

        seated.Focus<RoomRegion>();
        await seated.Session.PressThenSettleAsync(new Key(Shell.InboxKey).WithAlt, () => seated.Shell.Settled);
        seated.Session.Resize(60, 40);

        var screen = seated.Session.Text();
        Assert.All(screen.Split('\n'), line => Assert.True(line.TrimEnd('\r').Length <= 60, $"a line is {line.Length} columns wide"));

        var drawn = System.Text.RegularExpressions.Regex.Replace(screen, @"[\s┃│]+", " ");

        Assert.Contains(ResultTodos.AgreesToCloseShort, drawn, StringComparison.Ordinal);
    }

    public static TheoryData<string, bool> ActsAndHalves => new()
    {
        { "mark", true }, { "mark", false },
        { "close", true }, { "close", false },
        { "clarify", true }, { "clarify", false },
    };

    [Theory]
    [MemberData(nameof(ActsAndHalves))]
    public async Task An_act_from_a_room_list_read_elsewhere_does_nothing(string act, bool otherProject)
    {
        // The list of what waits is drawn from a read, and only the work queue's order kept it with the project in view
        // (lens 1). Each half of where it was read is changed alone: a conversation's id repeats across projects (c-1),
        // so the project half matters with the same id, and the conversation half with the same project (lens 3).
        var (seated, todo) = await HandedATodoAsync();
        await using var _ = seated;

        var room = seated.Shell.Room;
        room.Show(
            room.Pairs, room.Outstanding, seated: true,
            project: otherProject ? Seated.Beta.Value : Walking.Alpha.Value,
            conversation: otherProject ? Seated.Conversation : "another-room");

        var title = act switch { "mark" => Shell.MarkDoneTitle, "close" => ClosingARequest.Title, _ => Participation.ClarifyTitle };

        await (act switch { "mark" => seated.Shell.MarkTodoDone(), "close" => seated.Shell.CloseRequest(), _ => seated.Shell.Clarify() });
        await seated.Shell.Settled;

        Assert.False(seated.Session.Has(title), $"{act} offered a list read elsewhere");
        Assert.Equal(Shell.RoomFromElsewhere, seated.Shell.Said);

        var export = await seated.Operators.ExportAsync(Seated.Conversation, Ct);
        Assert.DoesNotContain(export.Messages, m => m.ExchangeId == todo && m.Type == MessageType.Result);
    }

    [Fact]
    public async Task A_room_list_read_for_this_project_and_conversation_is_offered()
    {
        // The control for the theory above: tagged with where it really was read, the same forced write offers the list.
        var (seated, _) = await HandedATodoAsync();
        await using var _ = seated;

        var room = seated.Shell.Room;
        room.Show(room.Pairs, room.Outstanding, seated: true, project: Walking.Alpha.Value, conversation: Seated.Conversation);

        await seated.Shell.MarkTodoDone();

        Assert.True(seated.Session.Has(Shell.MarkDoneTitle));
    }

    /// <summary>
    /// Alpha's to-do waiting in the room, beta holding a question to the person under the same number, and the person moved to
    /// beta while alpha's reads are held, so the room still shows alpha's list (lens 2 reproduced it 1 run in 6).
    /// </summary>
    private static async Task<(long Same, TaskCompletionSource Gate)> MovedToBetaWithAlphasListAsync(Seated seated, string ask)
    {
        var asked = await seated.AsksAsync(seated.Person, Seated.Orders, "fix the rounding", Seated.Conversation, Ct);
        var todo = Assert.Single(await seated.ResultsWithTodosAsync(Seated.Orders, asked, [ask], Ct));

        var betaPerson = await seated.BetaPersonAsync(Ct);
        long same = 0;

        for (var n = 1; same < todo; n++)
        {
            same = await seated.BetaAsksAsync(Seated.Orders, betaPerson, $"beta question {n}", "beta-talk", Ct);
        }

        Assert.Equal(todo, same);

        await Walking.GoAsync(seated.Shell, Viewing.Conversation, Seated.Conversation);
        await seated.Shell.Settled;
        Assert.Single(seated.Shell.TodosWaiting);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        seated.Shell.Queued(_ => gate.Task);
        await seated.Shell.GoAsync(ViewPlace.Into(Seated.Beta));

        return (same, gate);
    }

    [Fact]
    public async Task Mark_done_from_a_list_read_in_another_project_sends_nothing_there()
    {
        await using var seated = await Seated.OpenAsync(Ct, withBeta: true);
        var (same, gate) = await MovedToBetaWithAlphasListAsync(seated, "Merge orders PR #9");

        await seated.Shell.MarkTodoDone();

        var listed = seated.Session.Has(Shell.MarkDoneTitle);

        if (listed)
        {
            var list = (ChoiceDialog)seated.Session.Find(Shell.MarkDoneTitle);
            list.Choices.InvokeCommand(Command.Accept);
        }

        gate.SetResult();
        await seated.Shell.Settled;

        Assert.False(listed, "alpha's to-dos were offered while beta was open");
        Assert.Equal(Shell.RoomFromElsewhere, seated.Shell.Said);

        var beta = await seated.BetaOperators.ExportAsync("beta-talk", Ct);
        Assert.DoesNotContain(beta.Messages, m => m.ExchangeId == same && m.Type == MessageType.Result);
    }

    [Fact]
    public async Task Close_a_request_without_answering_leaves_a_todo_to_its_own_close()
    {
        // Closing the last to-do is the person's yes (SPEC.md §5.0), which only the to-do's own Close says; this dialog
        // says the conversation stays open, so it does not offer one.
        var (seated, todo) = await HandedATodoAsync();
        await using var _ = seated;

        await seated.Shell.CloseRequest();
        await seated.Shell.Settled;

        // The fixture's question is offered; the to-do is not.
        var list = (ChoiceDialog)seated.Session.Find(ClosingARequest.Title);
        var offered = list.Choices.Source!.ToList().Cast<object?>().Select(choice => choice?.ToString() ?? string.Empty).ToList();

        Assert.Contains(offered, choice => choice.Contains("is the build green?", StringComparison.Ordinal));
        Assert.DoesNotContain(offered, choice => choice.Contains("Merge orders PR #9", StringComparison.Ordinal));

        var export = await seated.Operators.ExportAsync(Seated.Conversation, Ct);
        Assert.Equal(ExchangeState.Open, export.Exchanges.Single(e => e.ExchangeId == todo).State);
    }

    [Fact]
    public async Task Close_a_request_without_answering_refuses_a_todo_from_another_conversation()
    {
        // The room is this conversation's and collected mail says nothing of to-dos, so a to-do elsewhere can reach the
        // list; the fresh read before the close refuses it, so the person's yes is never cast under words that deny it.
        await using var seated = await Seated.OpenAsync(Ct);
        var asked = await seated.AsksAsync(seated.Person, Seated.Orders, "fix the rounding", "elsewhere", Ct);
        var todo = Assert.Single(await seated.ResultsWithTodosAsync(Seated.Orders, asked, ["Merge orders PR #9"], Ct));

        await Walking.GoAsync(seated.Shell, Viewing.Conversation, "elsewhere");
        await seated.Shell.Settled;
        await Walking.GoAsync(seated.Shell, Viewing.Conversation, Seated.Conversation);
        await seated.Shell.Settled;

        await seated.Shell.CloseRequest();

        var list = (ChoiceDialog)seated.Session.Find(ClosingARequest.Title);
        seated.Session.Row(list.Choices, "Merge orders PR #9");
        list.Choices.InvokeCommand(Command.Accept);

        var reason = (TextDialog)seated.Session.Find(ClosingARequest.Title);
        reason.Finish(taken: true);
        await seated.Shell.Settled;

        Assert.Contains("That is a to-do, so nothing was closed.", seated.Shell.Said, StringComparison.Ordinal);

        var export = await seated.Operators.ExportAsync("elsewhere", Ct);
        Assert.Equal(ExchangeState.Open, export.Exchanges.Single(e => e.ExchangeId == todo).State);
    }

    [Fact]
    public async Task Close_a_request_without_answering_refuses_a_todo_the_person_asked_back_on()
    {
        // Asked back on, a to-do waits on the agent, so no list of what the person owes holds it, yet the broker still
        // counts its close as their yes; the refusal reads the exchange's own group (lens 1, 2 and 3 on f9eecd9b).
        await using var seated = await Seated.OpenAsync(Ct);
        var asked = await seated.AsksAsync(seated.Person, Seated.Orders, "fix the rounding", "elsewhere", Ct);
        var todo = Assert.Single(await seated.ResultsWithTodosAsync(Seated.Orders, asked, ["Merge orders PR #9"], Ct));

        await Walking.GoAsync(seated.Shell, Viewing.Conversation, "elsewhere");
        await seated.Shell.Settled;
        await Walking.GoAsync(seated.Shell, Viewing.Conversation, Seated.Conversation);
        await seated.Shell.Settled;

        await seated.ConcludesAsync(Seated.Orders, "elsewhere", Ct);
        await seated.ClarifiesAsync(seated.Person, todo, "which branch?", Ct);

        await seated.Shell.CloseRequest();

        var list = (ChoiceDialog)seated.Session.Find(ClosingARequest.Title);
        seated.Session.Row(list.Choices, "Merge orders PR #9");
        list.Choices.InvokeCommand(Command.Accept);

        var reason = (TextDialog)seated.Session.Find(ClosingARequest.Title);
        reason.Finish(taken: true);
        await seated.Shell.Settled;

        Assert.Contains("That is a to-do, so nothing was closed.", seated.Shell.Said, StringComparison.Ordinal);
        Assert.Contains("if you asked back on it, the agent answers first.", seated.Shell.Said, StringComparison.Ordinal);
        Assert.Contains("Open its conversation or the Inbox", seated.Shell.Said, StringComparison.Ordinal);

        var export = await seated.Operators.ExportAsync("elsewhere", Ct);
        Assert.Equal(ExchangeState.Open, export.Exchanges.Single(e => e.ExchangeId == todo).State);
        var page = await seated.Operators.ConversationsAsync(cancellationToken: Ct);
        Assert.False(page.Items.Single(c => c.Id == "elsewhere").Closed, "the close cast the person's yes and closed the conversation");
    }

    [Fact]
    public async Task Closing_from_a_list_read_in_another_project_closes_nothing_there()
    {
        // CloseRequest drew on the room's list the same way, and is older than to-dos (lens 2).
        await using var seated = await Seated.OpenAsync(Ct, withBeta: true);
        var (same, gate) = await MovedToBetaWithAlphasListAsync(seated, "Merge orders PR #10");

        await seated.Shell.CloseRequest();

        var listed = seated.Session.Has(ClosingARequest.Title);

        gate.SetResult();
        await seated.Shell.Settled;

        Assert.False(listed, "alpha's waiting list was offered to close while beta was open");
        Assert.Equal(Shell.RoomFromElsewhere, seated.Shell.Said);

        var beta = await seated.BetaOperators.ExportAsync("beta-talk", Ct);
        Assert.Equal(ExchangeState.Open, beta.Exchanges.Single(e => e.ExchangeId == same).State);
    }

    [Fact]
    public async Task A_todo_closed_elsewhere_while_the_list_was_open_is_not_marked_done()
    {
        // What the person owes is read again before "Done." goes out under their name, as the web does (lens 2).
        var (seated, todo) = await HandedATodoAsync();
        await using var _ = seated;

        seated.Focus<TranscriptRegion>();
        await seated.Session.PressThenSettleAsync(new Key(Shell.MarkDoneKey).WithAlt, () => seated.Shell.Settled);
        var list = (ChoiceDialog)seated.Session.Find(Shell.MarkDoneTitle);

        Assert.True(await seated.Operators.CloseRequestAsync(todo, "dealt with on a call", Ct));

        seated.Session.Row(list.Choices, "Merge orders PR #9");
        list.Choices.InvokeCommand(Command.Accept);
        await seated.Shell.Settled;

        Assert.Equal("That is not a to-do still waiting on you, so nothing was sent.", seated.Shell.Said);

        var export = await seated.Operators.ExportAsync(Seated.Conversation, Ct);
        // Closing it wrote the broker's closed Result; what must be absent is the person's "Done.".
        Assert.DoesNotContain(
            export.Messages,
            m => m.ExchangeId == todo && m.Type == MessageType.Result && m.PayloadJson.Contains(ResultTodos.DoneWords, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Clarify_from_a_list_read_in_another_project_offers_nothing_there()
    {
        // The open half of Clarify; AnActChosenInOneProjectStaysThereTests holds its send (lens 3).
        await using var seated = await Seated.OpenAsync(Ct, withBeta: true);
        var (_, gate) = await MovedToBetaWithAlphasListAsync(seated, "Merge orders PR #11");

        await seated.Shell.Clarify();

        var listed = seated.Session.Has(Participation.ClarifyTitle);

        gate.SetResult();
        await seated.Shell.Settled;

        Assert.False(listed, "alpha's waiting list was offered to clarify while beta was open");
        Assert.Equal(Shell.RoomFromElsewhere, seated.Shell.Said);
    }

    [Fact]
    public void Mark_done_sends_nothing_when_what_is_owed_cannot_be_read_or_has_moved_on()
    {
        // The decision MarkDoneAsync takes on the re-read, including the read that failed (lens 3).
        var todo = new Delivered(new Message(4, 3, MessageType.Request, Seated.Orders, AgentName.Create("human-user@test"),
            "model-a", """{"ask":"Merge orders PR #9"}""", Seated.Conversation, DateTimeOffset.UnixEpoch, null)) { TodoFrom = 2 };

        Assert.Equal(
            "Nothing was marked done. The broker could not be reached.",
            Shell.RefusalToMarkDone(Parley.Client.ProjectRead<IReadOnlyList<Delivered>>.Unreachable("The broker could not be reached."), 3));
        Assert.Equal(
            "That is not a to-do still waiting on you, so nothing was sent.",
            Shell.RefusalToMarkDone(Parley.Client.ProjectRead<IReadOnlyList<Delivered>>.Read([todo with { TodoFrom = null }]), 3));
        Assert.Null(Shell.RefusalToMarkDone(Parley.Client.ProjectRead<IReadOnlyList<Delivered>>.Read([todo]), 3));
    }
}
