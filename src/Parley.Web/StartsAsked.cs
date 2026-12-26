using System.Collections.Concurrent;
using Parley.Client.Views;

namespace Parley.Web;

/// <summary>When the person last asked, from a conversation, for each agent to start.</summary>
/// <remarks>
/// <b>Kept by the console, not by a page</b>, so a reload, a second window and a page with no script all say the same, and one press is
/// one start, from whichever project it was made: an agent is one process in all of them. A start is only asked of a node: nothing says that it failed, so one that has begun no turn in
/// <see cref="Patience"/> is said not to have worked. In memory only; a console that restarts forgets it.
/// </remarks>
/// <param name="clock">The clock, or null for the system's.</param>
public sealed class StartsAsked(TimeProvider? clock = null)
{
    /// <summary>How long a start has to begin a turn.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromMinutes(1);

    /// <summary>How long a start that did not work is still said.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<string, Asked> asked = new();
    private readonly TimeProvider clock = clock ?? TimeProvider.System;

    /// <summary>Notes that a start is about to be asked, unless one is under way.</summary>
    /// <param name="agent">The agent, by its key in every project (<see cref="Parley.Client.Views.NotWorkingHere.Key"/>).</param>
    /// <returns>When it was asked, or null when one asked less than <see cref="Patience"/> ago has begun no turn, so nothing more is to be asked.</returns>
    public DateTimeOffset? TryBegin(string agent)
    {
        var now = clock.GetUtcNow();
        var begun = false;

        asked.AddOrUpdate(
            agent,
            _ =>
            {
                begun = true;
                return new Asked(now);
            },
            (_, before) =>
            {
                begun = before.Refused || before.Ended is not null || now - (before.Waited ?? before.At) >= Patience;
                return begun ? new Asked(now) : before;
            });

        return begun ? now : null;
    }

    /// <summary>Notes that a start was refused, so it is said at once not to have worked.</summary>
    /// <param name="agent">The agent, by its key in every project (<see cref="Parley.Client.Views.NotWorkingHere.Key"/>).</param>
    /// <param name="at">When that start was asked, from <see cref="TryBegin"/>: a later one is not touched.</param>
    public void Refuse(string agent, DateTimeOffset at)
    {
        if (asked.TryGetValue(agent, out var last) && last.At == at)
        {
            _ = asked.TryUpdate(agent, last with { Refused = true }, last);
        }
    }

    /// <summary>Notes that the agent waits for memory now, so the time a start has to begin a turn counts from here.</summary>
    /// <param name="agent">The agent, by its key in every project (<see cref="Parley.Client.Views.NotWorkingHere.Key"/>).</param>
    /// <remarks>Without it a start that waited longer than <see cref="Patience"/> was said to have failed as it began.</remarks>
    public void Waits(string agent)
    {
        if (asked.TryGetValue(agent, out var last) && last is { Refused: false, Ended: null })
        {
            _ = asked.TryUpdate(agent, last with { Waited = clock.GetUtcNow() }, last);
        }
    }

    /// <summary>Notes that the person let a waiting start through, which is a press of its own whatever was asked before.</summary>
    /// <param name="agent">The agent, by its key in every project (<see cref="Parley.Client.Views.NotWorkingHere.Key"/>).</param>
    /// <returns>When.</returns>
    public DateTimeOffset LetThrough(string agent)
    {
        var now = clock.GetUtcNow();
        asked[agent] = new Asked(now);

        return now;
    }

    /// <summary>What to say of the last start asked.</summary>
    /// <param name="agent">The agent, by its key in every project (<see cref="Parley.Client.Views.NotWorkingHere.Key"/>).</param>
    /// <param name="lastTurn">When its last turn ended, or null when not known.</param>
    /// <returns>When one under way was asked, when one that did not work was, or one whose turn has ended; all null where there is
    /// nothing to say.</returns>
    /// <remarks>Asked only of an agent that still owes a word, so a turn that ended left the work unfinished. That was once thrown
    /// away as a start that took, and the person who pressed twice was told only that the agent was not working.</remarks>
    public (DateTimeOffset? Starting, DateTimeOffset? Failed, StartEnded? Ended) Of(string agent, DateTimeOffset? lastTurn)
    {
        if (!asked.TryGetValue(agent, out var last))
        {
            return (null, null, null);
        }

        var since = clock.GetUtcNow() - (last.Waited ?? last.At);

        if (since >= Kept)
        {
            _ = asked.TryRemove(new KeyValuePair<string, Asked>(agent, last));

            return (null, null, null);
        }

        // A turn that ended after it was asked is a start that took, and may be asked again at once.
        if (lastTurn is { } ended && ended > last.At)
        {
            _ = asked.TryUpdate(agent, last with { Ended = ended }, last);

            // One that waited for memory began when it was last seen to wait, not when it was asked for, which may be hours before.
            return (null, null, new StartEnded(last.Waited is { } waited && waited < ended ? waited : last.At, ended));
        }

        return since < Patience && !last.Refused ? (last.At, null, null) : (null, last.At, null);
    }

    private sealed record Asked(DateTimeOffset At, bool Refused = false, DateTimeOffset? Ended = null, DateTimeOffset? Waited = null);
}
