using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Client;
using Parley.Client.Finding;

namespace Parley.Web.Pages;

/// <summary>What an address says to look for, read the same way for the page Find and for what its script fetches (feature 084).</summary>
/// <param name="directory">The projects and their brokers.</param>
public abstract class FindAddress(BrokerDirectory directory) : PageModel
{
    /// <summary>What <see cref="As"/> says to look for a number as a word.</summary>
    public const string AsWords = "words";

    /// <summary>What was typed.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Q { get; set; }

    /// <summary>The project to look in, or nothing for all.</summary>
    [BindProperty(SupportsGet = true)]
    public string? In { get; set; }

    /// <summary>Whether a number is looked for in the messages.</summary>
    [BindProperty(SupportsGet = true)]
    public string? As { get; set; }

    /// <summary>Where to go on in each project whose older messages were not read, as <see cref="FindModel.Further"/> writes it.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Older { get; set; }

    /// <summary>What was typed, read.</summary>
    public FindQuery Query { get; private set; } = FindQuery.Read(null, _ => null);

    /// <summary>The projects one can look in.</summary>
    public IReadOnlyList<string> Projects { get; private set; } = [];

    /// <summary>Reads what was typed and which projects there are.</summary>
    protected void Read()
    {
        var names = directory.NamesForOneMessage();

        Projects = [.. directory.Projects.Select(project => project.Name.Value)];
        Query = FindQuery.Read(Q, names, In, string.Equals(As, AsWords, StringComparison.Ordinal));
    }

    /// <summary>Asks the projects.</summary>
    /// <param name="brief">Whether the person is still typing.</param>
    /// <param name="cancellationToken">Gives up.</param>
    /// <param name="atOnce">Whether to begin with who is asked.</param>
    /// <returns>The result after each answer.</returns>
    protected IAsyncEnumerable<FindResult> Ask(bool brief, CancellationToken cancellationToken, bool atOnce = false) =>
        FindReading.AskProjectsAsync(directory, Query, Query.ByNumber ? null : Cursors(Older), brief, atOnce, cancellationToken);

    private static Dictionary<string, long>? Cursors(string? older)
    {
        if (string.IsNullOrEmpty(older))
        {
            return null;
        }

        var read = new Dictionary<string, long>(StringComparer.Ordinal);

        foreach (var one in older.Split(','))
        {
            // Anything else in a link somebody wrote is left out, as a project that is not asked.
            if (one.Split(':') is [var project, var before]
                && long.TryParse(before, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
                && number > 0)
            {
                read[project] = number;
            }
        }

        return read;
    }
}
