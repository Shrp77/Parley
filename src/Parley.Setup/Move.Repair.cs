using System.Text.Json;
using System.Text.Json.Nodes;
using Parley.Configuration;
using Parley.Core;

namespace Parley.Setup;

/// <summary>What one enrolled agent's <c>.mcp.json</c> needs, judged against this machine's Agents registry.</summary>
/// <param name="Wrong">What is wrong, made safe to print, or null when nothing is.</param>
/// <param name="Text">The text that puts it right, or null when nothing is wrong or a person has to act.</param>
/// <param name="Do">What the person does, where <paramref name="Text"/> cannot put it right.</param>
/// <param name="Said">What the repair takes out of the file that may be held nowhere else, a sentence each.</param>
/// <param name="Rules">Permission rules the person has to write again.</param>
internal sealed record SetupCheck(
    string? Wrong, string? Text, string? Do, IReadOnlyList<string> Said, IReadOnlyList<string> Rules)
{
    /// <summary>Nothing is wrong.</summary>
    public static SetupCheck Fine { get; } = new(null, null, null, [], []);

    /// <summary>Wrong, and the repair puts it right.</summary>
    public static SetupCheck Fixable(string wrong, string text) => new(wrong, text, null, [], []);

    /// <summary>Wrong, and a person has to act.</summary>
    public static SetupCheck Stuck(string wrong, string act) => new(wrong, null, act, [], []);
}

/// <content>Putting one enrolled agent's file right, for <c>parley repair</c> (feature 065).</content>
/// <remarks>
/// <b>The registry is the truth here, and is never written.</b> The move carries an old file's projects into the
/// registry, because nothing else holds them. An agent repaired is already in the registry, so a project only its old file
/// names is one the person has since taken it out of, and carrying it would put the agent back (SPEC.md §4.1.2).
/// </remarks>
internal static partial class Move
{
    /// <summary>Says what an enrolled agent's file needs, and changes nothing.</summary>
    /// <param name="identity">The agent.</param>
    /// <param name="registry">This machine's Agents registry.</param>
    /// <param name="userSettings">The person's own client settings file, or null.</param>
    /// <param name="clientState">The person's <c>~/.claude.json</c>, or null.</param>
    /// <returns>What is wrong and what puts it right.</returns>
    internal static SetupCheck CheckSetup(
        AgentIdentity identity, NodeCatalogue registry, string? userSettings, string? clientState)
    {
        if (Misplaced(identity, registry) is { } misplaced)
        {
            return misplaced;
        }

        var folder = registry.WorkspaceFor(identity)!;

        try
        {
            var (status, text) = LocalOpen.ReadText(Enrolment.LaunchPath(folder), json: true);

            if (status is LocalOpenStatus.OffThisMachine or LocalOpenStatus.Changed)
            {
                return SetupCheck.Stuck(
                    "its .mcp.json leads to another machine", "Put an ordinary file there, or delete it, then repair it again.");
            }

            var check = Decide(identity, registry, text, userSettings, clientState);

            return check.Wrong is null ? RunnerFile(identity, registry, folder) ?? check : check;
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return Unreadable(unreadable);
        }
    }

    /// <summary>Puts an enrolled agent's file right.</summary>
    /// <param name="identity">The agent.</param>
    /// <param name="registry">This machine's Agents registry.</param>
    /// <param name="registryPath">Where that registry is.</param>
    /// <param name="manifestPath">The machine's root, whose lock is held while this writes, or null.</param>
    /// <param name="userSettings">The person's own client settings file, or null.</param>
    /// <param name="clientState">The person's <c>~/.claude.json</c>, or null.</param>
    /// <param name="cancellationToken">Stops the waiting for a held file.</param>
    /// <returns>What was wrong, and what was done to server approvals. The file is written when the check has a text.</returns>
    /// <exception cref="IOException">A file or lock is held by another program, or could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">This account may not write there.</exception>
    /// <exception cref="InvalidDataException">The file is a link.</exception>
    /// <remarks>Decided again from the file as it stands under the hold that writes it, never from an earlier look.</remarks>
    internal static async Task<(SetupCheck Check, IReadOnlyList<string> Approvals)> RepairAsync(
        AgentIdentity identity,
        NodeCatalogue registry,
        string registryPath,
        string? manifestPath,
        string? userSettings,
        string? clientState,
        CancellationToken cancellationToken)
    {
        // Read before it is held, so a right file that is a link, which only a write refuses, is called right.
        var looked = CheckSetup(identity, registry, userSettings, clientState);

        if (looked.Text is null)
        {
            return (looked, []);
        }

        var folder = registry.WorkspaceFor(identity)!;
        var path = Enrolment.LaunchPath(folder);

        using var gate = await Catalogues.GateAsync(manifestPath, cancellationToken).ConfigureAwait(false);
        using var locked = await Enrolment.LockAsync(registryPath, cancellationToken).ConfigureAwait(false);
        SetupCheck check;

        // The person may have had the list open while another window moved, renamed or forgot this agent.
        if (!NodeCatalogue.TryReadFrom(registryPath, out var now, out var unusable))
        {
            return (SetupCheck.Stuck("this machine's Agents registry could not be read", Quoting.Flat(unusable)), []);
        }

        if (now.NameOf(identity) != registry.NameOf(identity) || !LocalFolder.Same(now.WorkspaceFor(identity), folder))
        {
            return (SetupCheck.Stuck("its name or folder on this machine has just changed", "Run `parley repair` again."), []);
        }

        using (var held = await HoldAsync(path, cancellationToken).ConfigureAwait(false))
        {
            try
            {
                var text = held is null ? null : await Enrolment.ReadHeldAsync(held, cancellationToken).ConfigureAwait(false);

                check = Decide(identity, now, text, userSettings, clientState);
            }
            catch (Exception unreadable) when (unreadable is JsonException or InvalidDataException)
            {
                return (Unreadable(unreadable), []);
            }

            if (check.Text is not { } right)
            {
                return (check, []);
            }

            ReplaceWhole(held, path, right, held is not null && Enrolment.HeldHasByteOrderMark(held));
        }

        // After the file, and never a reason the repair failed, as the move has it.
        return (check, await RenameApprovalsAsync(folder, clientState, cancellationToken).ConfigureAwait(false));
    }

    private static SetupCheck Unreadable(Exception why) => SetupCheck.Stuck(
        $"its .mcp.json could not be read ({Quoting.Flat(OneSentence(why.Message).TrimEnd('.'))})",
        "Fix that file, or delete it if nothing else in it matters, then repair it again.");

    /// <summary>What is wrong with the file its own runner reads servers from, which an enrolment writes and a repair does not; null when nothing is.</summary>
    private static SetupCheck? RunnerFile(AgentIdentity identity, NodeCatalogue registry, string folder)
    {
        if (RunnerServers.FileOf(registry.CommandFor(identity), folder) is not { } file || RunnerServers.Problem(file) is not { } problem)
        {
            return null;
        }

        return problem.Kind switch
        {
            SetupProblemKind.FileMissing => SetupCheck.Stuck($"its {RunnerFileRefusal.Label} is missing", "Run 'parley enroll .' in its folder."),
            SetupProblemKind.FileHeld => SetupCheck.Stuck(
                $"another program has its {RunnerFileRefusal.Label} open", "Close that program, then repair it again."),
            _ => SetupCheck.Stuck(
                $"its {RunnerFileRefusal.Label} can't be used ({Quoting.Flat(OneSentence(problem.Detail).TrimEnd('.'))})",
                "Run 'parley enroll .' in its folder. It puts the file right, or says what to change in it."),
        };
    }

    /// <summary>Why the folder itself stops it, or null.</summary>
    private static SetupCheck? Misplaced(AgentIdentity identity, NodeCatalogue registry)
    {
        if (registry.WorkspaceFor(identity) is not { Length: > 0 } folder)
        {
            return SetupCheck.Stuck("this machine does not say which folder it is in", "Enrol it again with 'parley enroll <folder>'.");
        }

        if (LocalStorage.Problem(folder) is { } notLocal)
        {
            return SetupCheck.Stuck("its folder is not on this machine's own disks", Quoting.Flat(notLocal));
        }

        return LocalOpen.FolderThere(folder)
            ? null
            : SetupCheck.Stuck(
                $"its folder is not there: {Quoting.Flat(folder)}",
                "If it moved, say where it is now with 'parley enroll <folder>'.");
    }

    private static SetupCheck Decide(
        AgentIdentity identity, NodeCatalogue registry, string? text, string? userSettings, string? clientState)
    {
        var folder = registry.WorkspaceFor(identity)!;
        var blank = string.IsNullOrWhiteSpace(text);
        var root = blank ? [] : StrictJson.Parse(text!) as JsonObject ?? throw new InvalidDataException("it is not an object");
        var declared = default(AgentIdentity);

        // Never written over: which agent this folder is, when the file says another or something unreadable, is the person's.
        if (root[LaunchConfiguration.IdentityMember] is { } written
            && !(written is JsonValue value && value.TryGetValue<string>(out var id) && AgentIdentity.TryRead(id, out declared)))
        {
            return SetupCheck.Stuck(
                $"the {LaunchConfiguration.IdentityMember} in its .mcp.json is not one Parley can read",
                $"This machine has that folder as {identity}. Put that there, then repair it again.");
        }

        if (declared.Known && declared != identity)
        {
            return SetupCheck.Stuck(
                $"its .mcp.json says it is another agent, {declared}, and this machine has that folder as {identity}",
                $"Put the right one in {LaunchConfiguration.IdentityMember} in that file.");
        }

        if (root[Servers] is not null and not JsonObject)
        {
            return SetupCheck.Stuck($"the {Servers} in its .mcp.json is not an object", ByHand);
        }

        var servers = root[Servers] as JsonObject ?? [];
        IReadOnlyList<LaunchEntry> entries;

        try
        {
            entries = LaunchEntries.Read(servers);
        }
        catch (InvalidDataException twice)
        {
            return SetupCheck.Stuck($"in its .mcp.json, {Quoting.Flat(twice.Message.TrimEnd('.'))}", ByHand);
        }

        if (entries.FirstOrDefault(entry => !entry.Ours) is { } theirs)
        {
            return SetupCheck.Stuck(
                $"its .mcp.json has a server called {Quoting.Quoted(theirs.Key)} that Parley did not write",
                "Rename or remove that server, then repair it again.");
        }

        var old = !blank && LaunchConfiguration.NamesProjects(text);
        var responders = entries.Select(entry => ResponderIn(servers[entry.Key])).OfType<string>().Distinct(StringComparer.Ordinal).ToList();

        if (responders.Count > 1)
        {
            return SetupCheck.Stuck($"its .mcp.json sets {LaunchConfiguration.ResponderVariable} to two different things", ByHand);
        }

        var keeps = responders is [var one] && !Responder.IsReserved(one) ? one : null;

        if (!old && declared.Known && keeps == responders.SingleOrDefault()
            && EnrollmentPlan.RunsOnlyTheAdapter(servers[LaunchConfiguration.EntryKey]))
        {
            return SetupCheck.Fine;
        }

        // The person's word that Claude Code is not to run Parley in this folder outranks the repair, as it does the move. It
        // says nothing of an agent that Antigravity runs, which never reads it.
        var settings = Repository(folder, clientState);

        if (!AgentRunner.IsAntigravityCommand(registry.CommandFor(identity))
            && (settings.Stops ?? (userSettings is null ? null : ReadSettings(userSettings).Stops)) is { } disabled)
        {
            return SetupCheck.Stuck(
                old ? OldFormat : "its .mcp.json needs putting right", $"It was left alone: {Quoting.Flat(disabled.TrimEnd('.'))}.");
        }

        var took = entries.SelectMany(entry => TakenFrom((JsonObject)servers[entry.Key]!)).Distinct(StringComparer.Ordinal).ToList();
        var wrong = blank ? "its .mcp.json is missing"
            : old ? OldFormat
            : !declared.Known ? $"its .mcp.json holds no {LaunchConfiguration.IdentityMember}"
            : entries.Count == 0 ? $"its .mcp.json has no {LaunchConfiguration.EntryKey} server"
            : $"the {LaunchConfiguration.EntryKey} server in its .mcp.json holds something Parley does not write there";
        var said = Said(entries, registry.ProjectsOf(identity), took);

        // **The plain entry and nothing a repository put there**: this one is started with nobody watching, so a command,
        // arguments or a PATH in a committed file would be run in the belief that it is Parley (SPEC.md §4.1.2).
        var plain = new JsonObject { ["command"] = EnrollmentPlan.AdapterCommand };

        if (keeps is not null)
        {
            var kept = new JsonObject { [LaunchConfiguration.ResponderVariable] = keeps };

            plain.Add("env", kept);
        }

        root[Servers] ??= servers;

        return SetupCheck.Fixable(
            wrong,
            Rewritten(blank ? "\n" : text!, root, servers, [.. entries.Select(entry => entry.Key)], plain, declared.Known ? null : identity)) with
        {
            Said = said,
            Rules = old ? settings.Rules : [],
        };
    }

    private const string ByHand = "Fix that by hand, then repair it again.";

    private const string OldFormat = "its .mcp.json is in the old format";

    private static string? ResponderIn(JsonNode? entry) =>
        (entry as JsonObject)?["env"] is JsonObject env
        && env.FirstOrDefault(variable => LaunchConfiguration.IsResponder(variable.Key)).Value is JsonValue value
        && value.TryGetValue<string>(out var responder)
            ? responder
            : null;

    /// <summary>What an entry held beside what Parley writes: names, and never a value, which can be a secret.</summary>
    private static IEnumerable<string> TakenFrom(JsonObject entry)
    {
        foreach (var (member, value) in entry)
        {
            switch (member)
            {
                case "command" when value is JsonValue run && run.TryGetValue<string>(out var text):
                    if (!string.Equals(text, EnrollmentPlan.AdapterCommand, StringComparison.Ordinal))
                    {
                        yield return $"the command {Quoting.Quoted(text)}";
                    }

                    break;
                case "env" when value is JsonObject env:
                    foreach (var name in env.Select(variable => variable.Key).Where(name => !LaunchConfiguration.IsResponder(name)
                                 && !Carried.Contains(name, StringComparer.OrdinalIgnoreCase)
                                 && !LaunchConfiguration.SameVariable(name, OldWorkspaceVariable)))
                    {
                        yield return Quoting.Flat(name);
                    }

                    break;
                case "type":
                    break;
                default:
                    yield return Quoting.Flat(member);

                    break;
            }
        }
    }

    /// <summary>What the person is told left the file: nothing else may hold it.</summary>
    private static List<string> Said(
        IReadOnlyList<LaunchEntry> entries, IReadOnlyDictionary<string, Inclusion> inNow, List<string> took)
    {
        var said = new List<string>();

        if (took.Count > 0)
        {
            said.Add($"Taken out of its Parley entry: {string.Join(", ", took)}.");
        }

        foreach (var entry in entries)
        {
            if (entry.Project is { } project && inNow.ContainsKey(project))
            {
                continue;
            }

            var held = new[]
            {
                entry.Owns is { } owns ? $"what it owned there was {Quoting.Quoted(owns)}" : null,
                entry.Broker is { } broker ? $"its address was {Quoting.Quoted(broker)}" : null,
            }.OfType<string>().ToList();

            if (entry.Project is { } left)
            {
                said.Add(
                    $"The old file also named {Quoting.Flat(left)}, which this machine does not have it in, so it was left out."
                    + (held.Count == 0 ? string.Empty : $" In the file, {string.Join(" and ", held)}."));
            }
            else if (held.Count > 0)
            {
                said.Add($"Taken out of the file: {string.Join(" and ", held)}.");
            }
        }

        return said;
    }
}
