using Parley.Core;

namespace Parley.Setup;

/// <summary>
/// Retiring, reinstating and purging an agent, as every surface does it: what is said before, the name typed back,
/// the broker's operation, then this machine's inclusion of it in the project.
/// </summary>
/// <remarks>
/// <para>
/// <b>One implementation, because the terminal and the web console must do exactly the same thing.</b> They had
/// drifted: the terminal withdrew the agent and asked for the name, and the web console did neither, so the same click
/// left an agent startable on one surface and not the other. Each surface now keeps only its own way of asking; what
/// is asked, what is checked and what is done live here.
/// </para>
/// <para>
/// <b>The inclusion is taken out after the broker has answered, never before.</b> A refused or failed operation leaves
/// this machine's Agents registry exactly as it was, so somebody who sees "not registered" has changed nothing, and an
/// agent no node offered while its row stayed active would be reachable, unstartable and invisible.
/// </para>
/// <para>
/// <b>Everything here acts on one project, and never on a repository file</b> (SPEC.md §4.1.2). Retiring and purging are
/// facts in that project's store; the withdrawal that follows is one inclusion in this machine's registry. The agent's
/// other projects, its name and its checkout are left as they were.
/// </para>
/// </remarks>
public static class AgentWithdrawal
{
    /// <summary>What retiring does, said before it is chosen.</summary>
    public const string Retiring =
        "Retiring takes it off this project's roster and routes and keeps its record and its history. "
        + "Work it still holds stays open and is flagged as held by a retired agent, so you can close those "
        + "conversations or reinstate it.";

    /// <summary>Said before retiring or purging the project's coordinator, which either clears (SPEC.md §5.7).</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The sentence.</returns>
    public static string Coordinating(string agent) =>
        $"'{agent}' is this project's coordinator. Retiring or purging it leaves the project with none, so roadmap checks are "
        + "merged by hand until you name another. Reinstating it does not make it coordinator again.";

    /// <summary>What purging does, in SPEC.md §14's words for whose parts go, and that the files go with it.</summary>
    public const string Purging =
        "Purging deletes every conversation it took part in, including the halves belonging to "
        + "participants who did nothing wrong, and each one's folder of files, with anything copied into it by hand. "
        + "It cannot be undone.";

    /// <summary>What retiring and purging do on this machine, said before either is chosen.</summary>
    /// <remarks>
    /// Said as what is left as well as what goes, because a person reads "remove" as "remove from Parley", and the
    /// agent's other projects and its repository are exactly what a withdrawal must not reach.
    /// </remarks>
    public const string TheFiles =
        "For an agent on this machine, either then takes it out of this project in this machine's Agents registry, so "
        + "it is no longer started or reached here for this project; its other projects, its name and its repository "
        + "are left as they were. An agent on another machine stays in that machine's registry. Reinstating does not "
        + "add it back.";

    /// <summary>What is said when a seat is reached by some route that should not have offered it.</summary>
    public const string NotAnAgent = "That is a seat, not an agent. A person leaves a seat; they are not retired.";

    /// <summary>What is said after reinstating, because reinstating adds nothing back to this machine's registry and starts nothing.</summary>
    /// <remarks>One the broker retired because its folder was gone was never taken out of the registry (SPEC.md §14).</remarks>
    public const string Reinstated =
        "Nothing was added back to this machine's Agents registry: if retiring it took it out of this project there, add it to the "
        + "project again. Otherwise start it: work that was already waiting does not start it by itself. "
        + "If it is running for another project, wait a minute before you start it.";

    /// <summary>What is said when nothing was done.</summary>
    public const string Kept = "Kept.";

    /// <summary>What is said when the name typed back was not the agent's.</summary>
    public const string WrongName = "That is not this agent's name. Nothing changed.";

    /// <summary>What asking for the name says.</summary>
    public const string TypeTheName = "Type the agent's name to go ahead:";

    /// <summary>The acceptance a person gives to purge an agent that still owes work.</summary>
    public const string AcceptOwed = "I accept that, and want to purge it anyway";

    /// <summary>That the act reaches one project and no other.</summary>
    /// <param name="project">The project in view, or null when none is named.</param>
    /// <returns>One sentence.</returns>
    public static string ThisProjectOnly(string? project) =>
        project is { Length: > 0 }
            ? $"This happens in {project} only: if the same repository is an agent in other projects, it stays there."
            : "This happens in this project only: if the same repository is an agent in other projects, it stays there.";

    /// <summary>Why a typed name would not be accepted, or null when it would.</summary>
    /// <param name="agent">The agent's whole name.</param>
    /// <param name="typed">What was typed.</param>
    /// <returns>The reason, or null.</returns>
    /// <remarks>
    /// Ordinal and exact, as destroying a project is: trimming would accept a name with a space on the end, which is a
    /// different string from the one somebody was asked to reproduce, and ignoring case would accept an agent that does
    /// not exist.
    /// </remarks>
    public static string? TypedNameProblem(string agent, string? typed) =>
        string.Equals(typed, agent, StringComparison.Ordinal) ? null : WrongName;

    /// <summary>What the agent owes right now, as one line.</summary>
    /// <param name="owed">Every exchange it is waited on in.</param>
    /// <returns>"nothing right now", or how many and who waits.</returns>
    public static string Owing(IReadOnlyList<WaitingEdge> owed)
    {
        ArgumentNullException.ThrowIfNull(owed);

        return owed.Count == 0
            ? "nothing right now"
            : $"{owed.Count} open exchange(s): " + string.Join(", ", owed.Select(edge => $"{edge.Waiter.Value} is waiting"));
    }

    /// <summary>What purging an agent that still owes work does to whoever is waiting.</summary>
    /// <param name="agent">The agent's whole name.</param>
    /// <param name="owed">Every exchange it is waited on in; not empty.</param>
    /// <returns>The consequence, then what each choice does.</returns>
    /// <remarks>
    /// Retirement's outcome is the kinder one, those exchanges staying open for a person to close or for the agent to
    /// be reinstated, so somebody choosing the permanent one should be choosing between them knowingly.
    /// </remarks>
    public static string OwedConsequence(string agent, IReadOnlyList<WaitingEdge> owed)
    {
        ArgumentNullException.ThrowIfNull(owed);

        return $"{agent} owes a Result in {owed.Count} open exchange(s). "
            + string.Join(
                " ",
                owed.Select(edge => $"{edge.Waiter.Value} is waiting, and will find the exchange gone rather than still open."));
    }

    /// <summary>Retires, then takes it out of this project in this machine's Agents registry.</summary>
    /// <param name="broker">This project's broker.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="project">The project as the surface shows it, a window's name included.</param>
    /// <param name="registry">This machine's Agents registry, or null when it could not be found.</param>
    /// <param name="cancellationToken">Stops the call and the registry work.</param>
    /// <returns>What happened, as sentences.</returns>
    public static async Task<string> RetireAsync(
        IParleyBrokerClient broker,
        AgentName agent,
        string? project,
        string? registry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(broker);

        // Asked before the act, while the broker's seat is certainly there to say which project a window is, and while the
        // agent's row is there to say which repository it is.
        var (leaving, identity, workspace) = await BeforeAsync(broker, agent, project, cancellationToken).ConfigureAwait(false);
        var changed = await broker.RetireAsync(agent, cancellationToken).ConfigureAwait(false);

        var said = new List<string> { changed ? $"Retired '{agent.Value}'." : $"'{agent.Value}' was not registered." };

        if (changed)
        {
            await WithdrawAsync(agent, identity, workspace, leaving, registry, said, cancellationToken).ConfigureAwait(false);
        }

        return Sentences(said);
    }

    /// <summary>Purges, then takes it out of this project in this machine's Agents registry.</summary>
    /// <param name="broker">This project's broker.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="project">The project as the surface shows it, a window's name included.</param>
    /// <param name="registry">This machine's Agents registry, or null when it could not be found.</param>
    /// <param name="cancellationToken">Stops the call and the registry work.</param>
    /// <returns>What happened, the broker's toll per table included, as sentences.</returns>
    public static async Task<string> PurgeAsync(
        IParleyBrokerClient broker,
        AgentName agent,
        string? project,
        string? registry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(broker);

        var (leaving, identity, workspace) = await BeforeAsync(broker, agent, project, cancellationToken).ConfigureAwait(false);
        var outcome = await broker.PurgeAsync(agent, cancellationToken).ConfigureAwait(false);
        var gone = outcome.Verdict == PurgeVerdict.Gone;

        var said = new List<string> { gone ? $"Purged '{agent.Value}'." : $"'{agent.Value}' was not registered." };

        // The broker's own account, per table, rather than a summary of it. An agent that traded nothing leaves an
        // empty toll, which is a fact and not a failure.
        said.AddRange(outcome.Destroyed.Select(toll => $"{toll.Table}: {toll.Rows}"));

        if (gone)
        {
            await WithdrawAsync(agent, identity, workspace, leaving, registry, said, cancellationToken).ConfigureAwait(false);
        }

        return Sentences(said);
    }

    /// <summary>Reinstates. Writes no file back.</summary>
    /// <param name="broker">This project's broker.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <returns>What happened, as sentences.</returns>
    public static async Task<string> ReinstateAsync(
        IParleyBrokerClient broker, AgentName agent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(broker);

        var changed = await broker.ReinstateAsync(agent, cancellationToken).ConfigureAwait(false);

        return (changed ? $"Reinstated '{agent.Value}'. " : $"'{agent.Value}' was not retired. ") + Reinstated;
    }

    /// <summary>Joins what was said into sentences, each ending in a stop.</summary>
    /// <param name="said">The parts.</param>
    /// <returns>One line.</returns>
    public static string Sentences(IEnumerable<string> said)
    {
        ArgumentNullException.ThrowIfNull(said);

        return string.Join(
            ' ',
            said.Select(part => (part ?? string.Empty).ReplaceLineEndings(" ").Trim())
                .Where(part => part.Length > 0)
                .Select(part => part[^1] is '.' or '!' or '?' or ':' ? part : part + "."));
    }

    /// <summary>
    /// The project a withdrawal takes the agent out of, its own name even when a surface shows a window, and the identity
    /// the agent's row carries.
    /// </summary>
    /// <param name="broker">The project's broker.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="shown">What the surface calls the project.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>
    /// The project's name, or what was shown when its seat does not say; and the identity and folder the row carries, or
    /// none when there is no row.
    /// </returns>
    /// <remarks>
    /// <para>
    /// <b>A window onto a broker is no project's name</b> (<see cref="BrokerProject.ForWritingAsync"/>). The agent's
    /// inclusion is under the project's real name, which that broker's own seat says; taking out an inclusion under the
    /// window's name would find none, and the agent would stay in the project it was withdrawn from.
    /// </para>
    /// <para>
    /// <b>And the agent's identity and folder, from its row</b>, read before the act because a purge takes the row away.
    /// The registry's entry is found by them when they agree with it, rather than by a name another checkout may hold since
    /// a rename (review, pass 2 of round 13, PR #122).
    /// </para>
    /// <para>
    /// <b>A read that fails stops the withdrawal before it changes anything.</b> Going on by name would take whichever checkout
    /// has the name on this machine now out of the project, and a broker that is stopping refuses the read while it may
    /// still take the act (review, round 10, exchange #57).
    /// </para>
    /// </remarks>
    private static async Task<(string? Project, AgentIdentity Identity, string? Workspace)> BeforeAsync(
        IParleyBrokerClient broker, AgentName agent, string? shown, CancellationToken cancellationToken)
    {
        var rows = await broker.RegistryAsync(cancellationToken).ConfigureAwait(false);

        var project = await BrokerProject.ForWritingAsync(shown, () => Task.FromResult(rows.Select(row => row.Name.Value)))
            .ConfigureAwait(false);

        var row = rows.FirstOrDefault(each => each.Name == agent);

        return (project, row?.Identity ?? default, row?.Workspace);
    }

    /// <summary>Takes the agent out of the project in this machine's Agents registry, and lists what was done.</summary>
    private static async Task WithdrawAsync(
        AgentName agent,
        AgentIdentity identity,
        string? workspace,
        string? project,
        string? registry,
        List<string> said,
        CancellationToken cancellationToken)
    {
        try
        {
            var outcome = await Enrolment.WithdrawAsync(registry, project, agent, identity, workspace, cancellationToken).ConfigureAwait(false);

            said.AddRange(outcome.Notes);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Said rather than thrown, and after the operation rather than instead of it. The broker has already
            // changed; a surface that reported a failure here would leave somebody believing it had not happened.
            said.Add($"It could not be taken out of the project in this machine's Agents registry: {failure.Message}");
        }
    }
}
