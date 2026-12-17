using Xunit;
using Wire = Parley.Transport;

namespace Parley.Server.Tests;

/// <summary>
/// That retiring an agent stops it being routed to and listed, including while it is still attached.
/// </summary>
/// <remarks>
/// <para>
/// SPEC.md §10.2 defines the operation exactly: <c>retire(agent)</c> marks an
/// agent retired "so it is no longer routed to or listed". Two claims, both checkable, and neither
/// covered over the wire — <c>NeverRegisteredTests</c> probes an agent that never registered, which §14
/// treats as a different state with a different remedy.
/// </para>
/// <para>
/// <b>The case worth probing is retirement while attached.</b> The broker enforces retirement at attach:
/// <c>MarkLiveAsync</c> declines a retired agent, so one cannot come back. That is the path anybody would
/// think of. An agent that was already attached when the operator retired it has passed that check
/// already, and whether the *routing* rule holds for it is a property of the send rather than of the
/// connection — which is where this repository has found the same class of gap before, in the seat that
/// went on speaking after the book had released it.
/// </para>
/// <para>
/// <b>What is deliberately not asserted:</b> that a retired agent cannot *send*. §10.2 says it is not
/// routed to and not listed, and says nothing about silencing it — and §14's "refused every operation"
/// is about an agent that has **never registered**, which is a different state. An agent retired while
/// holding work that it then answers is not obviously wrong, and asserting otherwise would encode a
/// reading the document does not carry.
/// </para>
/// </remarks>
[Integration]
public sealed class RetirementHoldsTests
{
    // Review, round 17 lens 1: the detach of a retired agent is not counted, so once it was reinstated the registry said that it
    // was attached until the broker's next start, and a safe stop waited for it for ever.
    [Fact]
    public async Task An_agent_that_left_while_retired_does_not_read_as_attached_once_reinstated()
    {
        var token = TestContext.Current.CancellationToken;

        await using var broker = await LoopbackBroker.StartAsync(token);

        var operators = broker.ConnectAsOperator();
        var agent = new Wire.AgentRequest { Agent = "infra@alpha" };

        async Task<Wire.RegistryRow> RowAsync() =>
            (await operators.DescribeRegistryAsync(new Wire.Empty(), cancellationToken: token)).Rows.Single(r => r.Name == agent.Agent);

        await using (await AttachedClient.AttachAsync(broker, agent.Agent, "C:/b", token))
        {
            Assert.True((await RowAsync()).Connected);
            Assert.True((await operators.RetireAsync(agent, cancellationToken: token)).Changed);
        }

        for (var looks = 0; looks < 50 && (await RowAsync()).Connected; looks++)
        {
            await Task.Delay(100, token);
        }

        Assert.True((await operators.ReinstateAsync(agent, cancellationToken: token)).Changed);

        var row = await RowAsync();

        Assert.False(row.Connected);
        Assert.Equal(Wire.AgentPresence.Stranded, row.Presence);
    }

    [Fact]
    public async Task A_retired_agent_is_neither_routed_to_nor_listed_even_while_it_is_still_attached()
    {
        var token = TestContext.Current.CancellationToken;

        await using var broker = await LoopbackBroker.StartAsync(token);

        await using var docs = await AttachedClient.AttachAsync(broker, "docs@alpha", "C:/a", token);
        await using var infra = await AttachedClient.AttachAsync(broker, "infra@alpha", "C:/b", token);

        var operators = broker.ConnectAsOperator();

        // It works before, so a refusal afterwards is retirement and not the fixture.
        var before = Assert.Single(
            (await docs.Client.RequestAsync(
                Requests.Open(docs.Name, infra.Name, "who owns dns"),
                cancellationToken: token)).Outcomes);

        Assert.True(before.Ok, "the request was refused before any retirement, so this probe measured nothing");

        Assert.Contains(
            (await docs.Client.ListAgentsAsync(
                new Wire.ListAgentsRequest { AskingAs = docs.Name }, cancellationToken: token)).Agents,
            agent => agent.Name == infra.Name);

        // Retired, and deliberately left attached — it is holding its connection throughout.
        var retired = await operators.RetireAsync(
            new Wire.AgentRequest { Agent = infra.Name }, cancellationToken: token);

        Assert.True(retired.Changed, "the retirement changed nothing, so the agent was not retired");

        // **No longer routed to.**
        var after = Assert.Single(
            (await docs.Client.RequestAsync(
                Requests.Open(docs.Name, infra.Name, "and who owns dhcp"),
                cancellationToken: token)).Outcomes);

        Assert.False(
            after.Ok,
            "a Request reached an agent the operator had retired, so retirement does not hold for a "
            + "connection that was already open when it was made");

        // **No longer listed.**
        var listed = await docs.Client.ListAgentsAsync(
            new Wire.ListAgentsRequest { AskingAs = docs.Name }, cancellationToken: token);

        Assert.DoesNotContain(listed.Agents, agent => agent.Name == infra.Name);

        // And it comes back, so the refusal is retirement rather than anything the fixture broke.
        Assert.True(
            (await operators.ReinstateAsync(
                new Wire.AgentRequest { Agent = infra.Name }, cancellationToken: token)).Changed,
            "the reinstatement changed nothing");

        Assert.True(
            Assert.Single(
                (await docs.Client.RequestAsync(
                    Requests.Open(docs.Name, infra.Name, "and now"),
                    cancellationToken: token)).Outcomes).Ok,
            "a reinstated agent could still not be reached, so the refusal above was not retirement");
    }
}
