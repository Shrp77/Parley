using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Server.Tests;

/// <summary>
/// An agent's closing note on its own Request to the person, over a real socket (SPEC.md §5.6): the flag, the outcome
/// and the refusal each cross the wire, and the person is left owing nothing.
/// </summary>
[Integration]
public sealed class AcceptingOverTheWireTests
{
    private const string Conversation = "release-141";

    private static readonly string Person = PersonSeat.On(ProjectName.Create("test")).Value;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<long> AskAsync(AttachedClient from, string to, string text)
    {
        var sent = Assert.Single((await from.Client.RequestAsync(
            Requests.Open(from.Name, to, text, Conversation), cancellationToken: Ct)).Outcomes);

        Assert.True(sent.Ok, sent.Rejection.ToString());

        return sent.ExchangeId;
    }

    private static Wire.ClarifyRequest Say(AttachedClient from, long exchange, string text, bool accept = false) => new()
    {
        From = from.Name,
        ExchangeId = exchange,
        ResponderModel = "claude-opus-5",
        PayloadJson = $$"""{"text":"{{text}}"}""",
        AcceptReply = accept
    };

    [Fact]
    public async Task The_note_closes_the_request_as_accepted_and_nothing_waits_on_the_person()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var seat = await AttachedClient.AttachAsync(broker, Person, cancellationToken: Ct, adapter: PersonSeat.Adapter);
        await using var orders = await AttachedClient.AttachAsync(broker, "orders@alpha", cancellationToken: Ct);

        var asked = await AskAsync(orders, Person, "Merge PR 141");

        Assert.True((await seat.Client.ClarifyAsync(Say(seat, asked, "141 merged"), cancellationToken: Ct)).Ok);

        var said = await orders.Client.ClarifyAsync(Say(orders, asked, "Thanks", accept: true), cancellationToken: Ct);

        Assert.True(said.Ok, said.ToString());
        Assert.True(said.Accepted);

        var export = await broker.ConnectAsOperator().ExportAsync(
            new Wire.ExportRequest { ConversationId = Conversation }, cancellationToken: Ct);

        Assert.Equal(Wire.ExchangeOutcome.Accepted, export.Exchanges.Single(e => e.ExchangeId == asked).Outcome);

        var waiting = await broker.ConnectAsOperator().DescribeWaitingAsync(new Wire.Empty(), cancellationToken: Ct);

        Assert.DoesNotContain(waiting.Edges, e => e.ExchangeId == asked);
    }

    [Fact]
    public async Task A_note_on_a_request_the_agent_received_is_refused_with_why()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var seat = await AttachedClient.AttachAsync(broker, Person, cancellationToken: Ct, adapter: PersonSeat.Adapter);
        await using var orders = await AttachedClient.AttachAsync(broker, "orders@alpha", cancellationToken: Ct);

        var asked = await AskAsync(seat, orders.Name, "export the invoices");

        var said = await orders.Client.ClarifyAsync(Say(orders, asked, "done", accept: true), cancellationToken: Ct);

        Assert.False(said.Ok);
        Assert.Equal(Wire.TransitionError.CannotAccept, said.Refusal);
        Assert.Equal(Wire.AcceptProblem.NotYourRequest, said.CannotAccept);
        Assert.False(said.Accepted);
    }
}
