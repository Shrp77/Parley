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
        new([], [new ExchangeSnapshot(1, ExchangeState.Open, Noon, null)], null);

    private static readonly IReadOnlyList<WaitingEdge> PersonWaitsOnBilling = [new WaitingEdge(Person, Billing, 1)];

    private static AgentRecord Row(string name, TurnStanding? turns, AgentIdentity identity = default, bool outside = false) =>
        new(AgentName.Create(name), "mcp", AgentTier.Pull, null, null, null, true, AgentStatus.Active,
            Presence: AgentPresence.Running, Turns: turns, OpenOutside: outside, Identity: identity);

    [Fact]
    public void A_turn_another_project_asked_for_shows_the_agent_working_here()
    {
        var rows = TurnsElsewhere.Merge(
            [Row("billing@here", Idle, Identity)], Open, PersonWaitsOnBilling, [Row("billing@here", Busy, Identity)]);

        var working = Assert.Single(Activities.WorkingOn(Open, PersonWaitsOnBilling, Activities.Of(Open, PersonWaitsOnBilling, rows)));

        Assert.Equal(new WorkingHere(Billing, Noon), working);
    }

    [Fact]
    public void It_is_the_same_agent_by_its_identity_whatever_the_other_project_calls_it()
    {
        var renamed = TurnsElsewhere.Merge(
            [Row("billing@here", Idle, Identity)], Open, PersonWaitsOnBilling, [Row("invoices@here", Busy, Identity)]);
        var another = TurnsElsewhere.Merge(
            [Row("billing@here", Idle, Identity)], Open, PersonWaitsOnBilling, [Row("billing@here", Busy, AgentIdentity.Mint())]);

        Assert.Equal(Noon, Assert.Single(renamed).Turns!.RunningSince);
        Assert.Null(Assert.Single(another).Turns!.RunningSince);
    }

    [Fact]
    public void An_agent_that_owes_nothing_here_is_left_as_its_own_project_says()
    {
        var rows = TurnsElsewhere.Merge([Row("billing@here", Idle, Identity)], Open, [], [Row("billing@here", Busy, Identity)]);

        Assert.Null(Assert.Single(rows).Turns!.RunningSince);
    }

    [Fact]
    public void Its_own_turn_here_and_one_open_outside_Parley_are_not_replaced()
    {
        var own = new TurnStanding(true, Noon.AddMinutes(5), null, false, 0);

        var here = TurnsElsewhere.Merge(
            [Row("billing@here", own, Identity)], Open, PersonWaitsOnBilling, [Row("billing@here", Busy, Identity)]);
        var outside = TurnsElsewhere.Merge(
            [Row("billing@here", Idle, Identity, outside: true)], Open, PersonWaitsOnBilling, [Row("billing@here", Busy, Identity)]);

        Assert.Equal(Noon.AddMinutes(5), Assert.Single(here).Turns!.RunningSince);
        Assert.Null(Assert.Single(outside).Turns!.RunningSince);
    }

    [Fact]
    public void How_its_last_turn_elsewhere_ended_says_nothing_here()
    {
        var rows = TurnsElsewhere.Merge(
            [Row("billing@here", Idle, Identity)], Open, PersonWaitsOnBilling,
            [Row("billing@here", new TurnStanding(true, null, Noon, true, 3), Identity)]);

        Assert.Equal(Idle, Assert.Single(rows).Turns);
    }
}
