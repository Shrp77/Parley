namespace Parley.Configuration;

/// <summary>How far the web console's folder dialog may reach for a device other than this machine.</summary>
/// <remarks>Ordered from narrowest to widest, so another device may only move a limit toward the top of this list.</remarks>
public enum FolderReach
{
    /// <summary>No folder is listed or searched: the person types a repository's path, which must still be inside the folders.</summary>
    Nowhere = 0,

    /// <summary>Only inside the listed folders.</summary>
    Inside = 1,

    /// <summary>Every folder this account can read.</summary>
    Anywhere = 2,
}

/// <summary>The folder dialog's limit for a device other than this machine, as <c>settings.json</c> keeps it.</summary>
/// <param name="Reach">How far it reaches.</param>
/// <param name="Folders">
/// The folders, which bound another device under every reach but <see cref="FolderReach.Anywhere"/>; null when the file
/// names none, which the console reads as the folder holding this machine's agents.
/// </param>
/// <remarks>
/// <b>Only for another device</b> (owner, exchange #119): the person at this machine is never limited. The console decides
/// which a request is; this record only says what was chosen.
/// </remarks>
public sealed record FolderBrowsing(FolderReach Reach, IReadOnlyList<string>? Folders)
{
    /// <summary>What a deployment that has said nothing gets: inside the folder holding this machine's agents.</summary>
    public static FolderBrowsing Default { get; } = new(FolderReach.Inside, null);

    /// <summary>What a setting nobody can read gets: no folder at all, since a broken limit must not open more.</summary>
    public static FolderBrowsing Closed { get; } = new(FolderReach.Nowhere, []);
}
