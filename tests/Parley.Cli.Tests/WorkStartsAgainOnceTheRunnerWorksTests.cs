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
        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        var written = new StringWriter();
        var output = TextWriter.Synchronized(written);

        async Task UntilAsync(Func<bool> so, string what)
        {
            var until = DateTime.UtcNow + Patience;

            while (!so())
            {
                Assert.True(DateTime.UtcNow < until, $"never saw {what}:{Environment.NewLine}{Text()}");
                await Task.Delay(20, Ct);
            }
        }

        string Text()
        {
            lock (output)
            {
                return written.ToString();
            }
        }

        ResidentAgent? Running(string role)
        {
            Assert.True(catalogue.TryResolve(role, "alpha", out var identity, out _));

            return residents.GetValueOrDefault(identity);
        }

        try
        {
            foreach (var role in (string[])["billing", "orders", "inventory"])
            {
                await NodeCommand.StartAsync(
                    new Wire.StartAgent { Agent = role + "@m1", Because = "work" }, catalogue, "alpha", residents, output, Ct);
                await UntilAsync(
                    () => Text().Contains($"{role}@m1: its runner cannot take turns: nobody is signed in", StringComparison.Ordinal),
                    role + " held");
            }

            var (billing, orders) = (Running("billing")!, Running("orders")!);

            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = "inventory@m1", Because = "not now" }, catalogue, "alpha", residents, output, Ct);
            await UntilAsync(() => Running("inventory") is null, "inventory stopped");

            await File.WriteAllTextAsync(SignedIn, string.Empty, Ct);

            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = "billing@m1", Because = "again", Restart = true },
                catalogue, "alpha", residents, output, Ct);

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
            foreach (var resident in residents.Values)
            {
                await resident.DisposeAsync();
            }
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
            "  if (Test-Path -LiteralPath '" + SignedIn + "') {",
            """    Say '{"type":"assistant","message":{"content":[{"type":"text","text":"ok"}]},"parent_tool_use_id":null}'""",
            """    Say '{"type":"result","subtype":"success","is_error":false,"result":"ok","num_turns":1,"total_cost_usd":0,"permission_denials":[]}'""",
            "  } else {",
            """    Say '{"type":"assistant","message":{"model":"<synthetic>","content":[]},"parent_tool_use_id":null,"error":"authentication_failed","is_api_error_message":true}'""",
            """    Say '{"type":"result","subtype":"success","is_error":true,"result":"Please run /login","num_turns":1,"total_cost_usd":0,"permission_denials":[]}'""",
            "  }",
            "}",
        ]);

        var command = "pwsh -NoProfile -NonInteractive -File \"" + stub + "\" --input-format stream-json";
        var entries = new List<string>();

        foreach (var role in roles)
        {
            var workspace = Directory.CreateDirectory(Path.Combine(_root, role)).FullName;
            var identity = AgentIdentity.Mint();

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

        var path = Path.Combine(_root, "node.json");
        File.WriteAllText(path, "{ \"agents\": {" + string.Join(",", entries) + "} }");

        return NodeCatalogue.ReadFrom(path);
    }
}
