using Parley.Client.Rendering;
using Parley.Client.Views;
using Parley.Core;
using Xunit;

namespace Parley.Client.Tests.Views;

/// <summary>What is said of an agent that stopped with nothing sent, and of a conversation in which nothing is left (FR-017 to FR-021).</summary>
[Unit]
public sealed class StoppedWorkTests
{
    private static readonly AgentName Me = AgentName.Create("human-user@alpha");
    private static readonly AgentName Orders = AgentName.Create("orders@here");
    private static readonly AgentName Billing = AgentName.Create("billing@here");
    private static readonly DateTimeOffset Noon = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Stop = Noon.AddMinutes(163);
    private static readonly TurnStanding Idle = new(true, null, Stop, true, 0);
    private static readonly LinkedWork Eight = new(BackgroundTaskText.Link("exchange #8")!, Noon, Stop);

    private static Message Said(long id, long exchange, AgentName from, AgentName to, DateTimeOffset at, MessageType type = MessageType.Request) =>
        new(id, exchange, type, from, to, "", """{"ask":"Update the prices."}""", "prices", at, at);

    /// <summary>The person asked exchange 8 and it was answered before the helper began.</summary>
    private static ConversationExport Export(ExchangeState state = ExchangeState.Closed, params Message[] more)
    {
        Message[] messages = [Said(1, 8, Me, Orders, Noon.AddHours(-1)), .. more];

        return new(
            messages,
            [.. messages.Select(m => m.ExchangeId).Distinct().Select(x => new ExchangeSnapshot(x, x == 8 ? state : ExchangeState.Open, Noon, null))],
            null);
    }

    private static AgentRecord Row(AgentName name, TurnStanding? turns, AgentPresence presence = AgentPresence.Running) =>
        new(name, "mcp", AgentTier.Pull, null, null, null, true, AgentStatus.Active, Presence: presence, Turns: turns);

    private static IReadOnlyList<WorkHere> Work(ConversationExport export, IReadOnlyList<AgentRecord>? rows) =>
        WorkHere.Of("prices", export, [], Activities.Of(export, [], rows), [], rows);

    private static IReadOnlyList<StoppedWork> Of(ConversationExport export, params AgentRecord[] rows) =>
        StoppedWork.Of(export, Work(export, rows), rows);

    private static string Say(StoppedWork line) => line.Says("orders", Stop.AddMinutes(5), PersonClock.Utc);

    [Fact]
    public void It_says_when_it_stopped_and_that_nothing_is_open()
    {
        var line = Assert.Single(Of(Export(), Row(Orders, Idle with { Linked = [Eight] })));

        Assert.Equal(new RequestHere(8, 1, Closed: true), line.On);
        Assert.Equal("orders stopped working at 14:43 and sent nothing after that. Nothing is open here now.", Say(line));
        Assert.Contains("stopped working on 25 Dec at 14:43", line.Says("orders", Stop.AddDays(1), PersonClock.Utc), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, "Exchange #9 is still open.")]
    [InlineData(2, "Exchanges #9 and #10 are still open.")]
    [InlineData(5, "Exchanges #9, #10, #11 and 2 more are still open.")]
    public void It_names_what_is_open_here_up_to_three(int open, string says)
    {
        var others = Enumerable.Range(0, open).Select(i => Said(10 + i, 9 + i, Me, Billing, Noon.AddHours(-1))).ToArray();
        var line = Assert.Single(Of(Export(ExchangeState.Closed, others), Row(Orders, Idle with { Linked = [Eight] })));

        Assert.Equal("orders stopped working at 14:43. Nothing new has come from it yet. " + says, Say(line));
    }

    [Fact]
    public void It_goes_when_the_agent_sends_anything_here_after_the_work_began()
    {
        var row = Row(Orders, Idle with { Linked = [Eight] });

        Assert.Single(Of(Export(ExchangeState.Closed, Said(2, 8, Orders, Me, Noon.AddMinutes(-1), MessageType.Result)), row));
        Assert.Empty(Of(Export(ExchangeState.Closed, Said(2, 9, Orders, Me, Noon.AddMinutes(1))), row));
        Assert.Single(Of(Export(ExchangeState.Closed, Said(2, 9, Billing, Me, Noon.AddMinutes(1))), row));
    }

    [Fact]
    public void It_goes_when_the_agent_works_here_again()
    {
        LinkedWork again = new(Eight.Link, Stop.AddMinutes(1));

        Assert.Empty(Of(Export(), Row(Orders, Idle with { Linked = [again, Eight] })));

        // A turn it has ended since, while it holds a Request here, was work here too; elsewhere it was not.
        var later = Idle with { LastEnded = Stop.AddMinutes(9), Linked = [Eight] };

        Assert.Empty(Of(Export(ExchangeState.Open), Row(Orders, later)));
        Assert.Single(Of(Export(), Row(Orders, later)));
        Assert.Single(Of(Export(ExchangeState.Open), Row(Orders, Idle with { Linked = [Eight] })));
    }

    [Fact]
    public void Where_the_request_already_says_that_it_owes_a_word_that_is_enough()
    {
        var export = Export(ExchangeState.Open);
        AgentRecord[] rows = [Row(Orders, Idle with { Linked = [Eight] })];
        NotWorkingHere rest = new(Orders, Noon, RestReason.Stopped, 0, null, null, null, "orders") { Exchange = 8 };

        Assert.Empty(StoppedWork.Of(export, WorkHere.Of("prices", export, [], Activities.Of(export, [], rows), [rest], rows), rows));
    }

    [Fact]
    public void Only_the_latest_of_an_agents_work_here_is_said_and_none_for_the_conversation_alone_or_another_place()
    {
        var export = Export(ExchangeState.Closed, Said(2, 9, Me, Orders, Noon.AddHours(-1)));
        LinkedWork nine = new(BackgroundTaskText.Link("exchange #9")!, Noon, Stop.AddMinutes(1));
        LinkedWork elsewhere = new(BackgroundTaskText.Link("exchange #70")!, Noon, Stop.AddMinutes(2));
        LinkedWork whole = new(BackgroundTaskText.Link("conversation:prices")!, Noon, Stop.AddMinutes(3));

        Assert.Equal(9, Assert.Single(Of(export, Row(Orders, Idle with { Linked = [Eight, nine, elsewhere, whole] }))).On.Exchange);
        Assert.Empty(Of(export, Row(Orders, Idle with { Linked = [elsewhere, whole] })));
    }

    [Fact]
    public void Finished_is_said_only_when_nothing_is_open_and_every_agent_here_is_known_to_rest()
    {
        var closed = Export();

        Assert.True(Finished(closed, Row(Orders, Idle)));

        // One that is not in it has no say.
        Assert.True(Finished(closed, Row(Orders, Idle), Row(Billing, TurnStanding.Unreported)));

        // One with a turn and no Request here is no evidence either way: it is known, and claimed nowhere.
        Assert.True(Finished(closed, Row(Orders, Idle with { RunningSince = Noon })));

        Assert.False(Finished(Export(ExchangeState.Open), Row(Orders, Idle)));
        Assert.False(Finished(closed, Row(Orders, TurnStanding.Unreported)));
        Assert.False(Finished(closed, Row(Orders, Idle with { Linked = [Eight with { Stopped = null }] })));
        Assert.False(Finished(new ConversationExport([], [], null), Row(Orders, Idle)));
        Assert.False(StoppedWork.IsFinished(closed, Work(closed, null), null));

        static bool Finished(ConversationExport export, params AgentRecord[] rows) => StoppedWork.IsFinished(export, Work(export, rows), rows);
    }

    [Fact]
    public void Finished_is_not_said_while_an_agent_here_runs_something_that_it_did_not_say_the_place_of()
    {
        var closed = Export();
        BackgroundTask nowhere = new("a", TaskKind.Agent, "Review");
        var elsewhere = nowhere with { Id = "b", Link = BackgroundTaskText.Link("exchange #70") };

        // Not listed, listed with no link, and one of two placed.
        Assert.False(Finished(Row(Orders, Idle with { BackgroundTasks = 1 })));
        Assert.False(Finished(Row(Orders, Idle with { BackgroundTasks = 1, Tasks = [nowhere] })));
        Assert.False(Finished(Row(Orders, Idle with { BackgroundTasks = 2, Tasks = [elsewhere, nowhere] })));
        Assert.False(Finished(Row(Orders, Idle with { RunningSince = Noon, BackgroundTasks = 1, Tasks = [nowhere] })));

        // A turn that waits for memory ends nothing that runs.
        MemoryWait waits = new(Noon, 1, 2);
        Assert.False(Finished(Row(Orders, Idle with { BackgroundTasks = 1, Tasks = [nowhere], Memory = waits })));
        Assert.True(Finished(Row(Orders, Idle with { BackgroundTasks = 1, Tasks = [elsewhere], Memory = waits })));

        // Placed in another conversation, run by one that is not in this one, or by one that no turn can follow.
        Assert.True(Finished(Row(Orders, Idle with { BackgroundTasks = 1, Tasks = [elsewhere] })));
        Assert.True(Finished(Row(Orders, Idle), Row(Billing, Idle with { BackgroundTasks = 1, Tasks = [nowhere] })));
        Assert.True(Finished(Row(Orders, Idle with { BackgroundTasks = 1, Tasks = [nowhere] }, AgentPresence.Startable)));

        bool Finished(params AgentRecord[] rows) => StoppedWork.IsFinished(closed, Work(closed, rows), rows);
    }

    [Fact]
    public void Neither_line_says_that_the_agent_finished_its_work()
    {
        // FR-019.
        var line = Assert.Single(Of(Export(), Row(Orders, Idle with { Linked = [Eight] })));

        Assert.DoesNotContain("finish", Say(line), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Finished. Nothing is open in this conversation, and no agent is working on it.", StoppedWork.Finished);
    }
}
