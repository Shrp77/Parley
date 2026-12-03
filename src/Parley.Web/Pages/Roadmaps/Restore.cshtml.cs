using Parley.Client;
using Parley.Core;

namespace Parley.Web.Pages.Roadmaps;

/// <summary>
/// Restoring an archived roadmap to the project's list, having first said what that does (SPEC.md §5.7).
/// </summary>
/// <param name="directory">The projects and their brokers.</param>
public sealed class RestoreModel(BrokerDirectory directory) : RoadmapActModel(directory)
{
    /// <inheritdoc/>
    protected override string? Unavailable(Roadmap roadmap) =>
        roadmap.Archived ? null : "That roadmap is not archived; it is already in the list of roadmaps.";

    /// <inheritdoc/>
    protected override Task<RoadmapChange> ActAsync(BrokerClient broker, Roadmap roadmap) =>
        broker.RestoreRoadmapAsync(roadmap.Id, HttpContext.RequestAborted);

    /// <inheritdoc/>
    protected override string Done(Roadmap roadmap) => $"Restored '{roadmap.Title}' to the list of roadmaps.";
}
