using System.Text;

namespace Parley.Configuration;

/// <summary>The <c>.parley</c> folder Parley keeps in a repository: its peers text and the files fetched into it.</summary>
/// <remarks>
/// <para>
/// <b>Everything Parley writes into a repository besides <c>.mcp.json</c> and the one pointer line goes here</b> (SPEC.md
/// §4.1.2). <c>.parley/peers.md</c> is committed, like the standing instructions it was moved out of; <c>.parley/files/</c>
/// is where a fetch with no destination lands, and its own <c>.gitignore</c> keeps what lands there out of git, so the rule
/// travels with the folder rather than editing the repository's own ignore file.
/// </para>
/// <para>
/// <b>Here, not in Parley.Setup, because two writers make it.</b> Enrolment makes it and the adapter makes it for a
/// fetch, and the adapter may not reference Parley.Setup. One set of checks, so a folder one of them refuses the other
/// does not write through.
/// </para>
/// </remarks>
public static class ParleyFolder
{
    /// <summary>The folder's name, at a repository's root.</summary>
    public const string Name = ".parley";

    /// <summary>The name of the folder inside it that fetched files land in.</summary>
    public const string FilesName = "files";

    /// <summary>The name of the peers text inside it.</summary>
    private const string PeersName = "peers.md";

    /// <summary>The name of the files folder's own ignore file.</summary>
    private const string IgnoreName = ".gitignore";

    /// <summary>What the files folder's ignore file holds: everything in the folder but itself.</summary>
    /// <remarks>
    /// <c>!.gitignore</c> keeps the rule committed with the folder, so a clone that fetches before it is enrolled again still
    /// keeps what it fetched out of git. It names nothing outside the folder (spec 072, FR-008).
    /// </remarks>
    public const string FilesIgnore = "*\n!.gitignore\n";

    /// <summary>The folder in a repository.</summary>
    /// <param name="workspace">The repository.</param>
    /// <returns>Its path, whether or not it is there.</returns>
    public static string Of(string workspace) => Path.Combine(workspace, Name);

    /// <summary>The files folder in a repository.</summary>
    /// <param name="workspace">The repository.</param>
    /// <returns>Its path, whether or not it is there.</returns>
    public static string FilesOf(string workspace) => Path.Combine(workspace, Name, FilesName);

    /// <summary>The peers text in a repository.</summary>
    /// <param name="workspace">The repository.</param>
    /// <returns>Its path, whether or not it is there.</returns>
    public static string PeersOf(string workspace) => Path.Combine(workspace, Name, PeersName);

    /// <summary>The files folder's ignore file in a repository.</summary>
    /// <param name="workspace">The repository.</param>
    /// <returns>Its path, whether or not it is there.</returns>
    public static string IgnoreOf(string workspace) => Path.Combine(workspace, Name, FilesName, IgnoreName);

    /// <summary>Whether something is at a path, asked of the path itself and following no link.</summary>
    /// <param name="path">The file.</param>
    /// <returns>True unless nothing is there.</returns>
    /// <remarks>A link, or a file this account cannot read, is something there: it is left as found, never written over.</remarks>
    public static bool There(string path) => LocalOpen.Itself(path) != LocalOpenStatus.Missing;

    /// <summary>Makes one folder Parley writes in, or says why it will not.</summary>
    /// <param name="folder">The folder: <see cref="Of"/> or <see cref="FilesOf"/>.</param>
    /// <returns>Null when the folder is there and may be written in; otherwise why not, as a clause.</returns>
    /// <remarks>
    /// <para>
    /// <b>Looked at as <see cref="LocalOpen"/> looks before anything is made</b>, as the registry's lock folder is: one that
    /// leads off this machine is refused, never created through, and one that is missing is created.
    /// </para>
    /// <para>
    /// <b>A link is refused even when it stays on this machine.</b> The folder is a tracked path, so a repository can ship
    /// it as a link, and a write through one lands wherever it points: a peers file written into another repository, or a
    /// fetched file into somebody's configuration (spec 072, FR-011).
    /// </para>
    /// </remarks>
    public static string? Make(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);

        switch (LocalOpen.Folder(folder))
        {
            case LocalOpenStatus.Opened:
                break;
            case LocalOpenStatus.Missing:
                // Missing as a folder is not nothing there: a file of that name, or a link to nowhere, is refused rather
                // than made into a folder through.
                switch (LocalOpen.Itself(folder))
                {
                    case LocalOpenStatus.Missing:
                        break;
                    case LocalOpenStatus.Changed:
                        return Linked(folder);
                    case LocalOpenStatus.OffThisMachine:
                        return OffThisMachine(folder);
                    default:
                        return NotAFolder(folder);
                }

                try
                {
                    _ = Directory.CreateDirectory(folder);
                }
                catch (Exception failed) when (failed is IOException or UnauthorizedAccessException)
                {
                    return $"{folder} could not be made: {failed.Message}";
                }

                break;
            case LocalOpenStatus.OffThisMachine:
                return OffThisMachine(folder);
            default:
                return NotAFolder(folder);
        }

        return IsLink(folder) ? Linked(folder) : null;
    }

    /// <summary>Makes the files folder and its ignore file, for a fetch that named no destination.</summary>
    /// <param name="workspace">The repository.</param>
    /// <returns>Null when the folder is ready; otherwise why not, as a clause.</returns>
    /// <remarks>
    /// The ignore file is written only when nothing is at its name: one already there, whatever it says, is the
    /// repository's and is never written over. Written as a whole file put where nothing is (<see cref="LocalOpen.Publish"/>),
    /// so a second fetch making it in the same moment leaves the first one's.
    /// </remarks>
    public static string? MakeFiles(string workspace)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspace);

        if (Make(Of(workspace)) is { } parley)
        {
            return parley;
        }

        if (Make(FilesOf(workspace)) is { } files)
        {
            return files;
        }

        var ignore = IgnoreOf(workspace);

        if (There(ignore))
        {
            return null;
        }

        try
        {
            LocalOpen.Publish(ignore, Encoding.UTF8.GetBytes(FilesIgnore), held: null);
        }
        catch (IOException) when (There(ignore))
        {
            // Made by another writer meanwhile, which is the file this would have made.
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return $"{ignore} could not be written: {failed.Message}";
        }

        return null;
    }

    /// <summary>Whether a folder that is there is itself a link or a junction.</summary>
    /// <param name="folder">The folder.</param>
    /// <returns>True when it is one, or when that cannot be told.</returns>
    private static bool IsLink(string folder)
    {
        try
        {
            var info = new DirectoryInfo(folder);

            return info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static string Linked(string folder) =>
        $"{folder} is a link, so writing in it would write somewhere outside this repository. Replace the link with a "
        + "folder, or remove it";

    private static string OffThisMachine(string folder) =>
        $"{folder} leads to another machine, and Parley does not look up a path there";

    private static string NotAFolder(string folder) => $"{folder} is not a folder Parley can open";
}
