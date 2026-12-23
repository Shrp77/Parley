using System.Text;

namespace Parley.Configuration;

/// <summary>
/// Which resident agent CLI a launch command runs, so Parley speaks that runner's flags, stream protocol, and
/// client configuration conventions.
/// </summary>
/// <remarks>
/// Keeping the enumeration in Configuration lets both <c>Parley.Headless</c> (which spawns the process) and
/// <c>Parley.Setup</c> (which writes enrolment files) agree on which command belongs to which runner without
/// duplicating detection logic.
/// </remarks>
public enum RunnerKind
{
    /// <summary>Claude Code CLI (<c>claude</c>).</summary>
    Claude,

    /// <summary>Google Antigravity CLI (<c>agy</c>).</summary>
    Antigravity,
}

/// <summary>
/// Shared identification and command splitting for supported agent runners (<c>claude</c> and <c>agy</c>).
/// </summary>
public static class AgentRunner
{
    /// <summary>The relative path under a repository where Antigravity reads workspace-scoped MCP servers.</summary>
    public static string AntigravityMcpRelativePath { get; } = Path.Combine(".agents", "mcp_config.json");

    /// <summary>Identifies which runner an executable name or path starts.</summary>
    /// <param name="fileName">The executable name or path.</param>
    /// <returns><see cref="RunnerKind.Antigravity"/> for <c>agy</c>; otherwise <see cref="RunnerKind.Claude"/>.</returns>
    public static RunnerKind DetectKind(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return RunnerKind.Claude;
        }

        // Both separators on every platform: Path only splits on '\' on Windows, so a Windows path read on Linux or
        // macOS would keep its folders in the name and never be agy.
        var trimmed = fileName.Trim();
        var name = trimmed[(trimmed.LastIndexOfAny(['/', '\\']) + 1)..];
        var stem = Path.GetFileNameWithoutExtension(name);

        return string.Equals(stem, "agy", StringComparison.OrdinalIgnoreCase)
            ? RunnerKind.Antigravity
            : RunnerKind.Claude;
    }

    /// <summary>Identifies which runner a full command template starts.</summary>
    /// <param name="template">The command template from the registry.</param>
    /// <returns>The detected <see cref="RunnerKind"/>.</returns>
    public static RunnerKind FromCommand(string? template)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            return RunnerKind.Claude;
        }

        var parts = Split(template);

        return parts.Count > 0 ? DetectKind(parts[0]) : RunnerKind.Claude;
    }

    /// <summary>Whether a command template starts the Antigravity CLI rather than Claude Code.</summary>
    /// <param name="template">The command line from the registry.</param>
    /// <returns><see langword="true"/> when the executable is <c>agy</c>.</returns>
    public static bool IsAntigravityCommand(string? template) =>
        FromCommand(template) == RunnerKind.Antigravity;

    /// <summary>Whether an OS process name belongs to a supported agent runner (<c>claude</c> or <c>agy</c>).</summary>
    /// <param name="processName">The running process name without extension.</param>
    /// <returns><see langword="true"/> when the process is a known agent runner.</returns>
    public static bool IsAgentProcessName(string? processName) =>
        string.Equals(processName, "claude", StringComparison.OrdinalIgnoreCase)
        || string.Equals(processName, "agy", StringComparison.OrdinalIgnoreCase);

    /// <summary>Splits a command line on whitespace, keeping double-quoted runs together.</summary>
    /// <param name="template">The command line.</param>
    /// <returns>Its parts, with the quotes removed.</returns>
    public static List<string> Split(string template)
    {
        ArgumentNullException.ThrowIfNull(template);

        var parts = new List<string>();
        var current = new StringBuilder();
        var quoted = false;

        foreach (var c in template)
        {
            if (c == '"')
            {
                quoted = !quoted;
                continue;
            }

            if (!quoted && char.IsWhiteSpace(c))
            {
                if (current.Length > 0)
                {
                    parts.Add(current.ToString());
                    current.Clear();
                }

                continue;
            }

            current.Append(c);
        }

        if (current.Length > 0)
        {
            parts.Add(current.ToString());
        }

        return parts;
    }
}
