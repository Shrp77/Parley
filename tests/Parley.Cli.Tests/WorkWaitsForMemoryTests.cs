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

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task Pass(string agent, string project = "alpha", bool person = false, Exception? fails = null) =>
        _gate.PassAsync(agent, project, person, () =>
        {
            _done.Enqueue(agent);

            return fails is null ? Task.CompletedTask : Task.FromException(fails);
        }, _said, Ct);

    private async Task UntilAsync(Func<bool> true_)
    {
        for (var look = 0; look < 500 && !true_(); look++)
        {
            await Task.Delay(20, Ct);
        }

        Assert.True(true_(), _written.ToString());
    }

    [Fact]
    public async Task Held_work_is_said_once_with_what_is_free_and_done_when_there_is_room()
    {
        await Pass("orders@test");
        await Pass("orders@test");
        await Task.Delay(100, Ct);

        Assert.Empty(_done);
        Assert.Equal(
            "  orders@test: waiting for memory. 2.0 GB is free, and it goes on at 8.0 GB.",
            Assert.Single(_written.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)));

        _ = Interlocked.Exchange(ref _free, 40 * Gibibyte);
        await UntilAsync(() => _written.ToString().Contains("orders@test: there is memory again, so it goes on.", StringComparison.Ordinal));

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
        await UntilAsync(() => _written.ToString().Contains("no such folder", StringComparison.Ordinal));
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
