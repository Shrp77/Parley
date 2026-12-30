using Parley.Core;

namespace Parley.Cli;

/// <summary>Whom each broker that a node has reached says the person has stopped (SPEC.md §11.1).</summary>
/// <remarks>
/// <para>
/// <b>One for a table of processes, whichever project's loop heard it.</b> One checkout is one process for every project, and no broker
/// can see what another one was told, so only the node can keep a stop in all of them.
/// </para>
/// <para>
/// <b>A broker's last word stands until its next.</b> One that goes away has not said that the agent may start, so its word is kept for
/// as long as this process runs. A project that is no longer on this machine is another matter: nothing there could end the stop, so its
/// word goes with it (<see cref="Forget"/>).
/// </para>
/// <para>
/// <b>A project may be at two places</b>: on this machine, and at an address for the agents that reach it there. They are two brokers
/// that know nothing of each other, so each one's word is kept by itself. The word of the place an agent is at now takes the place of
/// whatever another place said of it, and of no other agent.
/// </para>
/// </remarks>
internal sealed class StoppedHere
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(string Project, string Place), HashSet<AgentIdentity>> _said = [];

    // Of agents that were in the project nowhere when they were named: these count once the agent is in it, which the start that asks
    // finds out from the registry (In), and touch nothing that another project's start waits for.
    private readonly Dictionary<(string Project, string Place), HashSet<AgentIdentity>> _aside = [];
    private readonly Dictionary<(string Project, string Place), CancellationToken> _speaking = [];
    private readonly Dictionary<AgentIdentity, List<(string? Project, Func<Task> Ask, CancellationToken Until)>> _declined = [];

    /// <summary>Takes a broker's whole list in place of its last one.</summary>
    /// <param name="project">The project that broker serves, or empty for a node that serves whatever it is asked.</param>
    /// <param name="stopped">Whom it says the person has stopped.</param>
    /// <param name="place">The address it is joined at, or empty for this machine's own project.</param>
    /// <param name="there">The agents that are in the project at that place, or null where that is not known.</param>
    /// <param name="aside">Whom else it says the person has stopped, who are in the project nowhere on this machine.</param>
    /// <returns>Those that no broker says are stopped any more, and that a start or a turn was declined for meanwhile.</returns>
    public IReadOnlyList<AgentIdentity> Say(
        string project,
        IEnumerable<AgentIdentity> stopped,
        string place = "",
        IEnumerable<AgentIdentity>? there = null,
        IEnumerable<AgentIdentity>? aside = null)
    {
        lock (_lock)
        {
            var now = stopped.ToHashSet();
            var before = _said.GetValueOrDefault((project, place))?.ToHashSet() ?? [];

            // One that moved here answers to this place alone. One left at the other place is still stopped there.
            foreach (var agent in there ?? [])
            {
                foreach (var (_, elsewhere) in _said.Where(said => said.Key.Project == project && said.Key.Place != place))
                {
                    if (elsewhere.Remove(agent))
                    {
                        _ = before.Add(agent);
                    }
                }

                foreach (var (_, elsewhere) in _aside.Where(said => said.Key.Project == project && said.Key.Place != place))
                {
                    if (elsewhere.Remove(agent))
                    {
                        _ = before.Add(agent);
                    }
                }
            }

            var keptAside = aside?.ToHashSet() ?? [];

            // A start declined for a word kept aside waits for that word to end, as for any other. One declined before the agent was taken out
            // of the project is asked again once: that stop counts no more, and one that does count declines it anew.
            var wasAside = _aside.GetValueOrDefault((project, place)) ?? [];
            before.UnionWith(wasAside);
            _aside[(project, place)] = keptAside;

            // What was declined before a new stop is undone by it, as a stop undoes the starts asked before it.
            foreach (var again in now.Except(before))
            {
                _ = _declined.Remove(again);
            }

            _said[(project, place)] = now;

            return LetGo(before.Except(now).Except(keptAside.Where(wasAside.Contains)));
        }
    }

    /// <summary>Notes which loop brings a project's word, as it joins.</summary>
    /// <param name="project">The project, or empty for a node that serves whatever it is asked.</param>
    /// <param name="loop">Ends with that loop.</param>
    /// <param name="place">As in <see cref="Say"/>.</param>
    public void Speaks(string project, CancellationToken loop, string place = "")
    {
        lock (_lock)
        {
            _speaking[(project, place)] = loop;
        }
    }

    /// <summary>Drops the word of a project that is no longer on this machine, unless a loop still brings it.</summary>
    /// <param name="project">The project.</param>
    /// <param name="ownOnly">Whether only this machine's own project has gone, so that what another place of the name said stands.</param>
    /// <returns>As <see cref="Say"/>.</returns>
    /// <remarks>A project moved to another broker under its own name may be joined there before the old loop is seen to have ended.</remarks>
    public IReadOnlyList<AgentIdentity> Forget(string project, bool ownOnly = false)
    {
        lock (_lock)
        {
            var before = new HashSet<AgentIdentity>();

            foreach (var place in _said.Keys.Where(said => said.Project == project && (!ownOnly || said.Place.Length == 0)).ToList())
            {
                if (_speaking.TryGetValue(place, out var loop) && !loop.IsCancellationRequested)
                {
                    continue;
                }

                _ = _speaking.Remove(place);
                before.UnionWith(_said[place]);
                _ = _said.Remove(place);

                if (_aside.Remove(place, out var aside))
                {
                    before.UnionWith(aside);
                }
            }

            return LetGo(before);
        }
    }

    /// <summary>The projects whose broker says an agent is stopped.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>Their names; empty when it may be started.</returns>
    public IReadOnlyList<string> In(AgentIdentity agent)
    {
        lock (_lock)
        {
            return [.. Saying(agent).Concat(_aside.Where(said => said.Value.Contains(agent)).Select(static said => said.Key.Project)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        }
    }

    /// <summary>Keeps the last start or turn that each project asked of an agent and was declined, for when it is stopped nowhere any more.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="project">The project that asked, or null for a node that serves whatever it is asked.</param>
    /// <param name="ask">Asks for it again.</param>
    /// <param name="until">Ends with the loop of the project that asked, after which it can ask for nothing.</param>
    /// <param name="stoppedIn">The project whose stop it was declined for.</param>
    /// <returns>Whether that stop ended as this was being declined, so that no word to come asks for it again.</returns>
    /// <remarks>Judged by that stop alone: a word that another project's broker keeps aside about the agent holds no start of it.</remarks>
    public bool Declined(AgentIdentity agent, string? project, Func<Task> ask, CancellationToken until, string stoppedIn)
    {
        lock (_lock)
        {
            if (!_declined.TryGetValue(agent, out var kept))
            {
                _declined[agent] = kept = [];
            }

            _ = kept.RemoveAll(one => string.Equals(one.Project, project, StringComparison.Ordinal));
            kept.Add((project, ask, until));

            return !In(agent).Contains(stoppedIn, StringComparer.Ordinal);
        }
    }

    /// <summary>Takes what was declined for an agent: it is asked again now, or one asked since has taken its place.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>What asks for the last of it that a project still here asked, whose turn serves every project, or null when there is none or the agent is stopped again.</returns>
    public Func<Task>? TakeDeclined(AgentIdentity agent)
    {
        lock (_lock)
        {
            return !Saying(agent).Any() && _declined.Remove(agent, out var kept) ? kept.FindLast(static one => !one.Until.IsCancellationRequested).Ask : null;
        }
    }

    /// <summary>Lets go of what was declined for an agent, which is not wanted any more.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="project">The project whose broker says so.</param>
    /// <param name="whoeverAsked">Whether what another project asked goes too.</param>
    /// <returns>Whether anything was kept.</returns>
    public bool ForgetDeclined(AgentIdentity agent, string? project, bool whoeverAsked)
    {
        lock (_lock)
        {
            if (!_declined.TryGetValue(agent, out var kept)
                || kept.RemoveAll(one => whoeverAsked || string.Equals(one.Project, project, StringComparison.Ordinal)) == 0)
            {
                return false;
            }

            return kept.Count > 0 || _declined.Remove(agent);
        }
    }

    /// <summary>Whether something that a project asked of an agent is kept.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="project">The project.</param>
    /// <returns>True while it is.</returns>
    public bool Keeps(AgentIdentity agent, string? project)
    {
        lock (_lock)
        {
            return _declined.TryGetValue(agent, out var kept) && kept.Exists(one => string.Equals(one.Project, project, StringComparison.Ordinal) && !one.Until.IsCancellationRequested);
        }
    }

    private IReadOnlyList<AgentIdentity> LetGo(IEnumerable<AgentIdentity> agents) =>
        [.. agents.Where(agent => _declined.ContainsKey(agent) && !Saying(agent).Any())];

    private IEnumerable<string> Saying(AgentIdentity agent) =>
        _said.Where(said => said.Value.Contains(agent)).Select(static said => said.Key.Project);
}
