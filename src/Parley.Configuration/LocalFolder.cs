using Parley.Core;

namespace Parley.Configuration;

/// <summary>Compares two folders on this machine, as this machine's own filesystem would.</summary>
/// <remarks>
/// <para>
/// <b>Not <see cref="WorkspacePath.SameRepository"/>, which stays ordinal</b> because the broker compares folders from
/// machines it is not on, and cannot know whether their filesystems ignore case (CLAUDE.md). Here the folders are both
/// this machine's: one from its registry, the other where a session or a person is now. So the answer is this machine's
/// to give.
/// </para>
/// <para>
/// <b>On Windows case is not part of a path</b>, so <c>c:\src\orders</c> and <c>C:\Src\Orders\</c> are one folder. Compared
/// ordinally, a checkout enrolled from one spelling and opened from the other got no name, and enrolling it again was
/// refused as a copy (review, round 16, PR #122). Elsewhere a path's case is the path's. Separator style and a trailing
/// separator are spelling everywhere, as <see cref="WorkspacePath.Canonical"/> has them.
/// </para>
/// </remarks>
public static class LocalFolder
{
    /// <summary>Whether two folders on this machine are one.</summary>
    /// <param name="left">One folder.</param>
    /// <param name="right">The other.</param>
    /// <returns>True when they name the same folder; false when either is blank.</returns>
    public static bool Same(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return false;
        }

        return string.Equals(
            WorkspacePath.Canonical(left),
            WorkspacePath.Canonical(right),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }
}
