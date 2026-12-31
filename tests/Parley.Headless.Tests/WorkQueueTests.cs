using Xunit;

namespace Parley.Headless.Tests;

/// <summary>Work waits for memory, in order, and none of it is lost.</summary>
[Unit]
public sealed class WorkQueueTests
{
    private const long Gibibyte = 1L << 30;

    private readonly Clock _clock = new();
    private readonly List<string> _done = [];
    private long? _free = 2 * Gibibyte;

    // 64 GB in all: held under 6.4 GB, let through at 8 GB.
    private WorkQueue Queue() => new(
        () => _free is { } free ? new MachineMemory(free, 64 * Gibibyte) : null, _clock);

    private Task<bool> Ask(WorkQueue queue, string key, bool person = false) => queue.AskAsync(key, person, () =>
    {
        _done.Add(key);

        return Task.CompletedTask;
    });

    private static ExpectedMemory Learnt(long bytes, Func<long>? taken = null) => new(bytes, TimeSpan.FromMinutes(1), Learnt: true, taken);

    [Theory]
    [InlineData(4, 0.5, true)]
    [InlineData(3, 0.5, false)]
    [InlineData(12, 9, false)]
    [InlineData(13, 9, true)]
    public async Task A_measured_kind_waits_for_what_it_takes_and_not_for_the_first_guess(long free, double takes, bool goes)
    {
        _free = free * Gibibyte;

        Assert.Equal(goes, await Queue().AskAsync("orders", fromPerson: false, () => Task.CompletedTask, Learnt((long)(takes * Gibibyte))));
    }

    [Fact]
    public async Task Nothing_waits_for_more_than_half_the_machine_and_one_that_waits_says_what_it_needs()
    {
        var queue = Queue();
        Assert.False(await queue.AskAsync("orders", fromPerson: false, () => Task.CompletedTask, Learnt(200 * Gibibyte)));
        Assert.False(await Ask(queue, "billing"));

        Assert.InRange(queue.NeededFor("orders", 64 * Gibibyte), 31 * Gibibyte, 32 * Gibibyte);
        Assert.Equal(MemoryLimits.For(64 * Gibibyte).ReleaseAt, queue.NeededFor("billing", 64 * Gibibyte));
    }

    [Fact]
    public async Task What_a_command_has_taken_already_is_not_counted_twice()
    {
        var taken = 0L;
        _free = 20 * Gibibyte;
        var queue = Queue();
        Assert.True(await queue.AskAsync("orders", fromPerson: false, () => Task.CompletedTask, Learnt(6 * Gibibyte, () => taken)));
        Assert.Equal(14 * Gibibyte, queue.Left()?.FreeBytes);

        // It grew, and the reading shows that.
        (taken, _free) = (4 * Gibibyte, 16 * Gibibyte);
        Assert.Equal(14 * Gibibyte, queue.Left()?.FreeBytes);

        // It ended, or took more than it ever did before.
        (taken, _free) = (long.MaxValue, 20 * Gibibyte);
        Assert.Equal(20 * Gibibyte, queue.Left()?.FreeBytes);
    }

    [Fact]
    public async Task Low_memory_holds_work_and_starts_none()
    {
        var queue = Queue();

        Assert.False(await Ask(queue, "orders"));
        Assert.Null(await queue.ReleaseAsync());
        Assert.Empty(_done);
        Assert.Equal("orders", Assert.Single(queue.Waiting).Key);
    }

    [Fact]
    public async Task Room_does_work_at_once()
    {
        _free = 40 * Gibibyte;
        var queue = Queue();

        Assert.True(await Ask(queue, "orders"));
        Assert.Equal(["orders"], _done);
    }

    [Fact]
    public async Task What_the_person_asked_for_goes_first_and_the_rest_by_age_one_at_a_time()
    {
        var queue = Queue();

        foreach (var (key, person) in new[] { ("orders", false), ("billing", false), ("inventory", true) })
        {
            _ = await Ask(queue, key, person);
            _clock.Now += TimeSpan.FromSeconds(1);
        }

        _free = 40 * Gibibyte;

        _ = await queue.ReleaseAsync();
        Assert.Equal(["inventory"], _done);

        _ = await queue.ReleaseAsync();
        _ = await queue.ReleaseAsync();
        Assert.Equal(["inventory", "orders", "billing"], _done);
        Assert.Empty(queue.Waiting);
    }

    [Fact]
    public async Task Work_let_through_counts_as_memory_taken_until_a_reading_can_show_it()
    {
        // Room for one more gigabyte above the limit, and two ask on the same reading.
        _free = 7 * Gibibyte;
        var queue = Queue();

        Assert.True(await Ask(queue, "orders"));
        Assert.False(await Ask(queue, "billing"));

        _free = 8 * Gibibyte;
        Assert.Null(await queue.ReleaseAsync());

        _clock.Now += ExpectedMemory.Turn.For;
        Assert.Equal("billing", (await queue.ReleaseAsync())?.Key);
    }

    [Fact]
    public async Task A_heavy_command_counts_for_more_and_for_longer_so_several_do_not_pass_on_one_reading()
    {
        _free = 11 * Gibibyte;
        var queue = Queue();

        Task<bool> Command(string key) => queue.AskAsync(key, fromPerson: false, () => Task.CompletedTask, ExpectedMemory.Command);

        // 11 GB, then 8 and 5 left as counted, held under 6.4.
        Assert.True(await Command("orders"));
        Assert.True(await Command("billing"));
        Assert.False(await Command("inventory"));

        _clock.Now += ExpectedMemory.Turn.For;
        Assert.Null(await queue.ReleaseAsync());

        _clock.Now += ExpectedMemory.Command.For;
        Assert.Equal("inventory", (await queue.ReleaseAsync())?.Key);
    }

    [Theory]
    [InlineData(null, 6.4, false)]
    [InlineData("", 6.4, false)]
    [InlineData("12", 12, false)]
    [InlineData("2.5", 2.5, false)]
    [InlineData("0", 0, false)]
    [InlineData("500", 32, false)]
    [InlineData("-1", 6.4, true)]
    [InlineData("lots", 6.4, true)]
    public void A_person_sets_the_amount_in_gigabytes_and_a_value_that_cannot_be_used_is_said(string? value, double gigabytes, bool said)
    {
        var (limits, problem) = MemoryLimits.Read(value);

        Assert.Equal(gigabytes, limits(64 * Gibibyte).HoldBelow / (double)Gibibyte, 3);
        Assert.Equal(said, problem is not null);
    }

    [Fact]
    public async Task Turned_off_it_holds_nothing_even_right_after_other_work()
    {
        _free = Gibibyte;
        var queue = new WorkQueue(() => new MachineMemory(_free!.Value, 64 * Gibibyte), _clock, MemoryLimits.Read("0").Limits);

        Assert.True(await queue.AskAsync("orders", fromPerson: false, () => Task.CompletedTask, ExpectedMemory.Command));
        Assert.True(await queue.AskAsync("billing", fromPerson: false, () => Task.CompletedTask, ExpectedMemory.Command));
    }

    [Fact]
    public async Task What_is_said_to_be_left_is_what_the_decision_went_by()
    {
        _free = 11 * Gibibyte;
        var queue = Queue();
        _ = await queue.AskAsync("orders", fromPerson: false, () => Task.CompletedTask, ExpectedMemory.Command);

        Assert.Equal(8 * Gibibyte, queue.Left()?.FreeBytes);
        _clock.Now += ExpectedMemory.Command.For;
        Assert.Equal(11 * Gibibyte, queue.Left()?.FreeBytes);
    }

    [Fact]
    public async Task What_the_person_lets_through_goes_whatever_is_free_and_nothing_else_does()
    {
        var queue = Queue();
        _ = await Ask(queue, "orders");
        _ = await Ask(queue, "billing");

        Assert.True(await queue.GoNowAsync("billing"));
        Assert.False(await queue.GoNowAsync("billing"));
        Assert.Equal(["billing"], _done);
        Assert.Equal("orders", Assert.Single(queue.Waiting).Key);
    }

    [Fact]
    public async Task Waiting_work_goes_on_only_well_above_where_it_was_held()
    {
        var queue = Queue();
        _ = await Ask(queue, "orders");

        _free = 7 * Gibibyte;
        Assert.Null(await queue.ReleaseAsync());

        _free = 8 * Gibibyte;
        Assert.NotNull(await queue.ReleaseAsync());
    }

    [Fact]
    public async Task New_work_does_not_pass_what_already_waits()
    {
        var queue = Queue();
        _ = await Ask(queue, "orders");
        _free = 40 * Gibibyte;

        Assert.False(await Ask(queue, "billing"));
        Assert.Equal(["orders", "billing"], queue.Waiting.Select(work => work.Key));
    }

    private Task<bool> AskKnown(WorkQueue queue, string key, long takes) => queue.AskAsync(key, fromPerson: false, () =>
    {
        _done.Add(key);

        return Task.CompletedTask;
    }, Learnt(takes * Gibibyte));

    [Fact]
    public async Task A_small_one_goes_past_a_large_one_that_has_no_room_whether_it_asks_or_waits()
    {
        var queue = Queue();
        Assert.False(await AskKnown(queue, "orders", 20));
        Assert.False(await AskKnown(queue, "billing", 1));

        _free = 12 * Gibibyte;
        Assert.True(await AskKnown(queue, "inventory", 1) is false, "one that needs the same waits behind it");
        Assert.Equal("billing", (await queue.ReleaseAsync())?.Key);
        Assert.Equal("inventory", (await queue.ReleaseAsync())?.Key);
        Assert.Null(await queue.ReleaseAsync());
        Assert.True(await AskKnown(queue, "catalogue", 1));

        // With room for it the large one goes first, for it asked first.
        _clock.Now += TimeSpan.FromMinutes(2);
        Assert.False(await AskKnown(queue, "storefront", 25));
        _free = 60 * Gibibyte;
        Assert.Equal("orders", (await queue.ReleaseAsync())?.Key);
    }

    [Fact]
    public async Task A_large_one_is_not_passed_for_ever_and_does_not_stop_the_rest_for_ever()
    {
        var queue = Queue();
        Assert.False(await AskKnown(queue, "orders", 20));
        _free = 12 * Gibibyte;

        _clock.Now += WorkQueue.Passed;
        Assert.False(await AskKnown(queue, "billing", 1));
        Assert.Null(await queue.ReleaseAsync());

        _clock.Now += WorkQueue.Passed;
        Assert.Equal("billing", (await queue.ReleaseAsync())?.Key);
        Assert.Equal("orders", Assert.Single(queue.Waiting).Key);
    }

    [Fact]
    public async Task What_leaves_the_queue_does_not_give_small_ones_a_longer_turn()
    {
        var queue = Queue();
        Assert.False(await AskKnown(queue, "billing", 1));
        _clock.Now += TimeSpan.FromMinutes(9);
        Assert.False(await AskKnown(queue, "orders", 20));

        // The oldest leaves near the end of a turn in which work may pass, and that turn still ends when it would have.
        _clock.Now += TimeSpan.FromMinutes(20);
        Assert.True(queue.Remove("billing"));
        _free = 12 * Gibibyte;
        _clock.Now += TimeSpan.FromMinutes(1);
        Assert.False(await AskKnown(queue, "inventory", 1));

        // A queue that was empty begins its turns again.
        Assert.True(queue.Remove("inventory"));
        Assert.True(queue.Remove("orders"));
        _free = 2 * Gibibyte;
        Assert.False(await AskKnown(queue, "orders", 20));
        _free = 12 * Gibibyte;
        Assert.True(await AskKnown(queue, "inventory", 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(15)]
    public async Task Two_large_ones_that_began_at_other_times_leave_small_ones_a_turn(int minutesApart)
    {
        var queue = Queue();
        Assert.False(await AskKnown(queue, "orders", 20));
        _clock.Now += TimeSpan.FromMinutes(minutesApart);
        Assert.False(await AskKnown(queue, "billing", 20));
        Assert.False(await AskKnown(queue, "inventory", 1));
        _free = 12 * Gibibyte;

        var waited = 0;

        while (await queue.ReleaseAsync() is null && waited < 60)
        {
            // While nothing may pass, it says what it really waits for.
            Assert.Equal(queue.NeededFor("orders", 64 * Gibibyte), queue.NeededFor("inventory", 64 * Gibibyte));
            _clock.Now += TimeSpan.FromMinutes(1);
            waited++;
        }

        Assert.InRange(waited, 0, 10);
        Assert.Equal(["inventory"], _done);
    }

    [Fact]
    public async Task One_key_waits_once_and_keeps_its_place_and_its_latest_act()
    {
        var queue = Queue();
        _ = await Ask(queue, "orders");
        _clock.Now += TimeSpan.FromSeconds(1);
        _ = await Ask(queue, "billing");
        _ = await queue.AskAsync("orders", false, () =>
        {
            _done.Add("orders, later");

            return Task.CompletedTask;
        });

        Assert.Equal(["orders", "billing"], queue.Waiting.Select(work => work.Key));

        _free = 40 * Gibibyte;
        _ = await queue.ReleaseAsync();
        Assert.Equal(["orders, later"], _done);
    }

    [Fact]
    public async Task Work_taken_out_is_not_done()
    {
        var queue = Queue();
        _ = await Ask(queue, "orders");

        Assert.True(queue.Remove("orders"));
        Assert.False(queue.Remove("orders"));

        _free = 40 * Gibibyte;
        Assert.Null(await queue.ReleaseAsync());
        Assert.Empty(_done);
    }

    [Fact]
    public async Task Memory_nobody_can_read_holds_nothing()
    {
        _free = null;

        Assert.True(await Ask(Queue(), "orders"));
    }

    [Fact]
    public void A_small_machine_is_never_asked_for_more_than_a_quarter_of_itself()
    {
        Assert.Equal(2 * Gibibyte, MemoryLimits.For(8 * Gibibyte).HoldBelow);
        Assert.Equal(4 * Gibibyte, MemoryLimits.For(32 * Gibibyte).HoldBelow);
        Assert.Equal(10 * Gibibyte, MemoryLimits.For(100 * Gibibyte).HoldBelow);
    }

    [Fact]
    public void Linux_counts_swap_with_what_is_available()
    {
        var read = MachineMemory.ParseLinux(
            ["MemTotal:       1000 kB", "MemFree: 5 kB", "MemAvailable:    400 kB", "SwapTotal: 200 kB", "SwapFree: 50 kB"]);

        Assert.Equal(new MachineMemory(450 * 1024, 1200 * 1024) { RamBytes = 1000 * 1024, AvailableRamBytes = 400 * 1024 }, read);
        Assert.Null(MachineMemory.ParseLinux(["MemTotal: 1000 kB"]));
    }

    [Fact]
    public void This_machine_is_read_where_it_can_be()
    {
        var read = MachineMemory.Read();

        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
        {
            Assert.NotNull(read);
            Assert.InRange(read.Value.FreeBytes, 1, read.Value.TotalBytes);
        }
        else
        {
            Assert.Null(read);
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
