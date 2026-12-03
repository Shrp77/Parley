using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Parley.Configuration;
using Parley.Core;

namespace Parley.Setup;

/// <summary>
/// <c>parley enroll --move</c>: carries what this machine's old launch entries said into its Agents registry, and leaves
/// each repository's <c>.mcp.json</c> holding one plain entry and its identity (SPEC.md §4.1.2, feature 034 user story 5).
/// </summary>
/// <remarks>
/// <para>
/// <b>A plan first, and nothing changed until it is asked for again with <c>--apply</c>.</b> The move edits files in
/// somebody's repositories, which they commit, so it says what it would do to each and does none of it on the first run.
/// The install scripts run the same command (<c>-Migrate</c>, <c>--migrate</c>), so there is one implementation.
/// </para>
/// <para>
/// <b>For one repository, the registry is written first and the file second, each whole.</b> A move stopped between the
/// two leaves a registry that already holds what the file still says, and a rerun reads both, finds that they agree, and
/// writes only the file. The other order would leave a file naming no project and a registry that never heard of them,
/// with nothing left anywhere to carry over.
/// </para>
/// <para>
/// <b>A repository it cannot fully understand is left exactly as it was</b>, said, and the rest carry on (FR-021). That
/// covers a file it cannot read, entries that name different agents, an entry that is not Parley's, a name another
/// agent here already holds, and two repositories both claiming one name: a clash is refused, never resolved, because
/// the registry cannot see an old line's name until the move has given it one (security review, 2026-11-30).
/// </para>
/// <para>
/// <b>Permission rules are reported and never edited.</b> A client matches its rules by server name, so a rule for
/// <c>parley-acme</c> stops matching once the entry is <c>parley</c>. Rewriting it would change what an agent may do,
/// which is the person's decision; saying exactly which rule to write is what the move can do (plan decision 5).
/// </para>
/// <para>
/// <b>Server approvals are renamed with the entry</b> (the owner, 2026-12-01). Which servers a person approved is not
/// what an agent may do, only that the server may start; an approval for <c>parley-acme</c> becomes one for
/// <c>parley</c>, so the person is not asked again for a server they already approved. Never one they did not have.
/// </para>
/// </remarks>
internal static partial class Move
{
    /// <summary>What a plan exits with when it found repositories that need the move, and changed nothing.</summary>
    /// <remarks>
    /// Not zero, so a script can tell "nothing to do" from "something to do" without reading the words; not one of the
    /// codes a refusal exits with, so neither is mistaken for the other. Both install scripts compare against this number,
    /// which <c>InstallScriptsMoveTests</c> holds.
    /// </remarks>
    public const int PlanHasWork = 3;

    private const int Usage = 64;      // EX_USAGE
    private const int Config = 78;     // EX_CONFIG

    private const string Servers = "mcpServers";

    /// <summary>What the new entry is written with: indented, line feeds, and made CRLF only when the file was.</summary>
    private static readonly JsonSerializerOptions Written = new(SerialisationOptions.Indented) { NewLine = "\n" };

    /// <summary>The variables an old entry used to name an agent's membership, which the move carries out of it.</summary>
    private static readonly string[] Carried =
    [
        LaunchConfiguration.OldAgentVariable,
        LaunchConfiguration.OldProjectVariable,
        EnrollmentPlan.OwnsVariable,
        EnrollmentPlan.BrokerVariable,
    ];

    /// <summary>The variable builds before the Agents registry wrote an agent's folder into its entry with.</summary>
    /// <remarks>
    /// Read only to be taken out: the registry holds the folder now, and the adapter refuses an entry that still sets it
    /// (<see cref="LaunchConfiguration.Refused"/>). Every old entry on a live machine carries it, so leaving it would have
    /// left every moved agent with no name.
    /// </remarks>
    private const string OldWorkspaceVariable = "PARLEY_WORKSPACE";

    /// <summary>Variables an entry may not set at all, because the adapter refuses to start from one that does.</summary>
    private static readonly string[] RefusedInTheEntry =
        [NodeCatalogue.PathVariable, ProjectManifest.PathVariable, MachineName.Variable];

    /// <summary>Plans the move for this machine, or for one checkout, and does it when asked.</summary>
    /// <param name="folder">One checkout to move, or null for every one this machine's registry lists.</param>
    /// <param name="name">The name to keep for <paramref name="folder"/>, or null to take the one its entries agree on.</param>
    /// <param name="apply">Whether to do it; false only shows the plan.</param>
    /// <param name="registryPath">This machine's Agents registry.</param>
    /// <param name="projects">The projects this machine describes.</param>
    /// <param name="manifestPath">The machine's root, whose lock is held while the move writes, or null.</param>
    /// <param name="userSettings">The person's own client settings file, read for old rules, or null to read none.</param>
    /// <param name="output">Where the plan and what was done go.</param>
    /// <param name="error">Where a refusal goes.</param>
    /// <param name="cancellationToken">Stops the work between repositories.</param>
    /// <param name="betweenWrites">
    /// Called after one repository's registry write and before its file write. A seam for the test of a move stopped
    /// between the two; null everywhere else.
    /// </param>
    /// <param name="clientState">
    /// The person's <c>~/.claude.json</c>, whose entry for each moved folder has its server approvals renamed, or null to
    /// look at none.
    /// </param>
    /// <param name="beforeApply">
    /// Called with each repository after the plan and before its apply. A seam for the tests of a repository that changed
    /// between the two; null everywhere else.
    /// </param>
    /// <returns>0 when nothing is left to move, <see cref="PlanHasWork"/> for a plan with work in it, and 78 when a
    /// repository was left as it was or the registry cannot be read.</returns>
    internal static async Task<int> RunAsync(
        string? folder,
        string? name,
        bool apply,
        string registryPath,
        IReadOnlyList<ProjectSettings> projects,
        string? manifestPath,
        string? userSettings,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken,
        Func<string, Task>? betweenWrites = null,
        string? clientState = null,
        Func<string, Task>? beforeApply = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(registryPath);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (name is not null && (!AgentName.IsRole(name) || name is PersonSeat.Role or Facilitation.Role))
        {
            await error.WriteLineAsync($"{Quoting.Quoted(name)} is not a name an agent can have.").ConfigureAwait(false);

            return Usage;
        }

        if (folder is not null && !LocalOpen.FolderThere(folder))
        {
            await error.WriteLineAsync($"{Quoting.Flat(folder)} is not a directory.").ConfigureAwait(false);

            return Usage;
        }

        // Held for the whole run when it writes, as every enrolment holds them, so an enrolment cannot interleave with a move:
        // the machine's root gate when there is one, and the registry's lock file always, which every writer of the registry
        // and of what a writer writes into a repository takes (Enrolment.LockAsync). Two moves at once would each plan from
        // what the other was about to change (review, lens 1, PR #122).
        IDisposable? gate = null;
        IDisposable? registryLock = null;

        if (apply)
        {
            try
            {
                gate = await Catalogues.GateAsync(manifestPath, cancellationToken).ConfigureAwait(false);
                registryLock = await Enrolment.LockAsync(registryPath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception held) when (held is IOException or UnauthorizedAccessException)
            {
                // Refused rather than busy is a folder this account may not write in, or a lock file made read-only: said
                // as that, in a sentence, with the gate let go, never thrown past the command (review, round 20, PR #122).
                gate?.Dispose();

                await error.WriteLineAsync(
                    held is UnauthorizedAccessException
                        ? $"This machine's registry could not be taken ({OneSentence(held.Message)}) This account may not "
                          + "write beside it. Nothing was changed."
                        : $"Another enrolment or move is changing this machine's registry ({OneSentence(held.Message)}) Wait "
                          + "for it to finish, then run this again. Nothing was changed.").ConfigureAwait(false);

                return Config;
            }
        }

        using var gated = gate;
        using var locked = registryLock;

        await output.WriteLineAsync($"node catalogue: {registryPath}").ConfigureAwait(false);

        if (ReadRegistry(registryPath) is not { } agents)
        {
            await error.WriteLineAsync(
                $"{registryPath} cannot be read as this machine's Agents registry. Fix or move it first: the move writes "
                + "into it, and nothing was changed.").ConfigureAwait(false);

            return Config;
        }

        var home = userSettings is null ? null : ReadSettings(userSettings);
        var candidates = Candidates(folder, agents);
        var plans = new List<RepositoryMove>();

        foreach (var (workspace, listedAs) in candidates)
        {
            plans.Add(PlanFor(workspace, listedAs, agents, folder is not null ? name : null, projects, home, clientState));
        }

        plans = [.. Clashes(plans, agents)];

        // What the move would do to each movable checkout's server approvals, said in the plan as everything else is.
        plans = [.. plans.Select(plan => plan.State is MoveState.Movable
            ? plan with { Approvals = DescribeApprovals(plan.Workspace, clientState) }
            : plan)];

        var needing = plans.Where(plan => plan.State is not MoveState.Moved).ToList();

        foreach (var plan in plans.Where(plan => plan.State is not MoveState.Moved || plan.Rules.Count > 0))
        {
            await output.WriteLineAsync(Describe(plan)).ConfigureAwait(false);
        }

        if (home is { Rules.Count: > 0 })
        {
            await output.WriteLineAsync(
                $"{Quoting.Flat(userSettings)}  your own settings, read by every repository").ConfigureAwait(false);

            foreach (var rule in home.Rules)
            {
                await output.WriteLineAsync($"    you must: {rule}").ConfigureAwait(false);
            }
        }

        var movable = needing.Count(plan => plan.State is MoveState.Movable);

        if (needing.Count == 0)
        {
            await output.WriteLineAsync("\nNothing on this machine needs the move.").ConfigureAwait(false);

            return 0;
        }

        if (!apply)
        {
            await output.WriteLineAsync(
                $"\n{movable} of {needing.Count} can move. Agents here stay unenrolled until they do.").ConfigureAwait(false);

            await output.WriteLineAsync(
                movable > 0
                    ? $"Nothing was changed. Run '{ApplyCommand(folder, name)}' to do it."
                    : "Nothing was changed.").ConfigureAwait(false);

            return PlanHasWork;
        }

        await output.WriteLineAsync().ConfigureAwait(false);

        var moved = 0;
        var stoppedPartWay = 0;

        foreach (var plan in needing.Where(plan => plan.State is MoveState.Movable))
        {
            cancellationToken.ThrowIfCancellationRequested();

            string? failed;
            var applied = new List<MovedInclusion>();
            var partWay = new StrongBox<bool>();

            // Asked before the repository's files are held, so a broker slow to answer holds no other writer of them up. The
            // run's gate is held throughout, which keeps another enrolment or move out while it waits. The apply records only
            // the addresses asked here: one changed since is refused there.
            var unconfirmed = await ConfirmAddressesAsync(plan, cancellationToken).ConfigureAwait(false);

            if (beforeApply is not null)
            {
                await beforeApply(plan.Workspace).ConfigureAwait(false);
            }

            try
            {
                failed = await ApplyAsync(
                    plan, registryPath, projects, home, clientState, cancellationToken, betweenWrites,
                    unconfirmed.Select(refusal => refusal.Project).ToHashSet(), applied, partWay).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                failed = OneSentence(ex.Message);
            }

            if (failed is null)
            {
                moved++;
                await output.WriteLineAsync($"{Quoting.Flat(plan.Workspace)}  moved").ConfigureAwait(false);

                foreach (var (project, address, why) in unconfirmed)
                {
                    await output.WriteLineAsync(
                        $"    not included in {project.Value}: {why.TrimEnd('.')}. Once that broker serves it: parley enroll "
                        + $"{Quoting.Flat(plan.Workspace)} --into {project.Value} --broker {Quoting.Flat(address)}")
                        .ConfigureAwait(false);

                    // The command takes no ownership line, and the old entry that held it is gone once the file is
                    // rewritten, so the line is printed here for the person to keep (review, lens 1, round 2, PR #122).
                    // From the re-plan made under the hold, which is what the file held when it was rewritten.
                    if (applied.FirstOrDefault(inclusion => inclusion.Project == project)?.Owns is { } owns)
                    {
                        await output.WriteLineAsync($"      its ownership line there was: {Quoting.Flat(owns)}")
                            .ConfigureAwait(false);
                    }
                }

                // After the entries, and never a reason the move failed: an approval left under an old name only means the
                // person is asked once more.
                foreach (var line in await RenameApprovalsAsync(plan.Workspace, clientState, cancellationToken)
                             .ConfigureAwait(false))
                {
                    await output.WriteLineAsync($"    {line}").ConfigureAwait(false);
                }
            }
            else
            {
                if (partWay.Value)
                {
                    stoppedPartWay++;
                }

                await error.WriteLineAsync($"{Quoting.Flat(plan.Workspace)}  {Left(failed)}").ConfigureAwait(false);
            }
        }

        await output.WriteLineAsync($"\n{moved} of {needing.Count} moved.").ConfigureAwait(false);

        if (moved < needing.Count)
        {
            // Said as what happened (review, round 22, PR #122): one stopped after its registry write was not left as it was.
            if (stoppedPartWay > 0)
            {
                await output.WriteLineAsync(
                    $"{stoppedPartWay} stopped part-way: this machine's registry was changed and the .mcp.json was not. Run "
                    + $"'{ApplyCommand(folder, name)}' again to finish them.").ConfigureAwait(false);
            }

            if (needing.Count - moved - stoppedPartWay > 0)
            {
                await output.WriteLineAsync(
                    (stoppedPartWay > 0 ? "The rest" : "The others")
                    + " were left as they were, and their agents stay unenrolled until they move. Fix what each says "
                    + $"and run '{ApplyCommand(folder, name)}' again: a repository already moved is not changed twice.")
                    .ConfigureAwait(false);
            }

            return Config;
        }

        return 0;
    }

    /// <summary>The checkouts the move looks at, each with the identity this machine lists it under, if any.</summary>
    /// <param name="folder">One checkout, or null for every one the registry lists.</param>
    /// <param name="agents">The registry's agents.</param>
    /// <returns>Each folder and its listed identity.</returns>
    /// <remarks>
    /// <b>Only the registry says where this machine's checkouts are</b>, so a checkout that was only ever opened by hand,
    /// never listed, is moved by naming it. Nothing here scans a disk for repositories.
    /// </remarks>
    private static List<(string Workspace, AgentIdentity? ListedAs)> Candidates(string? folder, JsonObject agents)
    {
        if (folder is not null)
        {
            return [(Path.GetFullPath(folder), null)];
        }

        var found = new List<(string, AgentIdentity?)>();

        foreach (var (key, value) in agents)
        {
            if (!AgentIdentity.TryRead(key, out var identity)
                || value is not JsonObject entry
                || entry["workspace"] is not JsonValue where
                || !where.TryGetValue<string>(out var workspace)
                || string.IsNullOrWhiteSpace(workspace))
            {
                continue;
            }

            found.Add((workspace, identity));
        }

        return found;
    }

    /// <summary>Plans one repository from what is on disk now.</summary>
    private static RepositoryMove PlanFor(
        string workspace,
        AgentIdentity? listedAs,
        JsonObject agents,
        string? name,
        IReadOnlyList<ProjectSettings> projects,
        SettingsFindings? home,
        string? clientState)
    {
        var launchPath = Path.Combine(workspace, LaunchConfiguration.FileName);
        string? text;
        string? problem = null;

        try
        {
            var (status, read) = LocalOpen.ReadText(launchPath, json: true);

            text = read;

            if (status is LocalOpenStatus.OffThisMachine or LocalOpenStatus.Changed)
            {
                problem = "its .mcp.json leads to another machine, and Parley does not look up a path there";
            }
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or JsonException)
        {
            text = null;
            problem = OneSentence(unreadable.Message).TrimEnd('.');
        }

        return Plan(
            workspace, listedAs, agents, text, problem, Repository(workspace, clientState), home, name, projects, NodeCatalogue.Machine);
    }

    /// <summary>Decides what the move does for one repository, from its file's text and the registry as they stand.</summary>
    /// <param name="workspace">The checkout.</param>
    /// <param name="listedAs">The identity this machine's registry lists it under, or null when it is named by hand.</param>
    /// <param name="agents">The registry's agents.</param>
    /// <param name="launchText">Its <c>.mcp.json</c>, or null when there is none or it could not be read.</param>
    /// <param name="launchProblem">Why it could not be read, or null.</param>
    /// <param name="settings">What its own client settings say about old rules.</param>
    /// <param name="home">What the person's own client settings say, or null.</param>
    /// <param name="name">The name a person chose with <c>--name</c>, or null.</param>
    /// <param name="projects">The projects this machine describes.</param>
    /// <param name="machine">This machine's name, which an old entry's agent name may carry.</param>
    /// <param name="minted">
    /// The identity to give a file that has none, or null to mint one: the apply passes the plan's, so what it writes is
    /// the identity the plan showed.
    /// </param>
    /// <returns>What it would do, or why it stops.</returns>
    /// <remarks>
    /// Text in and text out, so the decision can be asked again under the holds that write it, and a file changed
    /// between the plan and the apply is decided from what it holds then.
    /// </remarks>
    internal static RepositoryMove Plan(
        string workspace,
        AgentIdentity? listedAs,
        JsonObject agents,
        string? launchText,
        string? launchProblem,
        SettingsFindings settings,
        SettingsFindings? home,
        string? name,
        IReadOnlyList<ProjectSettings> projects,
        string machine,
        AgentIdentity? minted = null)
    {
        ArgumentNullException.ThrowIfNull(agents);
        ArgumentNullException.ThrowIfNull(settings);

        var rules = settings.Rules;

        RepositoryMove Stop(string why, AgentIdentity identity = default) =>
            new(workspace, MoveState.Stopped, why, identity, [], null, [], [], rules, null) { Chosen = name };

        // A line this version wrote is moved already, whatever its folder holds now: enrolment refuses a file that names
        // projects, so only a move stopped part-way leaves one beside it, and that is read below.
        var listedEntry = listedAs is { } byKey ? agents[byKey.ToString()] as JsonObject : null;
        var listedNew = listedEntry is not null && (listedEntry.ContainsKey("name") || listedEntry.ContainsKey("projects"));

        if (launchProblem is not null)
        {
            return Stop($"could not read .mcp.json ({launchProblem})", listedAs ?? default);
        }

        if (string.IsNullOrWhiteSpace(launchText))
        {
            return listedNew
                ? new RepositoryMove(workspace, MoveState.Moved, null, listedAs!.Value, [], null, [], [], rules, null)
                : Stop("has no .mcp.json to move. Enrol it again with 'parley enroll <folder> --into <project>'",
                    listedAs ?? default);
        }

        JsonObject root;

        try
        {
            root = StrictJson.Parse(launchText) as JsonObject ?? throw new InvalidDataException("not an object");
        }
        catch (Exception unreadable) when (unreadable is JsonException or InvalidDataException or InvalidOperationException)
        {
            return Stop($"could not read .mcp.json ({OneSentence(unreadable.Message).TrimEnd('.')})");
        }

        var declared = root[LaunchConfiguration.IdentityMember] is JsonValue written
            && written.TryGetValue<string>(out var id)
            && AgentIdentity.TryRead(id, out var parsed)
                ? parsed
                : default;

        if (root.ContainsKey(LaunchConfiguration.IdentityMember) && !declared.Known)
        {
            return Stop($"its {LaunchConfiguration.IdentityMember} is not an identity");
        }

        if (listedAs is { } listed && declared.Known && declared != listed)
        {
            return Stop(
                $"its .mcp.json says it is {declared}, and this machine lists the folder as {listed}. Fix whichever is "
                + "wrong by hand", listed);
        }

        // **A move stopped between its two writes is finished by running it again** (review, round 21, PR #122). With no
        // identity in the file, the first write gave this checkout a new one in the registry and the second, which would
        // have put it in the file, never happened. The entry this version wrote at this same folder is taken as this
        // checkout's own, and its identity reused rather than refused or doubled, but only under a name the old file gives or
        // the person typed with --name (checked below), and never for a file that names no project, which has no old
        // entries to say what it was called (review, round 22).
        var resumed = declared.Known ? null : Resumed(agents, workspace, listedAs);

        if (listedAs is not null && !declared.Known && resumed is null)
        {
            return Stop(
                $"its .mcp.json holds no {LaunchConfiguration.IdentityMember}, so this machine cannot tell it is the "
                + "agent it lists there", listedAs.Value);
        }

        var identity = declared.Known ? declared : resumed ?? minted ?? AgentIdentity.Mint();
        var key = identity.ToString();

        if (agents.ContainsKey(key) && agents[key] is not JsonObject)
        {
            return Stop("its entry in this machine's registry is not an object. Fix or remove it by hand", identity);
        }

        var entry = agents[key] as JsonObject;
        var oldLine = entry is not null && !entry.ContainsKey("name") && !entry.ContainsKey("projects");

        if (entry?["workspace"] is JsonValue at && at.TryGetValue<string>(out var listedAt)
            && !LocalFolder.Same(listedAt, workspace))
        {
            return Stop(
                $"this machine lists that agent at {Quoting.Flat(listedAt)}. One agent is one checkout: enrol this one "
                + "to repoint it, or give the copy its own identity", identity);
        }

        if (entry is not null && !oldLine
            && ((entry.ContainsKey("name") && !(entry["name"] is JsonValue n && n.TryGetValue<string>(out _)))
                || (entry.ContainsKey("projects") && entry["projects"] is not JsonObject)))
        {
            return Stop("its entry in this machine's registry is not one this version can read. Fix it by hand", identity);
        }

        var registryName = entry?["name"] is JsonValue held && held.TryGetValue<string>(out var heldName) ? heldName : null;

        if (!LaunchConfiguration.NamesProjects(launchText))
        {
            if (resumed is not null)
            {
                // A plain entry and no identity, beside an entry at this folder: nothing in the file says it is that agent,
                // and the file still lacks its identity, so it is not moved and is not taken (review, round 22, PR #122).
                return Stop(
                    $"its .mcp.json holds no {LaunchConfiguration.IdentityMember} and names no project, and this machine "
                    + $"lists an agent at this folder as {Quoting.Quoted(registryName ?? identity.ToString())}. If this "
                    + $"checkout is that agent, put \"{LaunchConfiguration.IdentityMember}\": \"{identity}\" in its .mcp.json "
                    + "by hand", identity);
            }

            if (entry is not null && !oldLine)
            {
                return new RepositoryMove(
                    workspace, MoveState.Moved, null, identity, [], registryName, [], [], rules, null);
            }

            return Stop(
                "its .mcp.json was already moved, on another machine, so what this machine had it in is no longer "
                + "there to read. Enrol it again with 'parley enroll <folder> --into <project> --name <role>'", identity);
        }

        if ((settings.Stops ?? home?.Stops) is { } disabled)
        {
            return Stop(disabled, identity);
        }

        if (root[Servers] is not JsonObject servers)
        {
            return Stop("its mcpServers is not an object", identity);
        }

        IReadOnlyList<LaunchEntry> entries;

        try
        {
            entries = LaunchEntries.Read(servers);
        }
        catch (InvalidDataException duplicate)
        {
            return Stop(OneSentence(duplicate.Message).TrimEnd('.'), identity);
        }

        var names = new SortedSet<string>(StringComparer.Ordinal);
        var knownAs = new Dictionary<string, string>(StringComparer.Ordinal);
        var inclusions = new List<MovedInclusion>();
        var notes = new List<string>();
        var oldKeys = new List<string>();
        var dropped = new SortedSet<string>(StringComparer.Ordinal);
        JsonObject? template = null;

        foreach (var found in entries)
        {
            var node = servers[found.Key];

            if (node is not JsonObject server)
            {
                return Stop($"its {found.Key} entry is not an object", identity);
            }

            if (!found.Ours)
            {
                return Stop(
                    $"its {found.Key} entry does not start Parley's adapter, and the move does not remove a server it "
                    + "did not write. Rename it", identity);
            }

            if (found.Mismatched)
            {
                return Stop($"its {found.Key} entry names one project in its key and another in its environment", identity);
            }

            oldKeys.Add(found.Key);

            // What the entry is once its membership is taken out: every entry must come to the same thing, or the move
            // would be choosing which of somebody's settings to keep.
            var stripped = server.DeepClone().AsObject();

            if (stripped["env"] is JsonObject env)
            {
                // In any case: Windows reads `parley_node_config` as PARLEY_NODE_CONFIG (LaunchConfiguration.IsParleyVariable).
                if (env.Select(pair => pair.Key).FirstOrDefault(set => RefusedInTheEntry.Contains(set, StringComparer.OrdinalIgnoreCase))
                    is { } refused)
                {
                    return Stop(
                        $"its {found.Key} entry sets {Quoting.Flat(refused)}, which this version refuses to start from. "
                        + "Take it out", identity);
                }

                // Every other Parley setting but the responder comes out, carried or not: the adapter refuses an entry that
                // makes one (LaunchConfiguration.Refused), so one left behind would leave the moved agent with no name. The
                // ones older builds wrote are said by what they carry into; any other is named.
                foreach (var variable in env.Select(pair => pair.Key)
                             .Where(key => LaunchConfiguration.IsParleyVariable(key) && !LaunchConfiguration.IsResponder(key))
                             .ToList())
                {
                    env.Remove(variable);

                    if (!Carried.Contains(variable, StringComparer.OrdinalIgnoreCase)
                        && !LaunchConfiguration.SameVariable(variable, OldWorkspaceVariable))
                    {
                        dropped.Add(Quoting.Flat(variable));
                    }
                }

                if (env.Count == 0)
                {
                    stripped.Remove("env");
                }
            }

            if (template is null)
            {
                template = stripped;
            }
            else if (!JsonNode.DeepEquals(template, stripped))
            {
                return Stop("its Parley entries differ in more than the project each names. Make them the same", identity);
            }

            if (found.Agent is null)
            {
                if (found.Project is not null)
                {
                    return Stop($"its {found.Key} entry names no agent, so the move cannot tell what it was called there", identity);
                }

                continue;
            }

            if (RoleOf(found.Agent, machine) is not { } role)
            {
                return Stop($"its {found.Key} entry names {Quoting.Quoted(found.Agent)}, which is not a name an agent "
                    + "here can have", identity);
            }

            names.Add(role);

            if (found.Project is null)
            {
                notes.Add($"its {found.Key} entry names no project: include it in one with --into once it has moved");

                continue;
            }

            if (!ProjectName.TryCreate(found.Project, out var project))
            {
                return Stop($"its {found.Key} entry names {Quoting.Quoted(found.Project)}, which is not a project name", identity);
            }

            if (inclusions.Any(inclusion => inclusion.Project == project))
            {
                return Stop($"two of its entries name {project.Value}", identity);
            }

            var owns = found.Owns?.Trim();

            if (owns is not null && !OwnershipStatement.IsValid(owns, out _))
            {
                return Stop($"its line in {project.Value} is not one this version can keep. Fix it by hand", identity);
            }

            if (Reached(found.Broker, project, projects, out var broker) is { } unreachable)
            {
                return Stop(unreachable, identity);
            }

            if (broker is not null)
            {
                // An address in a committed file is a claim, so it is recorded only once that broker confirms it serves the
                // project (FR-016, SPEC.md §4.1.2), as an address a person types is.
                notes.Add($"will ask {Quoting.Flat(broker)} whether it serves {project.Value}, and include it there only if it does");
            }
            else if (!projects.Any(described => described.Name == project))
            {
                notes.Add($"this machine does not describe {project.Value}, so it is not reached there until it does");
            }

            knownAs[project.Value] = role;
            inclusions.Add(new MovedInclusion(project, owns, broker));
        }

        if (dropped.Count > 0)
        {
            notes.Add($"its entries set {string.Join(", ", dropped)}, which Parley refuses in an entry: the move takes it out");
        }

        if (resumed is not null
            && (registryName is null
                || (!names.Contains(registryName) && !string.Equals(registryName, name, StringComparison.Ordinal))))
        {
            // Only the entry the stopped move wrote: one at this folder under a name the file never gave, and the person did
            // not type, is not known to be this checkout's, and is left for a person rather than taken. A run stopped after
            // writing the name given with --name is finished by the same command (review, round 22, PR #122).
            return Stop(
                $"this machine lists an agent at this folder as {Quoting.Quoted(registryName ?? resumed.Value.ToString())}, "
                + $"and its .mcp.json holds no {LaunchConfiguration.IdentityMember} and names "
                + (names.Count == 0 ? "no agent" : string.Join(", ", names))
                + ". Fix whichever is wrong by hand", identity);
        }

        if (resumed is not null)
        {
            notes.Add($"takes this machine's existing entry for this folder, {identity}, and gives .mcp.json that identity");
        }

        if (registryName is not null)
        {
            names.Add(registryName);
        }

        string chosen;

        if (name is not null)
        {
            chosen = name;
        }
        else if (names.Count == 1)
        {
            chosen = names.Min!;
        }
        else if (names.Count == 0)
        {
            return Stop("its entries name no agent, so the move cannot tell what it is called. Choose a name with --name",
                identity);
        }
        else
        {
            var where = string.Join(
                ", ", knownAs.Select(pair => $"{pair.Value} in {pair.Key}").Order(StringComparer.Ordinal));

            return Stop(
                $"has different names ({where}{(registryName is null ? string.Empty : $", {registryName} on this machine")}): "
                + "stopped, choose one with 'parley enroll <folder> --move --name <role>'", identity);
        }

        foreach (var (project, before) in knownAs.Where(pair => !string.Equals(pair.Value, chosen, StringComparison.Ordinal)))
        {
            notes.Add($"{project} knew it as {before}: it is renamed {chosen} there when it next attaches");
        }

        if (!declared.Known)
        {
            notes.Add($"will give .mcp.json the {LaunchConfiguration.IdentityMember} {identity}, which is what this agent is");
        }

        if (oldLine)
        {
            notes.Add("upgrades this machine's line for it in node.json, keeping its command");
        }

        var newText = Rewritten(launchText, root, servers, oldKeys, template!, declared.Known ? null : identity);

        return new RepositoryMove(
            workspace, MoveState.Movable, null, identity, oldKeys, chosen, inclusions, notes, rules, newText)
        {
            Chosen = name,
            ListedAs = listedAs,
        };
    }

    /// <summary>The role an old entry's agent name gives, or null when it is not one this machine can carry.</summary>
    /// <param name="agent">What the entry set.</param>
    /// <param name="machine">This machine's name.</param>
    /// <returns>The role.</returns>
    /// <remarks>An old entry set a role, and sometimes a whole name; a whole name for another machine is not this one's.</remarks>
    private static string? RoleOf(string agent, string machine)
    {
        var trimmed = agent.Trim();

        if (AgentName.IsRole(trimmed))
        {
            return trimmed is PersonSeat.Role or Facilitation.Role ? null : trimmed;
        }

        return AgentName.TryCreate(trimmed, out var whole)
            && string.Equals(whole.Machine, machine, StringComparison.OrdinalIgnoreCase)
            && whole.Role is not (PersonSeat.Role or Facilitation.Role)
                ? whole.Role
                : null;
    }

    /// <summary>Where an inclusion is reached, from the address an old entry gave.</summary>
    /// <param name="address">The entry's address, or null.</param>
    /// <param name="project">The project.</param>
    /// <param name="projects">The projects this machine describes.</param>
    /// <param name="broker">The address to record, or null when this machine's own project says where it is.</param>
    /// <returns>Null, or why the address cannot be carried.</returns>
    /// <remarks>
    /// <b>A project this machine describes is reached at its own address, and a second one is refused.</b> The node joins
    /// neither of two answers to one question (<c>MachineNode</c>), so carrying a second would leave the agent reached
    /// nowhere; the same address as this machine's is simply dropped.
    /// </remarks>
    private static string? Reached(
        string? address, ProjectName project, IReadOnlyList<ProjectSettings> projects, out string? broker)
    {
        broker = null;

        if (address is null)
        {
            return null;
        }

        string read;

        try
        {
            read = BrokerEndpoint.Read(_ => address);
        }
        catch (InvalidOperationException)
        {
            return $"its address for {project.Value} is more than a host and a port";
        }

        if (projects.FirstOrDefault(described => described.Name == project) is not { } here)
        {
            broker = read;

            return null;
        }

        string? local = null;

        try
        {
            local = string.IsNullOrWhiteSpace(here.Endpoint) ? null : BrokerEndpoint.Read(_ => here.Endpoint);
        }
        catch (InvalidOperationException)
        {
            // This machine's own address cannot be read: the two cannot be shown to agree.
        }

        return string.Equals(local, read, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"its file reaches {project.Value} at {Quoting.Flat(read)}, and this machine describes {project.Value} at "
              + $"{Quoting.Flat(here.Endpoint)}. Take the address out of the file, or remove the project here";
    }

    /// <summary>The file with its old entries replaced by one plain entry, everything else as it was.</summary>
    /// <param name="original">The file's text.</param>
    /// <param name="root">The file, parsed.</param>
    /// <param name="servers">Its servers.</param>
    /// <param name="oldKeys">Every Parley entry in it.</param>
    /// <param name="template">What each entry comes to once its membership is taken out.</param>
    /// <param name="minted">An identity to give a file that has none, or null.</param>
    /// <returns>The new text, with the original's line endings and its last line feed, or its absence.</returns>
    /// <remarks>
    /// The entry goes where the first old one was, so the diff a person reviews is the entries changing and nothing
    /// moving around them.
    /// </remarks>
    private static string Rewritten(
        string original, JsonObject root, JsonObject servers, IReadOnlyList<string> oldKeys, JsonObject template,
        AgentIdentity? minted)
    {
        var at = oldKeys.Select(key => servers.IndexOf(key)).Where(index => index >= 0).DefaultIfEmpty(servers.Count).Min();

        foreach (var key in oldKeys)
        {
            servers.Remove(key);
        }

        servers.Insert(Math.Min(at, servers.Count), LaunchConfiguration.EntryKey, template);

        if (minted is { } identity)
        {
            root[LaunchConfiguration.IdentityMember] = identity.ToString();
        }

        var text = root.ToJsonString(Written);

        if (original.TrimEnd(' ', '\t').EndsWith('\n'))
        {
            text += "\n";
        }

        return original.Contains("\r\n", StringComparison.Ordinal) ? text.ReplaceLineEndings("\r\n") : text;
    }

    /// <summary>Stops every repository that claims a name another one here, or another agent, already claims.</summary>
    /// <param name="plans">Every plan.</param>
    /// <param name="agents">The registry's agents.</param>
    /// <returns>The plans, with clashes stopped.</returns>
    /// <remarks>
    /// <b>Both are stopped, never the second only.</b> Which repository came first is the order a dictionary was walked
    /// in, and letting it decide would be choosing which checkout gets an agent's mail in every project.
    /// </remarks>
    private static IEnumerable<RepositoryMove> Clashes(IReadOnlyList<RepositoryMove> plans, JsonObject agents)
    {
        foreach (var plan in plans)
        {
            if (plan.State is not MoveState.Movable)
            {
                yield return plan;

                continue;
            }

            var others = plans
                .Where(other => !ReferenceEquals(other, plan) && other.State is MoveState.Movable or MoveState.Moved
                                && other.Identity != plan.Identity
                                && string.Equals(other.Name, plan.Name, StringComparison.Ordinal))
                .Select(other => Quoting.Flat(other.Workspace))
                .ToList();

            if (others.Count > 0)
            {
                yield return plan with
                {
                    State = MoveState.Stopped,
                    Stopped = $"{string.Join(", ", others)} also calls itself {Quoting.Quoted(plan.Name)} here: stopped, "
                              + "give one of them another name with 'parley enroll <folder> --move --name <role>'",
                };

                continue;
            }

            // A named agent here holding it, by the registry's own rule; old lines have no name to hold.
            if (Holder(agents, plan.Identity, plan.Name!) is { } at)
            {
                yield return plan with
                {
                    State = MoveState.Stopped,
                    Stopped = $"another agent on this machine is already called {Quoting.Quoted(plan.Name)}, at "
                              + $"{Quoting.Flat(at)}: stopped, choose another with 'parley enroll <folder> --move --name <role>'",
                };

                continue;
            }

            yield return plan;
        }
    }

    /// <summary>The entry a move stopped between its writes left for a checkout whose file holds no identity, or null.</summary>
    /// <param name="agents">The registry's agents.</param>
    /// <param name="workspace">The checkout.</param>
    /// <param name="listedAs">The identity the registry lists the checkout under, or null when it was named by hand.</param>
    /// <returns>That entry's identity, or null.</returns>
    /// <remarks>
    /// Only an entry this version wrote (a name or projects, never an old line), at this same folder, and only one: one
    /// agent is one checkout, so a second entry at the folder is a hand edit, and choosing between them would be choosing
    /// which agent this is.
    /// </remarks>
    private static AgentIdentity? Resumed(JsonObject agents, string workspace, AgentIdentity? listedAs)
    {
        AgentIdentity? found = null;

        foreach (var (key, value) in agents)
        {
            if (!AgentIdentity.TryRead(key, out var identity)
                || (listedAs is { } listed && identity != listed)
                || value is not JsonObject entry
                || !(entry.ContainsKey("name") || entry.ContainsKey("projects"))
                || entry["workspace"] is not JsonValue where
                || !where.TryGetValue<string>(out var path)
                || !LocalFolder.Same(path, workspace))
            {
                continue;
            }

            if (found is not null)
            {
                return null;
            }

            found = identity;
        }

        return found;
    }

    /// <summary>Where another named agent in the registry holding a name lives, or null.</summary>
    private static string? Holder(JsonObject agents, AgentIdentity identity, string name)
    {
        foreach (var (key, value) in agents)
        {
            if (string.Equals(key, identity.ToString(), StringComparison.Ordinal)
                || value is not JsonObject other
                || other["name"] is not JsonValue held
                || !held.TryGetValue<string>(out var text)
                || !string.Equals(text, name, StringComparison.Ordinal))
            {
                continue;
            }

            return other["workspace"] is JsonValue where && where.TryGetValue<string>(out var path) ? path : key;
        }

        return null;
    }

    /// <summary>Does one repository's move, deciding it again from what is on disk under the holds that write it.</summary>
    /// <returns>Null when it moved, or why it was left as it was.</returns>
    private static async Task<string?> ApplyAsync(
        RepositoryMove planned,
        string registryPath,
        IReadOnlyList<ProjectSettings> projects,
        SettingsFindings? home,
        string? clientState,
        CancellationToken cancellationToken,
        Func<string, Task>? betweenWrites,
        IReadOnlySet<ProjectName> unconfirmed,
        List<MovedInclusion> applied,
        StrongBox<bool> partWay)
    {
        var launchPath = Path.Combine(planned.Workspace, LaunchConfiguration.FileName);

        // The registry, then the file: the order every enrolment takes them in, so two runs never each hold half.
        using var registryHeld = await HoldAsync(registryPath, cancellationToken).ConfigureAwait(false);

        var registryText = registryHeld is null
            ? string.Empty
            : await Enrolment.ReadHeldAsync(registryHeld, cancellationToken).ConfigureAwait(false);

        // The reader's rule: a registry that is there and empty, or any shape the reader refuses, is not moved into and
        // written over (NodeCatalogue.Problem; review, round 9, PR #122). Only a file that is not there starts empty.
        if (NodeCatalogue.Problem(registryPath, registryHeld is null ? null : registryText) is { } unusable)
        {
            throw new InvalidDataException(unusable);
        }

        var node = registryHeld is null
            ? []
            : StrictJson.Parse(registryText) as JsonObject ?? throw new InvalidDataException($"{registryPath} is not an object");

        var agents = Enrolment.AgentsOf(node, registryPath);

        using var launchHeld = await HoldAsync(launchPath, cancellationToken).ConfigureAwait(false)
            ?? throw new IOException($"{launchPath} is no longer there");

        var launchText = await Enrolment.ReadHeldAsync(launchHeld, cancellationToken).ConfigureAwait(false);

        var plan = Plan(
            planned.Workspace,
            planned.ListedAs,
            agents,
            launchText,
            null,
            Repository(planned.Workspace, clientState),
            home,
            planned.Chosen,
            projects,
            NodeCatalogue.Machine,
            minted: planned.Identity);

        if (plan.Identity != planned.Identity)
        {
            return "its identity changed since the plan. Run the move again";
        }

        if (plan.State is not MoveState.Movable)
        {
            return plan.Stopped ?? "it changed since the plan, and is moved already";
        }

        if (!string.Equals(plan.Name, planned.Name, StringComparison.Ordinal))
        {
            return "its name changed since the plan. Run the move again";
        }

        // Only the addresses asked about may be recorded (FR-016). Re-planned under the hold, the file may now hold an address
        // nobody asked, added or changed since; recording it would undo the asking (review, lens 1, round 2, PR #122).
        if (plan.Inclusions.Any(now => now.Broker is not null
                && !planned.Inclusions.Any(asked => asked.Project == now.Project
                    && string.Equals(asked.Broker, now.Broker, StringComparison.Ordinal))))
        {
            return "its addresses changed since the plan. Run the move again";
        }

        // What the file held under the hold, for the run to report from rather than the first plan.
        applied.AddRange(plan.Inclusions);

        if (Holder(agents, plan.Identity, plan.Name!) is { } holder)
        {
            return $"another agent on this machine is already called {Quoting.Quoted(plan.Name)}, at {Quoting.Flat(holder)}";
        }

        var before = node.ToJsonString();
        var registryChanged = false;

        if (AgentsRegistry.Carry(agents, plan.Identity, plan.Name!, plan.Workspace) is { } refused)
        {
            return refused.TrimEnd('.');
        }

        foreach (var inclusion in plan.Inclusions)
        {
            // An inclusion the registry already holds is kept as it is: it is what a move stopped part-way already wrote,
            // or what a person changed since, and either way it is newer than the file.
            if (InProject(agents, plan.Identity, inclusion.Project))
            {
                continue;
            }

            // An address its broker did not confirm is not recorded (FR-016); the run says what to do instead.
            if (unconfirmed.Contains(inclusion.Project))
            {
                continue;
            }

            if (!AgentsRegistry.Include(agents, plan.Identity, inclusion.Project, inclusion.Broker))
            {
                return $"it could not be included in {inclusion.Project.Value}";
            }

            if (inclusion.Owns is { } owns && !AgentsRegistry.SetOwns(agents, plan.Identity, inclusion.Project, owns))
            {
                return $"its line in {inclusion.Project.Value} could not be recorded";
            }
        }

        if (!string.Equals(before, node.ToJsonString(), StringComparison.Ordinal))
        {
            var mark = registryHeld is not null && Enrolment.HeldHasByteOrderMark(registryHeld);
            var written = Shaped(node.ToJsonString(Written) + "\n", registryText);

            // The rule the other writer keeps, asked before either file is written: the registry first, then .mcp.json, so a
            // refusal here leaves both as they were. Two old checkouts with long lines made node.json too large to read, and
            // the lines were by then kept nowhere else (review, round 4, PR #122).
            try
            {
                Enrolment.RefuseTooLarge(registryPath, written, mark);
            }
            catch (RegistryTooLargeException tooLarge)
            {
                return OneSentence(tooLarge.Message).TrimEnd('.') + ". Its .mcp.json was left as it is";
            }

            ReplaceWhole(registryHeld, registryPath, written, mark);
            registryChanged = true;
        }

        try
        {
            // The seam a test stops the move at, inside the refusal, so a failure there is said as one of the file's.
            if (betweenWrites is not null)
            {
                await betweenWrites(plan.Workspace).ConfigureAwait(false);
            }

            ReplaceWhole(launchHeld, launchPath, plan.LaunchText!, Enrolment.HeldHasByteOrderMark(launchHeld));
        }
        catch (Exception failed) when (registryChanged && failed is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            partWay.Value = true;

            // Said as what happened: the registry holds the move and the file does not yet, which the same command finishes
            // (review, round 21, PR #122). "Left as it is" was untrue once the registry had changed.
            return $"this machine's registry was changed, but its .mcp.json could not be written ({OneSentence(failed.Message).TrimEnd('.')}): "
                   + "stopped, run the same command again to finish the move";
        }

        return null;
    }

    /// <summary>Asks each broker an old entry gave an address for whether it serves that project.</summary>
    /// <param name="plan">One repository's move.</param>
    /// <param name="cancellationToken">Stops the asking.</param>
    /// <returns>Each project whose address was not confirmed, the address, and why.</returns>
    /// <remarks>
    /// <para>
    /// <b>An address in a committed file is a claim, and FR-016 records an address only once that broker confirms it</b>
    /// (SPEC.md §4.1.2). Without this a pushed old-format file could add an off-machine broker to every machine that ran a
    /// bulk move (review, lens 2, PR #122). The broker is asked the way enrolment asks one a person typed
    /// (<see cref="Registering.UnreachableAsync"/>): by its person's seat, within its few seconds.
    /// </para>
    /// <para>
    /// The projects are asked at once, so a repository in several remote projects waits for the slowest, not their sum.
    /// </para>
    /// </remarks>
    private static async Task<IReadOnlyList<(ProjectName Project, string Address, string Why)>> ConfirmAddressesAsync(
        RepositoryMove plan, CancellationToken cancellationToken)
    {
        var asked = await Task.WhenAll(plan.Inclusions
            .Where(inclusion => inclusion.Broker is not null)
            .Select(async inclusion => (
                inclusion.Project,
                Address: inclusion.Broker!,
                Why: await Registering.UnreachableAsync(
                    inclusion.Broker!, inclusion.Project.Value, cancellationToken, confirm: true).ConfigureAwait(false))))
            .ConfigureAwait(false);

        return [.. asked.Where(each => each.Why is not null).Select(each => (each.Project, each.Address, each.Why!))];
    }

    /// <summary>Whether the registry already includes an agent in a project.</summary>
    private static bool InProject(JsonObject agents, AgentIdentity identity, ProjectName project) =>
        agents[identity.ToString()] is JsonObject agent
        && agent["projects"] is JsonObject projects
        && projects.ContainsKey(project.Value);

    /// <summary>A registry's new text in the line endings its old text had.</summary>
    private static string Shaped(string text, string original) =>
        original.Contains("\r\n", StringComparison.Ordinal) ? text.ReplaceLineEndings("\r\n") : text;

    /// <summary>Takes a file so no other writer can, while readers carry on and it can still be replaced whole.</summary>
    /// <param name="path">The file.</param>
    /// <param name="cancellationToken">Stops the waiting.</param>
    /// <returns>The handle, or null when the file is not there.</returns>
    /// <exception cref="IOException">Another program held it throughout.</exception>
    /// <exception cref="InvalidDataException">It is a link, or leads to another machine.</exception>
    /// <remarks>
    /// <para>
    /// <b>Shared rather than exclusive, and that is what lets the write be a rename.</b> Writers do not exclude each other by
    /// holding these files: every writer, the move for its whole run, holds the registry's lock file
    /// (<see cref="Enrolment.LockAsync"/>), which is never renamed. A reader shares everything, as this does, and a replace
    /// by rename is allowed past both; an exclusive handle here would refuse the rename itself.
    /// </para>
    /// <para>
    /// A link is refused, as a launch configuration about to be written has always been: replacing it would write
    /// wherever it points.
    /// </para>
    /// </remarks>
    private static async Task<FileStream?> HoldAsync(string path, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var (status, stream) = LocalOpen.File(path, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            switch (status)
            {
                case LocalOpenStatus.Opened:
                    return stream;
                case LocalOpenStatus.Missing:
                    return null;
                case LocalOpenStatus.Changed:
                    throw new InvalidDataException($"{path} is a link, and the move does not write through one");
                case LocalOpenStatus.OffThisMachine:
                    throw new InvalidDataException($"{path} leads to another machine, and Parley does not look up a path there");
                case LocalOpenStatus.NotAFile:
                    throw new IOException(LocalOpen.NotAFileProblem(path));
                case LocalOpenStatus.Busy when attempt < 40:
                    await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                    break;
                default:
                    throw new IOException($"{path} is held by another program, or could not be opened.");
            }
        }
    }

    /// <summary>Puts new text at a held file by writing beside it and renaming over it, so it is never half written.</summary>
    /// <param name="held">The file's hold, or null when there was no file.</param>
    /// <param name="path">The file.</param>
    /// <param name="text">What it holds from now on.</param>
    /// <param name="mark">Whether to start it with a byte-order mark, as it did before.</param>
    /// <remarks>
    /// <para>
    /// <b>Whole or not at all.</b> A move killed half way through a write in place would leave a repository's only record
    /// of what it was, or this machine's, as a truncated file every reader refuses. The pending file is a sibling, so the
    /// rename stays on one volume, and its name is unique per write, so two writers never commit each other's half.
    /// </para>
    /// <para>
    /// <see cref="File.Replace(string, string, string)"/> over an existing file, for the reason
    /// <c>ProjectFolder.Commit</c> measured: a plain move is refused while a reader holds the file, and a replace is not.
    /// The pending file is created through <see cref="LocalOpen.Create"/>, so a folder swapped for a link is not followed.
    /// </para>
    /// </remarks>
    private static void ReplaceWhole(FileStream? held, string path, string text, bool mark)
    {
        var body = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
        byte[] bytes = mark ? [0xEF, 0xBB, 0xBF, .. body] : body;

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));

        if (held is null && !string.IsNullOrEmpty(directory))
        {
            _ = Directory.CreateDirectory(directory);
        }

        LocalOpen.Publish(path, bytes, held);
    }

    /// <summary>The registry's agents, or null when the file is there and cannot be read as a registry.</summary>
    private static JsonObject? ReadRegistry(string path)
    {
        // A folder at the path is unreadable, never no file: the move said it was "already moved on another machine"
        // (review, round 9, PR #122).
        if (NodeCatalogue.Problem(path, null) is not null)
        {
            return null;
        }

        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            var text = StrictJson.ReadFile(path);

            // The reader's rule, so an empty file is unreadable here too, never a registry with nothing in it.
            if (NodeCatalogue.Problem(path, text) is not null)
            {
                return null;
            }

            return StrictJson.Parse(text) is JsonObject root ? Enrolment.AgentsOf(root, path) : null;
        }
        catch (Exception unreadable)
            when (unreadable is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>The command that applies this plan: the same folder and name it was asked with, and <c>--apply</c>.</summary>
    /// <param name="folder">The folder the move was asked for, or null for every one on this machine.</param>
    /// <param name="name">The name chosen with <c>--name</c>, or null.</param>
    /// <returns>The command, for a person to type.</returns>
    /// <remarks>
    /// The stop that asks for a name says to run the move again for that folder with <c>--name</c>; a plan that then said
    /// to run <c>parley enroll --move --apply</c> dropped both, and the person was stopped again (review, pass 2 of round
    /// 13, PR #122).
    /// </remarks>
    internal static string ApplyCommand(string? folder, string? name) =>
        "parley enroll"
        + (folder is null ? string.Empty : " " + ShellWord(folder, OperatingSystem.IsWindows()))
        + " --move"
        + (folder is not null && name is not null ? " --name " + ShellWord(name, OperatingSystem.IsWindows()) : string.Empty)
        + " --apply";

    /// <summary>One word of a command, as the platform's shell reads it back: quoted unless every character is safe.</summary>
    /// <param name="value">The word.</param>
    /// <param name="powerShell">Whether it is for PowerShell, Windows' shell, rather than a POSIX one.</param>
    /// <returns>The word, with each control or format character shown as <c>?</c>, quoted when it needs to be.</returns>
    /// <remarks>
    /// A folder is somebody's, and may hold a space, a quote, a <c>$</c> or a semicolon; pasted as it is, the command did
    /// something else, or two things (review, round 15, PR #122). Single quotes take everything literally in both shells,
    /// so only the quote itself needs saying again: doubled in PowerShell, which also reads the typographic single quotes as
    /// quotes, and closed, escaped and reopened in a POSIX shell. Control characters are replaced one for one, never
    /// dropped, so the person sees where they were.
    /// </remarks>
    internal static string ShellWord(string value, bool powerShell)
    {
        ArgumentNullException.ThrowIfNull(value);

        var shown = new StringBuilder(value.Length);

        foreach (var rune in value.EnumerateRunes())
        {
            _ = PrintableLine.Breaks(rune) ? shown.Append('?') : shown.Append(rune.ToString());
        }

        var word = shown.ToString();

        // A backslash is a separator to PowerShell and an escape to a POSIX shell.
        if (word.Length > 0 && word.All(c => char.IsAsciiLetterOrDigit(c)
                || c is '/' or '.' or '_' or '-' or ':' or '+' or ',' or '@' or '='
                || (c == '\\' && powerShell)))
        {
            return word;
        }

        if (!powerShell)
        {
            return "'" + word.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
        }

        var quoted = new StringBuilder(word.Length + 2).Append('\'');

        foreach (var c in word)
        {
            _ = c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B' ? quoted.Append(c).Append(c) : quoted.Append(c);
        }

        return quoted.Append('\'').ToString();
    }

    /// <summary>What one repository's own client settings, and this folder's entry in the person's client state, say.</summary>
    /// <param name="workspace">The checkout.</param>
    /// <param name="clientState">The person's <c>~/.claude.json</c>, or null to look at none.</param>
    /// <returns>Every finding across its <c>.claude/settings*.json</c>, and a stop that folder entry makes.</returns>
    /// <remarks>
    /// <b>The folder's entry turns <c>parley</c> off as surely as a settings file</b>, and Claude Code records a person's
    /// refusals there. An entry refusing <c>parley</c> beside an approved old name moved into an agent switched off, so the
    /// move stops on it as it does on a settings file and as the upgrade guide says (review, pass 2 of round 13, PR #122).
    /// </remarks>
    private static SettingsFindings Repository(string workspace, string? clientState)
    {
        var own = Repository(workspace);

        return own.Stops is null && FolderEntryStops(workspace, clientState) is { } stops ? own with { Stops = stops } : own;
    }

    /// <summary>Why this folder's entry in the person's client state stops the move, or null when it does not.</summary>
    /// <param name="workspace">The checkout.</param>
    /// <param name="clientState">The person's <c>~/.claude.json</c>, or null.</param>
    /// <returns>The stop, or null.</returns>
    /// <remarks>A file that cannot be read cleanly stops nothing here: the approvals' own line says it was left as it is.</remarks>
    private static string? FolderEntryStops(string workspace, string? clientState)
    {
        if (string.IsNullOrWhiteSpace(clientState))
        {
            return null;
        }

        try
        {
            var (status, text) = LocalOpen.ReadText(clientState, json: true);

            if (status != LocalOpenStatus.Opened || string.IsNullOrWhiteSpace(text)
                || StrictJson.Parse(text) is not JsonObject { } root || root["projects"] is not JsonObject projects)
            {
                return null;
            }

            // Every entry that is this folder, however Claude Code spelled its key: one of them refusing parley is enough.
            var refuses = projects
                .Where(pair => LocalFolder.Same(pair.Key, workspace))
                .Select(pair => pair.Value)
                .OfType<JsonObject>()
                .Any(entry => entry["disabledMcpjsonServers"] is JsonArray refused
                    && refused.Any(server => server is JsonValue value && value.TryGetValue<string>(out var named)
                        && string.Equals(named, LaunchConfiguration.EntryKey, StringComparison.Ordinal)));

            return refuses
                ? $"{Quoting.Flat(clientState)} (this folder's entry) disables the {LaunchConfiguration.EntryKey} server, so "
                  + "the moved entry would never start. Take it out of disabledMcpjsonServers first"
                : null;
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>What one repository's own client settings say about old rules.</summary>
    /// <param name="workspace">The checkout.</param>
    /// <returns>Every finding across its <c>.claude/settings*.json</c>.</returns>
    private static SettingsFindings Repository(string workspace)
    {
        var folder = Path.Combine(workspace, ".claude");

        if (LocalOpen.Folder(folder) != LocalOpenStatus.Opened)
        {
            return SettingsFindings.None;
        }

        string[] files;

        try
        {
            files = [.. Directory.EnumerateFiles(folder, "settings*.json").Order(StringComparer.Ordinal)];
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return new SettingsFindings([$"check {Quoting.Flat(folder)} for mcp__parley- rules by hand: it could not be listed"], null);
        }

        var rules = new List<string>();
        string? stops = null;

        foreach (var file in files)
        {
            // Claude Code records approvals in settings.local.json, and the move renames them there (RenameApprovals), so
            // that file is not reported for them.
            var found = ReadSettings(
                file,
                Path.Combine(".claude", Path.GetFileName(file)),
                approvalsRenamed: string.Equals(Path.GetFileName(file), Path.GetFileName(LocalSettings), StringComparison.Ordinal));

            rules.AddRange(found.Rules);
            stops ??= found.Stops;
        }

        return new SettingsFindings(rules, stops);
    }

    /// <summary>What one client settings file says about old rules.</summary>
    /// <param name="path">The file.</param>
    /// <param name="shown">How to name it to the person, or null for its path.</param>
    /// <returns>What to report, and why the move must stop, if it must.</returns>
    /// <param name="approvalsRenamed">Whether the move renames this file's server approvals, so they are not reported.</param>
    private static SettingsFindings ReadSettings(string path, string? shown = null, bool approvalsRenamed = false)
    {
        var named = Quoting.Flat(shown ?? path);
        string? text;

        try
        {
            text = LocalOpen.ReadText(path, json: true).Text;
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or JsonException)
        {
            return new SettingsFindings([$"check {named} for mcp__parley- rules by hand: it could not be read"], null);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return SettingsFindings.None;
        }

        JsonObject root;

        try
        {
            if (StrictJson.Parse(text) is not JsonObject parsed)
            {
                return SettingsFindings.None;
            }

            root = parsed;
        }
        catch (JsonException)
        {
            return new SettingsFindings([$"check {named} for mcp__parley- rules by hand: it is not readable JSON"], null);
        }

        return Settings.Find(root, named, approvalsRenamed);
    }

    private static string OneSentence(string reason) => reason.TrimEnd().TrimEnd('.') + ".";

    // A reason that already says it stopped, and what to do, is said as it is; any other is told it was left alone.
    private static string Left(string? reason) =>
        reason is not null && reason.Contains(": stopped", StringComparison.Ordinal)
            ? reason
            : $"{reason?.TrimEnd('.')}: left as it is";

    /// <summary>One repository's lines in the plan.</summary>
    private static string Describe(RepositoryMove plan)
    {
        var text = new StringBuilder();
        var where = Quoting.Flat(plan.Workspace);

        switch (plan.State)
        {
            case MoveState.Moved:
                text.Append(where).Append("  already moved");
                break;
            case MoveState.Stopped:
                text.Append(where).Append("  ").Append(Left(plan.Stopped));
                break;
            default:
                text.Append(where).Append("  ").Append(string.Join(", ", plan.OldKeys)).Append(" -> one entry");

                var projects = plan.Inclusions.Select(inclusion => inclusion.Project.Value).ToList();
                var lines = plan.Inclusions.Count(inclusion => inclusion.Owns is not null);

                text.Append("\n    records: ").Append(plan.Name).Append(projects.Count switch
                {
                    0 => ", in no project",
                    _ => ", in " + And(projects),
                });

                if (projects.Count > 0)
                {
                    text.Append(lines switch
                    {
                        0 => ", with no line yet",
                        1 when projects.Count == 1 => ", with its line",
                        _ when lines == projects.Count => ", with their lines",
                        _ => $", with {lines} of {projects.Count} lines",
                    });
                }

                foreach (var note in plan.Notes)
                {
                    text.Append("\n    ").Append(note);
                }

                text.Append("\n    will edit: .mcp.json (uncommitted until you commit it)");

                foreach (var approval in plan.Approvals)
                {
                    text.Append("\n    ").Append(approval);
                }

                break;
        }

        foreach (var rule in plan.Rules)
        {
            text.Append("\n    you must: ").Append(rule);
        }

        return text.ToString();
    }

    private static string And(IReadOnlyList<string> items) =>
        items.Count == 1 ? items[0] : string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1];
}

/// <summary>Where one repository stands with the move.</summary>
internal enum MoveState
{
    /// <summary>Already holds one plain entry, and this machine has its record.</summary>
    Moved,

    /// <summary>Can move.</summary>
    Movable,

    /// <summary>Left as it is, for the reason given.</summary>
    Stopped,
}

/// <summary>One inclusion the move carries from an old entry.</summary>
/// <param name="Project">The project.</param>
/// <param name="Owns">The agent's line there, or null.</param>
/// <param name="Broker">The address it is reached at, or null when this machine's own project says.</param>
internal sealed record MovedInclusion(ProjectName Project, string? Owns, string? Broker);

/// <summary>What the move does for one repository, or why it does not.</summary>
/// <param name="Workspace">The checkout.</param>
/// <param name="State">Where it stands.</param>
/// <param name="Stopped">Why it is left as it is, when it is.</param>
/// <param name="Identity">Which agent it is, or the default when its file could not say.</param>
/// <param name="OldKeys">Every Parley entry its file holds, which become one.</param>
/// <param name="Name">What this machine will call it.</param>
/// <param name="Inclusions">The projects it is carried into.</param>
/// <param name="Notes">What else a person should know before applying it.</param>
/// <param name="Rules">Every permission rule or approval a person has to write again.</param>
/// <param name="LaunchText">The file's new text, or null when it is not rewritten.</param>
internal sealed record RepositoryMove(
    string Workspace,
    MoveState State,
    string? Stopped,
    AgentIdentity Identity,
    IReadOnlyList<string> OldKeys,
    string? Name,
    IReadOnlyList<MovedInclusion> Inclusions,
    IReadOnlyList<string> Notes,
    IReadOnlyList<string> Rules,
    string? LaunchText)
{
    /// <summary>The name a person chose for it, carried to the apply so it decides the same way.</summary>
    public string? Chosen { get; init; }

    /// <summary>The identity this machine's registry listed it under when it was planned, or null when it was named by hand.</summary>
    public AgentIdentity? ListedAs { get; init; }

    /// <summary>What the move would do to its server approvals, or why a file holding them is left as it is.</summary>
    public IReadOnlyList<string> Approvals { get; init; } = [];
}

/// <summary>What client settings say about rules and approvals naming old entries.</summary>
/// <param name="Rules">What a person has to write again, one sentence each.</param>
/// <param name="Stops">Why the move must not go ahead, or null.</param>
internal sealed record SettingsFindings(IReadOnlyList<string> Rules, string? Stops)
{
    /// <summary>Nothing found.</summary>
    public static SettingsFindings None { get; } = new([], null);
}

/// <summary>Reads a client settings file for rules and approvals that name an old entry.</summary>
/// <remarks>
/// <b>Read and never written here.</b> What the person allowed an agent to do is theirs; the move says what stops matching
/// and what to write in its place (research R1). Server approvals are the exception, renamed by <c>Move.RenameApprovals</c>
/// where Claude Code records them.
/// </remarks>
internal static class Settings
{
    private const string RulePrefix = "mcp__";

    /// <summary>What a settings file says.</summary>
    /// <param name="root">The file.</param>
    /// <param name="named">How to name it in a sentence.</param>
    /// <param name="approvalsRenamed">
    /// Whether the move renames this file's server approvals itself (<c>Move.RenameApprovals</c>), so an old name in them
    /// is not something the person has to write again.
    /// </param>
    /// <returns>The findings.</returns>
    public static SettingsFindings Find(JsonObject root, string named, bool approvalsRenamed = false)
    {
        ArgumentNullException.ThrowIfNull(root);

        var rules = new List<string>();
        string? stops = null;

        if (root["permissions"] is JsonObject permissions)
        {
            foreach (var list in new[] { "allow", "ask", "deny" })
            {
                foreach (var rule in Strings(permissions[list]))
                {
                    if (Renamed(rule) is not { } now)
                    {
                        continue;
                    }

                    rules.Add(list switch
                    {
                        "allow" => $"re-allow {Quoting.Flat(rule)} in {named} as {Quoting.Flat(now)}",
                        "deny" => $"re-deny {Quoting.Flat(rule)} in {named} as {Quoting.Flat(now)}",
                        _ => $"rewrite {Quoting.Flat(rule)} in {named}'s ask list as {Quoting.Flat(now)}",
                    });
                }
            }
        }

        foreach (var server in Strings(root["enabledMcpjsonServers"]))
        {
            if (!approvalsRenamed && LaunchConfiguration.ProjectOfOldKey(server) is not null)
            {
                rules.Add(
                    $"approve the {LaunchConfiguration.EntryKey} server in {named}, which lists {Quoting.Flat(server)} in "
                    + "enabledMcpjsonServers");
            }
        }

        foreach (var server in Strings(root["disabledMcpjsonServers"]))
        {
            if (string.Equals(server, LaunchConfiguration.EntryKey, StringComparison.Ordinal))
            {
                stops ??= $"{named} disables the {LaunchConfiguration.EntryKey} server, so the moved entry would never "
                          + "start. Take it out of disabledMcpjsonServers first";
            }
            else if (!approvalsRenamed && LaunchConfiguration.ProjectOfOldKey(server) is not null)
            {
                rules.Add(
                    $"check {Quoting.Flat(server)} in {named}'s disabledMcpjsonServers, which matches nothing once moved");
            }
        }

        return new SettingsFindings(rules, stops);
    }

    /// <summary>A rule naming an old entry, written for the one entry, or null when it names none.</summary>
    /// <param name="rule">The rule.</param>
    /// <returns>The rule as it is to be written now.</returns>
    internal static string? Renamed(string rule)
    {
        if (!rule.StartsWith(RulePrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var rest = rule[RulePrefix.Length..];
        var end = rest.IndexOf("__", StringComparison.Ordinal);
        var server = end < 0 ? rest : rest[..end];

        return LaunchConfiguration.ProjectOfOldKey(server) is null
            ? null
            : RulePrefix + LaunchConfiguration.EntryKey + (end < 0 ? string.Empty : rest[end..]);
    }

    private static IEnumerable<string> Strings(JsonNode? node) =>
        node is JsonArray array
            ? array.OfType<JsonValue>().Select(value => value.TryGetValue<string>(out var text) ? text : null).OfType<string>()
            : [];
}
