using System.Text.Json.Nodes;
using Parley.Configuration;

namespace Parley.Setup;

/// <summary>One parley server in a repository's launch configuration.</summary>
/// <param name="Key">The name it sits under.</param>
/// <param name="Project">The project it answers in, or null when it names none.</param>
/// <param name="Pinned">The project its <i>environment</i> names, or null.</param>
/// <param name="Agent">The role it speaks for, or null when it names nobody.</param>
/// <param name="Owns">What it tells peers it owns, or null.</param>
/// <param name="Broker">The address it is pinned to, or null.</param>
/// <param name="Command">What it runs, or null when it names nothing.</param>
/// <param name="Mismatched">Whether its key and its environment name different projects.</param>
/// <remarks>
/// <para>
/// <b><paramref name="Project"/> is taken from the environment first and the key second, because the
/// environment is what the adapter actually reads.</b> The key is how a client namespaces the server's
/// tools and how this tooling decides what it may write; it is not what decides which broker the agent
/// reaches. Where the two disagree, the running agent follows the environment, so anything reasoning
/// about which project an entry serves must follow it too.
/// </para>
/// <para>
/// <b><paramref name="Mismatched"/> exists so that disagreement is refused rather than resolved.</b>
/// It can only arise from a hand edit, and this file is edited by hand often — but the two readings
/// send a withdrawal to two different entries, and picking one silently is how the wrong project's
/// configuration gets deleted.
/// </para>
/// </remarks>
internal sealed record LaunchEntry(
    string Key,
    string? Project,
    string? Pinned,
    string? Agent,
    string? Owns,
    string? Broker,
    string? Command,
    bool Mismatched)
{
    /// <summary>Whether this is an entry this tooling wrote, rather than somebody else's server.</summary>
    /// <remarks>
    /// <para>
    /// <b>Broader than "names an agent", and the breadth is the point.</b> An entry carrying
    /// <c>PARLEY_PROJECT</c> or <c>PARLEY_BROKER</c> and no <c>PARLEY_AGENT</c> is this tooling's own
    /// entry with a name cleared out of it — the shape somebody leaves behind editing the file — and
    /// refusing to write there would refuse the repair.
    /// </para>
    /// <para>
    /// <b>A different question from whether it may be removed.</b> Deleting the wrong entry is worse
    /// than declining to write one. This asks only whether writing here would destroy something that
    /// was never ours.
    /// </para>
    /// <para>
    /// <b>It reads <see cref="Pinned"/> and never <see cref="Project"/>, which is the whole of what
    /// makes it work.</b> <c>Project</c> falls back to the key, so a stranger's server sitting at
    /// <c>parley-alpha</c> has a project of <c>alpha</c> merely by being there — and asking that would
    /// have declared every stranger ours and written straight over them. Caught by
    /// <c>StrangerKeyTests</c>, which is what it was written for.
    /// </para>
    /// </remarks>
    public bool Ours =>
        Agent is not null
        || Pinned is not null
        || Broker is not null
        || Owns is not null
        || string.Equals(Command, EnrollmentPlan.AdapterCommand, StringComparison.Ordinal);
}

/// <summary>
/// Reads the parley servers out of a launch configuration, leaving everything else alone.
/// </summary>
/// <remarks>
/// <para>
/// <b>A repository has as many enrolments as it has entries, and "the first one" is never the right
/// answer to what a repository is.</b> Every reader goes through here, so a repository enrolled under
/// any key reads as enrolled.
/// </para>
/// <para>
/// Everything that is not this tooling's is skipped rather than reported as damaged. A repository may
/// run any number of other MCP servers, and none of them is this program's business.
/// </para>
/// </remarks>
internal static class LaunchEntries
{
    /// <summary>Every parley server in an <c>mcpServers</c> object.</summary>
    /// <param name="servers">The object, or null when the file names no servers.</param>
    /// <returns>The entries this tooling owns, in the order the file holds them.</returns>
    /// <exception cref="InvalidDataException">Two servers share one name.</exception>
    /// <remarks>
    /// <b>A duplicated member is refused here as well as at the parse.</b>
    /// <c>{"parley-alpha": {…}, "parley-alpha": {…}}</c> is legal JSON and is what a careless merge
    /// produces. A file read through <see cref="StrictJson"/> never gets this far with one; an object
    /// built any other way would throw <c>ArgumentException</c> out of the enumerator, where nothing
    /// catches it, and <c>enroll apply</c> would stop part-way through a run, leaving the half-applied
    /// set that command refuses by design. Translated to the exception this codebase already means by
    /// "somebody's file is in a shape I will not merge into", which every caller of that path handles.
    /// </remarks>
    public static IReadOnlyList<LaunchEntry> Read(JsonObject? servers)
    {
        if (servers is null)
        {
            return [];
        }

        var found = new List<LaunchEntry>();

        foreach (var (key, node) in Members(servers))
        {
            var fromKey = LaunchConfiguration.ProjectOfOldKey(key);

            if (fromKey is null && !string.Equals(key, LaunchConfiguration.EntryKey, StringComparison.Ordinal))
            {
                continue;
            }

            // `node?["env"]` throws when the node is a string or an array: JsonNode's indexer calls
            // AsObject and refuses. Somebody's hand edit -- `"parley-alpha": "parley-mcp"` is an easy
            // thing to type -- and the caller's next move is to decide whether it may write there, so
            // an exception here is a crash where a refusal was needed.
            var env = (node as JsonObject)?["env"] as JsonObject;
            var fromEnv = Text(env, LaunchConfiguration.OldProjectVariable);

            // Read only for its refusal: the responder is the one setting an entry may make, and spelled twice in
            // different case which one a process sees depends on the platform (review, round 6, PR #122).
            _ = Text(env, LaunchConfiguration.ResponderVariable);

            found.Add(new LaunchEntry(
                key,
                fromEnv ?? fromKey,
                fromEnv,
                Text(env, LaunchConfiguration.OldAgentVariable),
                Text(env, EnrollmentPlan.OwnsVariable),
                Text(env, EnrollmentPlan.BrokerVariable),
                (node as JsonObject)?["command"] is JsonValue command
                && command.TryGetValue<string>(out var name)
                    ? name
                    : null,
                fromKey is not null
                    && fromEnv is not null
                    && !string.Equals(fromKey, fromEnv, StringComparison.Ordinal)));
        }

        return found;
    }

    /// <summary>The entry in a launch configuration that speaks for a project, and the key it sits under.</summary>
    /// <param name="servers">The <c>mcpServers</c> object, or null.</param>
    /// <param name="project">The project asked about, or null for the plain entry.</param>
    /// <returns>The key, and the entry there, or null when there is none.</returns>
    /// <remarks>
    /// <para>
    /// <b>Only an old file has an entry per project, and this reads one.</b> Enrolment writes the plain
    /// <see cref="LaunchConfiguration.EntryKey"/> and nothing else; an entry naming a project in its key or its
    /// environment is a file from before the Agents registry, which no membership is read from: accepting a line and
    /// withdrawing write only this machine's registry (SPEC.md §4.1.2).
    /// </para>
    /// <list type="number">
    /// <item>An entry whose key or environment names the project. When the key and the environment disagree the entry
    /// is still returned, flagged <see cref="LaunchEntry.Mismatched"/>, for the caller to refuse.</item>
    /// <item>The plain entry, when it names no project at all.</item>
    /// <item>Nothing, and the plain key.</item>
    /// </list>
    /// </remarks>
    public static (string Key, LaunchEntry? Existing) Landing(JsonObject? servers, string? project)
    {
        var entries = Read(servers);

        if (project is not null
            && entries.FirstOrDefault(entry =>
                string.Equals(LaunchConfiguration.ProjectOfOldKey(entry.Key), project, StringComparison.Ordinal)
                || (string.Equals(entry.Key, LaunchConfiguration.EntryKey, StringComparison.Ordinal)
                    && string.Equals(entry.Project, project, StringComparison.Ordinal))) is { } named)
        {
            return (named.Key, named);
        }

        if (entries.FirstOrDefault(entry =>
                string.Equals(entry.Key, LaunchConfiguration.EntryKey, StringComparison.Ordinal)
                && entry.Project is null) is { } plain)
        {
            return (plain.Key, plain);
        }

        return (LaunchConfiguration.EntryKey, null);
    }

    /// <summary>The object's members, refusing a file that names one server twice.</summary>
    /// <param name="servers">The object.</param>
    /// <returns>Every member, once.</returns>
    /// <exception cref="InvalidDataException">Two servers share one name.</exception>
    /// <remarks>
    /// The enumeration is materialised on purpose: the throw happens on the first move, and a lazy
    /// sequence would carry it into the middle of a caller's loop — which is exactly where an
    /// unhandled one did the damage this exists to stop.
    /// </remarks>
    private static IReadOnlyList<KeyValuePair<string, JsonNode?>> Members(JsonObject servers)
    {
        try
        {
            return [.. servers];
        }
        catch (ArgumentException duplicate)
        {
            throw new InvalidDataException(
                "\"mcpServers\" names one server twice, so this cannot tell which entry is which",
                duplicate);
        }
    }

    /// <summary>One environment variable, when it holds text.</summary>
    /// <param name="env">The entry's environment, or null.</param>
    /// <param name="name">The variable.</param>
    /// <returns>Its value, or null when it is absent, empty or not a string.</returns>
    /// <exception cref="InvalidDataException">The entry spells the variable twice, in different case.</exception>
    /// <remarks>
    /// Found in any case, because Windows reads a variable's name in any case
    /// (<see cref="LaunchConfiguration.IsParleyVariable"/>). Two spellings of one name are refused rather than one picked:
    /// which one a process sees depends on the platform, and a move choosing would be guessing at somebody's agent.
    /// </remarks>
    private static string? Text(JsonObject? env, string name)
    {
        if (env is null)
        {
            return null;
        }

        var spelled = env.Where(variable => LaunchConfiguration.SameVariable(variable.Key, name)).ToList();

        if (spelled.Count > 1)
        {
            throw new InvalidDataException(
                $"an entry sets {name} more than once, in different case, so this cannot tell which one is meant");
        }

        return spelled.Count == 1
            && spelled[0].Value is JsonValue value
            && value.TryGetValue<string>(out var text)
            && !string.IsNullOrWhiteSpace(text)
                ? text
                : null;
    }
}
