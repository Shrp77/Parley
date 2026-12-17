using Xunit;
using Wire = Parley.Transport;

namespace Parley.Server.Tests;

/// <summary>
/// That the person marking the last to-do in a conversation done is their yes to a closure poll waiting on them, over the
/// wire (SPEC.md §5.0, §5.3).
/// </summary>
/// <remarks>
/// The person never votes on any surface, so without this a conversation polled while a to-do waited on them stayed open
/// after the to-do was done, until they closed it by hand. Over a real socket, because the seat sends Mark done as an
/// ordinary Result and the close has to come from that and nothing else.
/// </remarks>
[Integration]
public sealed class MarkingTheLastTodoDoneAgreesToCloseTests
{
    private const string Person = "human-user@test";
    private const string Billing = "billing@test";
    private const string Conversation = "invoice-rounding";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_last_todo_marked_done_closes_a_conversation_whose_poll_waited_on_the_person()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var seat = await AttachedClient.AttachAsync(broker, Person, cancellationToken: Ct, adapter: Parley.Core.PersonSeat.Adapter);
        await using var billing = await AttachedClient.AttachAsync(broker, Billing, cancellationToken: Ct);
        var operators = broker.ConnectAsOperator();

        var asked = Assert.Single((await seat.Client.RequestAsync(
            Requests.Open(Person, Billing, "fix the invoice rounding", Conversation), cancellationToken: Ct)).Outcomes).ExchangeId;
        _ = await billing.Client.DrainInboxAsync(new Wire.DrainInboxRequest { Agent = Billing }, cancellationToken: Ct);

        var result = Requests.Result(Billing, asked, "done");
        result.Todos.Add("Merge billing PR #152");
        var answered = await billing.Client.ResultAsync(result, cancellationToken: Ct);
        Assert.True(answered.Ok);

        var finished = await billing.Client.ConcludeAsync(
            new Wire.ConcludeRequest { From = Billing, ConversationId = Conversation, Vote = Wire.Vote.Done }, cancellationToken: Ct);
        Assert.True(finished.Ok);
        Assert.False(finished.Concluded);
        Assert.False(await ClosedAsync(operators));

        var todo = Assert.Single(
            (await operators.ExportAsync(new Wire.ExportRequest { ConversationId = Conversation }, cancellationToken: Ct)).Exchanges,
            e => e.RequestGroup == $"todo-{asked}").ExchangeId;

        // What Mark done sends: outcome done, the words "Done.", under the person's name.
        var done = Requests.Result(Person, todo, "done");
        Assert.True((await seat.Client.ResultAsync(done, cancellationToken: Ct)).Ok);

        Assert.True(await ClosedAsync(operators));
    }

    [Fact]
    public async Task Closing_the_last_todo_gives_a_participant_the_poll_now_waits_on_only_for_its_vote_a_turn()
    {
        // Close is the person's yes as Mark done is (exchange #251), so after it the poll may wait on nothing but a
        // silent voter, which has no reason to collect again. The node offers only inventory, so a turn is inventory's.
        const string Inventory = "inventory@test";
        const string Asker = Person;
        const string Holder = Billing;

        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, "test", ["inventory"], Ct);
        await using var inventory = await AttachedClient.AttachAsync(broker, Inventory, cancellationToken: Ct, startedBy: node);
        await using var seat = await AttachedClient.AttachAsync(broker, Asker, cancellationToken: Ct, adapter: Parley.Core.PersonSeat.Adapter);
        await using var billing = await AttachedClient.AttachAsync(broker, Holder, cancellationToken: Ct);
        var operators = broker.ConnectAsOperator();

        var asked = Assert.Single((await seat.Client.RequestAsync(
            Requests.Open(Asker, Holder, "fix the invoice rounding", Conversation), cancellationToken: Ct)).Outcomes).ExchangeId;
        _ = await billing.Client.DrainInboxAsync(new Wire.DrainInboxRequest { Agent = Holder }, cancellationToken: Ct);

        var side = Assert.Single((await billing.Client.RequestAsync(
            Requests.Open(Holder, Inventory, "is the rounding table still read?", Conversation), cancellationToken: Ct)).Outcomes).ExchangeId;
        Assert.Equal(Wire.NodeCommand.CommandOneofCase.Turn, (await node.WaitForCommandAsync(TimeSpan.FromSeconds(5))).CommandCase);
        _ = await inventory.Client.DrainInboxAsync(new Wire.DrainInboxRequest { Agent = Inventory }, cancellationToken: Ct);

        var result = Requests.Result(Holder, asked, "done");
        result.Todos.Add("Merge billing PR #152");
        Assert.True((await billing.Client.ResultAsync(result, cancellationToken: Ct)).Ok);
        Assert.True((await billing.Client.ConcludeAsync(
            new Wire.ConcludeRequest { From = Holder, ConversationId = Conversation, Vote = Wire.Vote.Done }, cancellationToken: Ct)).Ok);

        // Inventory finishes its part and never votes; the poll still waits on the person, so nobody is asked yet.
        Assert.True((await inventory.Client.ResultAsync(Requests.Result(Inventory, side, "answered"), cancellationToken: Ct)).Ok);
        _ = await inventory.Client.DrainInboxAsync(new Wire.DrainInboxRequest { Agent = Inventory }, cancellationToken: Ct);
        await Assert.ThrowsAsync<TimeoutException>(() => node.WaitForCommandAsync(TimeSpan.FromMilliseconds(250)));

        var todo = Assert.Single(
            (await operators.ExportAsync(new Wire.ExportRequest { ConversationId = Conversation }, cancellationToken: Ct)).Exchanges,
            e => e.RequestGroup == $"todo-{asked}").ExchangeId;

        Assert.True((await operators.CloseRequestAsync(new Wire.CloseRequestRequest { ExchangeId = todo }, cancellationToken: Ct)).Changed);

        Assert.Equal(Wire.NodeCommand.CommandOneofCase.Turn, (await node.WaitForCommandAsync(TimeSpan.FromSeconds(5))).CommandCase);
        Assert.False(await ClosedAsync(operators));
    }

    private static async Task<bool> ClosedAsync(Wire.Operators.OperatorsClient operators) =>
        Assert.Single(
            (await operators.ListConversationsAsync(new Wire.ListConversationsRequest(), cancellationToken: Ct)).Conversations,
            c => c.ConversationId == Conversation).Closed;
    [Fact]
    public async Task A_todo_on_a_result_to_another_agent_tells_the_persons_open_surface()
    {
        // The Result goes to orders, so only this tells the person's surface something now waits on them (SPEC.md §5.4).
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var seat = await AttachedClient.AttachAsync(broker, Person, cancellationToken: Ct, adapter: Parley.Core.PersonSeat.Adapter);
        await using var orders = await AttachedClient.AttachAsync(broker, "orders@test", cancellationToken: Ct);
        await using var billing = await AttachedClient.AttachAsync(broker, Billing, cancellationToken: Ct);

        var asked = Assert.Single((await orders.Client.RequestAsync(
            Requests.Open("orders@test", Billing, "stop recomputing the price", Conversation), cancellationToken: Ct)).Outcomes).ExchangeId;
        _ = await billing.Client.DrainInboxAsync(new Wire.DrainInboxRequest { Agent = Billing }, cancellationToken: Ct);

        var result = Requests.Result(Billing, asked, "done");
        result.Todos.Add("Merge billing PR #152");
        Assert.True((await billing.Client.ResultAsync(result, cancellationToken: Ct)).Ok);

        Assert.Equal(1, (await seat.WaitForNoticeAsync(TimeSpan.FromSeconds(5))).MessagesWaiting);
    }
}
