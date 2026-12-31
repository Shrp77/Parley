using System.Collections.Concurrent;
using Parley.Core;
using Parley.Headless;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>A node holds its starts and turns while memory is low, and does them when there is some.</summary>
[Integration]
public sealed class WorkWaitsForMemoryTests
{
    private const long Gibibyte = 1L << 30;

    private readonly ConcurrentDictionary<AgentIdentity, ResidentAgent> _residents = new();
    private readonly ConcurrentQueue<string> _done = new();
    private readonly ConcurrentQueue<(string Agent, MemoryWait? Wait, long Sequence)> _told = new();
    private readonly StringWriter _written = new();
    private readonly TextWriter _said;
    private readonly MemoryGate _gate;
    private long _free = 2 * Gibibyte;

    public WorkWaitsForMemoryTests()
    {
        _said = TextWriter.Synchronized(_written);
        _gate = MemoryGate.For(_residents);
        _gate.Read = () => new MachineMemory(Interlocked.Read(ref _free), 64 * Gibibyte);
        _gate.Every = TimeSpan.FromMilliseconds(20);
    }

    // Under the lock the synchronized writer takes: the gate still writes while a test looks.
    private string Written()
    {
        lock (_said)
        {
            return _written.ToString();
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task Pass(string agent, string project = "alpha", bool person = false, Exception? fails = null) =>
        _gate.PassAsync(agent, project, person, () =>
        {
            _done.Enqueue(agent);

            return fails is null ? Task.CompletedTask : Task.FromException(fails);
        }, (wait, sequence) =>
        {
            _told.Enqueue((agent, wait, sequence));

            return Task.CompletedTask;
        }, _said, Ct);

    [Fact]
    public async Task A_person_is_told_what_waits_what_it_takes_and_what_was_learnt()
    {
        foreach (var run in new[] { 1, 1, 1 })
        {
            _gate.Learnt.Ran("go test", "billing", run * Gibibyte / 2);
        }

        _gate.Learnt.Ran("npm test", "orders", Gibibyte);

        await Pass("orders@devbox");
        Assert.NotNull(await _gate.AskRoomAsync(
            "billing@devbox", "beta", () => Task.CompletedTask, (_, _) => Task.CompletedTask, _said, Ct, kind: "go test"));

        var report = _gate.Report(TimeSpan.FromHours(1), [], "beta", Shared);

        Assert.Equal((64 * Gibibyte, 2 * Gibibyte, 0L), (report.LimitBytes, report.LeftBytes, report.SetAsideBytes));
        Assert.Equal(MemoryLimits.For(64 * Gibibyte).HoldBelow, report.HoldBelowBytes);

        // The one of another project is there, in its place, and is not named.
        Assert.Equal(
            [("", "", false, false), ("billing@devbox", "go test", true, true)],
            report.Waiting.Select(one => (one.Agent, one.Kind, one.Learnt, one.Command)));
        Assert.Equal(["orders@devbox", ""], _gate.Report(TimeSpan.FromHours(1), [], "alpha", Shared).Waiting.Select(one => one.Agent));

        // A known small command waits for less than what nobody measured, and says what it takes.
        Assert.True(report.Waiting[1].NeedsBytes < report.Waiting[0].NeedsBytes);
        Assert.InRange(report.Waiting[1].ExpectsBytes, Gibibyte / 2, Gibibyte * 6 / 10);

        Assert.Equal([("go test", "billing", 3, true), ("npm test", "orders", 1, false)], report.Kinds.Select(one => (one.Kind, one.Repository, one.Runs, one.Known)));
        Assert.Equal(report.GuessBytes, report.Kinds[1].SetsAsideBytes);
    }

    private static readonly HashSet<string> Shared = ["orders", "billing"];

    [Fact]
    public void A_broker_is_told_only_what_was_learnt_in_the_repositories_of_its_project_and_forgets_no_other()
    {
        _gate.Learnt.Ran("npm test", "orders", Gibibyte);
        _gate.Learnt.Ran("npm test", "inventory", Gibibyte);

        Assert.Equal("orders", Assert.Single(_gate.Report(TimeSpan.FromHours(1), [], "alpha", Shared).Kinds).Repository);
        Assert.False(_gate.Forget("npm test", "inventory", Shared));
        Assert.Equal(2, _gate.Learnt.Kinds.Count);
        Assert.True(_gate.Forget("npm test", "orders", Shared));
        Assert.Equal("inventory", Assert.Single(_gate.Learnt.Kinds).Repository);
    }

    [Fact]
    public async Task A_wait_that_ended_before_the_next_reading_still_shows_in_the_hour()
    {
        await Pass("orders@devbox");
        Assert.True(_gate.Remove("orders@devbox", "alpha"));
        Assert.Empty(_gate.Waiting);

        _gate.Remember();
        _gate.Remember();

        Assert.Equal([true, false], _gate.Report(TimeSpan.FromHours(1), [], null, Shared).Points.Select(point => point.Held));
    }

    [Fact]
    public void A_machine_whose_memory_cannot_be_read_says_so_and_has_a_gap_in_its_hour()
    {
        _gate.Read = () => null;
        _gate.Remember();

        var report = _gate.Report(TimeSpan.FromHours(1), [], null, Shared);

        Assert.Equal(MemoryCount.NotRead, report.Count);
        Assert.Empty(report.Points);
        Assert.Empty(report.Holders);
    }

    private async Task UntilAsync(Func<bool> true_)
    {
        for (var look = 0; look < 500 && !true_(); look++)
        {
            await Task.Delay(20, Ct);
        }

        Assert.True(true_(), Written());
    }

    [Fact]
    public async Task Held_work_is_said_once_with_what_is_free_and_done_when_there_is_room()
    {
        await Pass("orders@test");
        await Pass("orders@test");
        await Task.Delay(100, Ct);

        Assert.Empty(_done);
        Assert.Equal(
            "  orders@test: waiting for memory. 2.0 GB is left for new work, and it goes on at 8.0 GB.",
            Assert.Single(Written().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)));

        _ = Interlocked.Exchange(ref _free, 40 * Gibibyte);
        await UntilAsync(() => Written().Contains("orders@test: there is memory again, so it goes on.", StringComparison.Ordinal));

        Assert.Equal(["orders@test"], _done);
        Assert.Empty(_gate.Waiting);
    }

    [Fact]
    public async Task Work_that_fails_does_not_leave_the_rest_waiting()
    {
        await Pass("orders@test", fails: new InvalidOperationException("no such folder"));
        await Pass("billing@test");

        _ = Interlocked.Exchange(ref _free, 40 * Gibibyte);

        await UntilAsync(() => _done.Count == 2);
        await UntilAsync(() => Written().Contains("no such folder", StringComparison.Ordinal));
    }

    [Fact]
    public async Task What_waits_after_the_queue_was_empty_is_done_too()
    {
        await Pass("orders@test");
        _ = Interlocked.Exchange(ref _free, 40 * Gibibyte);
        await UntilAsync(() => _done.Count == 1);

        _ = Interlocked.Exchange(ref _free, 2 * Gibibyte);
        await Pass("billing@test");
        _ = Interlocked.Exchange(ref _free, 40 * Gibibyte);

        await UntilAsync(() => _done.Count == 2);
    }

    [Fact]
    public async Task The_broker_is_told_of_the_wait_of_each_new_reading_and_last_that_it_is_over()
    {
        await Pass("orders@test");
        var first = Assert.Single(_told);

        Assert.Equal(2 * Gibibyte, first.Wait?.FreeBytes);
        Assert.Equal(MemoryLimits.For(64 * Gibibyte).ReleaseAt, first.Wait?.NeedsBytes);

        _ = Interlocked.Exchange(ref _free, 3 * Gibibyte);
        await UntilAsync(() => _told.Any(told => told.Wait?.FreeBytes == 3 * Gibibyte));

        // The same reading is not said again until a while has passed.
        var before = _told.Count;
        await Task.Delay(200, Ct);
        Assert.Equal(before, _told.Count);

        _ = Interlocked.Exchange(ref _free, 40 * Gibibyte);
        await UntilAsync(() => _told.Any(told => told.Wait is null));

        Assert.Null(_told.MaxBy(told => told.Sequence).Wait);
        Assert.Equal(_told.Count, _told.Select(told => told.Sequence).Distinct().Count());
        Assert.All(_told.Where(told => told.Wait is not null), told => Assert.Equal(first.Wait!.Since, told.Wait!.Since));
    }

    [Fact]
    public async Task A_broker_that_asks_again_is_told_again_though_nothing_changed()
    {
        await Pass("orders@test");
        await Pass("orders@test");

        Assert.Equal(2, _told.Count(told => told.Wait is not null));
    }

    [Fact]
    public async Task What_the_person_lets_through_goes_at_once_and_alone()
    {
        await Pass("orders@test");
        await Pass("billing@test");

        await _gate.GoAnywayAsync("billing@test", "alpha", _said);
        await _gate.GoAnywayAsync("inventory@test", "alpha", _said);

        Assert.Equal(["billing@test"], _done);
        Assert.Equal("alpha/orders@test", Assert.Single(_gate.Waiting).Key);
        Assert.Null(_told.Where(told => told.Agent == "billing@test").MaxBy(told => told.Sequence).Wait);
        Assert.Contains("billing@test: the person asked for it anyway, so it goes on. 2.0 GB is left for new work", Written(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_taken_out_by_a_stop_is_told_as_no_longer_waiting()
    {
        await Pass("orders@test");
        _gate.Remove("orders@test", "alpha");

        Assert.Null(_told.MaxBy(told => told.Sequence).Wait);
        Assert.Empty(_done);
    }

    private Task<MemoryWait?> Room(string agent, bool helper = false) => _gate.AskRoomAsync(agent, "alpha", () =>
    {
        _done.Enqueue(agent + " told");

        return Task.CompletedTask;
    }, (wait, sequence) =>
    {
        _told.Enqueue((agent, wait, sequence));

        return Task.CompletedTask;
    }, _said, Ct, helper: helper);

    [Fact]
    public async Task A_sub_agent_never_takes_the_place_kept_for_its_agent()
    {
        Assert.NotNull(await Room("orders@test"));
        _ = Interlocked.Exchange(ref _free, 40 * Gibibyte);
        await UntilAsync(() => !_done.IsEmpty);

        // Memory fell again, and a sub-agent asks first.
        _ = Interlocked.Exchange(ref _free, 2 * Gibibyte);
        Assert.NotNull(await Room("orders@test", helper: true));
        Assert.Null(await Room("orders@test"));

        // What the sub-agent was refused still waits, so its agent is told of room for it.
        _ = Interlocked.Exchange(ref _free, 40 * Gibibyte);
        await UntilAsync(() => _done.Count == 2);
        Assert.Equal(["orders@test told", "orders@test told"], _done);
    }

    [Fact]
    public async Task What_a_kind_took_three_times_decides_when_the_next_one_goes()
    {
        // Each command appears at the look after the first, so a machine that stalls cannot miss it, and stays until it was measured ten times.
        int command = 100, looks = 0, measured = 0;
        _gate.LooksEvery = TimeSpan.FromMilliseconds(20);
        _gate.Watching = () =>
        {
            var (id, runs) = (Interlocked.Increment(ref command), true);
            (looks, measured) = (0, 0);

            return new CommandWatch(
                () =>
                {
                    runs = runs && Volatile.Read(ref measured) < 10;

                    return Interlocked.Increment(ref looks) > 1 && runs ? [new(10, 1, "agent"), new(id, 10, "go")] : [new(10, 1, "agent")];
                },
                _ =>
                {
                    _ = Interlocked.Increment(ref measured);

                    return Gibibyte / 2;
                });
        };

        Task<MemoryWait?> Asks(string kind) => _gate.AskRoomAsync(
            "orders@test", "alpha", () => Task.CompletedTask, (_, _) => Task.CompletedTask, _said, Ct, kind: kind, process: 10);

        for (var run = 1; run <= 3; run++)
        {
            _ = Interlocked.Exchange(ref _free, 40 * Gibibyte);
            Assert.Null(await Asks("go test"));
            Assert.True(_gate.Report(TimeSpan.FromHours(1), [], "alpha", Shared).LeftBytes < 40 * Gibibyte);
            await UntilAsync(() => _gate.Learnt.Kinds is [var kind] && kind.Runs.Count == run);
        }

        // Too little for one that nobody knows, and enough for this one.
        _ = Interlocked.Exchange(ref _free, 5 * Gibibyte);
        Assert.Null(await Asks("go test"));
        Assert.NotNull(await Asks("dotnet test"));
    }

    [Theory]
    [InlineData(9216, 9)]
    [InlineData(512, 2)]
    public async Task The_log_says_the_amount_that_a_measured_kind_waits_for(int mebibytes, int free)
    {
        for (var run = 0; run < 3; run++)
        {
            _gate.Learnt.Ran("go test", "orders", (long)mebibytes << 20);
        }

        _ = Interlocked.Exchange(ref _free, free * Gibibyte);
        var wait = await _gate.AskRoomAsync(
            "orders@test", "alpha", () => Task.CompletedTask, (_, _) => Task.CompletedTask, _said, Ct, kind: "go test");

        Assert.NotNull(wait);
        Assert.NotEqual(MemoryLimits.For(64 * Gibibyte).ReleaseAt, wait.NeedsBytes);
        Assert.Contains(FormattableString.Invariant($"and it goes on at {wait.NeedsBytes / (double)Gibibyte:0.0} GB."), Written(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new string[0], true, false, null)]
    [InlineData(new[] { "--sub-agent", "--kind", "dotnet build + dotnet test" }, true, true, "dotnet build + dotnet test")]
    [InlineData(new[] { "--kind", "curl -H 'token: x'" }, true, false, null)]
    [InlineData(new[] { "--kind", "go test\n" }, true, false, null)]
    [InlineData(new[] { "--kind" }, false, false, null)]
    [InlineData(new[] { "--other" }, false, false, null)]
    public void The_hooks_words_are_read_and_a_kind_that_is_none_is_left_out(string[] words, bool read, bool subAgent, string? kind)
    {
        Assert.Equal(read, RoomHere.TryRead(words, out var from, out var said));
        Assert.Equal((subAgent, kind), (from, said));
    }

    [Fact]
    public async Task A_sub_agent_starts_at_once_when_there_is_room()
    {
        _ = Interlocked.Exchange(ref _free, 40 * Gibibyte);

        Assert.Null(await Room("orders@test", helper: true));
        Assert.Empty(_gate.Waiting);
    }

    [Fact]
    public async Task A_held_command_is_told_of_room_once_and_then_runs_without_waiting_again()
    {
        Assert.Equal(2 * Gibibyte, (await Room("orders@test"))?.FreeBytes);
        Assert.NotNull(await Room("orders@test"));

        _ = Interlocked.Exchange(ref _free, 40 * Gibibyte);
        await UntilAsync(() => !_done.IsEmpty);
        Assert.Equal(["orders@test told"], _done);

        // Memory fell again before it asked: its place is kept, for one command.
        _ = Interlocked.Exchange(ref _free, 2 * Gibibyte);
        Assert.Null(await Room("orders@test"));
        Assert.NotNull(await Room("orders@test"));
        Assert.Contains("orders@test: its command is waiting for memory.", Written(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_place_kept_for_a_small_command_is_not_taken_by_a_larger_one()
    {
        foreach (var _ in new[] { 1, 2, 3 })
        {
            _gate.Learnt.Ran("go test", "orders", Gibibyte / 2);
        }

        Task<MemoryWait?> Asks(string kind) => _gate.AskRoomAsync("orders@test", "alpha", () =>
        {
            _done.Enqueue(kind + " told");

            return Task.CompletedTask;
        }, (_, _) => Task.CompletedTask, _said, Ct, kind: kind);

        Assert.NotNull(await Asks("go test"));
        _ = Interlocked.Exchange(ref _free, 6 * Gibibyte);
        await UntilAsync(() => !_done.IsEmpty);

        // 3 GB is the guess for one that nobody knows, and it was never given that room.
        Assert.NotNull(await Asks("dotnet build"));
        Assert.Null(await Asks("go test"));
    }

    [Fact]
    public void What_programs_take_while_the_report_is_made_is_not_said_to_be_set_aside()
    {
        _gate.Read = () => new MachineMemory(Interlocked.Add(ref _free, -Gibibyte / 4), 64 * Gibibyte);

        Assert.Equal(0, _gate.Report(TimeSpan.FromHours(1), [], null, Shared).SetAsideBytes);
    }

    // A stop during a turn, a crash and a restart all end the process that was told to wait.
    [Fact]
    public async Task What_waited_for_a_process_that_ended_leaves_the_queue_and_a_start_asked_after_it_does_not()
    {
        var lives = true;

        Assert.NotNull(await _gate.AskRoomAsync(
            "orders@test", "alpha", () => { _done.Enqueue("told"); return Task.CompletedTask; },
            (wait, sequence) => { _told.Enqueue(("orders@test", wait, sequence)); return Task.CompletedTask; }, _said, Ct,
            wanted: () => Volatile.Read(ref lives)));

        // A turn for it, then the start its broker asks for once it has gone: the start takes the turn's place and stays.
        await _gate.PassAsync(
            "billing@test", "alpha", person: false, () => Task.CompletedTask, (_, _) => Task.CompletedTask, _said, Ct,
            wanted: () => Volatile.Read(ref lives));
        await Pass("billing@test");
        await Task.Delay(100, Ct);
        Assert.Equal(2, _gate.Waiting.Count);

        Volatile.Write(ref lives, false);
        // It is told a moment after it leaves the queue.
        await UntilAsync(() => _gate.Waiting.Count == 1 && _told.Where(told => told.Agent == "orders@test").MaxBy(told => told.Sequence).Wait is null);

        Assert.Equal("alpha/billing@test", Assert.Single(_gate.Waiting).Key);
        Assert.Contains("orders@test: no longer waits for memory, because its process has gone.", Written(), StringComparison.Ordinal);
        Assert.Empty(_done);
    }

    [Fact]
    public async Task Room_lets_a_command_start_and_keeps_no_place_for_a_second()
    {
        _ = Interlocked.Exchange(ref _free, 40 * Gibibyte);
        Assert.Null(await Room("orders@test"));

        _ = Interlocked.Exchange(ref _free, 2 * Gibibyte);
        Assert.NotNull(await Room("orders@test"));
        Assert.Empty(_done);
    }

    [Fact]
    public async Task A_stop_or_the_person_takes_a_waiting_command_with_the_agents_turn()
    {
        await Pass("orders@test");
        _ = await Room("orders@test");
        _gate.Remove("orders@test", "alpha");
        Assert.Empty(_gate.Waiting);
        Assert.Null(_told.MaxBy(told => told.Sequence).Wait);

        _ = await Room("billing@test");
        await _gate.GoAnywayAsync("billing@test", "alpha", _said);
        Assert.Equal(["billing@test told"], _done);
        Assert.Null(await Room("billing@test"));
    }

    [Fact]
    public async Task One_project_that_ends_takes_its_own_work_and_leaves_the_rest_to_go()
    {
        using var ends = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        // The first to wait, so that whatever lets work go began with it.
        await _gate.PassAsync("orders@test", "beta", person: false, () =>
        {
            _done.Enqueue("orders@test in beta");

            return Task.CompletedTask;
        }, (_, _) => Task.CompletedTask, _said, ends.Token);
        await Pass("billing@test");
        await ends.CancelAsync();

        _ = Interlocked.Exchange(ref _free, 60 * Gibibyte);
        await UntilAsync(() => !_done.IsEmpty && _gate.Waiting.Count == 0);
        Assert.Equal(["billing@test"], _done);
    }

    [Fact]
    public async Task A_stopped_agent_leaves_the_queue_in_its_own_project_alone()
    {
        await Pass("orders@test");
        await Pass("orders@test", "beta");

        _gate.Remove("orders@test", "alpha");

        Assert.Equal("beta/orders@test", Assert.Single(_gate.Waiting).Key);
    }

    [Fact]
    public void Every_project_a_process_serves_shares_one_queue()
    {
        Assert.Same(_gate, MemoryGate.For(_residents));
        Assert.NotSame(_gate, MemoryGate.For(new ConcurrentDictionary<AgentIdentity, ResidentAgent>()));
    }
}
