using Parley.Configuration;
using Parley.Core;

namespace Parley.Setup;

/// <summary>
/// The projects the repository a command is run in is included in on this machine, read from this machine's Agents
/// registry by the identity the repository declares.
/// </summary>
/// <remarks>
/// <para>
/// <b>A command's project comes from its context</b>, and the repository somebody is standing in is part of it. The
/// repository says only which agent it is (SPEC.md §4.1.2); which projects that agent is in is this machine's to say, so
/// the registry is asked and the repository's file is read for nothing but the identity.
/// </para>
/// <para>
/// <b>The repository is found by its <c>.git</c>, and only its own <c>.mcp.json</c> is read.</b> Walking upward to the
/// first launch configuration anywhere would let one in a home directory, or in a checkout the repository happens to sit
/// inside, choose a project for a folder that is not a Parley repository at all. Outside any repository nothing is read.
/// </para>
/// <para>
/// <b>A copy names nothing.</b> When the registry holds the identity at another folder, this checkout is not the agent
/// enrolled here, and taking that agent's projects would let a copied file choose a project. A launch configuration or a
/// registry that cannot be read names nothing too: a broken file must not stop every command from running.
/// </para>
/// </remarks>
public static class RepositoryProjects
{
    /// <summary>Reads the projects this machine includes the repository containing a directory in.</summary>
    /// <param name="workingDirectory">Where the command is being run, or null.</param>
    /// <param name="registryPath">This machine's Agents registry, or null when none is known.</param>
    /// <returns>The project names, in order; empty when there are none.</returns>
    public static IReadOnlyList<string> Read(string? workingDirectory, string? registryPath)
    {
        if (string.IsNullOrWhiteSpace(workingDirectory) || string.IsNullOrWhiteSpace(registryPath))
        {
            return [];
        }

        DirectoryInfo? directory;

        try
        {
            directory = new DirectoryInfo(workingDirectory);
        }
        catch (Exception invalid) when (invalid is ArgumentException or PathTooLongException or NotSupportedException
                                            or System.Security.SecurityException)
        {
            return [];
        }

        // Each step opened as itself (LocalOpen), so a link to a share along the way is never looked up (lens 2 run 126).
        while (directory is not null && LocalOpen.Entry(Path.Combine(directory.FullName, ".git")) != LocalOpenStatus.Opened)
        {
            directory = directory.Parent;
        }

        if (directory is null
            || !LaunchConfiguration.TryRead(directory.FullName, out var declared, out _)
            || !declared.Identity.Known
            || !NodeCatalogue.TryReadFrom(registryPath, out var registry, out _))
        {
            return [];
        }

        if (!WorkspacePath.SameRepository(registry.WorkspaceFor(declared.Identity), directory.FullName))
        {
            return [];
        }

        return [.. registry.ProjectsOf(declared.Identity).Keys.Order(StringComparer.Ordinal)];
    }
}
