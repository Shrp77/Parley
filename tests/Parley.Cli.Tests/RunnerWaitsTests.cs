using Parley.Core;
using Parley.Headless;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>When a node tries again an agent whose runner could not take turns, and which (SPEC.md §11.1).</summary>
/// <remarks>Over plain objects for processes and a clock moved by hand, so every wait is exact and none is waited for.</remarks>
[Unit]
public sealed class RunnerWaitsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    private readonly ManualClock _clock = new(T0);
    private readonly Dictionary<AgentIdentity, object> _processes = [];
    private readonly List<(AgentIdentity Identity, double Minute)> _tries = [];
    private readonly RunnerWaits<object> _waits;
    private long _sequence;

    public RunnerWaitsTests() =>
        _waits = new RunnerWaits<object>(
            _clock,
            (identity, process) => _processes.TryGetValue(identity, out var now) && ReferenceEquals(now, process),
            (identity, _) =>
            {
                _tries.Add((identity, (_clock.GetUtcNow() - T0).TotalMinutes));
                _processes[identity] = new object();

                return Task.CompletedTask;
            });

    private AgentIdentity Agent()
    {
        var identity = AgentIdentity.Mint();
        _processes[identity] = new object();

        return identity;
    }

    private bool Fails(AgentIdentity identity, RunnerProblemKind kind = RunnerProblemKind.SignedOut, DateTimeOffset? resets = null) =>
        _waits.Stood(
            identity, _processes[identity],
            new RunnerStanding(RunnerProblem.Create(kind, "no", resets, _clock.GetUtcNow()), ++_sequence));

    private void Answers(AgentIdentity identity) =>
        _waits.Stood(identity, _processes[identity], new RunnerStanding(null, ++_sequence));

    [Fact]
    public void One_agent_is_tried_after_a_minute_then_less_often_to_every_five_and_never_given_up()
    {
        var only = Agent();

        Assert.True(Fails(only));

        for (var minute = 1; minute <= 30; minute++)
        {
            _clock.Advance(TimeSpan.FromMinutes(1));

            if (_tries.Count > 0 && _tries[^1].Minute == minute)
            {
                Assert.False(Fails(only), "held for the same reason, so not newly");
            }
        }

        Assert.Equal([1, 3, 7, 12, 17, 22, 27], _tries.Select(tried => tried.Minute));
    }

    [Fact]
    public void Two_agents_are_tried_in_turn_and_when_one_answers_the_other_is_restarted_at_once()
    {
        var (first, second) = (Agent(), Agent());
        _ = Fails(first);
        _ = Fails(second);

        _clock.Advance(TimeSpan.FromMinutes(1));
        var tried = Assert.Single(_tries).Identity;
        _ = Fails(tried);

        _clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(2, _tries.Count);
        Assert.NotEqual(tried, _tries[1].Identity);

        Answers(_tries[1].Identity);
        Assert.Equal([tried], _tries.Skip(2).Select(each => each.Identity));

        // Both work now, so nothing is tried again.
        Answers(tried);
        _clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(3, _tries.Count);
    }

    [Fact]
    public void A_limit_that_says_when_it_resets_is_tried_then_and_not_before()
    {
        _ = Fails(Agent(), RunnerProblemKind.UsageLimit, T0.AddMinutes(90));

        _clock.Advance(TimeSpan.FromMinutes(89));
        Assert.Empty(_tries);

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal([90], _tries.Select(tried => tried.Minute));
    }

    [Fact]
    public void Two_reasons_are_kept_apart_and_a_machine_is_tried_at_most_once_a_minute()
    {
        var (signedOut, noCredit) = (Agent(), Agent());
        _ = Fails(signedOut);
        _ = Fails(noCredit, RunnerProblemKind.OutOfCredit);

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Single(_tries);

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(new HashSet<AgentIdentity> { signedOut, noCredit }, [.. _tries.Select(tried => tried.Identity)]);

        // One reason gone says nothing about the other.
        _ = Fails(noCredit, RunnerProblemKind.OutOfCredit);
        Answers(signedOut);
        Assert.Equal(2, _tries.Count);
    }

    [Fact]
    public void An_agent_whose_process_has_gone_is_left_alone()
    {
        // As a person's stop or freeze leaves it.
        var stopped = Agent();
        _ = Fails(stopped);
        _ = _processes.Remove(stopped);

        _clock.Advance(TimeSpan.FromHours(1));

        Assert.Empty(_tries);
    }

    [Fact]
    public void A_restarted_agent_that_has_shown_nothing_yet_is_not_restarted_again_until_its_time_is_up()
    {
        var slow = Agent();
        _ = Fails(slow);

        _clock.Advance(RunnerWaits<object>.TryPatience - TimeSpan.FromMinutes(1));
        Assert.Single(_tries);

        // Nor when another's runner answers meanwhile: it is on its way already.
        var other = Agent();
        _ = Fails(other);
        Answers(other);
        Assert.Single(_tries);
    }

    [Fact]
    public void A_replaced_processs_late_word_does_not_undo_its_successors()
    {
        var agent = Agent();
        _ = Fails(agent);
        var late = new RunnerStanding(RunnerProblem.Create(RunnerProblemKind.SignedOut, "no", null, T0), _sequence);

        Answers(agent);

        Assert.False(_waits.Stood(agent, _processes[agent], late));
        _clock.Advance(TimeSpan.FromHours(1));
        Assert.Empty(_tries);
    }

    /// <summary>A clock moved by hand, whose timers fire in order as it passes them.</summary>
    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private readonly List<Alarm> _alarms = [];
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var alarm = new Alarm(this, () => callback(state));
            _alarms.Add(alarm);
            _ = alarm.Change(dueTime, period);

            return alarm;
        }

        public void Advance(TimeSpan by)
        {
            var until = _now + by;

            while (_alarms.Where(alarm => alarm.At <= until).MinBy(alarm => alarm.At) is { At: { } at } next)
            {
                _now = at;
                next.Fire();
            }

            _now = until;
        }

        private sealed class Alarm(ManualClock clock, Action fire) : ITimer
        {
            public DateTimeOffset? At { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                At = dueTime == Timeout.InfiniteTimeSpan ? null : clock._now + dueTime;

                return true;
            }

            public void Fire()
            {
                At = null;
                fire();
            }

            public void Dispose() => At = null;

            public ValueTask DisposeAsync()
            {
                Dispose();

                return ValueTask.CompletedTask;
            }
        }
    }
}
