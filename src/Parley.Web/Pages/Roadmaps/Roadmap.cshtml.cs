using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Client;
using Parley.Client.Roadmaps;
using Parley.Core;

namespace Parley.Web.Pages.Roadmaps;

/// <summary>
/// One confirmed roadmap: its items in order, where each stands, and a way into each one's conversation (SPEC.md §5.7).
/// </summary>
/// <remarks>
/// <para>
/// <b>Where an item stands is read, never set.</b> The words come from <see cref="ItemWording"/> over
/// <see cref="ItemStates"/>, the derivation the terminal reads too, so the two surfaces cannot disagree about whether an
/// item is waiting on the person or done.
/// </para>
/// <para>
/// <b>Starting an item is a link, not an operation.</b> An item not yet started links to its conversation with the item's
/// text in the box and the agent it is for ticked. Nothing is sent by following it; sending is the person's act
/// on the conversation page, so the request is theirs and no endpoint here speaks for them.
/// </para>
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
public sealed class RoadmapModel(BrokerDirectory directory) : PageModel
{
    /// <summary>Which project.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Project { get; set; }

    /// <summary>Which roadmap.</summary>
    [BindProperty(SupportsGet = true)]
    public long Id { get; set; }

    /// <summary>The item to open, when the page was reached from that item's conversation; otherwise the next one opens.</summary>
    [BindProperty(SupportsGet = true)]
    public int? Item { get; set; }

    /// <summary>Whether an item's row starts open: the one asked for, or the next one when none was or it is not shown.</summary>
    /// <param name="state">The item.</param>
    /// <returns>Whether it is open when the page loads.</returns>
    /// <remarks>A link can name any number, and an item can be removed after a link to it was made.</remarks>
    public bool Opens(ItemState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        return Item is { } asked && Standing?.Items.Any(s => s.Item.Number == asked) == true
            ? state.Item.Number == asked
            : state.IsNext;
    }

    /// <summary>The roadmap, once read.</summary>
    public Roadmap? Roadmap { get; private set; }

    /// <summary>Where each of its items stands, once read.</summary>
    public RoadmapStanding? Standing { get; private set; }

    /// <summary>Why the roadmap could not be read, when it could not.</summary>
    public string? Problem { get; private set; }

    /// <summary>Every agent the roadmap names, once each.</summary>
    public IReadOnlyList<AgentName> Agents { get; private set; } = [];

    /// <summary>Reads the roadmap and where its items stand.</summary>
    /// <returns>The page, or a redirect when the project is not one this machine knows.</returns>
    public async Task<IActionResult> OnGetAsync()
    {
        var project = directory.Find(Project);

        if (project is null)
        {
            return RedirectToPage("/Index");
        }

        var broker = new BrokerClient(directory.ClientFor(project));
        var token = HttpContext.RequestAborted;

        var read = await BrokerDirectory.ReadAsync(async () =>
            await broker.RoadmapAsync(Id, token).ConfigureAwait(false)).ConfigureAwait(false);

        if (!read.Reachable)
        {
            Problem = read.Problem;

            return Page();
        }

        if (read.Value is not { } roadmap)
        {
            Problem = "There is no such roadmap in this project.";

            return Page();
        }

        // Without the wait-for graph an item reads "could not be read", which is said as that and never as not started.
        var waiting = await BrokerDirectory.ReadAsync(async () =>
            await broker.WaitingAsync(token).ConfigureAwait(false)).ConfigureAwait(false);

        Roadmap = roadmap;
        Standing = ItemStates.Of(roadmap, waiting.Value, PersonSeat.On(project.Name));
        Agents = [.. roadmap.Items.Where(i => !i.Removed).Select(i => i.IntendedAgent).OfType<AgentName>().Distinct()];
        // Every check the person sent, from the broker's record, each with how it stands (SPEC.md §5.7): a name proves nothing.
        var recorded = await BrokerDirectory.ReadAsync(async () =>
            await broker.RoadmapChecksAsync(roadmap.Id, token).ConfigureAwait(false)).ConfigureAwait(false);

        Recorded = recorded.Value ?? [];

        // Conversations named like a check that the broker never recorded, sent before checks were recorded or not by the
        // person, listed after and said as that, so none can take a recorded one's place.
        var held = Recorded.Select(check => check.ConversationId).ToHashSet(StringComparer.Ordinal);
        Checks = [.. (await ChecksAsync(broker, roadmap.Number, token).ConfigureAwait(false)).Where(check => !held.Contains(check.Id))];

        return Page();
    }

    /// <summary>Every check the person sent about this roadmap, newest first, as the broker records them.</summary>
    public IReadOnlyList<RoadmapCheck> Recorded { get; private set; } = [];

    /// <summary>Conversations named like a check of this roadmap that the broker has no record of, newest first.</summary>
    /// <remarks>Found by name, which is only how they are offered; a list that could not be read offers none.</remarks>
    public IReadOnlyList<ConversationSummary> Checks { get; private set; } = [];

    /// <summary>The most pages of conversations read looking for checks, so a long history cannot hold the page.</summary>
    private const int MostPages = 10;

    private static async Task<IReadOnlyList<ConversationSummary>> ChecksAsync(BrokerClient broker, int number, CancellationToken token)
    {
        var prefix = CheckModel.Prefix(number);
        var found = new List<ConversationSummary>();
        string? page = null;

        for (var read = 0; read < MostPages; read++)
        {
            var next = page;
            var listed = await BrokerDirectory.ReadAsync(async () =>
                await broker.ConversationsAsync(pageToken: next, includeArchived: true, cancellationToken: token).ConfigureAwait(false))
                .ConfigureAwait(false);

            if (listed.Value is not { } conversations)
            {
                break;
            }

            found.AddRange(conversations.Items.Where(c => c.Id.StartsWith(prefix, StringComparison.Ordinal)));
            page = conversations.NextPageToken;

            if (string.IsNullOrEmpty(page))
            {
                break;
            }
        }

        return [.. found.OrderByDescending(c => c.FirstActivityUtc)];
    }

    /// <summary>Where an item's conversation is, with its text and agents ready when it has not started.</summary>
    /// <param name="state">The item.</param>
    /// <param name="embedded">Whether the path is for showing the conversation inside this page, without the console's frame.</param>
    /// <returns>A path on this console.</returns>
    public string OpenPath(ItemState state, bool embedded = false)
    {
        ArgumentNullException.ThrowIfNull(state);

        var path = $"/Conversations/Detail?project={Uri.EscapeDataString(Project ?? string.Empty)}"
            + $"&id={Uri.EscapeDataString(state.Item.ConversationName)}";

        if (state.Item.Facts is not { ConversationExists: true })
        {
            // Only the item's own agent is ticked, never every agent the roadmap names (SPEC.md §5.7); one naming none
            // ticks nobody, and the person chooses from the room. The item's words are not in the link: roadmap text has
            // no bound, and a long item would make a link the server refuses. The conversation page reads them from the
            // item its reservation names.
            // An item that is the person's own ticks nobody, as one naming none does.
            path += state.Item.IntendedAgent is { } agent && !PersonSeat.Is(agent)
                ? $"&With={Uri.EscapeDataString(agent.Value)}"
                : string.Empty;
        }

        return embedded ? path + "&embed=1" : path;
    }
}
