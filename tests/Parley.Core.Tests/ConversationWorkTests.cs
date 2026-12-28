using Xunit;

namespace Parley.Core.Tests;

/// <summary>The one rule for which conversations an agent is at work on (FR-001, SPEC.md §11.6).</summary>
[Unit]
public sealed class ConversationWorkTests
{
    private static readonly AgentName Me = AgentName.Create("human-user@alpha");
    private static readonly AgentName Orders = AgentName.Create("orders@here");
    private static readonly AgentName Billing = AgentName.Create("billing@here");
    private static readonly DateTimeOffset Noon = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly TurnStanding Idle = new(true, null, Noon, true, 0);
    private static readonly TurnStanding Turn = new(true, Noon, null, false, 0);
    private static readonly TurnStanding Helper = Idle with { BackgroundTasks = 1 };
    private static readonly TaskLink Eight = BackgroundTaskText.Link("exchange #8")!;

    private static AgentRecord Row(TurnStanding? turns, AgentPresence presence = AgentPresence.Running, AgentName? name = null) =>
        new(name ?? Orders, "mcp", AgentTier.Pull, null, null, null, true, AgentStatus.Active, Presence: presence, Turns: turns);

    private static TurnStanding Linked(TurnStanding turns, string link) =>
        turns with { BackgroundTasks = 1, Tasks = [new BackgroundTask("a", TaskKind.Agent, "Update the shop", Link: BackgroundTaskText.Link(link))] };

    public static TheoryData<string, AgentRecord, Busy> Agents() => new()
    {
        { "a turn", Row(Turn), Busy.Turn },
        { "a turn told as its session goes", Row(Turn, AgentPresence.Startable), Busy.Turn },
        { "a helper", Row(Helper), Busy.Background },
        { "nothing", Row(Idle), Busy.No },
        { "no node reports it", Row(TurnStanding.Unreported), Busy.Unknown },
        { "no standing at all", Row(null), Busy.Unknown },
        { "opened outside Parley", Row(Turn) with { OpenOutside = true }, Busy.Unknown },
        { "not running", Row(TurnStanding.Unreported, AgentPresence.Startable), Busy.No },
        { "a helper of one that is gone", Row(Helper, AgentPresence.Startable), Busy.No },
        { "a helper whose runner cannot go on", Row(Helper with { Problem = RunnerProblem.Create(RunnerProblemKind.SignedOut, "", null, Noon) }), Busy.No },
        { "a helper and a start that waits for memory", Row(Helper with { Memory = new MemoryWait(Noon, 1, 2) }), Busy.No },
        { "a helper of one the person stopped", Row(Helper) with { HeldUtc = Noon, HeldFor = HoldReason.Person }, Busy.No },
        { "the person", Row(null, name: Me), Busy.No },
    };

    [Theory]
    [MemberData(nameof(Agents))]
    public void An_agent_is_busy_or_at_rest_or_nobody_can_say(string what, AgentRecord agent, Busy busy) =>
        Assert.True(AgentAtWork.BusyOf(agent) == busy, $"{what} read as {AgentAtWork.BusyOf(agent)}");

    [Fact]
    public void Its_links_are_those_that_run_and_those_whose_result_is_not_read()
    {
        LinkedWork unread = new(BackgroundTaskText.Link("exchange #9")!, Noon);
        LinkedWork stopped = new(BackgroundTaskText.Link("exchange #7")!, Noon, Noon);

        var running = Linked(Idle, "exchange #8") with { Linked = [unread, stopped] };

        Assert.Equal(["8", "9"], AgentAtWork.Of(Row(running)).Links.Select(link => link.Target));

        // After the helper ended nothing runs, and the result is still to be read.
        Assert.Equal((Busy.No, 1), (AgentAtWork.Of(Row(Idle with { Linked = [unread] })).Now, AgentAtWork.Of(Row(Idle with { Linked = [unread] })).Links.Count));

        // Waiting for memory does not end what runs already.
        Assert.Equal(2, AgentAtWork.Of(Row(running with { Memory = new MemoryWait(Noon, 1, 2) })).Links.Count);
    }

    [Fact]
    public void No_link_counts_where_no_turn_can_follow_or_nobody_can_say()
    {
        var running = Linked(Idle, "exchange #8");

        Assert.Empty(AgentAtWork.Of(Row(running, AgentPresence.Startable)).Links);
        Assert.Empty(AgentAtWork.Of(Row(running) with { OpenOutside = true }).Links);
        Assert.Empty(AgentAtWork.Of(Row(running with { Problem = RunnerProblem.Create(RunnerProblemKind.OutOfCredit, "", null, Noon) })).Links);
        Assert.Empty(AgentAtWork.Of(Row(running) with { HeldUtc = Noon, HeldFor = HoldReason.Person }).Links);
        Assert.Empty(AgentAtWork.Of(Row(Linked(Idle, "file:notes.md"))).Links);
    }

    [Fact]
    public void Another_projects_turn_counts_for_an_agent_that_is_here_and_not_known_to_be_in_one()
    {
        Assert.Equal(Busy.Turn, AgentAtWork.BusyOf(AgentAtWork.WithTurnElsewhere(Row(Idle), Noon)));
        Assert.Equal(Busy.Turn, AgentAtWork.BusyOf(AgentAtWork.WithTurnElsewhere(Row(TurnStanding.Unreported), Noon)));
        Assert.Equal(Busy.No, AgentAtWork.BusyOf(AgentAtWork.WithTurnElsewhere(Row(Idle, AgentPresence.Startable), Noon)));
        Assert.Equal(Noon, AgentAtWork.WithTurnElsewhere(Row(Turn), Noon.AddHours(1)).Turns!.RunningSince);
    }

    private static OpenWork Open(
        long exchange, AgentName from, AgentName to, AgentName owes, bool collected = true, bool replyRead = false, string conversation = "prices") =>
        new(exchange, conversation, from, to, owes, collected, replyRead);

    [Fact]
    public void A_request_is_held_from_when_it_is_collected_whoever_has_the_next_word()
    {
        Assert.Equal([new HeldRequest(Orders, "prices", 1)], HeldRequest.Of([Open(1, Me, Orders, Orders)]));
        Assert.Equal([new HeldRequest(Orders, "prices", 1)], HeldRequest.Of([Open(1, Me, Orders, Me)]));
        Assert.Empty(HeldRequest.Of([Open(1, Me, Orders, Orders, collected: false)]));
    }

    [Fact]
    public void One_that_holds_none_there_holds_its_own_once_it_read_the_reply()
    {
        var own = Open(1, Orders, Me, Orders, collected: false, replyRead: true);

        Assert.Equal([new HeldRequest(Orders, "prices", 1)], HeldRequest.Of([own]));
        Assert.Empty(HeldRequest.Of([own with { ReplyRead = false }]));
        Assert.Empty(HeldRequest.Of([own with { OwedBy = Me }]));

        // One it received there comes first, and one it received elsewhere does not matter.
        Assert.Equal([2L], HeldRequest.Of([own, Open(2, Billing, Orders, Orders)]).Select(request => request.Exchange));
        Assert.Equal([1L, 2L], HeldRequest.Of([own, Open(2, Billing, Orders, Orders, conversation: "other")]).Select(request => request.Exchange));
    }

    private static IReadOnlyList<WorkPlace> Places(AgentAtWork agent, params HeldRequest[] held) =>
        ConversationWork.Of([agent], held, number => number == 8 ? "prices" : null);

    [Fact]
    public void A_busy_agent_is_at_work_on_what_it_holds_and_one_at_rest_or_unknown_is_not()
    {
        HeldRequest held = new(Orders, "refunds", 3);

        Assert.Equal([new WorkPlace(Orders, "refunds", 3, false)], Places(new(Orders, Busy.Turn, []), held));
        Assert.Equal([new WorkPlace(Orders, "refunds", 3, false)], Places(new(Orders, Busy.Background, []), held));
        Assert.Empty(Places(new(Orders, Busy.No, []), held));
        Assert.Empty(Places(new(Orders, Busy.Unknown, []), held));
        Assert.Empty(Places(new(Billing, Busy.Turn, []), held));
        Assert.Empty(Places(new(Orders, Busy.Turn, [])));
    }

    [Fact]
    public void A_link_places_it_in_the_conversation_the_exchange_is_in_and_only_when_that_is_known()
    {
        Assert.Equal([new WorkPlace(Orders, "prices", 8, true)], Places(new(Orders, Busy.No, [Eight])));
        Assert.Equal([new WorkPlace(Orders, "stock", null, true)], Places(new(Orders, Busy.Background, [BackgroundTaskText.Link("conversation:stock")!])));

        // A number no exchange of this project has: numbers repeat between projects.
        Assert.Empty(Places(new(Orders, Busy.Background, [BackgroundTaskText.Link("exchange #9")!])));
    }
}
