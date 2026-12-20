using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Client;
using Parley.Client.Views;
using Parley.Core;

namespace Parley.Web.Pages.Projects;

/// <summary>A person's move of an agent's repository, from what it will do to its last step (SPEC.md §14, feature 067).</summary>
/// <remarks>
/// <para>
/// <b>One address for the whole of it</b>, so the person can close the page, move the folder days later and come back to the same
/// place. Nothing about the move is kept here: each project's broker holds its own part.
/// </para>
/// <para>
/// <b>The address says whether the steps were open</b> (<see cref="Shown"/>). Without that, the page of a move that has ended would
/// offer to start another, when what the person needs is to hear that it is done, which the agent's page says.
/// </para>
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
/// <param name="banners">What the last read of every project says, which every page draws the move from.</param>
public sealed class MoveModel(BrokerDirectory directory, RunnerBanners banners) : PageModel
{
    /// <summary>Which project the person came from.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Project { get; set; }

    /// <summary>Which agent, by its name there.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Agent { get; set; }

    /// <summary>Whether the steps of a move that stands are what is open.</summary>
    [BindProperty(SupportsGet = true, Name = "steps")]
    public bool Shown { get; set; }

    /// <summary>What the button of a standing move that has not started everywhere asks for.</summary>
    public const string StartThere = "start-there";

    /// <summary>What a button asks for: <c>start</c>, <see cref="StartThere"/> or <c>cancel</c>.</summary>
    [BindProperty, FromForm(Name = "do")]
    public string? Do { get; set; }

    /// <summary>The move that stands, or null.</summary>
    public RepositoryMove? Move { get; private set; }

    /// <summary>What starting one would reach, or null when one stands.</summary>
    public MoveReach? Before { get; private set; }

    /// <summary>What did not happen, or why the project could not be read.</summary>
    public string? Problem { get; private set; }

    /// <summary>What happened, once the person has cancelled.</summary>
    public string? Outcome { get; private set; }

    /// <summary>When it was read.</summary>
    public DateTimeOffset AsOf { get; private set; }

    /// <summary>Where the steps of a move that stands are.</summary>
    /// <param name="at">The agent, in a project it is in.</param>
    /// <returns>The address.</returns>
    public static string Steps(ActIn at)
    {
        ArgumentNullException.ThrowIfNull(at);

        return $"/Projects/Move?project={Uri.EscapeDataString(at.Project)}&agent={Uri.EscapeDataString(at.Name)}&steps=true";
    }

    /// <summary>Where the agent's own page is.</summary>
    public string AgentPage =>
        $"/Projects/Agent?project={Uri.EscapeDataString(Project ?? string.Empty)}&agent={Uri.EscapeDataString(Agent ?? string.Empty)}";

    /// <summary>Says what a move will do, or where the one that stands is.</summary>
    /// <returns>The page, or the agent's once the move whose steps were open has ended.</returns>
    public async Task<IActionResult> OnGetAsync()
    {
        if (directory.Find(Project) is not { } project || !AgentName.TryCreate(Agent, out var agent))
        {
            return RedirectToPage("/Index");
        }

        _ = await banners.NowAsync(wait: true, HttpContext.RequestAborted).ConfigureAwait(false);

        await ReadAsync(project, agent).ConfigureAwait(false);

        // The address of the steps and of the start are told apart, so a page left open lands in the right place when it reads again.
        // Still the timer's reload where it lands, and nobody at the console (PersonSeats).
        var byTimer = Request.Query.ContainsKey(Seating.PersonSeats.Reloaded) ? $"&{Seating.PersonSeats.Reloaded}=1" : string.Empty;

        return Move is not null && !Shown ? Redirect(Steps(new ActIn(project.Name.Value, agent.Value)) + byTimer)
            : Move is null && Shown && Problem is null ? Redirect(AgentPage + byTimer)
            : Page();
    }

    /// <summary>Starts the move, or cancels it.</summary>
    /// <returns>The steps once started everywhere, else the page saying what happened.</returns>
    public async Task<IActionResult> OnPostAsync()
    {
        if (directory.Find(Project) is not { } project || !AgentName.TryCreate(Agent, out var agent))
        {
            return RedirectToPage("/Index");
        }

        string? notDone = null;

        switch (Do)
        {
            case "start" or StartThere:
                var (startsFrom, starts, stands) = await FromAsync(project, agent).ConfigureAwait(false);

                // Of a move that has ended since the page was read: starting one now would stop an agent that is done moving.
                if (Do == StartThere && stands is null)
                {
                    return Redirect(AgentPage);
                }

                notDone = Moves.NotStarted(
                    await AgentMoving.StartMoveAsync(directory, startsFrom, starts, HttpContext.RequestAborted).ConfigureAwait(false));
                break;

            case "cancel":
                var (from, name, was) = await FromAsync(project, agent).ConfigureAwait(false);
                var cancelled = await AgentMoving.CancelMoveAsync(directory, from, name, HttpContext.RequestAborted).ConfigureAwait(false);
                var said = Moves.Cancelled(HistoryText.Neutralised(agent.Role), cancelled, was);

                Outcome = cancelled.Complete ? said : null;
                notDone = cancelled.Complete ? null : said;
                break;

            default:
                notDone = "This is not something the console does.";
                break;
        }

        // What the page draws next must know of the act it has just made.
        _ = await banners.NowAsync(wait: true, HttpContext.RequestAborted, again: true).ConfigureAwait(false);

        if (Do is "start" or StartThere && notDone is null)
        {
            return Redirect(Steps(new ActIn(project.Name.Value, agent.Value)));
        }

        if (Outcome is null)
        {
            await ReadAsync(project, agent).ConfigureAwait(false);
            Problem = notDone;
        }

        AsOf = DateTimeOffset.Now;

        return Page();
    }

    // Where to ask, and the move that stands: read now, since a project that went down since the last read reaches no other.
    private async Task<(string Project, AgentName Agent, RepositoryMove? Stands)> FromAsync(ProjectSettings project, AgentName agent)
    {
        _ = await banners.NowAsync(wait: true, HttpContext.RequestAborted, again: true).ConfigureAwait(false);

        var stands = banners.MoveOf(project.Name.Value, agent.Value);

        return stands?.ToActFrom(project.Name.Value).First() is { } at && AgentName.TryCreate(at.Name, out var there)
            ? (at.Project, there, stands)
            : (project.Name.Value, agent, stands);
    }

    private async Task ReadAsync(ProjectSettings project, AgentName agent)
    {
        AsOf = DateTimeOffset.Now;
        Move = banners.MoveOf(project.Name.Value, agent.Value);

        if (Move is not null)
        {
            return;
        }

        var read = await BrokerDirectory.ReadAsync(async () =>
            await new BrokerClient(directory.ClientFor(project)).RegistryAsync(HttpContext.RequestAborted).ConfigureAwait(false))
            .ConfigureAwait(false);

        Problem = read.Problem;

        if (read.Value?.FirstOrDefault(row => row.Name == agent) is { } row)
        {
            var withTurns = (await TurnsElsewhere.AddAsync(directory, project, [row], HttpContext.RequestAborted).ConfigureAwait(false))[0];

            Before = await AgentMoving.ReachAsync(directory, project.Name.Value, withTurns, HttpContext.RequestAborted).ConfigureAwait(false);
        }
    }
}
