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
