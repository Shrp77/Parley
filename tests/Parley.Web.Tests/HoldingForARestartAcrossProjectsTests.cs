using System.Globalization;
using Parley.Client;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>That holding every agent for a restart of Parley reaches each in every project that serves it, and nobody else (SPEC.md §14).</summary>
/// <remarks>
/// Several projects, each answered by a script of its own that records what it was asked, as <see cref="AgentActingAcrossProjectsTests"/>.
/// Here, and not beside the command that uses it, because this project has the scripts.
/// </remarks>
[Integration]
public sealed class HoldingForARestartAcrossProjectsTests
{
    // Three repositories' identifiers (SPEC.md §4.1.1).
    private const string First = "6f0c3a52-8f4e-4f7b-9d7a-0a1b2c3d4e51";
    private const string Second = "6f0c3a52-8f4e-4f7b-9d7a-0a1b2c3d4e52";
    private const string Third = "6f0c3a52-8f4e-4f7b-9d7a-0a1b2c3d4e53";

    private static readonly AgentName Orders = AgentName.Create("orders@test");
    private static readonly AgentName Billing = AgentName.Create("billing@test");
    private static readonly AgentName Inv = AgentName.Create("inv@test");
    private static readonly AgentName Stock = AgentName.Create("stock@test");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_agent_is_served_only_by_the_projects_that_list_it_and_have_not_retired_it()
    {
        using var shop = new AgentActingAcrossProjectsTests.Deployment("alpha", "beta", "gamma", "delta");
        shop["alpha"].Registry.Add(Row(Orders));
        shop["beta"].Registry.Add(Row(Orders, Wire.AgentStatus.Retired));
        shop["gamma"].Registry.Add(Row(Billing));
        shop["delta"].FailsOn = "DescribeRegistry";

        var (serving, unreachable) = await AgentProjects.ServedByAsync(shop.Directory, "alpha", Orders, Ct);

        Assert.Equal([new ServedIn("alpha", Orders)], serving);

        // The one that could not be asked is named with why, never taken for a project that does not list it.
        var down = Assert.Single(unreachable);

        Assert.Equal("delta", down.Project);
        Assert.False(string.IsNullOrWhiteSpace(down.Problem));
    }

    [Fact]
    public async Task An_agent_retired_where_the_person_acts_is_still_found_where_it_serves()
    {
        using var shop = new AgentActingAcrossProjectsTests.Deployment("alpha", "beta");
        shop["alpha"].Registry.Add(Row(Inv, Wire.AgentStatus.Retired, identity: First));
        shop["beta"].Registry.Add(Row(Stock, identity: First));

        Assert.Equal([new ServedIn("beta", Stock)], (await AgentProjects.ServedByAsync(shop.Directory, "alpha", Inv, Ct)).Serving);
    }

    [Fact]
    public async Task A_project_whose_own_registry_cannot_be_read_asks_nobody_else()
    {
        using var shop = new AgentActingAcrossProjectsTests.Deployment("alpha", "beta");
        shop["alpha"].FailsOn = "DescribeRegistry";
        shop["beta"].Registry.Add(Row(Orders, identity: Second));

        var (serving, unreachable) = await AgentProjects.ServedByAsync(shop.Directory, "alpha", Orders, Ct);

        Assert.Empty(serving);
        Assert.Equal("alpha", Assert.Single(unreachable).Project);
        Assert.NotNull((await RestartHold.HoldAllAsync(shop.Directory, "alpha", Ct)).Problem);
        Assert.Equal(0, shop["beta"].Calls);
    }

    [Fact]
    public async Task Everybody_a_node_could_start_is_held_in_every_project_that_serves_them_and_nobody_else()
    {
        using var shop = new AgentActingAcrossProjectsTests.Deployment("alpha", "beta");
        shop["alpha"].Registry.Add(Row(Orders));
        shop["alpha"].Registry.Add(Row(Billing, held: true));
        shop["alpha"].Registry.Add(Row(Inv, Wire.AgentStatus.Retired));
        shop["alpha"].Registry.Add(Row(AgentName.Create($"{Facilitation.Role}@alpha"), adapter: Facilitation.Adapter));
        shop["alpha"].Registry.Add(Row(AgentName.Create($"{PersonSeat.Role}@alpha"), adapter: PersonSeat.Adapter));
        shop["beta"].Registry.Add(Row(Orders));
        shop["beta"].Registry.Add(Row(Billing));

        var all = await RestartHold.HoldAllAsync(shop.Directory, "alpha", Ct);

        // The one the person stopped stays theirs, though beta does not say so.
        Assert.Null(all.Problem);
        Assert.Equal([Orders], all.Agents.Select(one => one.Agent));
        Assert.Equal([Orders.Value], shop["alpha"].Holds);
        Assert.Equal([Orders.Value], shop["beta"].Holds);
        Assert.Equal(["alpha", "beta"], Assert.Single(all.Agents).Projects.Where(at => at.Changed).Select(at => at.Project));
        Assert.Empty(shop["alpha"].Stopped);
    }

    [Fact]
    public async Task Each_agent_is_found_by_its_identity_and_held_under_each_projects_own_name_for_it()
    {
        using var shop = new AgentActingAcrossProjectsTests.Deployment("alpha", "beta", "gamma");
        shop["alpha"].Registry.Add(Row(Inv, identity: First));
        shop["alpha"].Registry.Add(Row(Orders, identity: Second));
        shop["beta"].Registry.Add(Row(Stock, identity: First));
        shop["beta"].Registry.Add(Row(Orders, identity: Third));

        // The same identifier on another machine is another agent.
        shop["gamma"].Registry.Add(Row(AgentName.Create("inv@elsewhere"), identity: First));

        _ = await RestartHold.HoldAllAsync(shop.Directory, "alpha", Ct);

        Assert.Equal([Inv.Value, Orders.Value], shop["alpha"].Holds.Order(StringComparer.Ordinal));
        Assert.Equal([Stock.Value], shop["beta"].Holds);
        Assert.Empty(shop["gamma"].Holds);
    }

    [Fact]
    public async Task An_agent_with_no_identity_is_matched_by_its_name()
    {
        // An adapter that presented no identifier registered by name alone, so the name is all there is.
        using var shop = new AgentActingAcrossProjectsTests.Deployment("alpha", "beta");
        shop["alpha"].Registry.Add(Row(Orders));
        shop["beta"].Registry.Add(Row(Orders, identity: Second));

        _ = await RestartHold.HoldAllAsync(shop.Directory, "alpha", Ct);

        Assert.Single(shop["alpha"].Holds);
        Assert.Single(shop["beta"].Holds);
    }

    [Theory]
    [InlineData("alpha")]
    [InlineData("beta")]
    public async Task One_being_moved_is_held_where_its_move_has_not_started_whichever_project_it_is_asked_in(string acting)
    {
        // Review, lens 3 run 8 on 33a8428b: from the project the move had reached nothing was held, and work in the other could start it.
        using var shop = new AgentActingAcrossProjectsTests.Deployment("alpha", "beta");
        shop["alpha"].Registry.Add(Moving());
        shop["beta"].Registry.Add(Row(Inv, identity: First));

        var all = await RestartHold.HoldAllAsync(shop.Directory, acting, Ct);

        Assert.Empty(shop["alpha"].Holds);
        Assert.Single(shop["beta"].Holds);
        Assert.Equal("beta", Assert.Single(Assert.Single(all.Agents).Projects).Project);
    }

    [Fact]
    public async Task A_project_that_could_not_be_read_is_named_for_an_agent_being_moved_everywhere_else()
    {
        using var shop = new AgentActingAcrossProjectsTests.Deployment("alpha", "beta");
        shop["alpha"].Registry.Add(Moving());
        shop["beta"].FailsOn = "DescribeRegistry";

        var lost = Assert.Single(Assert.Single((await RestartHold.HoldAllAsync(shop.Directory, "alpha", Ct)).Agents).Projects);

        Assert.Equal("beta", lost.Project);
        Assert.NotNull(lost.Problem);
        Assert.Empty(shop["alpha"].Holds);
    }

    [Fact]
    public async Task A_project_nobody_has_is_said_and_nothing_is_asked()
    {
        using var shop = new AgentActingAcrossProjectsTests.Deployment("alpha");
        shop["alpha"].Registry.Add(Row(Orders));

        var none = await RestartHold.HoldAllAsync(shop.Directory, "elsewhere", Ct);

        Assert.Empty(none.Agents);
        Assert.Contains("no project named 'elsewhere'", none.Problem, StringComparison.Ordinal);
        Assert.Equal(0, shop["alpha"].Calls);
    }

    private static Wire.RegistryRow Moving()
    {
        var row = Row(Inv, held: true, identity: First);

        row.Move = new Wire.AgentMove { StartedUtc = "2026-12-20T09:14:00.0000000+00:00", From = "C:/src/inv", Step = Wire.MoveStep.Safe };

        return row;
    }

    private static Wire.RegistryRow Row(
        AgentName agent, Wire.AgentStatus status = Wire.AgentStatus.Active, bool held = false, string adapter = "claude-code", string identity = "") =>
        new()
        {
            Name = agent.Value,
            Adapter = adapter,
            Tier = Wire.AgentTier.Full,
            Status = status,
            HeldUtc = held ? new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero).ToString("O", CultureInfo.InvariantCulture) : string.Empty,
            HeldFor = held ? Wire.HoldReason.Person : Wire.HoldReason.Unspecified,
            Identity = identity,
        };
}
