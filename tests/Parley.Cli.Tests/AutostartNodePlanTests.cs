using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// The one entry that runs this machine's node alone, on a machine with no broker of its own, as each supervisor would be
/// handed it (feature 034, T049).
/// </summary>
/// <remarks>
/// One entry for every project, never one per project: the node is one process with one table of running agents, so a
/// checkout in two projects is one process (research R4). Carried from #103's per-project entry and changed to that.
/// </remarks>
[Unit]
public sealed class AutostartNodePlanTests
{
    private static string Root => Path.Combine(Path.GetTempPath(), "a root");

    private static AutostartPlan Plan(bool hidden = false) =>
        AutostartPlan.DescribeNode(Root, Path.Combine(Root, "node.json"), executable: "parley", hidden: hidden);

    [Fact]
    public void It_is_not_added_where_the_brokers_entry_is_because_that_runs_a_node_too()
    {
        // The rule and not the command: the command would read this machine's own entries, and install one.
        Assert.Contains("first: parley broker stop, then: parley autostart remove", AutostartCommand.BesideTheBrokers(LogonEntry.Broker), StringComparison.Ordinal);
        Assert.Contains("parley broker start", AutostartCommand.BesideTheBrokers(LogonEntry.Broker), StringComparison.Ordinal);
        Assert.Null(AutostartCommand.BesideTheBrokers(LogonEntry.Node));
        Assert.Null(AutostartCommand.BesideTheBrokers(LogonEntry.None));
    }

    [Fact]
    public void It_is_one_entry_named_for_the_node_beside_the_brokers()
    {
        Assert.Equal(AutostartPlan.NodeName, Plan().Label);
        Assert.True(Plan().IsNode);
        Assert.False(AutostartPlan.Describe("root", executable: "parley").IsNode);
        Assert.NotEqual(AutostartPlan.Name, AutostartPlan.NodeName);
    }

    [Fact]
    public void It_runs_a_node_for_every_project_that_keeps_trying_and_no_broker()
    {
        var arguments = Plan().Arguments;

        Assert.StartsWith("up ", arguments, StringComparison.Ordinal);
        Assert.Contains("--keep-trying", arguments, StringComparison.Ordinal);
        Assert.Contains("--node-config", arguments, StringComparison.Ordinal);
        Assert.Contains("--log", arguments, StringComparison.Ordinal);
        Assert.DoesNotContain("--project", arguments, StringComparison.Ordinal);
        Assert.DoesNotContain("--broker", arguments, StringComparison.Ordinal);
        Assert.DoesNotContain("serve", arguments, StringComparison.Ordinal);
        Assert.DoesNotContain("--with-web-ui", arguments, StringComparison.Ordinal);
    }

    [Fact]
    public void Paths_with_spaces_survive_the_split_a_supervisor_makes()
    {
        var parts = AutostartPlan.Split(Plan().Arguments);

        Assert.Contains(Path.GetFullPath(Root), parts);
        Assert.Contains(Path.Combine(Path.GetFullPath(Root), "node.json"), parts);
    }

    [Fact]
    public void Systemd_does_not_restart_a_node_a_broker_refused()
    {
        var unit = Plan().SystemdUnit();

        Assert.Contains("RestartPreventExitStatus=78", unit, StringComparison.Ordinal);
        Assert.Contains("Parley node", unit, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "RestartPreventExitStatus",
            AutostartPlan.Describe("root", executable: "parley").SystemdUnit(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Launchd_does_not_restart_a_node_a_broker_refused()
    {
        Assert.DoesNotContain("KeepAlive", Plan().LaunchAgentPlist(), StringComparison.Ordinal);
        Assert.Contains("KeepAlive", AutostartPlan.Describe("root", executable: "parley").LaunchAgentPlist(), StringComparison.Ordinal);
    }

    [Fact]
    public void Hidden_is_said_last()
    {
        Assert.EndsWith("--hidden", Plan(hidden: true).Arguments, StringComparison.Ordinal);
        Assert.DoesNotContain("--hidden", Plan().Arguments, StringComparison.Ordinal);
    }
}
