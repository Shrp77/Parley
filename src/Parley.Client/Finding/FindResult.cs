using Parley.Client.Rendering;
using Parley.Core;

namespace Parley.Client.Finding;

/// <summary>Why a project has no answer.</summary>
public enum FindMiss
{
    /// <summary>It answered.</summary>
    None,

    /// <summary>Its broker is not running, or can't be reached.</summary>
    NotRunning,

    /// <summary>Its broker did not answer in time, or could not answer.</summary>
    NoAnswer,

    /// <summary>Its broker is of an older Parley, which has no search.</summary>
    Older,
}

/// <summary>What one project answered.</summary>
/// <param name="Project">The project.</param>
/// <param name="Miss">Why it did not, or <see cref="FindMiss.None"/>.</param>
/// <param name="Page">What it found; nothing when it did not answer.</param>
/// <param name="Agents">Its agents whose name has the words.</param>
public sealed record ProjectFound(string Project, FindMiss Miss, FindPage Page, IReadOnlyList<AgentName> Agents);

/// <summary>An exchange or a message, and the project it is in.</summary>
/// <param name="Project">The project.</param>
/// <param name="Line">What was found.</param>
public sealed record FindHit(string Project, FoundLine Line)
{
    /// <summary>Gets how the exchange stands, in words.</summary>
    public ExchangeStanding Standing => ExchangeStanding.Of(Line.State, Line.Outcome, Line.SettledBy);

    /// <summary>Gets what sorts it among exchanges: what waits on the person, then what is open, then the rest.</summary>
    internal int Rank => Line.WaitsOnPerson ? 0 : Line.State == ExchangeState.Open ? 1 : 2;
}

/// <summary>What all projects answered so far, in the one order every surface draws (feature 084, FR-004).</summary>
/// <remarks>
/// Exchanges are sorted by what waits on the person, then what is open, then the rest, and the newest first in each; of
/// several numbers the one typed first is first. Messages, conversations and agents are the newest first, or by name.
/// </remarks>
public sealed class FindResult
{
    /// <summary>Puts the answers together.</summary>
    /// <param name="query">What was looked for.</param>
    /// <param name="asked">Every project that was asked, in the order of the projects.</param>
    /// <param name="answers">The answers that came.</param>
    /// <param name="older">Whether this goes on from an earlier read.</param>
    /// <param name="unlisted">Why this machine's projects could not all be listed, or null.</param>
    public FindResult(
        FindQuery query, IReadOnlyList<string> asked, IReadOnlyCollection<ProjectFound> answers, bool older = false, string? unlisted = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(asked);
        ArgumentNullException.ThrowIfNull(answers);

        Query = query;
        Asked = asked;
        Older = older;
        Unlisted = unlisted;
        Answers = [.. answers.OrderBy(answer => Place(asked, answer.Project))];

        var hits = Answers.SelectMany(answer => answer.Page.Lines.Select(line => new FindHit(answer.Project, line)));

        Hits = query.ByNumber
            ? [.. hits.OrderBy(hit => Place(query.Numbers, hit)).ThenBy(hit => hit.Rank).ThenByDescending(hit => hit.Line.AtUtc)]
            : [.. hits.OrderByDescending(hit => hit.Line.AtUtc)];

        Conversations = [.. Answers
            .SelectMany(answer => answer.Page.Conversations.Select(found => (answer.Project, Found: found)))
            .OrderByDescending(found => found.Found.AtUtc)];

        Agents = [.. Answers.SelectMany(answer => answer.Agents.Select(agent => (answer.Project, Agent: agent)))
            .OrderBy(found => found.Agent.Value, StringComparer.Ordinal)];
    }

    /// <summary>Gets what was looked for.</summary>
    public FindQuery Query { get; }

    /// <summary>Gets every project that was asked.</summary>
    public IReadOnlyList<string> Asked { get; }

    /// <summary>Gets the answers that came, in the order of the projects.</summary>
    public IReadOnlyList<ProjectFound> Answers { get; }

    /// <summary>Gets whether this goes on from an earlier read, so that it holds only older messages.</summary>
    public bool Older { get; }

    /// <summary>Gets why this machine's projects could not all be listed, or <see langword="null"/>.</summary>
    public string? Unlisted { get; }

    /// <summary>Gets the exchanges or the messages, in order.</summary>
    public IReadOnlyList<FindHit> Hits { get; }

    /// <summary>Gets the conversations whose name has the words, the newest first.</summary>
    public IReadOnlyList<(string Project, FoundConversation Found)> Conversations { get; }

    /// <summary>Gets the agents whose name has the words.</summary>
    public IReadOnlyList<(string Project, AgentName Agent)> Agents { get; }

    /// <summary>Gets the projects that have not answered yet.</summary>
    public IReadOnlyList<string> Waiting =>
        [.. Asked.Where(project => Answers.All(answer => !string.Equals(answer.Project, project, StringComparison.Ordinal)))];

    /// <summary>Gets the projects that could not be asked.</summary>
    public IReadOnlyList<ProjectFound> Missing => [.. Answers.Where(answer => answer.Miss != FindMiss.None)];

    /// <summary>Gets the projects whose older messages were not looked at.</summary>
    public IReadOnlyList<ProjectFound> Unread => [.. Answers.Where(answer => answer.Page.NextBefore > 0)];

    /// <summary>Gets how many things were found.</summary>
    public int Count => Hits.Count + Conversations.Count + Agents.Count;

    /// <summary>Gets whether every project was asked and everything in it was read, so that "none" may be said.</summary>
    public bool Whole => Waiting.Count == 0 && Missing.Count == 0 && Unread.Count == 0 && Unlisted is null && !Older;

    /// <summary>Gets whether the one thing that was found is marked, so that Enter opens it (FR-005).</summary>
    /// <remarks>Never while another could still come: with a project missing or messages unread, the one match may not be the only one.</remarks>
    public bool OneMarked => Count == 1 && Whole;

    private static int Place(IReadOnlyList<string> projects, string project)
    {
        for (var i = 0; i < projects.Count; i++)
        {
            if (string.Equals(projects[i], project, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return projects.Count;
    }

    private static int Place(IReadOnlyList<FindNumber> numbers, FindHit hit)
    {
        for (var i = 0; i < numbers.Count; i++)
        {
            if (numbers[i].Exchange == hit.Line.ExchangeId
                && (numbers[i].Project is not { } named || string.Equals(named, hit.Project, StringComparison.Ordinal)))
            {
                return i;
            }
        }

        return numbers.Count;
    }
}
