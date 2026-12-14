using System.Collections.Concurrent;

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
                begun = before.Refused || now - before.At >= Patience;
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

    /// <summary>What to say of the last start asked.</summary>
    /// <param name="agent">The agent, by its key in every project (<see cref="Parley.Client.Views.NotWorkingHere.Key"/>).</param>
    /// <param name="lastTurn">When its last turn ended, or null when not known.</param>
    /// <returns>When one under way was asked, or when one that did not work was; both null where there is nothing to say.</returns>
    public (DateTimeOffset? Starting, DateTimeOffset? Failed) Of(string agent, DateTimeOffset? lastTurn)
    {
        if (!asked.TryGetValue(agent, out var last))
        {
            return (null, null);
        }

        var since = clock.GetUtcNow() - last.At;

        // A turn that ended after it was asked is a start that took: the agent is at rest again for a reason of its own.
        if (lastTurn > last.At || since >= Kept)
        {
            _ = asked.TryRemove(new KeyValuePair<string, Asked>(agent, last));

            return (null, null);
        }

        return since < Patience && !last.Refused ? (last.At, null) : (null, last.At);
    }

    private sealed record Asked(DateTimeOffset At, bool Refused = false);
}
