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
    /// <returns>
    /// <see cref="RunnerKind.Antigravity"/> for <c>agy</c>, <c>agy.exe</c> or <c>agy.cmd</c>, in any case and in any folder;
    /// otherwise <see cref="RunnerKind.Claude"/>.
    /// </returns>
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

        return AntigravityExecutables.Contains(name, StringComparer.OrdinalIgnoreCase)
            ? RunnerKind.Antigravity
            : RunnerKind.Claude;
    }

    private static readonly string[] AntigravityExecutables = ["agy", "agy.exe", "agy.cmd"];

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

    /// <summary>Whether a command's arguments give a flag, either as <c>--flag value</c> or as <c>--flag=value</c>.</summary>
    /// <param name="arguments">The arguments, already split.</param>
    /// <param name="flag">The flag, dashes included.</param>
    /// <returns><see langword="true"/> when it is there in either form.</returns>
    public static bool Names(IReadOnlyList<string> arguments, string flag)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        return arguments.Any(argument =>
            string.Equals(argument, flag, StringComparison.Ordinal)
            || argument.StartsWith(flag + "=", StringComparison.Ordinal));
    }

    /// <summary>Why a launch command could never give its agent a turn, asked before it is recorded.</summary>
    /// <param name="template">The command line.</param>
    /// <returns>Null when it can be started, or a sentence saying what to change.</returns>
    public static string? CommandRefusal(string? template) =>
        IsAntigravityCommand(template) ? AntigravityRefusal([.. Split(template!).Skip(1)]) : null;

    /// <summary>Why Antigravity could not take turns with these arguments.</summary>
    /// <param name="arguments">The operator's own arguments, already split.</param>
    /// <returns>Null when it can, or a sentence saying what to change.</returns>
    /// <remarks>
    /// Its streaming session reads its prompts only from standard input, so <c>-p</c> has no place in it, and it speaks
    /// stream-json input only with stream-json output (antigravity.google/docs/cli/headless). A command that names its own
    /// <c>--input-format</c> is taken at its word.
    /// </remarks>
    public static string? AntigravityRefusal(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        if (Names(arguments, "--input-format"))
        {
            return null;
        }

        if (Names(arguments, "-p"))
        {
            return "an Antigravity command must leave out -p: a resident session reads its turns from standard input, and "
                + "-p gives it one prompt instead.";
        }

        for (var at = 0; at < arguments.Count; at++)
        {
            var value = arguments[at].StartsWith("--output-format=", StringComparison.Ordinal)
                ? arguments[at]["--output-format=".Length..]
                : string.Equals(arguments[at], "--output-format", StringComparison.Ordinal)
                    ? arguments.ElementAtOrDefault(at + 1) ?? ""
                    : null;

            if (value is not null && !string.Equals(value, "stream-json", StringComparison.Ordinal))
            {
                return "an Antigravity command must leave out --output-format or give it stream-json: a resident session "
                    + "reads its turns as stream-json, which Antigravity speaks only with stream-json output.";
            }
        }

        return null;
    }

    /// <summary>The Antigravity flag that gives settings to one session and saves nothing.</summary>
    public const string SessionSettingsFlag = "--settings";

    /// <summary>The Antigravity rule that allows the tools of the one server enrolment writes, and no other.</summary>
    public const string ParleyToolsRule = $"mcp({LaunchConfiguration.EntryKey}/*)";

    /// <summary>Whether the node adds <see cref="ParleyToolsRule"/> to an Antigravity command.</summary>
    /// <param name="arguments">What follows the executable.</param>
    /// <returns>False when the command has settings of its own, or names its own <c>--input-format</c> and is taken at its word.</returns>
    public static bool TakesSessionSettings(IReadOnlyList<string> arguments) =>
        !Names(arguments, SessionSettingsFlag) && !Names(arguments, "--input-format");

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
