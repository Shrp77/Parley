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
    private TryOutcome _outcome = TryOutcome.InHand;
    private long _sequence;

    public RunnerWaitsTests() =>
        _waits = new RunnerWaits<object>(
            _clock,
            identity => _processes.GetValueOrDefault(identity),
            (identity, _) =>
            {
                _tries.Add((identity, (_clock.GetUtcNow() - T0).TotalMinutes));

                if (_outcome == TryOutcome.InHand)
                {
                    _processes[identity] = new object();
                }

                return Task.FromResult(_outcome);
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
    public void One_replaced_by_another_runner_is_let_go_and_nobody_else_is_restarted_for_it()
    {
        var (moved, stays) = (Agent(), Agent());
        _ = Fails(moved);
        _ = Fails(stays);

        var old = _processes[moved];

        _waits.ReplacedBy(moved, ++_sequence, held => ReferenceEquals(held, old));
        _processes[moved] = new object();

        Assert.False(_waits.Holds(moved));
        Assert.True(_waits.Holds(stays));
        Assert.Empty(_tries);

        // The old runner is still signed out for the other, which is tried at its own pace, and the moved one never is.
        _clock.Advance(TimeSpan.FromHours(3));
        Assert.All(_tries, tried => Assert.Equal(stays, tried.Identity));
        Assert.NotEmpty(_tries);
    }

    [Fact]
    public void A_late_word_of_the_process_that_was_replaced_holds_nothing_again()
    {
        var moved = Agent();
        _ = Fails(moved);

        // The old process's word is numbered before the new one's launch, and is read after it.
        var late = ++_sequence;

        _waits.ReplacedBy(moved, ++_sequence, _ => true);

        Assert.False(_waits.Stood(
            moved, new object(), new RunnerStanding(RunnerProblem.Create(RunnerProblemKind.SignedOut, "no", null, T0), late)));
        Assert.False(_waits.Holds(moved));
    }

    [Fact]
    public void One_replaced_by_the_same_runner_stays_held_until_it_answers()
    {
        var restarted = Agent();
        _ = Fails(restarted);

        _waits.ReplacedBy(restarted, ++_sequence, _ => false);

        Assert.True(_waits.Holds(restarted));
        Answers(restarted);
        Assert.False(_waits.Holds(restarted));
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
    public void One_agents_later_reset_holds_up_no_other()
    {
        var (soon, late, unsaid) = (Agent(), Agent(), Agent());
        _ = Fails(soon, RunnerProblemKind.UsageLimit, T0.AddMinutes(30));
        _ = Fails(unsaid, RunnerProblemKind.UsageLimit);
        _ = Fails(late, RunnerProblemKind.UsageLimit, T0.AddDays(6));

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal([unsaid], _tries.Select(tried => tried.Identity));

        _clock.Advance(TimeSpan.FromMinutes(29));
        Assert.Equal([unsaid, soon], _tries.Select(tried => tried.Identity));
        Assert.Equal(30, _tries[^1].Minute);
    }

    [Fact]
    public void Another_agents_answer_restarts_none_whose_own_limit_has_not_reset()
    {
        var (answering, waiting) = (Agent(), Agent());
        _ = Fails(answering, RunnerProblemKind.UsageLimit);
        _ = Fails(waiting, RunnerProblemKind.UsageLimit, T0.AddHours(3));

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal([answering], _tries.Select(tried => tried.Identity));

        // Its runner answers, which says nothing of a limit that may be another account's.
        Answers(answering);
        Assert.Single(_tries);

        _clock.Advance(TimeSpan.FromHours(3));
        Assert.Equal([answering, waiting], _tries.Select(tried => tried.Identity));
    }

    [Fact]
    public void A_runner_that_answers_and_soon_fails_again_goes_on_at_the_wait_it_had_reached()
    {
        var only = Agent();
        _ = Fails(only);

        // Each try's new process fails as the last did. Tried at 1, 3 and 7 minutes: the wait has reached five.
        Minutes(7, only);
        Assert.Equal([1, 3, 7], _tries.Select(tried => tried.Minute));

        // The runner answers, and fails again on the next turn.
        Answers(only);
        _ = Fails(only);

        // Not one restart a minute: the next try keeps the wait it had reached, and grows from it.
        Minutes(3, only);
        Assert.Equal([1, 3, 7], _tries.Select(tried => tried.Minute));

        Minutes(10, only);
        Assert.Equal([1, 3, 7, 12, 17], _tries.Select(tried => tried.Minute));
    }

    // Moves the clock a minute at a time, the agent failing again on each process a try started.
    private void Minutes(int count, AgentIdentity agent)
    {
        for (var i = 0; i < count; i++)
        {
            var before = _tries.Count;

            _clock.Advance(TimeSpan.FromMinutes(1));

            if (_tries.Count > before)
            {
                _ = Fails(agent);
            }
        }
    }

    // Any failure soon after any answer was taken for the runner coming and going: a held agent's old process failing as it
    // did, or another agent first failing, kept each later answer from restarting the rest (lens 1 on b9e22896).
    [Fact]
    public void Only_an_agents_own_answer_then_failure_is_its_runner_coming_and_going()
    {
        var (first, second, waiting) = (Agent(), Agent(), Agent());
        _ = Fails(first);
        _ = Fails(second);
        _ = Fails(waiting, RunnerProblemKind.SignedOut);
        _clock.Advance(TimeSpan.FromMinutes(1));
        var tried = Assert.Single(_tries).Identity;

        // It answers, and every other agent is restarted. One stays held and fails again on the same process, and two more
        // first fail.
        Answers(tried);
        Assert.Equal(3, _tries.Count);
        _tries.Skip(1).Select(each => each.Identity).Where(each => each != waiting).ToList().ForEach(Answers);
        _ = Fails(waiting);
        var (third, fourth) = (Agent(), Agent());
        _ = Fails(third);
        _ = Fails(fourth);
        _ = Fails(waiting);

        var before = _tries.Count;
        Next(TimeSpan.FromMinutes(5));
        Assert.Equal(before + 1, _tries.Count);

        // Its answer brings back the rest, none of which came and went.
        Answers(_tries[^1].Identity);
        Assert.Equal(before + 3, _tries.Count);
    }

    // A relapse after an answer that restarted the rest left the pace at a minute, so a runner that comes and goes while
    // other agents are held was tried each minute (lens 1 on b9e22896); and when they answered too, theirs set the wait it
    // went back to at a minute (lens 3 on ede10346).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_relapse_after_the_rest_were_restarted_goes_back_to_the_wait_it_had_reached(bool theRestAnswer)
    {
        var (first, second) = (Agent(), Agent());
        _ = Fails(first);
        _ = Fails(second);

        // Tried in turn at 1, 3 and 7 minutes, each failing: the wait has reached five.
        for (var minute = 0; minute < 7; minute++)
        {
            Next(TimeSpan.FromMinutes(1), fail: true);
        }

        Assert.Equal([1, 3, 7], _tries.Select(tried => tried.Minute));
        var answering = _tries[^1].Identity;
        var other = answering == first ? second : first;

        // It answers, and the other is restarted and fails or answers; then the one that answered fails again.
        Answers(answering);
        Assert.Equal(other, _tries[^1].Identity);

        if (theRestAnswer)
        {
            Answers(other);
        }
        else
        {
            _ = Fails(other);
        }

        _ = Fails(answering);

        _clock.Advance(TimeSpan.FromMinutes(4));
        Assert.Equal(4, _tries.Count);

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(5, _tries.Count);
    }

    // An agent whose own usage limit reset waited for its reason's pace, up to five minutes after the reset, where SC-002
    // says within a minute of it (lens 1 on b9e22896).
    [Fact]
    public void An_agent_is_tried_at_its_own_reset_whatever_its_reasons_pace_and_the_pace_goes_on()
    {
        var (paced, resetting) = (Agent(), Agent());
        _ = Fails(paced, RunnerProblemKind.UsageLimit);
        _ = Fails(resetting, RunnerProblemKind.UsageLimit, T0.AddMinutes(20));

        for (var minute = 0; minute < 25; minute++)
        {
            Next(TimeSpan.FromMinutes(1), fail: true, kind: RunnerProblemKind.UsageLimit);
        }

        Assert.Equal([20], _tries.Where(tried => tried.Identity == resetting).Select(tried => tried.Minute));
        Assert.Equal([1, 3, 7, 12, 17, 22], _tries.Where(tried => tried.Identity == paced).Select(tried => tried.Minute));
    }

    // An agent's own reset put it before its reason's pace even while its runner came and went, so one that answered and
    // failed with a limit resetting a moment later, as a short rate limit does, was restarted once a minute: 60 an hour
    // against 12 (security pass on 4cfed6fc). One that came and went once and whose later tries fail at once keeps to it too.
    [Theory]
    [InlineData(1, false)]
    [InlineData(10, false)]
    [InlineData(1, true)]
    public void A_runner_that_comes_and_goes_with_a_reset_a_moment_away_keeps_to_the_pace(int agents, bool answersOnce)
    {
        var answered = new HashSet<AgentIdentity>();
        var held = Enumerable.Range(0, agents).Select(_ => Agent()).ToList();
        held.ForEach(agent => Fails(agent, RunnerProblemKind.UsageLimit, _clock.GetUtcNow().AddSeconds(1)));
        var due = new List<(DateTimeOffset At, AgentIdentity Agent, bool Answer)>();
        var seen = 0;

        for (var step = 0; step < 3 * 6 * 60; step++)
        {
            _clock.Advance(TimeSpan.FromSeconds(10));

            foreach (var (agent, minute) in _tries.Skip(seen))
            {
                due.Add((T0.AddMinutes(minute).AddSeconds(20), agent, true));
            }

            seen = _tries.Count;

            foreach (var word in due.Where(word => word.At <= _clock.GetUtcNow()).OrderBy(word => word.At).ToList())
            {
                _ = due.Remove(word);

                if (word.Answer && !(answersOnce && answered.Contains(word.Agent)))
                {
                    _ = answered.Add(word.Agent);
                    Answers(word.Agent);
                    due.Add((word.At.AddSeconds(40), word.Agent, false));
                }
                else
                {
                    _ = Fails(word.Agent, RunnerProblemKind.UsageLimit, _clock.GetUtcNow().AddSeconds(1));
                }
            }
        }

        foreach (var hour in new[] { 1, 2 })
        {
            var tries = _tries.Count(tried => tried.Minute >= hour * 60 && tried.Minute < (hour + 1) * 60);
            Assert.True(tries <= 13, $"{tries} tries in hour {hour}");
        }
    }

    // Moves the clock a minute at a time until something is tried or `limit` passes; with `fail`, the agent tried fails again
    // on its new process.
    private void Next(TimeSpan limit, bool fail = false, RunnerProblemKind kind = RunnerProblemKind.SignedOut)
    {
        var before = _tries.Count;

        for (var waited = TimeSpan.Zero; waited < limit && _tries.Count == before; waited += TimeSpan.FromMinutes(1))
        {
            _clock.Advance(TimeSpan.FromMinutes(1));
        }

        if (fail)
        {
            foreach (var (tried, _) in _tries.Skip(before))
            {
                _ = Fails(tried, kind);
            }
        }
    }

    [Fact]
    public void A_reset_that_passes_while_the_machine_sleeps_is_seen_within_a_minute_of_waking()
    {
        _ = Fails(Agent(), RunnerProblemKind.UsageLimit, T0.AddHours(5));

        // A timer's wait does not run down while the machine sleeps; the time of day does.
        _clock.Sleep(TimeSpan.FromHours(6));
        Assert.Empty(_tries);

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Single(_tries);
    }

    [Fact]
    public void A_clock_set_back_does_not_put_off_the_next_try()
    {
        var agent = Agent();
        _ = Fails(agent);
        _clock.Advance(TimeSpan.FromMinutes(1));
        _ = Fails(agent);

        _clock.Sleep(TimeSpan.FromDays(-60));
        _clock.Advance(TimeSpan.FromMinutes(10));

        Assert.Equal(2, _tries.Count);
    }

    [Fact]
    public void A_try_nobody_could_make_is_made_later_and_an_agent_taken_away_is_let_go()
    {
        var agent = Agent();
        _ = Fails(agent);

        _outcome = TryOutcome.Later;
        _clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal([1, 3], _tries.Select(tried => tried.Minute));

        _outcome = TryOutcome.Never;
        _clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal([1, 3, 7], _tries.Select(tried => tried.Minute));
    }

    [Fact]
    public void One_somebody_else_restarted_is_given_time_to_show_something_and_its_answer_still_brings_back_the_rest()
    {
        var (restarted, waiting) = (Agent(), Agent());
        _ = Fails(restarted);
        _ = Fails(waiting, resets: null);
        _processes[restarted] = new object();

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal([waiting], _tries.Select(tried => tried.Identity));
        _ = Fails(waiting);

        _clock.Advance(TimeSpan.FromMinutes(1.5));
        Answers(restarted);
        Assert.Equal([waiting, waiting], _tries.Select(tried => tried.Identity));
    }

    [Fact]
    public void A_runner_that_comes_and_goes_does_not_restart_the_rest_each_time_it_answers()
    {
        var (flapping, other) = (Agent(), Agent());
        _ = Fails(other);

        for (var time = 0; time < 5; time++)
        {
            _ = Fails(flapping);
            Answers(flapping);

            if (_tries.Count > 0)
            {
                _ = Fails(other);
            }
        }

        Assert.Equal([other], _tries.Select(tried => tried.Identity));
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
        // As a person's stop leaves it.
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

    // A runner that comes and goes: each restarted process answers once and fails soon after, as a limit hit mid-turn does.
    // Each answer restarted the others at once, and each failing agent came back as never tried, so two agents restarted
    // each other every twenty seconds and ten made hundreds of tries a minute, each one spending the person's usage
    // (security pass on a22d85d7). SPEC.md §11.1: at most once a minute, backing off to every five, and a runner that
    // answers and soon fails again goes on at the wait it had reached.
    // The five-minute edge: once tries are five minutes apart a window of five minutes took each answer as the cause gone,
    // and waves of restarts came every twelve minutes (security pass on 67d80c49). A failure about five minutes into the
    // turn sits right on it.
    [Theory]
    [InlineData(2, 20, 10)]
    [InlineData(10, 20, 10)]
    [InlineData(10, 20, 290)]
    [InlineData(10, 20, 300)]
    [InlineData(10, 300, 10)]
    public void Agents_whose_runner_comes_and_goes_do_not_restart_each_other_faster_than_the_pace(int agents, int answer, int fail)
    {
        var held = Enumerable.Range(0, agents).Select(_ => Agent()).ToList();
        held.ForEach(agent => Fails(agent));
        var seen = 0;
        var due = new List<(DateTimeOffset At, AgentIdentity Agent, bool Answer)>();

        for (var step = 0; step < 3 * 6 * 60; step++)
        {
            _clock.Advance(TimeSpan.FromSeconds(10));

            foreach (var (agent, minute) in _tries.Skip(seen))
            {
                var at = T0.AddMinutes(minute);
                due.Add((at.AddSeconds(answer), agent, true));
                due.Add((at.AddSeconds(answer + fail), agent, false));
            }

            seen = _tries.Count;

            foreach (var word in due.Where(word => word.At <= _clock.GetUtcNow()).OrderBy(word => word.At).ToList())
            {
                _ = due.Remove(word);

                if (word.Answer)
                {
                    Answers(word.Agent);
                }
                else
                {
                    _ = Fails(word.Agent);
                }
            }
        }

        // The first answer is taken as the cause gone and restarts the rest once; after that one reason is tried at its own
        // pace, about twelve an hour however many agents it holds.
        var hours = _tries.GroupBy(tried => (int)(tried.Minute / 60)).ToDictionary(hour => hour.Key, hour => hour.Count());
        var said = string.Join(", ", hours.OrderBy(hour => hour.Key).Select(hour => hour.Value));
        Assert.True(hours.GetValueOrDefault(0) <= 13 + agents, $"first hour: {said}");
        Assert.True(hours.GetValueOrDefault(1) <= 13 && hours.GetValueOrDefault(2) <= 13, $"tries an hour: {said}");
    }

    // Once a runner that came and went works for good, every held agent is back within the confirmation and one pace:
    // taking each answer after a flap as another flap brought them back one every five minutes, ten in 48 (lens 1 on
    // 0ff41638). SPEC.md §11.1: answers within ten minutes of a relapse are no proof; the first after that restarts the rest.
    [Theory]
    [InlineData(0)]
    [InlineData(60)]
    [InlineData(180)]
    public void A_runner_that_came_and_went_brings_every_agent_back_soon_once_it_works(int liftAfterTwoHours)
    {
        var held = Enumerable.Range(0, 10).Select(_ => Agent()).ToList();
        held.ForEach(agent => Fails(agent));
        var lift = T0.AddHours(2).AddSeconds(liftAfterTwoHours);

        var back = Run(TimeSpan.FromHours(3), answered => answered < lift);

        Assert.All(held, agent => Assert.True(back.ContainsKey(agent), "every agent is back"));
        var last = back.Values.Max() - lift;
        Assert.True(last <= RunnerWaits<object>.Soon + RunnerWaits<object>.Most + TimeSpan.FromMinutes(2), $"all back after {last}");
    }

    // A relapse dated after now, which a clock set back leaves, is not a recent one: it held every answer as a flap until the
    // clock caught up (lens 1 on 0ff41638).
    [Fact]
    public void A_clock_set_back_after_a_relapse_does_not_hold_up_recovery()
    {
        var first = Agent();
        _ = Fails(first);
        _ = Run(TimeSpan.FromMinutes(3), _ => true);
        _clock.Sleep(TimeSpan.FromHours(-3));
        var since = _clock.GetUtcNow();
        var held = Enumerable.Range(0, 10).Select(_ => Agent()).ToList();
        held.ForEach(agent => Fails(agent));

        var back = Run(TimeSpan.FromMinutes(30), _ => false);

        Assert.All(held, agent => Assert.True(back.ContainsKey(agent), "every agent is back"));
        Assert.True(back.Values.Max() - since < RunnerWaits<object>.Soon, $"all back after {back.Values.Max() - since}");
    }

    // Moves the clock ten seconds at a time. Each restarted process answers twenty seconds after its try, then fails ten
    // seconds later when failsAfter says so for when it answered. Returns when each agent first answered and stayed working.
    private Dictionary<AgentIdentity, DateTimeOffset> Run(TimeSpan length, Func<DateTimeOffset, bool> failsAfter)
    {
        var seen = _tries.Count;
        var due = new List<(DateTimeOffset At, AgentIdentity Agent, bool Answer)>();
        var back = new Dictionary<AgentIdentity, DateTimeOffset>();
        var until = _clock.GetUtcNow() + length;

        while (_clock.GetUtcNow() < until)
        {
            _clock.Advance(TimeSpan.FromSeconds(10));

            foreach (var (agent, minute) in _tries.Skip(seen))
            {
                due.Add((T0.AddMinutes(minute).AddSeconds(20), agent, true));
            }

            seen = _tries.Count;

            foreach (var word in due.Where(word => word.At <= _clock.GetUtcNow()).OrderBy(word => word.At).ToList())
            {
                _ = due.Remove(word);

                if (!word.Answer)
                {
                    _ = Fails(word.Agent);
                }
                else if (failsAfter(word.At))
                {
                    Answers(word.Agent);
                    due.Add((word.At.AddSeconds(10), word.Agent, false));
                }
                else
                {
                    Answers(word.Agent);
                    _ = back.TryAdd(word.Agent, word.At);
                }
            }
        }

        return back;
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

        /// <summary>Moves the time of day and no timer, as a machine asleep or a clock set by hand does.</summary>
        public void Sleep(TimeSpan by)
        {
            _now += by;
            _alarms.ForEach(alarm => alarm.Put(by));
        }

        private sealed class Alarm(ManualClock clock, Action fire) : ITimer
        {
            public DateTimeOffset? At { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                At = dueTime == Timeout.InfiniteTimeSpan ? null : clock._now + dueTime;

                return true;
            }

            public void Put(TimeSpan by) => At += by;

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
