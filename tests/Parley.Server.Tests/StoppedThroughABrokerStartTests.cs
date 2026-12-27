using Parley.Broker;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Server.Tests;

/// <summary>
/// What a start of the broker does to each hold on an agent (SPEC.md §14): a person's stop outlasts it, and the safe restart's own
/// hold ends with it.
/// </summary>
/// <remarks><b>Run on a store file</b>, so the second broker is a real restart over the same rows.</remarks>
[Integration]
public sealed class StoppedThroughABrokerStartTests : IDisposable
{
    private const string Here = "alpha";
    private const string Orders = "orders@alpha";
    private const string Billing = "billing@alpha";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Briefly = TimeSpan.FromMilliseconds(400);

    private readonly string _folder = Directory.CreateTempSubdirectory("parley-stopped-restart").FullName;

    private string Store => Path.Combine(_folder, "parley.db");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // A folder that cannot be removed is the temp directory's to clean.
        }
    }

    private static async Task RegisterAsync(LoopbackBroker broker, string name)
    {
        await using (await AttachedClient.AttachAsync(broker, name, cancellationToken: Ct))
        {
        }

        await broker.WaitUntilDetachedAsync(name, Patience);
    }

    private static async Task<Wire.HoldReason> HeldForAsync(LoopbackBroker broker, string name) =>
        (await broker.ConnectAsOperator().DescribeRegistryAsync(new Wire.Empty(), cancellationToken: Ct)).Rows
            .Single(r => r.Name == name).HeldFor;

    private static Wire.StopRequest Stop(string name) => new() { Agent = name };

    [Fact]
    public async Task A_retired_agents_stop_is_no_word_to_its_node_until_it_is_reinstated_through_a_start_of_the_broker_too()
    {
        // It works in another project, and no surface could end this one's stop (review, lens 2 run 2 on ff24de61).
        await using (var first = await LoopbackBroker.StartOnAsync(Store, Ct))
        {
            var person = first.ConnectAsOperator();
            await RegisterAsync(first, Orders);
            await RegisterAsync(first, Billing);
            _ = await person.StopAsync(Stop(Orders), cancellationToken: Ct);
            _ = await person.StopAsync(Stop(Billing), cancellationToken: Ct);
            Assert.Equal([Billing, Orders], Said(first));

            _ = await person.RetireAsync(new Wire.AgentRequest { Agent = Orders }, cancellationToken: Ct);
            Assert.Equal([Billing], Said(first));
        }

        await using var later = await LoopbackBroker.StartOnAsync(Store, Ct);
        Assert.Equal([Billing], Said(later));

        _ = await later.ConnectAsOperator().ReinstateAsync(new Wire.AgentRequest { Agent = Orders }, cancellationToken: Ct);
        Assert.Equal([Billing, Orders], Said(later));
        Assert.Equal(Wire.HoldReason.Person, await HeldForAsync(later, Orders));

        static IEnumerable<string> Said(LoopbackBroker broker) =>
            broker.Runtime.StoppedOn(Here).Agents.Select(static agent => agent.Agent).Order(StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_stopped_agent_that_owes_work_is_started_by_no_start_of_the_broker_and_no_join_of_its_node()
    {
        // The resume policy that `serve` runs under, which wakes whoever owes work when a machine first joins (SC-001, US2.1).
        var always = BrokerOptions.Default with { ResumePolicy = ResumePolicy.Always };

        await using (var first = await LoopbackBroker.StartOnAsync(Store, Ct, options: always))
        {
            await RegisterAsync(first, Orders);
            _ = await first.ConnectAsOperator().StopAsync(Stop(Orders), cancellationToken: Ct);

            await using var docs = await AttachedClient.AttachAsync(first, "docs@alpha", cancellationToken: Ct);
            var sent = await docs.Client.RequestAsync(Requests.Open("docs@alpha", Orders, "while you are stopped", "c1"), cancellationToken: Ct);

            Assert.Equal(Wire.WakeOutcome.Stopped, Assert.Single(sent.Outcomes).Wake);
        }

        foreach (var _ in Enumerable.Range(0, 2))
        {
            await using var later = await LoopbackBroker.StartOnAsync(Store, Ct, options: always);
            await using var node = await JoinedNodeClient.JoinAsync(later, Here, ["orders"], Ct, reportsTurns: true);

            Assert.Equal(Orders, Assert.Single(node.ToldStoppedAsItJoined.Agents).Agent);
            Assert.Equal(Wire.HoldReason.Person, await HeldForAsync(later, Orders));
            Assert.Equal(WakeOutcome.Stopped, later.Runtime.RequestAttentionForMail(AgentName.Create(Orders), "after the restart"));
            Assert.Equal(0, await node.CountCommandsAsync(Briefly));
        }

        // The person's start brings it back, whichever run recorded the stop, and the next run knows nothing of one.
        await using (var broker = await LoopbackBroker.StartOnAsync(Store, Ct, options: always))
        {
            await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["orders"], Ct, reportsTurns: true);
            var started = await broker.ConnectAsOperator().StartAsync(new Wire.StartRequest { Agent = Orders }, cancellationToken: Ct);

            Assert.True(started.Changed);
            Assert.True(started.NoLongerStopped);
            Assert.Equal(Wire.NodeCommand.CommandOneofCase.Start, (await node.WaitForCommandAsync(Patience)).CommandCase);
        }

        await using var last = await LoopbackBroker.StartOnAsync(Store, Ct);

        Assert.Equal(Wire.HoldReason.Unspecified, await HeldForAsync(last, Orders));
    }

    [Fact]
    public async Task The_safe_restart_holds_until_the_broker_starts_again_and_leaves_the_persons_stop_as_it_was()
    {
        await using (var first = await LoopbackBroker.StartOnAsync(Store, Ct))
        {
            await RegisterAsync(first, Orders);
            await RegisterAsync(first, Billing);
            var person = first.ConnectAsOperator();

            _ = await person.StopAsync(Stop(Billing), cancellationToken: Ct);

            Assert.True((await person.HoldAsync(new Wire.AgentRequest { Agent = Orders }, cancellationToken: Ct)).Changed);
            Assert.False((await person.HoldAsync(new Wire.AgentRequest { Agent = Billing }, cancellationToken: Ct)).Changed);

            // Given up on, it takes back its own and no other (FR-005).
            Assert.False((await person.ReleaseAsync(new Wire.AgentRequest { Agent = Billing }, cancellationToken: Ct)).Changed);

            Assert.Equal(Wire.HoldReason.Restart, await HeldForAsync(first, Orders));
            Assert.Equal(Wire.HoldReason.Person, await HeldForAsync(first, Billing));

            // Nothing this run does ends it.
            _ = await first.Runtime.TickAsync(Ct);
            Assert.Equal(Wire.HoldReason.Restart, await HeldForAsync(first, Orders));
        }

        await using var second = await LoopbackBroker.StartOnAsync(Store, Ct);

        Assert.Equal(Wire.HoldReason.Unspecified, await HeldForAsync(second, Orders));
        Assert.Equal(Wire.HoldReason.Person, await HeldForAsync(second, Billing));
        Assert.NotEqual(WakeOutcome.Stopped, second.Runtime.RequestAttentionForMail(AgentName.Create(Orders), "after the restart"));
    }

    [Fact]
    public async Task A_stop_during_a_safe_restart_is_the_persons_and_outlasts_it()
    {
        await using (var first = await LoopbackBroker.StartOnAsync(Store, Ct))
        {
            await RegisterAsync(first, Orders);
            var person = first.ConnectAsOperator();

            _ = await person.HoldAsync(new Wire.AgentRequest { Agent = Orders }, cancellationToken: Ct);
            Assert.True((await person.StopAsync(Stop(Orders), cancellationToken: Ct)).Changed);
            Assert.False((await person.ReleaseAsync(new Wire.AgentRequest { Agent = Orders }, cancellationToken: Ct)).Changed);
        }

        await using var second = await LoopbackBroker.StartOnAsync(Store, Ct);

        Assert.Equal(Wire.HoldReason.Person, await HeldForAsync(second, Orders));
    }
}
