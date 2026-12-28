using System.Collections.Concurrent;
using System.Text.Json;
using Parley.Configuration;
using Parley.Core;
using Parley.Headless;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>
/// That an agent Antigravity runs is not started where its <c>.agents/mcp_config.json</c> gives it no Parley tools, and is
/// said to be not set up, as one with no <c>.mcp.json</c> is (SPEC.md §4.1.2, §11.6).
/// </summary>
[Integration]
public sealed class AnAntigravityAgentWithNoServersIsNotStartedTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("parley-no-servers").FullName;
    private readonly AgentIdentity _identity = AgentIdentity.Mint();
    private readonly ConcurrentDictionary<AgentIdentity, ResidentAgent> _residents = new();

    public AnAntigravityAgentWithNoServersIsNotStartedTests()
    {
        Directory.CreateDirectory(Checkout);
        WriteLaunch("""{ "parley": { "command": "parley-mcp" } }""");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AgentName Billing => AgentName.Create("billing@" + NodeCatalogue.Machine);

    private string Checkout => Path.Combine(_root, "billing");

    private string Registry => Path.Combine(_root, NodeCatalogue.DefaultFileName);

    private string Servers => Path.Combine(Checkout, ".agents", "mcp_config.json");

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
    [InlineData(null, SetupProblemKind.FileMissing, "")]
    [InlineData("", SetupProblemKind.FileUnreadable, "")]
    [InlineData("{ not json", SetupProblemKind.FileUnreadable, "")]
    [InlineData("[]", SetupProblemKind.FileUnreadable, "no parley server")]
    [InlineData("{}", SetupProblemKind.FileUnreadable, "no parley server")]
    [InlineData("""{ "mcpServers": [] }""", SetupProblemKind.FileUnreadable, "no parley server")]
    [InlineData("""{ "mcpServers": { "other": { "command": "parley-mcp" } } }""", SetupProblemKind.FileUnreadable, "no parley server")]
    [InlineData("""{ "mcpServers": { "parley": "parley-mcp" } }""", SetupProblemKind.FileUnreadable, "no parley server")]
    [InlineData("""{ "mcpServers": { "parley": { "command": " " } } }""", SetupProblemKind.FileUnreadable, "no parley server")]
    [InlineData("""{ "mcpServers": { "parley": { "command": 1 } } }""", SetupProblemKind.FileUnreadable, "no parley server")]
    public async Task It_is_held_for_that_file_and_started_once_it_is_right(string? held, SetupProblemKind kind, string detail)
    {
        Enrol(AgyStub.Command(_root, AgyStub.Answers));
        AgyStub.WriteServers(Checkout);

        if (held is null)
        {
            File.Delete(Servers);
        }
        else
        {
            await File.WriteAllTextAsync(Servers, held, Ct);
        }

        try
        {
            var said = await StartAsync();

            Assert.Contains("not started: " + Client.Views.SetupHolds.Reason(kind), said, StringComparison.Ordinal);
            Assert.Contains("mcp_config.json", said, StringComparison.Ordinal);
            Assert.Empty(_residents);

            var problem = RunnerServers.Problem(Servers, "billing");

            Assert.Equal(kind, problem?.Kind);
            Assert.Equal("billing", problem?.CalledThere);
            Assert.Contains(detail, problem?.Detail, StringComparison.Ordinal);

            AgyStub.WriteServers(Checkout);

            Assert.Contains(": started (", await StartAsync(), StringComparison.Ordinal);
        }
        finally
        {
            await EndedAsync();
        }
    }

    [Fact]
    public void A_file_another_program_has_open_is_said_to_be_held_and_not_to_be_wrong()
    {
        AgyStub.WriteServers(Checkout);

        using (new FileStream(Servers, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(SetupProblemKind.FileHeld, RunnerServers.Problem(Servers)?.Kind);
        }

        Assert.Null(RunnerServers.Problem(Servers));
    }

    [Fact]
    public async Task One_whose_agents_folder_is_not_there_is_held_too()
    {
        Enrol(AgyStub.Command(_root, AgyStub.Answers));

        Assert.Contains("its setup file is missing", await StartAsync(), StringComparison.Ordinal);
        Assert.Empty(_residents);
    }

    [Fact]
    public async Task One_that_Claude_Code_runs_is_not_asked_for_that_file()
    {
        Enrol(StandingAgent.Recording(Path.Combine(_root, "launched.txt"), 1));

        try
        {
            Assert.Contains(": started (", await StartAsync(), StringComparison.Ordinal);
        }
        finally
        {
            await EndedAsync();
        }
    }

    [Fact]
    public async Task One_started_with_its_own_file_right_has_its_tools_whatever_the_other_file_starts()
    {
        // Antigravity never reads the servers in .mcp.json, so this process has Parley's tools and needs no restart for them.
        Enrol(AgyStub.Command(_root, AgyStub.Answers));
        AgyStub.WriteServers(Checkout);
        WriteLaunch("{}");

        try
        {
            _ = await StartAsync();
            var first = Assert.Single(_residents).Value;

            WriteLaunch("""{ "parley": { "command": "parley-mcp" } }""");
            var given = first.ResultsGiven;

            _ = await StartAsync();
            await UntilAsync(() => first.ResultsGiven > given || !first.IsAlive);

            Assert.True(first.IsAlive, "a process that had its tools was ended to give it them");
            Assert.Same(first, Assert.Single(_residents).Value);
        }
        finally
        {
            await EndedAsync();
        }
    }

    private void WriteLaunch(string servers) => File.WriteAllText(
        Path.Combine(Checkout, LaunchConfiguration.FileName),
        $$"""{ "mcpServers": {{servers}}, "{{LaunchConfiguration.IdentityMember}}": "{{_identity}}" }""");

    private void Enrol(string command) => File.WriteAllText(
        Registry,
        $$"""
        {
          "agents": {
            "{{_identity}}": {
              "name": "billing",
              "command": {{JsonSerializer.Serialize(command)}},
              "workspace": {{JsonSerializer.Serialize(Checkout)}},
              "projects": { "alpha": {} }
            }
          }
        }
        """);

    private async Task<string> StartAsync()
    {
        var said = new StringWriter();

        await NodeCommand.StartAsync(
            new Wire.StartAgent { Agent = Billing.Value, Because = "asked", Identity = _identity.ToString() },
            NodeCatalogue.ReadFrom(Registry), "alpha", _residents, said, Ct, catalogueFile: Registry);

        return said.ToString();
    }

    private static async Task UntilAsync(Func<bool> happened)
    {
        for (var tries = 0; !happened(); tries++)
        {
            Assert.True(tries < 600, "it did not happen in a minute");
            await Task.Delay(100, Ct);
        }
    }

    private async Task EndedAsync()
    {
        foreach (var resident in _residents.Values)
        {
            await resident.DisposeAsync();
        }
    }
}
