using Parley.Configuration;
using Parley.Core;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// Which store, endpoint and catalogue a command ends up using, and why.
/// </summary>
/// <remarks>
/// <para>
/// Precedence is where the defects in this feature will be, so it is a pure function and every
/// combination is checked here rather than through a filesystem. The two cases that matter most
/// are the refusals: choosing a project when several are configured, and falling back when a
/// named one is absent, are both silent ways to act on the wrong deployment.
/// </para>
/// <para>
/// The parity cases matter nearly as much. With no manifest, resolution must be exactly what it
/// was before this existed — value for value — or an upgrade changes behaviour for somebody who
/// asked for nothing.
/// </para>
/// </remarks>
[Unit]
public sealed class ProjectResolutionTests
{
    private static readonly Func<string, string?> NoVariables = _ => null;

    private static ProjectSettings Project(
        string name = "orders",
        string store = "/srv/orders/parley.db",
        string endpoint = "http://127.0.0.1:51707",
        string? node = "/srv/orders/node.json") =>
        new(ProjectName.Create(name), store, endpoint, null);

    // ---- selection -------------------------------------------------------------------------

    [Fact]
    public void A_project_named_on_a_machine_with_none_of_its_own_is_not_sent_to_a_flag_its_command_may_refuse()
    {
        // Every command asks this, and only some take --broker: those add ProjectResolution.ByAddress themselves
        // (review, lens 3, round 2, PR #122; TheWayOnFitsTheCommandTests).
        Assert.False(ProjectResolution.TrySelect("acme", [], out var project, out var problem));
        Assert.Null(project);
        Assert.DoesNotContain("--broker", problem, StringComparison.Ordinal);
        Assert.Contains("name it in `parley`", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void With_nothing_configured_and_none_named_there_is_nothing_to_choose()
    {
        Assert.True(ProjectResolution.TrySelect(null, [], out var project, out var problem));
        Assert.Null(project);
        Assert.Null(problem);
    }

    [Fact]
    public void With_one_configured_and_none_named_that_one_is_used()
    {
        Assert.True(ProjectResolution.TrySelect(null, [Project()], out var project, out _));
        Assert.Equal("orders", project!.Name.Value);
    }

    [Fact]
    public void With_several_configured_and_none_named_it_refuses_and_lists_them()
    {
        // Never chooses. Picking one silently is acting on a deployment nobody named.
        var projects = new[] { Project("orders"), Project("billing", "/b.db", "http://x:2", null) };

        Assert.False(ProjectResolution.TrySelect(null, projects, out var project, out var problem));
        Assert.Null(project);
        Assert.Contains("billing, orders", problem, StringComparison.Ordinal);
        Assert.Contains("--project", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_named_project_that_is_not_configured_is_refused_and_never_falls_back()
    {
        // Falling back here connects to a different deployment — plausibly a working one,
        // silently wrong, invisible from both ends of a message.
        Assert.False(ProjectResolution.TrySelect("stock", [Project()], out var project, out var problem));
        Assert.Null(project);
        Assert.Contains("stock", problem, StringComparison.Ordinal);
        Assert.Contains("orders", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Naming_a_project_on_a_machine_with_none_says_where_one_is_made()
    {
        Assert.False(ProjectResolution.TrySelect("orders", [], out _, out var problem));
        Assert.Contains("`parley`",problem, StringComparison.Ordinal);
    }

    // ---- parity with the behaviour that came before -----------------------------------------

    [Fact]
    public void With_no_project_every_value_resolves_as_it_did_before()
    {
        Assert.Equal(BrokerEndpoint.Default, ProjectResolution.Endpoint(null, NoVariables, null).Value);
        Assert.Null(ProjectResolution.NodeConfig(null, NoVariables, null).Value);
    }

    [Fact]
    public void With_no_project_the_environment_still_wins_over_the_default()
    {
        Func<string, string?> variables = name => name switch
        {
            "PARLEY_DB" => "/from/env.db",
            "PARLEY_BROKER" => "http://env:1",
            "PARLEY_NODE_CONFIG" => "/from/env-node.json",
            _ => null,
        };

        Assert.Equal("http://env:1", ProjectResolution.Endpoint(null, variables, null).Value);
        Assert.Equal("/from/env-node.json", ProjectResolution.NodeConfig(null, variables, null).Value);
    }

    // ---- precedence -------------------------------------------------------------------------

    [Fact]
    public void An_argument_beats_everything()
    {
        Func<string, string?> variables = _ => "http://env:1";

        var resolved = ProjectResolution.Endpoint("http://given:2", variables, Project());

        Assert.Equal("http://given:2", resolved.Value);
        Assert.Equal(ValueSource.Argument, resolved.Source);
    }

    [Fact]
    public void A_variable_beats_a_project()
    {
        Func<string, string?> variables = name => name == "PARLEY_BROKER" ? "http://env:1" : null;

        var resolved = ProjectResolution.Endpoint(null, variables, Project());

        Assert.Equal("http://env:1", resolved.Value);
        Assert.Equal(ValueSource.Environment, resolved.Source);
    }

    [Fact]
    public void The_root_decides_where_the_machines_catalogue_is()
    {
        // **No project supplies this.** A catalogue named by a project entry would make "what this
        // machine can start" a per-project fact — and a checkout answering in two projects would be
        // startable in whichever project's file named it and unstartable in the other, while being
        // addressable in both. One catalogue per machine cannot express that, so there is no project in
        // this resolution at all: what there is, is the flag, the variable, and the root.
        // **The root supplies it.** `--config` names the root itself, and the catalogue is one of the
        // two files at the root that are not a project.
        var resolved = ProjectResolution.NodeConfig(null, NoVariables, "/etc/parley");

        Assert.Equal(
            Path.Combine(Path.GetFullPath("/etc/parley"), NodeCatalogue.DefaultFileName),
            resolved.Value);

        Assert.Equal(ValueSource.Default, resolved.Source);
    }

    [Fact]
    public void Precedence_applies_per_value_independently()
    {
        // **A store is not resolved at all**: it is `parley.db`
        // inside the project's own folder, so there is no argument, no variable and no precedence rule.
        // What is left resolving is the endpoint and the machine's catalogue, and an explicit endpoint
        // still overrides only the endpoint — resolving them together would make one flag silently
        // discard two unrelated values.
        var project = Project();

        Assert.Equal(ValueSource.Argument, ProjectResolution.Endpoint("http://given:2", NoVariables, project).Source);

        // The catalogue is the machine's, so no project supplies it and the argument still wins.
        Assert.Equal(
            ValueSource.Argument,
            ProjectResolution.NodeConfig("/given/node.json", NoVariables, null).Source);
    }

    [Fact]
    public void With_no_manifest_there_is_no_catalogue_rather_than_one_in_the_working_directory()
    {
        // A bare name resolves against wherever the command was typed, which no node reads, so a write there would record
        // consent nothing honours. With no root and nothing named there is no answer, and each caller says so.
        var resolved = ProjectResolution.NodeConfig(null, NoVariables, null);

        Assert.Null(resolved.Value);
        Assert.Equal(ValueSource.Default, resolved.Source);
    }

    // ---- reporting ---------------------------------------------------------------------------

    [Fact]
    public void A_resolved_value_says_where_it_came_from()
    {
        // This line is the point: enrolling would otherwise write consent into a catalogue nothing
        // reads. Read off the endpoint, because a store does not resolve from anywhere — it is derived.
        Assert.Contains(
            "(project \"orders\")",
            ProjectResolution.Endpoint(null, NoVariables, Project()).ToString(),
            StringComparison.Ordinal);

        Assert.Contains(
            "(given)",
            ProjectResolution.Endpoint("http://given:2", NoVariables, null).ToString(),
            StringComparison.Ordinal);

        Assert.Contains(
            "(PARLEY_BROKER)",
            ProjectResolution.Endpoint(null, _ => "http://env:1", null).ToString(),
            StringComparison.Ordinal);
    }
}
