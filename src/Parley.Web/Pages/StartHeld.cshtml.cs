using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Client;
using Parley.Client.Views;
using Parley.Core;
using Parley.Web.Pages.Shared;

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
    public IReadOnlyList<(string Agent, string Said, bool Started, HoldAct? Act)>? Done { get; private set; }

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
        var done = new List<(string, string, bool, HoldAct?)>();

        foreach (var line in Plan)
        {
            if (await StartEverything.PressAsync(directory, line, "a person started everything that was held up, from the web UI", token)
                    .ConfigureAwait(false) is { } pressed)
            {
                var name = HistoryText.Neutralised(line.Agent.Name);

                done.Add((name, pressed.Said, pressed.Asked, pressed.Setup is { } setup
                    ? new HoldAct(SetupHolds.KeyFor(setup.Kind, StartEverything.Machine(line.Agent)), SetupHolds.Act, name, HoldAct.Link)
                    : null));
            }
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
