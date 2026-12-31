using Parley.Core;

namespace Parley.Headless;

/// <summary>Which programs have reserved the most on this machine (feature 081).</summary>
/// <remarks>Read only when a person asks, and by name alone: a command line or a window's title may hold what is private.</remarks>
public static class MemoryHolders
{
    /// <summary>The most programs given.</summary>
    public const int Most = 10;

    /// <summary>The longest name given.</summary>
    internal const int LongestName = 64;

    /// <summary>Groups the processes by program and gives the largest.</summary>
    /// <param name="listed">The processes, or null where they cannot be listed.</param>
    /// <param name="reserved">What one process has reserved.</param>
    /// <param name="agents">The processes of the agents this node runs.</param>
    /// <returns>The programs, the largest first.</returns>
    /// <remarks>One program is two entries when an agent runs some of it and the person the rest: they can close only their own.</remarks>
    public static IReadOnlyList<MemoryHolder> Largest(
        IReadOnlyList<ListedProcess>? listed, Func<int, long> reserved, IReadOnlyCollection<int> agents)
    {
        ArgumentNullException.ThrowIfNull(reserved);
        ArgumentNullException.ThrowIfNull(agents);

        if (listed is null)
        {
            return [];
        }

        var ours = agents.SelectMany(agent => ProcessTree.Under(listed, agent)).ToHashSet();

        return
        [
            .. listed
                .Select(process => (Name: NameOf(process.Name), Ours: ours.Contains(process.Id), Bytes: reserved(process.Id)))
                .Where(process => process.Bytes > 0 && process.Name.Length > 0)
                .GroupBy(process => (Program: process.Name.ToUpperInvariant(), process.Ours))
                .Select(group => new MemoryHolder(group.First().Name, group.Count(), group.Sum(process => process.Bytes), group.Key.Ours))
                .OrderByDescending(holder => holder.Bytes)
                .ThenBy(holder => holder.Program, StringComparer.Ordinal)
                .Take(Most),
        ];
    }

    // A file name is whatever somebody called the file, and this one is drawn on a person's screen.
    private static string NameOf(string file)
    {
        var name = file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;

        return string.Concat(name.EnumerateRunes().Take(LongestName).Select(rune => PrintableLine.Breaks(rune) ? "?" : rune.ToString())).Trim();
    }
}
