using Grpc.Net.Client;
using Parley.Client.Views;
using Parley.Core;
using Xunit;

namespace Parley.Client.Tests.Views;

/// <summary>An agent answering this project in a turn another project asked for reads as working here.</summary>
/// <remarks>
/// The person, exchange #225: they wrote to an agent from one project while it worked for another, and the page showed nothing
/// happening, because a turn is reported only to the project that asked for it.
/// </remarks>
[Unit]
public sealed class TurnsElsewhereTests
{
    private static readonly AgentName Person = AgentName.Create("human-user@alpha");
    private static readonly AgentName Billing = AgentName.Create("billing@here");
    private static readonly AgentIdentity Identity = AgentIdentity.Mint();
    private static readonly DateTimeOffset Noon = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly TurnStanding Idle = new(true, null, Noon.AddHours(-1), true, 0);
    private static readonly TurnStanding Busy = new(true, Noon, null, false, 0);

    private static readonly ConversationExport Open =
        new(
            [new Message(1, 1, MessageType.Request, Person, Billing, "", """{"ask":"Pay refunds."}""", "refunds", Noon, Noon)],
            [new ExchangeSnapshot(1, ExchangeState.Open, Noon, null)],
            null);

    private static readonly IReadOnlyList<WaitingEdge> PersonWaitsOnBilling = [new WaitingEdge(Person, Billing, 1)];

    private static AgentRecord Row(
        string name, TurnStanding? turns, AgentIdentity identity = default, bool outside = false,
        AgentPresence presence = AgentPresence.Running) =>
        new(AgentName.Create(name), "mcp", AgentTier.Pull, null, null, null, true, AgentStatus.Active,
            Presence: presence, Turns: turns, OpenOutside: outside, Identity: identity);

    [Fact]
    public void A_turn_another_project_asked_for_shows_the_agent_working_here()
    {
        var rows = TurnsElsewhere.Merge(
            [Row("billing@here", Idle, Identity)], [Row("billing@here", Busy, Identity)]);

        var working = Assert.Single(WorkHere.Of("refunds", Open, PersonWaitsOnBilling, Activities.Of(Open, PersonWaitsOnBilling, rows), [], rows));

        Assert.Equal((Billing, Noon), (working.Agent, working.Busy?.Since));

        // And this project's broker is told so, which cannot know it; never of an agent it already knows to be in a turn.
        Assert.Equal([Billing], TurnsElsewhere.Names([Row("billing@here", Idle, Identity)], rows));
        Assert.Empty(TurnsElsewhere.Names([Row("billing@here", Busy, Identity)], rows));
    }

    [Fact]
    public void It_is_the_same_agent_by_its_identity_whatever_the_other_project_calls_it()
    {
        var renamed = TurnsElsewhere.Merge(
            [Row("billing@here", Idle, Identity)], [Row("invoices@here", Busy, Identity)]);
        var another = TurnsElsewhere.Merge(
            [Row("billing@here", Idle, Identity)], [Row("billing@here", Busy, AgentIdentity.Mint())]);

        Assert.Equal(Noon, Assert.Single(renamed).Turns!.RunningSince);
        Assert.Null(Assert.Single(another).Turns!.RunningSince);
    }

    [Fact]
    public void Its_own_turn_here_and_one_open_outside_Parley_are_not_replaced()
    {
        var own = new TurnStanding(true, Noon.AddMinutes(5), null, false, 0);

        var here = TurnsElsewhere.Merge(
            [Row("billing@here", own, Identity)], [Row("billing@here", Busy, Identity)]);
        var outside = TurnsElsewhere.Merge(
            [Row("billing@here", Idle, Identity, outside: true)], [Row("billing@here", Busy, Identity)]);

        Assert.Equal(Noon.AddMinutes(5), Assert.Single(here).Turns!.RunningSince);
        Assert.Null(Assert.Single(outside).Turns!.RunningSince);
    }

    [Fact]
    public void An_agent_not_attached_here_is_not_said_to_be_answering_here()
    {
        var rows = TurnsElsewhere.Merge(
            [Row("billing@here", Idle, Identity, presence: AgentPresence.Startable)], [Row("billing@here", Busy, Identity)]);

        Assert.Null(Assert.Single(rows).Turns!.RunningSince);
    }

    [Fact]
    public async Task A_project_that_never_answers_is_given_up_on()
    {
        using var hangs = new Hangs();
        ProjectSettings[] projects =
        [
            new(ProjectName.Create("alpha"), "alpha.db", "http://127.0.0.1:5407", null),
            new(ProjectName.Create("beta"), "beta.db", "http://127.0.0.1:5408", null),
        ];
        using var directory = new BrokerDirectory(
            projects,
            address => GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpHandler = hangs, DisposeHttpClient = false }));
        AgentRecord[] registry = [Row("billing@here", Idle, Identity)];

        // Each look gives up after a second, and on a busy machine the first can end before its call has left the channel.
        for (var look = 0; look < 10 && !hangs.Asked; look++)
        {
            var rows = await TurnsElsewhere
                .AddAsync(directory, projects[0], registry, TestContext.Current.CancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            Assert.Equal(registry, rows);
        }

        Assert.True(hangs.Asked, "the other project was never asked");
    }

    [Fact]
    public void How_its_last_turn_elsewhere_ended_says_nothing_here()
    {
        var rows = TurnsElsewhere.Merge(
            [Row("billing@here", Idle, Identity)],
            [Row("billing@here", new TurnStanding(true, null, Noon, true, 3), Identity)]);

        Assert.Equal(Idle, Assert.Single(rows).Turns);
    }

    /// <summary>A broker that takes every call and never answers, until the call is cancelled.</summary>
    private sealed class Hangs : HttpMessageHandler
    {
        public bool Asked { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked = true;
            await Task.Delay(Timeout.Infinite, cancellationToken);

            throw new InvalidOperationException("Never answers.");
        }
    }
}
