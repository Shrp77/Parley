using System.Text.Json;
using Parley.Core;

namespace Parley.Configuration;

/// <summary>
/// What a repository says it is to Parley: which agent it is, and nothing else (SPEC.md §4.1.2).
/// </summary>
/// <remarks>
/// <para>
/// <b>The repository says only who it is.</b> Its <c>.mcp.json</c> is checked in and shared by every machine and every
/// person with a copy, so anything it said about projects, names or brokers would let a commit decide what a machine does.
/// What the agent is called, which projects it is in and where they are is in this machine's Agents registry
/// (<see cref="NodeCatalogue"/>), found by this identity.
/// </para>
/// <para>
/// <b>An old file is recognised so that it can be refused by name.</b> A file from before the registry names projects in
/// its keys or sets an agent's name in an entry's environment. Reading it as saying nothing would attach an agent with no
/// word why; it is read as old, and whoever reads it says to run the move.
/// </para>
/// <para>
/// <b>Read-only, and forgiving in one direction only.</b> A file that cannot be read yields nothing and says why; a file
/// that is readable but names no Parley server yields nothing and does not. A repository running other tooling's servers
/// is the ordinary case and none of this program's business.
/// </para>
/// </remarks>
public sealed record LaunchConfiguration
{
    /// <summary>The file, inside a repository, that declares what it is to Parley.</summary>
    public const string FileName = ".mcp.json";

    /// <summary>The member carrying the repository's own identity.</summary>
    /// <remarks>
    /// Beside <c>mcpServers</c> rather than inside its entry, because it belongs to the repository and not to how one
    /// client starts one server.
    /// </remarks>
    public const string IdentityMember = "parleyAgentId";

    /// <summary>The one key an entry starting Parley's adapter has.</summary>
    /// <remarks>
    /// <para>
    /// <b>One key on every machine, whatever projects the agent is in.</b> The key is a component of every tool name the
    /// agent sees and of every permission rule a person writes for them, so a key per project made a client's approvals
    /// and an agent's vocabulary depend on which projects a machine had joined.
    /// </para>
    /// <para>
    /// <b>Spelled here and nowhere else.</b> <c>KeyRuleTests</c> holds every other spelling of it in <c>src</c> to this
    /// constant, because a second spelling is a second rule for which entry is Parley's.
    /// </para>
    /// </remarks>
    public const string EntryKey = "parley";

    /// <summary>What the key of an entry from before the Agents registry began with: one entry per project.</summary>
    /// <remarks>
    /// Read and never written. A file holding such an entry is from before the registry (<see cref="IsOld"/>), and the
    /// project its key names is one of this machine's memberships until the move carries it into the registry.
    /// </remarks>
    public const string OldEntryPrefix = EntryKey + "-";

    /// <summary>The variable an entry from before the Agents registry named its agent with.</summary>
    /// <remarks>
    /// Read and never written: a role in a committed file let a commit choose what an agent is called on every machine.
    /// The name is in this machine's registry now, and an entry still setting this is a file to move.
    /// </remarks>
    public const string OldAgentVariable = "PARLEY_AGENT";

    /// <summary>The variable an entry from before the Agents registry named its project with.</summary>
    /// <remarks>Read and never written, for the reason <see cref="OldAgentVariable"/> is.</remarks>
    public const string OldProjectVariable = "PARLEY_PROJECT";

    /// <summary>The project an entry from before the Agents registry names in its key.</summary>
    /// <param name="key">The name a server sits under.</param>
    /// <returns>The project, or null when the key names none.</returns>
    public static string? ProjectOfOldKey(string? key)
    {
        if (key is null || !key.StartsWith(OldEntryPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var project = key[OldEntryPrefix.Length..];

        return ProjectName.IsValid(project) ? project : null;
    }

    /// <summary>Whether a launch configuration's text is from before the Agents registry.</summary>
    /// <param name="text">The file's contents.</param>
    /// <returns>True when it names projects or an agent's name the way an old file did; false otherwise, unreadable included.</returns>
    /// <remarks>
    /// <b>The rule the adapter refuses an old file by, offered to a writer.</b> Enrolment asks it before it writes, so a
    /// file the adapter would refuse as old is never tidied into one it would accept with this machine's memberships lost.
    /// An unreadable file answers false here because its reader refuses it in its own words.
    /// </remarks>
    public static bool NamesProjects(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        try
        {
            using var document = StrictJson.Document(text);

            return document.RootElement.ValueKind == JsonValueKind.Object && Old(document.RootElement);
        }
        catch (Exception unreadable) when (unreadable is JsonException or InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>The variables that choose a machine's registry, root and name, refused when the checkout's own entry sets them.</summary>
    /// <remarks>
    /// Each is a legitimate setting for a test rig or a second account, which is why the adapter reads them from its
    /// environment. Set by an entry in a checked-in file, each would let a commit choose the registry that names this
    /// agent, or the machine half of its name, which SPEC.md §4.1.2 forbids. So the adapter will not start from one.
    /// </remarks>
    public static IReadOnlyList<string> ChosenByTheMachine { get; } =
        [NodeCatalogue.PathVariable, ProjectManifest.PathVariable, MachineName.Variable];

    private LaunchConfiguration(AgentIdentity identity, bool isOld, IReadOnlyList<string> entrySets, bool hasEntry)
    {
        StartsAdapter = isOld || (hasEntry && !entrySets.Any(set => ChosenByTheMachine.Contains(set, StringComparer.OrdinalIgnoreCase)));
        Identity = identity;
        IsOld = isOld;
        EntrySets = entrySets;
    }

    /// <summary>Whether a client that reads this file is left with a Parley adapter running, with or without a name.</summary>
    /// <remarks>
    /// An adapter running with no name reads its setup again and takes its name. A client that started none never will, since
    /// it reads this file once, so only a new process helps.
    /// </remarks>
    public bool StartsAdapter { get; }

    /// <summary>Which agent this repository is, or the default when it says nothing.</summary>
    public AgentIdentity Identity { get; }

    /// <summary>Whether the file is from before the Agents registry, and needs the move before it is used.</summary>
    public bool IsOld { get; }

    /// <summary>The <c>PARLEY_</c> variables the <c>parley</c> entry sets in its own environment, in the file's order.</summary>
    /// <remarks>
    /// Read from the file rather than from a process's environment, because only the file says which values a commit
    /// chose. An adapter inherits its environment from the client and the node as well, and cannot tell those apart from
    /// what the entry added; this list is what the entry added, so a variable that would let a commit pick which registry
    /// is read can be refused by name (SPEC.md §4.1.2).
    /// </remarks>
    public IReadOnlyList<string> EntrySets { get; }

    /// <summary>The one <c>PARLEY_</c> variable a <c>parley</c> entry may set: which model answers.</summary>
    /// <remarks>
    /// It decides nothing about who the agent is or where it connects, only what its messages are attributed to when a
    /// call does not say (SPEC.md §11.3), so a commit setting it reaches nothing this file exists to keep from a commit.
    /// </remarks>
    public const string ResponderVariable = "PARLEY_RESPONDER";

    /// <summary>
    /// The first <c>PARLEY_</c> variable the <c>parley</c> entry sets other than <see cref="ResponderVariable"/>, or null
    /// when it sets none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Refused, never ignored</b> (the owner, feature 034's Q2: keep refusing an entry's <c>PARLEY_</c> settings). The
    /// entry has no settings (SPEC.md §4.1.2): who the agent is, its projects and their brokers are this machine's, in its
    /// Agents registry. An ignored <c>PARLEY_BROKER</c> attached the agent where the registry said, and the person who
    /// wrote it was told nothing; refused, whoever reads the file says which variable and that a person takes it out.
    /// </para>
    /// <para>
    /// <b>One rule for every reader of the file.</b> The adapter and <c>parley waiting</c> both refuse by this, so the
    /// waiting hook never speaks for a checkout whose adapter took no name. A variable set in the machine's own
    /// environment, as a person sets <c>PARLEY_BROKER</c> for a tunnel, is not in this list: only the file says what a
    /// commit chose.
    /// </para>
    /// </remarks>
    public string? Refused => SpelledTwice ?? EntrySets.FirstOrDefault(set => !IsResponder(set));

    /// <summary>A <c>PARLEY_</c> variable the <c>parley</c> entry sets more than once in different case, or null.</summary>
    /// <remarks>
    /// Windows reads both spellings as one variable and Linux as two, so which value a process sees depends on the machine.
    /// The responder, the one setting an entry may make, is refused spelled twice as any other is (review, round 6,
    /// PR #122), and <see cref="Refused"/> names it first.
    /// </remarks>
    public string? SpelledTwice => EntrySets
        .GroupBy(set => set, StringComparer.OrdinalIgnoreCase)
        .FirstOrDefault(spellings => spellings.Skip(1).Any())?.First();

    /// <summary>Whether an entry's variable is one of Parley's, whatever its case.</summary>
    /// <param name="name">The variable's name, as the file spells it.</param>
    /// <returns>True when it starts with <c>PARLEY_</c> in any case.</returns>
    /// <remarks>
    /// <b>Case is ignored because Windows ignores it.</b> An environment variable's name is one name in any case there, so
    /// an entry setting <c>parley_node_config</c> sets <c>PARLEY_NODE_CONFIG</c>; a rule that compared exactly let it past
    /// (review, lens 2, 2026-12-01). Every reader of an entry's settings decides by this and <see cref="SameVariable"/>.
    /// </remarks>
    public static bool IsParleyVariable(string name) =>
        name.StartsWith(VariablePrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether two variable names are one variable on some platform Parley runs on.</summary>
    /// <param name="left">One name.</param>
    /// <param name="right">The other.</param>
    /// <returns>True when they differ at most in case.</returns>
    public static bool SameVariable(string? left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether an entry's variable is the responder, the one an entry may set, whatever its case.</summary>
    /// <param name="name">The variable's name.</param>
    /// <returns>True when it is <see cref="ResponderVariable"/>.</returns>
    public static bool IsResponder(string? name) => SameVariable(name, ResponderVariable);

    private const string VariablePrefix = "PARLEY_";

    /// <summary>Nothing: a folder with no launch configuration, which is most folders.</summary>
    public static LaunchConfiguration None { get; } = new(default, false, [], hasEntry: false);

    /// <summary>Reads what a workspace declares.</summary>
    /// <param name="workspace">The repository's directory.</param>
    /// <param name="configuration">What it declares, or <see cref="None"/>.</param>
    /// <param name="problem">Why it could not be read, or null.</param>
    /// <returns><see langword="true"/> when the folder could be looked at, whatever it held.</returns>
    /// <remarks>
    /// <b>"Could not be read" and "says nothing" are different answers</b>, and a node reports the first. A half-saved
    /// file that read as an empty one would lose the agent's identity, and the symptom is an agent that cannot be found
    /// for a reason nothing states.
    /// </remarks>
    public static bool TryRead(string? workspace, out LaunchConfiguration configuration, out string? problem)
    {
        configuration = None;
        problem = null;

        if (string.IsNullOrWhiteSpace(workspace))
        {
            return true;
        }

        var path = Path.Combine(workspace, FileName);

        // **Never looked up off this machine** (lens 2 run 125): one replaced by a link to a share would make every reader
        // sign in to that host, as the person. Opened without following any link that leads elsewhere, however the path
        // changes while it is opened (lens 2 round 13), and refused as unreadable rather than read as saying nothing.
        var (status, stream) = LocalOpen.File(path, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, followLink: true);

        using var opened = stream;

        switch (status)
        {
            case LocalOpenStatus.Missing:
                return true;
            case LocalOpenStatus.OffThisMachine or LocalOpenStatus.Changed:
                problem = $"{path} leads to another machine, and Parley does not look up a path there.";

                return false;
            case LocalOpenStatus.NotAFile:
                // A pipe here waited for ever (review, lens 2, Linux).
                problem = LocalOpen.NotAFileProblem(path);

                return false;
            case not LocalOpenStatus.Opened:
                problem = $"{path} could not be read.";

                return false;
        }

        try
        {
            using var document = StrictJson.Document(StrictJson.Read(opened!));
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                problem = $"{path} is not an object.";

                return false;
            }

            var identity = root.TryGetProperty(IdentityMember, out var written)
                && written.ValueKind == JsonValueKind.String
                && AgentIdentity.TryRead(written.GetString(), out var read)
                    ? read
                    : default;

            configuration = new LaunchConfiguration(
                identity,
                Old(root),
                EntryVariables(root),
                root.TryGetProperty("mcpServers", out var servers)
                    && servers.ValueKind == JsonValueKind.Object
                    && servers.TryGetProperty(EntryKey, out var entry)
                    && entry.ValueKind == JsonValueKind.Object);

            return true;
        }
        catch (Exception failure) when (failure is JsonException or IOException or UnauthorizedAccessException)
        {
            problem = failure.Message;

            return false;
        }
    }

    /// <summary>Finds the folder whose launch configuration a process started in <paramref name="startFolder"/> belongs to.</summary>
    /// <param name="startFolder">Where the process started.</param>
    /// <returns>The folder holding the file, or null when there is none to belong to.</returns>
    /// <remarks>
    /// <para>
    /// <b>A parent counts only inside a repository</b>, because a client may start a server in a subfolder. Outside one, a
    /// parent's file is whatever somebody left there: a <c>.mcp.json</c> in a shared scratch folder would otherwise decide
    /// which agent a process is. The walk stops at the first folder holding <c>.git</c> or a launch configuration.
    /// </para>
    /// <para>
    /// <b>Each step is opened as itself</b> (<see cref="LocalOpen"/>), so a path leading off this machine is never looked
    /// up and a link swapped in during the walk is never followed.
    /// </para>
    /// </remarks>
    public static string? Find(string startFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(startFolder);

        DirectoryInfo start;

        try
        {
            start = new DirectoryInfo(startFolder);
        }
        catch (Exception unusable) when (unusable is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        var inARepository = false;

        for (var folder = start; folder is not null && !inARepository; folder = folder.Parent)
        {
            inARepository = IsARepository(folder.FullName);
        }

        for (var folder = start; folder is not null; folder = inARepository ? folder.Parent : null)
        {
            var file = LocalOpen.Entry(Path.Combine(folder.FullName, FileName));

            if (file is LocalOpenStatus.OffThisMachine or LocalOpenStatus.Changed)
            {
                return null;
            }

            if (file == LocalOpenStatus.Opened)
            {
                return folder.FullName;
            }

            if (IsARepository(folder.FullName))
            {
                return null;
            }
        }

        return null;
    }

    private static bool IsARepository(string folder) =>
        LocalOpen.Entry(Path.Combine(folder, ".git")) == LocalOpenStatus.Opened;

    /// <summary>The <c>PARLEY_</c> variables the <c>parley</c> entry sets.</summary>
    /// <param name="root">The file.</param>
    /// <returns>Their names, empty when the entry sets none or is not there.</returns>
    private static string[] EntryVariables(JsonElement root)
    {
        if (!root.TryGetProperty("mcpServers", out var servers)
            || servers.ValueKind != JsonValueKind.Object
            || !servers.TryGetProperty(EntryKey, out var entry)
            || entry.ValueKind != JsonValueKind.Object
            || !entry.TryGetProperty("env", out var env)
            || env.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        return
        [
            .. env.EnumerateObject()
                .Select(variable => variable.Name)
                .Where(IsParleyVariable)
        ];
    }

    /// <summary>Whether a file is from before the Agents registry.</summary>
    /// <param name="root">The file.</param>
    /// <returns>True when an entry is keyed for one project, or sets an agent's name or project in its environment.</returns>
    private static bool Old(JsonElement root)
    {
        if (!root.TryGetProperty("mcpServers", out var servers) || servers.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (var server in servers.EnumerateObject())
        {
            // A key naming a project, by the project grammar: a server somebody else called `parley-Tools` is theirs.
            if (ProjectOfOldKey(server.Name) is not null)
            {
                return true;
            }

            if (string.Equals(server.Name, EntryKey, StringComparison.Ordinal)
                && server.Value.ValueKind == JsonValueKind.Object
                && server.Value.TryGetProperty("env", out var env)
                && env.ValueKind == JsonValueKind.Object
                && env.EnumerateObject().Any(variable =>
                    SameVariable(variable.Name, OldAgentVariable) || SameVariable(variable.Name, OldProjectVariable)))
            {
                return true;
            }
        }

        return false;
    }
}
