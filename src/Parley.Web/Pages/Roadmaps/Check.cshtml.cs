using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Client;
using Parley.Client.Rendering;
using Parley.Client.Roadmaps;
using Parley.Client.Seating;
using Parley.Core;
using Parley.Web.Seating;

namespace Parley.Web.Pages.Roadmaps;

/// <summary>
/// Asking every agent in the project how a roadmap stands, having first said what that sends and to whom (SPEC.md §5.7).
/// </summary>
/// <remarks>
/// <para>
/// <b>The person's own Request, and no operation of an agent's.</b> The roadmap is the person's and no agent reads one
/// (principle 2.12), so what the agents see is the items' words in a Request the person sends, as when an item is started.
/// Each agent answers in its own Result. Nothing a roadmap holds is changed here: the person reads the answers and edits the
/// roadmap, or does not.
/// </para>
/// <para>
/// <b>The agents are told not to propose a roadmap in answer.</b> Confirming a revision supersedes every other waiting
/// proposal naming that roadmap (§5.7), so every agent proposing one would leave the person one view and the rest
/// discarded; the views are wanted together.
/// </para>
/// <para>
/// <b>A page of its own.</b> The send wakes every agent that is not running, and every agent in the project is asked, so a
/// GET says who and what and only a POST sends.
/// </para>
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
/// <param name="seats">The seats this console holds.</param>
/// <param name="notices">What the console tells the person.</param>
[RequestSizeLimit(Parley.Web.Pages.Projects.FilesModel.PlaceLimitBytes)]
[RequestFormLimits(MultipartBodyLengthLimit = Parley.Web.Pages.Projects.FilesModel.PlaceLimitBytes)]
public sealed class CheckModel(
    BrokerDirectory directory,
    SeatBook seats,
    Parley.Web.Notifications.NotificationLog notices) : PageModel
{
    /// <summary>Which project.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Project { get; set; }

    /// <summary>Which roadmap.</summary>
    [BindProperty(SupportsGet = true)]
    public long Id { get; set; }

    /// <summary>The roadmap, once read.</summary>
    public Roadmap? Roadmap { get; private set; }

    /// <summary>Everybody the Request goes to: every active agent in the project but the person and Parley.</summary>
    public IReadOnlyList<AgentName> Agents { get; private set; } = [];

    /// <summary>What is sent: the page's words until the person changes them.</summary>
    /// <remarks>A message of the person's, so it is theirs to change before it goes (SPEC.md §5.6).</remarks>
    [BindProperty, FromForm]
    public string? Says { get; set; }

    /// <summary>Whether the coordinator is sent the answers to merge once all are in (SPEC.md §5.7).</summary>
    /// <remarks>On when the project has a coordinator, until the person turns it off; nothing is merged without one.</remarks>
    [BindProperty, FromForm]
    public bool Merge { get; set; }

    /// <summary>The project's coordinator, who would be sent the answers to merge, or null when none is named.</summary>
    public AgentName? Coordinator { get; private set; }

    /// <summary>The merge's words before the answers, as the coordinator would be sent them.</summary>
    /// <remarks>Shown with the conversation's name as it will start: the rest of the name is the time the check is sent.</remarks>
    public string? MergeOpening { get; private set; }

    /// <summary>What the person pasted or dropped into the box, placed once the words have started the conversation.</summary>
    [BindProperty, FromForm]
    public IList<IFormFile> Attachments { get; set; } = [];

    /// <summary>Files placed, each as its name and hash, to name in the message that follows the words.</summary>
    public IList<string> Attached { get; } = [];

    /// <summary>Where each live item stands, as the page read it.</summary>
    private RoadmapStanding? Standing { get; set; }

    /// <summary>The words the page offers, before the person changes them.</summary>
    public string? Offered { get; private set; }

    /// <summary>What became of each Request that was not taken, when none was.</summary>
    public IReadOnlyList<(string Agent, string Outcome)> Refused { get; private set; } = [];

    /// <summary>Why this could not be drawn or done.</summary>
    public string? Problem { get; private set; }

    /// <summary>Says what asking would do. Nothing is sent here.</summary>
    /// <returns>The page.</returns>
    public async Task<IActionResult> OnGetAsync()
    {
        if (directory.Find(Project) is not { } project)
        {
            return RedirectToPage("/Index");
        }

        await ReadAsync(project).ConfigureAwait(false);
        Says = Offered;
        Merge = Coordinator is not null;

        return Page();
    }

    /// <summary>Sends the Request to every agent.</summary>
    /// <returns>The conversation it opened, or this page with what went wrong.</returns>
    public async Task<IActionResult> OnPostAsync()
    {
        if (directory.Find(Project) is not { } project)
        {
            return RedirectToPage("/Index");
        }

        var token = HttpContext.RequestAborted;

        await ReadAsync(project).ConfigureAwait(false);

        if (Roadmap is null || Agents.Count == 0)
        {
            return Page();
        }

        if (string.IsNullOrWhiteSpace(Says))
        {
            Problem = "Nothing was written, so nothing was sent.";

            return Page();
        }

        var seated = await PersonSeats.EnsureAsync(seats, directory, project, token).ConfigureAwait(false);

        if (seated.Hold is not { } hold)
        {
            Problem = $"Nothing was sent: {seated.Problem}";

            return Page();
        }

        // One conversation per check, to the second, so each is read on its own and an earlier one is never added to.
        var conversation = CheckWords.Conversation(Roadmap.Number, DateTime.Now);
        var voice = new SeatVoice(directory.AgentsFor(project), hold.Seat);
        var reached = new List<AgentName>();
        var refused = new List<(string, string)>();

        foreach (var agent in Agents)
        {
            // The sweep can release the seat while this runs, and nothing is sent under a name the book no longer holds.
            if (hold.Lost)
            {
                refused.Add((agent.Value, "Not sent: this console's seat was released while it was sending."));
                continue;
            }

            var said = await voice.RequestAsync(agent, Says, conversation, token).ConfigureAwait(false);

            if (said.StartsWith("Sent.", StringComparison.Ordinal))
            {
                reached.Add(agent);
            }
            else
            {
                refused.Add((agent.Value, said));
            }
        }

        foreach (var (who, outcome) in refused)
        {
            notices.Add(project.Name.Value, conversation, who, outcome, false);
        }

        if (reached.Count == 0)
        {
            Refused = refused;
            Problem = Attachments.Count > 0
                ? "Nobody took your words, so the files you attached were not placed. Attach them again when you send."
                : "Nobody took your words, so nothing was started.";

            return Page();
        }

        notices.Add(
            project.Name.Value, conversation, "Roadmap check",
            string.Create(CultureInfo.InvariantCulture, $"Asked {reached.Count} of {Agents.Count} agents about roadmap #{Roadmap.Number}."),
            refused.Count == 0);

        // Recorded once the Requests are in, so the broker reads what was really sent; the merge goes only with a coordinator
        // named, and in the words the page showed, with this check's own name in them (SPEC.md §5.7).
        var merging = Merge && Coordinator is not null;
        var recorded = await BrokerDirectory.ReadAsync(async () =>
            await new BrokerClient(directory.ClientFor(project)).BeginRoadmapCheckAsync(
                Roadmap.Id, conversation, merging, merging ? CheckWords.Opening(Roadmap, Standing!, conversation) : null, token)
                .ConfigureAwait(false)).ConfigureAwait(false);

        if (recorded.Value is { Refused: { Length: > 0 } why })
        {
            notices.Add(project.Name.Value, conversation, "Roadmap check", why, false);
        }
        else if (recorded.Problem is { Length: > 0 } unreachable)
        {
            notices.Add(project.Name.Value, conversation, "Roadmap check", "The check was sent but not recorded, so it will not merge by itself: " + unreachable, false);
        }

        await ComposerFiles.SendAfterWordsAsync(
            new BrokerClient(directory.ClientFor(project)), voice, notices, project.Name.Value, conversation,
            Attachments, Attached, reached, token).ConfigureAwait(false);

        return RedirectToPage("/Conversations/Detail", new { project = project.Name.Value, id = conversation });
    }

    private async Task ReadAsync(ProjectSettings project)
    {
        var broker = new BrokerClient(directory.ClientFor(project));
        var token = HttpContext.RequestAborted;

        var read = await BrokerDirectory.ReadAsync(async () =>
            await broker.RoadmapAsync(Id, token).ConfigureAwait(false)).ConfigureAwait(false);

        if (!read.Reachable)
        {
            Problem = read.Problem;

            return;
        }

        if (read.Value is not { } roadmap)
        {
            Problem = "There is no such roadmap in this project.";

            return;
        }

        // Before anything is sent: the broker refuses to record a check of an archived roadmap, but only after every
        // Request has gone, which would ask every agent about a roadmap the person put away (SPEC.md §5.7).
        if (roadmap.Archived)
        {
            Problem = "That roadmap is archived. Restore it first.";

            return;
        }

        var roll = await BrokerDirectory.ReadAsync(async () =>
            await broker.RegistryAsync(token).ConfigureAwait(false)).ConfigureAwait(false);

        if (!roll.Reachable)
        {
            Problem = roll.Problem;

            return;
        }

        // Without the wait-for graph an item reads "could not be read", which is said as that and never as not started.
        var waiting = await BrokerDirectory.ReadAsync(async () =>
            await broker.WaitingAsync(token).ConfigureAwait(false)).ConfigureAwait(false);

        var coordinator = await BrokerDirectory.ReadAsync(async () =>
            await broker.CoordinatorAsync(token).ConfigureAwait(false)).ConfigureAwait(false);

        Roadmap = roadmap;
        Agents = RoomRoster.NotInIt(roll.Value, [], PersonSeat.On(project.Name));
        Standing = ItemStates.Of(roadmap, waiting.Value, PersonSeat.On(project.Name));
        Offered = Words(roadmap, Standing);
        Coordinator = coordinator.Value;
        MergeOpening = Coordinator is null ? null : CheckWords.Opening(roadmap, Standing, Prefix(roadmap.Number) + "…");

        if (Agents.Count == 0)
        {
            Problem = "There is no agent in this project to ask.";
        }
    }

    /// <summary>The Request: what is wanted, then the items as they stand.</summary>
    /// <param name="roadmap">The roadmap.</param>
    /// <param name="standing">Where each live item stands.</param>
    /// <returns>The words, which the terminal sends too (<see cref="CheckWords.Asking"/>).</returns>
    internal static string Words(Roadmap roadmap, RoadmapStanding standing) => CheckWords.Asking(roadmap, standing);

    /// <summary>What the name of every conversation a check of one roadmap opened begins with.</summary>
    /// <param name="roadmapNumber">The roadmap's number.</param>
    /// <returns>The beginning of the name.</returns>
    internal static string Prefix(int roadmapNumber) => CheckWords.Prefix(roadmapNumber);
}
