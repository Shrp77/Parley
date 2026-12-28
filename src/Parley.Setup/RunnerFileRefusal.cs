using System.Text.Json;
using Parley.Configuration;

namespace Parley.Setup;

/// <summary>Marks a refusal as being about the runner's own server file, so whoever reports it names that file.</summary>
/// <remarks>
/// An enrolment reads two files of servers in one act, and both are refused with the same exceptions. Unmarked, a fault in
/// <c>.agents/mcp_config.json</c> was reported as one in <c>.mcp.json</c>, and the person was sent to mend a file with
/// nothing wrong in it.
/// </remarks>
internal static class RunnerFileRefusal
{
    private const string Key = "parley.runner-file-refused";

    /// <summary>The runner's file, as a person reads it in a note.</summary>
    public static string Label { get; } = AgentRunner.AntigravityMcpRelativePath.Replace('\\', '/');

    /// <summary>Whether a refusal is about the runner's own file rather than <c>.mcp.json</c>.</summary>
    /// <param name="refused">What was thrown.</param>
    /// <returns>True when it came from work marked here.</returns>
    public static bool Is(Exception refused)
    {
        ArgumentNullException.ThrowIfNull(refused);

        return refused.Data.Contains(Key);
    }

    /// <summary>Does work on the runner's file, marking what it refuses.</summary>
    /// <typeparam name="T">What the work gives.</typeparam>
    /// <param name="work">The work.</param>
    /// <returns>What it gave.</returns>
    /// <exception cref="InvalidDataException">The work refused the file; the message names it.</exception>
    public static T Mark<T>(Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);

        try
        {
            return work();
        }
        catch (Exception refused) when (refused is JsonException or InvalidDataException)
        {
            throw Named(refused);
        }
    }

    /// <summary>As <see cref="Mark{T}(Func{T})"/>, for work that waits.</summary>
    /// <typeparam name="T">What the work gives.</typeparam>
    /// <param name="work">The work.</param>
    /// <returns>What it gave.</returns>
    /// <exception cref="InvalidDataException">The work refused the file; the message names it.</exception>
    public static async Task<T> MarkAsync<T>(Func<Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(work);

        try
        {
            return await work().ConfigureAwait(false);
        }
        catch (Exception refused) when (refused is JsonException or InvalidDataException)
        {
            throw Named(refused);
        }
    }

    private static InvalidDataException Named(Exception refused)
    {
        var folder = Path.GetDirectoryName(AgentRunner.AntigravityMcpRelativePath)!;
        var message = refused.Message.Contains(folder, StringComparison.Ordinal) ? refused.Message : $"{Label}: {refused.Message}";

        return new InvalidDataException(message, refused) { Data = { [Key] = true } };
    }
}
