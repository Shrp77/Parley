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

    private static async Task<bool> ClosedAsync(Wire.Operators.OperatorsClient operators) =>
        Assert.Single(
            (await operators.ListConversationsAsync(new Wire.ListConversationsRequest(), cancellationToken: Ct)).Conversations,
            c => c.ConversationId == Conversation).Closed;
}
