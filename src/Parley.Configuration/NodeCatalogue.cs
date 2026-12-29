using System.Globalization;
using System.Text.Json;
using Parley.Core;

namespace Parley.Configuration;

/// <summary>One agent in one project on this machine (SPEC.md §4.1.2).</summary>
/// <param name="Owns">Its ownership line in that project, or null until one is accepted.</param>
/// <param name="Broker">Where the project is when it is reached by address, or null when this machine's own project file says.</param>
public sealed record Inclusion(string? Owns, string? Broker);

/// <summary>How this machine reaches one project its agents are included in (SPEC.md §4.1.2).</summary>
/// <param name="Addresses">Every distinct address an inclusion in the project names, in order; empty when none does.</param>
/// <param name="Local">Whether an inclusion names none, and so is reached at the project this machine describes.</param>
public sealed record ProjectReach(IReadOnlyList<string> Addresses, bool Local);

/// <summary>
/// This machine's Agents registry: which agents are here, what each is called, how to start it, and which
/// projects it is in (SPEC.md §4.1.2).
/// </summary>
/// <remarks>
/// <para>
/// <b>The launch command lives here rather than in the store, and that is the point.</b> It is
/// local configuration on the machine it applies to, so the broker holds no executable command
/// line at all — a smaller trusted surface than any arrangement where it does, and one that
/// stays smaller as the deployment spreads across machines. See SPEC.md §4.
/// </para>
/// <para>
/// <b>Nothing here reads a repository.</b> A repository's files are shared and committed, so a commit that
/// could reach this class could add a machine to a project or rename its agent. The file is the only source.
/// </para>
/// <para>
/// A file on the machine describes agents that are not running, which is the only state it is ever
/// read in, so an agent that has never run still has a record of how to start it.
/// </para>
/// <para>
/// <b>Listing an agent here is the consent to start it.</b> There is no second flag: a person on this machine
/// enrolled it.
/// </para>
/// <para>
/// <b>It lives in Configuration rather than Headless</b> because the node and the terminal both read
/// it, and the terminal has no business referencing the node's process host. It knows nothing of
/// brokers.
/// </para>
/// </remarks>
public sealed class NodeCatalogue
{
    /// <summary>The environment variable naming the registry file.</summary>
    public const string PathVariable = "PARLEY_NODE_CONFIG";

    /// <summary>The file name looked for at the root when nothing names one.</summary>
    public const string DefaultFileName = "node.json";

    private static readonly IReadOnlyDictionary<string, Inclusion> NoProjects = new Dictionary<string, Inclusion>();

    private readonly Dictionary<AgentIdentity, Entry> _agents;

    private NodeCatalogue(Dictionary<AgentIdentity, Entry> agents) => _agents = agents;

    /// <summary>Keys in the file that are not identities, for a node to report rather than swallow.</summary>
    public IReadOnlyList<string> Unreadable { get; private init; } = [];

    /// <summary>One agent in the file.</summary>
    /// <param name="Name">What this machine calls it, or null when the entry could not be used.</param>
    /// <param name="Command">How to start it, or null when the entry could not be used.</param>
    /// <param name="Workspace">Where to start it, or null to use the node's own directory.</param>
    /// <param name="Projects">The projects it is in.</param>
    /// <param name="Problem">Why the entry cannot be used, or null.</param>
    private sealed record Entry(
        string? Name,
        string? Command,
        string? Workspace,
        IReadOnlyDictionary<string, Inclusion> Projects,
        string? Problem)
    {
        public static Entry Unusable(string problem) => new(null, null, null, NoProjects, problem);

        public bool In(string? project) =>
            Problem is null && (project is null ? Projects.Count > 0 : Projects.ContainsKey(project));
    }

    /// <summary>The machine this registry describes.</summary>
    /// <remarks>
    /// Taken from <see cref="MachineName"/> rather than detected again here, because the adapter
    /// builds its own name from the same place and the two must not normalise differently -- two
    /// detections that disagreed would produce an agent this node could never match to a
    /// registry entry, and therefore never start.
    /// </remarks>
    public static string Machine => MachineName.Current;

    /// <summary>Where this machine's registry is, as an adapter finds it.</summary>
    /// <param name="variable">Reads an environment variable.</param>
    /// <returns>The file named by <see cref="PathVariable"/>, or <see cref="DefaultFileName"/> at the machine's root.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="variable"/> is null.</exception>
    /// <remarks>
    /// The same answer the node and the person's tools reach with no argument given (<c>ProjectResolution.NodeConfig</c>
    /// in Parley.Setup, which the adapter may not reference): a registry the adapter looked for somewhere else would read
    /// as a checkout nobody enrolled, on a machine where somebody did.
    /// </remarks>
    public static string PathFrom(Func<string, string?> variable)
    {
        ArgumentNullException.ThrowIfNull(variable);

        var named = variable(PathVariable);

        return string.IsNullOrWhiteSpace(named)
            ? Path.Combine(Path.GetFullPath(ProjectManifest.Locate(null, variable)), DefaultFileName)
            : named;
    }

    /// <summary>The ports of this machine at which its agents are told to find a project, with that project.</summary>
    /// <remarks>Whatever answers at one of them gets those agents, so another project must not be given it.</remarks>
    public IEnumerable<(string Project, int Port)> PortsHere =>
        from entry in _agents.Values
        from inclusion in entry.Projects
        let address = Uri.TryCreate(inclusion.Value.Broker, UriKind.Absolute, out var read) ? read : null
        where address is { IsLoopback: true }
        select (inclusion.Key, address.Port);

    /// <summary>Why one agent's entry cannot be used.</summary>
    /// <param name="identity">Which agent.</param>
    /// <returns>The problem, or null when the entry is usable or is not in this file.</returns>
    public string? ProblemOf(AgentIdentity identity) =>
        _agents.TryGetValue(identity, out var entry) ? entry.Problem : null;

    /// <summary>An empty registry: a machine that has been told about no agents.</summary>
    /// <remarks>
    /// Not an error. A deployment with no supervision is the ordinary state of a machine
    /// somebody has only registered agents on, and it must behave as "starts nothing" rather
    /// than refusing to run.
    /// </remarks>
    public static NodeCatalogue Empty { get; } = new([]);

    /// <summary>
    /// Reads the registry from one named file.
    /// </summary>
    /// <param name="path">The file, already resolved by the caller.</param>
    /// <returns>The registry, or <see cref="Empty"/> if there is no file or it cannot be read.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is blank.</exception>
    /// <remarks>
    /// <para>
    /// The node has no database path to look beside, because it does not know where the store is
    /// and has no business knowing: SPEC.md §4 has the broker own the file, and a node may be on
    /// a machine that cannot see it at all. So somebody has to name the file — but not this
    /// method.
    /// </para>
    /// <para>
    /// <b>The path is a parameter rather than something this class works out.</b> A registry
    /// resolved in two places disagrees exactly when it matters — under a supervisor, which starts a
    /// process with no shell environment — and silently, because a missing file reads as a machine
    /// that can start nothing.
    /// </para>
    /// <para>
    /// <b>Never for a node or a writer.</b> An unreadable file comes back as <see cref="Empty"/>, which reads as a machine
    /// with no agents: a node that used this joined saying it could start nothing (review, round 6, PR #122). Every reader
    /// that acts on the answer uses <see cref="TryReadFrom"/>, which says when the file could not be read; this stays for
    /// a caller that has just written the file it reads, as the tests do.
    /// </para>
    /// </remarks>
    public static NodeCatalogue ReadFrom(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        return TryReadFrom(path, out var catalogue, out _) ? catalogue : Empty;
    }

    /// <summary>Why a file at a path cannot be this machine's Agents registry, or null when its shape can be.</summary>
    /// <param name="path">The file.</param>
    /// <param name="text">What it holds, or null when it is not there (only a folder at the path is then a problem).</param>
    /// <returns>The problem, in a sentence naming the file, or null.</returns>
    /// <remarks>
    /// <para>
    /// <b>The one rule for what a registry may look like, asked by the reader and by every writer</b> (review, rounds 8
    /// and 9, PR #122). Each shape here once read as a registry with no agents somewhere, or crashed a reader, and a writer
    /// that read it as empty wrote over it: a folder at the path, an empty file (whitespace or a byte-order mark only),
    /// text that is not JSON, a root that is not an object, an <c>agents</c> spelled another way, and an <c>agents</c>
    /// that is not an object, <c>null</c> included. Only a file that is not there is empty.
    /// </para>
    /// <para>
    /// The agents themselves are not judged here: a key that is not an identity, or two that are one, are the reader's and
    /// the writers' own to say.
    /// </para>
    /// </remarks>
    public static string? Problem(string path, string? text)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (Directory.Exists(path))
        {
            return $"{path} is a folder, not a file, so it cannot be this machine's Agents registry.";
        }

        if (text is null)
        {
            return null;
        }

        if (text.Trim().Trim((char)0xFEFF).Trim().Length == 0)
        {
            return $"{path} is empty, so it cannot be read as this machine's Agents registry. Remove it, or put its agents back.";
        }

        try
        {
            using var document = StrictJson.Document(text);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                return $"{path} does not hold a JSON object, so it cannot be read as this machine's Agents registry.";
            }

            foreach (var member in root.EnumerateObject())
            {
                if (!string.Equals(member.Name, "agents", StringComparison.Ordinal)
                    && string.Equals(member.Name, "agents", StringComparison.OrdinalIgnoreCase))
                {
                    return MisspelledAgents(path, member.Name);
                }
            }

            return root.TryGetProperty("agents", out var agents) && agents.ValueKind != JsonValueKind.Object
                ? AgentsNotAnObject(path)
                : null;
        }
        catch (Exception unreadable) when (unreadable is JsonException or InvalidDataException)
        {
            return $"{path} is not readable JSON: {unreadable.Message}";
        }
    }

    /// <summary>What is said of an <c>agents</c> that is not an object, by the reader and by every writer.</summary>
    /// <param name="path">The file.</param>
    /// <returns>The sentence.</returns>
    public static string AgentsNotAnObject(string path) =>
        $"{path} has an \"agents\" member that is not an object, so it cannot be read as this machine's Agents registry.";

    /// <summary>What is said of an <c>agents</c> spelled another way, by the reader and by every writer.</summary>
    /// <param name="path">The file.</param>
    /// <param name="spelled">How the file spells it.</param>
    /// <returns>The sentence.</returns>
    public static string MisspelledAgents(string path, string spelled) =>
        $"{path} has \"{spelled}\" where Parley reads \"agents\", so the agents in it cannot be read. Rename the member \"agents\".";

    /// <summary>
    /// Reads a registry, saying whether it could be read at all.
    /// </summary>
    /// <param name="path">The file, already resolved by the caller.</param>
    /// <param name="catalogue">What was read, or <see cref="Empty"/> when it could not be.</param>
    /// <param name="problem">Why it could not be read, or null when it could.</param>
    /// <returns>Whether the file was readable.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is blank.</exception>
    /// <remarks>
    /// <para>
    /// <b>The distinction exists because the safe direction changes once a node is running.</b>
    /// At startup a malformed file yielding an empty registry is right, for the reason
    /// <see cref="ReadFrom"/> records: the failure becomes "nothing starts automatically", which
    /// somebody notices, rather than "the supervisor will not run", which takes a deployment down
    /// over a stray comma.
    /// </para>
    /// <para>
    /// A node watching the file cannot use that reading. Somebody half-way through saving leaves
    /// a moment of invalid JSON, and treating it as empty makes the node announce that it can
    /// start nothing — dropping roles it had already announced, because of a file that is about to
    /// be valid again. Keeping what it had is strictly better there, and it needs to know the
    /// difference between an empty registry and an unreadable one to do it.
    /// </para>
    /// <para>
    /// An absent file is readable and empty rather than unreadable. Deleting a registry is a
    /// deliberate act with an obvious meaning; a half-written one is an accident of timing.
    /// </para>
    /// <para>
    /// <b>One bad entry is that entry's problem.</b> It offers nothing and is reported through
    /// <see cref="Announceable"/>, and the other agents on the machine carry on.
    /// </para>
    /// </remarks>
    public static bool TryReadFrom(string path, out NodeCatalogue catalogue, out string? problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        catalogue = Empty;
        problem = null;

        if (Problem(path, null) is { } folder)
        {
            problem = folder;

            return false;
        }

        if (!File.Exists(path))
        {
            return true;
        }

        try
        {
            var text = StrictJson.ReadFile(path);

            // One checker for every reader and writer of the file (Problem), so no writer reads as empty what this
            // refuses, and writes over it (review, round 9, PR #122).
            if (Problem(path, text) is { } shape)
            {
                problem = shape;

                return false;
            }

            using var document = StrictJson.Document(text);

            if (!document.RootElement.TryGetProperty("agents", out var agents))
            {
                return true;
            }

            var entries = new Dictionary<AgentIdentity, Entry>();
            var strange = new List<string>();

            foreach (var entry in agents.EnumerateObject())
            {
                // **The key is an identity, and one that is not is reported rather than dropped.** A
                // hand-edited registry would otherwise read as a machine that can start nothing, and
                // such a machine joins successfully to say so.
                if (!AgentIdentity.TryRead(entry.Name, out var identity))
                {
                    strange.Add(entry.Name);

                    continue;
                }

                // **Two keys that are one identity make the registry ambiguous.** An identity is read past case and
                // spacing, so `7f3a…` and `7F3A…` are one agent; taking the last would let a hand edit, or a key pasted
                // twice, silently decide which entry speaks for it (review, PR #122).
                if (entries.ContainsKey(identity))
                {
                    problem = $"{path} lists the agent {identity} more than once, under keys that differ only in case or "
                        + "spacing, so Parley cannot tell which entry is that agent's. Keep one and remove the other.";

                    return false;
                }

                entries[identity] = ReadEntry(entry.Value);
            }

            catalogue = new NodeCatalogue(entries) { Unreadable = strange };

            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException
                                      or UnauthorizedAccessException)
        {
            problem = ex.Message;

            return false;
        }
    }

    /// <summary>Reads one agent, every value of which is somebody's hand edit until shown otherwise.</summary>
    /// <param name="agent">The value under its identity.</param>
    /// <returns>The entry, or an unusable one saying why.</returns>
    /// <remarks>
    /// A problem names the field and never repeats its value: what is shown here reaches a terminal and a log.
    /// </remarks>
    private static Entry ReadEntry(JsonElement agent)
    {
        if (agent.ValueKind != JsonValueKind.Object)
        {
            return Entry.Unusable("Its entry is not an object.");
        }

        // A name is what a move adds, so an entry with none and nothing else wrong is one from before it.
        if (!agent.TryGetProperty("name", out _) && !agent.TryGetProperty("projects", out _))
        {
            return Entry.Unusable("It has not been moved to this version. Run 'parley enroll --move'.");
        }

        if (!TryText(agent, "name", out var name) || !AgentName.IsRole(name))
        {
            return Entry.Unusable("Its name is not a valid role.");
        }

        if (name is PersonSeat.Role or Facilitation.Role)
        {
            return Entry.Unusable("Its name is reserved for a participant the broker provides.");
        }

        if (!TryText(agent, "command", out var command) || command is not { Length: > 0 })
        {
            return Entry.Unusable("Its command is missing or is not text.");
        }

        // The workspace is read here rather than taken from the broker's registry. That one's workspace is what
        // an adapter reported about where it ran last, not an instruction about where to run it; a node that
        // started a process in a directory a remote registration named would take a path from the network,
        // which §13's trust direction refuses.
        if (!TryText(agent, "workspace", out var workspace))
        {
            return Entry.Unusable("Its workspace is not text.");
        }

        if (!agent.TryGetProperty("projects", out var projects))
        {
            return new Entry(name, command, workspace, NoProjects, null);
        }

        if (projects.ValueKind != JsonValueKind.Object)
        {
            return Entry.Unusable("Its projects are not an object.");
        }

        var inclusions = new Dictionary<string, Inclusion>(StringComparer.Ordinal);

        foreach (var project in projects.EnumerateObject())
        {
            if (!ProjectName.IsValid(project.Name))
            {
                return Entry.Unusable("One of its projects does not have a valid name.");
            }

            if (ReadInclusion(project.Value, out var problem) is not { } inclusion)
            {
                return Entry.Unusable(problem!);
            }

            inclusions[project.Name] = inclusion;
        }

        return new Entry(name, command, workspace, inclusions, null);
    }

    private static Inclusion? ReadInclusion(JsonElement inclusion, out string? problem)
    {
        problem = null;

        if (inclusion.ValueKind != JsonValueKind.Object)
        {
            problem = "One of its projects is not an object.";

            return null;
        }

        if (!TryText(inclusion, "owns", out var owns) || !OwnershipStatement.IsValid(owns, out _))
        {
            problem = "One of its ownership lines is not a valid line.";

            return null;
        }

        if (!TryText(inclusion, "broker", out var broker))
        {
            problem = "One of its broker addresses is not text.";

            return null;
        }

        if (broker is null)
        {
            return new Inclusion(owns, null);
        }

        try
        {
            // An empty value would read as the default address, which nobody wrote.
            if (broker.Length == 0)
            {
                throw new InvalidOperationException();
            }

            return new Inclusion(owns, BrokerEndpoint.Read(_ => broker));
        }
        catch (InvalidOperationException)
        {
            problem = "One of its broker addresses is more than a host and a port.";

            return null;
        }
    }

    /// <summary>Reads a member that must be text when it is there.</summary>
    /// <param name="parent">The object.</param>
    /// <param name="member">The member.</param>
    /// <param name="text">Its text, or null when it is absent.</param>
    /// <returns>False when it is there and is not text.</returns>
    private static bool TryText(JsonElement parent, string member, out string? text)
    {
        text = null;

        if (!parent.TryGetProperty(member, out var value))
        {
            return true;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        text = value.GetString();

        return true;
    }

    /// <summary>
    /// How to start one agent, if this machine knows.
    /// </summary>
    /// <param name="identity">Which agent.</param>
    /// <returns>Its launch command, or <see langword="null"/>.</returns>
    public string? CommandFor(AgentIdentity identity) =>
        _agents.TryGetValue(identity, out var entry) ? entry.Command : null;

    /// <summary>
    /// Where to start one agent, if this machine says.
    /// </summary>
    /// <param name="identity">Which agent.</param>
    /// <returns>Its directory, or <see langword="null"/> if the registry does not say.</returns>
    public string? WorkspaceFor(AgentIdentity identity) =>
        _agents.TryGetValue(identity, out var entry) ? entry.Workspace : null;

    /// <summary>What this machine calls one agent.</summary>
    /// <param name="identity">Which agent.</param>
    /// <returns>Its role, or <see langword="null"/> when it is not enrolled here or its entry cannot be used.</returns>
    public string? NameOf(AgentIdentity identity) =>
        _agents.TryGetValue(identity, out var entry) ? entry.Name : null;

    /// <summary>What this machine calls the agent it holds at a folder, whose file may have lost its identity.</summary>
    /// <param name="identity">The identity the folder's file gives, or the default when it gives none.</param>
    /// <param name="folder">The folder.</param>
    /// <returns>The name <c>parley repair</c> takes, or null when this machine holds no one agent there.</returns>
    public string? NameAt(AgentIdentity identity, string folder)
    {
        var there = _agents
            .Where(agent => (!identity.Known || agent.Key == identity)
                && agent.Value.Problem is null
                && LocalFolder.Same(agent.Value.Workspace, folder))
            .Take(2)
            .ToList();

        return there is [var only] ? only.Value.Name : null;
    }

    /// <summary>The projects one agent is in on this machine.</summary>
    /// <param name="identity">Which agent.</param>
    /// <returns>Each project and what this machine holds for the agent there. Empty when it is in none.</returns>
    public IReadOnlyDictionary<string, Inclusion> ProjectsOf(AgentIdentity identity) =>
        _agents.TryGetValue(identity, out var entry) ? entry.Projects : NoProjects;

    /// <summary>The projects one agent's entry includes it in, for a writer that holds the registry and not the file.</summary>
    /// <param name="entry">The entry, as JSON.</param>
    /// <returns>Their names in order. Empty when it is in none, or when no reader could use the entry.</returns>
    public static IReadOnlyList<string> ProjectsIn(string entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        using var document = StrictJson.Document(entry);

        return [.. ReadEntry(document.RootElement).Projects.Keys.Order(StringComparer.Ordinal)];
    }

    /// <summary>Every project an agent this machine can start is included in, and the addresses those inclusions give.</summary>
    /// <remarks>
    /// <para>
    /// <b>What a node with no project named joins</b>: one loop per project here, so a checkout in two projects is one process
    /// (SPEC.md §4.1.2). Each project's addresses are every distinct <c>broker</c> its inclusions name, in order; an
    /// inclusion with none is reached at the project this machine describes, which <see cref="ProjectReach.Local"/> says.
    /// </para>
    /// <para>
    /// The caller decides what two addresses for one project mean. Nothing here picks one: a node announcing a project's
    /// agents to whichever broker was listed first would offer them to a broker that may not be that project's.
    /// </para>
    /// </remarks>
    public IReadOnlyDictionary<string, ProjectReach> Included =>
        _agents.Values
            .Where(entry => entry.Problem is null)
            .SelectMany(entry => entry.Projects)
            .GroupBy(inclusion => inclusion.Key, StringComparer.Ordinal)
            .ToDictionary(
                project => project.Key,
                project => new ProjectReach(
                    [.. project
                        .Select(inclusion => inclusion.Value.Broker)
                        .OfType<string>()
                        .Distinct(StringComparer.Ordinal)
                        .Order(StringComparer.Ordinal)],
                    project.Any(inclusion => inclusion.Value.Broker is null)),
                StringComparer.Ordinal);

    /// <summary>Every agent this machine can start.</summary>
    public IReadOnlyCollection<AgentIdentity> Identities =>
        [.. _agents.Where(agent => agent.Value.Problem is null).Select(agent => agent.Key)];

    /// <summary>
    /// Which agent a project means by a name.
    /// </summary>
    /// <param name="role">The agent half of the name, as the broker asks for it.</param>
    /// <param name="project">The project asking, or null to accept any.</param>
    /// <param name="identity">Which agent, when this returns true.</param>
    /// <param name="ambiguous">The workspaces that both hold it, when two do.</param>
    /// <returns><see langword="true"/> when exactly one agent holds that name and it is in the project.</returns>
    /// <remarks>
    /// <b>Two holders is refused rather than resolved.</b> Enrolling refuses it, so it is a hand edit, and an
    /// agent's name is the one thing Parley makes unforgeable — starting either would be guessing at identity,
    /// which Principle III exists to prevent. "First one wins" would depend on the order a dictionary was walked.
    /// </remarks>
    public bool TryResolve(
        string role,
        string? project,
        out AgentIdentity identity,
        out IReadOnlyList<string> ambiguous)
    {
        var holders = _agents
            .Where(agent => agent.Value.Problem is null && string.Equals(agent.Value.Name, role, StringComparison.Ordinal))
            .ToList();

        identity = default;
        ambiguous = [];

        if (holders.Count > 1)
        {
            ambiguous = [.. holders.Select(holder => holder.Value.Workspace ?? holder.Key.ToString())];

            return false;
        }

        if (holders.Count == 0 || !holders[0].Value.In(project))
        {
            return false;
        }

        identity = holders[0].Key;

        return true;
    }

    /// <summary>Every name this registry can start for a project, and what is in the way.</summary>
    /// <param name="project">The project, or null for any.</param>
    /// <returns>The names, the names held twice, and the entries that cannot be used.</returns>
    /// <remarks>
    /// What a node announces. A name held twice is left out and reported in every project, so a person
    /// addressing it is told rather than started against whichever entry was walked first.
    /// </remarks>
    public (IReadOnlyList<string> Names, IReadOnlyList<string> Contested, IReadOnlyList<CataloguedWorkspace> Unread)
        Announceable(string? project)
    {
        var holders = _agents.Values
            .Where(entry => entry.Name is not null)
            .GroupBy(entry => entry.Name!, StringComparer.Ordinal)
            .ToList();

        return (
            [.. holders
                .Where(name => name.Count() == 1 && name.Single().In(project))
                .Select(name => name.Key)
                .Order(StringComparer.Ordinal)],
            [.. holders.Where(name => name.Count() > 1).Select(name => name.Key).Order(StringComparer.Ordinal)],
            [.. _agents
                .Where(agent => agent.Value.Problem is not null)
                .Select(agent => new CataloguedWorkspace(agent.Key, agent.Value.Workspace, agent.Value.Problem))]);
    }

    /// <summary>This registry as a node joining a project at one address sees it: only the inclusions there that record it.</summary>
    /// <param name="project">The project joined.</param>
    /// <param name="address">The broker address it is joined at.</param>
    /// <param name="ownAddress">
    /// Where this machine's own description of the project says its broker is, which an inclusion recording no address
    /// is reached at; null when this machine does not describe the project.
    /// </param>
    /// <returns>The registry with every other inclusion in <paramref name="project"/> taken out.</returns>
    /// <remarks>
    /// <b>An address given with a project is a claim about where that project is</b>, and the registry records where each
    /// agent reaches it. A node told <c>up --project acme --broker &lt;address&gt;</c> announced every agent included in
    /// acme, whatever address its inclusion recorded, so an agent reached elsewhere was offered to a broker it does not
    /// attach to (review, lens 2, round 3, PR #122). Addresses are compared as normalised URIs.
    /// </remarks>
    public NodeCatalogue OnlyAt(string project, string address, string? ownAddress = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(address);

        var kept = new Dictionary<AgentIdentity, Entry>();

        foreach (var (identity, entry) in _agents)
        {
            kept[identity] = entry.Problem is null
                && entry.Projects.TryGetValue(project, out var inclusion)
                && !SameAddress(inclusion.Broker ?? ownAddress, address)
                    ? entry with
                    {
                        Projects = entry.Projects
                            .Where(each => !string.Equals(each.Key, project, StringComparison.Ordinal))
                            .ToDictionary(each => each.Key, each => each.Value, StringComparer.Ordinal),
                    }
                    : entry;
        }

        return new NodeCatalogue(kept) { Unreadable = Unreadable };
    }

    /// <summary>The agents included in a project whose inclusion records another address, or none.</summary>
    /// <param name="project">The project.</param>
    /// <param name="address">The address it is joined at.</param>
    /// <param name="ownAddress">Where this machine's own description of the project says its broker is, or null.</param>
    /// <returns>Their names, in order.</returns>
    public IReadOnlyList<string> ElsewhereIn(string project, string address, string? ownAddress = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(address);

        return
        [
            .. _agents.Values
                .Where(entry => entry.Problem is null
                    && entry.Projects.TryGetValue(project, out var inclusion)
                    && !SameAddress(inclusion.Broker ?? ownAddress, address))
                .Select(entry => entry.Name!)
                .Order(StringComparer.Ordinal),
        ];
    }

    /// <summary>Whether two broker addresses are one, compared as normalised URIs.</summary>
    private static bool SameAddress(string? recorded, string address) =>
        recorded is not null
        && Uri.TryCreate(recorded, UriKind.Absolute, out var left)
        && Uri.TryCreate(address, UriKind.Absolute, out var right)
        && Uri.Compare(left, right, UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0;

    /// <summary>What this machine calls each agent in a project, by identity.</summary>
    /// <param name="project">The project, or null for any.</param>
    /// <returns>The role of each identity in that project.</returns>
    public IReadOnlyDictionary<AgentIdentity, string> NamesIn(string? project) =>
        _agents
            .Where(agent => agent.Value.In(project))
            .ToDictionary(agent => agent.Key, agent => agent.Value.Name!);

    /// <summary>The identities of the agents in a project, whatever they are called now.</summary>
    /// <param name="project">The project, or null for any.</param>
    /// <returns>One identity per agent included in the project.</returns>
    /// <remarks>
    /// What a node announces beside the names, because an identity is what a start is for (SPEC.md §4.1.1): a
    /// broker holding a name this machine has since changed can still ask for the checkout by this.
    /// </remarks>
    public IReadOnlyList<AgentIdentity> StartableIn(string? project) =>
        [.. _agents.Where(agent => agent.Value.In(project)).Select(agent => agent.Key)];

    /// <summary>Describes this registry, for a supervisor's start-up line.</summary>
    /// <returns>The machine and how many agents it can start.</returns>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Machine}: {_agents.Count} agent(s)");
}

/// <summary>One entry in the Agents registry that cannot be used, and why.</summary>
/// <param name="Identity">Which agent it is.</param>
/// <param name="Workspace">Where it is, or null when the entry does not say.</param>
/// <param name="Problem">Why it cannot be used.</param>
/// <remarks>
/// <b>The problem travels with the entry rather than being thrown.</b> One bad entry must not stop a node
/// announcing the rest, and it must not vanish either: an agent that cannot be addressed for a reason nothing
/// states is the shape of defect this file exists to prevent.
/// </remarks>
public sealed record CataloguedWorkspace(AgentIdentity Identity, string? Workspace, string? Problem);
