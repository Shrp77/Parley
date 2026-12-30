using System.Text.Json.Nodes;
using Parley.Configuration;
using Parley.Core;

namespace Parley.Setup;

/// <summary>
/// Every change to an agent in this machine's Agents registry (SPEC.md §4.1.2): enrolling it, including it in a
/// project, recording its line there, taking it out of one, renaming it and forgetting it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Each edits an agent's fields in place, and none replaces a whole agent.</b> Replacing an agent's object
/// drops whatever another writer, a later version or a person put beside the fields it knows.
/// <c>AgentsRegistryWritesTests</c> holds that nothing outside this class assigns an agent's object.
/// </para>
/// <para>
/// <b>The caller holds the registry.</b> Every method works on the <c>agents</c> object of a file the caller read
/// under the catalogue's exclusive hold and writes back under the same hold, so a decision here and the write it
/// leads to are one act.
/// </para>
/// </remarks>
internal static class AgentsRegistry
{
    /// <summary>What a node runs to start an agent enrolled here.</summary>
    public const string Command = "claude";

    /// <summary>Enrols an agent on this machine, or brings an existing entry's name and folder up to date.</summary>
    /// <param name="agents">The registry's <c>agents</c> object.</param>
    /// <param name="identity">Which agent: the repository's <c>parleyAgentId</c>.</param>
    /// <param name="name">What this machine calls it.</param>
    /// <param name="workspace">The folder holding its <c>.mcp.json</c>.</param>
    /// <param name="launchNamesProjects">As <see cref="EnrolRefusal"/> takes it.</param>
    /// <param name="command">
    /// Launch command to record for this agent, or <see langword="null"/> to preserve an existing command or
    /// default to <see cref="Command"/>.
    /// </param>
    /// <returns>Null when it was written, or a sentence saying why not.</returns>
    /// <remarks>
    /// <b>A name is unique on the machine, so another agent holding it is refused rather than shared.</b> Two
    /// entries answering to one name would each collect the other's mail in every project both are in.
    /// </remarks>
    public static string? Enrol(
        JsonObject agents,
        AgentIdentity identity,
        string name,
        string workspace,
        bool launchNamesProjects = true,
        string? command = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspace);

        if (EnrolRefusal(agents, identity, name, launchNamesProjects, command) is { } refused)
        {
            return refused;
        }

        var agent = Entry(agents, identity, create: true)!;

        agent["name"] = name;
        agent["workspace"] = workspace;

        if (command is not null)
        {
            agent["command"] = command.Trim();
        }
        else if (!agent.ContainsKey("command"))
        {
            agent["command"] = Command;
        }

        if (!agent.ContainsKey("projects"))
        {
            agent["projects"] = new JsonObject();
        }

        return null;
    }

    /// <summary>Why <see cref="Enrol"/> would refuse, asked before anything else is written.</summary>
    /// <param name="agents">The registry's <c>agents</c> object.</param>
    /// <param name="identity">Which agent.</param>
    /// <param name="name">What this machine would call it.</param>
    /// <param name="launchNamesProjects">
    /// Whether the checkout's <c>.mcp.json</c> still names projects, or the caller has not looked. Only a caller that has
    /// read the file and found it moved passes false.
    /// </param>
    /// <param name="command">The launch command the enrolment would record, or null to keep what is held or the default.</param>
    /// <returns>Null when it would be written, or a sentence saying why not.</returns>
    /// <remarks>
    /// <para>
    /// <b>Its own method so an enrolment can ask before it writes the repository's files</b>, and a refusal never
    /// leaves a launch configuration written for an agent the registry does not hold.
    /// </para>
    /// <para>
    /// <b>An entry from before the move is refused rather than half moved</b>, while the checkout's file still names
    /// projects. It is in projects through the repository's old launch entries, which this cannot see; giving it a name and one
    /// project would read as moved and drop the rest, and nothing would say so. Once the file names none, which is a
    /// checkout another machine moved and this one pulled, there is nothing left to drop: enrolling it again is how this
    /// machine rejoins as the same agent (feature 034, user story 5, scenario 5).
    /// </para>
    /// </remarks>
    public static string? EnrolRefusal(
        JsonObject agents,
        AgentIdentity identity,
        string name,
        bool launchNamesProjects = true,
        string? command = null)
    {
        ArgumentNullException.ThrowIfNull(agents);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (command is not null)
        {
            if (string.IsNullOrWhiteSpace(command))
            {
                return "the launch command cannot be blank.";
            }

            if (command.Any(char.IsControl))
            {
                return "the launch command cannot contain control characters.";
            }

            // Said now, while the person is there to change it, and not at every start of an agent that can never answer.
            if (AgentRunner.CommandRefusal(command) is { } cannotRun)
            {
                return cannotRun;
            }
        }

        if (!AgentName.IsRole(name) || name is PersonSeat.Role or Facilitation.Role)
        {
            return $"{Quoting.Quoted(name)} is not a name an agent can have.";
        }

        if (HeldByAnother(agents, identity, name) is { } other)
        {
            return $"another agent on this machine is already called {Quoting.Quoted(name)}, at "
                + $"{Quoting.Flat(other)}. Choose another name, or rename that one first.";
        }

        var key = KeyOf(agents, identity);

        if (!agents.ContainsKey(key))
        {
            return null;
        }

        if (agents[key] is not JsonObject agent)
        {
            return "its entry in this machine's registry is not an object. Fix or remove it by hand first.";
        }

        if (!agent.ContainsKey("name") && !agent.ContainsKey("projects") && launchNamesProjects)
        {
            return "its entry in this machine's registry is from before this version. Run 'parley enroll --move' first.";
        }

        // Present is present, null included: the reader reports each of these, so writing over one would hide it.
        if (agent.ContainsKey("name") && !IsText(agent["name"]))
        {
            return "its name in this machine's registry is not text. Fix it by hand first.";
        }

        if (agent.ContainsKey("command") && !(IsText(agent["command"]) && agent["command"]!.GetValue<string>().Length > 0))
        {
            return "its command in this machine's registry is not text. Fix it by hand first.";
        }

        if (agent.ContainsKey("projects") && agent["projects"] is not JsonObject)
        {
            return "its projects in this machine's registry are not an object. Fix them by hand first.";
        }

        // Renaming is its own act, because every project the agent is in sees the new name: a name typed while
        // including it in one project must not rename it in the others.
        if (agent["name"] is JsonValue held && held.TryGetValue<string>(out var current)
            && !string.Equals(current, name, StringComparison.Ordinal))
        {
            return $"this agent is already called {Quoting.Quoted(current)} on this machine. Include it under that "
                + "name, or rename it first.";
        }

        return null;
    }

    /// <summary>Gives an agent the move carries into this registry its one name here, upgrading a line from before.</summary>
    /// <param name="agents">The registry's <c>agents</c> object.</param>
    /// <param name="identity">Which agent: the repository's <c>parleyAgentId</c>.</param>
    /// <param name="name">What this machine calls it from now on.</param>
    /// <param name="workspace">The folder holding its <c>.mcp.json</c>, kept only when the entry names none.</param>
    /// <returns>Null when it was written, or a sentence saying why not.</returns>
    /// <remarks>
    /// <para>
    /// <b>Its own method rather than <see cref="Enrol"/></b>, because Enrol refuses a line from before the move and
    /// refuses a second name, and the move exists to upgrade the first and, when a person chose one with
    /// <c>--name</c>, to settle the second. Everything else is the same: a name another agent holds is refused naming
    /// the holder, and nothing a hand edit left is written over.
    /// </para>
    /// <para>
    /// <b>The folder and the command a line already holds are kept.</b> The move found the repository through them, and
    /// a person may have written a command of their own there.
    /// </para>
    /// </remarks>
    public static string? Carry(JsonObject agents, AgentIdentity identity, string name, string workspace)
    {
        ArgumentNullException.ThrowIfNull(agents);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(workspace);

        if (!AgentName.IsRole(name) || name is PersonSeat.Role or Facilitation.Role)
        {
            return $"{Quoting.Quoted(name)} is not a name an agent can have.";
        }

        if (HeldByAnother(agents, identity, name) is { } other)
        {
            return $"another agent on this machine is already called {Quoting.Quoted(name)}, at "
                + $"{Quoting.Flat(other)}. Choose another name with --name, or rename that one first.";
        }

        var key = KeyOf(agents, identity);

        if (agents.ContainsKey(key) && agents[key] is not JsonObject)
        {
            return "its entry in this machine's registry is not an object. Fix or remove it by hand first.";
        }

        if (agents[key] is JsonObject held)
        {
            if (held.ContainsKey("command") && !(IsText(held["command"]) && held["command"]!.GetValue<string>().Length > 0))
            {
                return "its command in this machine's registry is not text. Fix it by hand first.";
            }

            if (held.ContainsKey("workspace") && !IsText(held["workspace"]))
            {
                return "its workspace in this machine's registry is not text. Fix it by hand first.";
            }

            if (held.ContainsKey("projects") && held["projects"] is not JsonObject)
            {
                return "its projects in this machine's registry are not an object. Fix them by hand first.";
            }
        }

        var agent = Entry(agents, identity, create: true)!;

        agent["name"] = name;

        if (!agent.ContainsKey("workspace"))
        {
            agent["workspace"] = workspace;
        }

        if (!agent.ContainsKey("command"))
        {
            agent["command"] = Command;
        }

        if (!agent.ContainsKey("projects"))
        {
            agent["projects"] = new JsonObject();
        }

        return null;
    }

    /// <summary>Includes an enrolled agent in a project, keeping whatever that inclusion already holds.</summary>
    /// <param name="agents">The registry's <c>agents</c> object.</param>
    /// <param name="identity">Which agent.</param>
    /// <param name="project">The project.</param>
    /// <param name="broker">Where the project is, when this machine reaches it by address; null to leave it as it is.</param>
    /// <returns>True when it is in the project now; false, and nothing written, when the agent is not enrolled here.</returns>
    public static bool Include(JsonObject agents, AgentIdentity identity, ProjectName project, string? broker = null)
    {
        ArgumentNullException.ThrowIfNull(agents);

        // A hand edit is never written over: it is refused, and the caller says so (IncludeRefusal).
        if (IncludeRefusal(agents, identity, project) is not null)
        {
            return false;
        }

        if (Projects(agents, identity, create: true) is not { } projects)
        {
            return false;
        }

        if (projects[project.Value] is not JsonObject inclusion)
        {
            inclusion = new JsonObject();
            projects[project.Value] = inclusion;
        }

        if (broker is not null)
        {
            inclusion["broker"] = broker;
        }

        return true;
    }

    /// <summary>Includes an enrolled agent in a project this machine describes, and in no other of that name.</summary>
    /// <param name="agents">The registry's <c>agents</c> object.</param>
    /// <param name="identity">Which agent.</param>
    /// <param name="project">The project.</param>
    /// <returns>As <see cref="Include"/>.</returns>
    /// <remarks>An address there is of another machine's project: the agent was in that one, and a person has now put it in this machine's own.</remarks>
    public static bool IncludeHere(JsonObject agents, AgentIdentity identity, ProjectName project)
    {
        if (!Include(agents, identity, project))
        {
            return false;
        }

        _ = (Projects(agents, identity, create: false)?[project.Value] as JsonObject)?.Remove("broker");

        return true;
    }

    /// <summary>Why <see cref="Include"/> would refuse because of a hand edit, asked before anything else is written.</summary>
    /// <param name="agents">The registry's <c>agents</c> object.</param>
    /// <param name="identity">Which agent.</param>
    /// <param name="project">The project it is being included in.</param>
    /// <returns>Null when it can be included, or a sentence saying why not.</returns>
    /// <remarks>
    /// An inclusion that is there but not an object is somebody's hand edit, which the reader reports; writing a fresh
    /// one over it would lose what they wrote and hide that it was ever there (review, lens 1, PR #122). Refused as
    /// <see cref="EnrolRefusal"/> refuses a <c>projects</c> that is not an object.
    /// </remarks>
    public static string? IncludeRefusal(JsonObject agents, AgentIdentity identity, ProjectName project)
    {
        ArgumentNullException.ThrowIfNull(agents);

        return agents[KeyOf(agents, identity)] is JsonObject agent
            && agent["projects"] is JsonObject projects
            && projects.ContainsKey(project.Value)
            && projects[project.Value] is not JsonObject
                ? $"its inclusion in {Quoting.Quoted(project.Value)} in this machine's registry is not an object. Fix it "
                  + "by hand first."
                : null;
    }

    /// <summary>Records an agent's ownership line in one project.</summary>
    /// <param name="agents">The registry's <c>agents</c> object.</param>
    /// <param name="identity">Which agent.</param>
    /// <param name="project">The project the line is for.</param>
    /// <param name="owns">The line, already validated, or null to clear it.</param>
    /// <returns>False, and nothing written, when the agent is not in that project on this machine.</returns>
    /// <remarks>
    /// <b>No inclusion, no line.</b> An agent that is not in the project here has nowhere on this machine for the line
    /// to live, and writing one would include it by the back door.
    /// </remarks>
    public static bool SetOwns(JsonObject agents, AgentIdentity identity, ProjectName project, string? owns)
    {
        ArgumentNullException.ThrowIfNull(agents);

        if (Projects(agents, identity, create: false)?[project.Value] is not JsonObject inclusion)
        {
            return false;
        }

        if (owns is null)
        {
            inclusion.Remove("owns");
        }
        else
        {
            inclusion["owns"] = owns;
        }

        return true;
    }

    /// <summary>Takes an agent out of one project on this machine, leaving the rest of it alone.</summary>
    /// <param name="agents">The registry's <c>agents</c> object.</param>
    /// <param name="identity">Which agent.</param>
    /// <param name="project">The project it leaves.</param>
    /// <returns>Whether it was in that project.</returns>
    public static bool Exclude(JsonObject agents, AgentIdentity identity, ProjectName project)
    {
        ArgumentNullException.ThrowIfNull(agents);

        return Projects(agents, identity, create: false)?.Remove(project.Value) ?? false;
    }

    /// <summary>Gives an enrolled agent a new name on this machine.</summary>
    /// <param name="agents">The registry's <c>agents</c> object.</param>
    /// <param name="identity">Which agent.</param>
    /// <param name="name">Its new name.</param>
    /// <returns>Null when it was renamed, or a sentence saying why not.</returns>
    public static string? Rename(JsonObject agents, AgentIdentity identity, string name)
    {
        ArgumentNullException.ThrowIfNull(agents);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (!AgentName.IsRole(name) || name is PersonSeat.Role or Facilitation.Role)
        {
            return $"{Quoting.Quoted(name)} is not a name an agent can have.";
        }

        if (Entry(agents, identity, create: false) is not { } agent)
        {
            return "this machine has no such agent.";
        }

        if (HeldByAnother(agents, identity, name) is { } other)
        {
            return $"another agent on this machine is already called {Quoting.Quoted(name)}, at {Quoting.Flat(other)}.";
        }

        agent["name"] = name;

        return null;
    }

    /// <summary>Removes an agent from this machine's registry.</summary>
    /// <param name="agents">The registry's <c>agents</c> object.</param>
    /// <param name="identity">Which agent.</param>
    /// <returns>Null when it was removed or was not there, or a sentence saying why not.</returns>
    /// <remarks>
    /// <b>Refused while the agent is still in a project.</b> Forgetting it then would leave each of those projects
    /// with an agent nothing on this machine can start, and nobody told. Leaving each project first is what says so.
    /// </remarks>
    public static string? Forget(JsonObject agents, AgentIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(agents);

        // A `projects` that is not an object may hold inclusions this cannot read; forgetting the agent would drop them
        // unseen (review, lens 1, PR #122).
        if (agents[KeyOf(agents, identity)] is JsonObject agent && agent.ContainsKey("projects") && agent["projects"] is not JsonObject)
        {
            return "its projects in this machine's registry are not an object, so whether it is still in any cannot be "
                + "told. Fix them by hand first.";
        }

        if (Projects(agents, identity, create: false) is { Count: > 0 } projects)
        {
            return "it is still in " + string.Join(", ", projects.Select(p => Quoting.Quoted(p.Key)))
                + " on this machine. Take it out of each first.";
        }

        agents.Remove(KeyOf(agents, identity));

        return null;
    }

    /// <summary>The identity this registry enrols under a name, or null when there is not exactly one.</summary>
    /// <param name="agents">The registry's <c>agents</c> object.</param>
    /// <param name="role">The name, as this machine calls the agent: the role half of <c>role@machine</c>.</param>
    /// <returns>The identity, or null.</returns>
    /// <remarks>
    /// <b>By name, because a name is unique on a machine</b> and is what the agent attaches under: a broker's
    /// <c>role@machine</c> is this registry's name on this machine. A surface acting on a broker's row finds the entry by
    /// the identity the row carries when the row's folder is that entry's, and by this otherwise
    /// (<see cref="Enrolment.WithdrawAsync(string?, string?, AgentName, AgentIdentity, string?, CancellationToken)"/>): a
    /// name moves to another checkout after a rename. Two entries holding one name is a hand edit, and choosing one of
    /// them would be choosing which agent to change.
    /// </remarks>
    public static AgentIdentity? Named(JsonObject agents, string role)
    {
        ArgumentNullException.ThrowIfNull(agents);

        AgentIdentity? found = null;

        foreach (var (key, value) in agents)
        {
            if (value is not JsonObject entry
                || entry["name"] is not JsonValue held
                || !held.TryGetValue<string>(out var name)
                || !string.Equals(name, role, StringComparison.Ordinal))
            {
                continue;
            }

            if (found is not null || !AgentIdentity.TryRead(key, out var identity))
            {
                return null;
            }

            found = identity;
        }

        return found;
    }

    /// <summary>Which entry here a broker's row is for, when a surface acts on that row.</summary>
    /// <param name="agents">The registry's <c>agents</c> object.</param>
    /// <param name="role">The row's name on this machine: the role half of <c>role@machine</c>.</param>
    /// <param name="identity">The identity the row carries, or the default when the broker knows none.</param>
    /// <param name="workspace">The folder the row carries, or null.</param>
    /// <returns>The entry's identity, or why there is none.</returns>
    /// <remarks>
    /// <para>
    /// <b>One rule for every act on a row</b>: taking an agent out of a project and recording its ownership line both ask
    /// this, so the two cannot drift (review, round 20, PR #122). Before, the line was found by name alone, and two agents
    /// whose names were swapped with <c>--rename</c> before either attached again had a person's line, or Auto Accept's,
    /// written into the other agent's inclusion.
    /// </para>
    /// <para>
    /// <b>The row's identity, when its entry here is the same checkout.</b> A name moves to another checkout after a
    /// rename, and an identity is borrowed when a repository is copied, so neither alone says which agent the row is.
    /// With no identity on the row, the name is all there is. With one that the name's entry does not carry, the name is
    /// another agent's now, and nothing is chosen.
    /// </para>
    /// </remarks>
    internal static RowEntry ForRow(JsonObject agents, string role, AgentIdentity identity, string? workspace)
    {
        ArgumentNullException.ThrowIfNull(agents);

        if (identity.Known
            && workspace is { Length: > 0 }
            && Enrolment.WorkspaceOf(agents, identity) is { } listed
            && LocalFolder.Same(listed, workspace))
        {
            return new RowEntry(identity, Another: false);
        }

        if (Named(agents, role) is not { } named)
        {
            return new RowEntry(null, Another: false);
        }

        return identity.Known && named != identity ? new RowEntry(null, Another: true) : new RowEntry(named, false);
    }

    private static bool IsText(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out _);

    private static JsonObject? Entry(JsonObject agents, AgentIdentity identity, bool create)
    {
        var key = KeyOf(agents, identity);

        if (agents[key] is JsonObject agent)
        {
            return agent;
        }

        if (!create || agents.ContainsKey(key))
        {
            // Present and not an object is a hand edit the reader already reports; overwriting it would hide it.
            return null;
        }

        agent = new JsonObject();
        agents[key] = agent;

        return agent;
    }

    private static JsonObject? Projects(JsonObject agents, AgentIdentity identity, bool create)
    {
        if (Entry(agents, identity, create: false) is not { } agent)
        {
            return null;
        }

        if (agent["projects"] is JsonObject projects)
        {
            return projects;
        }

        if (!create || agent.ContainsKey("projects"))
        {
            return null;
        }

        projects = new JsonObject();
        agent["projects"] = projects;

        return projects;
    }

    /// <summary>An agent's entry, found by its identity however its key is spelled, changing nothing.</summary>
    /// <param name="agents">The registry's <c>agents</c> object, read and never changed.</param>
    /// <param name="identity">Which agent.</param>
    /// <returns>The entry, or null when there is none or it is not an object.</returns>
    /// <remarks>
    /// For readers: <see cref="KeyOf"/> rewrites a key spelled another way, which a writer about to save the file wants and a
    /// read that only looks must not do (review, round 16, PR #122).
    /// </remarks>
    internal static JsonObject? EntryOf(JsonObject agents, AgentIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(agents);

        if (agents[identity.ToString()] is JsonObject canonical)
        {
            return canonical;
        }

        foreach (var (key, value) in agents)
        {
            if (AgentIdentity.TryRead(key, out var spelled) && spelled == identity)
            {
                return value as JsonObject;
            }
        }

        return null;
    }

    /// <summary>The key an agent's entry is under, rewritten to the identity's one spelling where it stands.</summary>
    /// <param name="agents">The registry's <c>agents</c> object, changed in place when a key is spelled another way.</param>
    /// <param name="identity">Which agent.</param>
    /// <returns>The canonical key, whether or not an entry is there.</returns>
    /// <remarks>
    /// <b>By parsed identity, as the reader finds an entry</b>, never by the key's text: a hand-edited upper-case key was
    /// otherwise missed and a second entry written beside it, which the reader then refused as one agent named twice
    /// (review, lens 1 and lens 2, round 2, PR #122). <see cref="Enrolment.Canonicalise"/> does the same for a whole file
    /// as a writer reads it; this holds when a caller hands in an object that did not come through there.
    /// </remarks>
    internal static string KeyOf(JsonObject agents, AgentIdentity identity)
    {
        var canonical = identity.ToString();

        if (agents.ContainsKey(canonical))
        {
            return canonical;
        }

        for (var at = 0; at < agents.Count; at++)
        {
            var (key, value) = agents.GetAt(at);

            if (AgentIdentity.TryRead(key, out var spelled) && spelled == identity)
            {
                agents.RemoveAt(at);
                agents.Insert(at, canonical, value);

                break;
            }
        }

        return canonical;
    }

    private static string? HeldByAnother(JsonObject agents, AgentIdentity identity, string name)
    {
        foreach (var (key, value) in agents)
        {
            // By parsed identity: the same agent under a key spelled another way is not another agent.
            if ((AgentIdentity.TryRead(key, out var holder) && holder == identity) || value is not JsonObject other)
            {
                continue;
            }

            if (other["name"] is JsonValue held && held.TryGetValue<string>(out var text)
                && string.Equals(text, name, StringComparison.Ordinal))
            {
                return other["workspace"] is JsonValue where && where.TryGetValue<string>(out var path) ? path : key;
            }
        }

        return null;
    }
}

/// <summary>The entry a broker's row is for here, or why none is.</summary>
/// <param name="Whose">The entry's identity, or null when the row has none here.</param>
/// <param name="Another">True when this machine's entry of that name is a different agent from the row's.</param>
internal readonly record struct RowEntry(AgentIdentity? Whose, bool Another);
