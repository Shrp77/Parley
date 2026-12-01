using Xunit;
using Wire = Parley.Transport;

namespace Parley.Server.Tests;

/// <summary>
/// The waiting count of work owed, as a session about to stop asks it: every exchange waiting on the agent, less work
/// waiting on an agent the broker holds frozen now (SPEC.md §10.1, §14).
/// </summary>
[Integration]
public sealed class WorkOwedOverTheWireTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<int> OwedAsync(AttachedClient agent) =>
        (await agent.Client.WaitingAsync(new Wire.WaitingRequest { Agent = agent.Name }, cancellationToken: Ct)).ExchangesOwed;

    [Fact]
    public async Task A_freeze_the_broker_honours_excuses_the_work_waiting_on_it_and_an_unfreeze_ends_that()
    {
        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var orders = await AttachedClient.AttachAsync(broker, "orders@test", cancellationToken: Ct);
        await using var billing = await AttachedClient.AttachAsync(broker, "billing@test", cancellationToken: Ct);
        await using var inventory = await AttachedClient.AttachAsync(broker, "inventory@test", cancellationToken: Ct);
        var operators = broker.ConnectAsOperator();

        var asked = Assert.Single((await orders.Client.RequestAsync(
            Requests.Open(orders.Name, billing.Name, "is the total gross or net?"), cancellationToken: Ct)).Outcomes);
        Assert.True(asked.Ok, asked.Rejection.ToString());
        _ = await billing.Client.DrainInboxAsync(new Wire.DrainInboxRequest { Agent = billing.Name }, cancellationToken: Ct);

        // Billing asks inventory for what it needs, which the broker files in the same conversation (§5.0).
        var needs = Assert.Single((await billing.Client.RequestAsync(
            Requests.Open(billing.Name, inventory.Name, "what does the price table say?"), cancellationToken: Ct)).Outcomes);
        Assert.True(needs.Ok, needs.Rejection.ToString());

        Assert.Equal(1, await OwedAsync(billing));

        _ = await operators.FreezeAsync(new Wire.FreezeRequest { Agent = inventory.Name }, cancellationToken: Ct);
        Assert.True(broker.Runtime.IsFrozen(Parley.Core.AgentName.Create(inventory.Name)), "the fixture's freeze did not take");

        Assert.Equal(0, await OwedAsync(billing));

        _ = await operators.UnfreezeAsync(new Wire.AgentRequest { Agent = inventory.Name }, cancellationToken: Ct);

        Assert.Equal(1, await OwedAsync(billing));
    }
}
