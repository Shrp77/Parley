namespace Parley.Web.Pages.Shared;

/// <summary>The agents ticked on All Agents, as a page the bar leads to reads them.</summary>
/// <param name="Names">The names taken, each once, in the order ticked, at most <see cref="TickedAgents.Most"/>.</param>
/// <param name="Asked">How many different names were sent.</param>
public sealed record Ticked(IReadOnlyList<string> Names, int Asked)
{
    /// <summary>What to say when not every name sent was taken, or null when all were.</summary>
    public string? Taken => Asked > Names.Count
        ? $"{Names.Count} of {Asked} taken: one page takes at most {TickedAgents.Most} agents. Tick the rest and come back for them."
        : null;
}

/// <summary>Reading the names All Agents' bar sends (the owner, exchange #91), in one place for every page it leads to.</summary>
/// <remarks>
/// Only names travel: each page looks every agent up again itself. The cap bounds what one address can make a page look
/// up, and a page that takes fewer than were ticked says so rather than dropping the rest unseen.
/// </remarks>
public static class TickedAgents
{
    /// <summary>The most agents one page takes.</summary>
    public const int Most = 200;

    /// <summary>What a page says when nothing was ticked.</summary>
    public const string NoneTicked = "No agent was ticked. Tick the agents on All Agents first.";

    /// <summary>Reads the names sent: trimmed, blanks left out, each once, the first <see cref="Most"/> taken.</summary>
    /// <param name="sent">The names as the browser sent them.</param>
    /// <returns>The names taken, and how many there were.</returns>
    public static Ticked Read(IEnumerable<string?> sent)
    {
        ArgumentNullException.ThrowIfNull(sent);

        var names = sent
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return new Ticked([.. names.Take(Most)], names.Count);
    }
}
