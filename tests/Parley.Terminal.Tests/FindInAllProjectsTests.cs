using Parley.Client.Finding;
using Parley.Tests;
using Terminal.Gui.Input;
using Terminal.Gui.Views;
using Xunit;

namespace Parley.Terminal.Tests;

/// <summary>One search over every project, on F9 (feature 084).</summary>
[Integration]
[Slow]
public sealed class FindInAllProjectsTests
{
    private const string Ask = "Which rounding rule should the checkout use?";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<FindWindow> LookAsync(Seated seated, string typed)
    {
        await seated.Session.PressThenSettleAsync(Shell.FindKey, () => seated.Shell.Settled);

        var window = seated.Shell.FindShown;
        Assert.NotNull(window);

        seated.Session.Type(typed);
        Assert.Equal(typed, window.Typed);
        await seated.Session.PressThenSettleAsync(Key.Enter, () => seated.Shell.Settled);

        return window;
    }

    private static async Task<FindResult> AskAsync(FindBrokers brokers, string typed)
    {
        using var directory = brokers.Directory();
        FindResult? last = null;

        await foreach (var result in FindReading.AskProjectsAsync(directory, FindQuery.Read(typed, directory.NamesForOneMessage()), cancellationToken: Ct))
        {
            last = result;
        }

        return last!;
    }

    [Fact]
    public async Task One_match_in_another_project_is_marked_and_the_next_Enter_opens_it_there()
    {
        await using var seated = await Seated.OpenAsync(Ct, withBeta: true);
        var asked = await seated.BetaAsksAsync(Seated.Orders, Seated.Billing, Ask, "price-rounding", Ct);

        var window = await LookAsync(seated, "checkout rounding");

        // Marked, never opened by itself: the person is still where they were.
        Assert.Equal(new FindTarget("beta", "price-rounding", window.Found!.Hits.Single().Line.MessageId, null), window.Selected);
        Assert.Equal(Walking.Alpha, seated.Shell.Place.Project);
        Assert.Contains(window.Shown, line => line.Contains($"beta#{asked}", StringComparison.Ordinal));

        await seated.Session.PressThenSettleAsync(Key.Enter, () => seated.Shell.Settled);

        Assert.Equal(Seated.Beta, seated.Shell.Place.Project);
        Assert.Equal("price-rounding", seated.Shell.Place.Title);
        seated.Lay();
        Assert.Contains(Ask, seated.Session.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_number_two_projects_have_shows_both_and_Enter_goes_to_the_list()
    {
        await using var seated = await Seated.OpenAsync(Ct, withBeta: true);
        var asked = await seated.BetaAsksAsync(Seated.Orders, Seated.Billing, Ask, "price-rounding", Ct);
        Assert.Equal(1, asked);

        var window = await LookAsync(seated, "#1");
        Assert.Equal(["alpha", "beta"], window.Found!.Hits.Select(hit => hit.Project).Order());

        await seated.Session.PressThenSettleAsync(Key.Enter, () => seated.Shell.Settled);

        // Nothing opened: the second Enter went to the list, and the third opens what the cursor is on.
        Assert.Equal(Walking.Alpha, seated.Shell.Place.Project);
        var target = window.Selected;
        await seated.Session.PressThenSettleAsync(Key.Enter, () => seated.Shell.Settled);
        Assert.Equal(target!.Project, seated.Shell.Place.Project?.Value);
        Assert.Equal(target.Conversation, seated.Shell.Place.Title);
    }

    [Fact]
    public async Task A_line_being_written_is_asked_about_before_it_is_left()
    {
        await using var seated = await Seated.OpenAsync(Ct, withBeta: true);
        _ = await seated.BetaAsksAsync(Seated.Orders, Seated.Billing, Ask, "price-rounding", Ct);
        seated.Shell.Line.Written = "a long answer I have not sent";

        _ = await LookAsync(seated, "checkout rounding");
        await seated.Session.PressThenSettleAsync(Key.Enter, () => seated.Shell.Settled);

        var dialog = (ChoiceDialog)seated.Session.Find(Shell.DiscardTitle);
        seated.Session.Row(dialog.Choices, Shell.KeepWriting);
        await seated.Session.PressThenSettleAsync(Key.Enter, () => seated.Shell.Settled);

        Assert.Equal(Walking.Alpha, seated.Shell.Place.Project);
        Assert.Equal("a long answer I have not sent", seated.Shell.Line.Written);
    }

    [Fact]
    public async Task Escape_closes_it_and_changes_nothing()
    {
        await using var seated = await Seated.OpenAsync(Ct);

        _ = await LookAsync(seated, "build green");
        await seated.Session.PressThenSettleAsync(Key.Esc, () => seated.Shell.Settled);

        Assert.False(seated.Session.Has(FindWords.Title));
        Assert.Equal(Seated.Conversation, seated.Shell.Place.Title);
    }

    [Fact]
    public async Task What_was_found_is_said_with_who_did_not_answer_and_how_far_it_read()
    {
        var brokers = new FindBrokers();
        brokers["alpha"].Lines.Add(FindBrokers.Line(12, "spring-prices", "2026-12-28T15:48:00Z", "Which rounding?", you: true));
        brokers["alpha"].NextBefore = 40;
        brokers["alpha"].ReadBackTo = "2026-10-03T10:00:00Z";
        brokers["beta"].Down = true;
        brokers["catalogue"].Agents.Add("rounding@devbox");

        var lines = FindWindow.Lines(await AskAsync(brokers, "rounding"));
        var text = string.Join('\n', lines.Select(line => line.Text));

        Assert.Contains(lines, line => line.Text.StartsWith("! ", StringComparison.Ordinal) && line.Text.Contains("beta", StringComparison.Ordinal) && line.Target is null);
        Assert.Contains("Look further back", text, StringComparison.Ordinal);
        Assert.Contains(lines, line => line.Text.Contains($"alpha#12  [{FindWords.WaitingOnYou}]  spring-prices", StringComparison.Ordinal) && line.Target == new FindTarget("alpha", "spring-prices", 120, null));
        Assert.Contains(lines, line => line.Text.Trim() == "rounding@devbox" && line.Target?.Project == "catalogue");
    }

    [Fact]
    public async Task What_is_said_of_a_search_is_never_cut_off_in_a_narrow_terminal()
    {
        var brokers = new FindBrokers();
        var names = new[] { "alpha", "catalogue", "storefront", "warehouse", "deliveries" };

        foreach (var name in names)
        {
            brokers[name].NextBefore = 40;
            brokers[name].ReadBackTo = "2026-10-03T10:00:00Z";
        }

        brokers["beta"].Down = true;
        brokers["gamma"].Down = true;

        var lines = FindWindow.Lines(await AskAsync(brokers, "rounding"));

        // 80 columns, less the window's margins and its frame.
        Assert.All(lines, line => Assert.InRange(line.Text.Length, 0, 66));
        Assert.All(names, name => Assert.Contains(lines, line => line.Text.StartsWith($"  {name}: back to ", StringComparison.Ordinal)));
        Assert.Contains(lines, line => line.Text.Contains("Ask again", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Text.Contains("Look further back", StringComparison.Ordinal));

        using var window = new FindWindow();
        Assert.Equal(FindWords.Help, string.Join(' ', window.Shown));
        Assert.All(window.Shown, line => Assert.InRange(line.Length, 0, 66));
    }

    [Fact]
    public async Task The_word_that_was_looked_for_is_in_sight_in_a_narrow_terminal()
    {
        var brokers = new FindBrokers();
        brokers["alpha"].Lines.Add(FindBrokers.Line(12, "spring-prices", "2026-12-28T15:48:00Z", "I looked at three of the orders from last week, and in each of them it is the rounding that is wrong"));

        var line = Assert.Single(FindWindow.Lines(await AskAsync(brokers, "rounding")), one => one.Text.Contains("rounding", StringComparison.Ordinal));

        Assert.InRange(line.Text.IndexOf("rounding", StringComparison.Ordinal), 0, 58);
    }

    [Fact]
    public async Task Somebody_elses_text_is_drawn_inert()
    {
        var brokers = new FindBrokers();
        brokers["alpha"].Lines.Add(FindBrokers.Line(12, "spring-prices", "2026-12-28T15:48:00Z", "rounding" + (char)27 + "[2J here\nand there"));

        var lines = FindWindow.Lines(await AskAsync(brokers, "rounding"));

        Assert.Contains(lines, line => line.Text.Contains("rounding", StringComparison.Ordinal) && line.Text.Contains("here", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Text.Any(char.IsControl));
    }

    [Fact]
    public void After_a_search_that_failed_nothing_is_said_to_be_under_way()
    {
        using var window = new FindWindow();
        FindAsked? asked = null;
        window.Asking += (_, one) => asked = one;
        var field = window.SubViews.OfType<TextField>().Single();
        field.Text = "rounding";
        field.InvokeCommand(Command.Accept);

        window.Failed(asked!);

        Assert.Empty(window.Shown);
        var first = asked;
        field.InvokeCommand(Command.Accept);
        Assert.NotSame(first, asked);
    }

    [Fact]
    public void An_answer_to_what_is_no_longer_looked_for_is_dropped()
    {
        using var window = new FindWindow();
        var none = new FindResult(FindQuery.Read("rounding", _ => null), [], []);

        window.Show(new FindAsked("rounding"), none);

        Assert.Null(window.Found);
    }
}
