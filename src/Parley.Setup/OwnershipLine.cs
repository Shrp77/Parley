using System.Text.Json.Nodes;
using Parley.Configuration;
using Parley.Core;

namespace Parley.Setup;

/// <summary>
/// Writing an accepted ownership line into this machine's Agents registry, as the agent's inclusion in one project
/// (SPEC.md §4.1.2, FR-018).
/// </summary>
/// <remarks>
/// <para>
/// <b>This is the only thing that makes an accepted line reach anybody.</b> The broker's <c>owns</c> is filled from the
/// attach (SPEC.md §12.3), which carries the line this machine's registry holds for that inclusion, and no operation
/// writes it. So an accepted line (by Auto Accept or by a person) is a record and nothing else until it is in the
/// registry; there, the agent's adapter sees it at its next look and attaches that one project again carrying it, within
/// a minute and with no restart.
/// </para>
/// <para>
/// <b>Never a repository file.</b> A line is what one machine decided an agent does there, and a repository's files are
/// shared by every machine and published with its source (FR-002). The file a surface writes is this machine's registry
/// and nothing else.
/// </para>
/// <para>
/// <b>No inclusion, no line, and no inclusion made.</b> An agent that is not in the project on this machine has nowhere
/// here for the line to live, and writing one would include it by the back door, undoing a withdrawal (User Story 3,
/// scenario 4). The person is told the line was not applied here.
/// </para>
/// <para>
/// <b>Another machine's agent is refused, so its line stays pending</b> until a surface on that machine accepts it:
/// that machine's registry is a file there, which this machine cannot write (FR-005, plan decision 7).
/// </para>
/// </remarks>
public static class OwnershipLine
{
    /// <summary>Writes a person's line again once the broker has recorded it.</summary>
    /// <param name="registry">This machine's Agents registry.</param>
    /// <param name="project">The project the inclusion is in, as this machine names it.</param>
    /// <param name="agent">The agent the line is for.</param>
    /// <param name="identity">The identity the agent's broker row carries, or the default when it carries none.</param>
    /// <param name="workspace">The folder the agent's broker row carries, or null.</param>
    /// <param name="statement">The line the broker just recorded as the person's.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <returns>Null when it was written, or why it was not.</returns>
    /// <remarks>
    /// A surface writes the registry, then records. The serve pass can write the agent's own words over the registry in
    /// between and accept them automatically; the person's record then replaces that record, and the next attach would
    /// have carried the words the person overruled (review, lens 1 run 79). Written again after the record, the registry
    /// holds the person's line; a pass that writes after this finds the question settled, fails its accept, and puts the
    /// accepted line back itself.
    /// </remarks>
    public static Task<string?> AfterRecordedAsync(
        string? registry,
        string? project,
        AgentName agent,
        AgentIdentity identity,
        string? workspace,
        string statement,
        CancellationToken cancellationToken = default) =>
        WriteAsync(registry, project, agent, identity, workspace, statement, cancellationToken);

    /// <summary>Records the line in this machine's Agents registry, in the agent's inclusion in one project.</summary>
    /// <param name="registry">This machine's Agents registry.</param>
    /// <param name="project">The project the inclusion is in, as this machine names it.</param>
    /// <param name="agent">The agent the line is for, which must be this machine's.</param>
    /// <param name="identity">The identity the agent's broker row carries, or the default when it carries none.</param>
    /// <param name="workspace">The folder the agent's broker row carries, or null.</param>
    /// <param name="statement">The line, or null to take it out again.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <returns>Null when it was written, or why it was not.</returns>
    /// <remarks>
    /// <para>
    /// Returns rather than throws because every caller puts the reason in front of a person, and a refusal here is an
    /// ordinary answer: an agent on another machine, an agent not in that project here, a registry somebody else is
    /// holding.
    /// </para>
    /// <para>
    /// <b>The row's identity and folder, never the name alone</b>, find the entry, by the rule a withdrawal uses
    /// (<c>AgentsRegistry.ForRow</c>): two agents whose names were swapped here before either attached again would
    /// otherwise have each other's lines (review, round 20, PR #122).
    /// </para>
    /// </remarks>
    public static Task<string?> WriteAsync(
        string? registry,
        string? project,
        AgentName agent,
        AgentIdentity identity,
        string? workspace,
        string? statement,
        CancellationToken cancellationToken = default) =>
        WriteAsync(registry, project, agent, identity, workspace, statement, MachineName.Current, cancellationToken);

    /// <summary>
    /// As <see cref="WriteAsync(string?, string?, AgentName, AgentIdentity, string?, string?, CancellationToken)"/>, as a
    /// named machine.
    /// </summary>
    /// <param name="registry">That machine's Agents registry.</param>
    /// <param name="project">The project the inclusion is in.</param>
    /// <param name="agent">The agent the line is for.</param>
    /// <param name="identity">The identity the agent's broker row carries, or the default.</param>
    /// <param name="workspace">The folder the agent's broker row carries, or null.</param>
    /// <param name="statement">The line, or null to take it out again.</param>
    /// <param name="here">The machine this is.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <returns>Null when it was written, or why it was not.</returns>
    /// <remarks>
    /// A seam for tests of two machines sharing one checkout, because <see cref="MachineName.Current"/> is fixed once
    /// per process and one process cannot be two machines otherwise.
    /// </remarks>
    internal static async Task<string?> WriteAsync(
        string? registry,
        string? project,
        AgentName agent,
        AgentIdentity identity,
        string? workspace,
        string? statement,
        string here,
        CancellationToken cancellationToken)
    {
        if (NotHere(agent, here) is { } elsewhere)
        {
            return elsewhere;
        }

        if (statement is not null && !OwnershipStatement.IsLaunchable(statement, out var wrong))
        {
            return wrong;
        }

        if (!ProjectName.TryCreate(project, out var name))
        {
            return $"no project was named for '{agent.Value}', so there is no inclusion to put the line in. " +
                   "Nothing has been written.";
        }

        if (string.IsNullOrWhiteSpace(registry))
        {
            return "this machine's Agents registry could not be found, so the line was not applied here. " +
                   "Nothing has been written.";
        }

        FileStream? held;
        IDisposable registryLock;

        try
        {
            registryLock = await Enrolment.LockAsync(registry, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception busy) when (busy is IOException or UnauthorizedAccessException)
        {
            return $"could not take {registry}: {busy.Message} Nothing has been written.";
        }

        using var locked = registryLock;

        try
        {
            held = await Enrolment.HoldAsync(registry, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception busy) when (busy is IOException or UnauthorizedAccessException)
        {
            return $"could not take {registry}: {busy.Message} Nothing has been written.";
        }
        catch (InvalidDataException refused)
        {
            // A link, or a path off this machine, which HoldAsync will not write through. An answer, not a throw: the
            // facilitator's pass calls this for each answer in turn, and one refusal must not strand every answer after it.
            return $"{refused.Message}. Nothing has been written.";
        }

        using (held)
        {
            if (held is null)
            {
                return $"this machine has no Agents registry at {registry}, so '{agent.Value}' is not enrolled here and " +
                       "the line was not applied. Nothing has been written.";
            }

            JsonObject root;
            JsonObject agents;
            string text;

            try
            {
                // Read inside the refusal: the broker calls this, and a file refused for its size is an answer here like
                // any other unreadable one, never a throw through the facilitator's pass.
                text = await Enrolment.ReadHeldAsync(held, cancellationToken).ConfigureAwait(false);

                // The reader's rule, so a file every reader refuses is refused here in the same words (round 9).
                if (NodeCatalogue.Problem(registry, text) is { } shape)
                {
                    throw new InvalidDataException(shape);
                }

                root = StrictJson.Parse(text) as JsonObject
                       ?? throw new InvalidDataException("the file is not a JSON object.");
                agents = Enrolment.AgentsOf(root, registry);
            }
            catch (Exception unreadable) when (unreadable is System.Text.Json.JsonException or InvalidDataException)
            {
                return $"{registry} is not readable as this machine's Agents registry: {unreadable.Message} " +
                       "Nothing has been written.";
            }

            var entry = AgentsRegistry.ForRow(agents, agent.Role, identity, workspace);

            if (entry.Another)
            {
                // The name is another checkout's here now: writing to it would give that agent this one's line.
                return $"'{agent.Value}' in this project is a different agent from the one this machine now calls " +
                       $"'{agent.Role}' (their repository identifiers differ), so the line was not applied here. Once the " +
                       "agent attaches again under the name this machine now gives it, its line can be accepted there. " +
                       "Nothing has been written.";
            }

            if (entry.Whose is not { } whose)
            {
                return $"'{agent.Value}' is not enrolled on this machine under that name, so the line was not applied " +
                       "here. Nothing has been written.";
            }

            var before = root.ToJsonString();

            // FR-018: SetOwns refuses an agent that is not in the project here, and never makes the inclusion.
            if (!AgentsRegistry.SetOwns(agents, whose, name, statement?.Trim()))
            {
                return $"'{agent.Value}' is not in project '{name.Value}' on this machine, so the line was not applied " +
                       "here and it was not added to the project. A person adds it with " +
                       $"'parley enroll <folder> --into {name.Value}' first. Nothing has been written.";
            }

            // A save that changes nothing is not made: a write is a change every adapter on this machine reads again.
            if (string.Equals(before, root.ToJsonString(), StringComparison.Ordinal))
            {
                return null;
            }

            // The one registry writer, which keeps the file's byte-order mark and line endings, and refuses a file every
            // reader would refuse for its size. A refusal is an answer: the facilitator's pass holds the answer for a person
            // with this sentence as the reason, and nothing is written.
            try
            {
                await Enrolment.OverwriteRegistryAsync(held, registry, root, text, cancellationToken).ConfigureAwait(false);
            }
            catch (RegistryTooLargeException refused)
            {
                return $"the line for '{agent.Value}' was not applied: {refused.Message} A person decides it, and a shorter "
                       + "line fits.";
            }
            catch (Exception failed) when (failed is IOException or UnauthorizedAccessException)
            {
                // A full disk, a file another program holds, or a registry made read-only (refused as unauthorised on
                // Windows) is not the line's fault, and is said as what it is (review, round 18, PR #122).
                return $"{registry} could not be written: {failed.Message} The line for '{agent.Value}' was not applied.";
            }

            return null;
        }
    }

    /// <summary>Why this machine cannot write for an agent, or null when it can.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The refusal, or null.</returns>
    /// <remarks>
    /// <para>
    /// <b>One rule for every surface, and not a restriction on the web UI.</b> An agent's line is in its own machine's
    /// Agents registry, and no surface is guaranteed to be there: a browser is frequently not on the machine hosting the
    /// broker, and <c>parley terminal</c> reads a deployment that spans machines. Another machine's line stays pending until
    /// a surface on that machine accepts it.
    /// </para>
    /// <para>
    /// Compared against <see cref="MachineName.Current"/>: the machine half of an agent's name is detected and never
    /// configured (§4.1.1), so this is the same comparison <c>AgentFleet</c> makes and not a second idea of what machine
    /// this is. The refusal names the machine, so somebody is told where to go rather than that it did not work.
    /// </para>
    /// </remarks>
    public static string? NotHere(AgentName agent) => NotHere(agent, MachineName.Current);

    private static string? NotHere(AgentName agent, string here)
    {
        if (string.IsNullOrEmpty(here))
        {
            return "this machine's name could not be read, so whether it is the one holding that agent cannot be " +
                   "decided. Nothing has been written.";
        }

        return string.Equals(agent.Machine, here, StringComparison.Ordinal)
            ? null
            : $"'{agent.Value}' runs on {agent.Machine}, and its line is kept in that machine's Agents registry. This " +
              $"machine is {here} and cannot write it, so the line stays pending. Accept it from a surface running on " +
              $"{agent.Machine}.";
    }
}
