using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Client;
using Parley.Core;
using Parley.Setup;
using Parley.Web.Pages.Shared;

namespace Parley.Web.Pages.Projects;

/// <summary>
/// Including several agents already on this machine in one project at once: the agents ticked on All Agents' bar (the owner,
/// exchange #91), or in a project's Register dialog.
/// </summary>
/// <remarks>
/// <para>
/// <b>Two ways in, and the page speaks of the one taken.</b> The Register dialog sends <c>from=project</c> with its project,
/// so the page sends the person back to that project and asks them to tick there; from All Agents it speaks of All Agents.
/// </para>
/// <para>
/// <b>The Enrol page's act for one agent, done for each.</b> Each agent is found by its name in this machine's Agents
/// registry, which is the one source of its folder (SPEC.md §4.1.2), and included by <see cref="EnrollCommand.EnrolAsync"/>,
/// the enrolment <c>parley enroll --into</c> and the Enrol page run. The run is watched on the Enrol page, which already
/// says what each agent is doing and what became of it.
/// </para>
/// <para>
/// <b>Only names travel, and nothing is written by a GET.</b> A GET says, for each agent, what including it would do or why
/// it cannot be; the POST it leads to looks each one up again, because the registry may have changed in between. An agent on
/// another machine is said and never included: no surface writes for an agent whose machine is not this one.
/// </para>
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
/// <param name="runs">Enrolments in progress, which the Enrol page watches.</param>
public sealed class IncludeManyModel(BrokerDirectory directory, EnrolmentRuns runs) : PageModel
{
    /// <summary>The project they join, once chosen.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Project { get; set; }

    /// <summary>The names ticked.</summary>
    [BindProperty(SupportsGet = true)]
    public IList<string> Agent { get; set; } = [];

    /// <summary>Where the person came from: <see cref="FromAProject"/> for a project's Register dialog, anything else for All Agents.</summary>
    /// <remarks>Only ever chooses words and a link back, so a link that sets it can do no more than that.</remarks>
    [BindProperty(SupportsGet = true)]
    public string? From { get; set; }

    /// <summary>The value of <see cref="From"/> a project's Register dialog sends.</summary>
    public const string FromAProject = "project";

    /// <summary>Whether the person came from a project's Register dialog and that project was found.</summary>
    public bool CameFromProject => string.Equals(From, FromAProject, StringComparison.Ordinal) && Found is not null;

    /// <summary>Where Back and Not now lead: the project's agents for one reached from its Register dialog, else All Agents.</summary>
    public string BackTo => CameFromProject ? "/?tab=agents&project=" + Uri.EscapeDataString(Found!.Name.Value) : "/?tab=agents";

    /// <summary>The words of the link back.</summary>
    public string BackWords => CameFromProject ? $"Back to {Found!.Name.Value}" : "Back to All Agents";

    /// <summary>The project, once found.</summary>
    public ProjectSettings? Found { get; private set; }

    /// <summary>Every project this machine names, to choose from.</summary>
    public IReadOnlyList<ProjectSettings> Projects { get; private set; } = [];

    /// <summary>The file this machine starts its agents from, or empty when this console follows no deployment root.</summary>
    public string Catalogue { get; private set; } = string.Empty;

    /// <summary>The registry as the page names it: its path, or why this console has none.</summary>
    public string CatalogueShown => Catalogue.Length > 0 ? Catalogue : WebCatalogue.NoRoot;

    /// <summary>Each agent ticked, and whether it can be included.</summary>
    public IReadOnlyList<IncludePick> Picks { get; private set; } = [];

    /// <summary>The agents that can be included.</summary>
    public IReadOnlyList<IncludePick> Includable => [.. Picks.Where(pick => pick.Why is null)];

    /// <summary>Why nothing can be done, when nothing can.</summary>
    public string? Problem { get; private set; }

    /// <summary>What to say when not every agent ticked was taken, or null when all were.</summary>
    public string? Taken { get; private set; }

    /// <summary>Says what including the agents would do. Nothing is written.</summary>
    /// <returns>The page.</returns>
    public IActionResult OnGet()
    {
        Prepare();

        return Page();
    }

    /// <summary>Includes every agent that can be, then watches the run on the Enrol page.</summary>
    /// <returns>The run's page, or this page saying why nothing was done.</returns>
    public IActionResult OnPostApply()
    {
        Prepare();

        if (Problem is not null || Found is null || Includable.Count == 0)
        {
            Problem ??= "Nothing was included: none of these agents can be.";

            return Page();
        }

        // The Enrol page's run, so the same page watches it: each agent is started and waited for in turn.
        var id = EnrolModel.StartRun(
            runs, directory.ManifestPath, Found, [.. Includable.Select(pick => pick.Agent!.Row!)], "Nothing was included.");

        // A redirect, so reloading asks about the run again rather than including the agents a second time.
        return RedirectToPage("/Projects/Enrol", new { handler = "Running", run = id, project = Found.Name.Value });
    }

    /// <summary>Finds the project, the registry and each agent ticked.</summary>
    private void Prepare()
    {
        Projects = directory.Read().Projects;
        Found = directory.Find(Project);
        Catalogue = WebCatalogue.Path(directory) ?? string.Empty;

        var ticked = TickedAgents.Read(Agent);
        var names = ticked.Names;

        Taken = ticked.Taken;

        if (names.Count == 0)
        {
            Problem = CameFromProject
                ? $"No agent was ticked. Tick the agents to add in {Found!.Name.Value}'s Register first."
                : TickedAgents.NoneTicked;

            return;
        }

        if (Catalogue.Length == 0)
        {
            Problem = WebCatalogue.NoRoot;
        }

        var registered = Catalogue.Length > 0 ? EnrollCommand.Registered(Catalogue) : [];

        Picks = [.. names.Select(name => IncludePick.Of(name, registered, Found?.Name.Value))];
    }
}
