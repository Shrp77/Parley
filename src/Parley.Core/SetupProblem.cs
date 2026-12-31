namespace Parley.Core;

/// <summary>Why an agent's checkout gives its Parley tools no name, so it can collect nothing (SPEC.md §4.1.2, §11.6).</summary>
/// <remarks>
/// Each is a case in which the agent's own adapter starts with no name, refuses to start, or is never started, and no other.
/// The three about a file that is missing, unreadable or held may be about the file the agent's own runner reads its servers
/// from (<c>.agents/mcp_config.json</c>) in place of <c>.mcp.json</c>; the path says which.
/// </remarks>
public enum SetupProblemKind
{
    /// <summary>The <c>.mcp.json</c> is from before the Agents registry.</summary>
    OldFormat,

    /// <summary>The checkout has no <c>.mcp.json</c>.</summary>
    FileMissing,

    /// <summary>The <c>.mcp.json</c> cannot be read.</summary>
    FileUnreadable,

    /// <summary>The <c>parley</c> entry sets a variable Parley does not accept there.</summary>
    RefusedSetting,

    /// <summary>The <c>parley</c> entry sets one variable more than once, in different case.</summary>
    SettingTwice,

    /// <summary>The <c>.mcp.json</c> does not say which agent it is.</summary>
    NoIdentity,

    /// <summary>This machine's Agents registry cannot be read.</summary>
    RegistryUnreadable,

    /// <summary>The <c>.mcp.json</c> names an agent this machine does not have.</summary>
    NotEnrolled,

    /// <summary>The <c>.mcp.json</c> names an agent this machine has in another folder.</summary>
    OtherFolder,

    /// <summary>The checkout's folder is not there.</summary>
    FolderMissing,

    /// <summary>Another program has the <c>.mcp.json</c>, or the registry, open so that it cannot be read: nothing in it is known to be wrong.</summary>
    FileHeld,

    /// <summary>The checkout's folder cannot be opened from this machine, or leads to another: not known to be gone.</summary>
    FolderUnreadable,

    /// <summary>The settings the person keeps for the agent's runner, one file for the machine, cannot be read, so the runner would drop them all.</summary>
    RunnerSettingsUnreadable,
}

/// <summary>What is wrong with an agent's setup on its machine, as its node read it (SPEC.md §11.6).</summary>
/// <remarks>
/// <para>
/// <b>Made only by <see cref="Create"/></b>, as <see cref="RunnerProblem"/> is and for its reason: a path and a file's words
/// are somebody else's text, so the node, the broker and the client each bound and neutralise them.
/// </para>
/// <para>Operator-only: it never reaches an agent (§10.1).</para>
/// </remarks>
public sealed record SetupProblem
{
    /// <summary>The most characters of the path kept.</summary>
    public const int LongestPath = 400;

    /// <summary>The most characters of the detail kept.</summary>
    public const int LongestDetail = 200;

    private SetupProblem(SetupProblemKind kind, string path, string detail, DateTimeOffset? since, string calledThere)
    {
        Kind = kind;
        Path = path;
        Detail = detail;
        Since = since;
        CalledThere = calledThere;
    }

    /// <summary>Gets which reason it is.</summary>
    public SetupProblemKind Kind { get; }

    /// <summary>Gets the file or folder that is wrong.</summary>
    public string Path { get; }

    /// <summary>Gets the setting's name, when it is a plain one, or the reader's complaint, on one line; empty when there is nothing to add.</summary>
    public string Detail { get; }

    /// <summary>Gets when the broker first heard of it, or null before a broker has.</summary>
    public DateTimeOffset? Since { get; init; }

    /// <summary>Gets the name the agent's own machine has for it now, the role alone; empty when the node could not say.</summary>
    /// <remarks>A broker holds an agent renamed there under its older name until it attaches (SPEC.md §4.1.1), and only this one works in a command.</remarks>
    public string CalledThere { get; }

    /// <summary>Makes a problem, holding each part to its rules.</summary>
    /// <param name="kind">Which reason.</param>
    /// <param name="path">The file or folder that is wrong.</param>
    /// <param name="detail">What else there is to say, as given.</param>
    /// <param name="since">When the broker first heard of it, if it has.</param>
    /// <param name="calledThere">The role its own machine has for it now; dropped when it is not one, since a command is made of it.</param>
    /// <returns>The problem.</returns>
    public static SetupProblem Create(
        SetupProblemKind kind, string? path, string? detail = null, DateTimeOffset? since = null, string? calledThere = null) =>
        new(
            kind,
            BackgroundTaskText.Bounded(path, LongestPath).Text,
            kind is SetupProblemKind.RefusedSetting or SetupProblemKind.SettingTwice && !IsAName(detail)
                ? string.Empty
                : BackgroundTaskText.Bounded(detail, LongestDetail).Text,
            since,
            AgentName.TryJoin(calledThere, "machine", out var name) ? name.Role : string.Empty);

    // The name is whatever the file's writer typed, and a screen says it in Parley's own sentence: one that is not a plain
    // variable's name could be an instruction to the person, so it is not said.
    private static bool IsAName(string? detail) =>
        detail is { Length: > 0 and <= 64 } && detail.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
}
