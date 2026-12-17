using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Client;
using Parley.Client.Views;
using Parley.Core;
using Parley.Web.Pages.Projects;

namespace Parley.Web.Pages;

/// <summary>
/// Start everything that is held up (feature 049, exchange #196): what one press does to each held-up agent, and the press.
/// </summary>
/// <param name="directory">The projects and their brokers.</param>
/// <remarks>
/// <para>
/// <b>Said on the GET, done on the POST</b>, as every act of the console is: Held-up work's card links here rather than
/// holding a form of its own, because the region it is in is refreshed and a form's token would change it at every refresh.
/// </para>
/// <para>
/// <b>The plan is made again at the press</b> (FR-011) and nothing is taken from the form but the press itself, so a page
/// left open starts only what can start now, and a link cannot name an agent to start.
/// </para>
/// </remarks>
public sealed class StartHeldModel(BrokerDirectory directory) : PageModel
{
    /// <summary>Gets what one press does to each held-up agent.</summary>
    public IReadOnlyList<StartLine> Plan { get; private set; } = [];

    /// <summary>Gets what became of each agent the press would start, once pressed: started, or why not.</summary>
    public IReadOnlyList<(string Agent, string Said, bool Started)>? Done { get; private set; }

    /// <summary>Gets the projects that could not be read, whose agents are not known.</summary>
    public IReadOnlyList<string> Unread { get; private set; } = [];

    /// <summary>Gets whether a project could not be listed.</summary>
    public bool Unlisted { get; private set; }

    /// <summary>Says what one press would do.</summary>
    /// <returns>The page.</returns>
    public async Task<IActionResult> OnGetAsync()
    {
        await PlanAsync().ConfigureAwait(false);

        return Page();
    }

    /// <summary>Starts every held-up agent that can start now, each with its own Start it.</summary>
    /// <returns>The page, saying what was done for each.</returns>
    public async Task<IActionResult> OnPostAsync()
    {
        await PlanAsync().ConfigureAwait(false);

        var token = HttpContext.RequestAborted;
        var done = new List<(string, string, bool)>();

        foreach (var line in Plan)
        {
            if (line.StartIn is not { } at || !AgentName.TryCreate(at.Name, out var agent))
            {
                continue;
            }

            // A project gone from the console's list since the plan was made is said, not passed over in silence.
            if (directory.Find(at.Project) is not { } project)
            {
                done.Add((HistoryText.Neutralised(line.Agent.Name), "Not started: its project is no longer in this console's list.", false));

                continue;
            }

            var read = await BrokerDirectory.ReadAsync(
                () => ActModel.StartAsync(new BrokerClient(directory.ClientFor(project)), agent, token)).ConfigureAwait(false);

            // A start the broker answered with nothing asked (retired, or no node running) is not a start, whatever it says.
            done.Add((HistoryText.Neutralised(line.Agent.Name), read.Value.Said ?? read.Problem ?? "Nothing was asked.", read.Value.Asked));
        }

        Done = done;

        return Page();
    }

    private async Task PlanAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var (inputs, unlisted) = await WorkReading.ReadAsync(directory, now, HttpContext.RequestAborted).ConfigureAwait(false);

        Plan = StartEverything.Plan(WorkNow.Stalled(inputs, now, null, unlisted));
        Unread = [.. StartEverything.UnreadProjects(inputs).Select(HistoryText.Neutralised)];
        Unlisted = unlisted;
    }
}
