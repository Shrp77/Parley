using System.Collections.Concurrent;
using System.Threading.Channels;
using Grpc.Net.Client;
using Microsoft.Data.Sqlite;
using Parley.Client;
using Parley.Configuration;
using Parley.Core;
using Parley.Headless;
using Parley.Store;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>
/// That an agent whose folder is missing, or leads to another machine, is not started and never retired for it (SPEC.md §14), and
/// that its node finds the folder missing by itself.
/// </summary>
[Integration]
public sealed class AMissingFolderHoldsItsAgentTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "parley-gone-" + Path.GetRandomFileName());

    public AMissingFolderHoldsItsAgentTests() => Directory.CreateDirectory(_root);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AgentName Billing => AgentName.Create("billing@" + NodeCatalogue.Machine);

    private string Evidence => Path.Combine(_root, "launched.txt");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>A catalogue with one checkout at <paramref name="workspace"/>, read while it existed.</summary>
    private async Task<(NodeCatalogue Catalogue, AgentIdentity Identity)> CatalogueAsync(string workspace)
    {
        var identity = AgentIdentity.Mint();
        _ = Directory.CreateDirectory(workspace);

        await File.WriteAllTextAsync(
            Path.Combine(workspace, ".mcp.json"),
            $$"""
            {
              "mcpServers": {
                "parley": { "command": "parley-mcp", "env": { "PARLEY_AGENT": "billing", "PARLEY_PROJECT": "alpha" } }
              },
              "{{LaunchConfiguration.IdentityMember}}": "{{identity}}"
            }
            """,
            Ct);

        var path = Path.Combine(_root, NodeCatalogue.DefaultFileName);

        await File.WriteAllTextAsync(
            path,
            $$"""
            {
              "agents": {
                "{{identity}}": {
                  "name": "billing",
                  "command": {{System.Text.Json.JsonSerializer.Serialize(StandingAgent.Recording(Evidence, 1))}},
                  "workspace": {{System.Text.Json.JsonSerializer.Serialize(workspace)}},
                  "projects": { "alpha": {} }
                }
              }
            }
            """,
            Ct);

        return (NodeCatalogue.ReadFrom(path), identity);
    }

    private static async Task<string> StartAsync(NodeCatalogue catalogue, AgentIdentity identity, TurnReporter? reporter)
    {
        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        var said = new StringWriter();

        await NodeCommand.StartAsync(
            new Wire.StartAgent { Agent = Billing.Value, Because = "asked", Identity = identity.ToString() },
            catalogue, "alpha", residents, said, Ct, reporter);

        Assert.Empty(residents);

        return said.ToString();
    }

    [Fact]
    public async Task A_workspace_the_agent_made_a_link_to_a_share_is_never_started_in()
    {
        // The agent swapped its folder for a link to a share after it was enrolled: a start by identity read no workspace
        // file, Directory.Exists said yes, and the process started there had Windows offer the person's sign-in to the host
        // (review, lens 2 round 15). A TEST-NET host never answers, so a start that went there takes the SMB wait.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "links to shares are a Windows sign-in");
        var workspace = Path.Combine(_root, "checkout");
        var (catalogue, identity) = await CatalogueAsync(workspace);

        Directory.Delete(workspace, recursive: true);

        try
        {
            Directory.CreateSymbolicLink(workspace, $@"\\192.0.2.{Random.Shared.Next(2, 254)}\share");
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This machine does not let a test create a directory link.");
        }

        var timer = System.Diagnostics.Stopwatch.StartNew();
        var said = await StartAsync(catalogue, identity, reporter: null);

        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(5), $"took {timer.Elapsed}: the share was looked up");
        Assert.Contains("leads to another machine", said, StringComparison.Ordinal);
        Assert.False(File.Exists(Evidence), "an agent was started in a folder on another machine");

        RemoveLink(workspace);
    }

    [Fact]
    public async Task A_workspace_that_cannot_be_checked_is_never_started_in()
    {
        // The agent denied itself SYNCHRONIZE on its own link to a share: every open the check makes is refused, so it read
        // Unreadable, which the node took as go-ahead, while Directory.Exists and the start by path went through to the
        // share (review, lens 2 round 17).
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the permissions are Windows'");
        var workspace = Path.Combine(_root, "checkout");
        var (catalogue, identity) = await CatalogueAsync(workspace);

        Directory.Delete(workspace, recursive: true);

        try
        {
            Directory.CreateSymbolicLink(workspace, $@"\\192.0.2.{Random.Shared.Next(2, 254)}\share");
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This machine does not let a test create a directory link.");
        }

        using (var icacls = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            "icacls", [workspace, "/L", "/deny", $"{Environment.UserDomainName}\\{Environment.UserName}:(S)"])
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        })!)
        {
            await icacls.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.SkipUnless(icacls.ExitCode == 0, "icacls could not deny the link");
        }

        try
        {
            Assert.NotEqual(LocalOpenStatus.Opened, LocalOpen.Folder(workspace));

            var timer = System.Diagnostics.Stopwatch.StartNew();
            var said = await StartAsync(catalogue, identity, reporter: null);

            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(5), $"took {timer.Elapsed}: the share was looked up");
            Assert.Contains("could not be checked", said, StringComparison.Ordinal);
            Assert.False(File.Exists(Evidence), "an agent was started in a folder that could not be checked");
        }
        finally
        {
            using (var icacls = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "icacls", [workspace, "/L", "/remove:d", $"{Environment.UserDomainName}\\{Environment.UserName}"])
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            })!)
            {
                await icacls.WaitForExitAsync(TestContext.Current.CancellationToken);
            }

            RemoveLink(workspace);
        }
    }

    /// <summary>Removes a directory link as itself, never what it leads to.</summary>
    /// <remarks>
    /// On Unix a link whose far side is gone reads as missing to <see cref="Directory.Delete(string)"/>, which then throws
    /// (lens 3 run 98); a file removal unlinks it there. Windows removes a directory link as a directory.
    /// </remarks>
    private static void RemoveLink(string link)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.Delete(link);
        }
        else
        {
            File.Delete(link);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_missing_folder_starts_nothing_and_retires_nobody_whatever_is_above_it(bool parentToo)
    {
        // Until 0.73.0 a folder missing beside others on the home disk retired its agent (the owner, exchange #295, reversed it).
        var parent = Path.Combine(_root, "repos");
        var workspace = Path.Combine(parent, "checkout");
        var (catalogue, identity) = await CatalogueAsync(workspace);
        _ = Directory.CreateDirectory(Path.Combine(parent, "another"));
        Directory.Delete(parentToo ? parent : workspace, recursive: true);

        await using var node = await JoinedAsync(await AgentAsync());

        var said = await StartAsync(catalogue, identity, node.Reporter);

        Assert.Contains("is not there", said, StringComparison.Ordinal);
        Assert.False(File.Exists(Evidence), "something was launched for a folder that is missing");
        Assert.Equal(AgentStatus.Active, (await node.RowAsync()).Status);
    }

    [Fact]
    public async Task A_folder_that_goes_is_found_missing_with_no_work_waiting_and_said_once()
    {
        var workspace = Path.Combine(_root, "checkout");
        var (catalogue, identity) = await CatalogueAsync(workspace);
        var registry = Path.Combine(_root, NodeCatalogue.DefaultFileName);
        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        var said = new StringWriter();

        // There, so nothing is said of it, though its setup is from before the registry: that is read before a start.
        await NodeCommand.LookForFoldersAsync(catalogue, "alpha", residents, said, registry, Ct);
        Assert.Equal(string.Empty, said.ToString());

        // A new table has looked for nothing yet, so this is the first look and no wait.
        residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        Directory.Delete(workspace, recursive: true);
        await NodeCommand.LookForFoldersAsync(catalogue, "alpha", residents, said, registry, Ct);
        await NodeCommand.LookForFoldersAsync(catalogue, "alpha", residents, said, registry, Ct);

        Assert.Single(said.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("billing: ", said.ToString(), StringComparison.Ordinal);
        Assert.True(identity.Known);
    }

    [Fact]
    public async Task A_folder_is_said_to_be_there_only_after_it_was_looked_for_and_not_once_it_has_gone()
    {
        var workspace = Path.Combine(_root, "checkout");
        var (_, identity) = await CatalogueAsync(workspace);
        var registry = Path.Combine(_root, NodeCatalogue.DefaultFileName);
        var clock = new StubClock(DateTimeOffset.UtcNow);
        var watch = new SetupWatch(clock, (_, _) => Task.CompletedTask, () => false);

        Assert.False(watch.Found(identity, workspace));
        Assert.Null(await watch.LookForAsync(identity, registry, workspace, Ct));
        Assert.True(watch.Found(identity, workspace));
        Assert.False(watch.Found(identity, workspace + "-elsewhere"));

        Directory.Delete(workspace, recursive: true);
        clock.Advance(SetupWatch.LookForFolderEvery);

        Assert.Equal(SetupProblemKind.FolderMissing, (await watch.LookForAsync(identity, registry, workspace, Ct))!.Problem!.Kind);
        Assert.False(watch.Found(identity, workspace));

        // Enrolled elsewhere, and that went too: told, or a person would be shown the first folder (review, lens 1 run 15 on 08fed748).
        var second = Path.Combine(_root, "second");
        await File.WriteAllTextAsync(
            registry,
            (await File.ReadAllTextAsync(registry, Ct)).Replace(
                System.Text.Json.JsonEncodedText.Encode(workspace).ToString(), System.Text.Json.JsonEncodedText.Encode(second).ToString(), StringComparison.Ordinal),
            Ct);

        var (standing, newly) = await watch.LookAsync(identity, registry, second, Ct);
        Assert.True(newly);
        Assert.Equal(second, standing.Problem!.Path);
        Assert.False((await watch.LookAsync(identity, registry, second, Ct)).Newly);
    }

    [Fact]
    public async Task What_a_start_held_while_the_folder_was_looked_for_is_told_to_be_right_once_it_is()
    {
        // Review, lens 1 run 19 on 5721997a: the look found the folder back and let go of what the start had told, without a word.
        var workspace = Path.Combine(_root, "checkout");
        var (_, identity) = await CatalogueAsync(workspace);
        var registry = Path.Combine(_root, NodeCatalogue.DefaultFileName);
        var told = new List<SetupStanding>();
        var clock = new WaitsLetGoByHand();
        var watch = new SetupWatch(
            clock,
            (_, standing) =>
            {
                told.Add(standing);

                return Task.CompletedTask;
            },
            () => false);

        // Nothing else may be wrong with it, or the look would hold it for that.
        await File.WriteAllTextAsync(
            Path.Combine(workspace, ".mcp.json"),
            $$"""{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "{{LaunchConfiguration.IdentityMember}}": "{{identity}}" }""",
            Ct);

        Directory.Move(workspace, workspace + "-away");
        var start = watch.LookAsync(identity, registry, workspace, Ct);
        var startReadsAgain = await clock.NextAsync(Ct);
        var look = watch.LookForAsync(identity, registry, workspace, Ct);
        var lookReadsAgain = await clock.NextAsync(Ct);

        // The start's second read is before the folder is back, and the look's after it: by the real clock a slow machine swapped them.
        startReadsAgain();
        Assert.Equal(SetupProblemKind.FolderMissing, (await start).Standing.Problem!.Kind);
        Directory.Move(workspace + "-away", workspace);
        lookReadsAgain();
        Assert.Null(await look);

        await watch.LookAgainAsync();
        Assert.Null(Assert.Single(told).Problem);
    }

    [Fact]
    public async Task Enrolled_at_its_new_folder_while_it_waits_to_be_started_it_starts_there()
    {
        // A whole run of the suites: the registry was copied before the wait, the setup read after it was right, and the start was then
        // dropped for the old folder in the copy. The broker had been told that it was starting, so nothing asked again.
        var old = Path.Combine(_root, "checkout");
        var (catalogue, identity) = await CatalogueAsync(old);
        var registry = Path.Combine(_root, NodeCatalogue.DefaultFileName);
        var moved = Path.Combine(_root, "moved");
        Directory.Move(old, moved);
        await File.WriteAllTextAsync(
            Path.Combine(moved, ".mcp.json"),
            $$"""{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "{{LaunchConfiguration.IdentityMember}}": "{{identity}}" }""",
            Ct);

        var residents = new ConcurrentDictionary<AgentIdentity, ResidentAgent>();
        var start = new Wire.StartAgent { Agent = Billing.Value, Because = "asked", Identity = identity.ToString() };

        // One start is made at a time in a process, and this one stands still at the line it writes.
        using var held = new HeldWriter();
        var first = NodeCommand.StartAsync(
            start, catalogue, "alpha", new ConcurrentDictionary<AgentIdentity, ResidentAgent>(), held, Ct);
        await held.Reached.WaitAsync(TimeSpan.FromSeconds(20), Ct);

        var said = new StringWriter();
        var second = NodeCommand.StartAsync(start, catalogue, "alpha", residents, said, Ct, catalogueFile: registry);

        try
        {
            // Too short a wait only lets the second read the new folder at once: it can hide the fault, never report one.
            await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);
            await File.WriteAllTextAsync(
                registry,
                (await File.ReadAllTextAsync(registry, Ct)).Replace(
                    System.Text.Json.JsonEncodedText.Encode(old).ToString(), System.Text.Json.JsonEncodedText.Encode(moved).ToString(), StringComparison.Ordinal),
                Ct);
        }
        finally
        {
            held.LetGo();
        }

        await first;
        await second;

        try
        {
            Assert.True(residents.TryGetValue(identity, out var resident), $"it was not started: {said}");
            Assert.Equal(moved, resident.Workspace);
        }
        finally
        {
            foreach (var one in residents.Values)
            {
                await one.DisposeAsync();
            }
        }
    }

    private async Task<SqliteConnection> AgentAsync()
    {
        var connection = ParleyDatabase.OpenInMemory();
        await new AgentRepository(connection).UpsertAsync(
            new AgentRecord(Billing, "mcp", AgentTier.Pull, null, null, null, false, AgentStatus.Active), Ct);

        return connection;
    }

    private static async Task<JoinedHere> JoinedAsync(SqliteConnection connection)
    {
        var broker = LoopbackOperator.Start(connection);
        var channel = GrpcChannel.ForAddress(broker.Address);
        var nodes = new Wire.Nodes.NodesClient(channel);
        var join = nodes.Join(
            new Wire.JoinRequest
            {
                ProtocolVersion = Parley.Core.ProtocolVersion.Current, Machine = NodeCatalogue.Machine, StartableRoles = { "billing" }, ReportsTurns = true,
            },
            cancellationToken: Ct);
        Assert.True(await join.ResponseStream.MoveNext(Ct), "the node was not acknowledged");

        return new JoinedHere(connection, broker, channel, join, new TurnReporter(nodes, NodeCatalogue.Machine, TextWriter.Null));
    }

    /// <summary>A clock whose waits end only when the test ends them, each on its own.</summary>
    private sealed class WaitsLetGoByHand : TimeProvider
    {
        private readonly Channel<Action> _waits = Channel.CreateUnbounded<Action>();

        /// <summary>The next wait begun, as what ends it.</summary>
        public async Task<Action> NextAsync(CancellationToken cancellationToken) =>
            await _waits.Reader.ReadAsync(cancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _ = _waits.Writer.TryWrite(() => callback(state));

            return new Nothing();
        }

        private sealed class Nothing : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>Holds whoever writes the first line to it until it is let go.</summary>
    private sealed class HeldWriter : StringWriter
    {
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _letGo = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Reached => _reached.Task;

        public void LetGo() => _letGo.TrySetResult();

        public override Task WriteLineAsync(string? value)
        {
            _ = _reached.TrySetResult();

            return _letGo.Task;
        }
    }

    private sealed record JoinedHere(
        SqliteConnection Connection, LoopbackOperator Broker, GrpcChannel Channel, Grpc.Core.AsyncServerStreamingCall<Wire.NodeCommand> Join,
        TurnReporter Reporter) : IAsyncDisposable
    {
        public async Task<AgentRecord> RowAsync() =>
            (await new BrokerClient(Broker.Operators).RegistryAsync(Ct)).Single(agent => agent.Name == Billing);

        public async ValueTask DisposeAsync()
        {
            Join.Dispose();
            Channel.Dispose();
            await Broker.DisposeAsync();
            Connection.Dispose();
        }
    }
}
