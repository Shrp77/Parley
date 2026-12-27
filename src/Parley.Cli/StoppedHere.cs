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
/// as long as this process runs.
/// </para>
/// </remarks>
internal sealed class StoppedHere
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, HashSet<AgentIdentity>> _said = new(StringComparer.Ordinal);
    private readonly Dictionary<AgentIdentity, (string? Project, Func<Task> Ask)> _declined = [];

    /// <summary>Takes a broker's whole list in place of its last one.</summary>
    /// <param name="project">The project that broker serves, or empty for a node that serves whatever it is asked.</param>
    /// <param name="stopped">Whom it says the person has stopped.</param>
    /// <returns>Those that no broker says are stopped any more, and that a start or a turn was declined for meanwhile.</returns>
    public IReadOnlyList<AgentIdentity> Say(string project, IEnumerable<AgentIdentity> stopped)
    {
        lock (_lock)
        {
            var now = stopped.ToHashSet();
            var before = _said.GetValueOrDefault(project) ?? [];

            // What was declined before a new stop is undone by it, as a stop undoes the starts asked before it.
            foreach (var again in now.Except(before))
            {
                _ = _declined.Remove(again);
            }

            _said[project] = now;

            return [.. before.Except(now).Where(agent => _declined.ContainsKey(agent) && !Saying(agent).Any())];
        }
    }

    /// <summary>The projects whose broker says an agent is stopped.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>Their names; empty when it may be started.</returns>
    public IReadOnlyList<string> In(AgentIdentity agent)
    {
        lock (_lock)
        {
            return [.. Saying(agent).Order(StringComparer.Ordinal)];
        }
    }

    /// <summary>Keeps the last start or turn that was declined for an agent, for when it is stopped nowhere any more.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="project">The project that asked, or null for a node that serves whatever it is asked.</param>
    /// <param name="ask">Asks for it again.</param>
    public void Declined(AgentIdentity agent, string? project, Func<Task> ask)
    {
        lock (_lock)
        {
            _declined[agent] = (project, ask);
        }
    }

    /// <summary>Takes what was declined for an agent: it is asked again now, or one asked since has taken its place.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>What asks for it, or null when nothing is kept or the agent is stopped again.</returns>
    public Func<Task>? TakeDeclined(AgentIdentity agent)
    {
        lock (_lock)
        {
            return !Saying(agent).Any() && _declined.Remove(agent, out var kept) ? kept.Ask : null;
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
            return _declined.TryGetValue(agent, out var kept)
                && (whoeverAsked || string.Equals(kept.Project, project, StringComparison.Ordinal))
                && _declined.Remove(agent);
        }
    }

    private IEnumerable<string> Saying(AgentIdentity agent) =>
        _said.Where(said => said.Value.Contains(agent)).Select(static said => said.Key);
}
