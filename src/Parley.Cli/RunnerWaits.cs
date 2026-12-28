using Parley.Core;
using Parley.Headless;

namespace Parley.Cli;

/// <summary>
/// The agents of one node whose runner cannot take turns, and when to try one of them again (SPEC.md §11.1).
/// </summary>
/// <param name="clock">What time it is, and what wakes it.</param>
/// <param name="running">The live process this node runs for a checkout, or null when it runs none.</param>
/// <param name="restart">Restarts a checkout's process, once its turn is over, and says what came of it.</param>
/// <remarks>
/// <para>
/// <b>One for each table of processes, not one for each project</b>: a node serving several projects runs one process for a
/// checkout all of them start, and its runner's sign-in is the machine's, so "at most one try a minute" can only be kept in
/// one place.
/// </para>
/// <para>
/// <b>A try is a restart of one agent.</b> A running process may hold the sign-in it started with, so another turn on it
/// proves nothing. The restarted agent is given a turn as any is; its runner answering is the proof the cause has gone, and
/// then every other agent held for the same reason is restarted.
/// </para>
/// <para>
/// <b>Only a process this node still runs is tried.</b> A person's stop ends the process, so it needs no rule
/// here: a stopped agent has no process to try.
/// </para>
/// </remarks>
internal sealed class RunnerWaits(
    TimeProvider clock, Func<AgentIdentity, ResidentAgent?> running, Func<AgentIdentity, ResidentAgent, Task<TryOutcome>> restart)
    : RunnerWaits<ResidentAgent>(clock, running, restart);

/// <summary>What came of trying an agent again.</summary>
internal enum TryOutcome
{
    /// <summary>It was restarted, or something else is already seeing to it: what its process shows next decides.</summary>
    InHand,

    /// <summary>
    /// Nobody could restart it now. One still running is tried again in its turn; one this try had already stopped is let
    /// go, and the next work for it starts it.
    /// </summary>
    Later,

    /// <summary>This node is no longer to start it, so it is let go.</summary>
    Never,
}

/// <summary><see cref="RunnerWaits"/> over any kind of process, so its timing is tested with none.</summary>
/// <typeparam name="TProcess">What stands for a process.</typeparam>
/// <param name="clock">What time it is, and what wakes it.</param>
/// <param name="running">The live process this node runs for a checkout, or null when it runs none.</param>
/// <param name="restart">Restarts a checkout's process, once its turn is over, and says what came of it.</param>
internal class RunnerWaits<TProcess>(
    TimeProvider clock, Func<AgentIdentity, TProcess?> running, Func<AgentIdentity, TProcess, Task<TryOutcome>> restart)
    where TProcess : class
{
    /// <summary>The least time between two tries on this machine, and the wait before the first.</summary>
    internal static readonly TimeSpan Least = TimeSpan.FromMinutes(1);

    /// <summary>The most time between two tries, however long the cause lasts.</summary>
    internal static readonly TimeSpan Most = TimeSpan.FromMinutes(5);

    /// <summary>How soon after an answer a failure means the runner comes and goes, and how long after that its answers are
    /// no proof the cause has gone.</summary>
    /// <remarks>Longer than <see cref="Most"/>: once tries are five minutes apart, a flapping runner's answers are too, and a
    /// window of five minutes took each as the cause gone, restarting every held agent at once and starting the pace again
    /// (security pass on 67d80c49).</remarks>
    internal static readonly TimeSpan Soon = Most * 2;

    /// <summary>How long a try is left to show something before its agent may be tried again.</summary>
    /// <remarks>Longer than the longest turn, which a restart waits for and the restarted agent may then take: what it is for
    /// is a try that came to nothing, such as a process that did not start.</remarks>
    internal static readonly TimeSpan TryPatience = TurnBudget.Longest * 2;

    private readonly Lock _lock = new();
    private readonly Dictionary<AgentIdentity, Held> _held = [];
    private readonly Dictionary<RunnerProblemKind, Pace> _paces = [];
    private readonly Dictionary<AgentIdentity, long> _heard = [];
    private readonly Dictionary<AgentIdentity, Answered> _answeredBefore = [];
    private readonly Dictionary<RunnerProblemKind, DateTimeOffset> _relapsed = [];
    private ITimer? _timer;
    private DateTimeOffset _lastTry = DateTimeOffset.MinValue;

    /// <summary>Takes what a checkout's process showed about its runner.</summary>
    /// <param name="identity">The checkout.</param>
    /// <param name="process">Its process.</param>
    /// <param name="standing">How its runner stands.</param>
    /// <returns>Whether this holds it for a reason it was not held for before.</returns>
    internal bool Stood(AgentIdentity identity, TProcess process, RunnerStanding standing)
    {
        ArgumentNullException.ThrowIfNull(standing);

        List<(AgentIdentity, TProcess)> again = [];
        var newly = false;

        lock (_lock)
        {
            // A process that was replaced may still have a word queued behind its successor's.
            if (_heard.TryGetValue(identity, out var last) && last > standing.Sequence)
            {
                return false;
            }

            _heard[identity] = standing.Sequence;

            var now = clock.GetUtcNow();

            if (standing.Problem is { } problem)
            {
                newly = !_held.TryGetValue(identity, out var was) || was.Kind != problem.Kind;

                // One that answered and fails again keeps when it was last tried, so its failing does not make it the first
                // to restart (security pass on a22d85d7).
                Answered? came = was is null && _answeredBefore.Remove(identity, out var gone) ? gone : null;
                var relapsed = came is { } own && Within(now, own.At);
                _held[identity] = new Held(
                    process, problem.Kind, Trying: false, was?.Tried ?? came?.Tried ?? DateTimeOffset.MinValue, problem.Resets,
                    relapsed || was?.CameAndWent == true);

                // A runner that answered this agent's turn a little while ago and fails it again has relapsed. Only this
                // agent's own answer counts: one still held whose old process is given a turn fails as it did, and another
                // account's limit says nothing of this one, and counting those kept every answer from restarting the rest
                // (lens 1 on b9e22896). It goes on at the wait reached when it answered, kept with its own answer, since
                // the agents its answer restarted answer too and the pace went back to a minute (lens 3 on ede10346), so
                // one that comes and goes is not restarted once a minute (security pass on 3b742d64), and its answers for
                // Soon after are no proof the cause has gone.
                if (relapsed && came is { } answered)
                {
                    _relapsed[problem.Kind] = now;

                    if (!_paces.TryGetValue(problem.Kind, out var pace) || pace.Wait < answered.Wait)
                    {
                        _paces[problem.Kind] = new Pace(answered.Wait, now + answered.Wait);
                    }
                }
                else
                {
                    _ = _paces.TryAdd(problem.Kind, new Pace(Least, now + Least));
                }
            }
            else if (_held.Remove(identity, out var was))
            {
                // The pace its reason is held for stays until Arrange, so it says the wait reached when this one answered.
                var reached = _paces.TryGetValue(was.Kind, out var pace) ? pace.Wait : Least;
                _answeredBefore[identity] = new Answered(was.Tried, now, reached);

                // It answered, so the cause has gone for everybody held for it: the rest are restarted (SPEC.md §11.1).
                // Unless its runner relapsed within Soon: one that comes and goes answers and fails over and over, and
                // taking each answer as the cause gone made held agents restart each other at the speed of a process start
                // (security passes on a22d85d7 and 67d80c49). Then the rest go on at their pace, which is not set back to
                // a minute, and the first answer once Soon has passed with no relapse restarts them (lens 1 on 0ff41638).
                var comesAndGoes = _relapsed.TryGetValue(was.Kind, out var relapsed) && Within(now, relapsed);

                if (!comesAndGoes)
                {
                    RestartTheRest(was.Kind, now, again);
                }

                if (!comesAndGoes)
                {
                    _paces[was.Kind] = new Pace(Least, now + Least);
                }
            }

            Arrange(now);
        }

        Restart(again);

        return newly;
    }

    /// <summary>Whether a checkout is held because its runner cannot take turns.</summary>
    /// <param name="identity">The checkout.</param>
    /// <returns>Whether it is held.</returns>
    internal bool Holds(AgentIdentity identity)
    {
        lock (_lock)
        {
            return _held.ContainsKey(identity);
        }
    }

    /// <summary>Lets a checkout go when the process taking its place is of another runner.</summary>
    /// <param name="identity">The checkout.</param>
    /// <param name="launch">The new process's launch number, so a late word of the old one holds nothing again.</param>
    /// <param name="another">Whether the process it was held for is of another runner than the new one.</param>
    /// <remarks>
    /// <para>
    /// <b>The reason was the old runner's, and says nothing of the new one</b> (SPEC.md §11.1): an account signed out of
    /// Claude Code does not stop Antigravity. Only Claude Code says that it has answered, so an agent moved off it was
    /// otherwise held for as long as the node ran, and restarted over and over to see whether it could take turns.
    /// </para>
    /// <para>
    /// <b>Nobody else is restarted for it.</b> It is not an answer: the old runner still cannot take turns, for every
    /// other agent held for the same reason.
    /// </para>
    /// <para>Called before the new process is where <c>running</c> finds it, so a look between the two cannot take the new
    /// process for a try of the old one.</para>
    /// </remarks>
    internal void ReplacedBy(AgentIdentity identity, long launch, Func<TProcess, bool> another)
    {
        ArgumentNullException.ThrowIfNull(another);

        lock (_lock)
        {
            if (!_held.TryGetValue(identity, out var held) || !another(held.Process))
            {
                return;
            }

            _ = _held.Remove(identity);
            _ = _answeredBefore.Remove(identity);
            _heard[identity] = Math.Max(launch, _heard.GetValueOrDefault(identity));

            Arrange(clock.GetUtcNow());
        }
    }

    /// <summary>Tries one agent if one is due, and arranges the next look.</summary>
    internal void Look()
    {
        List<(AgentIdentity, TProcess)> again = [];

        lock (_lock)
        {
            var now = clock.GetUtcNow();

            // A clock set back must not leave the next try as far off as it was moved.
            _lastTry = _lastTry > now ? now : _lastTry;

            foreach (var (kind, pace) in _paces.Where(pace => pace.Value.Due > now + Most).ToList())
            {
                _paces[kind] = pace with { Due = now + Most };
            }

            foreach (var (identity, held) in _held.ToList())
            {
                var process = running(identity);

                if (held.Trying && now - held.Tried < TryPatience)
                {
                    // A try replaces the process, so one being tried is let be until its time is up.
                    continue;
                }

                if (process is null)
                {
                    _ = _held.Remove(identity);
                }
                else if (held.Trying)
                {
                    _held[identity] = held with { Process = process, Trying = false };
                }
                else if (!ReferenceEquals(process, held.Process))
                {
                    // Somebody else restarted it. That is a try like any, so it is given the same time to show something.
                    _held[identity] = held with { Process = process, Trying = true, Tried = now };
                }
            }

            if (now - _lastTry >= Least
                && _held.Where(entry => Due(entry.Value) <= now).OrderBy(entry => Due(entry.Value))
                    .ThenBy(entry => entry.Value.Tried).Select(entry => (KeyValuePair<AgentIdentity, Held>?)entry)
                    .FirstOrDefault() is { } next)
            {
                var wait = (_paces.TryGetValue(next.Value.Kind, out var pace) ? pace.Wait : Least) * 2;

                wait = wait < Most ? wait : Most;
                _lastTry = now;

                // A try at an agent's own reset is not its reason's turn: the others keep the pace they had (SC-002).
                if (pace is null || pace.Due <= now)
                {
                    _paces[next.Value.Kind] = new Pace(wait, now + wait);
                }
                _held[next.Key] = next.Value with { Trying = true, Tried = now };
                again.Add((next.Key, next.Value.Process));
            }

            Arrange(now);
        }

        Restart(again);
    }

    // Whether something at `at` was within Soon of now. A time after now, which a clock set back leaves, is not: it would
    // otherwise hold every answer as a flap until the clock caught up (lens 1 on 0ff41638).
    private static bool Within(DateTimeOffset now, DateTimeOffset at) => now >= at && now - at < Soon;

    // When an agent may next be tried. One whose own limit resets after it was last tried is due then, whatever its reason's
    // pace, so it starts within a minute of that time (SC-002); any other when its reason's pace comes round. One held because its
    // runner came and went keeps to the pace even so, never before its reset: a runner that answers and fails
    // with a limit that resets a moment later, as a short rate limit does, was otherwise restarted once a minute, and with ten
    // agents still near that once each had gone ten minutes without (security pass on 4cfed6fc).
    private DateTimeOffset Due(Held held)
    {
        if (held.Trying)
        {
            return DateTimeOffset.MaxValue;
        }

        if (held.Resets is { } resets && held.Tried < resets && !held.CameAndWent)
        {
            return resets;
        }

        var paced = _paces.TryGetValue(held.Kind, out var pace) ? pace.Due : DateTimeOffset.MinValue;

        return held.From > paced ? held.From : paced;
    }

    // Restarts every agent held for a reason whose cause has gone. One already being tried is on its way, and one tried within
    // the minute waits its turn. One whose own limit has not reset yet waits for it: its runner said when, and another's answer
    // says nothing of a limit that may be another's (SPEC.md §11.1). Called under the lock.
    private void RestartTheRest(RunnerProblemKind kind, DateTimeOffset now, List<(AgentIdentity, TProcess)> again)
    {
        foreach (var (other, held) in _held.Where(entry =>
            entry.Value.Kind == kind && !entry.Value.Trying && entry.Value.From <= now
            && now - entry.Value.Tried >= Least).ToList())
        {
            _held[other] = held with { Trying = true, Tried = now };
            again.Add((other, held.Process));
        }
    }

    // Wakes when the next try is due, and at least every minute while anything is held: a timer does not count the time a
    // machine sleeps, so a wait of hours for a reset would end that much late. Called under the lock.
    private void Arrange(DateTimeOffset now)
    {
        foreach (var kind in _paces.Keys.Except(_held.Values.Select(held => held.Kind)).ToList())
        {
            _ = _paces.Remove(kind);
        }

        if (_held.Count == 0)
        {
            _ = _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

            return;
        }

        // Each agent by its own reset and its reason's pace, and none sooner than the least time after the last try.
        var due = _held.Values.Min(Due);
        var soonest = _lastTry == DateTimeOffset.MinValue ? now : _lastTry + Least;
        var at = due > soonest ? due : soonest;
        var wait = at > now && at - now < Least ? at - now : Least;

        _timer ??= clock.CreateTimer(static self => ((RunnerWaits<TProcess>)self!).Look(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _ = _timer.Change(wait, Timeout.InfiniteTimeSpan);
    }

    // Outside the lock: a restart waits for a turn, and what the process says next comes back here.
    private void Restart(List<(AgentIdentity Identity, TProcess Process)> again)
    {
        foreach (var (identity, process) in again)
        {
            _ = TryAsync(identity, process);
        }
    }

#pragma warning disable CA1031 // Do not catch general exception types
    private async Task TryAsync(AgentIdentity identity, TProcess process)
    {
        TryOutcome outcome;

        try
        {
            outcome = await restart(identity, process).ConfigureAwait(false);
        }
        catch
        {
            // Nothing awaits this. Whatever stopped the restart, such as the node loop it was made for ending, it is as
            // Later: one still running is still held and tried again, and one the try had already stopped is let go.
            outcome = TryOutcome.Later;
        }

        if (outcome == TryOutcome.InHand)
        {
            return;
        }

        lock (_lock)
        {
            // Only what this try marked: the process may have shown something since, or been replaced.
            if (!_held.TryGetValue(identity, out var held) || !held.Trying || !ReferenceEquals(held.Process, process))
            {
                return;
            }

            if (outcome == TryOutcome.Never)
            {
                _ = _held.Remove(identity);
            }
            else
            {
                _held[identity] = held with { Trying = false };
            }

            Arrange(clock.GetUtcNow());
        }
    }
#pragma warning restore CA1031

    /// <summary>An agent whose runner cannot take turns.</summary>
    /// <param name="Process">Its process, as last heard from.</param>
    /// <param name="Kind">Why.</param>
    /// <param name="Trying">Whether it was restarted and has shown nothing since.</param>
    /// <param name="Tried">When it last was, so each is tried in its turn.</param>
    /// <param name="Resets">When its own limit resets, if its runner said so. One agent's says nothing about another's, which
    /// may be a different limit or a different account.</param>
    /// <param name="CameAndWent">Whether this hold began with its runner failing it within Soon of answering it, kept through the hold.</param>
    private sealed record Held(
        TProcess Process, RunnerProblemKind Kind, bool Trying, DateTimeOffset Tried, DateTimeOffset? Resets,
        bool CameAndWent)
    {
        /// <summary>Gets the soonest it may be tried, whatever its reason's pace.</summary>
        public DateTimeOffset From => Trying ? DateTimeOffset.MaxValue : Resets ?? DateTimeOffset.MinValue;
    }

    /// <summary>How often agents held for one reason are tried.</summary>
    /// <param name="Wait">The wait that ended, or is ending, at <paramref name="Due"/>.</param>
    /// <param name="Due">When the next is due.</param>
    private sealed record Pace(TimeSpan Wait, DateTimeOffset Due);

    /// <summary>An agent whose runner answered after it was held.</summary>
    /// <param name="Tried">When it was last tried, kept should it fail again.</param>
    /// <param name="At">When it answered, so a failure soon after is its runner coming and going.</param>
    /// <param name="Wait">The wait its reason had reached then, which a failure soon after goes on at.</param>
    /// <remarks>One entry for each agent that answered, kept while the node runs: bounded by the agents it holds.</remarks>
    private sealed record Answered(DateTimeOffset Tried, DateTimeOffset At, TimeSpan Wait);
}
