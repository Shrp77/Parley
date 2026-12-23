using Parley.Core;

namespace Parley.Setup;

/// <summary>
/// One repository to enrol.
/// </summary>
/// <param name="Workspace">Absolute path to the repository.</param>
/// <param name="Agent">The name peers will address it by.</param>
/// <param name="Owns">What it owns and what it does not, or empty when nobody has said yet.</param>
/// <param name="Unattended">Whether a peer's question may start it with nobody watching.</param>
/// <remarks>
/// <para>
/// <b><paramref name="Owns"/> arrives empty and is meant to.</b> What a repository is responsible
/// for is asked of the agent itself. Nothing in this program composes a line, and an
/// empty value omits the key rather than leaving a placeholder that reads as a claim somebody
/// made.
/// </para>
/// <para>
/// <b><paramref name="Unattended"/> says a node may start that repository when a peer asks it
/// something</b>, which spends somebody's tokens with nobody watching. Withdrawing it later means
/// removing the catalogue entry, nothing else and nowhere else.
/// </para>
/// <para>
/// Enrolling *is* the consent, granted once at a door that names the count and says what being
/// startable costs. A workspace has one launch configuration and the catalogue is one per
/// machine, so a checkout catalogued once is startable in every project it answers in — which
/// <c>Enrolment</c> says out loud when an entry arrives beside one already there.
/// </para>
/// </remarks>
public sealed record EnrollmentEntry(
    string Workspace,
    string Agent,
    string? Owns,
    bool Unattended)
{
    /// <summary>
    /// Whether this repository is to be enrolled at all.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>False by default, and that is the whole of the field.</b> Scanning a directory finds
    /// every checkout under it, and most are usually not meant to be agents. Enrolling what was
    /// merely found would write a launch configuration, a line pointing to <c>.parley/peers.md</c> and the
    /// <c>.parley</c> files into repositories nobody considered.
    /// </para>
    /// <para>
    /// It cannot be inferred from <see cref="Owns"/> being filled in, which is the tempting
    /// shortcut: an empty <c>owns</c> is a legitimate state — SPEC.md §17 question 10 allows an
    /// agent with no line, listed with none, and askers fall back to its name — so a blank field
    /// would otherwise mean both "this is a peer whose boundary nobody has agreed" and "I never
    /// looked at this row".
    /// </para>
    /// </remarks>
    public bool Enroll { get; init; }

    /// <summary>
    /// What a person needs to know about this repository before ticking it, or empty.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>On the row because two surfaces show it.</b> The note — "worktree of another checkout",
    /// "already an agent", "has an .mcp.json" — is worked out once, so both pickers say the same thing.
    /// </para>
    /// <para>
    /// <b>A worktree is the one worth the trouble.</b> It is the *same repository* at another path,
    /// and a folder of worktrees looks exactly like a folder of checkouts to a scan — so enrolling
    /// one gives a second agent to one codebase, and because <c>.mcp.json</c> is a tracked file the
    /// two agents' launch configurations are the same path on two branches. Whichever branch is
    /// checked out decides which agent exists.
    /// </para>
    /// <para>
    /// Reported and not refused: a worktree per branch with an agent on each is a reasonable
    /// arrangement somebody may mean. What must not happen is it going unsaid, because the cost
    /// arrives later as a launch configuration that changes under a branch switch.
    /// </para>
    /// <para>
    /// Computed from the repository every time the directory is read, because a stored copy would
    /// be a fact about a checkout as it was.
    /// </para>
    /// </remarks>
    public string Note { get; init; } = string.Empty;

    /// <summary>
    /// The launch command to record in this machine's Agents registry (<c>claude</c>, <c>agy</c>, or custom), or
    /// <see langword="null"/> to preserve an existing command or default to <c>claude</c>.
    /// </summary>
    public string? Command { get; init; }
}

/// <summary>
/// What enrolling one repository would do, and the file contents it would write.
/// </summary>
/// <param name="Notes">One human-readable line per decision.</param>
/// <param name="LaunchConfiguration">New <c>.mcp.json</c> contents, or null when it is already correct.</param>
/// <param name="Instructions">New standing-instructions contents, or null when the file is left alone.</param>
/// <param name="AddsNodeEntry">Whether this repository would gain a <c>node.json</c> entry.</param>
/// <param name="Identity">
/// Which agent this repository is: the one it already declared, or the one this enrolment mints for it.
/// </param>
/// <param name="PeersFile">The contents of a new <c>.parley/peers.md</c>, or null when one is already there.</param>
/// <param name="FilesIgnore">The contents of a new <c>.parley/files/.gitignore</c>, or null when one is already there.</param>
/// <remarks>
/// <b><see cref="Identity"/> is reported rather than passed in, because the repository is where it lives.</b>
/// A checkout that already carries one keeps it — that is what makes a move or a rename cost
/// nothing — and only a checkout carrying none gets a new one. The caller needs it because the catalogue is
/// keyed by it, and deriving it a second time from the same file is how two readers come to disagree.
/// </remarks>
public sealed record RepositoryPlan(
    IReadOnlyList<string> Notes,
    string? LaunchConfiguration,
    string? Instructions,
    bool AddsNodeEntry,
    AgentIdentity Identity = default,
    string? PeersFile = null,
    string? FilesIgnore = null)
{
    /// <summary>
    /// New contents of the runner's own MCP configuration (<c>.agents/mcp_config.json</c> for Antigravity), or null
    /// when the runner reads none of its own or it is already correct.
    /// </summary>
    public string? ClientMcpConfiguration { get; init; }
}
