using System.Diagnostics;
using Parley.Configuration;
using Parley.Core;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// One rule for an unreadable Agents registry (SPEC.md §4.1.2; review, round 7, PR #122): a node a person typed without
/// <c>--keep-trying</c> stops at the start, naming the file; one that keeps trying, or runs unattended, never ends for it,
/// offers nothing while it is broken and joins as soon as it reads; one already running keeps what it announced.
/// </summary>
/// <remarks>
/// Round 6 stopped every node loop on an unreadable file, so a loop that restarted while the file was broken never came
/// back. These are the reviewer's probes: a hosted node started on a broken file that is fixed later, and the machine's node
/// with a project loop restarted while the file is broken.
/// </remarks>
[Integration]
public sealed class AnUnreadableRegistryHasOneRuleTests : IAsyncDisposable
{
    private const string InfraId = "7f3a1c92-0b4d-4e88-9a15-2c6e0d3b5471";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-one-rule-" + Path.GetRandomFileName());

    private readonly List<Process> _running = [];

    private readonly List<ServedProject> _brokers = [];

    public AnUnreadableRegistryHasOneRuleTests() => Directory.CreateDirectory(_root);

    private string Registry => Path.Combine(_root, NodeCatalogue.DefaultFileName);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        foreach (var process in _running)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                _ = process.WaitForExit(10_000);
            }

            process.Dispose();
        }

        foreach (var broker in _brokers)
        {
            await broker.DisposeAsync();
        }

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Two keys that are one identity: strict JSON, and a registry every reader refuses.</summary>
    private void Break()
    {
        var entry = """{ "name": "infra", "command": "claude", "projects": { "acme": {} } }""";

        File.WriteAllText(Registry, $$"""{ "agents": { "{{InfraId.ToUpperInvariant()}}": {{entry}}, "{{InfraId}}": {{entry}} } }""");
    }

    /// <summary>infra, included in acme with no address, so reached where this machine's own acme is.</summary>
    private void Mend()
    {
        Directory.CreateDirectory(Path.Combine(_root, "infra", ".git"));
        File.WriteAllText(Registry, $$"""
            { "agents": { "{{InfraId}}": { "name": "infra", "command": "claude",
              "workspace": {{System.Text.Json.Nodes.JsonValue.Create(Path.Combine(_root, "infra")).ToJsonString()}},
              "projects": { "acme": {} } } } }
            """);
    }

    private ServedProject Broker()
    {
        var broker = ServedProject.Start("acme", Path.Combine(_root, $"acme-{_brokers.Count}.db"), null);

        _brokers.Add(broker);

        return broker;
    }

    private void Describe(ServedProject at) =>
        ProjectManifest.Write(_root, [new ProjectSettings(ProjectName.Create("acme"), Path.Combine(_root, "acme.db"), at.Settings.Endpoint, null)]);

    private ToolLog Launch(params string[] arguments)
    {
        var process = ToolProcess.Launch(
            [(ProjectManifest.PathVariable, _root), (NodeCatalogue.PathVariable, Registry)], arguments);

        _running.Add(process);

        return ToolLog.Of(process);
    }

    private static int Count(ToolLog log, string words) =>
        log.Lines().Count(line => line.Contains(words, StringComparison.Ordinal));

    private static async Task UntilAsync(ToolLog log, Func<ToolLog, bool> condition, string waitingFor)
    {
        Assert.True(await log.UntilAsync(condition, TimeSpan.FromSeconds(45), Ct), $"never {waitingFor}:{Environment.NewLine}{log}");
    }

    [Fact]
    public void A_typed_up_without_keep_trying_stops_and_names_the_file()
    {
        Break();

        var (code, output, error) = ToolProcess.RunFully(
            [(ProjectManifest.PathVariable, _root), (NodeCatalogue.PathVariable, Registry)], "up");
        var said = output + error;

        Assert.Equal(78, code);
        Assert.Contains($"This machine's Agents registry, {Registry}, could not be read, so this node starts nothing and stops", said, StringComparison.Ordinal);
        Assert.Contains("Fix the file and start it again.", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_hosted_node_started_on_a_broken_file_joins_once_it_is_fixed()
    {
        // Probe 1: `serve --with-node` runs unattended, so it never ends for an unreadable file. It serves acme itself.
        ProjectManifest.Write(
            _root,
            [new ProjectSettings(ProjectName.Create("acme"), Path.Combine(_root, "served.db"), $"http://127.0.0.1:{Loopback.FreePort()}", null)]);
        Break();

        var log = Launch("serve", "--with-node");

        await UntilAsync(log, l => l.Said("could not be read", "offers nothing until it reads"), "said the file could not be read");
        Assert.False(log.Said("Fix the file and start it again."), $"an unattended node said it stops:{Environment.NewLine}{log}");

        Mend();

        await UntilAsync(log, l => l.Said("Can start: infra."), "joined once the file read");
    }

    [Fact]
    public async Task A_project_loop_restarted_while_the_file_is_broken_rejoins_once_it_is_fixed()
    {
        // Probe 3: the machine's node keeping trying; acme moves to another broker while the file is broken, which ends its
        // loop and starts another. That one must wait for the file, not end and leave acme unjoined for good.
        var first = Broker();
        var second = Broker();

        Describe(first);
        Mend();

        var log = Launch("up", "--keep-trying");

        await UntilAsync(log, l => l.Said("Can start: infra."), "joined the first broker");

        Break();
        await UntilAsync(log, l => l.Said("Keeping the projects joined until it reads again"), "said it keeps the projects joined");

        Describe(second);
        await UntilAsync(log, l => l.Said("offers nothing until it reads"), "waited for the file in the restarted loop");

        Mend();
        await UntilAsync(log, l => Count(l, "Can start: infra.") >= 2, "joined the second broker once the file read");
    }
}
