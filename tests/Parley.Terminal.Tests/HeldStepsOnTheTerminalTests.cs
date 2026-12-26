using Parley.Client.Rendering;
using Parley.Client.Seating;
using Parley.Core;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Xunit;

namespace Parley.Terminal.Tests;

/// <summary>
/// The steps held under what waits on the person, and who is held up, in the terminal's two lists (SPEC.md §5.3, specs/075
/// FR-013): lines under an entry, and never entries.
/// </summary>
[Integration]
public sealed class HeldStepsOnTheTerminalTests
{
    private static readonly AgentName Me = AgentName.Create("human-user@test");
    private static readonly AgentName Billing = AgentName.Create("billing@test");
    private static readonly AgentName Orders = AgentName.Create("orders@test");
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

    private static readonly string[] Four =
        ["Merge https://example.com/acme/billing/pull/155", "Turn on the prices", "Tell the shops", "Archive the old list"];

    private static InboxRow Row(long exchange, InboxView view = InboxView.WaitingOnYou) => new(
        exchange, "talk", Orders, view, Now,
        new Message(exchange, exchange, MessageType.Request, Orders, Me, "test", """{"text":"Merge 152"}""", "talk", Now, null),
        null, null, TodoFrom: 3);

    private static WaitingQuestion Question(long exchange, params string[] held) =>
        new(exchange, Now, exchange, "Merge 152", 3, true) { HeldSteps = held };

    private static RoomRegion Room(params WaitingQuestion[] questions)
    {
        var room = new RoomRegion();
        room.Show([new PairState(Orders, questions[0].Exchange, Turn.Mine)], [new OutstandingItem(Orders, questions)], seated: true, me: Me);

        return room;
    }

    [Fact]
    public void The_inbox_draws_them_under_the_entry_as_lines_that_are_no_entry()
    {
        var lines = InboxWindow.Lines(new InboxReading(
            [Row(10) with { HeldSteps = Four, HeldUp = [Billing] }, Row(9, InboxView.InFlight)], 7, 0, Now.AddDays(-7), Now));

        Assert.Equal("Waiting on you (1)", lines[0].Line);
        Assert.Equal(10, lines[1].Row?.Exchange);
        Assert.Equal(
            ["billing waits for orders", "Next: Merge pull/155", "Then: Turn on the prices", "Then: Tell the shops", "and 1 more", ""],
            lines.Skip(2).Take(6).Select(line => line.Line.Trim()));
        Assert.All(lines.Skip(2).Take(6), line => Assert.Null(line.Row));
    }

    /// <summary>Alt+d and Alt+t act at once in the Inbox, so what each does to the steps is said there before the press.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_inbox_says_what_each_key_does_to_the_steps_when_there_are_any(bool held)
    {
        using var driving = Driving.Open(width: 60, height: 40);
        using var inbox = new InboxWindow("test", new InboxReading(
            [Row(10) with { HeldSteps = held ? Four : [] }], 7, 0, Now.AddDays(-7), Now));

        driving.Show(inbox);
        driving.App.LayoutAndDraw(true);

        var drawn = System.Text.RegularExpressions.Regex.Replace(driving.Text(), @"[\s┃│]+", " ");

        Assert.Equal(held, drawn.Contains(HeldStepWords.BothInAList, StringComparison.Ordinal));

        // Nothing is cut at sixty columns: the last of the hint is the Close key's.
        Assert.Contains(ResultTodos.AgreesToCloseShort, drawn, StringComparison.Ordinal);
        Assert.Contains(InboxWindow.CloseTodoTitle, drawn, StringComparison.Ordinal);
    }

    [Fact]
    public void The_room_draws_them_under_the_agent_and_enter_there_does_nothing()
    {
        var room = Room(Question(10, Four[..2]) with { HeldUp = [Billing] });
        var rows = room.Written.ToList();
        var at = rows.FindIndex(row => row.StartsWith("  orders (1", StringComparison.Ordinal));

        Assert.Equal(
            ["    billing waits for orders", "    Next: Merge pull/155", "    Then: Turn on the prices"],
            rows.Skip(at + 1).Take(3));

        room.List.SelectedItem = at + 2;
        Assert.Null(room.Selected);
        Assert.Null(room.SelectedPeer);

        room.List.SelectedItem = at;
        Assert.NotNull(room.Selected);
    }

    [Fact]
    public void With_more_than_one_question_the_room_names_the_exchange_the_steps_come_after()
    {
        var rows = Room(Question(10), Question(11, "Merge 155")).Written.ToList();
        var at = rows.FindIndex(row => row.StartsWith("  orders (2", StringComparison.Ordinal));

        Assert.Equal(["    after exchange #11:", "    Next: Merge 155"], rows.Skip(at + 1).Take(2));
    }

    [Fact]
    public void A_step_wider_than_the_column_goes_on_on_the_next_row()
    {
        using var driving = Driving.Open(width: 34, height: 40);
        var room = Room(Question(10, "Turn on the spring prices for every shop in the north"));

        using var window = new Window { Width = Dim.Fill(), Height = Dim.Fill() };

        window.Add(room);
        room.Width = Dim.Fill();
        room.Height = Dim.Fill();
        driving.Show(window);
        driving.App.LayoutAndDraw(true);

        var rows = room.Written.SkipWhile(row => !row.Contains("Next:", StringComparison.Ordinal)).TakeWhile(row => row.Length > 0).ToList();

        Assert.True(rows.Count > 1, string.Join('|', room.Written));
        Assert.All(rows, row => Assert.True(row.Length <= room.Viewport.Width, row));
        Assert.All(rows.Skip(1), row => Assert.StartsWith("      ", row, StringComparison.Ordinal));
        Assert.Equal(
            "Next: Turn on the spring prices for every shop in the north", string.Join(' ', rows.Select(row => row.Trim())));
    }
}
