// The references to AgentRepository below are prose rather than links. It lives in Parley.Store,
// which this project may not reference -- the absence is the design, so the link cannot be made
// and the fact it named is still worth keeping.
// Deliberately not AgentSummary, and the two must never be merged.
//
// They differ by exactly what SPEC.md §10.1 withholds from an agent: the workspace directory, the
// resume handle, the adapter's configuration. AgentSummary is what a peer may see; this is
// what the person running the deployment may. Side by side in one project they look like
// duplication and are the opposite -- a single shape would mean one of the two surfaces returns
// more than its section allows, and which one would depend on who wrote the mapping.
namespace Parley.Core;

/// <summary>
/// A registered participant: its identity, how to reach it, and whether it is currently
/// attached.
/// </summary>
/// <param name="Name">The agent's stable logical name.</param>
/// <param name="Adapter">
/// The adapter that attaches this agent, identifying which integration the broker should use
/// to reach it.
/// </param>
/// <param name="Tier">The adapter's capability tier.</param>
/// <param name="Workspace">
/// The directory the agent operates in, or <see langword="null"/> for agents with no
/// filesystem scope such as a model-API responder.
/// </param>
/// <param name="SessionRef">
/// An adapter-specific handle for resuming a previous session, or <see langword="null"/> if
/// none exists. No adapter sends one today, so it is always null; the column is kept for one that
/// can resume (SPEC.md §14).
/// </param>
/// <param name="AdapterConfig">
/// Whatever the named adapter needs to invoke this agent — a model identifier, an endpoint, a
/// timeout, a notification channel — as a JSON document, or <see langword="null"/> if it needs
/// nothing. Opaque to the broker by design: it is stored and handed back at invocation, and
/// only the adapter interprets it. Credentials do not belong here: they are references in
/// the launch environment, and the store holds none (SPEC.md §12).
/// </param>
/// <param name="Connected">
/// When the agent last communicated, or <see langword="null"/> if it never has. Used to
/// bound the change summary injected on resume, so a returning agent is not reasoning about
/// code that moved while it was away.
/// </param>
/// <param name="Status">The agent's current registration and liveness state.</param>
/// <param name="Presence">
/// How reachable it is, read at the same moment as the rest of the row and never stored.
/// Defaulted rather than required because a record being written has no presence to state: the
/// value is an observation the read makes, and a caller constructing one to save it is not in a
/// position to observe anything. The default is
/// <see cref="AgentPresence.Stranded"/> for the same reason it is the enum's zero — knowing
/// nothing must not read as knowing the agent is up.
/// </param>
/// <param name="Owns">
/// One line saying what this agent owns, or <see langword="null"/> if its launch did not say.
/// Unlike the rest of this record it is written for peers to read: see
/// <see cref="OwnershipStatement"/>, and <c>AgentRepository.RefreshOwnershipAsync</c>
/// for why it is refreshed on every launch while the configuration around it is not.
/// </param>
/// <param name="OwnsAccepted">
/// What a person accepted as this agent's line, which is not what peers read until the agent
/// restarts. Null when nobody has accepted one. Held beside <paramref name="Owns"/> rather than
/// replacing it, because the two differing is the whole of what "pending" means here — see
/// <see cref="OwnsPending"/>. Defaulted for the reason <paramref name="Presence"/> is: a caller
/// constructing a record in order to save it is stating what the agent said about itself, and
/// what a person agreed to is somebody else's fact, written by a different operation.
/// </param>
/// <param name="OwnsSource">
/// How the accepted line was arrived at, or null when nobody has accepted one (SPEC.md §10.2 <c>registry()</c>).
/// Travels so a surface can show a line accepted automatically apart from one a person decided: the review's
/// whole worth is that a person can tell the two apart at a glance.
/// </param>
/// <param name="Turns">
/// What the agent's node has said about its turns (SPEC.md §11.6), or null where nobody has read it — which a surface
/// treats exactly as <see cref="TurnStanding.Unreported"/>. On the operator's registry only.
/// </param>
/// <param name="OpenOutside">
/// Running, and only as a process Parley did not start (SPEC.md §11.7), so no node can give it a turn. Observed by the
/// broker from the attachments it holds; on the operator's registry only.
/// </param>
/// <param name="Identity">
/// The repository's own identifier (SPEC.md §4.1.1), or the default where the agent presented none. A label the adapter
/// reports and never an authority: it lets an attach on the same machine rename the row it already holds, or
/// record the folder its repository was moved to.
/// </param>
/// <param name="Unsupervised">
/// Running as a process a node started and a node that is gone still owns (SPEC.md §11.1): it presented a launch token no
/// node now holds. True even when a process the current node started is attached beside it; otherwise
/// <paramref name="OpenOutside"/> is also true. Observed from the attachments the broker holds; on the operator's registry only.
/// </param>
/// <param name="HeldUtc">Since when nothing may start it in this project, or null when anything may (SPEC.md §14).</param>
/// <param name="HeldFor">Why nothing may, or null when anything may.</param>
/// <param name="Move">A person's move of its repository that stands in this project, or null (SPEC.md §14); on the operator's registry only.</param>
/// <remarks>
/// Credentials are deliberately not a field here, and should not become one. The broker
/// persists no credential reference or value for any agent (SPEC.md §12); a field on this
/// record would put one in the store.
/// </remarks>
public sealed record AgentRecord(
    AgentName Name,
    string Adapter,
    AgentTier Tier,
    string? Workspace,
    string? SessionRef,
    string? AdapterConfig,
    bool Connected,
    AgentStatus Status,
    string? Owns = null,
    AgentPresence Presence = AgentPresence.Stranded,
    string? OwnsAccepted = null,
    OwnershipSource? OwnsSource = null,
    TurnStanding? Turns = null,
    bool OpenOutside = false,
    AgentIdentity Identity = default,
    bool Unsupervised = false,
    DateTimeOffset? HeldUtc = null,
    HoldReason? HeldFor = null,
    AgentMove? Move = null)
{
    /// <summary>Gets whether nothing may start the agent in this project, whatever the reason (SPEC.md §14).</summary>
    /// <remarks>Derived from <see cref="HeldUtc"/>, which is the one fact; a flag beside it would be a second one to disagree.</remarks>
    public bool Held => HeldUtc is not null;

    /// <summary>Gets whether the person stopped it: it stays so until they start it (SPEC.md §14).</summary>
    public bool Stopped => HeldFor is HoldReason.Person;

    /// <summary>
    /// Gets whether its machine's node is joined and does not start it for this project, with no session of it attached, so that work here
    /// starts nothing (SPEC.md §14): it has left the project on its machine. False says nothing. On the operator's registry only.
    /// </summary>
    public bool NotStartedHere { get; init; }

    /// <summary>Gets how many messages to it here it has not collected, so a surface can say what waits for a stopped agent.</summary>
    public int MessagesWaiting { get; init; }

    /// <summary>Whether its process is in a turn with no session attached, so it can be stopped though it reads as not running.</summary>
    /// <remarks>
    /// It was started without Parley's tools (SPEC.md §11.6), its session has been refused or lost, or it has only just been
    /// started. Its node holds it either way, and a stop reaches it (§10.2).
    /// </remarks>
    public bool FinishingUnattached => Presence == AgentPresence.Startable && Turns is { RunningSince: not null };

    /// <summary>Whether this row is the facilitator's (SPEC.md principle 2.11).</summary>
    /// <remarks>
    /// Derived from the adapter rather than carried as a field, because storage ties that adapter to the reserved
    /// role in both directions — so there is one fact, and a flag beside it would be a second one to disagree.
    /// A surface shows such a row as Parley and offers nothing on it.
    /// </remarks>
    public bool Facilitator => string.Equals(Adapter, Facilitation.Adapter, StringComparison.Ordinal);

    /// <summary>Whether a person has accepted a line that peers do not read yet.</summary>
    /// <value><see langword="true"/> while the accepted line and the live one differ.</value>
    /// <remarks>
    /// <para>
    /// <b>A comparison of two facts rather than a flag anybody maintains.</b> <see cref="Owns"/> is
    /// filled from the launch environment when the agent attaches (SPEC.md §12.3) and no operation
    /// writes it; <see cref="OwnsAccepted"/> is what a person agreed to. They differ until the agent
    /// next starts, at which point they agree and this goes away on its own — so there is no third
    /// state and nothing to clear, which is the failure mode a flag has.
    /// </para>
    /// <para>
    /// A line accepted for an agent that never restarts is pending for ever, visibly. That is the
    /// intended behaviour: the alternative is a surface that stops mentioning a line peers have
    /// still never read.
    /// </para>
    /// </remarks>
    public bool OwnsPending =>
        OwnershipStatement.Read(OwnsAccepted) is { } accepted
        && !string.Equals(accepted, OwnershipStatement.Read(Owns), StringComparison.Ordinal);

    /// <summary>What this agent is for, from its name.</summary>
    public string Role => Name.Role;

    /// <summary>The machine reporting it, from its name.</summary>
    /// <remarks>
    /// Derived rather than stored on the record, so the two cannot disagree. They are separate
    /// columns in storage because a role query has to find every agent sharing a role without
    /// matching on a substring — <c>infra</c> is a prefix of <c>infrastructure</c> — but that is
    /// an indexing concern and not a second source of truth.
    /// </remarks>
    public string Machine => Name.Machine;
}
