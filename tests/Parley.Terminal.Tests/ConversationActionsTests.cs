using Terminal.Gui.Input;
using Grpc.Net.Client;
using Parley.Client;
using Parley.Client.Views;
using Parley.Core;
using Xunit;

namespace Parley.Terminal.Tests;

/// <summary>
/// The conversations half of a project view: what it offers, and the door in front of a destroy.
/// </summary>
/// <remarks>
/// <para>
/// <b>The door is the point.</b> 004 admitted destroying a project and 005 purging an agent, both
/// on the owner's terms — a surface that can create a thing must be able to remove it — and both
/// behind a description and the thing's own name typed back. A conversation is the third subject
/// and takes the same door, so these probe it the way <c>WithdrawingTests</c> probes the second:
/// by typing the wrong thing and watching nothing happen.
/// </para>
/// <para>
/// Archiving deliberately has no door. Nothing is destroyed and one keystroke reverses it, so a
/// confirmation there would be a dialog in front of a light switch — and the line 004 drew is
/// about description and deliberate act, not about ceremony.
/// </para>
/// </remarks>
[Integration]
[Slow]
public sealed class ConversationActionsTests
{
    private static BrokerDirectory Directory() =>
        new(
            [new ProjectSettings(ProjectName.Create("alpha"), string.Empty, "http://127.0.0.1:1", null)],
            _ => GrpcChannel.ForAddress("http://127.0.0.1:1"));

    private static ConversationSummary Conversation(
        string id, bool archived = false, bool open = false) =>
        new(
            id,
            [AgentName.Create("orders@test"), AgentName.Create("billing@test")],
            4,
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch,
            open,
            archived);

    private static async Task<Shell> OnConversationsAsync(
        Driving.Session driving, BrokerDirectory directory, params ConversationSummary[] shown)
    {
        var shell = new Shell(directory);

        driving.Show(shell);
        await Walking.GoAsync(shell, Viewing.Project);

        shell.Conversations.Show(shown, null);
        shell.Focus(1);

        return shell;
    }

    [Fact]
    public async Task The_conversations_pane_offers_sorting_and_the_archived_toggle()
    {
        using var driving = Driving.Open();
        using var directory = Directory();
        using var shell = await OnConversationsAsync(driving, directory, Conversation("alpha-talk"));

        Assert.Contains(shell.Actions(), a => a.Label == Shell.SortTitle);
        Assert.Contains(shell.Actions(), a => a.Label == Shell.ShowArchivedTitle);
    }

    [Fact]
    public async Task Archiving_is_offered_for_the_highlighted_conversation_and_names_the_direction()
    {
        using var driving = Driving.Open();
        using var directory = Directory();

        using (var shell = await OnConversationsAsync(driving, directory, Conversation("alpha-talk")))
        {
            Assert.Contains(shell.Actions(), a => a.Label == Shell.ArchiveTitle);
        }

        using var archived = await OnConversationsAsync(
            driving, directory, Conversation("alpha-talk", archived: true));

        // The label says which way it goes, so somebody reading the action list is not told to
        // archive a thing that is already archived.
        Assert.Contains(archived.Actions(), a => a.Label == Shell.UnarchiveTitle);
    }

    [Fact]
    public async Task The_archived_toggle_says_which_way_it_goes_too()
    {
        // Same property as the archive label, on the list rather than on a row: an action offering
        // to "show archived conversations" while they are already shown is an action that lies
        // about what pressing it does.
        using var driving = Driving.Open();
        using var directory = Directory();
        using var shell = await OnConversationsAsync(driving, directory, Conversation("alpha-talk"));

        Assert.Contains(shell.Actions(), a => a.Label == Shell.ShowArchivedTitle);

        var toggle = shell.Actions().Single(a => a.Label == Shell.ShowArchivedTitle);

        await toggle.Run();
        await shell.Settled;

        Assert.Contains(shell.Actions(), a => a.Label == Shell.HideArchivedTitle);
        Assert.DoesNotContain(shell.Actions(), a => a.Label == Shell.ShowArchivedTitle);
    }

    [Fact]
    public async Task The_agent_to_agent_toggle_says_which_way_it_goes()
    {
        using var driving = Driving.Open();
        using var directory = Directory();
        using var shell = await OnConversationsAsync(driving, directory, Conversation("alpha-talk"));

        await shell.Actions().Single(a => a.Label == Shell.ShowAgentOnlyTitle).Run();
        await shell.Settled;

        Assert.Equal("Showing agent-to-agent conversations.", shell.Said);
        Assert.Contains(shell.Actions(), a => a.Label == Shell.HideAgentOnlyTitle);
        Assert.DoesNotContain(shell.Actions(), a => a.Label == Shell.ShowAgentOnlyTitle);
    }

    [Fact]
    public async Task What_is_left_out_is_said_under_the_list_whole_with_the_key_for_each_kind()
    {
        using var driving = Driving.Open();
        using var directory = Directory();
        using var shell = await OnConversationsAsync(driving, directory, Conversation("alpha-talk"));

        shell.Conversations.Show(
            [Conversation("alpha-talk")], null, new ConversationsOmitted(6, 12, 3), keys: ("Show agent-to-agent (Alt+a)", "Show archived (Alt+v)"));

        // Laid out, then made narrower: the words are broken to the pane it is in now, both times.
        foreach (var across in new[] { 90, 44, 120 })
        {
            shell.Layout(new System.Drawing.Size(across, 30));

            var rows = shell.Conversations.List.Source!.ToList().Cast<object>().Select(r => r.ToString()!).ToList();
            var width = shell.Conversations.List.Viewport.Width;

            Assert.Equal(
                "18 conversations are not shown: 12 agent-to-agent, 6 archived. 3 have work still open. In this list: Show agent-to-agent (Alt+a) Show archived (Alt+v)",
                System.Text.RegularExpressions.Regex.Replace(string.Join(' ', rows.Skip(2)), " +", " "));
            Assert.True(width > 0, "the list was not laid out");
            Assert.All(rows.Skip(1), row => Assert.True(row.Length <= width, $"'{row}' is wider than {width}"));
            Assert.Equal("alpha-talk", shell.Conversations.Selected?.Id);
        }
    }

    [Fact]
    public async Task A_resize_that_began_before_a_newer_list_was_shown_does_not_put_the_older_one_back()
    {
        // The resize runs on the loop and the read on a pool thread; this is the order in which the older one finishes last.
        using var driving = Driving.Open();
        using var directory = Directory();
        using var shell = await OnConversationsAsync(driving, directory, Conversation("older"));

        var resizing = shell.Conversations.Showing!;
        shell.Conversations.Show([Conversation("newer")], null);

        Assert.False(shell.Conversations.Draw(resizing, anew: false));
        Assert.Equal("newer", Assert.Single(shell.Conversations.Conversations).Id);
        Assert.Contains("newer", shell.Conversations.List.Source!.ToList().Cast<object>().First().ToString()!, StringComparison.Ordinal);
    }

    [Fact]
    public void The_highlighted_row_is_read_before_the_rows_it_is_a_number_in_are_swapped()
    {
        // A resize landing in a read moved the highlight to another conversation, which the next key then archived.
        using var list = new GuardedList();
        var asked = new List<string>();

        int? Pick()
        {
            asked.Add("pick");

            return 1;
        }

        Assert.True(list.Replace(["a", "b"], Pick, () => asked.Add("also"), () => true));
        Assert.Equal(["pick", "also"], asked);
        Assert.Equal(1, list.SelectedItem);

        Assert.False(list.Replace(["c"], Pick, () => asked.Add("also"), () => false));
        Assert.Equal(["pick", "also"], asked);
        Assert.Equal(2, list.Source!.Count);
    }

    [Fact]
    public async Task A_resize_landing_in_a_read_keeps_the_highlight_on_the_same_conversation()
    {
        using var driving = Driving.Open();
        using var directory = Directory();
        ConversationSummary[] before = [.. Enumerable.Range(0, 30).Select(i => Conversation($"c{i}"))];
        ConversationSummary[] after = [Conversation("new-1"), Conversation("new-2"), .. before];
        using var shell = await OnConversationsAsync(driving, directory, before);
        var left = new ConversationsOmitted(1, 2, 1);

        for (var round = 0; round < 400; round++)
        {
            shell.Conversations.Show(before, null, left);
            shell.Conversations.List.SelectedItem = 28;

            using var together = new Barrier(2);
            var read = Task.Run(() =>
            {
                together.SignalAndWait(TestContext.Current.CancellationToken);
                shell.Conversations.Show(after, null, left);
            }, TestContext.Current.CancellationToken);

            together.SignalAndWait(TestContext.Current.CancellationToken);
            shell.Layout(new System.Drawing.Size(round % 2 == 0 ? 70 : 110, 30));
            await read;

            Assert.Equal("c28", shell.Conversations.Selected?.Id);
            Assert.Equal(32, shell.Conversations.Conversations.Count);
        }
    }

    [Fact]
    public async Task The_terminal_leaves_out_what_is_between_agents_until_it_is_asked_for()
    {
        await using var seated = await Seated.OpenAsync(TestContext.Current.CancellationToken);

        _ = await seated.AsksAsync(Seated.Orders, Seated.Billing, "Which field is the price?", "between-them", TestContext.Current.CancellationToken);
        await seated.Shell.RefreshAsync(TestContext.Current.CancellationToken);
        await seated.Shell.Settled;
        await Walking.GoAsync(seated.Shell, Viewing.Project);
        await seated.Shell.Settled;
        seated.Focus<ConversationsRegion>();

        Assert.Contains(seated.Shell.Conversations.Conversations, c => c.Id == Seated.Conversation);
        Assert.DoesNotContain(seated.Shell.Conversations.Conversations, c => c.Id == "between-them");

        // The key on the line is the one the command answers to, read off the screen and not handed in.
        var said = string.Join(' ', seated.Shell.Conversations.List.Source!.ToList().Cast<object>().Select(r => r.ToString()!.Trim()));
        Assert.Contains("In this list: Show agent-to-agent (Alt+a)", said, StringComparison.Ordinal);

        await seated.Shell.Actions().Single(a => a.Label == Shell.ShowAgentOnlyTitle).Run();
        await seated.Shell.Settled;

        Assert.Contains(seated.Shell.Conversations.Conversations, c => c.Id == "between-them");
    }

    [Fact]
    public async Task A_list_asked_for_before_the_switch_was_turned_is_not_drawn_over_the_one_asked_for_since()
    {
        var token = TestContext.Current.CancellationToken;
        using var holding = new HoldsOneListing();
        await using var seated = await Seated.OpenAsync(token, through: holding);

        _ = await seated.AsksAsync(Seated.Orders, Seated.Billing, "Which field is the price?", "between-them", token);
        await Walking.GoAsync(seated.Shell, Viewing.Project);
        await seated.Shell.Settled;
        seated.Focus<ConversationsRegion>();

        // Off the work queue, as Enter and Escape read; its answer is made, and kept back until the next read is drawn.
        holding.HoldNext();
        var late = Walking.GoAsync(seated.Shell, Viewing.Project);
        await holding.Held.WaitAsync(token);
        seated.Focus<ConversationsRegion>();

        await seated.Shell.Actions().Single(a => a.Label == Shell.ShowAgentOnlyTitle).Run();
        await seated.Shell.Settled;
        Assert.Contains(seated.Shell.Conversations.Conversations, c => c.Id == "between-them");

        holding.Release();
        await late;
        await seated.Shell.Settled;

        Assert.Contains(seated.Shell.Conversations.Conversations, c => c.Id == "between-them");
    }

    /// <summary>Keeps back the answer to one listing of conversations until it is let go.</summary>
    private sealed class HoldsOneListing() : DelegatingHandler(new SocketsHttpHandler())
    {
        private readonly TaskCompletionSource _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _let = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _hold;

        internal Task Held => _held.Task;

        internal void HoldNext() => Volatile.Write(ref _hold, 1);

        internal void Release() => _let.TrySetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var answer = await base.SendAsync(request, cancellationToken);

            if (request.RequestUri!.AbsolutePath.EndsWith("/ListConversations", StringComparison.Ordinal)
                && Interlocked.Exchange(ref _hold, 0) == 1)
            {
                _held.TrySetResult();
                await _let.Task.WaitAsync(cancellationToken);
            }

            return answer;
        }
    }

    [Fact]
    public async Task A_list_left_out_whole_says_so_in_place_of_nothing_here()
    {
        using var driving = Driving.Open();
        using var directory = Directory();
        using var shell = await OnConversationsAsync(driving, directory);

        shell.Conversations.Show([], null, new ConversationsOmitted(0, 2, 0), keys: ("Show agent-to-agent (Alt+a)", "Show archived (Alt+v)"));

        var said = string.Join(' ', shell.Conversations.List.Source!.ToList().Cast<object>().Select(r => r.ToString()!.Trim()));

        Assert.Equal(
            "2 conversations are here, but not shown. They are agent-to-agent: agents talking to each other, without you. In this list: Show agent-to-agent (Alt+a)",
            said);
        Assert.Null(shell.Conversations.Selected);
    }

    [Fact]
    public async Task Nothing_is_offered_for_a_conversation_when_there_are_none()
    {
        using var driving = Driving.Open();
        using var directory = Directory();
        using var shell = await OnConversationsAsync(driving, directory);

        Assert.DoesNotContain(shell.Actions(), a => a.Label == Shell.ArchiveTitle);
        Assert.DoesNotContain(shell.Actions(), a => a.Label == Destroying.Title);

        // Sorting and the toggle stay, because both are about the list rather than about a row --
        // and turning the toggle on is how somebody with an empty list finds out it is not empty.
        Assert.Contains(shell.Actions(), a => a.Label == Shell.ShowArchivedTitle);
    }

    [Fact]
    public async Task Destroying_describes_what_will_be_lost_before_asking_anything()
    {
        using var driving = Driving.Open();
        using var directory = Directory();
        using var shell = await OnConversationsAsync(driving, directory, Conversation("alpha-talk"));

        await shell.DestroyConversation();

        var dialog = driving.Find(Destroying.Title);
        var text = driving.Text();

        Assert.NotNull(dialog);
        Assert.Contains("alpha-talk", text, StringComparison.Ordinal);
        Assert.Contains("orders@test", text, StringComparison.Ordinal);
        Assert.Contains("4 messages", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Keeping_is_offered_first_and_is_what_enter_does()
    {
        using var driving = Driving.Open();
        using var directory = Directory();
        using var shell = await OnConversationsAsync(driving, directory, Conversation("alpha-talk"));

        await shell.DestroyConversation();

        var choosing = (ChoiceDialog)driving.Find(Destroying.Title);

        // Keep is first, so Enter without moving is the harmless answer.
        driving.Row(choosing.Choices, Destroying.Keep);
        await driving.PressThenSettleAsync(Key.Enter, () => shell.Settled);

        Assert.Equal(Destroying.Kept, shell.Said);
    }

    [Fact]
    public async Task The_wrong_identifier_destroys_nothing()
    {
        using var driving = Driving.Open();
        using var directory = Directory();
        using var shell = await OnConversationsAsync(driving, directory, Conversation("alpha-talk"));

        await shell.DestroyConversation();

        var choosing = (ChoiceDialog)driving.Find(Destroying.Title);

        driving.Row(choosing.Choices, Destroying.Destroy);
        driving.Enter();

        var typing = (TextDialog)driving.Find(Destroying.Title);

        driving.Type("alpha-tal");
        typing.Finish(taken: true);

        await shell.Settled;

        Assert.Equal(Destroying.WrongName, shell.Said);
    }

    [Fact]
    public async Task An_open_exchange_is_named_before_the_identifier_is_asked_for()
    {
        // The consequence an operator is least likely to predict, and the reason it comes first:
        // the exchange is not closed, so whoever is waiting is never told anything at all -- not
        // even the closed Result a person closing the conversation would have sent.
        using var driving = Driving.Open();
        using var directory = Directory();
        using var shell = await OnConversationsAsync(
            driving, directory, Conversation("alpha-talk", open: true));

        await shell.DestroyConversation();

        var choosing = (ChoiceDialog)driving.Find(Destroying.Title);

        driving.Row(choosing.Choices, Destroying.Destroy);
        driving.Enter();

        // Not the typed name yet.
        var consequence = (ChoiceDialog)driving.Find(Destroying.ConsequenceTitle);

        Assert.Equal(Destroying.Keep, consequence.Choices.Source!.ToList()[0]?.ToString());

        // The words from the dialog itself, and its opening words from the screen. Any phrase from the middle is a check
        // on where the wrap falls, which differs between machines; the opening words begin the first row.
        Assert.Equal(Destroying.Waiting, consequence.Described);
        Assert.Contains("An exchange in this", driving.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Declining_the_consequence_stops_before_the_identifier()
    {
        using var driving = Driving.Open();
        using var directory = Directory();
        using var shell = await OnConversationsAsync(
            driving, directory, Conversation("alpha-talk", open: true));

        await shell.DestroyConversation();

        var first = (ChoiceDialog)driving.Find(Destroying.Title);

        driving.Row(first.Choices, Destroying.Destroy);
        driving.Enter();

        var consequence = (ChoiceDialog)driving.Find(Destroying.ConsequenceTitle);

        driving.Row(consequence.Choices, Destroying.Keep);
        await driving.PressThenSettleAsync(Key.Enter, () => shell.Settled);

        Assert.Equal(Destroying.Kept, shell.Said);
        Assert.False(driving.Has(Destroying.TypeItBack));
    }
}
