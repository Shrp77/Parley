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
    /// <remarks>Spelled once, in <see cref="LaunchKey"/>, until T032 retires it and the spelling moves here.</remarks>
    public const string EntryKey = LaunchKey.Unnamed;

    private LaunchConfiguration(AgentIdentity identity, bool isOld, IReadOnlyList<string> entrySets)
    {
        Identity = identity;
        IsOld = isOld;
        EntrySets = entrySets;
    }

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

    /// <summary>Nothing: a folder with no launch configuration, which is most folders.</summary>
    public static LaunchConfiguration None { get; } = new(default, false, []);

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

            configuration = new LaunchConfiguration(identity, Old(root), EntryVariables(root));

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
                .Where(name => name.StartsWith("PARLEY_", StringComparison.Ordinal))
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
            if (server.Name.StartsWith(EntryKey + "-", StringComparison.Ordinal))
            {
                return true;
            }

            if (string.Equals(server.Name, EntryKey, StringComparison.Ordinal)
                && server.Value.ValueKind == JsonValueKind.Object
                && server.Value.TryGetProperty("env", out var env)
                && env.ValueKind == JsonValueKind.Object
                && (env.TryGetProperty("PARLEY_AGENT", out _) || env.TryGetProperty("PARLEY_PROJECT", out _)))
            {
                return true;
            }
        }

        return false;
    }
}
