using Xunit;

namespace Parley.Core.Tests;

/// <summary>
/// An agent closing its own Request to the person once the person's reply finished it (SPEC.md §5.6): the outcome
/// <c>accepted</c>, allowed only to the requester, only on a Request to the person, and only on its own turn.
/// </summary>
/// <remarks>
/// What is true of one exchange is checked here, from the names alone. Storage holds the same rule again against the
/// seats' adapters and the closing note at the instant.
/// </remarks>
[Unit]
public sealed class AcceptingTransitionTests
{
    private static readonly AgentName Orders = AgentName.Create("orders@test");
    private static readonly AgentName Billing = AgentName.Create("billing@test");
    private static readonly AgentName Person = AgentName.Create("human-user@test");
    private static readonly AgentName Parley = AgentName.Create("parley-facilitator@test");
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // orders asked the person something, and the person replied: orders owes the next word.
    private static Exchange Replied(AgentName requester, AgentName receiver)
    {
        var exchange = Exchange.Open(7, requester, receiver, T0);

        Assert.True(exchange.Clarify(receiver, T0).Succeeded);

        return exchange;
    }

    [Fact]
    public void The_requester_closes_its_own_request_to_the_person_after_the_reply()
    {
        var exchange = Replied(Orders, Person);
        var depth = exchange.ClarifyDepth;
        var at = T0.AddMinutes(5);

        var moved = exchange.Accept(Orders, at);

        Assert.True(moved.Succeeded);
        Assert.Equal(ExchangeState.Closed, exchange.State);
        Assert.Equal(ExchangeOutcome.Accepted, exchange.Outcome);
        Assert.Equal(at, exchange.ClosedUtc);
        Assert.Equal(Orders, exchange.OwedBy);
        Assert.Equal(depth, exchange.ClarifyDepth);
        Assert.Null(exchange.SettledBy);
    }

    [Fact]
    public void A_request_the_person_has_not_replied_to_is_not_the_requesters_to_close()
    {
        var exchange = Exchange.Open(7, Orders, Person, T0);

        Assert.Equal(TransitionError.NotYourTurn, exchange.Accept(Orders, T0).Error);
        Assert.Equal(ExchangeState.Open, exchange.State);
    }

    [Fact]
    public void A_request_the_agent_received_is_answered_with_a_result()
    {
        // The person asked orders something: orders owes the Result, not a closing note.
        var asked = Exchange.Open(8, Person, Orders, T0);

        Assert.Equal(TransitionError.CannotAccept, asked.Accept(Orders, T0).Error);
        Assert.Equal(AcceptProblem.NotYourRequest, asked.WhyNotTheirsToEnd(Orders));
        Assert.Equal(ExchangeState.Open, asked.State);
    }

    [Fact]
    public void Between_agents_the_requester_never_closes()
    {
        var exchange = Replied(Orders, Billing);

        Assert.Equal(TransitionError.CannotAccept, exchange.Accept(Orders, T0).Error);
        Assert.Equal(AcceptProblem.NotToThePerson, exchange.WhyNotTheirsToEnd(Orders));
        Assert.Equal(ExchangeState.Open, exchange.State);
    }

    [Fact]
    public void Parley_never_closes_its_own_question_this_way()
    {
        var exchange = Replied(Parley, Person);

        Assert.Equal(TransitionError.CannotAccept, exchange.Accept(Parley, T0).Error);
        Assert.Equal(AcceptProblem.NotToThePerson, exchange.WhyNotTheirsToEnd(Parley));
    }

    [Fact]
    public void Nobody_outside_the_exchange_can_close_it()
    {
        Assert.Equal(TransitionError.NotAParticipant, Replied(Orders, Person).Accept(Billing, T0).Error);
    }

    [Fact]
    public void A_closed_exchange_cannot_be_closed_again()
    {
        var exchange = Replied(Orders, Person);

        Assert.True(exchange.Accept(Orders, T0).Succeeded);

        Assert.Equal(TransitionError.ExchangeNotOpen, exchange.Accept(Orders, T0).Error);
    }

    [Fact]
    public void The_outcome_has_its_own_word()
    {
        Assert.Equal("accepted", OutcomeTokens.Format(ExchangeOutcome.Accepted));
        Assert.Equal(ExchangeOutcome.Accepted, OutcomeTokens.ParseExchange("accepted"));
    }
}
