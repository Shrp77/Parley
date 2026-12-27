using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Client;
using Parley.Client.Views;
using Parley.Core;

namespace Parley.Web.Pages;

/// <summary>The picture of what is being worked on now, drawn as a fragment for the panel every page can open (spec 041,
/// reworked by feature 042).</summary>
/// <remarks>
/// <para>
/// <b>Reading it changes nothing</b>: it reads each project's registry, its wait-for graph and the conversations its working
/// agents owe answers in, all operator reads, and takes no delivery, so opening the panel never marks anything as seen. The
/// collapsed panel asks for nothing; the console's script fetches this only while it is open.
/// </para>
/// <para>
/// <b>Read through <see cref="WorkReading"/></b>, which All Agents' Held-up work reads through too (feature 044), so the two
/// are drawn from the same facts and only drawn agents cost a read of their conversations.
/// </para>
/// <para>
/// A fragment with no layout, fetched by the console's own script and put in place. The filter's choices are sent back as
/// <c>project</c> and <c>agent</c>; the panel's script keeps them. Start, Stop and Restart are links to the console's own
/// question, so the picture posts nothing itself.
/// </para>
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
public sealed class GraphModel(BrokerDirectory directory) : PageModel
{
    /// <summary>The picture, once read.</summary>
    public WorkPicture Picture { get; private set; } = WorkNow.Build([], DateTimeOffset.Now);

    /// <summary>When the brokers answered.</summary>
    public DateTimeOffset AsOf { get; private set; }

    /// <summary>Whether the look at the projects that chose what to read left one out because it could not be read.</summary>
    public bool Unlisted { get; private set; }

    /// <summary>Whether something was not read: a project unreachable or read only in part, or one the list of projects left
    /// out. The one value the picture's and the list's empty sentences are decided from.</summary>
    public bool SomethingUnread => Picture.Problems.Count > 0 || Unlisted;

    /// <summary>Whether a project's agents could not be listed: its registry could not be read, or the list of projects left
    /// it out.</summary>
    /// <remarks>Narrower than <see cref="SomethingUnread"/>: a project whose registry was read but whose owed work was read
    /// only in part has listed every agent, so the filter's empty agent list is not hedged for it.</remarks>
    public bool AgentsUnlisted => Picture.Problems.Any(p => p.Unreachable) || Unlisted;

    /// <summary>The projects chosen in the filter.</summary>
    public IReadOnlyList<string> ChosenProjects { get; private set; } = [];

    /// <summary>The agents chosen in the filter.</summary>
    public IReadOnlyList<string> ChosenAgents { get; private set; } = [];

    /// <summary>Reads every project this console serves.</summary>
    /// <param name="project">The projects chosen in the filter; none is every project.</param>
    /// <param name="agent">The agents chosen in the filter; none is every agent.</param>
    /// <param name="narrow">Whether the panel is as narrow as a phone, so the picture is drawn in one column.</param>
    /// <param name="fold">The agents the person folded in the picture, by <see cref="WorkingAgent.Key"/>.</param>
    /// <returns>The fragment.</returns>
    public async Task<IActionResult> OnGetAsync(
        [FromQuery] string[]? project, [FromQuery] string[]? agent, [FromQuery] bool narrow = false, [FromQuery] string[]? fold = null)
    {
        var token = HttpContext.RequestAborted;
        var now = DateTimeOffset.UtcNow;
        var (inputs, unlisted) = await WorkReading.ReadAsync(directory, now, token).ConfigureAwait(false);

        // The projects the read itself looked at, so the filter's chips match what was read, never a second look. While the
        // list of projects left one out, a chosen project it does not name is kept, held to the name grammar: the person then
        // sees it chosen and empty, with the line saying a project could not be listed, rather than every project unfiltered.
        var served = inputs.Select(i => i.Project).ToHashSet(StringComparer.Ordinal);

        ChosenProjects =
        [
            .. (project ?? [])
                .Where(p => served.Contains(p) || (unlisted && ProjectName.TryCreate(p, out _)))
                .Distinct(StringComparer.Ordinal)
                .Take(200),
        ];
        // Held to the name grammar, so a chip never draws a character that could reorder or hide its text.
        ChosenAgents = [.. (agent ?? []).Where(a => AgentName.TryCreate(a, out _)).Distinct(StringComparer.Ordinal).Take(200)];
        Unlisted = unlisted;

        // Held to an agent's key, an identity and machine or a name, and bounded, as the filter's agents are: only a key that
        // could be drawn is looked up.
        var folded = (fold ?? []).Where(WorkNow.IsAgentKey).Distinct(StringComparer.Ordinal).Take(200).ToHashSet(StringComparer.Ordinal);

        // A project the list of projects left out could not be read at all, so whether an agent is stopped in it is not known (FR-025); taken
        // from the look that chose what to read, never asked again.
        Picture = WorkNow.Build(inputs, now, ChosenProjects, ChosenAgents, narrow, folded, unlisted);
        AsOf = DateTimeOffset.Now;

        return Page();
    }
}
