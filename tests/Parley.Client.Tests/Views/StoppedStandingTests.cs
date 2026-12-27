using Parley.Client.Views;
using Parley.Core;
using Xunit;

namespace Parley.Client.Tests.Views;

/// <summary>
/// That a list says an agent is stopped by the person only when they stopped it and Parley can keep to that: one at work is
/// stopping, one no node holds goes on, one a restart of Parley holds was stopped by nobody, and a retired one is retired
/// (SPEC.md §14).
/// </summary>
[Unit]
public sealed class StoppedStandingTests
{
    private const string Machine = "test";
    private const string SeatAdapter = "parley-console";

    private static readonly DateTimeOffset Then = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(AgentPresence.Stranded)]
    [InlineData(AgentPresence.Startable)]
    [InlineData(AgentPresence.Running)]
    public void One_the_person_stopped_that_is_in_no_turn_is_stopped(AgentPresence presence) =>
        Assert.Equal("stopped by you", Said(Agent(presence)));

    [Theory]
    [InlineData(AgentPresence.Startable)]
    [InlineData(AgentPresence.Running)]
    public void One_the_person_stopped_that_works_is_stopping(AgentPresence presence) =>
        Assert.Equal("stopping when the turn ends", Said(Agent(presence) with { Turns = new TurnStanding(true, Then, null, true, 0) }));

    [Fact]
    public void One_that_no_node_holds_goes_on_and_is_not_said_to_be_stopped()
    {
        // Left running beside one a node holds it is Unsupervised and not OpenOutside; alone it is both.
        Assert.Equal(Standing.Outside, Said(Agent(AgentPresence.Running) with { OpenOutside = true }));
        Assert.Equal(Standing.Left, Said(Agent(AgentPresence.Running) with { Unsupervised = true }));
        Assert.Equal(Standing.Left, Said(Agent(AgentPresence.Running) with { Unsupervised = true, OpenOutside = true }));
    }

    [Fact]
    public void One_that_a_restart_of_Parley_holds_was_stopped_by_nobody()
    {
        Assert.Equal(Standing.Idle, Said(Agent(AgentPresence.Startable) with { HeldFor = HoldReason.Restart }));
        Assert.Equal(Standing.Running, Said(Agent(AgentPresence.Running) with { HeldFor = HoldReason.Restart }));
    }

    [Theory]
    [InlineData(AgentPresence.Stranded)]
    [InlineData(AgentPresence.Running)]
    public void A_retired_one_is_said_to_be_retired_alone(AgentPresence presence) =>
        Assert.Equal(Standing.Retired, Said(Agent(presence) with { Status = AgentStatus.Retired }));

    private static string Said(AgentRecord agent) => Assert.Single(
        Standing.Join([agent], new HashSet<string>(StringComparer.Ordinal) { "orders" }, SeatAdapter, Machine)).Standing;

    private static AgentRecord Agent(AgentPresence presence) =>
        new(AgentName.Create("orders@" + Machine), "claude-code", AgentTier.Pull, null, null, null,
            presence == AgentPresence.Running, AgentStatus.Active, Presence: presence, HeldUtc: Then, HeldFor: HoldReason.Person);
}
