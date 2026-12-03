using Parley.Client;
using Parley.Setup;

namespace Parley.Web;

/// <summary>Where this machine's catalogue of startable agents is, as the web console finds it.</summary>
/// <remarks>
/// One place, because enrolling writes a line into it and retiring or purging takes that line out again: two
/// resolutions that disagreed would enrol into one file and withdraw from another, and the agent would stay startable
/// by a peer's request after a person removed it.
/// </remarks>
internal static class WebCatalogue
{
    /// <summary>What is said where the registry is needed and this console has none.</summary>
    internal const string NoRoot =
        "This console follows no deployment root, so it has no Agents registry for this machine to read or write.";

    /// <summary>The catalogue's path.</summary>
    /// <param name="directory">The projects this console serves.</param>
    /// <returns>A path, which need not exist yet, or null when this console follows no deployment root.</returns>
    /// <remarks>
    /// <b>The deployment's root or nothing, never the working directory.</b> A bare file name resolves against wherever the
    /// console was started, which is somewhere nobody chose, and the node never reads a registry there: an enrolment or a
    /// withdrawal written into it would change nothing a node offers, while telling the person it had. A console built from
    /// a list of projects has no root, and is given no registry rather than a guess.
    /// </remarks>
    internal static string? Path(BrokerDirectory directory)
    {
        ArgumentNullException.ThrowIfNull(directory);

        var manifest = directory.ManifestPath;
        var resolved = ProjectResolution.NodeConfig(null, Environment.GetEnvironmentVariable, manifest);

        // Named by the person, or in the root itself, as `ProjectResolution.BesideTheManifest` puts it.
        return resolved.Source == ValueSource.Environment || manifest is { Length: > 0 } ? resolved.Value : null;
    }
}
