using Xunit;
using Wire = Parley.Transport;

namespace Parley.Server.Tests;

/// <summary>
/// A roadmap check merged by the project's coordinator, end to end over a real socket (SPEC.md §5.7, feature 046).
/// </summary>
/// <remarks>
/// The person asks through the seat on <c>Agents</c> and names the coordinator and records the check on <c>Operators</c>;
/// the agents answer on <c>Agents</c>. Everything is read back through the wire, as this project requires.
/// </remarks>
[Integration]
public sealed class ACheckIsMergedByTheCoordinatorTests
{
    private const string Person = "human-user@test";
    private const string Orders = "orders@test";
    private const string Billing = "billing@test";
    private const string Inventory = "inventory@test";
    private const string Check = "roadmap-1-check-20261203-101614";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_last_answer_sends_the_coordinator_one_merge_in_the_persons_name()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var seat = await AttachedClient.AttachAsync(broker, Person, cancellationToken: Ct, adapter: Parley.Core.PersonSeat.Adapter);
        await using var orders = await AttachedClient.AttachAsync(broker, Orders, cancellationToken: Ct);
        await using var billing = await AttachedClient.AttachAsync(broker, Billing, cancellationToken: Ct);
        await using var inventory = await AttachedClient.AttachAsync(broker, Inventory, cancellationToken: Ct);
        var operators = broker.ConnectAsOperator();

        var roadmap = await RoadmapAsync(orders, operators);

        Assert.Empty((await operators.SetCoordinatorAsync(new Wire.SetCoordinatorRequest { Agent = Inventory }, cancellationToken: Ct)).Refused);
        Assert.Equal("person", (await operators.SetCoordinatorAsync(new Wire.SetCoordinatorRequest { Agent = Person }, cancellationToken: Ct)).Refused);
        Assert.Equal(Inventory, (await operators.CoordinatorAsync(new Wire.CoordinatorRequest(), cancellationToken: Ct)).Agent);

        var asked = new List<long>();

        foreach (var agent in new[] { Orders, Billing })
        {
            asked.Add(Assert.Single((await seat.Client.RequestAsync(
                Requests.Open(Person, agent, "How does the roadmap stand?", Check), cancellationToken: Ct)).Outcomes).ExchangeId);
        }

        var begun = await operators.BeginRoadmapCheckAsync(
            new Wire.BeginRoadmapCheckRequest { RoadmapId = roadmap, ConversationId = Check, Merge = true, Opening = "Merge these.\n\nThe answers:\n\n" },
            cancellationToken: Ct);

        Assert.Empty(begun.Refused);
        Assert.Equal([Billing, Orders], begun.WaitingOn);

        _ = await orders.Client.DrainInboxAsync(new Wire.DrainInboxRequest { Agent = Orders }, cancellationToken: Ct);
        _ = await billing.Client.DrainInboxAsync(new Wire.DrainInboxRequest { Agent = Billing }, cancellationToken: Ct);
        Assert.True((await orders.Client.ResultAsync(Requests.Result(Orders, asked[0], "answered"), cancellationToken: Ct)).Ok);
        Assert.Equal(0, (await operators.RoadmapCheckAsync(new Wire.RoadmapCheckRequest { ConversationId = Check }, cancellationToken: Ct)).MergedExchange);

        Assert.True((await billing.Client.ResultAsync(Requests.Result(Billing, asked[1], "answered"), cancellationToken: Ct)).Ok);

        var check = await operators.RoadmapCheckAsync(new Wire.RoadmapCheckRequest { ConversationId = Check }, cancellationToken: Ct);
        Assert.True(check.MergedExchange > 0);

        // The coordinator collects it as the person's Request, attributed to the merge, with both answers quoted.
        var merge = Assert.Single((await inventory.Client.DrainInboxAsync(
            new Wire.DrainInboxRequest { Agent = Inventory }, cancellationToken: Ct)).Messages);

        Assert.Equal(check.MergedExchange, merge.Message.ExchangeId);
        Assert.Contains($"orders@test said in {Check}", merge.Envelope, StringComparison.Ordinal);
        Assert.Contains($"billing@test said in {Check}", merge.Envelope, StringComparison.Ordinal);

        var exported = await operators.ExportAsync(new Wire.ExportRequest { ConversationId = Check }, cancellationToken: Ct);
        var request = Assert.Single(exported.Messages, m => m.ExchangeId == check.MergedExchange);
        Assert.Equal((Person, Inventory, "parley:merge"), (request.From, request.To, request.ResponderModel));

        // Merged once: asking again is refused and sends nothing.
        var again = await operators.MergeCheckNowAsync(new Wire.RoadmapCheckRequest { ConversationId = Check }, cancellationToken: Ct);
        Assert.Contains("merged already", again.Refused, StringComparison.Ordinal);
        Assert.Equal(0, again.SentExchange);
    }

    private static async Task<long> RoadmapAsync(AttachedClient agent, Wire.Operators.OperatorsClient operators)
    {
        var proposed = await agent.Client.ProposeRoadmapAsync(
            new Wire.ProposeRoadmapRequest
            {
                Agent = agent.Name,
                Content = new Wire.RoadmapContent { Title = "Release", Items = { new Wire.RoadmapItemDraft { Text = "Ship it" } } },
            },
            cancellationToken: Ct);

        var waiting = (await operators.ProposalsAsync(new Wire.ProposalsRequest { State = Wire.ProposalState.Waiting }, cancellationToken: Ct))
            .Proposals.Single(p => p.Id == proposed.ProposalId);
        var change = await operators.ConfirmProposalAsync(
            new Wire.ConfirmProposalRequest { Id = proposed.ProposalId, Content = waiting.Content }, cancellationToken: Ct);

        Assert.True(change.Done, change.Problem);

        return change.RoadmapId;
    }
}
