using System.Collections.Concurrent;
using System.Diagnostics;
using Parley.Configuration;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// <c>parley up --project &lt;name&gt; --broker &lt;address&gt;</c> offers only the agents whose inclusion in that project
/// records that address, and names the rest (review, lens 2, round 3, PR #122).
/// </summary>
/// <remarks>
/// A real node against a loopback broker, whose person's seat says it serves <c>test</c>, on a machine that describes no
/// project. The registry includes two agents in <c>test</c>: one reached at this broker's address (spelled differently,
/// as a person might type it) and one at another.
/// </remarks>
[Integration]
public sealed class UpAtAnAddressOffersOnlyTheAgentsReachedThereTests : IAsyncDisposable
{
    private const string InfraId = "7f3a1c92-0b4d-4e88-9a15-2c6e0d3b5471";
    private const string OrdersId = "c41e8b07-52da-4f19-83b6-9e2740ac1d5f";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-up-at-" + Path.GetRandomFileName());

    private readonly ServedProject _test;

    private Process? _node;

    public UpAtAnAddressOffersOnlyTheAgentsReachedThereTests()
    {
        Directory.CreateDirectory(_root);
        _test = ServedProject.Start("test", Path.Combine(_root, "test.db"), null);
    }

    public async ValueTask DisposeAsync()
    {
        if (_node is { HasExited: false } running)
        {
            running.Kill(entireProcessTree: true);
            running.WaitForExit(10_000);
        }

        _node?.Dispose();
        await _test.DisposeAsync();

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task An_address_from_the_variable_narrows_as_the_flag_does()
    {
        // As the reviewer ran it (round 5): acme described at one port, orders recorded at another, the broker at a third,
        // and PARLEY_BROKER naming the third. Every agent in acme was offered to it, and nothing was said.
        var address = _test.Settings.Endpoint!;
        var registry = Path.Combine(_root, NodeCatalogue.DefaultFileName);

        foreach (var name in new[] { "infra", "orders" })
        {
            Directory.CreateDirectory(Path.Combine(_root, name, ".git"));
        }

        ProjectManifest.Write(
            _root, [new Parley.Core.ProjectSettings(Parley.Core.ProjectName.Create("acme"), Path.Combine(_root, "acme.db"), "http://127.0.0.1:2", null)]);

        File.WriteAllText(registry, $$"""
            { "agents": {
                "{{InfraId}}": { "name": "infra", "command": "claude", "workspace": {{System.Text.Json.Nodes.JsonValue.Create(Path.Combine(_root, "infra")).ToJsonString()}},
                  "projects": { "acme": { "broker": "{{address}}" } } },
                "{{OrdersId}}": { "name": "orders", "command": "claude", "workspace": {{System.Text.Json.Nodes.JsonValue.Create(Path.Combine(_root, "orders")).ToJsonString()}},
                  "projects": { "acme": { "broker": "http://127.0.0.1:1" } } } } }
            """);

        var said = await JoinedAsync(
            [(ProjectManifest.PathVariable, _root), (NodeCatalogue.PathVariable, registry), (Parley.Core.BrokerEndpoint.Variable, address)],
            "up", "--project", "acme");

        Assert.Contains("Can start: infra.", said, StringComparison.Ordinal);
        Assert.Contains("Not offered at", said, StringComparison.Ordinal);
        Assert.Contains(": orders.", said, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_address_with_no_project_named_offers_every_agent_and_chooses_no_project(bool byTheFlag)
    {
        // As the reviewer ran it (round 6): acme described here at one port, orders in beta by address at another, and the
        // address pointing at beta. The machine's only project was chosen, and orders was not offered.
        var address = _test.Settings.Endpoint!;
        var registry = Path.Combine(_root, NodeCatalogue.DefaultFileName);

        Directory.CreateDirectory(Path.Combine(_root, "orders", ".git"));
        ProjectManifest.Write(
            _root, [new Parley.Core.ProjectSettings(Parley.Core.ProjectName.Create("acme"), Path.Combine(_root, "acme.db"), "http://127.0.0.1:2", null)]);

        File.WriteAllText(registry, $$"""
            { "agents": {
                "{{OrdersId}}": { "name": "orders", "command": "claude", "workspace": {{System.Text.Json.Nodes.JsonValue.Create(Path.Combine(_root, "orders")).ToJsonString()}},
                  "projects": { "beta": { "broker": "{{address}}" } } } } }
            """);

        (string, string)[] here = [(ProjectManifest.PathVariable, _root), (NodeCatalogue.PathVariable, registry)];

        var said = byTheFlag
            ? await JoinedAsync(here, "up", "--broker", address)
            : await JoinedAsync([.. here, (Parley.Core.BrokerEndpoint.Variable, address)], "up");

        Assert.Contains("Can start: orders.", said, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unreadable_registry_stops_the_node_saying_which_file_and_why()
    {
        // ReadFrom turned it into an empty registry, and the node joined saying "Can start: nothing" (round 6).
        var registry = Path.Combine(_root, NodeCatalogue.DefaultFileName);
        var entry = """{ "name": "orders", "command": "claude", "projects": { "test": {} } }""";

        File.WriteAllText(registry, $$"""{ "agents": { "{{OrdersId.ToUpperInvariant()}}": {{entry}}, "{{OrdersId}}": {{entry}} } }""");

        var (code, output, error) = ToolProcess.RunFully(
            [(ProjectManifest.PathVariable, _root), (NodeCatalogue.PathVariable, registry)],
            "up", "--project", "test", "--broker", _test.Settings.Endpoint!);
        var said = output + error;

        Assert.Equal(78, code);
        Assert.Contains("could not be read, so this node starts nothing and stops", said, StringComparison.Ordinal);
        Assert.Contains("more than once", said, StringComparison.Ordinal);
        Assert.DoesNotContain("Can start:", said, StringComparison.Ordinal);
    }

    /// <summary>Starts a node and returns what it said once it joined.</summary>
    private async Task<string> JoinedAsync((string, string)[] environment, params string[] arguments)
    {
        _node = ToolProcess.Launch(environment, arguments);

        var lines = new ConcurrentQueue<string>();

        _node.OutputDataReceived += (_, line) => { if (line.Data is { } said) { lines.Enqueue(said); } };
        _node.ErrorDataReceived += (_, line) => { if (line.Data is { } said) { lines.Enqueue(said); } };
        _node.BeginOutputReadLine();
        _node.BeginErrorReadLine();

        var deadline = DateTime.UtcNow.AddSeconds(45);

        while (DateTime.UtcNow < deadline && !lines.Any(line => line.Contains("Can start:", StringComparison.Ordinal)))
        {
            Assert.False(_node.HasExited, $"the node stopped: {string.Join(" | ", lines)}");
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        return string.Join(" | ", lines);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_the_agent_reached_at_that_address_is_offered_and_the_other_is_named(bool describedHere)
    {
        // Described here or not (SPEC.md §4.1.2; review, round 4). Where this machine describes the project, an inclusion
        // recording no address is reached at the project's own address, which is the one given.
        var address = _test.Settings.Endpoint!;
        var registry = Path.Combine(_root, NodeCatalogue.DefaultFileName);

        foreach (var name in new[] { "infra", "orders" })
        {
            Directory.CreateDirectory(Path.Combine(_root, name, ".git"));
        }

        if (describedHere)
        {
            ProjectManifest.Write(_root, [_test.Settings]);
        }

        var infraInclusion = describedHere ? "{}" : $$"""{ "broker": "{{address.ToUpperInvariant()}}/" }""";

        File.WriteAllText(registry, $$"""
            { "agents": {
                "{{InfraId}}": { "name": "infra", "command": "claude", "workspace": {{System.Text.Json.Nodes.JsonValue.Create(Path.Combine(_root, "infra")).ToJsonString()}},
                  "projects": { "test": {{infraInclusion}} } },
                "{{OrdersId}}": { "name": "orders", "command": "claude", "workspace": {{System.Text.Json.Nodes.JsonValue.Create(Path.Combine(_root, "orders")).ToJsonString()}},
                  "projects": { "test": { "broker": "http://127.0.0.1:1" } } } } }
            """);

        _node = ToolProcess.Launch(
            [(ProjectManifest.PathVariable, _root), (NodeCatalogue.PathVariable, registry)],
            "up", "--project", "test", "--broker", address);

        var lines = new ConcurrentQueue<string>();

        _node.OutputDataReceived += (_, line) => { if (line.Data is { } said) { lines.Enqueue(said); } };
        _node.ErrorDataReceived += (_, line) => { if (line.Data is { } said) { lines.Enqueue(said); } };
        _node.BeginOutputReadLine();
        _node.BeginErrorReadLine();

        var deadline = DateTime.UtcNow.AddSeconds(45);

        while (DateTime.UtcNow < deadline && !lines.Any(line => line.Contains("Can start:", StringComparison.Ordinal)))
        {
            Assert.False(_node.HasExited, $"the node stopped: {string.Join(" | ", lines)}");
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        var said = string.Join(" | ", lines);

        Assert.Contains("Can start: infra.", said, StringComparison.Ordinal);
        Assert.Contains("Not offered at", said, StringComparison.Ordinal);
        Assert.Contains(": orders.", said, StringComparison.Ordinal);
    }
}
