using System.Collections.Concurrent;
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

    // FolderMissing and FolderUnreadable the adapter cannot have, with no folder to start in; FileHeld is tried where a file can be held;
    // RunnerSettingsUnreadable is no fault of the checkout, and its adapter takes its name.
    public static TheoryData<SetupProblemKind> Kinds =>
        [.. Enum.GetValues<SetupProblemKind>().Where(kind => kind is not (SetupProblemKind.FolderMissing or SetupProblemKind.FolderUnreadable or SetupProblemKind.FileHeld
            or SetupProblemKind.RunnerSettingsUnreadable))];

    [Theory]
    [MemberData(nameof(Kinds))]
    public void The_node_and_the_adapter_agree_on_every_reason(SetupProblemKind kind)
    {
        Break(kind);

        var read = CheckoutSetup.Read(Checkout, Registry);

        Assert.Equal(kind, read.Wrong);
        Assert.True(kind != SetupProblemKind.FileUnreadable || read.Known == "billing", "the command to run needs the agent's name");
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

    [Fact]
    public void A_file_that_opens_and_cannot_be_read_is_a_reason_and_not_an_error()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The file that opens and fails to be read is Linux's.");
        Enrol();
        File.CreateSymbolicLink(File_, "/proc/self/mem");

        Assert.Equal(SetupProblemKind.FileUnreadable, CheckoutSetup.Read(Checkout, Registry).Wrong);
        Assert.True(AdapterRefuses());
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
        Assert.Equal("billing", row.Turns?.Setup?.CalledThere);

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
            () => false);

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
            () => false);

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
        var watch = new SetupWatch(TimeProvider.System, (_, _) => Task.CompletedTask, () => false);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_running_in_the_folder_it_moved_from_is_replaced_by_one_where_it_is_now(bool askedForATurn)
    {
        // A turn given to it would be work done in a folder the agent has left.
        Enrol();
        await File.WriteAllTextAsync(File_, Right, Ct);
        var before = NodeCatalogue.ReadFrom(Registry);
        var residents = Nobody();

        // Idle between turns, which the stand-in never is once it has been given one.
        var old = ResidentAgent.Start(Billing, InvocationCommand.Parse(StandingAgent.Command), Checkout, TimeProvider.System);
        residents[_identity] = old;

        var moved = Directory.CreateDirectory(Path.Combine(_root, "moved")).FullName;
        await File.WriteAllTextAsync(Path.Combine(moved, LaunchConfiguration.FileName), Right, Ct);
        Enrol(moved);
        File.SetLastWriteTimeUtc(Registry, DateTime.UtcNow - NodeCommand.OthersLetGoWithin);

        try
        {
            if (askedForATurn)
            {
                await NodeCommand.TurnAsync(
                    new Wire.GiveTurn { Agent = Billing.Value, Identity = _identity.ToString() },
                    before, "alpha", residents, new StringWriter(), Ct, catalogueFile: Registry);
            }
            else
            {
                _ = await StartAsync(residents, before, null);
            }

            // Asked again while the old one is ending, it is still one process that takes its place.
            _ = await StartAsync(residents, before, null);

            for (var tries = 0; tries < 400 && (!residents.TryGetValue(_identity, out var now) || ReferenceEquals(now, old)); tries++)
            {
                await Task.Delay(50, Ct);
            }

            var replacement = Assert.Single(residents).Value;
            Assert.Equal(moved, replacement.Workspace);
            Assert.True(replacement.IsAlive);
            Assert.False(old.IsAlive);
            Assert.Single(await LaunchesAsync());
        }
        finally
        {
            foreach (var resident in residents.Values)
            {
                await resident.DisposeAsync();
            }
        }
    }

    // The new process writes its line after the node has it, and holds the file while it does.
    private async Task<string[]> LaunchesAsync()
    {
        for (var tries = 0; ; tries++)
        {
            try
            {
                if (await File.ReadAllLinesAsync(Evidence, Ct) is { Length: > 0 } lines)
                {
                    return lines;
                }
            }
            catch (IOException) when (tries < 400)
            {
            }

            Assert.True(tries < 400, "nothing was launched");
            await Task.Delay(50, Ct);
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

            Assert.True(
                said.ToString().Contains("not restarted, and left running: its setup is out of date", StringComparison.Ordinal),
                $"the node said: {said}; the file: {await File.ReadAllTextAsync(File_, Ct)}");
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
    public async Task One_taken_out_of_the_project_while_its_start_waited_is_not_started()
    {
        Enrol();
        await File.WriteAllTextAsync(File_, Right, Ct);
        var catalogue = NodeCatalogue.ReadFrom(Registry);
        await File.WriteAllTextAsync(Registry, (await File.ReadAllTextAsync(Registry, Ct)).Replace("alpha", "beta", StringComparison.Ordinal), Ct);
        var residents = Nobody();

        Assert.Contains("no longer in this project", await StartAsync(residents, catalogue, null), StringComparison.Ordinal);
        Assert.Empty(residents);
    }

    [Fact]
    public async Task A_turn_that_waits_for_memory_outlives_a_restart_that_is_refused_and_goes_with_one_that_is_not()
    {
        Enrol();
        await File.WriteAllTextAsync(File_, Right, Ct);
        var catalogue = NodeCatalogue.ReadFrom(Registry);
        var residents = Nobody();
        _ = await StartAsync(residents, catalogue, null);
        var gate = MemoryGate.For(residents);
        gate.Read = () => new MachineMemory(1L << 30, 64L << 30);

        Task RestartAsync() => NodeCommand.StopAsync(
            new Wire.StopAgent { Agent = Billing.Value, Identity = _identity.ToString(), Restart = true, Because = "asked" },
            catalogue, "alpha", residents, new StringWriter(), Ct, null, Registry);

        try
        {
            await gate.PassAsync(
                Billing.Value, "alpha", person: false, () => Task.CompletedTask, (_, _) => Task.CompletedTask, new StringWriter(), Ct);
            _ = Assert.Single(gate.Waiting);

            await File.WriteAllTextAsync(File_, Old, Ct);
            await RestartAsync();
            _ = Assert.Single(gate.Waiting);

            await File.WriteAllTextAsync(File_, Right, Ct);
            await RestartAsync();
            Assert.Empty(gate.Waiting);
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
        var watch = new SetupWatch(TimeProvider.System, (_, _) => Task.CompletedTask, () => false);

        var looking = watch.LookAsync(_identity, Registry, Checkout, Ct);
        await File.WriteAllTextAsync(File_, Right, Ct);

        Assert.Null((await looking).Standing.Problem);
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
        var watch = new SetupWatch(TimeProvider.System, (_, _) => Task.CompletedTask, () => false);

        // The checkout works, as billing: another agent asked for there would be answered by billing's tools.
        Assert.Equal(SetupProblemKind.OtherFolder, (await watch.LookAsync(AgentIdentity.Mint(), Registry, Checkout, Ct)).Standing.Problem?.Kind);
    }

    [Fact]
    public async Task A_file_one_agent_holds_does_not_keep_another_from_being_read()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "an open that waits for another program's lock is Windows'");
        Enrol();
        await File.WriteAllTextAsync(File_, Right, Ct);
        var watch = new SetupWatch(TimeProvider.System, (_, _) => Task.CompletedTask, () => false);

        using (Holding(File_))
        {
            var held = await watch.LookAsync(_identity, Registry, Checkout, Ct).WaitAsync(TimeSpan.FromSeconds(12), Ct);
            Assert.Equal(SetupProblemKind.FileHeld, held.Standing.Problem?.Kind);
            Assert.Equal(File_, held.Standing.Problem?.Path);

            // Moved meanwhile, it is read where it is now, and the file it left behind does not hold it up.
            var moved = Directory.CreateDirectory(Path.Combine(_root, "moved")).FullName;
            await File.WriteAllTextAsync(Path.Combine(moved, LaunchConfiguration.FileName), Right, Ct);
            Enrol(moved);
            Assert.Null((await watch.LookAsync(_identity, Registry, Checkout, Ct)).Standing.Problem);
            Enrol();
        }

        // Let go, it is read again.
        for (var tries = 0; tries < 50 && (await watch.LookAsync(_identity, Registry, Checkout, Ct)).Standing.Problem is not null; tries++)
        {
            await Task.Delay(50, Ct);
        }

        Assert.Null((await watch.LookAsync(_identity, Registry, Checkout, Ct)).Standing.Problem);
    }

    [Fact]
    public async Task The_file_said_to_be_held_is_the_one_that_is()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "an open that waits for another program's lock is Windows'");
        Enrol();
        await File.WriteAllTextAsync(File_, Right, Ct);

        using (Holding(Registry))
        {
            var watch = new SetupWatch(TimeProvider.System, (_, _) => Task.CompletedTask, () => false);
            var problem = (await watch.LookAsync(_identity, Registry, Checkout, Ct)).Standing.Problem;
            Assert.Equal((SetupProblemKind.FileHeld, Registry), (problem?.Kind, problem?.Path));
        }

        // Opened by a program that shares it with nobody, which the adapter meets too.
        foreach (var file in new[] { File_, Registry })
        {
            using var alone = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
            var setup = CheckoutSetup.Read(Checkout, Registry);
            Assert.Equal((SetupProblemKind.FileHeld, file), (setup.Wrong, setup.Path));
            Assert.True(AdapterRefuses());
        }

        if (OperatingSystem.IsWindows())
        {
            using var locking = new FileStream(File_, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            locking.Lock(0, locking.Length);
            Assert.Equal(SetupProblemKind.FileHeld, CheckoutSetup.Read(Checkout, Registry).Wrong);
        }
    }

    [Fact]
    public async Task A_start_says_the_registry_is_held_and_does_not_wait_for_it()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "an open that waits for another program's lock is Windows'");
        Enrol();
        await File.WriteAllTextAsync(File_, Right, Ct);
        var catalogue = NodeCatalogue.ReadFrom(Registry);
        var residents = Nobody();

        using (Holding(Registry))
        {
            var said = await StartAsync(residents, catalogue, null).WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Contains("not started: its setup is held open by another program", said, StringComparison.Ordinal);
            Assert.Empty(residents);
        }
    }

    [Fact]
    public async Task A_restart_says_the_registry_is_held_and_does_not_wait_for_it()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "an open that waits for another program's lock is Windows'");
        Enrol();
        await File.WriteAllTextAsync(File_, Right, Ct);
        var catalogue = NodeCatalogue.ReadFrom(Registry);
        var residents = Nobody();
        _ = await StartAsync(residents, catalogue, null);
        var working = Assert.Single(residents).Value;

        try
        {
            using (Holding(Registry))
            {
                var said = new StringWriter();
                await NodeCommand.StopAsync(
                    new Wire.StopAgent { Agent = Billing.Value, Identity = _identity.ToString(), Restart = true, Because = "asked" },
                    catalogue, "alpha", residents, said, Ct, null, Registry)

                    // The reading is given up on after 3 seconds, and the lock for starts and stops is shared with every test of this run.
                    .WaitAsync(TimeSpan.FromSeconds(30), Ct);
                Assert.Contains("not restarted, and left running: its setup is held open", said.ToString(), StringComparison.Ordinal);
            }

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
    public async Task A_registry_let_go_is_read_for_every_agent_though_one_still_holds_its_own_file()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "an open that waits for another program's lock is Windows'");
        Enrol();
        await File.WriteAllTextAsync(File_, Right, Ct);
        var watch = new SetupWatch(TimeProvider.System, (_, _) => Task.CompletedTask, () => false);

        using var own = Holding(File_);

        using (Holding(Registry))
        {
            Assert.Equal(Registry, (await watch.LookAsync(_identity, Registry, Checkout, Ct)).Standing.Problem?.Path);
        }

        // Another agent, with a folder of its own and nothing held. The reading given up on ended with the registry's open.
        var other = Directory.CreateDirectory(Path.Combine(_root, "orders")).FullName;
        SetupProblem? problem = null;

        for (var tries = 0; tries < 20 && problem?.Kind != SetupProblemKind.FileMissing; tries++)
        {
            await Task.Delay(50, Ct);
            problem = (await watch.LookAsync(AgentIdentity.Mint(), Registry, other, Ct)).Standing.Problem;
        }

        Assert.Equal(SetupProblemKind.FileMissing, problem?.Kind);
    }

    [Fact]
    public void The_broker_listens_for_longer_than_a_node_waits_for_a_file() =>
        Assert.True(SetupWatch.Patience + SetupWatch.ReadAgain + TimeSpan.FromSeconds(1) < Parley.Server.BrokerRuntime.SetupPatience);

    /// <summary>Takes a batch lock on a file, so the next open of it waits until this is disposed.</summary>
    internal static Microsoft.Win32.SafeHandles.SafeFileHandle Holding(string path)
    {
        // Opened by Windows and not by .NET, which would take the lock's breaking for an operation of its own.
        const uint Read = 0x80000000, ShareAll = 7, OpenExisting = 3, Overlapped = 0x40000000;
        var handle = CreateFileW(path, Read, ShareAll, IntPtr.Zero, OpenExisting, Overlapped, IntPtr.Zero);
        Assert.False(handle.IsInvalid);

        // Left allocated: Windows writes to it when the lock is broken or the handle closes.
        var overlapped = System.Runtime.InteropServices.Marshal.AllocHGlobal(64);
        System.Runtime.InteropServices.Marshal.Copy(new byte[64], 0, overlapped, 64);

        const uint RequestBatchLock = 0x00090008;
        const int Pending = 997;
        Assert.False(DeviceIoControl(handle, RequestBatchLock, IntPtr.Zero, 0, IntPtr.Zero, 0, IntPtr.Zero, overlapped));
        Assert.Equal(Pending, System.Runtime.InteropServices.Marshal.GetLastPInvokeError());

        return handle;
    }

    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        Microsoft.Win32.SafeHandles.SafeFileHandle device, uint code, IntPtr input, uint inputSize, IntPtr output, uint outputSize,
        IntPtr returned, IntPtr overlapped);

    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(
        string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
}
