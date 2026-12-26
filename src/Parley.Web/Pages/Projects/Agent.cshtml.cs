using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Core;
using Parley.Client;
using Parley.Client.Views;

namespace Parley.Web.Pages.Projects;

/// <summary>
/// Everything the registry holds about one agent, and what may be done to it.
/// </summary>
/// <remarks>
/// <para>
/// Split out of the roster because the two are read for different reasons. A roster answers "who
/// is here"; this answers "what is that one", and the fields that matter to the second question —
/// the workspace, the adapter, what it says it owns — are exactly the ones that make a list
/// unreadable when they are in it.
/// </para>
/// <para>
/// The workspace is here and never on an agent-facing surface. §10.1's <c>agents()</c> withholds
/// it deliberately; this is the operator's view, and the difference between the two is the whole
/// reason the operations are named apart.
/// </para>
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
public sealed class AgentModel(BrokerDirectory directory) : PageModel
{
    /// <summary>Which project.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Project { get; set; }

    /// <summary>Which agent.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Agent { get; set; }

    /// <summary>Which page of its background tasks is shown, counting from one.</summary>
    /// <remarks>A page past the last shows the last, so a link kept from when there were more tasks still lands.</remarks>
    [BindProperty(SupportsGet = true, Name = "tasks")]
    public int TasksPage { get; set; } = 1;

    /// <summary>How many background tasks one page lists: the person's number (feature 043, FR-014).</summary>
    public const int TasksPerPage = Parley.Client.Rendering.TaskWords.MostListed;

    /// <summary>What the registry says about it, or null when it holds no such agent.</summary>
    public AgentRecord? Record { get; private set; }

    /// <summary>It as every project that could be read has it, which decides what may be done to it (feature 079); null with no such agent.</summary>
    public AgentEverywhere? Everywhere { get; private set; }

    /// <summary>Whether it is the project's coordinator (SPEC.md §5.7), or null when that could not be read.</summary>
    public bool? Coordinates { get; private set; }

    /// <summary>Why this project could not be read, when it could not.</summary>
    public string? Problem { get; private set; }

    /// <summary>When the broker answered.</summary>
    public DateTimeOffset AsOf { get; private set; }

    /// <summary>Reads one agent out of the registry.</summary>
    /// <returns>The page, or a redirect when the project is not one this machine knows.</returns>
    /// <remarks>
    /// Filtered here rather than asked for by name, because §10.2 has no operation that reads one
    /// agent — <c>registry</c> returns the roster whole. A page that invented a narrower call
    /// would be a client asking for something no broker promises.
    /// </remarks>
    public async Task<IActionResult> OnGetAsync()
    {
        var project = directory.Find(Project);

        if (project is null || string.IsNullOrWhiteSpace(Agent))
        {
            return RedirectToPage("/Index");
        }

        var read = await BrokerDirectory.ReadAsync(async () =>
            await new BrokerClient(directory.ClientFor(project))
                .RegistryAsync(HttpContext.RequestAborted).ConfigureAwait(false))
            .ConfigureAwait(false);

        // Only this agent's turn is looked for in the other projects: the page shows nobody else's.
        var named = (read.Value ?? [])
            .Where(a => string.Equals(a.Name.Value, Agent, StringComparison.Ordinal))
            .ToList();

        if (named.Count > 0)
        {
            // Every project, since a stop made in one is the agent's in all of them (SPEC.md §14).
            var everywhere = await TurnsElsewhere.ReadAsync(directory, project, named, HttpContext.RequestAborted).ConfigureAwait(false);

            Record = everywhere.Rows[0];
            Everywhere = AgentEverywhere.Of(
                    everywhere.Projects.SelectMany(one => (one.Agents ?? []).Select(row => new AgentIn(one.Project, row))), project.Name.Value)
                .FirstOrDefault(one => one.In.Any(at =>
                    string.Equals(at.Project, project.Name.Value, StringComparison.Ordinal) && at.Agent.Name == Record.Name));
        }

        // Read beside the registry, never guessed: a coordinator that could not be read is not offered either way.
        if (Record is { } record)
        {
            var coordinator = await BrokerDirectory.ReadAsync(async () =>
                await new BrokerClient(directory.ClientFor(project))
                    .CoordinatorAsync(HttpContext.RequestAborted).ConfigureAwait(false))
                .ConfigureAwait(false);

            Coordinates = coordinator.Reachable ? coordinator.Value == record.Name : null;
        }

        Problem = read.Problem;
        AsOf = DateTimeOffset.Now;

        return Page();
    }
}
