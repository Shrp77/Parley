using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Client;
using Parley.Core;

namespace Parley.Web.Pages.Roadmaps;

/// <summary>
/// The roadmaps the person archived, each with a way to restore it or delete it for good (SPEC.md §5.7).
/// </summary>
/// <remarks>
/// It only reads. Restoring and deleting are pages of their own that say what they do before a POST does it.
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
public sealed class ArchivedModel(BrokerDirectory directory) : PageModel
{
    /// <summary>Which project.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Project { get; set; }

    /// <summary>The archived roadmaps, in the order they were made.</summary>
    public IReadOnlyList<RoadmapSummary> Roadmaps { get; private set; } = [];

    /// <summary>Why the broker could not be read, when it could not.</summary>
    public string? Problem { get; private set; }

    /// <summary>Reads the archived roadmaps.</summary>
    /// <returns>The page, or a redirect when the project is not one this machine knows.</returns>
    public async Task<IActionResult> OnGetAsync()
    {
        var project = directory.Find(Project);

        if (project is null)
        {
            return RedirectToPage("/Index");
        }

        var read = await BrokerDirectory.ReadAsync(async () =>
            await new BrokerClient(directory.ClientFor(project))
                .ArchivedRoadmapsAsync(HttpContext.RequestAborted).ConfigureAwait(false))
            .ConfigureAwait(false);

        if (!read.Reachable)
        {
            Problem = read.Problem;

            return Page();
        }

        Roadmaps = read.Value!;

        return Page();
    }
}
