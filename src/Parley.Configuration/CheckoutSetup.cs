using Parley.Core;

namespace Parley.Configuration;

/// <summary>Which agent a checkout is on this machine, or why it is none (SPEC.md §4.1.2).</summary>
/// <remarks>
/// <b>The one rule</b>, read by the agent's adapter to take its name and by the node before it spends a turn on it (feature
/// 065). Two readings of it would let a node start, over and over, an agent whose own tools refuse it.
/// </remarks>
public sealed record CheckoutSetup
{
    private CheckoutSetup(SetupProblemKind? wrong, string? folder, AgentIdentity identity, string path)
    {
        Wrong = wrong;
        Folder = folder;
        Identity = identity;
        Path = path;
    }

    /// <summary>Gets why it takes no name, or null when it takes <see cref="Role"/>.</summary>
    public SetupProblemKind? Wrong { get; }

    /// <summary>Gets the folder its <c>.mcp.json</c> was found in, or null when there is none.</summary>
    public string? Folder { get; }

    /// <summary>Gets the identity its <c>.mcp.json</c> gives, or the default.</summary>
    public AgentIdentity Identity { get; }

    /// <summary>Gets the file or folder <see cref="Wrong"/> is about.</summary>
    public string Path { get; }

    /// <summary>Gets the setting's name or the reader's complaint; empty when there is nothing to add.</summary>
    public string Detail { get; private init; } = string.Empty;

    /// <summary>Gets whether the adapter refuses to start at all, rather than starting with no name.</summary>
    public bool StopsTheAdapter { get; private init; }

    /// <summary>Gets what this machine calls the agent it has in that folder, where its file alone is wrong, or null.</summary>
    public string? Known { get; private init; }

    /// <summary>Gets the name the registry gives it, or null when <see cref="Wrong"/> says why there is none.</summary>
    public string? Role { get; private init; }

    /// <summary>Gets the folder as the registry spells it, or null when there is no name.</summary>
    public string? Workspace { get; private init; }

    /// <summary>Reads a checkout as its adapter would, started in it now.</summary>
    /// <param name="startFolder">The folder the adapter starts in.</param>
    /// <param name="registry">Where this machine's Agents registry is.</param>
    /// <returns>Who it is, or why it is nobody.</returns>
    public static CheckoutSetup Read(string startFolder, string registry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(startFolder);
        ArgumentException.ThrowIfNullOrWhiteSpace(registry);

        string? Held(AgentIdentity identity, string at) =>
            NodeCatalogue.TryReadFrom(registry, out var held, out _) ? held.NameAt(identity, at) : null;

        if (LaunchConfiguration.Find(startFolder) is not { } folder)
        {
            return new(
                SetupProblemKind.FileMissing, null, default,
                System.IO.Path.Combine(startFolder, LaunchConfiguration.FileName))
            {
                Known = Held(default, startFolder),
            };
        }

        var file = System.IO.Path.Combine(folder, LaunchConfiguration.FileName);

        if (!LaunchConfiguration.TryRead(folder, out var configuration, out var unreadable))
        {
            return InUse(file)
                ? new(SetupProblemKind.FileHeld, folder, default, file)
                : new(SetupProblemKind.FileUnreadable, folder, default, file)
                {
                    Detail = unreadable ?? string.Empty,
                    Known = Held(default, folder),
                };
        }

        var identity = configuration.Identity;

        // Before the entry's variables are looked at: a file from before the registry set them in its entries, and it needs
        // the move whatever they were.
        if (configuration.IsOld)
        {
            return new(SetupProblemKind.OldFormat, folder, identity, file) { Known = Held(identity, folder) };
        }

        // In any case: Windows reads `parley_node_config` as PARLEY_NODE_CONFIG (LaunchConfiguration.IsParleyVariable).
        if (configuration.EntrySets.FirstOrDefault(
                set => LaunchConfiguration.ChosenByTheMachine.Contains(set, StringComparer.OrdinalIgnoreCase)) is { } chosen)
        {
            return new(SetupProblemKind.RefusedSetting, folder, identity, file)
            {
                Detail = chosen,
                StopsTheAdapter = true,
                Known = Held(identity, folder),
            };
        }

        if (configuration.SpelledTwice is { } twice)
        {
            return new(SetupProblemKind.SettingTwice, folder, identity, file) { Detail = twice, Known = Held(identity, folder) };
        }

        if (configuration.Refused is { } set)
        {
            return new(SetupProblemKind.RefusedSetting, folder, identity, file) { Detail = set, Known = Held(identity, folder) };
        }

        if (!identity.Known)
        {
            return new(SetupProblemKind.NoIdentity, folder, default, file) { Known = Held(default, folder) };
        }

        // Never a fallback to the repository: that is the route from a commit to a name the registry exists to close.
        if (!NodeCatalogue.TryReadFrom(registry, out var catalogue, out var problem))
        {
            return InUse(registry)
                ? new(SetupProblemKind.FileHeld, folder, identity, registry)
                : new(SetupProblemKind.RegistryUnreadable, folder, identity, registry) { Detail = problem ?? string.Empty };
        }

        if (catalogue.NameOf(identity) is not { } role)
        {
            return new(SetupProblemKind.NotEnrolled, folder, identity, file)
            {
                Detail = catalogue.ProblemOf(identity) ?? string.Empty,
            };
        }

        // The defence against a commit that changes the identity to another agent's on this machine (research R6): that
        // agent's entry names its own folder, not this one, so this checkout takes no name.
        return LocalFolder.Same(catalogue.WorkspaceFor(identity), folder)
            ? new(null, folder, identity, file) { Role = role, Workspace = catalogue.WorkspaceFor(identity) }
            : new(SetupProblemKind.OtherFolder, folder, identity, file);
    }

    // ERROR_LOCK_VIOLATION: it opens, and a program has locked what is in it.
    private const int LockedInPart = unchecked((int)0x80070021);

    /// <summary>Whether a file that could not be read is one another program keeps to itself: "fix it, or delete it" is then wrong.</summary>
    internal static bool InUse(string file)
    {
        var (status, stream) = LocalOpen.File(file, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, followLink: true);

        using var opened = stream;

        if (opened is null)
        {
            return status == LocalOpenStatus.Busy;
        }

        try
        {
            _ = opened.ReadByte();

            return false;
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException)
        {
            // Any other failure is the file being unreadable, which the caller says. One let out of here ended the node.
            return failed.HResult == LockedInPart;
        }
    }
}
