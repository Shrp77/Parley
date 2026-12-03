using Parley.Client;
using Parley.Core;

namespace Parley.Web.Pages.Roadmaps;

/// <summary>
/// Archiving a roadmap, having first said what that does (SPEC.md §5.7).
/// </summary>
/// <remarks>
/// One act and no typed name, because Restore undoes it: archiving takes the roadmap out of the project's list and changes
/// nothing else, so its items' conversations and any work in them carry on.
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
public sealed class ArchiveModel(BrokerDirectory directory) : RoadmapActModel(directory)
{
    /// <inheritdoc/>
    protected override string? Unavailable(Roadmap roadmap) =>
        roadmap.Archived ? "That roadmap is already archived." : null;

    /// <inheritdoc/>
    protected override Task<RoadmapChange> ActAsync(BrokerClient broker, Roadmap roadmap) =>
        broker.ArchiveRoadmapAsync(roadmap.Id, Revision, HttpContext.RequestAborted);

    /// <inheritdoc/>
    protected override string Done(Roadmap roadmap) =>
        $"Archived '{roadmap.Title}'. It is under Archived roadmaps, where you can restore it.";
}
