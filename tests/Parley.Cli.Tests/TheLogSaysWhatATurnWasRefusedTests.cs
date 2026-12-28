using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Parley.Configuration;
using Parley.Core;
using Parley.Headless;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>That the node's log names the kind of tool a turn was refused, and nothing of the call.</summary>
/// <remarks>
/// Antigravity calls a turn that ended at a refused tool a success, so without this the log says nothing of it. The lines are
/// those <c>agy</c> 1.6.4 wrote, shortened.
/// </remarks>
[Integration]
public sealed class TheLogSaysWhatATurnWasRefusedTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("parley-what-refused").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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

    [Theory]
    [InlineData("SUCCESS", "billing@m1: turn ended after ")]
    [InlineData("ERROR", "billing@m1: turn ended without finishing")]
    public async Task A_refused_command_is_named_by_its_kind_and_not_by_its_line(string status, string opening)
    {
        const string Step = """{"event":"step_update","step_update":{"step_index":2,"state":"ERROR","step_type":"tool","tool_name":"run_command","tool_info":{"name":"run_command","parameters":{"CommandLine":"git push https://hunter2@host"},"error":{"type":"TOOL_ERROR","message":"permission check failed for unsandboxed \"git push https://hunter2@host\": user denied permission to run command:\ngit push https://hunter2@host"}}}}""";
        var result = """{"event":"result","result":{"status":"STATUS","response":"","num_turns":1,"denied_actions":[{"action":"command","display_name":"Bash"}]}}"""
            .Replace("STATUS", status, StringComparison.Ordinal);
        var command = AgyStub.Command(
            _root,
            "function Say($line) { [Console]::Out.WriteLine($line); [Console]::Out.Flush() }",
            """Say '{"event":"init","conversation_id":"c","init":{}}'""",
            "while ($null -ne ($line = [Console]::In.ReadLine())) {",
            $"  Say '{Step}'",
            $"  Say '{result}'",
            "}");
        var identity = AgentIdentity.Mint();
        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        var written = new StringWriter();
        var output = TextWriter.Synchronized(written);

        await using var agent = ResidentAgent.Start(
            AgentName.Create("billing@m1"), InvocationCommand.Parse(command), _root, TimeProvider.System);

        residents[identity] = agent;

        await NodeCommand.TurnAsync(
            new Wire.GiveTurn { Agent = "billing@m1", Because = "a Request arrived" }, Catalogued(identity, command), "alpha", residents,
            output, Ct);

        string Log()
        {
            lock (output)
            {
                return written.ToString();
            }
        }

        for (var until = DateTime.UtcNow.AddSeconds(60); !Log().Contains("refused", StringComparison.Ordinal);)
        {
            Assert.True(DateTime.UtcNow < until, $"never said:{Environment.NewLine}{Log()}");
            await Task.Delay(20, Ct);
        }

        Assert.Contains(opening, Log(), StringComparison.Ordinal);
        Assert.Contains("1 permission(s) refused (command)", Log(), StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", Log(), StringComparison.Ordinal);
        Assert.DoesNotContain("git push", Log(), StringComparison.Ordinal);
    }

    private NodeCatalogue Catalogued(AgentIdentity identity, string command)
    {
        var registry = Path.Combine(_root, "node.json");

        File.WriteAllText(registry, new JsonObject
        {
            ["agents"] = new JsonObject
            {
                [identity.ToString()] = new JsonObject
                {
                    ["name"] = "billing",
                    ["command"] = command,
                    ["workspace"] = _root,
                    ["projects"] = new JsonObject { ["alpha"] = new JsonObject() },
                },
            },
        }.ToJsonString());

        return NodeCatalogue.ReadFrom(registry);
    }
}
