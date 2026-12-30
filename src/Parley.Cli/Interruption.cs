namespace Parley.Cli;

/// <summary>Tells what a Ctrl+C ended from what failed.</summary>
/// <remarks>
/// A Ctrl+C, or a stop of the whole group as <c>systemctl stop</c> sends, reaches every program at once: SSH, which Parley started, may be gone
/// before Parley has heard of it. What ended then is not a failure, and its reason would be a false one.
/// </remarks>
internal static class Interruption
{
    /// <summary>How long after such an end the signal has to arrive here.</summary>
    public static readonly TimeSpan Late = TimeSpan.FromSeconds(1);

    /// <summary>Waits for the signal, and no longer than it takes.</summary>
    /// <param name="within">How long it has.</param>
    /// <param name="stopping">Set by the signal.</param>
    /// <returns>Whether it came.</returns>
    public static async Task<bool> ArrivesAsync(TimeSpan within, CancellationToken stopping)
    {
        try
        {
            await Task.Delay(within, stopping).ConfigureAwait(false);

            return false;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
    }
}
