using System.Text;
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
    /// <summary>UTF-8 with no byte-order mark, for a file that had none.</summary>
    private static readonly UTF8Encoding Plain = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>UTF-8 with a byte-order mark, for a file that had one.</summary>
    /// <remarks>
    /// Which of the two is used is decided by reading the file, never by preference: a round trip that added or dropped a
    /// mark would rewrite a file somebody's editor then reports as changed for a reason nothing explains.
    /// </remarks>
    private static readonly UTF8Encoding Marked = new(encoderShouldEmitUTF8Identifier: true);

    /// <summary>Writes a person's line again once the broker has recorded it.</summary>
    /// <param name="registry">This machine's Agents registry.</param>
    /// <param name="project">The project the inclusion is in, as this machine names it.</param>
    /// <param name="agent">The agent the line is for.</param>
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
        string statement,
        CancellationToken cancellationToken = default) =>
        WriteAsync(registry, project, agent, statement, cancellationToken);

    /// <summary>Records the line in this machine's Agents registry, in the agent's inclusion in one project.</summary>
    /// <param name="registry">This machine's Agents registry.</param>
    /// <param name="project">The project the inclusion is in, as this machine names it.</param>
    /// <param name="agent">The agent the line is for, which must be this machine's.</param>
    /// <param name="statement">The line, or null to take it out again.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <returns>Null when it was written, or why it was not.</returns>
    /// <remarks>
    /// Returns rather than throws because every caller puts the reason in front of a person, and a refusal here is an
    /// ordinary answer: an agent on another machine, an agent not in that project here, a registry somebody else is
    /// holding.
    /// </remarks>
    public static Task<string?> WriteAsync(
        string? registry,
        string? project,
        AgentName agent,
        string? statement,
        CancellationToken cancellationToken = default) =>
        WriteAsync(registry, project, agent, statement, MachineName.Current, cancellationToken);

    /// <summary>As <see cref="WriteAsync(string?, string?, AgentName, string?, CancellationToken)"/>, as a named machine.</summary>
    /// <param name="registry">That machine's Agents registry.</param>
    /// <param name="project">The project the inclusion is in.</param>
    /// <param name="agent">The agent the line is for.</param>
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

        try
        {
            held = await Enrolment.HoldAsync(registry, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException busy)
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

            var mark = Enrolment.HeldHasByteOrderMark(held);
            JsonObject root;
            JsonObject agents;

            try
            {
                // Read inside the refusal: the broker calls this, and a file refused for its size is an answer here like
                // any other unreadable one, never a throw through the facilitator's pass.
                var text = await Enrolment.ReadHeldAsync(held, cancellationToken).ConfigureAwait(false);

                root = StrictJson.Parse(text) as JsonObject
                       ?? throw new InvalidDataException("the file is not a JSON object.");
                agents = Enrolment.AgentsOf(root, registry);
            }
            catch (Exception unreadable) when (unreadable is System.Text.Json.JsonException or InvalidDataException)
            {
                return $"{registry} is not readable as this machine's Agents registry: {unreadable.Message} " +
                       "Nothing has been written.";
            }

            if (Enrolled(agents, agent) is not { } identity)
            {
                return $"'{agent.Value}' is not enrolled on this machine under that name, so the line was not applied " +
                       "here. Nothing has been written.";
            }

            var before = root.ToJsonString();

            // FR-018: SetOwns refuses an agent that is not in the project here, and never makes the inclusion.
            if (!AgentsRegistry.SetOwns(agents, identity, name, statement?.Trim()))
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

            await Enrolment.OverwriteHeldAsync(
                held,
                registry,
                root.ToJsonString(SerialisationOptions.Indented) + "\n",
                cancellationToken,
                mark ? Marked : Plain).ConfigureAwait(false);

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

    /// <summary>The identity this machine's registry enrols under an agent's role, or null when there is not exactly one.</summary>
    /// <param name="agents">The registry's <c>agents</c> object.</param>
    /// <param name="agent">The agent, whose machine half was settled by <see cref="NotHere(AgentName)"/>.</param>
    /// <returns>The identity, or null.</returns>
    /// <remarks>
    /// <b>By name, because a name is unique on a machine</b> and is what the agent attaches under: the broker's
    /// <c>role@machine</c> is this registry's role on this machine. The identity the broker holds is what the agent said
    /// about itself, a label and never authority (§4.1.1). Two entries holding one name is a hand edit, and choosing one of
    /// them would be choosing whose line to change.
    /// </remarks>
    private static AgentIdentity? Enrolled(JsonObject agents, AgentName agent)
    {
        AgentIdentity? found = null;

        foreach (var (key, value) in agents)
        {
            if (value is not JsonObject entry
                || entry["name"] is not JsonValue held
                || !held.TryGetValue<string>(out var role)
                || !string.Equals(role, agent.Role, StringComparison.Ordinal))
            {
                continue;
            }

            if (found is not null || !AgentIdentity.TryRead(key, out var identity))
            {
                return null;
            }

            found = identity;
        }

        return found;
    }
}
