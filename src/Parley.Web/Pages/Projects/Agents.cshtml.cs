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

    /// <summary>Whether only the conversations an agent is at work on are in the list, across all its pages (SPEC.md §11.6).</summary>
    /// <remarks>In the address for the reason <see cref="ShowArchived"/> is.</remarks>
    [BindProperty(SupportsGet = true)]
    public bool OnlyWorkedOn { get; set; }

    /// <summary>What the last act on this list did, what it left and why, shown once after it.</summary>
    /// <remarks>Kept apart from the address, which is a link anybody can write, an agent's message included.</remarks>
    [TempData]
    public string? Did { get; set; }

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
    /// <remarks>For the links that change one thing. The filter's own chips and <i>Clear</i> take things off instead.</remarks>
    public string Here(bool? archived = null, bool? agentOnly = null, string? sort = null, string? pageToken = null)
    {
        var place = Place;

        place.ShowAgentOnly = agentOnly ?? place.ShowAgentOnly;
        place.ShowArchived = archived ?? place.ShowArchived;
        place.Sort = sort ?? place.Sort;

        return place.List(Project, pageToken);
    }

    /// <summary>How the list is being looked at now, for the forms and pages that come back to it.</summary>
    public ConversationsPlace Place => new()
    {
        Participant = Participant,
        ShowAgentOnly = ShowAgentOnly,
        ShowArchived = ShowArchived,
        OnlyWorkedOn = OnlyWorkedOn,
        Sort = Sort,
    };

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
                    + "narrow this list.";
            }
        }

        // A turn another project asked for is told to that project alone, and the broker decides who is at work.
        var elsewhere = roster.Value is { } read
            ? TurnsElsewhere.Names(read, await TurnsElsewhere.AddAsync(directory, project, read, token).ConfigureAwait(false))
            : [];

        var listed = await BrokerDirectory.ReadAsync(async () =>
            await broker.ConversationsAsync(participant, pageToken: PageToken,
                includeArchived: ShowArchived, omitAgentOnly: !ShowAgentOnly,
                onlyWorkedOn: OnlyWorkedOn, workingElsewhere: elsewhere, cancellationToken: token).ConfigureAwait(false))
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
    /// would be a dialog in front of a light switch. The row's new place in the list says it was done, so only what was not is said.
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

        if (archived)
        {
            Did = (await BrokerDirectory.ReadAsync(() => broker.UnarchiveAsync(id, token)).ConfigureAwait(false)).Problem;
        }
        else
        {
            var filed = await ArchiveAsync(project, broker, new ArchiveChoice([id]), token).ConfigureAwait(false);

            Did = filed.Value is { } outcome ? string.Join(' ', ArchiveWords.Left(outcome.Left)) : filed.Problem;
        }

        return LocalRedirect(Place.List(Project));
    }

    /// <summary>Asks the broker to archive, telling it which agents another project says are in a turn.</summary>
    /// <remarks>When the agents cannot be read nothing is archived, and the reason is said.</remarks>
    private Task<ProjectRead<ArchiveOutcome>> ArchiveAsync(
        ProjectSettings project, BrokerClient broker, ArchiveChoice choice, CancellationToken token) =>
        BrokerDirectory.ReadAsync(async () =>
        {
            var elsewhere = await TurnsElsewhere.NamesAsync(directory, project, broker.RegistryAsync, token).ConfigureAwait(false);

            return await broker.ArchiveAsync(choice with { WorkingElsewhere = elsewhere }, token).ConfigureAwait(false);
        });

    /// <summary>The most conversations one bulk act takes, so a forged form cannot hold the broker for minutes.</summary>
    private const int MostAtOnce = 500;

    /// <summary>Files several conversations away at once, brings them back, or files every one that is closed.</summary>
    /// <param name="ids">The ticked conversations. Ignored by <c>archiveclosed</c>.</param>
    /// <param name="op"><c>archive</c>, <c>unarchive</c> or <c>archiveclosed</c>.</param>
    /// <returns>The page again, saying how many were changed and how many were not.</returns>
    /// <remarks>
    /// Archiving stays unconfirmed for the reason the single act is: nothing is lost and it reverses. The broker decides what is
    /// archived as it archives, from what is open and who is at work at that moment, never from the page.
    /// <c>archiveclosed</c> files every conversation in the project that holds nothing open and that no agent is at work on, ended or
    /// only quiet: what the list shows with no tag, which is what the person means by closed. It ignores the
    /// list's filter and ticks. A quiet one can take new work later: work that involves the person reaches their Inbox, and the line
    /// under the filter says how many conversations left out are open. It files those between agents only too, shown or not,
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
        List<string> ticked = [.. ids.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).Take(MostAtOnce)];

        switch (op)
        {
            case "archiveclosed":
                var closed = await ArchiveAsync(project, broker, ArchiveChoice.EveryClosed, token).ConfigureAwait(false);

                Did = closed.Value is { } all ? ArchiveWords.Say(all) : closed.Problem;
                break;

            case "archive" when ticked.Count > 0:
                var filed = await ArchiveAsync(project, broker, new ArchiveChoice(ticked), token).ConfigureAwait(false);

                // How many were between agents only is said where the person did not tick them.
                Did = filed.Value is { } chosen
                    ? ArchiveWords.Say(chosen with { AgentOnly = 0 }) + NotChanged(chosen.Unchanged)
                    : filed.Problem;
                break;

            case "unarchive" when ticked.Count > 0:
                Did = await BringBackAsync(broker, ticked, token).ConfigureAwait(false);
                break;
        }

        return LocalRedirect(Place.List(Project));
    }

    /// <summary>Brings conversations back, each with its own call, so one that fails is counted and the rest go on.</summary>
    private static async Task<string> BringBackAsync(BrokerClient broker, List<string> ids, CancellationToken token)
    {
        var done = 0;

        foreach (var id in ids)
        {
            var changed = await BrokerDirectory.ReadAsync(() => broker.UnarchiveAsync(id, token)).ConfigureAwait(false);

            done += changed.Value ? 1 : 0;
        }

        return $"{done} {(done == 1 ? "conversation" : "conversations")} brought back." + NotChanged(ids.Count - done);
    }

    private static string NotChanged(int count) => count <= 0 ? string.Empty
        : $" {count} could not be changed; they may have been destroyed since this page was drawn.";
}
