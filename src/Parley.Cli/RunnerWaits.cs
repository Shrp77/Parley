using Parley.Core;
using Parley.Headless;

namespace Parley.Cli;

/// <summary>
/// The agents of one node whose runner cannot take turns, and when to try one of them again (SPEC.md §11.1).
/// </summary>
/// <param name="clock">What time it is, and what wakes it.</param>
/// <param name="running">Whether a process is still the one this node runs for a checkout.</param>
/// <param name="restart">Restarts a checkout's process, once its turn is over. Never throws.</param>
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
/// <b>Only a process this node still runs is tried.</b> A freeze and a person's stop both end the process, so neither needs
/// a rule here: a stopped agent has no process to try, and is started by what starts it on any other day.
/// </para>
/// </remarks>
internal sealed class RunnerWaits(
    TimeProvider clock, Func<AgentIdentity, ResidentAgent, bool> running, Func<AgentIdentity, ResidentAgent, Task> restart)
    : RunnerWaits<ResidentAgent>(clock, running, restart);

/// <summary><see cref="RunnerWaits"/> over any kind of process, so its timing is tested with none.</summary>
/// <typeparam name="TProcess">What stands for a process.</typeparam>
/// <param name="clock">What time it is, and what wakes it.</param>
/// <param name="running">Whether a process is still the one this node runs for a checkout.</param>
/// <param name="restart">Restarts a checkout's process, once its turn is over. Never throws.</param>
internal class RunnerWaits<TProcess>(
    TimeProvider clock, Func<AgentIdentity, TProcess, bool> running, Func<AgentIdentity, TProcess, Task> restart)
    where TProcess : class
{
    /// <summary>The least time between two tries on this machine, and the wait before the first.</summary>
    internal static readonly TimeSpan Least = TimeSpan.FromMinutes(1);

    /// <summary>The most time between two tries, however long the cause lasts.</summary>
    internal static readonly TimeSpan Most = TimeSpan.FromMinutes(5);

    /// <summary>How long a try is left to show something before its agent may be tried again.</summary>
    /// <remarks>Longer than the longest turn, which a restart waits for and the restarted agent may then take: what it is for
    /// is a try that came to nothing, such as a process that did not start.</remarks>
    internal static readonly TimeSpan TryPatience = TurnBudget.Longest * 2;

    private readonly Lock _lock = new();
    private readonly Dictionary<AgentIdentity, Held> _held = [];
    private readonly Dictionary<RunnerProblemKind, Pace> _paces = [];
    private readonly Dictionary<AgentIdentity, long> _heard = [];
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
                _held[identity] = new Held(process, problem.Kind, Trying: false, was?.Tried ?? DateTimeOffset.MinValue);

                if (!_paces.TryGetValue(problem.Kind, out var pace))
                {
                    pace = _paces[problem.Kind] = new Pace(Least, now + Least);
                }

                // The runner said when, so nothing is tried sooner: the latest it said is the one that stands.
                if (problem.Resets is { } resets && resets > now)
                {
                    _paces[problem.Kind] = pace with { Due = resets };
                }
            }
            else if (_held.Remove(identity, out var was))
            {
                // It answered, so the cause has gone for everybody held for it. One already being tried is on its way.
                foreach (var (other, held) in _held.Where(entry => entry.Value.Kind == was.Kind && !entry.Value.Trying).ToList())
                {
                    _held[other] = held with { Trying = true, Tried = now };
                    again.Add((other, held.Process));
                }

                _paces[was.Kind] = new Pace(Least, now + Least);
            }

            Arrange(now);
        }

        Restart(again);

        return newly;
    }

    /// <summary>Tries one agent if one is due, and arranges the next look.</summary>
    internal void Look()
    {
        List<(AgentIdentity, TProcess)> again = [];

        lock (_lock)
        {
            var now = clock.GetUtcNow();

            foreach (var (identity, held) in _held.ToList())
            {
                // A try replaces the process, so one being tried is let be until its time is up.
                if (held.Trying && now - held.Tried >= TryPatience)
                {
                    _held[identity] = held with { Trying = false };
                }

                if (!_held[identity].Trying && !running(identity, held.Process))
                {
                    _ = _held.Remove(identity);
                }
            }

            if (now - _lastTry >= Least
                && _paces.Where(pace => pace.Value.Due <= now).OrderBy(pace => pace.Value.Due).Select(pace => pace.Key)
                    .Select(kind => _held.Where(entry => entry.Value.Kind == kind && !entry.Value.Trying)
                        .OrderBy(entry => entry.Value.Tried).Select(entry => (KeyValuePair<AgentIdentity, Held>?)entry)
                        .FirstOrDefault())
                    .FirstOrDefault(entry => entry is not null) is { } next)
            {
                var wait = _paces[next.Value.Kind].Wait * 2;

                wait = wait < Most ? wait : Most;
                _lastTry = now;
                _paces[next.Value.Kind] = new Pace(wait, now + wait);
                _held[next.Key] = next.Value with { Trying = true, Tried = now };
                again.Add((next.Key, next.Value.Process));
            }

            Arrange(now);
        }

        Restart(again);
    }

    // Wakes at the earliest time anything is due, or never when nothing is held. Called under the lock.
    private void Arrange(DateTimeOffset now)
    {
        foreach (var kind in _paces.Keys.Except(_held.Values.Select(held => held.Kind)).ToList())
        {
            _ = _paces.Remove(kind);
        }

        if (_paces.Count == 0)
        {
            _ = _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

            return;
        }

        var due = _paces.Values.Min(pace => pace.Due);

        // Never sooner than the least time after the last try, nor at once again when all that is due is being tried.
        var soonest = _lastTry == DateTimeOffset.MinValue ? now : _lastTry + Least;
        var at = due > soonest ? due : soonest;
        var wait = at > now ? at - now : Least;

        _timer ??= clock.CreateTimer(static self => ((RunnerWaits<TProcess>)self!).Look(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _ = _timer.Change(wait, Timeout.InfiniteTimeSpan);
    }

    // Outside the lock: a restart waits for a turn, and what the process says next comes back here.
    private void Restart(List<(AgentIdentity Identity, TProcess Process)> again)
    {
        foreach (var (identity, process) in again)
        {
            _ = restart(identity, process);
        }
    }

    /// <summary>An agent whose runner cannot take turns.</summary>
    /// <param name="Process">Its process, as last heard from.</param>
    /// <param name="Kind">Why.</param>
    /// <param name="Trying">Whether it was restarted and has shown nothing since.</param>
    /// <param name="Tried">When it last was, so each is tried in its turn.</param>
    private sealed record Held(TProcess Process, RunnerProblemKind Kind, bool Trying, DateTimeOffset Tried);

    /// <summary>How often agents held for one reason are tried.</summary>
    /// <param name="Wait">The wait that ended, or is ending, at <paramref name="Due"/>.</param>
    /// <param name="Due">When the next is due.</param>
    private sealed record Pace(TimeSpan Wait, DateTimeOffset Due);
}
