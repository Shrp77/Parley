using System.Collections.Concurrent;
using Parley.Configuration;
using Parley.Core;
using Parley.Headless;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>
/// A node whose agents' runner could not take turns starts them all again once one of them answers (SPEC.md §11.1).
/// </summary>
/// <remarks>
/// Real processes, whose runner fails until a file exists, as a machine nobody is signed in on until somebody is. The waits
/// before a try are <see cref="RunnerWaitsTests"/>'s; here one agent is restarted by a person, so nothing waits a minute.
/// </remarks>
[Integration]
public sealed class WorkStartsAgainOnceTheRunnerWorksTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private readonly string _root = Directory.CreateTempSubdirectory("parley-runner-again").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string SignedIn => Path.Combine(_root, "signed-in");

    private string Hold => Path.Combine(_root, "hold");

    private string Held => Path.Combine(_root, "held");

    // While this exists, orders lingers after its input closes, as a process taking its time to go.
    private string Linger => Path.Combine(_root, "linger");

    private string Lingering => Path.Combine(_root, "lingering");

    private readonly ConcurrentDictionary<AgentIdentity, ResidentAgent> _residents = new();
    private readonly StringWriter _written = new();
    private readonly Dictionary<string, AgentIdentity> _identities = [];
    private readonly TextWriter _output;

    public WorkStartsAgainOnceTheRunnerWorksTests() => _output = TextWriter.Synchronized(_written);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task One_that_answers_brings_back_the_others_and_not_one_a_person_stopped()
    {
        var catalogue = Catalogued("billing", "orders", "inventory");

        try
        {
            await StartedAndHeldAsync(catalogue);

            var (billing, orders) = (Running("billing")!, Running("orders")!);

            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = "inventory@m1", Because = "not now" }, catalogue, "alpha", _residents, _output, Ct);
            await UntilAsync(() => Running("inventory") is null, "inventory stopped");

            await File.WriteAllTextAsync(SignedIn, string.Empty, Ct);

            await RestartBillingAsync(catalogue);

            await UntilAsync(
                () => Text().Contains("orders@m1: restarted, to see whether its runner can take turns again", StringComparison.Ordinal),
                "orders restarted");
            await UntilAsync(() => Running("orders")?.Standing is { Problem: null }, "orders answering");

            Assert.NotSame(orders, Running("orders"));
            Assert.NotSame(billing, Running("billing"));
            Assert.Null(Running("inventory"));

            // The runner's own words stay off a log that is kept.
            Assert.DoesNotContain("/login", Text(), StringComparison.Ordinal);
        }
        finally
        {
            await EndedAsync();
        }
    }

    [Fact]
    public async Task One_that_answered_in_the_turn_the_node_waited_for_is_left_running()
    {
        var catalogue = Catalogued("billing", "orders");

        try
        {
            await StartedAndHeldAsync(catalogue);
            var orders = Running("orders")!;

            // Its next turn is under way, and has shown nothing yet, when another's answer asks for its restart.
            await File.WriteAllTextAsync(Hold, string.Empty, Ct);
            await NodeCommand.StartAsync(
                new Wire.StartAgent { Agent = "orders@m1", Because = "more" }, catalogue, "alpha", _residents, _output, Ct);
            await UntilAsync(() => File.Exists(Held), "orders in its turn");

            await File.WriteAllTextAsync(SignedIn, string.Empty, Ct);
            await RestartBillingAsync(catalogue);
            await UntilAsync(() => Running("billing")?.Standing is { Problem: null }, "billing answering");
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);

            File.Delete(Hold);
            await UntilAsync(() => orders.Standing is { Problem: null }, "orders answering");
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);

            Assert.Same(orders, Running("orders"));
            Assert.True(orders.IsAlive);

            // And what was given up stands in nobody's way: a person's stop is still done.
            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = "orders@m1", Because = "done" }, catalogue, "alpha", _residents, _output, Ct);
            await UntilAsync(() => Running("orders") is null, "orders stopped");
        }
        finally
        {
            File.Delete(Hold);
            await EndedAsync();
        }
    }

    [Fact]
    public async Task One_the_person_took_out_of_the_project_is_not_restarted()
    {
        var catalogue = Catalogued("billing", "orders", "inventory");

        try
        {
            await StartedAndHeldAsync(catalogue);
            var (orders, inventory) = (Running("orders")!, Running("inventory")!);

            var registry = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!;
            registry["agents"]![_identities["orders"].ToString()]!["projects"] = new System.Text.Json.Nodes.JsonObject();
            await File.WriteAllTextAsync(Registry, registry.ToJsonString(), Ct);

            await File.WriteAllTextAsync(SignedIn, string.Empty, Ct);
            await RestartBillingAsync(catalogue);
            await UntilAsync(() => Running("inventory") is { } now && now != inventory, "inventory restarted");
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);

            Assert.Same(orders, Running("orders"));
            Assert.DoesNotContain("orders@m1: restarted", Text(), StringComparison.Ordinal);
        }
        finally
        {
            await EndedAsync();
        }
    }

    [Fact]
    public async Task One_the_person_takes_out_while_its_retry_is_stopping_it_is_not_started_again()
    {
        var catalogue = Catalogued("billing", "orders");

        try
        {
            await StartedAndHeldAsync(catalogue);
            var orders = Running("orders")!;

            // orders' retry has asked the registry and is stopping it, slowly, when the person takes it out.
            await File.WriteAllTextAsync(Linger, string.Empty, Ct);
            await File.WriteAllTextAsync(SignedIn, string.Empty, Ct);
            await RestartBillingAsync(catalogue);
            await UntilAsync(() => File.Exists(Lingering), "orders stopping for its retry");

            var registry = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!;
            registry["agents"]![_identities["orders"].ToString()]!["projects"] = new System.Text.Json.Nodes.JsonObject();
            await File.WriteAllTextAsync(Registry, registry.ToJsonString(), Ct);
            File.Delete(Linger);

            await UntilAsync(
                () => Text().Contains("orders@m1: stopped for", StringComparison.Ordinal)
                    && Text().Contains("not restarted — no project that sent it work here still starts it", StringComparison.Ordinal),
                "orders not restarted");
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);

            Assert.False(orders.IsAlive);
            Assert.Null(Running("orders"));
            Assert.DoesNotContain("orders@m1: restarted", Text(), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(Linger);
            await EndedAsync();
        }
    }

    [Fact]
    public async Task One_still_in_another_project_after_its_retry_stopped_it_is_started_for_that_project()
    {
        Catalogued("billing", "orders");
        var registry = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!;
        registry["agents"]![_identities["orders"].ToString()]!["projects"]!["beta"] = new System.Text.Json.Nodes.JsonObject();
        await File.WriteAllTextAsync(Registry, registry.ToJsonString(), Ct);
        var catalogue = NodeCatalogue.ReadFrom(Registry);

        // Each project's loop has its own token, as `parley serve` gives them, and its own log.
        using var beta = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var betaWritten = new StringWriter();
        var betaOutput = TextWriter.Synchronized(betaWritten);

        try
        {
            await StartedAndHeldAsync(catalogue);
            var orders = Running("orders")!;

            // beta asked for it last, so its retry is made in beta's name.
            await NodeCommand.StartAsync(
                new Wire.StartAgent { Agent = "orders@m1", Because = "more" }, catalogue, "beta", _residents, betaOutput,
                beta.Token, catalogueFile: Registry);
            await UntilAsync(
                () =>
                {
                    lock (betaOutput)
                    {
                        return betaWritten.ToString().Contains("orders@m1", StringComparison.Ordinal);
                    }
                },
                "orders' turn for beta");

            await File.WriteAllTextAsync(Linger, string.Empty, Ct);
            await File.WriteAllTextAsync(SignedIn, string.Empty, Ct);
            await RestartBillingAsync(catalogue);
            await UntilAsync(() => File.Exists(Lingering), "orders stopping for its retry");

            // The person takes it out of beta only, while it is going.
            registry = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!;
            _ = registry["agents"]![_identities["orders"].ToString()]!["projects"]!.AsObject().Remove("beta");
            await File.WriteAllTextAsync(Registry, registry.ToJsonString(), Ct);
            File.Delete(Linger);

            await UntilAsync(
                () => Text().Contains("orders@m1: restarted, to see whether its runner can take turns again", StringComparison.Ordinal),
                "orders restarted for alpha");
            await UntilAsync(() => Running("orders")?.Standing is { Problem: null }, "orders answering");

            Assert.NotSame(orders, Running("orders"));

            lock (betaOutput)
            {
                Assert.DoesNotContain("orders@m1: restarted", betaWritten.ToString(), StringComparison.Ordinal);
            }
        }
        finally
        {
            File.Delete(Linger);
            await EndedAsync();
        }
    }

    [Fact]
    public async Task One_whose_asking_project_stops_while_its_retry_stops_it_is_started_for_another_that_still_starts_it()
    {
        Catalogued("billing", "orders");
        var registry = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(Registry, Ct))!;
        registry["agents"]![_identities["orders"].ToString()]!["projects"]!["beta"] = new System.Text.Json.Nodes.JsonObject();
        await File.WriteAllTextAsync(Registry, registry.ToJsonString(), Ct);
        var catalogue = NodeCatalogue.ReadFrom(Registry);

        using var beta = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var betaWritten = new StringWriter();
        var betaOutput = TextWriter.Synchronized(betaWritten);

        try
        {
            await StartedAndHeldAsync(catalogue);
            var orders = Running("orders")!;

            await NodeCommand.StartAsync(
                new Wire.StartAgent { Agent = "orders@m1", Because = "more" }, catalogue, "beta", _residents, betaOutput,
                beta.Token, catalogueFile: Registry);
            await UntilAsync(
                () =>
                {
                    lock (betaOutput)
                    {
                        return betaWritten.ToString().Contains("orders@m1", StringComparison.Ordinal);
                    }
                },
                "orders' turn for beta");

            await File.WriteAllTextAsync(Linger, string.Empty, Ct);
            await File.WriteAllTextAsync(SignedIn, string.Empty, Ct);
            await RestartBillingAsync(catalogue);
            await UntilAsync(() => File.Exists(Lingering), "orders stopping for its retry");

            // beta's loop ends, as when its project is removed from `parley serve`, while orders is going.
            await beta.CancelAsync();
            File.Delete(Linger);

            await UntilAsync(
                () => Text().Contains("orders@m1: restarted, to see whether its runner can take turns again", StringComparison.Ordinal),
                "orders restarted for alpha");
            await UntilAsync(() => Running("orders")?.Standing is { Problem: null }, "orders answering");

            Assert.NotSame(orders, Running("orders"));
        }
        finally
        {
            File.Delete(Linger);
            await EndedAsync();
        }
    }

    [Fact]
    public async Task One_whose_node_stops_while_its_retry_stops_it_is_said_to_be_left_for_that_reason()
    {
        var catalogue = Catalogued("billing", "orders");
        using var loop = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        try
        {
            await NodeCommand.StartAsync(
                new Wire.StartAgent { Agent = "billing@m1", Because = "work" }, catalogue, "alpha", _residents, _output, Ct,
                catalogueFile: Registry);
            await UntilAsync(
                () => Text().Contains("billing@m1: its runner cannot take turns: nobody is signed in", StringComparison.Ordinal),
                "billing held");
            await NodeCommand.StartAsync(
                new Wire.StartAgent { Agent = "orders@m1", Because = "work" }, catalogue, "alpha", _residents, _output,
                loop.Token, catalogueFile: Registry);
            await UntilAsync(
                () => Text().Contains("orders@m1: its runner cannot take turns: nobody is signed in", StringComparison.Ordinal),
                "orders held");

            await File.WriteAllTextAsync(Linger, string.Empty, Ct);
            await File.WriteAllTextAsync(SignedIn, string.Empty, Ct);
            await RestartBillingAsync(catalogue);
            await UntilAsync(() => File.Exists(Lingering), "orders stopping for its retry");

            // Its node stops, as a stopping node ends its loops before it sweeps, while orders is going.
            await loop.CancelAsync();
            File.Delete(Linger);

            await UntilAsync(
                () => Text().Contains("not restarted — every project that sent it work here has stopped its node", StringComparison.Ordinal),
                "orders let go because its node stopped");

            Assert.DoesNotContain("could not be read", Text(), StringComparison.Ordinal);
            Assert.DoesNotContain("orders@m1: restarted", Text(), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(Linger);
            await EndedAsync();
        }
    }

    private string Registry => Path.Combine(_root, "node.json");

    private ResidentAgent? Running(string role) => _residents.GetValueOrDefault(_identities[role]);

    private string Text()
    {
        lock (_output)
        {
            return _written.ToString();
        }
    }

    private async Task UntilAsync(Func<bool> so, string what)
    {
        var until = DateTime.UtcNow + Patience;

        while (!so())
        {
            Assert.True(DateTime.UtcNow < until, $"never saw {what}:{Environment.NewLine}{Text()}");
            await Task.Delay(20, Ct);
        }
    }

    private async Task StartedAndHeldAsync(NodeCatalogue catalogue)
    {
        foreach (var role in _identities.Keys)
        {
            await NodeCommand.StartAsync(
                new Wire.StartAgent { Agent = role + "@m1", Because = "work" }, catalogue, "alpha", _residents, _output, Ct,
                catalogueFile: Registry);
            await UntilAsync(
                () => Text().Contains($"{role}@m1: its runner cannot take turns: nobody is signed in", StringComparison.Ordinal),
                role + " held");
        }
    }

    private Task RestartBillingAsync(NodeCatalogue catalogue) =>
        NodeCommand.StopAsync(
            new Wire.StopAgent { Agent = "billing@m1", Because = "again", Restart = true },
            catalogue, "alpha", _residents, _output, Ct);

    private async Task EndedAsync()
    {
        foreach (var resident in _residents.Values)
        {
            await resident.DisposeAsync();
        }
    }

    private NodeCatalogue Catalogued(params string[] roles)
    {
        var stub = Path.Combine(_root, "stub.ps1");

        File.WriteAllLines(stub,
        [
            "function Say($line) { [Console]::Out.WriteLine($line); [Console]::Out.Flush() }",
            """Say '{"type":"system","subtype":"init","session_id":"s","model":"stub"}'""",
            "while ($null -ne ($line = [Console]::In.ReadLine())) {",
            "  if ((Split-Path -Leaf (Get-Location)) -eq 'orders' -and (Test-Path -LiteralPath '" + Hold + "')) {",
            "    Set-Content -LiteralPath '" + Held + "' -Value ''",
            "    while (Test-Path -LiteralPath '" + Hold + "') { Start-Sleep -Milliseconds 50 }",
            "  }",
            "  if (Test-Path -LiteralPath '" + SignedIn + "') {",
            """    Say '{"type":"assistant","message":{"content":[{"type":"text","text":"ok"}]},"parent_tool_use_id":null}'""",
            """    Say '{"type":"result","subtype":"success","is_error":false,"result":"ok","num_turns":1,"total_cost_usd":0,"permission_denials":[]}'""",
            "  } else {",
            """    Say '{"type":"assistant","message":{"model":"<synthetic>","content":[]},"parent_tool_use_id":null,"error":"authentication_failed","is_api_error_message":true}'""",
            """    Say '{"type":"result","subtype":"success","is_error":true,"result":"Please run /login","num_turns":1,"total_cost_usd":0,"permission_denials":[]}'""",
            "  }",
            "}",
            "if ((Split-Path -Leaf (Get-Location)) -eq 'orders' -and (Test-Path -LiteralPath '" + Linger + "')) {",
            "  Set-Content -LiteralPath '" + Lingering + "' -Value ''",
            "  while (Test-Path -LiteralPath '" + Linger + "') { Start-Sleep -Milliseconds 50 }",
            "}",
        ]);

        var command = "pwsh -NoProfile -NonInteractive -File \"" + stub + "\" --input-format stream-json";
        var entries = new List<string>();

        foreach (var role in roles)
        {
            var workspace = Directory.CreateDirectory(Path.Combine(_root, role)).FullName;
            var identity = _identities[role] = AgentIdentity.Mint();

            File.WriteAllText(
                Path.Combine(workspace, LaunchConfiguration.FileName),
                $$"""{ "mcpServers": {}, "{{LaunchConfiguration.IdentityMember}}": "{{identity}}" }""");

            entries.Add(
                $$"""
                "{{identity}}": {
                  "name": "{{role}}",
                  "command": {{System.Text.Json.JsonSerializer.Serialize(command)}},
                  "workspace": {{System.Text.Json.JsonSerializer.Serialize(workspace)}},
                  "projects": { "alpha": {} }
                }
                """);
        }

        File.WriteAllText(Registry, "{ \"agents\": {" + string.Join(",", entries) + "} }");

        return NodeCatalogue.ReadFrom(Registry);
    }
}
