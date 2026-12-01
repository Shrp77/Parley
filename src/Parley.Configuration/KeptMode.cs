using Microsoft.Win32.SafeHandles;

namespace Parley.Configuration;

/// <summary>
/// Keeps a file's permissions when it is replaced whole by renaming a new file over it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a replace needs this.</b> A file written beside the original and renamed over it is a new file, created with
/// the process's default mode. Off Windows that turned a person's 0600 <c>~/.claude.json</c> into 0644, readable by every
/// account on the machine (review, lens 2, PR #122). Every writer here that replaces a file this way copies the original's
/// mode onto the new file before the rename.
/// </para>
/// <para>
/// <b>Nothing on Windows</b>, where a file's access comes from its folder's inherited rules rather than a mode, and a
/// replace keeps them.
/// </para>
/// </remarks>
public static class KeptMode
{
    /// <summary>Gives a new file the mode of the file it is about to replace, both open.</summary>
    /// <param name="original">The file being replaced, held.</param>
    /// <param name="replacement">The new file, open for writing.</param>
    /// <remarks>By handle, so a name swapped for a link between the read and the write cannot change which file is read.</remarks>
    public static void Copy(SafeFileHandle original, SafeFileHandle replacement)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(replacement);

        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.SetUnixFileMode(replacement, File.GetUnixFileMode(original));
    }

    /// <summary>Gives a new file the mode of the file it is about to replace, by path.</summary>
    /// <param name="original">The file being replaced; nothing is done when it is not there.</param>
    /// <param name="replacement">The new file.</param>
    /// <exception cref="IOException">The original is a link.</exception>
    /// <remarks>
    /// <b>A link is refused, never read through</b> (review, lens 2, round 2, PR #122). Reading a mode by path follows a
    /// link, so the new file would take the mode of whatever the link points at, which is not the file being replaced; and
    /// a link's own mode means nothing. The move's handle path refuses a link at the same place.
    /// </remarks>
    public static void Copy(string original, string replacement)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(replacement);

        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var file = new FileInfo(original);

        if (file.LinkTarget is not null)
        {
            throw new IOException($"{original} is a link, and Parley does not replace a file through one.");
        }

        if (!file.Exists)
        {
            return;
        }

        File.SetUnixFileMode(replacement, file.UnixFileMode);
    }
}
