using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Server.Tests;

/// <summary>
/// An agent taking back its own Request to the person, over a real socket (SPEC.md §5.6): the flag, the outcome, the
/// refusals and what the agent still has waiting each cross the wire, and the person is not told.
/// </summary>
[Integration]
public sealed class WithdrawingOverTheWireTests
{
    private const string Conversation = "release-152";

    private static readonly string Person = PersonSeat.On(ProjectName.Create("test")).Value;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<Wire.RequestOutcome> RequestAsync(AttachedClient from, string to, string text)
    {
        var sent = Assert.Single((await from.Client.RequestAsync(
            Requests.Open(from.Name, to, text, Conversation), cancellationToken: Ct)).Outcomes);

        Assert.True(sent.Ok, sent.Rejection.ToString());

        return sent;
    }

    private static async Task<long> AskAsync(AttachedClient from, string to, string text) =>
        (await RequestAsync(from, to, text)).ExchangeId;

    private static Wire.ClarifyRequest Say(AttachedClient from, long exchange, string text, bool withdraw = false) => new()
    {
        From = from.Name,
        ExchangeId = exchange,
        ResponderModel = "claude-opus-5",
        PayloadJson = $$"""{"text":"{{text}}"}""",
        Withdraw = withdraw
    };

    private static async Task<Wire.InboxReply> DrainAsync(AttachedClient agent) =>
        await agent.Client.DrainInboxAsync(new Wire.DrainInboxRequest { Agent = agent.Name }, cancellationToken: Ct);

    [Fact]
    public async Task The_reason_closes_the_request_as_withdrawn_and_one_fewer_waits_on_the_person()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var seat = await AttachedClient.AttachAsync(broker, Person, cancellationToken: Ct, adapter: PersonSeat.Adapter);
        await using var orders = await AttachedClient.AttachAsync(broker, "orders@alpha", cancellationToken: Ct);

        var asked = await AskAsync(orders, Person, "Merge pull request 152");
        var other = await AskAsync(orders, Person, "Which schema?");

        var said = await orders.Client.ClarifyAsync(
            Say(orders, asked, "Pull request 152 is merged.", withdraw: true), cancellationToken: Ct);

        Assert.True(said.Ok, said.ToString());
        Assert.True(said.Withdrawn);
        Assert.False(said.Accepted);

        var export = await broker.ConnectAsOperator().ExportAsync(
            new Wire.ExportRequest { ConversationId = Conversation }, cancellationToken: Ct);

        Assert.Equal(Wire.ExchangeOutcome.Withdrawn, export.Exchanges.Single(e => e.ExchangeId == asked).Outcome);
        Assert.Contains(export.Messages, m => m.Id == said.MessageId && m.PayloadJson.Contains("is merged", StringComparison.Ordinal));

        var waiting = await broker.ConnectAsOperator().DescribeWaitingAsync(new Wire.Empty(), cancellationToken: Ct);

        Assert.Equal([other], waiting.Edges.Where(e => e.WaitedOn == Person).Select(e => e.ExchangeId));
    }

    [Fact]
    public async Task The_person_is_not_told_of_it()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var seat = await AttachedClient.AttachAsync(broker, Person, cancellationToken: Ct, adapter: PersonSeat.Adapter);
        await using var orders = await AttachedClient.AttachAsync(broker, "orders@alpha", cancellationToken: Ct);

        var asked = await AskAsync(orders, Person, "Merge pull request 152");
        await seat.WaitForNoticeAsync(TimeSpan.FromSeconds(10));

        // Collected, so the next thing sent to them is announced again.
        _ = await DrainAsync(seat);

        var said = await orders.Client.ClarifyAsync(
            Say(orders, asked, "Pull request 152 is merged.", withdraw: true), cancellationToken: Ct);
        Assert.True(said.Withdrawn);

        // Something that is announced, sent after it: its notice counts both, and no notice counted the reason alone.
        int before;

        lock (seat.Notices)
        {
            before = seat.Notices.Count(notice => notice.MessagesWaiting == 1);
        }

        _ = await AskAsync(orders, Person, "Which schema?");
        await seat.WaitForNoticeAsync(TimeSpan.FromSeconds(10), notice => notice.MessagesWaiting == 2);

        Assert.Equal(1, before);
    }

    [Fact]
    public async Task A_poll_left_waiting_on_votes_asks_the_silent_agent_and_not_the_person()
    {
        // SPEC.md §5.0, §5.6: the withdrawal closes the last work the poll waited behind, so a silent agent is asked, as after
        // any close. The person is not: a withdrawal tells them nothing. The node offers only inventory, so a turn is its.
        const string Orders = "orders@alpha";
        const string Inventory = "inventory@alpha";

        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, "alpha", ["inventory"], Ct);
        await using var inventory = await AttachedClient.AttachAsync(broker, Inventory, cancellationToken: Ct, startedBy: node);
        await using var seat = await AttachedClient.AttachAsync(broker, Person, cancellationToken: Ct, adapter: PersonSeat.Adapter);
        await using var orders = await AttachedClient.AttachAsync(broker, Orders, cancellationToken: Ct);

        var asked = await AskAsync(orders, Person, "Merge pull request 152");
        var side = await AskAsync(orders, Inventory, "Is the rounding table still read?");
        Assert.Equal(Wire.NodeCommand.CommandOneofCase.Turn, (await node.WaitForCommandAsync(TimeSpan.FromSeconds(5))).CommandCase);
        _ = await DrainAsync(inventory);

        Assert.True((await orders.Client.ConcludeAsync(
            new Wire.ConcludeRequest { From = Orders, ConversationId = Conversation, Vote = Wire.Vote.Done }, cancellationToken: Ct)).Ok);
        Assert.True((await inventory.Client.ResultAsync(Requests.Result(Inventory, side, "answered"), cancellationToken: Ct)).Ok);
        _ = await DrainAsync(inventory);
        await seat.WaitForNoticeAsync(TimeSpan.FromSeconds(10));
        _ = await DrainAsync(seat);

        Assert.True((await orders.Client.ClarifyAsync(
            Say(orders, asked, "Pull request 152 is merged.", withdraw: true), cancellationToken: Ct)).Withdrawn);

        Assert.Equal(Wire.NodeCommand.CommandOneofCase.Turn, (await node.WaitForCommandAsync(TimeSpan.FromSeconds(5))).CommandCase);

        // Any notice the person was sent for it would count the reason alone, and would come before this one, which counts both.
        _ = await AskAsync(orders, Person, "Which schema?");
        await seat.WaitForNoticeAsync(TimeSpan.FromSeconds(10), notice => notice.MessagesWaiting == 2);

        lock (seat.Notices)
        {
            Assert.Equal(1, seat.Notices.Count(notice => notice.MessagesWaiting == 1));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("\\u200b")]
    [InlineData("It is merged.\\nSo is 153.")]
    public async Task A_reason_that_is_not_one_line_with_words_in_it_is_refused(string reason)
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var orders = await AttachedClient.AttachAsync(broker, "orders@alpha", cancellationToken: Ct);

        var asked = await AskAsync(orders, Person, "Merge pull request 152");

        var refused = await Assert.ThrowsAsync<Grpc.Core.RpcException>(async () =>
            await orders.Client.ClarifyAsync(Say(orders, asked, reason, withdraw: true), cancellationToken: Ct));

        Assert.Equal(Grpc.Core.StatusCode.InvalidArgument, refused.StatusCode);
        Assert.Contains("one line", refused.Status.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Once_the_person_has_replied_it_is_refused_with_why()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var seat = await AttachedClient.AttachAsync(broker, Person, cancellationToken: Ct, adapter: PersonSeat.Adapter);
        await using var orders = await AttachedClient.AttachAsync(broker, "orders@alpha", cancellationToken: Ct);

        var asked = await AskAsync(orders, Person, "Merge pull request 152");
        Assert.True((await seat.Client.ClarifyAsync(Say(seat, asked, "not yet"), cancellationToken: Ct)).Ok);

        var said = await orders.Client.ClarifyAsync(Say(orders, asked, "It is merged.", withdraw: true), cancellationToken: Ct);

        Assert.False(said.Ok);
        Assert.Equal(Wire.TransitionError.CannotAccept, said.Refusal);
        Assert.Equal(Wire.AcceptProblem.Replied, said.CannotAccept);
        Assert.False(said.Withdrawn);
    }

    [Fact]
    public async Task With_accept_reply_it_is_refused_with_why()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var orders = await AttachedClient.AttachAsync(broker, "orders@alpha", cancellationToken: Ct);

        var asked = await AskAsync(orders, Person, "Merge pull request 152");
        var both = Say(orders, asked, "It is merged.", withdraw: true);
        both.AcceptReply = true;

        Assert.Equal(Wire.AcceptProblem.Both, (await orders.Client.ClarifyAsync(both, cancellationToken: Ct)).CannotAccept);
    }

    [Fact]
    public async Task What_still_waits_on_the_person_reaches_the_agent_with_a_message_and_in_its_replies()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var seat = await AttachedClient.AttachAsync(broker, Person, cancellationToken: Ct, adapter: PersonSeat.Adapter);
        await using var orders = await AttachedClient.AttachAsync(broker, "orders@alpha", cancellationToken: Ct);

        var first = await RequestAsync(orders, Person, "Merge pull request 152");
        Assert.Null(first.StillWaiting);

        var second = await RequestAsync(orders, Person, "Which schema?");
        var told = Assert.Single(second.StillWaiting.Requests);
        Assert.Equal(first.ExchangeId, told.ExchangeId);
        Assert.Equal("Merge pull request 152", told.Asked);
        Assert.NotEmpty(told.OpenedUtc);
        Assert.Equal(0, second.StillWaiting.LeftOut);

        // The person replies on the second: what the agent collects brings the first with it.
        Assert.True((await seat.Client.ClarifyAsync(Say(seat, second.ExchangeId, "the new one"), cancellationToken: Ct)).Ok);
        var collected = Assert.Single((await DrainAsync(orders)).Messages);
        Assert.Equal([first.ExchangeId], collected.Settleable.Select(q => q.ExchangeId));

        // And a Result that hands the person something is told of it too.
        var line = await AskAsync(seat, orders.Name, "fix the rounding");
        _ = await DrainAsync(orders);
        var result = Requests.Result(orders.Name, line);
        result.Todos.Add("Merge pull request 153");
        var said = await orders.Client.ResultAsync(result, cancellationToken: Ct);

        Assert.True(said.Ok, said.ToString());
        Assert.Equal([first.ExchangeId], said.StillWaiting.Requests.Select(q => q.ExchangeId));
    }
}
