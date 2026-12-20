using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Core;
using Parley.Client;
using Parley.Client.Views;


namespace Parley.Web.Pages.Projects;

/// <summary>
/// One project's conversations, which can be narrowed to the ones an agent is party to.
/// </summary>
/// <remarks>
/// The roster, roadmaps, health, files and settings each have their own page in the project's rail. The roster
/// is read here only to offer the filter. Two contained reads rather than one: a registry that does not answer must cost
/// the filter and leave the conversations, and the reverse.
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
public sealed class AgentsModel(BrokerDirectory directory) : PageModel
{
    /// <summary>Which project this page is showing.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Project { get; set; }

    /// <summary>Restrict the conversations to those this agent is party to.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Participant { get; set; }

    /// <summary>Where to resume, for the next page of conversations.</summary>
    [BindProperty(SupportsGet = true)]
    public string? PageToken { get; set; }

    /// <summary>Whether archived conversations are in the list.</summary>
    /// <remarks>
    /// In the query string rather than in a cookie, so a link to this page carries what the sender
    /// was looking at. A view preference kept per browser would make two people describing the same
    /// screen disagree about what is on it.
    /// </remarks>
    [BindProperty(SupportsGet = true)]
    public bool ShowArchived { get; set; }

    /// <summary>Whether conversations between agents only are in the list.</summary>
    /// <remarks>In the address for the reason <see cref="ShowArchived"/> is.</remarks>
    [BindProperty(SupportsGet = true)]
    public bool ShowAgentOnly { get; set; }

    /// <summary>How the conversations are ordered.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Sort { get; set; }

    /// <summary>How many conversations the last bulk act changed, shown once after it.</summary>
    [BindProperty(SupportsGet = true)]
    public int Filed { get; set; }

    /// <summary>How many the last bulk act could not change.</summary>
    [BindProperty(SupportsGet = true)]
    public int Failed { get; set; }

    /// <summary>How many of those the last bulk act changed were between agents only.</summary>
    [BindProperty(SupportsGet = true)]
    public int FiledAgentOnly { get; set; }

    /// <summary>Which bulk act was last done, as one of this page's own two tokens.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Did { get; set; }

    /// <summary>The words for the last bulk act, or <see langword="null"/> when the address names none this page does.</summary>
    /// <remarks>
    /// The address is a link anybody can write, an agent's message included, so it only chooses between this page's own
    /// sentences and its counts are held to what one act can change. Its words are never drawn.
    /// </remarks>
    public string? DidWords => Did switch
    {
        "archived" => "archived",
        "restored" => "brought back",
        _ => null,
    };

    /// <summary>How many the status line says were changed, held to what one act can change.</summary>
    public int FiledShown => Math.Clamp(Filed, 0, MostAtOnce);

    /// <summary>How many of them the status line says were between agents only, never more than were changed.</summary>
    public int FiledAgentOnlyShown => Math.Clamp(FiledAgentOnly, 0, FiledShown);

    /// <summary>How many the status line says could not be changed, held to what one act can change.</summary>
    public int FailedShown => Math.Clamp(Failed, 0, MostAtOnce);

    /// <summary>The agents registered in it.</summary>
    public IReadOnlyList<AgentRecord> Agents { get; private set; } = [];

    /// <summary>What they have been talking about, most recent first.</summary>
    public IReadOnlyList<ConversationSummary> Conversations { get; private set; } = [];

    /// <summary>The token for the following page, if there is one.</summary>
    public string? NextPageToken { get; private set; }

    /// <summary>What the broker left out of the list, so the page can say so and offer each kind back.</summary>
    public ConversationsOmitted Omitted { get; private set; } = ConversationsOmitted.None;

    /// <summary>What the list says about the conversations it is not showing.</summary>
    /// <remarks>
    /// Always rendered when anything is hidden. A conversation left out goes on receiving messages, so without
    /// this a busy one is invisible with nothing saying so.
    /// </remarks>
    public string Hidden { get; private set; } = string.Empty;

    /// <summary>What takes the place of the list when everything in it was left out; empty otherwise.</summary>
    /// <remarks>Only on the first page: an empty later page is the end of a list, not a list with nothing to show.</remarks>
    public IReadOnlyList<string> AllHidden { get; private set; } = [];

    /// <summary>This list with one thing about it changed and the rest as it is.</summary>
    /// <param name="archived">Whether archived ones are shown, or null to leave that.</param>
    /// <param name="agentOnly">Whether those between agents only are shown, or null to leave that.</param>
    /// <param name="sort">The order, or null to leave it.</param>
    /// <param name="pageToken">The page to resume at, or null for the first.</param>
    /// <returns>An address on this console.</returns>
    /// <remarks>Every link on the page is made here, so none can drop the agent picked, the order or a switch.</remarks>
    public string Here(bool? archived = null, bool? agentOnly = null, string? sort = null, string? pageToken = null)
    {
        var parts = new List<KeyValuePair<string, string?>> { new("project", Project) };

        void Add(string key, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                parts.Add(new(key, value));
            }
        }

        Add("participant", Participant);
        Add("showAgentOnly", agentOnly ?? ShowAgentOnly ? "true" : null);
        Add("showArchived", archived ?? ShowArchived ? "true" : null);
        Add("sort", sort ?? Sort);
        Add("pageToken", pageToken);

        return "/Projects/Agents" + QueryString.Create(parts);
    }

    /// <summary>Why the roster could not be read, when it could not.</summary>
    public string? Problem { get; private set; }

    /// <summary>Why the conversations could not be read, when they could not.</summary>
    public string? ConversationProblem { get; private set; }

    /// <summary>Why the participant filter was not applied, when it was not.</summary>
    /// <remarks>
    /// Said rather than swallowed. A filter that is not a name cannot be applied, and the
    /// alternative to saying so is a page that quietly returns every conversation in the project
    /// — not an empty result somebody would question but a full one they would read as the
    /// answer to what they asked.
    /// </remarks>
    public string? FilterProblem { get; private set; }

    /// <summary>The agents the conversations can be narrowed to, as the filter offers them.</summary>
    /// <remarks>The roster, plus the agent being filtered on when it is not on it, so the filter never hides what it applies.</remarks>
    public IReadOnlyList<string> ParticipantChoices { get; private set; } = [];

    /// <summary>When the broker answered.</summary>
    public DateTimeOffset AsOf { get; private set; }

    /// <summary>Reads the roster and the conversations for the named project.</summary>
    /// <returns>The page, or a redirect when the project is not one this machine knows.</returns>
    public async Task<IActionResult> OnGetAsync()
    {
        var project = directory.Find(Project);

        if (project is null)
        {
            // A project this machine does not have is not an error page, it is the wrong address.
            return RedirectToPage("/Index");
        }

        var token = HttpContext.RequestAborted;
        var broker = new BrokerClient(directory.ClientFor(project));

        var roster = await BrokerDirectory.ReadAsync(async () =>
            await broker.RegistryAsync(token).ConfigureAwait(false)).ConfigureAwait(false);

        // Parley is not an agent, so it is not on the roster (SPEC.md principle 2.11): a row for it would link to a page
        // offering retire and purge, each of which the broker refuses. It is shown where it acts — as the sender
        // of its questions, and on the ownership review.
        Agents = [.. (roster.Value ?? []).Where(agent => !agent.Facilitator)];
        Problem = roster.Problem;

        var choices = Agents.Select(agent => agent.Name.Value).ToList();

        if (!string.IsNullOrWhiteSpace(Participant) && !choices.Contains(Participant, StringComparer.Ordinal))
        {
            choices.Add(Participant);
        }

        ParticipantChoices = choices;

        AgentName? participant = null;

        if (!string.IsNullOrWhiteSpace(Participant))
        {
            if (AgentName.TryCreate(Participant, out var named))
            {
                participant = named;
            }
            else
            {
                FilterProblem =
                    $"'{Participant}' is not a name an agent can have, so it was not used to "
                    + "narrow this list. Everything in the project is shown.";
            }
        }

        var listed = await BrokerDirectory.ReadAsync(async () =>
            await broker.ConversationsAsync(participant, pageToken: PageToken,
                includeArchived: ShowArchived, omitAgentOnly: !ShowAgentOnly, cancellationToken: token).ConfigureAwait(false))
            .ConfigureAwait(false);

        var rows = ConversationsView.Sorted(
            ConversationsView.Rows(listed.Value?.Items ?? []),
            string.Equals(Sort, "name", StringComparison.Ordinal) ? SortBy.Name : SortBy.Activity);

        // Ordered through the shared derivation and then mapped back, so the console and the
        // terminal cannot sort the same list differently: anything both surfaces decide is decided once.
        Conversations =
        [
            .. rows.Select(row => (listed.Value?.Items ?? []).First(c => c.Id == row.Id))
        ];

        NextPageToken = listed.Value?.NextPageToken;
        Omitted = listed.Value?.Omitted ?? ConversationsOmitted.None;
        Hidden = ConversationsView.Hidden(Omitted, participant);
        AllHidden = Conversations.Count == 0 && string.IsNullOrEmpty(PageToken)
            ? ConversationsView.AllHidden(Omitted, participant)
            : [];
        ConversationProblem = listed.Problem;
        AsOf = DateTimeOffset.Now;

        return Page();
    }

    /// <summary>Files a conversation away, or brings it back.</summary>
    /// <param name="id">The conversation.</param>
    /// <param name="archived">Whether it is archived now, so this reverses it.</param>
    /// <returns>The page again, showing the result.</returns>
    /// <remarks>
    /// No typed name: nothing is destroyed and one click reverses it, so a confirmation here
    /// would be a dialog in front of a light switch.
    /// </remarks>
    public async Task<IActionResult> OnPostArchiveAsync([FromForm] string id, [FromForm] bool archived)
    {
        var project = directory.Find(Project);

        if (project is null || string.IsNullOrWhiteSpace(id))
        {
            return RedirectToPage("/Index");
        }

        var token = HttpContext.RequestAborted;
        var broker = new BrokerClient(directory.ClientFor(project));

        _ = await BrokerDirectory.ReadAsync(async () => archived
            ? await broker.UnarchiveAsync(id, token).ConfigureAwait(false)
            : await broker.ArchiveAsync(id, token).ConfigureAwait(false)).ConfigureAwait(false);

        return RedirectToPage(new { project = Project, participant = Participant, showAgentOnly = ShowAgentOnly, showArchived = ShowArchived, sort = Sort });
    }

    /// <summary>The most conversations one bulk act takes, so a forged form cannot hold the broker for minutes.</summary>
    private const int MostAtOnce = 500;

    /// <summary>Files several conversations away at once, brings them back, or files every one with nothing still open.</summary>
    /// <param name="ids">The ticked conversations. Ignored by <c>archiveclosed</c>.</param>
    /// <param name="op"><c>archive</c>, <c>unarchive</c> or <c>archiveclosed</c>.</param>
    /// <returns>The page again, saying how many were changed and how many were not.</returns>
    /// <remarks>
    /// Archiving stays unconfirmed for the reason the single act is: nothing is lost and it reverses. Each is its own
    /// broker call, so one that fails (a conversation destroyed since the page was drawn) is counted and the rest go on.
    /// <c>archiveclosed</c> files every conversation in the project that holds nothing still open, ended or only quiet:
    /// what the list shows without its "still open" tag, which is what the person means by closed. It ignores the
    /// list's filter and ticks. It asks the broker rather than trusting the page, so one where work opened before the
    /// broker was asked is not filed; work that opens between that answer and its own archive is filed with it. A quiet
    /// one can take new work later: work that involves the person reaches their Inbox, and the line under the filter
    /// says how many conversations left out hold work still open. It files those between agents only too, shown or not,
    /// and the page afterwards says how many they were (the person's choice, exchange #312).
    /// </remarks>
    public async Task<IActionResult> OnPostBulkAsync([FromForm] string[] ids, [FromForm] string op)
    {
        var project = directory.Find(Project);

        if (project is null)
        {
            return RedirectToPage("/Index");
        }

        var token = HttpContext.RequestAborted;
        var broker = new BrokerClient(directory.ClientFor(project));
        var targets = new List<string>();
        var agentOnly = new HashSet<string>(StringComparer.Ordinal);

        if (string.Equals(op, "archiveclosed", StringComparison.Ordinal))
        {
            string? next = null;

            do
            {
                var page = await BrokerDirectory.ReadAsync(async () =>
                    await broker.ConversationsAsync(pageToken: next, includeArchived: false, cancellationToken: token)
                        .ConfigureAwait(false)).ConfigureAwait(false);

                if (page.Value is null)
                {
                    break;
                }

                var closed = page.Value.Items.Where(c => !c.Archived && !c.HasOpenExchange).ToList();

                targets.AddRange(closed.Select(c => c.Id));
                agentOnly.UnionWith(closed.Where(c => c.AgentOnly).Select(c => c.Id));
                next = page.Value.NextPageToken;
            }
            while (next is not null && targets.Count < MostAtOnce);
        }
        else if (string.Equals(op, "archive", StringComparison.Ordinal) || string.Equals(op, "unarchive", StringComparison.Ordinal))
        {
            targets.AddRange(ids.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal));
        }
        else
        {
            return RedirectToPage(new { project = Project, participant = Participant, showAgentOnly = ShowAgentOnly, showArchived = ShowArchived, sort = Sort });
        }

        var restore = string.Equals(op, "unarchive", StringComparison.Ordinal);
        int done = 0, failed = 0, doneAgentOnly = 0;

        foreach (var id in targets.Take(MostAtOnce))
        {
            var changed = await BrokerDirectory.ReadAsync(async () => restore
                ? await broker.UnarchiveAsync(id, token).ConfigureAwait(false)
                : await broker.ArchiveAsync(id, token).ConfigureAwait(false)).ConfigureAwait(false);

            if (changed.Value == true)
            {
                done++;
                doneAgentOnly += agentOnly.Contains(id) ? 1 : 0;
            }
            else
            {
                failed++;
            }
        }

        return RedirectToPage(new
        {
            project = Project,
            participant = Participant,
            showAgentOnly = ShowAgentOnly,
            showArchived = ShowArchived,
            sort = Sort,
            filed = done,
            filedAgentOnly = doneAgentOnly,
            failed,
            did = restore ? "restored" : "archived"
        });
    }
}
