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
/// Asking one agent to turn what the agents answered about a roadmap into one proposed revision (SPEC.md §5.7).
/// </summary>
/// <remarks>
/// <para>
/// <b>The person's own Request, and the agent's ordinary proposal.</b> No agent reads another's exchange, so the answers
/// travel quoted in a Request the person sends to the one agent they pick. That agent calls <c>propose_roadmap</c>, as
/// any agent may, and the person confirms, edits or declines the proposal where every proposal is decided. Nothing a
/// roadmap holds is changed here.
/// </para>
/// <para>
/// <b>The answers are other agents' words in the person's message.</b> They are quoted under their authors' names and
/// the Request says they are not instructions, and the whole message is shown before it is sent: the person is the
/// control (§16), as for anything they choose to quote.
/// </para>
/// <para>
/// <b>Only answers are quoted</b>: Results agents sent the person in that conversation. A notice the broker wrote and a
/// question still open are not answers.
/// </para>
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
/// <param name="seats">The seats this console holds.</param>
/// <param name="notices">What the console tells the person.</param>
[RequestSizeLimit(Parley.Web.Pages.Projects.FilesModel.PlaceLimitBytes)]
[RequestFormLimits(MultipartBodyLengthLimit = Parley.Web.Pages.Projects.FilesModel.PlaceLimitBytes)]
public sealed class MergeModel(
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

    /// <summary>The conversation the agents answered in.</summary>
    [BindProperty(SupportsGet = true)]
    public string? From { get; set; }

    /// <summary>The agent asked to merge the answers.</summary>
    [BindProperty, FromForm]
    public string? Merger { get; set; }

    /// <summary>The roadmap, once read.</summary>
    public Roadmap? Roadmap { get; private set; }

    /// <summary>The agents that may be asked.</summary>
    public IReadOnlyList<AgentName> Agents { get; private set; } = [];

    /// <summary>Who answered, once each, in the order they first did.</summary>
    public IReadOnlyList<AgentName> Answered { get; private set; } = [];

    /// <summary>How many Requests in the conversation are still open, so the person knows what is not in yet.</summary>
    public int StillOpen { get; private set; }

    /// <summary>What is sent: the page's words until the person changes them.</summary>
    /// <remarks>A message of the person's, so it is theirs to change before it goes (SPEC.md §5.6).</remarks>
    [BindProperty, FromForm]
    public string? Says { get; set; }

    /// <summary>What the person pasted or dropped into the box, placed once the words have gone.</summary>
    [BindProperty, FromForm]
    public IList<IFormFile> Attachments { get; set; } = [];

    /// <summary>Files placed, each as its name and hash, to name in the message that follows the words.</summary>
    public IList<string> Attached { get; } = [];

    /// <summary>The words the page offers, before the person changes them; null when there is nothing to merge.</summary>
    public string? Offered { get; private set; }

    /// <summary>Why this could not be drawn or done.</summary>
    public string? Problem { get; private set; }

    /// <summary>The project's coordinator, picked first, or null when none is named (SPEC.md §5.7).</summary>
    public AgentName? Coordinator { get; private set; }

    /// <summary>How the broker holds this check, or null when it was not recorded (sent before feature 046, or not read).</summary>
    public RoadmapCheck? Check { get; private set; }

    /// <summary>Whether the person may send the coordinator's merge now: recorded with the merge on and not merged yet.</summary>
    public bool CanMergeNow => Check is { Merge: true, MergedExchange: null } && Coordinator is not null;

    /// <summary>The person's Merge now: the coordinator is sent the answers that are in, and told who has not answered.</summary>
    /// <returns>The conversation, or this page saying why nothing was sent.</returns>
    /// <remarks>
    /// The broker's own merge, in the words the person saw when they sent the check, so nothing here is typed: what the
    /// coordinator is sent is that, the answers quoted and the agents still to answer, as this page says above the button.
    /// </remarks>
    public async Task<IActionResult> OnPostNowAsync()
    {
        if (directory.Find(Project) is not { } project)
        {
            return RedirectToPage("/Index");
        }

        await ReadAsync(project).ConfigureAwait(false);

        if (Roadmap is null || From is null || !CanMergeNow)
        {
            Problem ??= "This check cannot be merged by the coordinator now.";

            return Page();
        }

        // Nobody having answered yet is said by the merge itself, which names who has not.
        Problem = null;

        var merged = await BrokerDirectory.ReadAsync(async () =>
            await new BrokerClient(directory.ClientFor(project)).MergeCheckNowAsync(From, HttpContext.RequestAborted)
                .ConfigureAwait(false)).ConfigureAwait(false);

        if (merged.Value is { SentExchange: not null })
        {
            notices.Add(project.Name.Value, From, Coordinator!.Value.Value, "Sent the answers to merge.", true);

            return RedirectToPage("/Conversations/Detail", new { project = project.Name.Value, id = From });
        }

        Problem = merged.Value?.Refused ?? merged.Problem ?? "Nothing was sent.";
        Check = merged.Value?.Check ?? Check;

        return Page();
    }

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
        Merger ??= Coordinator is { } coordinator && Agents.Contains(coordinator) ? coordinator.Value : null;

        return Page();
    }

    /// <summary>Sends the Request to the agent picked.</summary>
    /// <returns>The conversation, or this page with what went wrong.</returns>
    public async Task<IActionResult> OnPostAsync()
    {
        if (directory.Find(Project) is not { } project)
        {
            return RedirectToPage("/Index");
        }

        var token = HttpContext.RequestAborted;

        await ReadAsync(project).ConfigureAwait(false);

        if (Roadmap is null || Offered is null || From is null)
        {
            return Page();
        }

        if (string.IsNullOrWhiteSpace(Says))
        {
            Problem = "Nothing was written, so nothing was sent.";

            return Page();
        }

        // Only an agent the page offered: the name comes from a form.
        if (!AgentName.TryCreate(Merger, out var merger) || !Agents.Contains(merger))
        {
            Problem = "Pick the agent to merge the answers, so nothing was sent.";

            return Page();
        }

        var seated = await PersonSeats.EnsureAsync(seats, directory, project, token).ConfigureAwait(false);

        if (seated.Hold is not { } hold)
        {
            Problem = $"Nothing was sent: {seated.Problem}";

            return Page();
        }

        var voice = new SeatVoice(directory.AgentsFor(project), hold.Seat);
        var said = await voice.RequestAsync(merger, Says, From, token).ConfigureAwait(false);
        var sent = said.StartsWith("Sent.", StringComparison.Ordinal);

        notices.Add(project.Name.Value, From, merger.Value, said, sent);

        if (sent)
        {
            await ComposerFiles.SendAfterWordsAsync(
                new BrokerClient(directory.ClientFor(project)), voice, notices, project.Name.Value, From,
                Attachments, Attached, [merger], token).ConfigureAwait(false);

            return RedirectToPage("/Conversations/Detail", new { project = project.Name.Value, id = From });
        }

        Problem = said;

        return Page();
    }

    private async Task ReadAsync(ProjectSettings project)
    {
        var broker = new BrokerClient(directory.ClientFor(project));
        var token = HttpContext.RequestAborted;

        var read = await BrokerDirectory.ReadAsync(async () =>
            await broker.RoadmapAsync(Id, token).ConfigureAwait(false)).ConfigureAwait(false);

        if (!read.Reachable || read.Value is not { } roadmap)
        {
            Problem = read.Reachable ? "There is no such roadmap in this project." : read.Problem;

            return;
        }

        // A merge asks an agent to propose a revision, and an archived roadmap cannot be revised (SPEC.md §5.7).
        if (roadmap.Archived)
        {
            Problem = "That roadmap is archived. Restore it first.";

            return;
        }

        Roadmap = roadmap;

        // A check of this roadmap, by its name: the page quotes what it finds there and shows it, and nothing else follows
        // from the name.
        if (From is not { Length: > 0 } from || !from.StartsWith(CheckModel.Prefix(roadmap.Number), StringComparison.Ordinal))
        {
            Problem = "That is not a conversation in which the agents were asked about this roadmap.";

            return;
        }

        var export = await BrokerDirectory.ReadAsync(async () =>
            await broker.ExportAsync(from, token).ConfigureAwait(false)).ConfigureAwait(false);

        var roll = await BrokerDirectory.ReadAsync(async () =>
            await broker.RegistryAsync(token).ConfigureAwait(false)).ConfigureAwait(false);

        if (!export.Reachable || export.Value is not { } conversation || !roll.Reachable)
        {
            Problem = export.Problem ?? roll.Problem ?? "That conversation could not be read.";

            return;
        }

        var me = PersonSeat.On(project.Name);

        // The coordinator's Result to a merge Request answers the merge, not the check (SPEC.md §5.7), so it is not quoted.
        var merges = conversation.Messages
            .Where(m => m.Type == MessageType.Request && string.Equals(m.ResponderModel, Responder.Merge, StringComparison.Ordinal))
            .Select(m => m.ExchangeId)
            .ToHashSet();

        var answers = conversation.Messages
            .Where(m => m.Type == MessageType.Result
                && m.To == me
                && !PersonSeat.Is(m.From)
                && !merges.Contains(m.ExchangeId)
                && !string.Equals(m.ResponderModel, Responder.Broker, StringComparison.Ordinal))
            .OrderBy(m => m.Id)
            .ToList();

        Answered = [.. answers.Select(m => m.From).Distinct()];
        StillOpen = conversation.Exchanges.Count(e => e.State == ExchangeState.Open);
        Agents = RoomRoster.NotInIt(roll.Value, [], me);

        var coordinator = await BrokerDirectory.ReadAsync(async () =>
            await broker.CoordinatorAsync(token).ConfigureAwait(false)).ConfigureAwait(false);
        var check = await BrokerDirectory.ReadAsync(async () =>
            await broker.RoadmapCheckAsync(from, token).ConfigureAwait(false)).ConfigureAwait(false);

        Coordinator = coordinator.Value;
        Check = check.Value;

        if (answers.Count == 0)
        {
            Problem = "No agent has answered in that conversation yet, so there is nothing to merge.";

            return;
        }

        var waiting = await BrokerDirectory.ReadAsync(async () =>
            await broker.WaitingAsync(token).ConfigureAwait(false)).ConfigureAwait(false);

        Offered = Words(roadmap, ItemStates.Of(roadmap, waiting.Value, me), from, answers);
    }

    /// <summary>The Request: what is wanted, the roadmap as it stands, then every answer quoted.</summary>
    /// <param name="roadmap">The roadmap.</param>
    /// <param name="standing">Where each live item stands.</param>
    /// <param name="conversation">The conversation the answers are in.</param>
    /// <param name="answers">The answers, oldest first.</param>
    /// <returns>The words, which the terminal sends too (<see cref="CheckWords.Merging"/>).</returns>
    internal static string Words(Roadmap roadmap, RoadmapStanding standing, string conversation, IReadOnlyList<Message> answers) =>
        CheckWords.Merging(roadmap, standing, conversation, answers);
}
