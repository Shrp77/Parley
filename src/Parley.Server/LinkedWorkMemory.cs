using Parley.Core;

namespace Parley.Server;

/// <summary>What each agent said its background work was for, kept for a while after that work ended (SPEC.md §11.6).</summary>
/// <remarks>
/// <para>
/// <b>An agent whose helper has ended is still at work on it until it has read the result</b>, in the turn that runs or in the one it
/// begins next. The node's report only stops listing the helper, so the broker remembers its link until that turn ends, and after that
/// when the agent stopped.
/// </para>
/// <para>
/// <b>It goes by the order of events, never by how long ago one was.</b> A turn is known by when its node says it began, and a report by
/// its sequence number, so a report that is repeated or comes late changes nothing.
/// </para>
/// <para>
/// In memory only and bounded. Not safe for use by two threads at once: <see cref="BrokerRuntime"/> guards it with the lock it changes
/// running turns and background work under, so nobody reads a moment in which a helper is neither running nor ended.
/// </para>
/// </remarks>
internal sealed class LinkedWorkMemory
{
    private readonly Dictionary<AgentName, Held> _agents = [];

    /// <summary>Takes a node's report of what runs in the background.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="running">Each task it lists, with the link the agent gave it.</param>
    /// <param name="sequence">The report's number.</param>
    /// <param name="turn">When the turn that runs now began, or null when none is known.</param>
    /// <param name="turnOver">Whether the node says that no turn is still to read what ended before: see <see cref="TurnOver"/>.</param>
    /// <param name="now">Now, by the broker's clock.</param>
    /// <remarks>Only for a report that is newer than the last one: the caller refuses the others.</remarks>
    public void Listed(
        AgentName agent,
        IEnumerable<(string Id, TaskLink? Link)> running,
        long sequence,
        DateTimeOffset? turn,
        bool turnOver,
        DateTimeOffset now)
    {
        var held = Of(agent);
        var listed = running.ToDictionary(task => task.Id, task => task.Link, StringComparer.Ordinal);

        foreach (var (id, task) in held.Running.Where(task => !listed.ContainsKey(task.Key)).ToList())
        {
            _ = held.Running.Remove(id);

            // What ended while its node was away was followed by turns nobody here heard of, so nothing is claimed for it.
            if (!held.Away && task.Link is { } link)
            {
                held.Unread.Add(new Unread(link, task.Began, turn, sequence));
            }
        }

        held.Away = false;

        foreach (var (id, link) in listed)
        {
            held.Running[id] = new Task(
                held.Running.TryGetValue(id, out var was) ? was.Began : now,
                LinkedWork.Places(link) ? link : null);
        }

        if (held.Unread.Count > LinkedWork.MostUnread)
        {
            held.Unread.RemoveRange(0, held.Unread.Count - LinkedWork.MostUnread);
        }

        if (turnOver)
        {
            TurnOver(held, sequence, now);
        }
    }

    /// <summary>Takes the link an agent gave a task.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="id">The task. One that is not listed is passed over: its link comes with the report that lists it.</param>
    /// <param name="link">The link, or null for none.</param>
    public void Described(AgentName agent, string id, TaskLink? link)
    {
        if (_agents.TryGetValue(agent, out var held) && held.Running.TryGetValue(id, out var task))
        {
            held.Running[id] = task with { Link = LinkedWork.Places(link) ? link : null };
        }
    }

    /// <summary>A turn began: it is the one that reads what ended since the last.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="started">When it began, as its node says.</param>
    public void TurnStarted(AgentName agent, DateTimeOffset started)
    {
        if (!_agents.TryGetValue(agent, out var held))
        {
            return;
        }

        for (var i = 0; i < held.Unread.Count; i++)
        {
            held.Unread[i] = held.Unread[i] with { Turn = held.Unread[i].Turn ?? started };
        }
    }

    /// <summary>A turn ended, and what it read is over.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="started">When the turn began, which says which one it was.</param>
    /// <param name="ended">When it ended.</param>
    /// <param name="latest">Whether no end of this turn or of a later one was heard before.</param>
    /// <remarks>
    /// A turn whose beginning was never heard takes what waits for one too, unless its end is a repeat or comes late: what ended after
    /// it is for the next.
    /// </remarks>
    public void TurnEnded(AgentName agent, DateTimeOffset started, DateTimeOffset ended, bool latest)
    {
        if (!_agents.TryGetValue(agent, out var held))
        {
            return;
        }

        Stop(held, work => work.Turn is { } turn ? turn <= started : latest, ended);

        if (held.Gone is { } gone && gone < ended)
        {
            held.Gone = ended;
        }
    }

    /// <summary>A process was launched for an agent, or the same one announced again.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="token">The launch.</param>
    /// <param name="attached">Whether a session of it is attached.</param>
    /// <param name="reported">Whether what runs was reported since the launch, and so is the new process's own.</param>
    /// <param name="now">Now, by the broker's clock.</param>
    /// <remarks>A new process carries nothing on: what the last one did stopped when it went.</remarks>
    public void Launched(AgentName agent, string token, bool attached, bool reported, DateTimeOffset now)
    {
        var held = Of(agent);

        if (held.Token is { } was && !string.Equals(was, token, StringComparison.Ordinal))
        {
            var at = attached ? now : held.Gone ?? now;

            if (reported)
            {
                Stop(held, _ => true, at);
            }
            else
            {
                StopAll(held, at);
            }

            held.Gone = null;
        }

        held.Token = token;
    }

    /// <summary>An agent's last session went, and its process with it unless a turn still runs.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="now">Now, by the broker's clock.</param>
    public void Detached(AgentName agent, DateTimeOffset now)
    {
        if (_agents.TryGetValue(agent, out var held))
        {
            held.Gone = now;
        }
    }

    /// <summary>A machine's node left: how the turns it reported end is not heard.</summary>
    /// <param name="machine">The machine.</param>
    public void NodeLeft(string machine)
    {
        foreach (var held in _agents.Where(entry => entry.Key.Machine == machine).Select(entry => entry.Value))
        {
            held.Unread.Clear();
            held.Away = true;
        }
    }

    /// <summary>Forgets an agent.</summary>
    /// <param name="agent">The agent.</param>
    public void Forget(AgentName agent) => _ = _agents.Remove(agent);

    /// <summary>Carries what is known to an agent's new name.</summary>
    /// <param name="from">The old name.</param>
    /// <param name="to">The new one.</param>
    public void Renamed(AgentName from, AgentName to)
    {
        if (_agents.Remove(from, out var held))
        {
            _agents[to] = held;
        }
    }

    /// <summary>The linked work of an agent that has ended.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="alive">Whether a session of it is attached or a turn runs for it. When neither, its process has gone, and what it
    /// had running stopped then.</param>
    /// <returns>What its turn is still to read, then what it stopped working on, the oldest first.</returns>
    public IReadOnlyList<LinkedWork> Ended(AgentName agent, bool alive)
    {
        if (!_agents.TryGetValue(agent, out var held))
        {
            return [];
        }

        if (alive)
        {
            return [.. held.Unread.Select(work => new LinkedWork(work.Link, work.Began)), .. held.Stopped];
        }

        if (held.Gone is not { } gone || held.Away)
        {
            return held.Stopped.ToList();
        }

        // On a copy: a turn that is reported late may still say when it really ended.
        var left = new Held();
        left.Stopped.AddRange(held.Stopped);
        left.Unread.AddRange(held.Unread);

        foreach (var (id, task) in held.Running)
        {
            left.Running[id] = task;
        }

        StopAll(left, gone);

        return left.Stopped;
    }

    /// <summary>Ends what waited for a turn that this broker was not told of.</summary>
    /// <remarks>
    /// A turn is told only to the project that asked for it, and an agent works for every project it is in within one turn. Its node says
    /// its background work again as the turn ends, so the other projects know, and says it once the agent rests with nothing running
    /// and began no turn at all. What this same report is the first to leave out ended too late for that turn to read.
    /// </remarks>
    private static void TurnOver(Held held, long sequence, DateTimeOffset now) =>
        Stop(held, work => work.Turn is null && work.Sequence < sequence, now);

    private static void StopAll(Held held, DateTimeOffset at)
    {
        held.Unread.AddRange(held.Running.Values
            .Where(task => task.Link is not null)
            .Select(task => new Unread(task.Link!, task.Began, null, 0)));
        held.Running.Clear();

        Stop(held, _ => true, at);
    }

    private static void Stop(Held held, Predicate<Unread> over, DateTimeOffset at)
    {
        foreach (var work in held.Unread.FindAll(over))
        {
            var last = held.Stopped.FindIndex(stopped => stopped.Link == work.Link);
            var began = work.Began;

            if (last >= 0)
            {
                // Two helpers read in one turn are one piece of work, from when the first began.
                began = held.Stopped[last].Stopped == at && held.Stopped[last].Began < began ? held.Stopped[last].Began : began;
                held.Stopped.RemoveAt(last);
            }

            held.Stopped.Add(new LinkedWork(work.Link, began, at));
        }

        _ = held.Unread.RemoveAll(over);

        if (held.Stopped.Count > LinkedWork.MostStopped)
        {
            held.Stopped.RemoveRange(0, held.Stopped.Count - LinkedWork.MostStopped);
        }
    }

    private Held Of(AgentName agent)
    {
        if (!_agents.TryGetValue(agent, out var held))
        {
            _agents[agent] = held = new Held();
        }

        return held;
    }

    /// <summary>A running task.</summary>
    /// <param name="Began">When it was first listed.</param>
    /// <param name="Link">What the agent said it is for, when that is an exchange or a conversation.</param>
    private readonly record struct Task(DateTimeOffset Began, TaskLink? Link);

    /// <summary>A task that ended and whose result is not yet read.</summary>
    /// <param name="Link">What it was for.</param>
    /// <param name="Began">When it was first listed.</param>
    /// <param name="Turn">The turn that reads it, by when that began, or null until one begins.</param>
    /// <param name="Sequence">The report that no longer listed it.</param>
    private readonly record struct Unread(TaskLink Link, DateTimeOffset Began, DateTimeOffset? Turn, long Sequence);

    private sealed class Held
    {
        public Dictionary<string, Task> Running { get; } = new(StringComparer.Ordinal);

        public List<Unread> Unread { get; } = [];

        public List<LinkedWork> Stopped { get; } = [];

        /// <summary>The process it is known under.</summary>
        public string? Token { get; set; }

        /// <summary>When its last session went. Read only while none is attached.</summary>
        public DateTimeOffset? Gone { get; set; }

        /// <summary>Whether its node left and has not reported since.</summary>
        public bool Away { get; set; }
    }
}
