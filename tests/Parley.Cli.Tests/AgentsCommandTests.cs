using Grpc.Net.Client;
using Parley.Client;
using Parley.Configuration;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>That <c>parley agents</c> treats an agent as one thing across projects, and does nothing on a name it is unsure of.</summary>
[Unit]
public sealed class AgentsCommandTests : IDisposable
{
    private const string One = "11111111-1111-4111-8111-111111111111";
    private const string Two = "22222222-2222-4222-8222-222222222222";

    private readonly Dictionary<string, ScriptedBroker> _brokers = new(StringComparer.Ordinal)
    {
        ["alpha"] = new ScriptedBroker(),
        ["beta"] = new ScriptedBroker(),
    };

    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    private ScriptedBroker Alpha => _brokers["alpha"];

    private ScriptedBroker Beta => _brokers["beta"];

    private Task<int> RunAsync(params string[] arguments) => RunAsync(false, arguments);

    private Task<int> RunAsync(bool agent, params string[] arguments) =>
        new AgentsCommand(
            () => new BrokerDirectory(
                [.. _brokers.Keys.Select(name => new ProjectSettings(ProjectName.Create(name), name + ".db", "http://" + name, null))],
                address => GrpcChannel.ForAddress(address, new GrpcChannelOptions
                {
                    HttpHandler = _brokers[new Uri(address).Host],
                    DisposeHttpClient = false,
                })),
            NodeCatalogue.Empty,
            _output,
            _error).RunAsync(
                [.. arguments.Where(a => a != AgentsCommand.Everyone)],
                arguments.Contains(AgentsCommand.Everyone),
                agent,
                TestContext.Current.CancellationToken);

    [Fact]
    public async Task An_agent_in_two_projects_is_listed_once_with_what_it_owes_in_both()
    {
        var row = Alpha.Add("orders@pc", running: true, identity: One);
        row.TurnsReported = true;
        row.TurnRunningSinceUtc = "2026-12-13T09:00:00.0000000Z";
        _ = Beta.Add("shop@pc", running: true, identity: One);
        Alpha.Owed = 2;
        Beta.Owed = 1;

        Assert.Equal(0, await RunAsync());

        var line = Assert.Single(_output.ToString().Split(Environment.NewLine), l => l.StartsWith("orders@pc", StringComparison.Ordinal));

        Assert.Contains("working", line, StringComparison.Ordinal);
        Assert.Contains("  3  ", line, StringComparison.Ordinal);
        Assert.Contains("alpha, beta as shop@pc", line, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("restart")]
    public async Task A_running_agent_is_asked_once_whichever_name_is_used(string action)
    {
        _ = Alpha.Add("orders@pc", running: true, identity: One);
        _ = Beta.Add("shop@pc", running: true, identity: One);

        Assert.Equal(0, await RunAsync(action, "shop,orders"));

        Assert.Equal([$"{action} orders@pc"], Alpha.Asked);
        Assert.Empty(Beta.Asked);
    }

    [Theory]
    [InlineData("orders", "bilings")]
    [InlineData("orders", "shared")]
    public async Task A_name_nobody_has_or_two_agents_share_does_nothing_to_anyone(params string[] names)
    {
        _ = Alpha.Add("orders@pc", running: true, identity: One);
        _ = Alpha.Add("shared@pc", running: true, identity: Two);
        _ = Beta.Add("shared@laptop", running: true, identity: Two);

        Assert.Equal(69, await RunAsync(["stop", .. names]));

        Assert.Empty(Alpha.Asked);
        Assert.Empty(Beta.Asked);
        Assert.Contains("nothing was done", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Freezing_everyone_reaches_every_project_and_leaves_the_person_and_the_retired_alone()
    {
        _ = Alpha.Add("orders@pc", running: true, identity: One);
        _ = Beta.Add("shop@pc", running: true, identity: One);
        _ = Alpha.Add("human-user@alpha", running: false);
        Alpha.Add("old@pc", running: false, identity: Two).Status = Wire.AgentStatus.Retired;

        Assert.Equal(0, await RunAsync("freeze", "--all"));

        Assert.Equal(["orders@pc"], Alpha.Frozen);
        Assert.Equal(["shop@pc"], Beta.Frozen);
    }

    [Theory]
    [InlineData("start")]
    [InlineData("restart")]
    public async Task A_frozen_agent_is_not_started(string action)
    {
        _ = Alpha.Add("orders@pc", running: action == "restart", frozen: true);

        Assert.Equal(69, await RunAsync(action, "orders"));
        Assert.Empty(Alpha.Asked);
        Assert.Contains("frozen", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_open_in_an_editor_is_not_stopped_and_that_is_said()
    {
        Alpha.Add("orders@pc", running: true).OpenOutside = true;

        Assert.Equal(69, await RunAsync("stop", "orders"));
        Assert.Empty(Alpha.Asked);
        Assert.Contains("open outside Parley", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_that_does_not_answer_is_named_and_the_rest_still_done()
    {
        _ = Alpha.Add("orders@pc", running: false);
        Beta.Down = true;

        Assert.Equal(69, await RunAsync("start", "orders"));

        Assert.Equal(["start orders@pc"], Alpha.Asked);
        Assert.Contains("beta is left out", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agent_parley_started_may_list_and_not_act()
    {
        _ = Alpha.Add("orders@pc", running: true);

        Assert.Equal(69, await RunAsync(true, "stop", "orders"));
        Assert.Equal(0, await RunAsync(true, "list"));
        Assert.Empty(Alpha.Asked);
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("stop", "orders", "--all")]
    [InlineData("list", "orders")]
    [InlineData("purge", "orders")]
    [InlineData("kill", "orders")]
    public async Task Anything_else_is_a_usage_error(params string[] arguments)
    {
        _ = Alpha.Add("orders@pc", running: true);

        Assert.Equal(64, await RunAsync(arguments));
        Assert.Empty(Alpha.Asked);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        foreach (var broker in _brokers.Values)
        {
            broker.Dispose();
        }

        _output.Dispose();
        _error.Dispose();
    }
}
