using Parley.Configuration;

namespace Parley.Cli;

/// <summary>Whether a checkout's last commit would undo its setup (feature 065, SPEC.md §4.1.2).</summary>
/// <remarks>
/// The move to the Agents registry changes <c>.mcp.json</c> and leaves the commit to the person. Until they make it, any
/// checkout or reset brings the old file back, and the agent stops.
/// </remarks>
internal static class UncommittedMove
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    /// <summary>Looks at one folder.</summary>
    /// <param name="folder">The checkout.</param>
    /// <param name="cancellationToken">Cancels the look.</param>
    /// <returns>True when its file is right and the one last committed is from before the registry; false whenever that is not known.</returns>
    public static async Task<bool> InAsync(string folder, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Patience);

        try
        {
            // Off the caller's thread: a start waits for this call to return.
            return await Task.Run(
                () => LaunchConfiguration.TryRead(folder, out var now, out _)
                    && now is { IsOld: false, Identity.Known: true }
                    && LaunchConfiguration.NamesProjects(CommittedFile.Read(folder, LaunchConfiguration.FileName, timeout.Token)),
                timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
