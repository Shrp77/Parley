using Xunit;

namespace Parley.Core.Tests;

/// <summary>
/// An agent taking back its own Request to the person before they have replied (SPEC.md §5.6): the outcome
/// <c>withdrawn</c>, allowed only to the requester, only on a Request to the person, and only while the person owes the
/// next move.
/// </summary>
/// <remarks>
/// The other half of <see cref="AcceptingTransitionTests"/>: the same exchange allows one or the other, never both.
/// </remarks>
[Unit]
public sealed class WithdrawingTransitionTests
{
    private static readonly AgentName Orders = AgentName.Create("orders@test");
    private static readonly AgentName Billing = AgentName.Create("billing@test");
    private static readonly AgentName Person = AgentName.Create("human-user@test");
    private static readonly AgentName Parley = AgentName.Create("parley-facilitator@test");
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_requester_takes_back_its_own_request_while_the_person_owes_the_next_move()
    {
        var exchange = Exchange.Open(7, Orders, Person, T0);
        var at = T0.AddMinutes(5);

        var moved = exchange.Withdraw(Orders, at);

        Assert.True(moved.Succeeded);
        Assert.Equal(ExchangeState.Closed, exchange.State);
        Assert.Equal(ExchangeOutcome.Withdrawn, exchange.Outcome);
        Assert.Equal(at, exchange.ClosedUtc);
        Assert.Equal(Person, exchange.OwedBy);
        Assert.Equal(0, exchange.ClarifyDepth);
        Assert.Null(exchange.SettledBy);
    }

    [Fact]
    public void It_can_be_taken_back_again_once_the_agent_has_answered_what_the_person_asked()
    {
        var exchange = Exchange.Open(7, Orders, Person, T0);

        Assert.True(exchange.Clarify(Person, T0).Succeeded);
        Assert.True(exchange.Clarify(Orders, T0).Succeeded);

        Assert.True(exchange.Withdraw(Orders, T0).Succeeded);
    }

    [Fact]
    public void Once_the_person_has_replied_it_is_read_and_not_taken_back()
    {
        var exchange = Exchange.Open(7, Orders, Person, T0);

        Assert.True(exchange.Clarify(Person, T0).Succeeded);

        Assert.Equal(TransitionError.CannotAccept, exchange.Withdraw(Orders, T0).Error);
        Assert.Equal(AcceptProblem.Replied, exchange.WhyNotWithdrawn(Orders));
        Assert.Equal(ExchangeState.Open, exchange.State);
    }

    [Fact]
    public void No_exchange_allows_both_endings_at_once()
    {
        var waiting = Exchange.Open(7, Orders, Person, T0);
        var replied = Exchange.Open(8, Orders, Person, T0);

        Assert.True(replied.Clarify(Person, T0).Succeeded);

        Assert.False(waiting.Accept(Orders, T0).Succeeded);
        Assert.True(waiting.Withdraw(Orders, T0).Succeeded);
        Assert.False(replied.Withdraw(Orders, T0).Succeeded);
        Assert.True(replied.Accept(Orders, T0).Succeeded);
    }

    [Fact]
    public void A_request_the_agent_received_is_answered_with_a_result()
    {
        var asked = Exchange.Open(8, Person, Orders, T0);

        Assert.Equal(TransitionError.CannotAccept, asked.Withdraw(Orders, T0).Error);
        Assert.Equal(AcceptProblem.NotYourRequest, asked.WhyNotWithdrawn(Orders));
        Assert.Equal(ExchangeState.Open, asked.State);
    }

    [Fact]
    public void The_person_does_not_take_back_what_the_agent_asked()
    {
        var exchange = Exchange.Open(7, Orders, Person, T0);

        Assert.Equal(TransitionError.CannotAccept, exchange.Withdraw(Person, T0).Error);
        Assert.Equal(AcceptProblem.NotYourRequest, exchange.WhyNotWithdrawn(Person));
    }

    [Fact]
    public void Between_agents_the_requester_never_closes()
    {
        var exchange = Exchange.Open(7, Orders, Billing, T0);

        Assert.Equal(TransitionError.CannotAccept, exchange.Withdraw(Orders, T0).Error);
        Assert.Equal(AcceptProblem.NotToThePerson, exchange.WhyNotWithdrawn(Orders));
        Assert.Equal(ExchangeState.Open, exchange.State);
    }

    [Fact]
    public void Parley_never_takes_back_its_own_question()
    {
        var exchange = Exchange.Open(7, Parley, Person, T0);

        Assert.Equal(TransitionError.CannotAccept, exchange.Withdraw(Parley, T0).Error);
        Assert.Equal(AcceptProblem.NotToThePerson, exchange.WhyNotWithdrawn(Parley));
    }

    [Fact]
    public void Nobody_outside_the_exchange_can_take_it_back()
    {
        Assert.Equal(TransitionError.NotAParticipant, Exchange.Open(7, Orders, Person, T0).Withdraw(Billing, T0).Error);
    }

    [Fact]
    public void A_closed_exchange_cannot_be_taken_back()
    {
        var exchange = Exchange.Open(7, Orders, Person, T0);

        Assert.True(exchange.Withdraw(Orders, T0).Succeeded);

        Assert.Equal(TransitionError.ExchangeNotOpen, exchange.Withdraw(Orders, T0).Error);
    }

    [Fact]
    public void The_outcome_has_its_own_word()
    {
        Assert.Equal("withdrawn", OutcomeTokens.Format(ExchangeOutcome.Withdrawn));
        Assert.Equal(ExchangeOutcome.Withdrawn, OutcomeTokens.ParseExchange("withdrawn"));
    }
}
