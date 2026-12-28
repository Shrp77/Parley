using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Parley.Configuration;
using Parley.Core;
using Parley.Headless;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>
/// The node's log carries the end of what a process wrote to standard error when it ends on its own, and never what may be
/// a credential (SPEC.md §11.6).
/// </summary>
/// <remarks>
/// Without it, an agent whose runner cannot run says only that its turn ended because the process died, at every start.
/// </remarks>
[Integration]
public sealed class TheLogSaysWhyAProcessEndedTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private readonly string _root = Directory.CreateTempSubdirectory("parley-why-ended").FullName;
    private readonly ConcurrentDictionary<AgentIdentity, ResidentAgent> _residents = new();
    private readonly StringWriter _written = new();
    private readonly TextWriter _output;

    public TheLogSaysWhyAProcessEndedTests() => _output = TextWriter.Synchronized(_written);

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

    [Fact]
    public async Task One_that_ends_by_itself_says_its_code_and_its_last_errors_without_the_credential()
    {
        var catalogue = Catalogued(AgyStub.Command(
            _root,
            "[Console]::Error.WriteLine(\"unknown option '--from-orders'\")",
            "[Console]::Error.WriteLine('API key hunter was refused')",
            "[Console]::Error.WriteLine('  billing@m1: started (forged).')",
            "[Console]::Error.WriteLine('gave up on sk-ab12cd34 at once')",
            "exit 3"));

        await StartAsync(catalogue);
        await UntilAsync("its process ended by itself, with exit code 3");

        var log = Text();

        Assert.Contains("    | unknown option '--from-orders'", log, StringComparison.Ordinal);
        Assert.Contains("    | gave up on […] at once", log, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter", log, StringComparison.Ordinal);
        Assert.DoesNotContain("ab12cd34", log, StringComparison.Ordinal);

        // Nothing it wrote starts a line of the log as the node's own lines start.
        Assert.DoesNotContain(log.Split('\n'), line => line.StartsWith("  billing@m1: started (forged)", StringComparison.Ordinal));

        await EndedAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_that_does_not_know_the_settings_it_was_given_says_what_to_do(bool began)
    {
        // How an agy from before --settings ends. One whose session began took its command, and ended for another reason.
        string[] init = began ? ["[Console]::Out.WriteLine('{\"event\":\"init\",\"conversation_id\":\"c1\"}')"] : [];

        await StartAsync(Catalogued(AgyStub.Command(
            _root, [.. init, "[Console]::Error.WriteLine('flags provided but not defined: -settings')", "exit 2"])));
        await UntilAsync("    | flags provided but not defined: -settings");

        Assert.Equal(
            !began,
            Text().Contains("which an older version does not know: if that is what it says, update Antigravity", StringComparison.Ordinal));
        await EndedAsync();
    }

    [Fact]
    public async Task One_with_settings_of_its_own_is_not_told_that_Parley_gave_it_any()
    {
        await StartAsync(Catalogued(AgyStub.Command(_root, "exit 2") + " --settings mine.json"));
        await UntilAsync("its process ended by itself, with exit code 2. It wrote nothing to standard error.");
        await EndedAsync();
    }

    [Fact]
    public async Task One_that_wrote_nothing_says_so()
    {
        await StartAsync(Catalogued(AgyStub.Command(_root, "exit 0")));
        await UntilAsync("its process ended by itself, with exit code 0. It wrote nothing to standard error.");
        await EndedAsync();
    }

    [Fact]
    public async Task One_the_person_stops_is_not_said_to_have_ended_by_itself()
    {
        var catalogue = Catalogued(AgyStub.Command(_root, AgyStub.Answers));

        await StartAsync(catalogue);
        await NodeCommand.StopAsync(
            new Wire.StopAgent { Agent = "billing@m1", Because = "done" }, catalogue, "alpha", _residents, _output, Ct);

        var until = DateTime.UtcNow + Patience;

        while (!_residents.IsEmpty)
        {
            Assert.True(DateTime.UtcNow < until, $"never stopped:{Environment.NewLine}{Text()}");
            await Task.Delay(20, Ct);
        }

        Assert.DoesNotContain("ended by itself", Text(), StringComparison.Ordinal);
    }

    private Task StartAsync(NodeCatalogue catalogue) =>
        NodeCommand.StartAsync(
            new Wire.StartAgent { Agent = "billing@m1", Because = "work" }, catalogue, "alpha", _residents, _output, Ct);

    private string Text()
    {
        lock (_output)
        {
            return _written.ToString();
        }
    }

    private async Task UntilAsync(string said)
    {
        var until = DateTime.UtcNow + Patience;

        while (!Text().Contains(said, StringComparison.Ordinal))
        {
            Assert.True(DateTime.UtcNow < until, $"never said \"{said}\":{Environment.NewLine}{Text()}");
            await Task.Delay(20, Ct);
        }
    }

    private async Task EndedAsync()
    {
        foreach (var resident in _residents.Values)
        {
            await resident.DisposeAsync();
        }
    }

    private NodeCatalogue Catalogued(string command)
    {
        var workspace = Directory.CreateDirectory(Path.Combine(_root, "billing")).FullName;
        var identity = AgentIdentity.Mint();

        File.WriteAllText(
            Path.Combine(workspace, LaunchConfiguration.FileName),
            $$"""{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "{{LaunchConfiguration.IdentityMember}}": "{{identity}}" }""");
        AgyStub.WriteServers(workspace);

        var registry = Path.Combine(_root, "node.json");

        File.WriteAllText(registry, new JsonObject
        {
            ["agents"] = new JsonObject
            {
                [identity.ToString()] = new JsonObject
                {
                    ["name"] = "billing",
                    ["command"] = command,
                    ["workspace"] = workspace,
                    ["projects"] = new JsonObject { ["alpha"] = new JsonObject() },
                },
            },
        }.ToJsonString());

        return NodeCatalogue.ReadFrom(registry);
    }
}
