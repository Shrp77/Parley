using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Server.Tests;

/// <summary>
/// A Result that hands the person steps in order, over a real socket (SPEC.md §5.3): the flag, what is held, what opens next
/// and what was not handed over each cross the wire, and whatever the person has open is told of the next step.
/// </summary>
[Integration]
public sealed class StepsInOrderOverTheWireTests
{
    private const string Person = "human-user@test";
    private const string Billing = "billing@test";
    private const string Orders = "orders@test";
    private const string Conversation = "spring-prices";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(long Asked, Wire.SayReply Reply)> HandOverAsync(
        AttachedClient requester, AttachedClient billing, params string[] steps)
    {
        var asked = Assert.Single((await requester.Client.RequestAsync(
            Requests.Open(requester.Name, Billing, "turn on the spring prices", Conversation), cancellationToken: Ct)).Outcomes).ExchangeId;
        _ = await DrainAsync(billing);

        var result = Requests.Result(Billing, asked, "done");
        result.Todos.AddRange(steps);
        result.TodosInOrder = true;

        return (asked, await billing.Client.ResultAsync(result, cancellationToken: Ct));
    }

    private static async Task<Wire.InboxReply> DrainAsync(AttachedClient agent) =>
        await agent.Client.DrainInboxAsync(new Wire.DrainInboxRequest { Agent = agent.Name }, cancellationToken: Ct);

    [Fact]
    public async Task The_first_opens_and_every_reader_gets_the_rest_as_held()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var seat = await AttachedClient.AttachAsync(broker, Person, cancellationToken: Ct, adapter: PersonSeat.Adapter);
        await using var billing = await AttachedClient.AttachAsync(broker, Billing, cancellationToken: Ct);

        const string Second = "Merge https://example.com/acme/billing/pull/155";
        var (_, reply) = await HandOverAsync(seat, billing, "Merge 152", Second, "Turn on the prices");

        Assert.True(reply.Ok, reply.ToString());
        var first = reply.Todos[0].ExchangeId;
        Assert.Equal([(first, false), (first, true), (first, true)], reply.Todos.Select(t => (t.ExchangeId, t.Held)));

        var export = await broker.ConnectAsOperator().ExportAsync(
            new Wire.ExportRequest { ConversationId = Conversation }, cancellationToken: Ct);
        Assert.Equal([Second, "Turn on the prices"], export.Exchanges.Single(e => e.ExchangeId == first).HeldSteps);

        var read = await billing.Client.ReadExchangeAsync(
            new Wire.ReadExchangeRequest { AskingAs = Billing, ExchangeId = first }, cancellationToken: Ct);
        Assert.Contains(Second, read.HeldSteps, StringComparison.Ordinal);

        // What the agent is shown of its own open requests names them too, beside a message from the person.
        _ = await seat.Client.RequestAsync(Requests.Open(Person, Billing, "which one is first?", Conversation), cancellationToken: Ct);
        var own = Assert.Single(Assert.Single((await DrainAsync(billing)).Messages).Settleable);
        Assert.Equal([Second, "Turn on the prices"], own.HeldSteps);
    }

    [Fact]
    public async Task Marking_the_first_done_names_the_next_and_tells_whatever_else_the_person_has_open()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var seat = await AttachedClient.AttachAsync(broker, Person, cancellationToken: Ct, adapter: PersonSeat.Adapter);
        await using var orders = await AttachedClient.AttachAsync(broker, Orders, cancellationToken: Ct);
        await using var billing = await AttachedClient.AttachAsync(broker, Billing, cancellationToken: Ct);

        var (_, reply) = await HandOverAsync(orders, billing, "Merge 152", "Merge 155");
        var first = reply.Todos[0].ExchangeId;

        Assert.Equal(1, (await seat.WaitForNoticeAsync(TimeSpan.FromSeconds(5))).MessagesWaiting);
        _ = await DrainAsync(seat);

        // Only what is said from here on: the notice of the first step would answer for the second.
        lock (seat.Notices)
        {
            seat.Notices.Clear();
        }

        var done = await seat.Client.ResultAsync(Requests.Result(Person, first, "done"), cancellationToken: Ct);
        Assert.True(done.Ok, done.ToString());

        Assert.Equal(1, (await seat.WaitForNoticeAsync(TimeSpan.FromSeconds(5))).MessagesWaiting);

        var next = Assert.Single((await DrainAsync(seat)).Messages).Message.ExchangeId;
        var told = Assert.Single((await DrainAsync(billing)).Messages).Steps;

        Assert.Equal((first, next, "Merge 155"), (told.ExchangeId, told.NextExchange, told.NextLine));
        Assert.Empty(told.NotHandedOver);
    }

    [Fact]
    public async Task Closing_the_first_tells_the_agent_what_was_not_handed_over()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var seat = await AttachedClient.AttachAsync(broker, Person, cancellationToken: Ct, adapter: PersonSeat.Adapter);
        await using var billing = await AttachedClient.AttachAsync(broker, Billing, cancellationToken: Ct);

        var (_, reply) = await HandOverAsync(seat, billing, "Merge 152", "Merge 155", "Turn on the prices");
        var first = reply.Todos[0].ExchangeId;

        Assert.True((await broker.ConnectAsOperator().CloseRequestAsync(
            new Wire.CloseRequestRequest { ExchangeId = first }, cancellationToken: Ct)).Changed);

        var told = Assert.Single((await DrainAsync(billing)).Messages).Steps;

        Assert.Equal((first, 0L, string.Empty), (told.ExchangeId, told.NextExchange, told.NextLine));
        Assert.Equal(["Merge 155", "Turn on the prices"], told.NotHandedOver);
    }

    [Fact]
    public async Task An_agent_that_withdraws_the_first_is_told_in_the_reply()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var seat = await AttachedClient.AttachAsync(broker, Person, cancellationToken: Ct, adapter: PersonSeat.Adapter);
        await using var billing = await AttachedClient.AttachAsync(broker, Billing, cancellationToken: Ct);

        var (_, reply) = await HandOverAsync(seat, billing, "Merge 152", "Merge 155");

        var said = await billing.Client.ClarifyAsync(
            new Wire.ClarifyRequest
            {
                From = Billing,
                ExchangeId = reply.Todos[0].ExchangeId,
                ResponderModel = "claude-opus-5",
                PayloadJson = """{"text":"The prices stay as they are."}""",
                Withdraw = true
            },
            cancellationToken: Ct);

        Assert.True(said.Withdrawn, said.ToString());
        Assert.Equal(["Merge 155"], Assert.Single(said.Steps).NotHandedOver);
    }
}
