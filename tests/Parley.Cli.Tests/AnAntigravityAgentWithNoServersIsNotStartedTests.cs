using System.Collections.Concurrent;
using System.Text;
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

        // Never this machine's own.
        NodeCommand.SetupsOf(_residents).Home = () => _root;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AgentName Billing => AgentName.Create("billing@" + NodeCatalogue.Machine);

    private string Checkout => Path.Combine(_root, "billing");

    private string Registry => Path.Combine(_root, NodeCatalogue.DefaultFileName);

    private string Settings => Path.Combine(_root, ".gemini", "antigravity-cli", "settings.json");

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
    public async Task It_is_held_while_its_runner_would_drop_the_persons_rules_and_started_once_the_file_is_right()
    {
        Enrol(AgyStub.Command(_root, AgyStub.Answers));
        AgyStub.WriteServers(Checkout);
        await WriteSettingsAsync("""
            {
              "agentMode": ""
              "permissions": { "allow": ["mcp(parley/*)"] }
            }
            """);

        try
        {
            var said = await StartAsync();

            Assert.Contains("not started: Antigravity’s settings file can’t be used", said, StringComparison.Ordinal);
            Assert.Contains("settings.json", said, StringComparison.Ordinal);
            Assert.Empty(_residents);

            await WriteSettingsAsync("""{ "agentMode": "", "permissions": { "allow": ["mcp(parley/*)"] } }""");

            said = await StartAsync();

            Assert.Contains(": started (", said, StringComparison.Ordinal);
            Assert.DoesNotContain("without asking", said, StringComparison.Ordinal);
        }
        finally
        {
            await EndedAsync();
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("""{ "agentMode": "auto" }""")]
    [InlineData("""{ "agentMode": "", "agentMode": "auto" }""")]
    [InlineData("""{ "AgentMode": "" }""")]
    [InlineData("""{ "agentMode": "\uD800" }""")]
    public async Task One_whose_settings_do_not_choose_request_review_starts_and_that_is_said(string? settings)
    {
        Enrol(AgyStub.Command(_root, AgyStub.Answers));
        AgyStub.WriteServers(Checkout);

        if (settings is not null)
        {
            await WriteSettingsAsync(settings);
        }

        try
        {
            var said = await StartAsync();

            Assert.Contains(": started (", said, StringComparison.Ordinal);
            Assert.Contains("so it may run commands without asking", said, StringComparison.Ordinal);
        }
        finally
        {
            await EndedAsync();
        }
    }

    [Fact]
    public async Task One_that_Claude_Code_runs_is_started_whatever_Antigravitys_settings_hold()
    {
        Enrol(StandingAgent.Recording(Path.Combine(_root, "launched.txt"), 1));
        await WriteSettingsAsync("{ not json");

        try
        {
            Assert.Contains(": started (", await StartAsync(), StringComparison.Ordinal);
        }
        finally
        {
            await EndedAsync();
        }
    }

    [Theory]
    [InlineData("{\n  \"agentMode\": \"\"\n  \"permissions\": {}\n}", "line 3")]
    [InlineData("{ \"permissions\": { \"allow\": [\"write_file(C:\\src\\orders)\"] } }", "line 1")]
    [InlineData("", "line 1")]
    [InlineData("[]", "no settings")]
    [InlineData("""{ "permis\uD800ns1": {}, "agentMode": "" }""", "not valid Unicode")]
    [InlineData("{ // mine\n  \"agentMode\": \"\"\n}", "line 1")]
    [InlineData("""{ "permissions": { "allow": ["mcp(parley/*)",] } }""", "line 1")]
    [InlineData("""{ "agentMode": "", "permissions": "all" }""", "\"permissions\" has to be a group")]
    [InlineData("""{ "agentMode": "", "permissions": { "allow": "all", "deny": ["command(rm)"] } }""", "\"allow\" under")]
    [InlineData("""{ "agentMode": "", "permissions": { "allow": [], "deny": "all" } }""", "\"deny\" under")]
    [InlineData("""{ "agentMode": "", "permissions": { "allow": [], "ask": "all" } }""", "\"ask\" under")]
    [InlineData("""{ "agentMode": "", "permissions": { "allow": ["mcp(parley/*)", 5] } }""", "\"allow\" under")]
    [InlineData("""{ "agentMode": "", "Permissions": { "deny": ["command(rm)"] } }""", "small letters")]
    [InlineData("""{ "permissions": { "allow": [] }, "Permissions": { "deny": ["command(rm)"] } }""", "small letters")]
    [InlineData("""{ "Permissions": { "deny": ["command(rm)"] }, "permissions": { "allow": [] } }""", "small letters")]
    [InlineData("""{ "agentMode": "", "permissions": { "allow": [], "Deny": "all" } }""", "\"deny\" under")]
    public async Task What_is_wrong_with_the_settings_is_said_by_its_line(string held, string where)
    {
        await WriteSettingsAsync(held);

        var (problem, may) = RunnerSettings.Read(Settings, "agy", "billing");

        Assert.Equal(SetupProblemKind.RunnerSettingsUnreadable, problem?.Kind);
        Assert.Equal("billing", problem?.CalledThere);
        Assert.Contains(where, problem?.Detail, StringComparison.Ordinal);
        Assert.False(may);
    }

    [Theory]
    [InlineData("agy", true)]
    [InlineData("agy --mode default", false)]
    [InlineData("agy --mode=default", false)]
    [InlineData("agy --settings C:/rules.json", false)]
    public async Task A_command_that_chooses_for_itself_is_not_judged_by_the_file(string command, bool may)
    {
        Assert.Equal((null, may), RunnerSettings.Read(Settings, command));

        await WriteSettingsAsync("{}");

        Assert.Equal((null, may), RunnerSettings.Read(Settings, command));
    }

    [Fact]
    public async Task Settings_saved_with_a_byte_order_mark_are_read_and_ones_another_program_holds_are_not_said_to_be_wrong()
    {
        await WriteSettingsAsync("\uFEFF{ \"agentMode\": \"\" }");

        Assert.Equal((null, false), RunnerSettings.Read(Settings));

        foreach (var wide in new[] { Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            await File.WriteAllTextAsync(Settings, "{ \"agentMode\": \"\" }", wide, TestContext.Current.CancellationToken);
            Assert.Contains("not saved as UTF-8", RunnerSettings.Read(Settings).Problem?.Detail, StringComparison.Ordinal);
        }

        foreach (var losesNoRule in new[]
        {
            """{ "agentMode": "", "permissions": null }""",
            """{ "agentMode": "", "Permissions": null }""",
            """{ "agentMode": "", "Permissions": {} }""",
            """{ "agentMode": "", "permissions": { "allow": null, "Deny": ["command(rm)"] } }""",
        })
        {
            await File.WriteAllTextAsync(Settings, losesNoRule, TestContext.Current.CancellationToken);
            Assert.True(RunnerSettings.Read(Settings) == (null, false), losesNoRule);
        }

        await File.WriteAllTextAsync(Settings, new string(' ', StrictJson.MostBytes + 1), TestContext.Current.CancellationToken);
        Assert.Contains("1 MiB", RunnerSettings.Read(Settings).Problem?.Detail, StringComparison.Ordinal);

        using (new FileStream(Settings, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(SetupProblemKind.FileHeld, RunnerSettings.Read(Settings).Problem?.Kind);
        }
    }

    [Fact]
    public void Only_Antigravitys_settings_are_looked_for()
    {
        Assert.Equal(Settings, RunnerSettings.FileOf("agy", _root));
        Assert.Null(RunnerSettings.FileOf("claude", _root));
        Assert.Null(RunnerSettings.FileOf(null, _root));
        Assert.Null(RunnerSettings.FileOf("agy", null));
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

    private async Task WriteSettingsAsync(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Settings)!);
        await File.WriteAllTextAsync(Settings, text, Ct);
    }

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
