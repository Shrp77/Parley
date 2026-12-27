using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Client;
using Parley.Client.Views;
using Parley.Core;
using Parley.Web.Pages.Shared;

namespace Parley.Web.Pages.Projects;

/// <summary>Starts, stops and restarts the agents a person ticked, and takes a stop back (SPEC.md §14, feature 079).</summary>
/// <remarks>
/// <para>
/// <b>A stop and a restart ask first, and a start does not.</b> Opened with a GET the page is the question and changes nothing, so the
/// bar works with no script; with script the same markup is shown over the page as a dialog. A start only ends a stop, so the bar posts it.
/// </para>
/// <para>
/// <b>Whom it reaches is decided again when the answer arrives</b>, by <see cref="AgentActing"/>: the page may have been open for a while.
/// </para>
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
/// <param name="banners">What the frame says on every page, read again after an act so the page gone back to says what is so now.</param>
public sealed class ActManyModel(BrokerDirectory directory, RunnerBanners banners) : PageModel
{
    /// <summary>The key the frame reads what was done from.</summary>
    public const string Said = "ActSaid";

    /// <summary>The key that says nothing of it was done.</summary>
    public const string Failed = "ActFailed";

    /// <summary>What to do: <c>start</c>, <c>stop</c> or <c>restart</c>.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Act { get; set; }

    /// <summary>The agents' whole names.</summary>
    [BindProperty(SupportsGet = true)]
    public string[] Agent { get; set; } = [];

    /// <summary>The project they were chosen in, or none when it was all of them.</summary>
    /// <remarks>Not called <c>project</c>, which Add to project, reached by the same form, reads as where to add them.</remarks>
    [BindProperty(SupportsGet = true)]
    public string? Within { get; set; }

    /// <summary>The page to go back to: one of this console's own.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Back { get; set; }

    /// <summary>Whether this asks about agents that finish their turn first, to cut them off instead.</summary>
    [BindProperty(SupportsGet = true)]
    public bool Cut { get; set; }

    /// <summary>Whether the question offered to wait, so an absent <see cref="Finish"/> is an answer and not a form left short.</summary>
    [BindProperty, FromForm]
    public bool Offered { get; set; }

    /// <summary>Whether those at work finish their turn first.</summary>
    [BindProperty, FromForm]
    public bool Finish { get; set; }

    /// <summary>Whether the console's own script sent it, which goes back by itself.</summary>
    [BindProperty, FromForm]
    public bool Script { get; set; }

    /// <summary>What it would do to whom; null when the act is not known or nothing was ticked.</summary>
    public ActPlan? Plan { get; private set; }

    /// <summary>What to say about names that were not taken or not found, and projects that could not be asked.</summary>
    public IReadOnlyList<string> Notes { get; private set; } = [];

    /// <summary>Where Cancel leads.</summary>
    public string Return => Url.IsLocalUrl(Back) ? Back! : Parley.Web.Pages.IndexModel.AgentsOf(Within);

    /// <summary>The address of the question about some agents.</summary>
    /// <param name="act">The act.</param>
    /// <param name="agents">Their whole names.</param>
    /// <param name="back">The page to go back to.</param>
    /// <param name="project">The project they are chosen in, or null.</param>
    /// <param name="cut">Whether it is to cut off agents that finish first.</param>
    /// <returns>The address.</returns>
    public static string Ask(AgentAct act, IEnumerable<string> agents, string back, string? project = null, bool cut = false)
    {
        ArgumentNullException.ThrowIfNull(agents);

        var query = new List<KeyValuePair<string, string?>> { new("act", act.ToString().ToLowerInvariant()) };

        query.AddRange(agents.Select(agent => new KeyValuePair<string, string?>("agent", agent)));

        if (project is { Length: > 0 })
        {
            query.Add(new("within", project));
        }

        if (cut)
        {
            query.Add(new("cut", "true"));
        }

        query.Add(new("back", back));

        return "/Projects/ActMany" + QueryString.Create(query);
    }

    /// <summary>Asks, and changes nothing.</summary>
    /// <returns>The question.</returns>
    public async Task<IActionResult> OnGetAsync()
    {
        await PlanAsync().ConfigureAwait(false);

        return Page();
    }

    /// <summary>The same question without the frame, for the script to show over the page it was asked from.</summary>
    /// <returns>The question's markup.</returns>
    public async Task<IActionResult> OnGetQuestionAsync()
    {
        await PlanAsync().ConfigureAwait(false);

        return Partial("_ActQuestion", this);
    }

    /// <summary>Does it.</summary>
    /// <returns>The page it was asked from, saying what was done.</returns>
    public async Task<IActionResult> OnPostAsync() => TryAct(Act, out var act)
        ? await DoAsync(act).ConfigureAwait(false)
        : Answer("That is nothing Parley can do to an agent. Nothing was changed.", failed: true);

    /// <summary>Starts them, which the bar's button does with no question.</summary>
    /// <returns>The page it was pressed on, saying what was done.</returns>
    public Task<IActionResult> OnPostStartAsync() => DoAsync(AgentAct.Start);

    /// <summary>Takes the stop back for those of the agents that still work, and for no other.</summary>
    /// <returns>The page it was pressed on, saying what was done.</returns>
    public async Task<IActionResult> OnPostCarryOnAsync()
    {
        var ticked = TickedAgents.Read(Agent);
        var done = await AgentActing.CarryOnAsync(directory, ticked.Names, Within, HttpContext.RequestAborted).ConfigureAwait(false);

        return await SaidAsync(done.Says(), failed: done.CarriedOn.Count == 0 && done.Problems.Count > 0).ConfigureAwait(false);
    }

    private static bool TryAct(string? said, out AgentAct act)
    {
        foreach (var one in Enum.GetValues<AgentAct>())
        {
            if (string.Equals(one.ToString(), said, StringComparison.OrdinalIgnoreCase))
            {
                act = one;

                return true;
            }
        }

        act = default;

        return false;
    }

    private async Task PlanAsync()
    {
        var ticked = TickedAgents.Read(Agent);

        if (!TryAct(Act, out var act) || ticked.Names.Count == 0)
        {
            return;
        }

        var read = await AgentActing.ReadAsync(directory, Within, HttpContext.RequestAborted).ConfigureAwait(false);
        var (agents, missing) = AgentActing.Named(read, ticked.Names, Within);

        Plan = AgentActs.Plan(act, agents, DateTimeOffset.UtcNow, Within, Cut);
        Notes =
        [
            .. ticked.Taken is { } taken ? new[] { taken } : [],
            .. missing.Take(AgentActs.MostNames).Select(name => $"{HistoryText.Neutralised(name)} is in no project that could be read."),
            .. read.Unread.Select(one => $"{one.Project} could not be asked: {WorkNow.ProblemLine(one.Problem)}"),
        ];
    }

    private async Task<IActionResult> DoAsync(AgentAct act)
    {
        var ticked = TickedAgents.Read(Agent);

        if (ticked.Names.Count == 0)
        {
            return Answer(TickedAgents.NoneTicked, failed: true);
        }

        // Cut off only when the person was asked and chose it: a form that lost its switch waits, which loses nothing.
        var now = act != AgentAct.Start && Offered && !Finish;
        var done = await AgentActing.DoAsync(
            directory, act, ticked.Names, $"{act} pressed in the web console", Within, now, Cut, HttpContext.RequestAborted).ConfigureAwait(false);

        return await SaidAsync(ticked.Taken is { } taken ? $"{done.Says()} {taken}" : done.Says(), failed: !done.Any).ConfigureAwait(false);
    }

    private async Task<IActionResult> SaidAsync(string said, bool failed)
    {
        // Read again, or the page gone back to would say for some seconds what was so before.
        _ = await banners.NowAsync(wait: true, HttpContext.RequestAborted, again: true).ConfigureAwait(false);

        return Answer(said, failed);
    }

    private IActionResult Answer(string said, bool failed)
    {
        TempData[Said] = said;
        TempData[Failed] = failed;

        // A script goes there itself: following the redirect for it would spend the answer on a page nobody sees.
        return Script ? new JsonResult(new { back = Return }) : LocalRedirect(Return);
    }
}
