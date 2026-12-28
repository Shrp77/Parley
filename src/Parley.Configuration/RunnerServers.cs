using System.Text.Json;
using Parley.Core;

namespace Parley.Configuration;

/// <summary>Whether an agent's own runner is told to start Parley's adapter, where it reads that from a file of its own.</summary>
/// <remarks>
/// Antigravity reads a repository's servers from <c>.agents/mcp_config.json</c> and not from <c>.mcp.json</c>. A checkout
/// whose <c>.mcp.json</c> is right and whose runner's file is not gives a session with no Parley tools, which collects
/// nothing and ends its turn as if there were nothing to do (SPEC.md §4.1.2, §11.6).
/// </remarks>
public static class RunnerServers
{
    /// <summary>The file an agent's runner reads its servers from, when that is not <c>.mcp.json</c>.</summary>
    /// <param name="command">The agent's launch command, or null for the usual one.</param>
    /// <param name="folder">Its checkout.</param>
    /// <returns>The file's path, or null when the runner reads <c>.mcp.json</c>.</returns>
    public static string? FileOf(string? command, string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);

        return AgentRunner.IsAntigravityCommand(command) ? Path.Combine(folder, AgentRunner.AntigravityMcpRelativePath) : null;
    }

    /// <summary>Why a runner's file starts no adapter, or null when it does.</summary>
    /// <param name="file">The path <see cref="FileOf"/> gave.</param>
    /// <param name="calledThere">What this machine calls the agent.</param>
    /// <returns>The reason, about that file.</returns>
    public static SetupProblem? Problem(string file, string? calledThere = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);

        SetupProblem Unusable(string why) =>
            SetupProblem.Create(SetupProblemKind.FileUnreadable, file, why, calledThere: calledThere);

        try
        {
            var (status, text) = LocalOpen.ReadText(file, json: true);

            if (status != LocalOpenStatus.Opened)
            {
                return status == LocalOpenStatus.Missing
                    ? SetupProblem.Create(SetupProblemKind.FileMissing, file, calledThere: calledThere)
                    : Unusable("it leads to another machine");
            }

            return NamesAServer(text!) ? null : Unusable("it has no parley server with a command");
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return CheckoutSetup.InUse(file)
                ? SetupProblem.Create(SetupProblemKind.FileHeld, file, calledThere: calledThere)
                : Unusable(unreadable.Message);
        }
    }

    private static bool NamesAServer(string text)
    {
        using var document = StrictJson.Document(text);

        return document.RootElement is { ValueKind: JsonValueKind.Object } root
            && root.TryGetProperty("mcpServers", out var servers)
            && servers.ValueKind == JsonValueKind.Object
            && servers.TryGetProperty(LaunchConfiguration.EntryKey, out var entry)
            && entry.ValueKind == JsonValueKind.Object
            && entry.TryGetProperty("command", out var command)
            && command.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(command.GetString());
    }
}
