using Microsoft.AspNetCore.Mvc;
using Parley.Client;
using Parley.Core;

namespace Parley.Web.Pages.Roadmaps;

/// <summary>
/// Deleting an archived roadmap for good, behind its title typed (SPEC.md §5.7).
/// </summary>
/// <remarks>
/// <para>
/// <b>Only an archived roadmap</b>, so a delete always follows a step that could be undone, and the page says what goes and
/// what stays before the title is asked for: the roadmap and its items go, every conversation stays.
/// </para>
/// <para>
/// <b>A check whose merge was not sent is named</b>, because deleting the roadmap ends the broker's record of it and the
/// merge is then never sent. The answers stay in the check's conversation.
/// </para>
/// <para>
/// <b>Ordinal and whole</b>, as every typed name on this console is, and the broker compares it again.
/// </para>
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
public sealed class DeleteModel(BrokerDirectory directory) : RoadmapActModel(directory)
{
    /// <summary>The roadmap's title typed back.</summary>
    [BindProperty, FromForm]
    public string? Typed { get; set; }

    /// <summary>The checks of this roadmap whose merge is on and has not been sent.</summary>
    public IReadOnlyList<RoadmapCheck> Unmerged { get; private set; } = [];

    /// <inheritdoc/>
    protected override string? Unavailable(Roadmap roadmap) =>
        roadmap.Archived ? null : "Only an archived roadmap can be deleted. Archive it first.";

    /// <inheritdoc/>
    protected override async Task AlsoReadAsync(BrokerClient broker, Roadmap roadmap)
    {
        ArgumentNullException.ThrowIfNull(broker);
        ArgumentNullException.ThrowIfNull(roadmap);

        Unmerged = [.. (await broker.RoadmapChecksAsync(roadmap.Id, HttpContext.RequestAborted).ConfigureAwait(false))
            .Where(c => c.Merge && c.MergedExchange is null)];
    }

    /// <inheritdoc/>
    protected override Task<RoadmapChange> ActAsync(BrokerClient broker, Roadmap roadmap)
    {
        ArgumentNullException.ThrowIfNull(broker);
        ArgumentNullException.ThrowIfNull(roadmap);

        if (Typed is null || !string.Equals(Typed, roadmap.Title, StringComparison.Ordinal))
        {
            return Task.FromResult(new RoadmapChange(false, "The title typed is not the roadmap's title, so nothing was deleted."));
        }

        return broker.DeleteRoadmapAsync(roadmap.Id, Revision, Typed, HttpContext.RequestAborted);
    }

    /// <inheritdoc/>
    protected override string Done(Roadmap roadmap) =>
        $"Deleted '{roadmap.Title}'. Its conversations are still there.";
}
