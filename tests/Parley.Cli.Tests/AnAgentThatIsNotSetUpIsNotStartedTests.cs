using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Grpc.Net.Client;
using Parley.Client;
using Parley.Configuration;
using Parley.Core;
using Parley.Headless;
using Parley.Mcp;
using Parley.Store;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>
/// That a node reads a checkout by the rule its own adapter does, spends no turn on one whose tools would have no name, and says
/// why (feature 065, SPEC.md §11.6).
/// </summary>
/// <remarks>
/// The case it is for: a move nobody committed, undone by a checkout. The agent was started at every wake for two days, ran a
/// turn its tools refused, and ended cleanly, so nothing said anything was wrong.
/// </remarks>
[Integration]
public sealed class AnAgentThatIsNotSetUpIsNotStartedTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-setup-" + Path.GetRandomFileName());
    private readonly AgentIdentity _identity = AgentIdentity.Mint();

    public AnAgentThatIsNotSetUpIsNotStartedTests() => Directory.CreateDirectory(Checkout);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AgentName Billing => AgentName.Create("billing@" + NodeCatalogue.Machine);

    private string Checkout => Path.Combine(_root, "billing");

    private string File_ => Path.Combine(Checkout, LaunchConfiguration.FileName);

    private string Registry => Path.Combine(_root, NodeCatalogue.DefaultFileName);

    private string Evidence => Path.Combine(_root, "launched.txt");

    private string Right => $$"""
        { "mcpServers": { "parley": { "command": "parley-mcp" } }, "{{LaunchConfiguration.IdentityMember}}": "{{_identity}}" }
        """;

    private string Old => With("""{ "PARLEY_AGENT": "billing", "PARLEY_PROJECT": "alpha" }""");

    public void Dispose()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                // Git marks its objects read-only, and Windows does not delete those.
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private string With(string env) => $$"""
        {
          "mcpServers": { "parley": { "command": "parley-mcp", "env": {{env}} } },
          "{{LaunchConfiguration.IdentityMember}}": "{{_identity}}"
        }
        """;

    private void Enrol(string? workspace = null) => File.WriteAllText(
        Registry,
        $$"""
        {
          "agents": {
            "{{_identity}}": {
              "name": "billing",
              "command": {{JsonSerializer.Serialize(StandingAgent.Recording(Evidence, 1))}},
              "workspace": {{JsonSerializer.Serialize(workspace ?? Checkout)}},
              "projects": { "alpha": {} }
            }
          }
        }
        """);

    /// <summary>Puts the checkout in the state a reason is about.</summary>
    private void Break(SetupProblemKind kind)
    {
        Enrol();
        File.WriteAllText(File_, Right);

        switch (kind)
        {
            case SetupProblemKind.OldFormat: File.WriteAllText(File_, Old); break;
            case SetupProblemKind.FileMissing: File.Delete(File_); break;
            case SetupProblemKind.FileUnreadable: File.WriteAllText(File_, "{ not json"); break;
            case SetupProblemKind.RefusedSetting: File.WriteAllText(File_, With($$"""{ "{{NodeCatalogue.PathVariable}}": "elsewhere.json" }""")); break;
            case SetupProblemKind.SettingTwice: File.WriteAllText(File_, With("""{ "PARLEY_RESPONDER_MODEL": "a", "parley_responder_model": "b" }""")); break;
            case SetupProblemKind.NoIdentity: File.WriteAllText(File_, """{ "mcpServers": { "parley": { "command": "parley-mcp" } } }"""); break;
            case SetupProblemKind.RegistryUnreadable: File.WriteAllText(Registry, "{ not json"); break;
            case SetupProblemKind.NotEnrolled: File.WriteAllText(Registry, """{ "agents": {} }"""); break;
            case SetupProblemKind.OtherFolder: Enrol(Path.Combine(_root, "another")); break;
            default: throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    /// <summary>Whether the adapter, started in the checkout, would take no name.</summary>
    private bool AdapterRefuses()
    {
        try
        {
            return ServerOptions.Read(
                name => name switch
                {
                    NodeCatalogue.PathVariable => Registry,
                    ProjectManifest.PathVariable => _root,
                    _ => null,
                },
                Checkout).NotEnrolled is not null;
        }
        catch (InvalidOperationException)
        {
            // It does not start at all, which the agent meets as no Parley tools.
            return true;
        }
    }

    // FolderMissing is the one the adapter cannot have: it has no folder to start in.
    public static TheoryData<SetupProblemKind> Kinds =>
        [.. Enum.GetValues<SetupProblemKind>().Where(kind => kind != SetupProblemKind.FolderMissing)];

    [Theory]
    [MemberData(nameof(Kinds))]
    public void The_node_and_the_adapter_agree_on_every_reason(SetupProblemKind kind)
    {
        Break(kind);

        Assert.Equal(kind, CheckoutSetup.Read(Checkout, Registry).Wrong);
        Assert.True(AdapterRefuses());
    }

    [Fact]
    public void They_agree_on_one_that_is_set_up_even_with_no_parley_entry()
    {
        Enrol();

        // The adapter may be configured for the person rather than the repository, and takes its name all the same.
        foreach (var file in new[] { Right, $$"""{ "{{LaunchConfiguration.IdentityMember}}": "{{_identity}}" }""" })
        {
            File.WriteAllText(File_, file);

            Assert.Null(CheckoutSetup.Read(Checkout, Registry).Wrong);
            Assert.False(AdapterRefuses());
        }
    }

    private static ConcurrentDictionary<AgentIdentity, ResidentAgent> Nobody() => new();

    private async Task<string> StartAsync(ConcurrentDictionary<AgentIdentity, ResidentAgent> residents, NodeCatalogue catalogue, TurnReporter? reporter)
    {
        var said = new StringWriter();

        await NodeCommand.StartAsync(
            new Wire.StartAgent { Agent = Billing.Value, Because = "asked", Identity = _identity.ToString() },
            catalogue, "alpha", residents, said, Ct, reporter, catalogueFile: Registry);

        return said.ToString();
    }

    [Fact]
    public async Task Nothing_is_launched_the_broker_is_told_why_and_once_it_is_right_it_starts()
    {
        Break(SetupProblemKind.OldFormat);
        var catalogue = NodeCatalogue.ReadFrom(Registry);

        using var connection = ParleyDatabase.OpenInMemory();
        await new AgentRepository(connection).UpsertAsync(
            new AgentRecord(Billing, "mcp", AgentTier.Pull, null, null, null, false, AgentStatus.Active), Ct);

        await using var broker = LoopbackOperator.Start(connection);
        using var channel = GrpcChannel.ForAddress(broker.Address);
        var nodes = new Wire.Nodes.NodesClient(channel);
        using var join = nodes.Join(
            new Wire.JoinRequest
            {
                ProtocolVersion = Parley.Core.ProtocolVersion.Current, Machine = NodeCatalogue.Machine, StartableRoles = { "billing" }, ReportsTurns = true,
            },
            cancellationToken: Ct);
        Assert.True(await join.ResponseStream.MoveNext(Ct), "the node was not acknowledged");

        var reporter = new TurnReporter(nodes, NodeCatalogue.Machine, TextWriter.Null);
        var residents = Nobody();

        var said = await StartAsync(residents, catalogue, reporter);

        Assert.Contains("not started: its setup is out of date", said, StringComparison.Ordinal);
        Assert.Empty(residents);
        Assert.False(File.Exists(Evidence), "a process was started for a checkout whose tools would refuse it");

        var row = Assert.Single(await new BrokerClient(broker.Operators).RegistryAsync(Ct), agent => agent.Name == Billing);
        Assert.Equal(SetupProblemKind.OldFormat, row.Turns?.Setup?.Kind);
        Assert.EndsWith(LaunchConfiguration.FileName, row.Turns?.Setup?.Path, StringComparison.Ordinal);

        // Said once in the node's log, however many messages arrive.
        Assert.Empty(await StartAsync(residents, catalogue, reporter));

        await File.WriteAllTextAsync(File_, Right, Ct);
        said = await StartAsync(residents, catalogue, reporter);

        try
        {
            Assert.Contains(": started (", said, StringComparison.Ordinal);
            Assert.Null((await new BrokerClient(broker.Operators).RegistryAsync(Ct)).Single(agent => agent.Name == Billing).Turns?.Setup);
        }
        finally
        {
            foreach (var resident in residents.Values)
            {
                await resident.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task A_setup_put_right_is_seen_without_anybody_asking_for_a_start()
    {
        Break(SetupProblemKind.OldFormat);
        var told = new List<SetupStanding>();
        var watch = new SetupWatch(
            TimeProvider.System,
            (_, standing) =>
            {
                told.Add(standing);

                return Task.CompletedTask;
            },
            () => false,
            (_, _) => Task.FromResult(false));

        var (first, newly) = await watch.LookAsync(_identity, Registry, Checkout, Ct);
        Assert.Equal(SetupProblemKind.OldFormat, first.Problem?.Kind);
        Assert.True(newly);

        // Nothing changed, so nothing is said.
        await watch.LookAgainAsync();
        Assert.Empty(told);

        await File.WriteAllTextAsync(File_, Right, Ct);
        await watch.LookAgainAsync();

        var cleared = Assert.Single(told);
        Assert.Null(cleared.Problem);
        Assert.False(cleared.Starting);
        Assert.True(cleared.Sequence > first.Sequence);
        Assert.Null(watch.Standing(_identity));
    }

    /// <summary>A clock on which a wait passes a hundred times sooner.</summary>
    private sealed class Quick : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            System.CreateTimer(callback, state, dueTime / 100, period);
    }

    [Fact]
    public async Task The_node_reads_it_again_by_itself_with_no_project_joined()
    {
        Break(SetupProblemKind.OldFormat);
        var cleared = new TaskCompletionSource<SetupStanding>(TaskCreationOptions.RunContinuationsAsynchronously);
        var watch = new SetupWatch(
            new Quick(),
            (agent, standing) =>
            {
                if (agent == _identity && standing.Problem is null)
                {
                    _ = cleared.TrySetResult(standing);
                }

                return Task.CompletedTask;
            },
            () => false,
            (_, _) => Task.FromResult(false));

        _ = await watch.LookAsync(_identity, Registry, Checkout, Ct);
        await Task.Delay(300, Ct);
        Assert.NotNull(watch.Standing(_identity));

        await File.WriteAllTextAsync(File_, Right, Ct);

        Assert.False((await cleared.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct)).Starting);
    }

    [Fact]
    public async Task One_the_person_took_out_of_every_project_is_let_go()
    {
        Break(SetupProblemKind.OldFormat);
        var watch = new SetupWatch(TimeProvider.System, (_, _) => Task.CompletedTask, () => false, (_, _) => Task.FromResult(false));
        _ = await watch.LookAsync(_identity, Registry, Checkout, Ct);

        await File.WriteAllTextAsync(Registry, (await File.ReadAllTextAsync(Registry, Ct)).Replace("\"alpha\": {}", "", StringComparison.Ordinal), Ct);
        await watch.LookAgainAsync();

        Assert.Null(watch.Standing(_identity));
    }

    [Fact]
    public async Task One_whose_folder_moved_is_started_where_the_registry_has_it_now()
    {
        Enrol();
        await File.WriteAllTextAsync(File_, Right, Ct);

        // The node's own copy, read before the person enrolled it where it is now.
        var before = NodeCatalogue.ReadFrom(Registry);
        var moved = Path.Combine(_root, "moved");
        Directory.Move(Checkout, moved);
        Enrol(moved);

        var residents = Nobody();

        try
        {
            Assert.Contains(": started (", await StartAsync(residents, before, null), StringComparison.Ordinal);
            Assert.True(Assert.Single(residents).Value.IsAlive);
        }
        finally
        {
            foreach (var resident in residents.Values)
            {
                await resident.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task A_restart_leaves_a_working_process_running_when_the_next_one_could_not_work()
    {
        Enrol();
        await File.WriteAllTextAsync(File_, Right, Ct);
        var catalogue = NodeCatalogue.ReadFrom(Registry);
        var residents = Nobody();
        _ = await StartAsync(residents, catalogue, null);
        var working = Assert.Single(residents).Value;

        try
        {
            await File.WriteAllTextAsync(File_, Old, Ct);
            var said = new StringWriter();
            await NodeCommand.StopAsync(
                new Wire.StopAgent { Agent = Billing.Value, Identity = _identity.ToString(), Restart = true, Because = "asked" },
                catalogue, "alpha", residents, said, Ct, null, Registry);
            await Task.Delay(1000, Ct);

            Assert.Contains("not restarted, and left running: its setup is out of date", said.ToString(), StringComparison.Ordinal);
            Assert.Same(working, Assert.Single(residents).Value);
            Assert.True(working.IsAlive);
        }
        finally
        {
            foreach (var resident in residents.Values)
            {
                await resident.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task A_restart_asked_while_a_stop_waits_takes_its_place_and_is_not_said_to_leave_it_running()
    {
        Enrol();
        await File.WriteAllTextAsync(File_, Right, Ct);
        var catalogue = NodeCatalogue.ReadFrom(Registry);
        var residents = Nobody();
        _ = await StartAsync(residents, catalogue, null);
        var said = new StringWriter();
        Task EndAsync(bool restart) => NodeCommand.StopAsync(
            new Wire.StopAgent { Agent = Billing.Value, Identity = _identity.ToString(), Restart = restart, Because = "asked" },
            catalogue, "alpha", residents, said, Ct, null, Registry);

        try
        {
            // Its turn is still running, so the stop waits for it.
            await EndAsync(restart: false);
            await File.WriteAllTextAsync(File_, Old, Ct);
            await EndAsync(restart: true);

            Assert.DoesNotContain("left running", said.ToString(), StringComparison.Ordinal);
            Assert.Contains("a restart is what is done", said.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            foreach (var resident in residents.Values)
            {
                await resident.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task A_file_caught_part_way_through_being_written_is_no_reason()
    {
        Break(SetupProblemKind.FileUnreadable);
        var watch = new SetupWatch(TimeProvider.System, (_, _) => Task.CompletedTask, () => false, (_, _) => Task.FromResult(false));

        var looking = watch.LookAsync(_identity, Registry, Checkout, Ct);
        await File.WriteAllTextAsync(File_, Right, Ct);

        Assert.Null((await looking).Standing.Problem);
    }

    [Fact]
    public async Task A_commit_that_can_undo_a_setup_says_nothing_of_one_that_is_wrong_already()
    {
        Break(SetupProblemKind.RefusedSetting);
        var told = new List<SetupStanding>();
        var watch = new SetupWatch(
            TimeProvider.System, (_, standing) => { told.Add(standing); return Task.CompletedTask; }, () => false, (_, _) => Task.FromResult(true));

        // Read wrong, so neither the note nor that the setup is right is said of it.
        await watch.LookAtCommitsAsync(Registry, [(_identity, Checkout)]);
        Assert.Empty(told);
        Assert.Null(watch.Standing(_identity));
    }

    [Fact]
    public async Task One_that_works_is_given_its_turn_whatever_its_file_says_now()
    {
        Enrol();
        await File.WriteAllTextAsync(File_, Right, Ct);
        var catalogue = NodeCatalogue.ReadFrom(Registry);
        var residents = Nobody();
        _ = await StartAsync(residents, catalogue, null);
        var working = Assert.Single(residents).Value;

        try
        {
            // Asked for by a project it is not attached in, which is how a live process is asked to start.
            await File.WriteAllTextAsync(File_, Old, Ct);
            var said = await StartAsync(residents, catalogue, null);

            Assert.DoesNotContain("out of date", said, StringComparison.Ordinal);
            Assert.Same(working, Assert.Single(residents).Value);
            Assert.True(working.IsAlive);
        }
        finally
        {
            await working.DisposeAsync();
        }
    }

    [Fact]
    public async Task Two_agents_in_one_folder_are_told_apart()
    {
        Break(SetupProblemKind.NotEnrolled);
        Enrol();
        var watch = new SetupWatch(TimeProvider.System, (_, _) => Task.CompletedTask, () => false, (_, _) => Task.FromResult(false));

        // The checkout works, as billing: another agent asked for there would be answered by billing's tools.
        Assert.Equal(SetupProblemKind.OtherFolder, (await watch.LookAsync(AgentIdentity.Mint(), Registry, Checkout, Ct)).Standing.Problem?.Kind);
    }

    private async Task<bool> GitAsync(params string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = Checkout, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };

        foreach (var argument in (string[])["-c", "user.name=t", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false", .. arguments])
        {
            start.ArgumentList.Add(argument);
        }

        using var git = Process.Start(start)!;
        await git.WaitForExitAsync(Ct);

        return git.ExitCode == 0;
    }

    [Fact]
    public async Task A_committed_file_is_read_as_git_would_print_it_loose_and_packed_as_deltas()
    {
        Assert.True(await GitAsync("init", "-q"));
        var file = Path.Combine(Checkout, "long.txt");
        var lines = Enumerable.Range(0, 3000).Select(n => $"line {n} of a file long enough to be kept as a change from another").ToList();

        for (var version = 0; version < 6; version++)
        {
            lines[version * 400] = $"changed in {version}";
            await File.WriteAllTextAsync(file, string.Join('\n', lines), Ct);
            Assert.True(await GitAsync("add", "long.txt"));
            Assert.True(await GitAsync("commit", "-q", "-m", $"v{version}"));
        }

        var git = Path.Combine(Checkout, ".git");
        var head = await File.ReadAllTextAsync(Path.Combine(git, (await File.ReadAllTextAsync(Path.Combine(git, "HEAD"), Ct))[5..].Trim()), Ct);
        Assert.Equal(string.Join('\n', lines), CommittedFile.Read(Checkout, "long.txt", Ct));

        // Both ways a delta names what it is of: by its place in the pack, and by its name.
        foreach (var by in new[] { "true", "false" })
        {
            Assert.True(await GitAsync("-c", $"repack.useDeltaBaseOffset={by}", "repack", "-a", "-d", "-f", "-q"));
            Assert.Empty(Directory.GetDirectories(Path.Combine(git, "objects"), "??"));
            Assert.Equal(string.Join('\n', lines), CommittedFile.Read(Checkout, "long.txt", Ct));
            Assert.Null(CommittedFile.ReadAt(git, head.Trim(), "nothere.txt", Ct));
        }
    }

    [Fact]
    public async Task A_repository_git_would_find_for_itself_is_not_read()
    {
        // The folder is a bare repository whose commit holds the old file, beside an empty .git that git passes over.
        Break(SetupProblemKind.OldFormat);
        Assert.True(await GitAsync("init", "-q"));
        Assert.True(await GitAsync("add", LaunchConfiguration.FileName));
        Assert.True(await GitAsync("commit", "-q", "-m", "old"));

        foreach (var entry in new DirectoryInfo(Path.Combine(Checkout, ".git")).EnumerateFileSystemInfos().ToList())
        {
            var to = Path.Combine(Checkout, entry.Name);
            (entry is DirectoryInfo folder ? () => folder.MoveTo(to) : (Action)(() => ((FileInfo)entry).MoveTo(to)))();
        }

        await File.WriteAllTextAsync(File_, Right, Ct);

        Assert.False(await UncommittedMove.InAsync(Checkout, Ct));
    }

    [Fact]
    public async Task A_move_nobody_committed_is_noticed_and_a_committed_one_is_not()
    {
        Break(SetupProblemKind.OldFormat);

        // No repository at all: nothing is known, so nothing is said.
        await File.WriteAllTextAsync(File_, Right, Ct);
        Assert.False(await UncommittedMove.InAsync(Checkout, Ct));

        await File.WriteAllTextAsync(File_, Old, Ct);
        Assert.True(await GitAsync("init", "-q"));
        Assert.True(await GitAsync("add", LaunchConfiguration.FileName));
        Assert.True(await GitAsync("commit", "-q", "-m", "old"));

        // Still the old file: that is the setup being wrong, not a note.
        Assert.False(await UncommittedMove.InAsync(Checkout, Ct));

        await File.WriteAllTextAsync(File_, Right, Ct);
        Assert.True(await UncommittedMove.InAsync(Checkout, Ct));

        // Packed, and named by no loose file, it is still read.
        Assert.True(await GitAsync("gc", "-q"));
        Assert.True(await GitAsync("pack-refs", "--all"));
        Assert.True(await UncommittedMove.InAsync(Checkout, Ct));

        // The agent writes this folder, and git is never run in it: one that read this configuration would stop.
        var git = Path.Combine(Checkout, ".git");
        var configuration = await File.ReadAllTextAsync(Path.Combine(git, "config"), Ct);
        await File.WriteAllTextAsync(Path.Combine(git, "config"), "[this is not a configuration", Ct);
        Assert.True(await UncommittedMove.InAsync(Checkout, Ct));
        await File.WriteAllTextAsync(Path.Combine(git, "config"), configuration, Ct);

        // Objects this repository only borrows are not looked for where it says they are.
        var objects = Path.Combine(git, "objects");
        var elsewhere = Path.Combine(_root, "elsewhere");
        Directory.Move(objects, elsewhere);
        _ = Directory.CreateDirectory(Path.Combine(objects, "info"));
        await File.WriteAllTextAsync(Path.Combine(objects, "info", "alternates"), elsewhere.Replace('\\', '/') + "\n", Ct);
        Assert.False(await UncommittedMove.InAsync(Checkout, Ct));
        Directory.Delete(objects, recursive: true);
        Directory.Move(elsewhere, objects);
        Assert.True(await UncommittedMove.InAsync(Checkout, Ct));

        Assert.True(await GitAsync("commit", "-q", "-a", "-m", "moved"));
        Assert.False(await UncommittedMove.InAsync(Checkout, Ct));
    }
}
