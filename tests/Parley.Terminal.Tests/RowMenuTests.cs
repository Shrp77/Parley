using Parley.Client.Views;
using Terminal.Gui.Input;
using Xunit;

namespace Parley.Terminal.Tests;

/// <summary>
/// That Enter on an agents-list row opens what can be done with that row, and nothing that withdraws anybody.
/// </summary>
/// <remarks>
/// <para>
/// <b>The owner's report of 0.36.0</b>: "it felt more natural to be in the agents section and hit enter on my user in
/// order to start a conversation." Enter on a seat row used to take that seat, which went with the typed name.
/// </para>
/// <para>
/// <b>Every test presses the key.</b> <c>Lists</c> records the rule and 0.30.4 what ignoring it cost: a key tested only
/// through its seam is a key nobody has pressed. Each was watched to fail against 0.36.0's Enter, which did nothing on
/// these rows once the seat code went.
/// </para>
/// </remarks>
[Integration]
[Slow]
public sealed class RowMenuTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Enter_on_the_persons_own_row_offers_what_a_person_does()
    {
        await using var seated = await OnAgentsAsync();

        var offered = Open(seated, seated.Shell.Held!.Seat.Name.Value);

        Assert.Equal(
            [Participation.StartTitle, Shell.YourConversationsTitle],
            offered);
    }

    [Fact]
    public async Task Enter_on_an_agents_row_offers_its_everyday_actions_and_never_a_withdrawal()
    {
        await using var seated = await OnAgentsAsync();

        var orders = Seated.Orders.Value;
        var offered = Open(seated, orders);

        Assert.Contains(Shell.StartWithTitle + orders, offered);
        Assert.Contains(Shell.ConversationsOfTitle(orders), offered);
        Assert.Contains(Responsibility.Title, offered);
        Assert.DoesNotContain(offered, label => label.Contains("nstruct", StringComparison.Ordinal));
        Assert.DoesNotContain(offered, label => label.StartsWith(Ownership.AskTitle, StringComparison.Ordinal));
        Assert.DoesNotContain(offered, label => label.StartsWith(Ownership.Title, StringComparison.Ordinal));

        // FR-019, the owner's call: retire, reinstate and purge stay behind the typed name, never one arrow away from
        // the most ordinary key there is.
        Assert.DoesNotContain(Withdrawing.Title, offered);
        Assert.DoesNotContain(Withdrawing.ReinstateTitle, offered);
        Assert.DoesNotContain(offered, label => label.Contains("etire", StringComparison.Ordinal));
        Assert.DoesNotContain(offered, label => label.Contains("urge", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_running_agent_offers_stop_and_only_one_Parley_started_offers_restart(bool startedByParley)
    {
        // SPEC.md §11.1's third way an agent ends. One open outside Parley belongs to whoever opened it: no node holds
        // its process, so nothing here can start it again. A stop still means that no work starts it once it is closed.
        await using var seated = await OnAgentsAsync();
        using var channel = Grpc.Net.Client.GrpcChannel.ForAddress(seated.Address);
        var nodes = new Parley.Transport.Nodes.NodesClient(channel);
        var agents = new Parley.Transport.Agents.AgentsClient(channel);
        var orders = Seated.Orders;

        using var joined = nodes.Join(
            new Parley.Transport.JoinRequest
            {
                Machine = orders.Machine,
                StartableRoles = { orders.Role },
                ProtocolVersion = Parley.Core.ProtocolVersion.Current,
                ReportsTurns = true,
            },
            cancellationToken: Ct);

        Assert.True(await joined.ResponseStream.MoveNext(Ct), "the node was never told it joined");

        if (startedByParley)
        {
            _ = await nodes.ReportLaunchAsync(
                new Parley.Transport.LaunchReport { Machine = orders.Machine, Agent = orders.Value, Token = "t-1" },
                cancellationToken: Ct);
        }

        using var attached = agents.Attach(
            new Parley.Transport.AttachRequest
            {
                Agent = orders.Value,
                Adapter = "test",
                Tier = Parley.Transport.AgentTier.Pull,
                ProtocolVersion = Parley.Core.ProtocolVersion.Current,
                LaunchToken = startedByParley ? "t-1" : string.Empty,
            },
            cancellationToken: Ct);

        Assert.True(await attached.ResponseStream.MoveNext(Ct), "the attach stream said nothing");

        await seated.Shell.RefreshAsync(Ct);
        await seated.Shell.Settled;
        await Walking.GoAsync(seated.Shell, Viewing.Project);
        seated.Focus<AgentsRegion>();

        var offered = Open(seated, orders.Value);

        Assert.Contains(Shell.StopThisTitle, offered);
        Assert.Equal(startedByParley, offered.Contains(Shell.RestartThisTitle));

        // Neither a supervised process nor somebody's editor is one to kill.
        Assert.DoesNotContain(Shell.KillThisTitle + orders.Value, offered);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_a_node_that_is_gone_left_running_offers_kill_and_neither_stop_nor_restart(bool stopped)
    {
        // Stopped too: a stop does not make a left process anybody's to end at its turn's end, and its row once offered Stop and
        // Restart and no Kill (review, lens 3 run B on d99806d9).
        // SPEC.md §11.1. It carries a launch token no node now holds: nothing holds its process to wait for a turn, so
        // the menu offers the one thing that can be done, and not what the broker would refuse.
        await using var seated = await OnAgentsAsync();
        using var channel = Grpc.Net.Client.GrpcChannel.ForAddress(seated.Address);
        var nodes = new Parley.Transport.Nodes.NodesClient(channel);
        var agents = new Parley.Transport.Agents.AgentsClient(channel);
        var orders = Seated.Orders;

        using var joined = nodes.Join(
            new Parley.Transport.JoinRequest
            {
                Machine = orders.Machine,
                StartableRoles = { orders.Role },
                ProtocolVersion = Parley.Core.ProtocolVersion.Current,
                ReportsTurns = true,
            },
            cancellationToken: Ct);

        Assert.True(await joined.ResponseStream.MoveNext(Ct), "the node was never told it joined");

        using var attached = agents.Attach(
            new Parley.Transport.AttachRequest
            {
                Agent = orders.Value,
                Adapter = "test",
                Tier = Parley.Transport.AgentTier.Pull,
                ProtocolVersion = Parley.Core.ProtocolVersion.Current,
                LaunchToken = "from-a-node-that-is-gone",
                ProcessId = 4242,
            },
            cancellationToken: Ct);

        Assert.True(await attached.ResponseStream.MoveNext(Ct), "the attach stream said nothing");

        if (stopped)
        {
            Assert.True((await seated.Operators.StopAsync(orders, "a test", cancellationToken: Ct)).Changed);
        }

        await seated.Shell.RefreshAsync(Ct);
        await seated.Shell.Settled;
        await Walking.GoAsync(seated.Shell, Viewing.Project);
        seated.Focus<AgentsRegion>();

        var offered = Open(seated, orders.Value);

        Assert.Contains(Shell.KillThisTitle + orders.Value, offered);
        Assert.DoesNotContain(Shell.StopThisTitle, offered);
        Assert.DoesNotContain(Shell.RestartThisTitle, offered);
        Assert.DoesNotContain(Shell.StartThisTitle, offered);
    }

    [Fact]
    public async Task Choosing_an_agents_conversations_filters_the_list_says_so_and_Esc_clears_it()
    {
        await using var seated = await OnAgentsAsync();

        // `billing` is in no conversation in the fixture and `orders` is in `room`, so the filter's two answers differ.
        Choose(seated, Seated.Billing.Value, Shell.ConversationsOfTitle(Seated.Billing.Value));
        await seated.Shell.Settled;

        Assert.Equal(Seated.Billing, seated.Shell.ConversationsOf);
        Assert.DoesNotContain(seated.Shell.Conversations.Conversations, row => row.Id == Seated.Conversation);
        Assert.Contains(
            Drawn.Rows(seated.Shell.Conversations.List),
            row => string.Equals(row.Trim(), ConversationsRegion.FilteredTo(Seated.Billing).Trim(), StringComparison.Ordinal));

        await seated.Session.PressThenSettleAsync(Key.Esc, () => seated.Shell.Settled);

        Assert.Null(seated.Shell.ConversationsOf);
        Assert.Contains(seated.Shell.Conversations.Conversations, row => row.Id == Seated.Conversation);

        // And Esc cleared the filter rather than leaving the project: the list is still this project's.
        Assert.Equal(Viewing.Project, seated.Shell.Place.Viewing);
    }

    [Fact]
    public async Task Starting_a_conversation_from_an_agents_row_does_not_ask_which_agent_again()
    {
        await using var seated = await OnAgentsAsync();

        Choose(seated, Seated.Orders.Value, Shell.StartWithTitle + Seated.Orders.Value);
        await seated.Shell.Settled;

        Assert.False(seated.Session.Has(Participation.WhichPeer), "the peer picker opened for a peer already chosen");
        Assert.True(seated.Session.Has(Participation.NameTitle), "the naming dialog did not open");
    }

    [Fact]
    public async Task Enter_is_named_on_the_agents_pane_where_it_acts()
    {
        // A key the surface takes and does not name is one nobody finds (T066).
        await using var seated = await OnAgentsAsync();

        Assert.Contains(seated.Shell.Actions(), action => action.Label == Shell.RowMenuTitle);
    }

    /// <summary>The seated fixture, on the project view with the agents pane focused.</summary>
    private static async Task<Seated> OnAgentsAsync()
    {
        var seated = await Seated.OpenAsync(Ct);

        await Walking.GoAsync(seated.Shell, Viewing.Project);
        seated.Focus<AgentsRegion>();

        return seated;
    }

    private static string TitleOf(string row) =>
        Parley.Core.AgentName.Create(row) is { } name && Parley.Core.PersonSeat.Is(name) ? row : Seated.MenuOf(name);

    /// <summary>Puts the cursor on a row, presses Enter, and reads what the menu offers.</summary>
    private static IReadOnlyList<string> Open(Seated seated, string row)
    {
        seated.Session.Row(seated.Shell.Agents.List, row);
        seated.Session.Enter();

        var menu = (ChoiceDialog)seated.Session.Find(TitleOf(row));

        return [.. menu.Choices.Source!.ToList().Cast<object?>().Select(choice => choice?.ToString() ?? string.Empty)];
    }

    /// <summary>Opens a row's menu and chooses one entry by pressing Enter on it.</summary>
    private static void Choose(Seated seated, string row, string entry)
    {
        Open(seated, row);

        var menu = (ChoiceDialog)seated.Session.Find(TitleOf(row));

        seated.Session.Row(menu.Choices, entry);
        seated.Session.Enter();
    }
}
