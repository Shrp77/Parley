using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Client;
using Parley.Core;

namespace Parley.Web.Pages.Roadmaps;

/// <summary>
/// What archiving, restoring and deleting a roadmap share: a GET that reads the roadmap and says what the act would do, and a
/// POST that does it (SPEC.md §5.7).
/// </summary>
/// <remarks>
/// <para>
/// <b>Each act is a page of its own</b>, as declining a proposal is: the description comes before the act, and nothing
/// happens on a GET.
/// </para>
/// <para>
/// <b>The revision posted is the one the person was shown</b>, read on the GET and carried in the form, so a roadmap changed
/// by another surface in between is refused by the broker rather than archived or deleted unseen.
/// </para>
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
public abstract class RoadmapActModel(BrokerDirectory directory) : PageModel
{
    /// <summary>Which project.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Project { get; set; }

    /// <summary>Which roadmap.</summary>
    [BindProperty(SupportsGet = true)]
    public long Id { get; set; }

    /// <summary>The revision the person was shown, posted back with the act.</summary>
    [BindProperty, FromForm]
    public int Revision { get; set; }

    /// <summary>The roadmap, once read.</summary>
    public Roadmap? Roadmap { get; private set; }

    /// <summary>Why the roadmap could not be read, or cannot take this act, so no form is offered.</summary>
    public string? Problem { get; private set; }

    /// <summary>Why the broker refused the act, shown above the form so the person can try again.</summary>
    public string? Refusal { get; private set; }

    /// <summary>What happened, once it has.</summary>
    public string? Outcome { get; private set; }

    /// <summary>The project's broker, for the act.</summary>
    protected BrokerDirectory Directory { get; } = directory;

    /// <summary>Whether the roadmap may take this page's act, and if not, the sentence saying why.</summary>
    /// <param name="roadmap">The roadmap as read.</param>
    /// <returns>Why not, or <see langword="null"/>.</returns>
    protected abstract string? Unavailable(Roadmap roadmap);

    /// <summary>Asks the broker to do the act.</summary>
    /// <param name="broker">The project's broker.</param>
    /// <param name="roadmap">The roadmap as read.</param>
    /// <returns>What it came to.</returns>
    protected abstract Task<RoadmapChange> ActAsync(BrokerClient broker, Roadmap roadmap);

    /// <summary>Says what was done.</summary>
    /// <param name="roadmap">The roadmap as read before the act.</param>
    /// <returns>A sentence.</returns>
    protected abstract string Done(Roadmap roadmap);

    /// <summary>Reads anything more the description needs, once the roadmap is read and may take the act.</summary>
    /// <param name="broker">The project's broker.</param>
    /// <param name="roadmap">The roadmap as read.</param>
    /// <returns>A task.</returns>
    protected virtual Task AlsoReadAsync(BrokerClient broker, Roadmap roadmap) => Task.CompletedTask;

    /// <summary>Says what the act would do. Nothing changes here.</summary>
    /// <returns>The page, or a redirect when the project is not one this machine knows.</returns>
    public async Task<IActionResult> OnGetAsync()
    {
        if (Directory.Find(Project) is null)
        {
            return RedirectToPage("/Index");
        }

        await ReadAsync().ConfigureAwait(false);

        return Page();
    }

    /// <summary>Does the act.</summary>
    /// <returns>The page, saying what became of it.</returns>
    public async Task<IActionResult> OnPostAsync()
    {
        var project = Directory.Find(Project);

        if (project is null)
        {
            return RedirectToPage("/Index");
        }

        await ReadAsync().ConfigureAwait(false);

        if (Roadmap is not { } roadmap || Problem is not null)
        {
            return Page();
        }

        var broker = new BrokerClient(Directory.ClientFor(project));
        var outcome = await BrokerDirectory.ReadAsync(() => ActAsync(broker, roadmap)).ConfigureAwait(false);

        if (!outcome.Reachable)
        {
            Problem = outcome.Problem;

            return Page();
        }

        if (!outcome.Value!.Done)
        {
            Refusal = outcome.Value.Problem;
            Revision = roadmap.Revision;

            return Page();
        }

        Outcome = Done(roadmap);

        return Page();
    }

    private async Task ReadAsync()
    {
        var project = Directory.Find(Project);

        if (project is null)
        {
            return;
        }

        var broker = new BrokerClient(Directory.ClientFor(project));
        var read = await BrokerDirectory.ReadAsync(async () =>
            await broker.RoadmapAsync(Id, HttpContext.RequestAborted).ConfigureAwait(false))
            .ConfigureAwait(false);

        if (!read.Reachable)
        {
            Problem = read.Problem;

            return;
        }

        Roadmap = read.Value;

        if (Roadmap is null)
        {
            Problem = "There is no such roadmap in this project. It may have been deleted.";
        }
        else if (Unavailable(Roadmap) is { } why)
        {
            Problem = why;
        }
        else
        {
            // On a GET, and again once a POST is refused: the page then shows the roadmap as it is now, so the revision
            // it posts next is that one, as Edit does, rather than the stale one refused again and again.
            if (HttpMethods.IsGet(Request.Method))
            {
                Revision = Roadmap.Revision;
            }

            var also = await BrokerDirectory.ReadAsync(async () =>
            {
                await AlsoReadAsync(broker, Roadmap).ConfigureAwait(false);

                return true;
            }).ConfigureAwait(false);

            if (!also.Reachable)
            {
                Problem = also.Problem;
            }
        }
    }
}
