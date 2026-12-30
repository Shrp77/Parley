using System.Text.Json;
using System.Text.Json.Nodes;
using Parley.Configuration;
using Parley.Core;

namespace Parley.Setup;

/// <summary>
/// <c>parley enroll</c>: enrols checkouts in this machine's Agents registry, includes them in projects, and renames,
/// withdraws and forgets them (SPEC.md §4.1.2).
/// </summary>
/// <remarks>
/// <para>
/// <b>Enrolling and including are two acts.</b> Enrolling gives a checkout one name on this machine and puts it in the
/// registry, naming no project. Including it in a project is a separate small act that asks for nothing the registry
/// already holds, so a second project costs one line and no second name (the owner's request of 2026-10-31).
/// <c>--into</c> does both in one command, so the one-project case stays one command.
/// </para>
/// <para>
/// <b>The repository is told only which agent it is.</b> Its <c>.mcp.json</c> gains an identity and one plain
/// <c>parley</c> entry when it has none, and nothing else; everything that differs between machines or projects is in
/// the registry. Enrolling it again, on this machine or another, changes nothing else in the repository, except that
/// the <c>.parley</c> files and the line pointing to <c>.parley/peers.md</c> are written if they are missing.
/// </para>
/// <para>
/// <b>It is here rather than in a script beside the plugin because .NET is the only runtime a
/// deployment already has.</b> Nothing is a Parley agent without <c>parley-mcp</c> on PATH, and
/// that arrives through <c>dotnet tool install</c>.
/// </para>
/// </remarks>
public static class EnrollCommand
{
    /// <summary>What is said of an agent that an act other than the person's own start found stopped, and left so (SPEC.md §14).</summary>
    public const string LeftStopped = "You stopped it, so it was not started, and it stays stopped until you start it.";

    private const int Usage = 64;          // EX_USAGE
    private const int Config = 78;         // EX_CONFIG
    private const int IoError = 74;        // EX_IOERR
    private const int Busy = 75;           // EX_TEMPFAIL: another run holds the machine's gate or the registry's lock

    // Marks a refusal from this machine's Agents registry, which is said apart from a file that cannot be merged into.
    private const string RegistryRefused = "parley.registry-refused";

    private const string NameOption = "--name";
    private const string CommandOption = "--command";
    private const string IntoOption = "--into";
    private const string LeaveOption = "--leave";
    private const string RenameOption = "--rename";
    private const string ForgetOption = "--forget";

    /// <summary>The options only <c>enroll</c> takes, which the command line lets through to it.</summary>
    /// <remarks>
    /// Read here, by the command that owns them, so the entry point refuses every other option starting with a hyphen and
    /// still lets these arrive. Each takes a value.
    /// </remarks>
    public static IReadOnlyCollection<string> OwnOptions { get; } =
        [NameOption, CommandOption, IntoOption, LeaveOption, RenameOption, ForgetOption];

    /// <summary>What <c>parley enroll</c> takes, as its usage says it.</summary>
    public const string Grammar =
        "parley enroll <folder> [--name <role>] [--command <cmd>]\n" +
        "                                             enrol a checkout on this machine, in no project\n" +
        "parley enroll <folder> --into <project> [--command <cmd>]\n" +
        "                                             include it in a project, enrolling it first if need be\n" +
        "              [--broker <address>]           one reached only by address, once its broker says it is that project\n" +
        "parley enroll <folder> --leave <project>     take this machine's agent out of one project\n" +
        "parley enroll --rename <folder> --name <role>  give it a new name here, from its next start\n" +
        "parley enroll --forget <folder>              remove it from this machine's registry; refused\n" +
        "                                             while it is still in a project\n" +
        "parley enroll <folder of checkouts> [--into <project>] [--command <cmd>] [--all|--none]\n" +
        "                                             find the repositories in it and tick the ones to enrol\n" +
        "              [--describe]                   say what would change, and change nothing\n" +
        "parley enroll --move [--apply]               carry this machine's old launch entries into its registry:\n" +
        "                                             the plan, and with --apply, doing it\n" +
        "parley enroll <folder> --move [--name <role>] [--apply]\n" +
        "                                             the same for one checkout, keeping the name given";

    /// <summary>
    /// Runs one enroll subcommand.
    /// </summary>
    /// <param name="arguments">The operands and the options in <see cref="OwnOptions"/>, in the order given.</param>
    /// <param name="selectAll">
    /// True or false to mark every repository found, skipping the picker; null to show it.
    /// </param>
    /// <param name="nodeConfig">
    /// This machine's Agents registry, as the entry point resolved it, and which input decided it.
    /// </param>
    /// <param name="output">Where to report what happened.</param>
    /// <param name="error">Where to report why it could not.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <param name="projects">The projects this machine names, which <c>--into</c> is resolved against.</param>
    /// <param name="manifestPath">
    /// The machine's root, whose lock is held for the length of the run so that two runs cannot
    /// interleave their reads and writes of the registry.
    /// </param>
    /// <param name="describe">
    /// Report what enrolling would change and change nothing.
    /// </param>
    /// <param name="broker">
    /// The address of the broker <c>--into</c> names, for a project this machine reaches by address and does not describe,
    /// or null. The broker is asked which project it serves before anything is recorded (FR-016), and the address is kept in
    /// that inclusion alone.
    /// </param>
    /// <param name="move">
    /// <c>--move</c>: plan carrying this machine's old launch entries into its Agents registry, for every checkout it lists
    /// or the one folder named, and change nothing unless <paramref name="apply"/> is also given.
    /// </param>
    /// <param name="apply"><c>--apply</c>: do the move the plan shows.</param>
    /// <param name="userSettings">
    /// The person's own client settings file, which the move reads for permission rules naming old entries, or null to read
    /// none.
    /// </param>
    /// <param name="clientState">
    /// The person's <c>~/.claude.json</c>, whose entry for each moved folder the move renames server approvals in, or null
    /// to look at none. Passed in, never found here, so a test never reaches the person's own.
    /// </param>
    /// <returns>The exit code.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    public static async Task<int> RunAsync(
        IReadOnlyList<string> arguments,
        bool? selectAll,
        Resolved nodeConfig,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default,
        IReadOnlyList<ProjectSettings>? projects = null,
        string? manifestPath = null,
        bool describe = false,
        string? broker = null,
        bool move = false,
        bool apply = false,
        string? userSettings = null,
        string? clientState = null)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(nodeConfig);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (Parse(arguments) is not { } parsed)
        {
            return await UsageAsync(error).ConfigureAwait(false);
        }

        var (folder, options) = parsed;

        options.TryGetValue(NameOption, out var name);
        options.TryGetValue(CommandOption, out var command);
        options.TryGetValue(IntoOption, out var into);
        options.TryGetValue(LeaveOption, out var leave);
        options.TryGetValue(RenameOption, out var rename);
        options.TryGetValue(ForgetOption, out var forget);

        if (move || apply)
        {
            // The move is its own act: it says what it would do to every checkout this machine lists and does it only when
            // asked again, so nothing that changes one checkout may ride along with it.
            if (!move
                || describe
                || selectAll is not null
                || broker is not null
                || command is not null
                || new[] { into, leave, rename, forget }.Any(act => act is not null)
                || (name is not null && folder is null))
            {
                await error.WriteLineAsync(
                    "--apply goes with --move, and --move takes only a folder, and --name for that folder.").ConfigureAwait(false);

                return await UsageAsync(error).ConfigureAwait(false);
            }

            return await Move.RunAsync(
                folder,
                name,
                apply,
                ResolveNodeConfig(nodeConfig.Value),
                projects ?? [],
                manifestPath,
                userSettings,
                output,
                error,
                cancellationToken,
                clientState: clientState).ConfigureAwait(false);
        }

        // One act per run. Each of these changes a different thing, and two in one line would be a run that did half of
        // what was asked whenever the second was refused.
        if (new[] { into, leave, rename, forget }.Count(act => act is not null) > 1)
        {
            await error.WriteLineAsync(
                "Name one of --into, --leave, --rename and --forget at a time.").ConfigureAwait(false);

            return await UsageAsync(error).ConfigureAwait(false);
        }

        if ((leave ?? rename ?? forget) is not null)
        {
            if (describe || selectAll is not null || command is not null)
            {
                await error.WriteLineAsync(
                    "--describe, --all, --none and --command go with enrolling, and change nothing about --leave, "
                    + "--rename or --forget.").ConfigureAwait(false);

                return Usage;
            }

            if (leave is not null)
            {
                return await LeaveAsync(folder, leave, nodeConfig, output, error, manifestPath, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (folder is not null || (rename is not null) != (name is not null) || (forget is not null && name is not null))
            {
                return await UsageAsync(error).ConfigureAwait(false);
            }

            return rename is not null
                ? await RenameAsync(rename, name!, nodeConfig, output, error, manifestPath, cancellationToken)
                    .ConfigureAwait(false)
                : await ForgetAsync(forget!, nodeConfig, output, error, manifestPath, cancellationToken)
                    .ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(folder))
        {
            return await UsageAsync(error).ConfigureAwait(false);
        }

        // A folder as it is typed, `.` among them, means the one it names from here; what is recorded is always whole.
        folder = Path.GetFullPath(folder);

        ProjectSettings? project = null;

        // A project of another computer that this one connects to needs no address: the connection holds it.
        if (into is not null && broker is null && !(projects ?? []).Any(one => string.Equals(one.Name.Value, into, StringComparison.Ordinal)))
        {
            if (!Connections.TryRead(Connections.Beside(ResolveNodeConfig(nodeConfig.Value)), out var connections, out var unread))
            {
                await error.WriteLineAsync(unread).ConfigureAwait(false);

                return Config;
            }

            var at = connections.SelectMany(one => one.Projects.Where(there => there.Name == into).Select(there => (one.Computer, there.Address))).ToList();

            if (at.Count > 1)
            {
                await error.WriteLineAsync(
                    $"{string.Join(" and ", at.Select(one => one.Computer))} each have a project called '{into}'. Say which one with --broker: "
                    + $"{string.Join(", ", at.Select(one => $"{one.Address} is on {one.Computer}"))}. All agents of this computer must be in the same one.").ConfigureAwait(false);

                return Config;
            }

            broker = at.Count == 1 ? at[0].Address : null;
        }

        if (broker is not null)
        {
            if (ByAddress(into, broker, projects ?? []) is not { } reached)
            {
                return await RefuseByAddressAsync(into, broker, projects ?? [], error).ConfigureAwait(false);
            }

            return await EnrollAsync(
                    folder, name, command, selectAll, describe, nodeConfig, output, error,
                    reached, manifestPath, cancellationToken, byAddress: reached.Endpoint)
                .ConfigureAwait(false);
        }

        if (into is not null && !ProjectResolution.TrySelect(into, projects ?? [], out project, out var unknown))
        {
            // This command takes an address for it, so it says so, with projects of this machine's own or none.
            await error.WriteLineAsync($"{unknown} {ProjectResolution.ByAddress}").ConfigureAwait(false);

            return Config;
        }

        return await EnrollAsync(
                folder, name, command, selectAll, describe, nodeConfig, output, error,
                project, manifestPath, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>The project an address reaches, before its broker has confirmed it, or null when it cannot be one.</summary>
    /// <param name="into">The project named with <c>--into</c>.</param>
    /// <param name="broker">The address given.</param>
    /// <param name="projects">The projects this machine describes.</param>
    /// <returns>The project at that address, or null.</returns>
    /// <remarks>
    /// A project this machine describes is never reached by address: its own file says where it is, and a second address
    /// for it would leave two answers to one question (the node keeps to its own, <c>MachineNode</c>).
    /// </remarks>
    private static ProjectSettings? ByAddress(string? into, string broker, IReadOnlyList<ProjectSettings> projects)
    {
        if (into is null
            || !ProjectName.TryCreate(into, out var named)
            || projects.Any(p => string.Equals(p.Name.Value, into, StringComparison.Ordinal)))
        {
            return null;
        }

        try
        {
            return new ProjectSettings(named, string.Empty, BrokerEndpoint.Read(_ => broker), null);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>What to do when the broker at the end of a connection does not answer.</summary>
    /// <param name="registry">This machine's Agents registry, beside which the connections are.</param>
    /// <param name="address">The address the project is reached at.</param>
    /// <returns>What to do, or null when no connection has that address.</returns>
    private static string? ByConnection(string registry, string address) =>
        Connections.ComputerAt(registry, address) is { } there
            ? $"It is on {there}: the connection to it is not open, or Parley there is not running. Parley on this computer keeps the "
                + "connection open. If it is not running, start it with `parley broker start`, or on a computer that has no broker with "
                + "`parley autostart install --agent-only --hidden`."
            : null;

    /// <summary>Says why an address cannot be enrolled into, and refuses.</summary>
    /// <param name="into">The project named with <c>--into</c>.</param>
    /// <param name="broker">The address given.</param>
    /// <param name="projects">The projects this machine describes.</param>
    /// <param name="error">Where to say it.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RefuseByAddressAsync(
        string? into, string broker, IReadOnlyList<ProjectSettings> projects, TextWriter error)
    {
        string why;

        if (into is null)
        {
            why = "--broker names where a project is, and goes with --into <project>, which names it.";
        }
        else if (!ProjectName.TryCreate(into, out _))
        {
            why = $"'{into}' is not a project name.";
        }
        else if (projects.Any(p => string.Equals(p.Name.Value, into, StringComparison.Ordinal)))
        {
            why = $"This machine describes '{into}', so it is reached at its own address. Leave out --broker.";
        }
        else
        {
            try
            {
                _ = BrokerEndpoint.Read(_ => broker);
                why = $"'{broker}' cannot be used as the address of '{into}'.";
            }
            catch (InvalidOperationException invalid)
            {
                why = invalid.Message;
            }
        }

        await error.WriteLineAsync(why).ConfigureAwait(false);

        return into is null ? Usage : Config;
    }

    /// <summary>The folder and the options a command line gives, or null when it is not one this reads.</summary>
    /// <param name="arguments">What followed the verb.</param>
    /// <returns>The one operand, or null, and each option's value.</returns>
    /// <remarks>
    /// <b>Every option takes a value and none is given twice.</b> A value missing or repeated is refused rather than
    /// read as the next word or as the last one given, because either reading acts on something the person did not name.
    /// </remarks>
    private static (string? Folder, Dictionary<string, string> Options)? Parse(IReadOnlyList<string> arguments)
    {
        string? folder = null;
        var options = new Dictionary<string, string>(StringComparer.Ordinal);

        for (var i = 0; i < arguments.Count; i++)
        {
            var word = arguments[i];

            if (OwnOptions.Contains(word))
            {
                if (i + 1 >= arguments.Count
                    || OwnOptions.Contains(arguments[i + 1])
                    || string.IsNullOrWhiteSpace(arguments[i + 1])
                    || !options.TryAdd(word, arguments[i + 1]))
                {
                    return null;
                }

                i++;
            }
            else if (folder is null)
            {
                folder = word;
            }
            else
            {
                return null;
            }
        }

        return (folder, options);
    }

    private static async Task<int> UsageAsync(TextWriter error)
    {
        await error.WriteLineAsync(
            Grammar + "\n\n" +
            "Enrolling a checkout is the consent to start it: a peer's request in a project it is in can start\n" +
            "it with nobody watching. The count is named before anything is written."
            ).ConfigureAwait(false);

        return Usage;
    }

    /// <summary>
    /// Enrols one checkout, or the repositories in a folder of them, and includes them in a project when one is named.
    /// </summary>
    /// <param name="folder">A checkout, or the directory holding several.</param>
    /// <param name="name">The name to enrol one checkout under, or null for the one it has or one from its folder.</param>
    /// <param name="command">The launch command to record for the enrolment, or null to keep the one held or the default.</param>
    /// <param name="selectAll">True for all, false for none, null to offer a picker.</param>
    /// <param name="describe">Report what would be configured and change nothing.</param>
    /// <param name="nodeConfig">This machine's registry, as the entry point resolved it.</param>
    /// <param name="output">Where to report what happened.</param>
    /// <param name="error">Where to report why it could not.</param>
    /// <param name="project">The project to include them in, or null.</param>
    /// <param name="projectManifest">The machine's root, so the gate can be held across the run.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <param name="byAddress">The address the project is reached at, when it is reached by address, or null.</param>
    /// <returns>The exit code.</returns>
    /// <remarks>
    /// <b>A folder holding <c>.git</c> is one checkout; any other folder is a folder of them.</b> The second is the bulk
    /// enrolment the terminal and the web console also offer, and the picker chooses among what it finds.
    /// </remarks>
    private static async Task<int> EnrollAsync(
        string folder,
        string? name,
        string? command,
        bool? selectAll,
        bool describe,
        Resolved nodeConfig,
        TextWriter output,
        TextWriter error,
        ProjectSettings? project,
        string? projectManifest,
        CancellationToken cancellationToken,
        string? byAddress = null)
    {
        if (!LocalOpen.FolderThere(folder))
        {
            await error.WriteLineAsync($"{folder} is not a directory.").ConfigureAwait(false);

            return Usage;
        }

        var registryPath = ResolveNodeConfig(nodeConfig.Value);

        if (IsACheckout(folder))
        {
            if (selectAll is not null)
            {
                await error.WriteLineAsync(
                    $"--all and --none choose among the repositories in a folder, and {folder} is one repository.")
                    .ConfigureAwait(false);

                return Usage;
            }

            var found = Row(folder, RegistryNames(registryPath));

            var one = (name is null ? found : found with { Agent = name }) with { Enroll = true, Command = command };

            return await ConfigureAsync(
                [one], source: folder, write: !describe, nodeConfig, output, error,
                project, projectManifest, cancellationToken, byAddress: byAddress).ConfigureAwait(false);
        }

        if (name is not null)
        {
            await error.WriteLineAsync(
                $"--name names one checkout, and {folder} is not one: it holds no .git. Name the checkout itself.")
                .ConfigureAwait(false);

            return Usage;
        }

        var entries = Discover(folder, registryPath);

        if (entries.Count == 0)
        {
            await error.WriteLineAsync($"No git repositories directly under {folder}.").ConfigureAwait(false);

            return Usage;
        }

        var chosen = await ChooseAsync(entries, selectAll, output, error).ConfigureAwait(false);

        if (chosen is null)
        {
            await output.WriteLineAsync("Cancelled. Nothing was configured.").ConfigureAwait(false);

            return 0;
        }

        if (chosen.All(e => !e.Enroll))
        {
            await error.WriteLineAsync(
                $"No repositories chosen under {folder}. Nothing was configured.").ConfigureAwait(false);

            return Config;
        }

        if (command is not null)
        {
            chosen = [.. chosen.Select(e => e.Enroll ? e with { Command = command } : e)];
        }

        return await ConfigureAsync(
            chosen,
            source: folder,
            write: !describe,
            nodeConfig,
            output,
            error,
            project,
            projectManifest,
            cancellationToken,
            byAddress: byAddress).ConfigureAwait(false);
    }

    /// <summary>The git repositories directly under a directory, for a surface to offer.</summary>
    /// <param name="root">The directory holding the checkouts.</param>
    /// <param name="registryPath">
    /// This machine's Agents registry, so a checkout already enrolled is offered under the name it has; null to offer
    /// every checkout under a name from its folder.
    /// </param>
    /// <returns>One row per repository, in a stable order, none of them ticked.</returns>
    /// <remarks>
    /// <b>Public so that the terminal can draw the picker and still enrol through this command.</b> The
    /// alternative is the terminal finding repositories itself, which would be a second
    /// implementation of the rule for what counts as one — and that rule decides which names end up
    /// on a roster no agent will ever answer to. What a surface supplies is the choosing; what is
    /// written stays this command's.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="root"/> is null.</exception>
    public static IReadOnlyList<EnrollmentEntry> Find(string root, string? registryPath = null)
    {
        ArgumentNullException.ThrowIfNull(root);

        // Never looked into when it, or a link along it, leads off this machine: the lookup alone would offer the
        // person's sign-in there (OffMachineLinks).
        return LocalOpen.Folder(root) == LocalOpenStatus.Opened ? Discover(root, registryPath) : [];
    }

    /// <summary>Enrols repositories a surface has already chosen, and includes them in a project when one is given.</summary>
    /// <param name="chosen">The rows, with <c>Enroll</c> set on the ones to enrol.</param>
    /// <param name="describe">Report what would be configured and change nothing.</param>
    /// <param name="nodeConfig">This machine's registry, as the caller resolved it.</param>
    /// <param name="output">Where to report what happened.</param>
    /// <param name="error">Where to report why it could not.</param>
    /// <param name="project">The project to include them in, or null to enrol them in none.</param>
    /// <param name="manifestPath">The machine's root, so the gate is held across the run.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <param name="outcome">
    /// Filled in with who was enrolled and who registered, for a surface that says so in its own words
    /// rather than reprinting <paramref name="output"/>. Null when the caller wants only the text.
    /// </param>
    /// <returns>The exit code.</returns>
    /// <remarks>
    /// <para>
    /// The other half of <see cref="Find"/>: a surface that drew its own picker hands the rows back and this writes them.
    /// </para>
    /// <para>
    /// <b>Picking an agent from the registry is this same act.</b> A surface that offers an enrolled agent for a project
    /// hands back the row <see cref="Registered"/> gave it; enrolling an agent already enrolled changes nothing but its
    /// inclusion and the <c>.parley</c> files or pointer line it is missing, so there is one implementation of including, and it is this one.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    public static async Task<int> EnrolAsync(
        IReadOnlyList<EnrollmentEntry> chosen,
        bool describe,
        Resolved nodeConfig,
        TextWriter output,
        TextWriter error,
        ProjectSettings? project = null,
        string? manifestPath = null,
        CancellationToken cancellationToken = default,
        EnrolmentOutcome? outcome = null)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        ArgumentNullException.ThrowIfNull(nodeConfig);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        // The consent is granted in `ConfigureAsync`, where this and the command line's own picker
        // both arrive. See the note there.
        return await ConfigureAsync(
            chosen,
            source: "the repositories chosen",
            write: !describe,
            nodeConfig,
            output,
            error,
            project,
            manifestPath,
            cancellationToken,
            outcome).ConfigureAwait(false);
    }

    /// <summary>The agents this machine's registry holds, as rows a surface can offer for a project.</summary>
    /// <param name="registryPath">This machine's Agents registry.</param>
    /// <returns>One row per enrolled agent, by name, and one per entry that cannot be used, saying why.</returns>
    /// <remarks>
    /// <para>
    /// <b>What a surface picks from when a person includes an agent in a project.</b> Each usable row carries the name
    /// and folder the registry holds, so nothing is asked again; handed to <see cref="EnrolAsync"/> it includes the agent
    /// and changes nothing in the repository, except that the <c>.parley</c> files and the line pointing to
    /// <c>.parley/peers.md</c> are written if they are missing.
    /// </para>
    /// <para>
    /// <b>An entry that cannot be used is a row, never a gap.</b> A bad name, an entry not yet moved or a hand edit is
    /// shown with its identity and its problem, so a person looking for an agent that is missing from the list is told
    /// why rather than left to guess.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="registryPath"/> is blank.</exception>
    public static IReadOnlyList<RegisteredAgent> Registered(string registryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(registryPath);

        if (!NodeCatalogue.TryReadFrom(registryPath, out var registry, out var problem))
        {
            return [new RegisteredAgent(null, default, null, [], $"{registryPath} could not be read: {problem}")];
        }

        var rows = new List<RegisteredAgent>();

        foreach (var identity in registry.Identities)
        {
            var workspace = registry.WorkspaceFor(identity);

            rows.Add(new RegisteredAgent(
                workspace is { Length: > 0 }
                    ? new EnrollmentEntry(workspace, registry.NameOf(identity)!, null, Unattended: true) { Enroll = true }
                    : null,
                identity,
                registry.NameOf(identity),
                [.. registry.ProjectsOf(identity).Keys.Order(StringComparer.Ordinal)],
                workspace is { Length: > 0 } ? null : "It names no folder to start it in.")
            {
                Elsewhere = [.. registry.ProjectsOf(identity).Where(each => each.Value.Broker is not null).Select(each => each.Key)],
            });
        }

        foreach (var unusable in registry.Announceable(null).Unread)
        {
            rows.Add(new RegisteredAgent(null, unusable.Identity, null, [], unusable.Problem));
        }

        foreach (var key in registry.Unreadable)
        {
            rows.Add(new RegisteredAgent(null, default, null, [], $"Its key {Quoting.Quoted(key)} is not an identity."));
        }

        return [.. rows
            .OrderBy(row => row.Problem is null ? 0 : 1)
            .ThenBy(row => row.Name ?? row.Identity.ToString(), StringComparer.Ordinal)];
    }

    /// <summary>The agents on this machine a project of its own can include: usable, and not in it already.</summary>
    /// <param name="registered">This machine's registry, as <see cref="Registered"/> reads it.</param>
    /// <param name="project">The project's name.</param>
    /// <returns>The rows to offer, in the registry's order, each with whether its name is the only one of its kind.</returns>
    /// <remarks>
    /// The one rule every surface offers agents by, so the terminal's picker and the web console's Register dialog cannot
    /// come to offer different agents. Whether the name is unique is said here because a page that takes a ticked agent by
    /// name (<see cref="NameIsUnique"/>) cannot tell two of the same name apart.
    /// </remarks>
    public static IReadOnlyList<OfferedAgent> Offered(IReadOnlyList<RegisteredAgent> registered, string project)
    {
        ArgumentNullException.ThrowIfNull(registered);

        return [.. registered
            .Where(agent => agent.Row is not null && !agent.IsInOwn(project))
            .Select(agent => new OfferedAgent(agent, NameIsUnique(registered, agent.Name)))];
    }

    /// <summary>Whether exactly one entry in this machine's registry has this name.</summary>
    /// <param name="registered">This machine's registry, as <see cref="Registered"/> reads it.</param>
    /// <param name="name">The name.</param>
    /// <returns>True when one entry has it; false when none does or several do.</returns>
    /// <remarks>An agent found by its name alone is found only when this holds: two entries sharing one are told apart by
    /// identity, never by guessing.</remarks>
    public static bool NameIsUnique(IReadOnlyList<RegisteredAgent> registered, string? name)
    {
        ArgumentNullException.ThrowIfNull(registered);

        return name is not null && registered.Count(agent => string.Equals(agent.Name, name, StringComparison.Ordinal)) == 1;
    }

    /// <summary>Whether a folder is one checkout rather than a folder of them.</summary>
    /// <param name="folder">The folder.</param>
    /// <returns>True when it holds <c>.git</c>.</returns>
    private static bool IsACheckout(string folder) =>
        LocalOpen.Entry(Path.Combine(folder, ".git")) == LocalOpenStatus.Opened;

    /// <summary>The git repositories directly under a directory, as enrolment rows.</summary>
    /// <param name="root">The directory holding the checkouts.</param>
    /// <param name="registryPath">This machine's registry, or null.</param>
    /// <returns>One row per repository, in a stable order.</returns>
    /// <remarks>
    /// The one implementation of the rule for what counts as a repository, shared by the command
    /// line's picker and the surfaces that draw their own — and that rule is load-bearing, since
    /// anything it admits wrongly becomes a name on the roster no agent will ever answer to.
    /// </remarks>
    private static List<EnrollmentEntry> Discover(string root, string? registryPath)
    {
        var entries = new List<EnrollmentEntry>();
        var names = RegistryNames(registryPath);

        foreach (var directory in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
        {
            // A directory is a repository when git says so. Anything else under a folder of
            // checkouts is a build output, a scratch clone or somebody's notes, and enrolling it
            // would put a name on the roster that no agent will ever answer to. A child, or its .git or
            // .mcp.json, that is a link off this machine is passed over unread (OffMachineLinks).
            if (LocalOpen.Entry(Path.Combine(directory, ".git")) != LocalOpenStatus.Opened
                || LocalOpen.Entry(Path.Combine(directory, ".mcp.json")) == LocalOpenStatus.OffThisMachine)
            {
                continue;
            }

            entries.Add(Row(directory, names));
        }

        return entries;
    }

    /// <summary>One checkout as an enrolment row: the name this machine already gives it, or one from its folder.</summary>
    /// <param name="directory">The checkout.</param>
    /// <param name="names">What this machine calls each agent it has enrolled.</param>
    /// <returns>The row, not ticked.</returns>
    /// <remarks>
    /// <b>The name comes from this machine's registry, never from the repository.</b> The repository says only which
    /// agent it is, and a name read out of a committed file would let a commit choose what an agent is called here.
    /// Never unattended from a scan: it reads a directory of clones, content the repositories themselves wrote, so
    /// nothing it produces may carry consent. Enrolling is the consent, and enrolling happens at a door.
    /// </remarks>
    private static EnrollmentEntry Row(string directory, IReadOnlyDictionary<AgentIdentity, string> names)
    {
        var workspace = directory.Replace('\\', '/');
        var identity = EnrollmentPlan.IdentityIn(Enrolment.ReadLaunchText(directory));
        var known = identity.Known && names.ContainsKey(identity);

        return new EnrollmentEntry(
            workspace,
            known ? names[identity] : SuggestName(Path.GetFileName(directory.TrimEnd('/', '\\'))),
            string.Empty,
            Unattended: false)
        {
            Enroll = false,

            // Computed once, here, so both pickers show the same thing.
            Note = Noted(workspace, known),
        };
    }

    /// <summary>What this machine's registry calls each agent, or nothing when it cannot be read.</summary>
    /// <param name="registryPath">The registry, or null.</param>
    /// <returns>Each usable entry's name, by identity.</returns>
    private static IReadOnlyDictionary<AgentIdentity, string> RegistryNames(string? registryPath) =>
        registryPath is { Length: > 0 } && NodeCatalogue.TryReadFrom(registryPath, out var registry, out _)
            ? registry.Identities.ToDictionary(identity => identity, identity => registry.NameOf(identity)!)
            : new Dictionary<AgentIdentity, string>();

    /// <summary>
    /// Settles which repositories are to be enrolled: by picker, by flag, or not at all.
    /// </summary>
    /// <returns>The entries with <see cref="EnrollmentEntry.Enroll"/> set, or null if cancelled.</returns>
    /// <remarks>
    /// The flags exist because the picker cannot run everywhere. A redirected stdin is a script
    /// or a CI job, and prompting there blocks forever — so the fallback is explicit rather than
    /// a default that quietly enrolls a directory nobody looked at.
    /// </remarks>
    private static async Task<List<EnrollmentEntry>?> ChooseAsync(
        List<EnrollmentEntry> entries,
        bool? selectAll,
        TextWriter output,
        TextWriter error)
    {
        if (selectAll is { } all)
        {
            return [.. entries.Select(e => e with { Enroll = all })];
        }

        if (!ConsolePicker.Available)
        {
            // Only --all is named: nothing is carried from a previous run, so every row here is unticked.
            await error.WriteLineAsync(
                "No terminal to choose from, so no repository was chosen. Re-run with --all to enroll\n" +
                "every repository found.")
                .ConfigureAwait(false);

            return entries;
        }

        var selection = ConsolePicker.Show(RepositorySelection.Over(
            [.. entries.Select(e => new SelectableRepository(
                Path.GetFileName(e.Workspace.TrimEnd('/')),
                e.Workspace,
                e.Note,
                e.Enroll))]));

        if (selection.Status == SelectionStatus.Cancelled)
        {
            return null;
        }

        await output.WriteLineAsync(string.Empty).ConfigureAwait(false);

        return [.. entries.Select((e, i) => e with { Enroll = selection.Repositories[i].Selected })];
    }

    /// <summary>
    /// Says why a repository is worth a second look in the picker.
    /// </summary>
    /// <param name="workspace">The repository.</param>
    /// <param name="enrolled">Whether this machine's registry already holds it.</param>
    /// <returns>The note, or empty.</returns>
    /// <remarks>
    /// Only facts read off disk. A repository that is already an agent is the one somebody most
    /// needs to recognise in a list of twenty, because leaving it unticked is how a working
    /// agent silently stops being offered.
    /// </remarks>
    private static string Noted(string workspace, bool enrolled) =>
        IsWorktree(workspace) ? "worktree of another checkout"
        : enrolled ? "already an agent"
        : LocalOpen.Entry(Path.Combine(workspace, ".mcp.json")) == LocalOpenStatus.Opened ? "has an .mcp.json"
        : string.Empty;

    /// <summary>
    /// Says whether a directory is a git worktree rather than a repository of its own.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A worktree's <c>.git</c> is a file holding <c>gitdir:</c>; a repository's is a directory.
    /// Cheap, and it needs no git on PATH.
    /// </para>
    /// <para>
    /// Worth telling apart because a worktree is the <i>same repository</i> at another path.
    /// Enrolling one gives a second agent to one codebase, and <c>.mcp.json</c> is a tracked
    /// file — so the two agents' identities are the same path in one repository on
    /// two branches. A folder of worktrees looks exactly like a folder of checkouts to a scan.
    /// </para>
    /// </remarks>
    private static bool IsWorktree(string workspace)
    {
        var marker = Path.Combine(workspace, ".git");

        // Each part opened as itself (LocalOpen): a scan reaches here for every child of a folder an agent's repository
        // may sit in, while that agent can flip its folder to a link to a share (review, lens 3 round 12).
        return LocalOpen.Folder(marker) == LocalOpenStatus.Missing && LocalOpen.Entry(marker) == LocalOpenStatus.Opened;
    }

    /// <summary>
    /// Turns a directory name into a candidate agent name.
    /// </summary>
    /// <param name="directoryName">The directory the repository is checked out in.</param>
    /// <returns>A well-formed name, which is a starting point rather than an answer.</returns>
    /// <remarks>
    /// SPEC-wise this is the wrong source — a name should say what the repository owns, not where
    /// it sits — and it is offered anyway because a blank field is answered with a directory name
    /// far more often than with a considered one.
    /// </remarks>
    public static string SuggestName(string directoryName)
    {
        ArgumentNullException.ThrowIfNull(directoryName);

        var slug = new System.Text.StringBuilder(directoryName.Length);

        foreach (var c in directoryName)
        {
            if (char.IsAsciiLetterUpper(c))
            {
                slug.Append(char.ToLowerInvariant(c));
            }
            else if (char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c))
            {
                slug.Append(c);
            }
            else if (slug.Length > 0 && slug[^1] != '-')
            {
                slug.Append('-');
            }
        }

        var name = slug.ToString().Trim('-');

        while (name.Length > 0 && !char.IsAsciiLetterLower(name[0]))
        {
            name = name[1..];
        }

        if (name.Length > EnrollmentPlan.NameLimit)
        {
            name = name[..EnrollmentPlan.NameLimit].TrimEnd('-');
        }

        return name.Length == 0 ? "agent" : name;
    }

    /// <summary>What a run is told when another holds the machine's gate or the registry's lock throughout its wait.</summary>
    /// <param name="busy">What the wait said.</param>
    /// <returns>One sentence, and what to do.</returns>
    /// <remarks>Said, never thrown: a stack trace and exit 134 told a person nothing (review, round 19, PR #122).</remarks>
    private static string Held(Exception busy) =>
        $"Another enrolment or move is changing this machine's registry ({busy.Message.TrimEnd('.')}). Wait for it to "
        + "finish, then run this again. Nothing was changed.";

    /// <summary>Starts each agent just included in a project, so that it registers itself there.</summary>
    /// <param name="project">The project they were included in, or null when none was named.</param>
    /// <param name="enrolled">The roles written, in the order they were written.</param>
    /// <param name="waiting">Roles an earlier run wrote that are started now too. Printed, and not recorded: the caller did not ask for them.</param>
    /// <param name="already">When none was named, the projects of each role that was in some before this run.</param>
    /// <param name="output">Where to report.</param>
    /// <param name="asked">Where to record who registered, or null.</param>
    /// <param name="cancellationToken">Stops the starts.</param>
    /// <returns>How many were seen to register.</returns>
    /// <remarks>
    /// <para>
    /// <b>Reported per repository and never thrown.</b> The registry is already written for every
    /// one of them, so an agent that could not be started is enrolled and startable later — losing
    /// the whole run because the last step did not take would be the worse outcome.
    /// </para>
    /// <para>
    /// Sequentially, because each start is a process launching on this machine and twenty at once
    /// is a spike nobody asked for. It is a launch and not a turn, so it costs no model tokens.
    /// </para>
    /// </remarks>
    private static async Task<int> SettleAsync(
        ProjectSettings? project,
        IReadOnlyList<string> enrolled,
        IReadOnlyList<string> waiting,
        IReadOnlyDictionary<string, IReadOnlyList<string>> already,
        TextWriter output,
        EnrolmentOutcome? asked,
        CancellationToken cancellationToken)
    {
        foreach (var role in enrolled)
        {
            asked?.Enrolled(role);
        }

        if (enrolled.Count == 0)
        {
            return 0;
        }

        if (project is null || string.IsNullOrWhiteSpace(project.Endpoint))
        {
            foreach (var (role, projects) in already)
            {
                await output.WriteLineAsync(
                    $"\n{Quoting.Flat(role)} is still in {string.Join(", ", projects.Select(Quoting.Flat))}. Nothing was started "
                    + "now: Parley starts it by itself when work is waiting for it.").ConfigureAwait(false);
            }

            // Only a broker knows either, and none is asked here. The person's start ends their own stop, and a move the person started
            // in Parley ends by itself (SPEC.md §14); a reinstatement wakes nobody.
            if (already.Count > 0)
            {
                await output.WriteLineAsync(
                    $"If `parley agents` says {(already.Count == 1 ? "it" : "one")} is stopped by you, start it. If it says it is "
                    + "retired in any project, reinstate it and then start it, because work already "
                    + "waiting does not start it then. If it is running for another project, wait a minute before you start it. "
                    + "The terminal and the web console do all three.").ConfigureAwait(false);
            }

            var inNone = enrolled.Where(role => !already.ContainsKey(role)).ToList();

            if (project is not null || inNone.Count > 0)
            {
                await output.WriteLineAsync(
                    project is not null
                        ? "\nThe project names no broker, so nothing was started. These repositories are enrolled and "
                          + "cannot be addressed until each has run once."
                        : $"\nNo project was named, so nothing was started. {(already.Count == 0 ? "These" : string.Join(", ", inNone.Select(Quoting.Flat)))} "
                          + $"{(already.Count > 0 && inNone.Count == 1 ? "is" : "are")} enrolled on this machine and in no "
                          + $"project; include {(already.Count > 0 && inNone.Count == 1 ? "it" : "each")} with --into <project>.")
                    .ConfigureAwait(false);
            }

            foreach (var role in enrolled)
            {
                asked?.NotRegistered(
                    role,
                    project is null
                        ? "nothing was started, because no project was named"
                        : "nothing was started, because no broker was named");
            }

            return 0;
        }

        await output.WriteLineAsync("\nStarting each one so it registers itself:").ConfigureAwait(false);

        if (waiting.Count > 0)
        {
            await output.WriteLineAsync(
                $"  (Also {string.Join(", ", waiting.Select(Quoting.Flat))}: in {project.Name.Value} on this computer already, and not registered there.)").ConfigureAwait(false);
        }

        var registered = 0;

        foreach (var role in enrolled.Concat(waiting))
        {
            var recorded = enrolled.Contains(role) ? asked : null;

            recorded?.Say(role, EnrolmentOutcome.Starting);

            if (!AgentName.TryCreate($"{role}@{MachineName.Current}", out var agent))
            {
                const string NotAName = "written, but is not a name an agent can have.";

                await output.WriteLineAsync($"  {role}: {NotAName}").ConfigureAwait(false);
                recorded?.NotRegistered(role, NotAName);
                recorded?.Say(role, "not a name an agent can have");

                continue;
            }

            var outcome = await Registering.StartAsync(
                project.Endpoint,
                agent,
                TimeProvider.System,
                cancellationToken,
                recorded is null ? null : detail => recorded.Say(role, detail)).ConfigureAwait(false);

            if (outcome.Registered)
            {
                registered++;
                recorded?.Registered(role);
                recorded?.Say(role, outcome.Stopped ? EnrolmentOutcome.Stopped : EnrolmentOutcome.Running);

                if (outcome.Stopped)
                {
                    recorded?.Noticed(role, "You stopped it, so it was not started. Start it when you want it to work.");
                }
            }
            else
            {
                recorded?.NotRegistered(role, outcome.Says);
                recorded?.Say(role, EnrolmentOutcome.NotYet);
            }

            await output.WriteLineAsync($"  {role}: {outcome.Says}").ConfigureAwait(false);
        }

        return registered;
    }

    /// <summary>
    /// Enrols a set of repositories that have already been chosen, and includes them in a project when one is given.
    /// </summary>
    /// <param name="rows">
    /// The repositories, ticked and unticked.
    /// </param>
    /// <param name="source">What to name in a refusal — a directory, or a description of the choice.</param>
    /// <param name="write">Whether to change anything, or only describe what would change.</param>
    /// <param name="nodeConfig">This machine's registry, as the entry point resolved it.</param>
    /// <param name="output">Where to report what happened.</param>
    /// <param name="error">Where to report why it could not.</param>
    /// <param name="project">The project to include them in, or null.</param>
    /// <param name="projectManifest">The machine's root, so the gate can be held across the run.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <param name="outcome">Filled in with who was enrolled and who registered, or null.</param>
    /// <param name="byAddress">
    /// The address <paramref name="project"/> is reached at when this machine does not describe it, or null. Its broker must
    /// say it is that project before anything is written, and the address is recorded in each inclusion.
    /// </param>
    /// <returns>The exit code.</returns>
    /// <remarks>
    /// <para>
    /// <b>Enrolling needs no file:</b> the rows are the input, and where they came from is one string
    /// used in refusals.
    /// </para>
    /// <para>
    /// <b>The gate is taken here</b>, so both callers have it without each remembering to.
    /// </para>
    /// </remarks>
    private static async Task<int> ConfigureAsync(
        IReadOnlyList<EnrollmentEntry> rows,
        string source,
        bool write,
        Resolved nodeConfig,
        TextWriter output,
        TextWriter error,
        ProjectSettings? project,
        string? projectManifest,
        CancellationToken cancellationToken,
        EnrolmentOutcome? outcome = null,
        string? byAddress = null)
    {
        // Held from validation to the registry's write: they are far apart by design (everything is refused before
        // anything is written), so a gate spanning only one of them would leave a window. Let go before the starts.
        IDisposable? taken;

        try
        {
            taken = await Catalogues.GateAsync(projectManifest, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception busy) when (busy is IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync(Held(busy)).ConfigureAwait(false);

            return Busy;
        }

        using var gate = taken;

        // The registry is the file this command records consent to run unattended in, and naming
        // it is what stops a run writing ten repositories where nothing reads them. The provenance
        // travels with it, because "which of the inputs won" is the question the line answers.
        await output.WriteLineAsync($"node catalogue: {nodeConfig}").ConfigureAwait(false);

        if (rows.Count == 0)
        {
            await error.WriteLineAsync($"{source} names no agents.").ConfigureAwait(false);
            return Config;
        }

        // Enrolling is the consent, and this is where it is granted. Both callers arrive here — the
        // command line after its picker, and the surfaces after their door — and one place is the point:
        // two grants agree until one is edited, and what they agree about is whether a peer may start
        // somebody's checkout with nobody watching. Not where the repositories are found: a scan reads
        // content the repositories themselves wrote, so only a person choosing can grant it.
        //
        // `describe` reaches this too, deliberately: it must predict what a real run would do, and
        // it writes nothing on the way past.
        rows = [.. rows.Select(row => row.Enroll ? row with { Unattended = true } : row)];

        // Only the chosen ones, and only they are validated. A row somebody deliberately left
        // out has no reason to be well formed. A null row is kept rather than filtered so validation
        // names it, since silently dropping a row is how a repository somebody meant to enroll goes missing.
        var entries = rows.Where(e => e is null || e.Enroll).ToArray();
        var skipped = rows.Count - entries.Length;

        if (entries.Length == 0)
        {
            await error.WriteLineAsync(
                source is { Length: > 0 } under
                    ? $"No repositories were chosen under {under}. Nothing was configured."
                    : "No repositories were chosen. Nothing was configured.").ConfigureAwait(false);

            return Config;
        }

        if (skipped > 0)
        {
            await output.WriteLineAsync($"{skipped} skipped.").ConfigureAwait(false);
        }

        // Before anything is written, say that each repository becomes startable by a peer with nobody
        // watching. The sentence is `EnrolmentConsent`'s, so every surface reads one wording.
        await output.WriteLineAsync(
            EnrolmentConsent.Says(entries.Length, project?.Name)).ConfigureAwait(false);

        var problems = new List<string>(
            EnrollmentPlan.Validate(entries, LocalOpen.FolderThere, row: null));

        // Asked here, among every other reason to refuse the whole run, because including an agent must leave it
        // registered, registering is the agent attaching, and attaching needs a broker. Only when a project is named:
        // enrolling in none asks no broker anything.
        if (write
            && project is { } target
            && !string.IsNullOrWhiteSpace(target.Endpoint)
            && await Registering.UnreachableAsync(
                target.Endpoint, target.Name.Value, cancellationToken, confirm: byAddress is not null,
                elsewhere: byAddress is null ? null : ByConnection(ResolveNodeConfig(nodeConfig.Value), byAddress)).ConfigureAwait(false)
                is { } unreachableBroker)
        {
            problems.Add(unreachableBroker);
        }

        if (problems.Count > 0)
        {
            await error.WriteLineAsync("This manifest is not usable yet:\n").ConfigureAwait(false);

            foreach (var problem in problems)
            {
                await error.WriteLineAsync($"  - {problem}").ConfigureAwait(false);
            }

            // Said explicitly because the alternative is tempting and worse. Enrolling the eight
            // repositories that validate leaves the ninth looking exactly like one nobody meant
            // to include, and nothing later distinguishes them.
            await error.WriteLineAsync(
                "\nNothing was written. A half-enrolled set is worse than none: the repository that " +
                "\nmissed out is indistinguishable from one you never meant to enroll.").ConfigureAwait(false);

            return Config;
        }

        var nodePath = ResolveNodeConfig(nodeConfig.Value);

        // **Held from the read to the write.** Without a hold two runs sharing one registry each read it, each added
        // their own agent, and the later write dropped the earlier one's -- an agent told its enrolment had succeeded and
        // missing from the file that makes it startable.
        IDisposable lockTaken;
        FileStream? heldTaken;

        try
        {
            lockTaken = await Enrolment.LockAsync(nodePath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception busy) when (busy is IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync(Held(busy)).ConfigureAwait(false);

            return Busy;
        }

        using var nodeLock = lockTaken;

        try
        {
            heldTaken = await Enrolment.HoldAsync(nodePath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception unopened) when (unopened is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            await error.WriteLineAsync(
                $"This machine's Agents registry could not be opened: {unopened.Message} Nothing was changed.")
                .ConfigureAwait(false);

            return unopened is InvalidDataException ? Config : Busy;
        }

        using var nodeHeld = heldTaken;

        JsonObject? node;

        string? nodeText = null;
        string? nodeProblem;

        try
        {
            if (nodeHeld is not null)
            {
                nodeText = await Enrolment.ReadHeldAsync(nodeHeld, cancellationToken).ConfigureAwait(false);
            }

            node = ReadNode(nodePath, nodeText, out nodeProblem);
        }
        catch (InvalidDataException unreadableNode)
        {
            // Too large to read, which is unreadable like any other.
            node = null;
            nodeProblem = unreadableNode.Message;
        }

        if (node is null)
        {
            // Refused before any repository is touched, and refused even when nothing here would
            // have written to it — because the file is not recoverable once overwritten.
            await error.WriteLineAsync(
                $"{nodeProblem} Fix or move it first: enrolling would replace it, and it is the only record of which "
                + "repositories may run unattended.").ConfigureAwait(false);

            return Config;
        }

        // `agents` can be well-formed JSON of the wrong type — an array, a string — in which case
        // writing an object over it loses whatever it held. Absent is the only shape that means "empty".
        JsonObject listed;

        try
        {
            listed = Enrolment.AgentsOf(node, nodePath);
        }
        catch (InvalidDataException refused)
        {
            // Its own words: an `agents` that is not an object, or two keys that are one agent (Enrolment.Canonicalise).
            await error.WriteLineAsync(refused.Message).ConfigureAwait(false);

            return Config;
        }

        // The copied-repository refusal, asked of every row before any of them is written. Asked in this loop rather
        // than in the writing one because a refusal raised while writing leaves the repositories before it on disk.
        // `Enrolment.AddAsync` applies the same rule for the single-repository path.
        var copies = new List<string>();

        foreach (var entry in entries)
        {
            var declared = Enrolment.CopyRefusal(listed, entry.Workspace);

            if (declared is not null)
            {
                copies.Add($"{entry.Workspace}: {declared}");
            }
        }

        if (copies.Count > 0)
        {
            await error.WriteLineAsync("This manifest is not usable yet:\n").ConfigureAwait(false);

            foreach (var copy in copies)
            {
                await error.WriteLineAsync($"  - {copy}").ConfigureAwait(false);
            }

            await error.WriteLineAsync(
                "\nNothing was written. A half-enrolled set is worse than none: the repository that " +
                "\nmissed out is indistinguishable from one you never meant to enroll.").ConfigureAwait(false);

            return Config;
        }

        // **Every row's change to the registry is tried on a copy first**, and the run refused before any repository is
        // written when the result would be larger than every reader reads (review, round 4, PR #122). The registry is
        // written once, after the rows' files, so a size refusal found only then would leave those files written for agents
        // the registry does not hold. A row that already declares an identity is tried under it, so its entry is updated
        // rather than counted twice.
        if (write && WouldBeTooLarge(node, nodeText, nodeHeld, nodePath, entries, project, byAddress) is { } tooLarge)
        {
            await error.WriteLineAsync(tooLarge).ConfigureAwait(false);

            return Config;
        }

        // Whether this run ends a time at two addresses, which kept agents from being started. Only then are others started with these: at any other time an
        // agent that the broker does not know may be one that the person purged there.
        var apartBefore = project is not null && byAddress is not null && AtAnotherAddress(nodePath, project.Name.Value, byAddress).Count > 0;

        var nodeChanged = false;
        var written = 0;

        // Collected so each can be started once the registry has been written. **Not started
        // inside the loop**, because a start asks the broker to launch a role the registry does not
        // yet include: the files first, the start last.
        var enrolled = new List<string>();

        // Those of them that were in projects before this run, when it names none; and whether any still holds an older
        // Peers section, which only /parley:write-peers can move.
        var already = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var olderPeers = false;

        // The registry, written once for every row whose files were written. Also reached when a later row stops the
        // run: the rows before it have their files and have printed "node.json: add", and since 034 the registry is the
        // only record of membership, so leaving it unwritten left them enrolled nowhere (review, lens 1, PR #122).
        async Task<bool> WriteRegistryAsync()
        {
            if (!nodeChanged)
            {
                return true;
            }

            try
            {
                await Enrolment.OverwriteRegistryAsync(nodeHeld, nodePath, node, nodeText, cancellationToken)
                    .ConfigureAwait(false);

                // Counted: an include changes only the registry, and the summary said "0 files written" (round 19).
                written++;

                await output.WriteLineAsync($"\nUpdated {nodePath}").ConfigureAwait(false);

                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await error.WriteLineAsync($"Could not write {nodePath}: {ex.Message}").ConfigureAwait(false);

                return false;
            }
        }

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var launchPath = Path.Combine(entry.Workspace, ".mcp.json");

            RepositoryPlan plan;
            IReadOnlyList<string> wrote = [];
            IReadOnlyList<string> said = [];

            // The instructions are read by whoever holds them: reading at the top of the loop and writing
            // at the bottom would lose an update to the file that is entirely somebody's own prose. The
            // decision receives what was read under the hold that writes it.
            RepositoryPlan Decide(string? launch, string? instructions, string? clientMcp)
            {
                var identity = EnrollmentPlan.IdentityIn(launch);
                var held = identity.Known ? listed[identity.ToString()] as JsonObject : null;
                var nodeCmd = held?["command"] is JsonValue heldCmd && heldCmd.TryGetValue<string>(out var heldCmdText)
                    ? heldCmdText
                    : null;
                var (hasPeers, hasIgnore) = Enrolment.ParleyFilesThere(entry.Workspace);

                var decided = EnrollmentPlan.Describe(
                    entry,
                    launch,
                    instructions,
                    held is not null,
                    nodeWorkspace: held?["workspace"] is JsonValue where && where.TryGetValue<string>(out var path)
                        ? path
                        : null,
                    hasPeersFile: hasPeers,
                    hasFilesIgnore: hasIgnore,
                    clientMcpConfiguration: clientMcp,
                    includeClientMcpConfig: AgentRunner.IsAntigravityCommand(entry.Command ?? nodeCmd),
                    nodeCommand: nodeCmd);

                // Asked here, once the repository has said which agent it is and before either file is written, so a
                // refused name leaves the repository as it was and the run stops saying why.
                if ((AgentsRegistry.EnrolRefusal(
                            listed, decided.Identity, entry.Agent, LaunchConfiguration.NamesProjects(launch), entry.Command)
                        ?? (project is null ? null : AgentsRegistry.IncludeRefusal(listed, decided.Identity, project.Name)))
                    is { } refused)
                {
                    throw new InvalidDataException(refused) { Data = { [RegistryRefused] = true } };
                }

                return decided;
            }

            try
            {
                // The launch configuration is read here, in the guard, so an oversized or held file is refused
                // rather than leaking. Its identity says which agent this repository already is, and that
                // decides whether the agent's client keeps an MCP file of its own and which instructions file
                // is its own — both branches need both before they can act.
                var (existingRead, existingLaunchText) = LocalOpen.ReadText(launchPath, json: true);
                var existingIdentity = EnrollmentPlan.IdentityIn(existingLaunchText);
                var existingHeld = existingIdentity.Known ? listed[existingIdentity.ToString()] as JsonObject : null;
                var existingNodeCommand = existingHeld?["command"] is JsonValue cmdVal && cmdVal.TryGetValue<string>(out var cmdText)
                    ? cmdText
                    : null;
                var effectiveCommand = entry.Command ?? existingNodeCommand;
                var includeClientMcp = AgentRunner.IsAntigravityCommand(effectiveCommand);
                var instructionsPath = InstructionsFile(entry.Workspace, effectiveCommand);

                // Deciding and writing happen under one hold when this is going to write. Reporting
                // happens afterwards, so the notes describe what was done rather than what was going
                // to be.
                if (write)
                {
                    (plan, wrote, said) = await Enrolment
                        .WriteWithRunnerFileAsync(Decide, entry.Workspace, instructionsPath, includeClientMcp, cancellationToken)
                        .ConfigureAwait(false);
                }
                else
                {
                    // `plan` writes nothing, so both files are read plainly here, and the launch configuration
                    // was walked first, as every read of a repository's files is (lens 2 run 126).
                    if (existingRead is LocalOpenStatus.OffThisMachine or LocalOpenStatus.Changed)
                    {
                        throw new InvalidDataException(
                            $"{launchPath} leads to another machine, and Parley does not look up a path there");
                    }

                    var clientMcpText = includeClientMcp
                        ? RunnerFileRefusal.Mark(() => Enrolment.PlannedRunnerFile(entry.Workspace))
                        : null;

                    // The instructions file is decided as the write decides it: a link, or one that is not UTF-8, is
                    // left alone with the write's note and the plan carries on.
                    var (instructionsText, declined) = await Enrolment
                        .PlannedInstructionsAsync(instructionsPath, cancellationToken).ConfigureAwait(false);

                    plan = Decide(existingLaunchText, instructionsText, clientMcpText);

                    if (declined is not null && plan.Instructions is not null)
                    {
                        said = [declined];
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
            {
                // Refused rather than merged into. Everything this cannot merge is somebody's
                // own file in a shape it does not understand, and the failure of the alternative
                // is silent: the entries it could not read are simply not in what gets written.
                await error.WriteLineAsync(
                    ex is IOException
                        ? $"{entry.Agent}: stopped — {OneSentence(ex.Message)}\n"
                          + "Close whatever holds it, or give this account access, and run this again."
                        : ex.Data.Contains(RegistryRefused)
                        ? $"{entry.Agent}: not enrolled, and nothing was written for it — {ex.Message}"
                        : $"{entry.Agent}: {(RunnerFileRefusal.Is(ex) ? Enrolment.ClientMcpPath(entry.Workspace) : launchPath)} "
                          + $"cannot be merged into — {OneSentence(ex.Message)}\n"
                          + "Fix or move it first; enrolling would replace what is there.").ConfigureAwait(false);

                // The rows already done are recorded, so what they printed is true: their files are written, and the
                // registry is the only record that they are this machine's agents.
                if (write && !await WriteRegistryAsync().ConfigureAwait(false))
                {
                    return IoError;
                }

                // Say plainly which were done and which were not.
                if (enrolled.Count > 0)
                {
                    await error.WriteLineAsync(
                        $"\nDone before it, and recorded in {nodePath}: "
                        + $"{string.Join(", ", enrolled.Select(Quoting.Flat))}.").ConfigureAwait(false);
                }

                var unreached = entries
                    .SkipWhile(row => !ReferenceEquals(row, entry))
                    .Skip(1)
                    .Select(row => row.Agent)
                    .ToArray();

                await error.WriteLineAsync(
                    $"Not done: {Quoting.Flat(entry.Agent)}"
                    + (unreached.Length > 0 ? $", and {string.Join(", ", unreached.Select(Quoting.Flat))} after it" : string.Empty)
                    + ". Re-run once the fault is fixed; enrolling a repository twice changes nothing the second time.")
                    .ConfigureAwait(false);

                return Config;
            }

            await output.WriteLineAsync($"\n{entry.Agent}  ({entry.Workspace})").ConfigureAwait(false);

            if (LocalOpen.Entry(Path.Combine(entry.Workspace, ".git")) != LocalOpenStatus.Opened)
            {
                // Said rather than refused: a scan only ever offers git repositories, so a directory without one
                // arrived through a surface naming a folder, and the person may have a reading of it nobody here
                // thought of. What must not happen is that it passes unremarked.
                await output.WriteLineAsync(
                    "  ! this is not a git repository. It will still be written into.")
                    .ConfigureAwait(false);
            }

            if (IsWorktree(entry.Workspace))
            {
                // Said rather than refused: a worktree is the same repository at another path, so
                // this is almost certainly a mistake — but it is the person's directory.
                await output.WriteLineAsync(
                    "  ! this is a git worktree, not a repository of its own. Its .mcp.json is a\n" +
                    "    tracked file shared with the checkout it belongs to.").ConfigureAwait(false);
            }

            var moves = false;

            if (project is not null && byAddress is null
                && MovesHere(listed, plan.Identity, project.Name, project.Endpoint, write) is { } moving)
            {
                moves = true;
                said = [.. said, moving];
            }

            foreach (var note in plan.Notes.Concat(said))
            {
                await output.WriteLineAsync($"  {note}").ConfigureAwait(false);
            }

            if (project is not null)
            {
                await output.WriteLineAsync(
                    $"  node.json: {(moves ? "move to this computer's own" : InProject(listed, plan.Identity, project.Name) ? "already in" : "include in")} "
                    + $"{Quoting.Quoted(project.Name.Value)}").ConfigureAwait(false);
            }

            if (!write)
            {
                continue;
            }

            // Through AgentsRegistry, the one writer of an agent's fields. Keyed by the identity the plan decided, which
            // is the one the repository now carries. Decide asked the same question before anything was written, so
            // this refuses only if the two came to disagree.
            var before = listed.ToJsonString();

            // The plan refused a file that names projects (EnrollmentPlan.Describe), so this checkout's names none.
            if (AgentsRegistry.Enrol(listed, plan.Identity, entry.Agent, entry.Workspace, launchNamesProjects: false, entry.Command)
                is { } late)
            {
                throw new InvalidOperationException($"{entry.Agent}: {late}");
            }

            written += wrote.Count;
            enrolled.Add(entry.Agent);

            // Enrol has just written the entry, so this cannot find it missing unless the two disagree.
            if (project is not null
                && !(byAddress is null
                    ? AgentsRegistry.IncludeHere(listed, plan.Identity, project.Name)
                    : AgentsRegistry.Include(listed, plan.Identity, project.Name, byAddress)))
            {
                throw new InvalidOperationException($"{entry.Agent}: enrolled but not included in {project.Name}");
            }

            // A line a person typed while including it is theirs to give: recorded for that project only.
            if (project is not null && entry.Owns is { Length: > 0 } owns
                && !AgentsRegistry.SetOwns(listed, plan.Identity, project.Name, owns.Trim()))
            {
                throw new InvalidOperationException($"{entry.Agent}: included but its line was not recorded");
            }

            nodeChanged |= !string.Equals(before, listed.ToJsonString(), StringComparison.Ordinal);

            // Enrolled again, such as from the folder it moved to, it keeps the projects it was in. Read by the node's rule, so
            // one whose entry the node cannot use is not said to be in any.
            if (project is null && listed[plan.Identity.ToString()] is { } own
                && NodeCatalogue.ProjectsIn(own.ToJsonString()) is { Count: > 0 } kept)
            {
                already[entry.Agent] = kept;
            }

            olderPeers |= plan.Notes.Contains(EnrollmentPlan.OlderPeersNote, StringComparer.Ordinal);

            // **The sentences above that ask something of the person, handed to a surface as facts.** The terminal and the
            // console show no standard output, so without this they enrolled a repository with an older Peers section, or a
            // .parley that is a file, and said nothing (spec 072, FR-006; SPEC.md §4.1.2). Same words, in the same order.
            foreach (var note in plan.Notes
                         .Where(note => string.Equals(note, EnrollmentPlan.OlderPeersNote, StringComparison.Ordinal))
                         .Concat(said))
            {
                outcome?.Noticed(entry.Agent, note);
            }
        }

        if (!write)
        {
            await output.WriteLineAsync(
                "\nNothing was written. Run the same command without --describe to make these changes.")
                .ConfigureAwait(false);

            return 0;
        }

        if (!await WriteRegistryAsync().ConfigureAwait(false))
        {
            return IoError;
        }

        // **Let go before waiting on the node.** The registry is written, so nothing here needs it any more. The file was
        // only open, shared, by now, so it was never what kept the node from reading it; the registry's lock and the
        // machine's gate were what every other writer waited on, Auto Accept included, for up to half a minute an agent,
        // and an enrolment, a --leave or a move then failed (review, rounds 18 and 19, PR #122).
        nodeHeld?.Dispose();
        nodeLock.Dispose();
        gate?.Dispose();

        var apart = enrolled.Count > 0 && project is not null ? AtAnotherAddress(nodePath, project.Name.Value, byAddress) : [];

        // Nothing is started while agents here are in another computer's project at two addresses: the node has left both, so a start would be refused for a
        // reason that is not this one. A project of this computer goes on, because every node here joins it before one elsewhere.
        if (apart.Count > 0 && byAddress is not null)
        {
            await output.WriteLineAsync(
                $"\nRecorded, and not started: {string.Join(", ", enrolled.Select(Quoting.Flat))}. "
                + $"This computer runs no agent in {project!.Name.Value} until all of them are in it at one address. "
                + $"Still at another one: {string.Join(", ", apart)}.\n"
                + $"Run this for each of those: parley enroll <folder> --into {project.Name.Value} --broker {byAddress}"
                + (olderPeers ? $"\nLast, run /parley:write-peers in each one {OlderPeersWhere}." : string.Empty)).ConfigureAwait(false);

            return 0;
        }

        // **Including is not finished until each agent has registered**, and it cannot register itself without
        // running once: §12.3 makes registration the adapter's own act on attach. Last, after the registry: a start
        // asks the broker to launch a role, and the node cannot launch what its registry does not include.
        // The ones that an earlier run recorded and could not start, because others were at another address then, are started with it. At any other time they
        // are named: that run may have been stopped or refused before it started them.
        var missing = project is not null && byAddress is not null && enrolled.Count > 0
            ? (await Registering.MissingAsync(byAddress, AtAddress(nodePath, project.Name.Value, byAddress), cancellationToken).ConfigureAwait(false))
                .Except(enrolled, StringComparer.Ordinal).ToList()
            : [];
        var waiting = apartBefore ? missing : [];

        var registered = await SettleAsync(
            project, enrolled, waiting, already, output, outcome, cancellationToken).ConfigureAwait(false);

        if (missing.Count > waiting.Count)
        {
            await output.WriteLineAsync(
                $"\nNot registered in {project!.Name.Value}, and not started now: {string.Join(", ", missing.Select(Quoting.Flat))}. Leave out any that you purged there. "
                + $"To start one of the others, enrol its folder again: parley enroll <folder> --into {project.Name.Value} --broker {byAddress}").ConfigureAwait(false);
        }

        if (apart.Count > 0)
        {
            var name = project!.Name.Value;
            var left = $"This computer has a project called {name} of its own, so Parley here no longer runs these in the {name} at another address: "
                + $"{string.Join(", ", apart)}. To have them in this one, add each of them to it: `parley enroll <folder> --into {name}`, or in the terminal or the web console.";

            await output.WriteLineAsync("\n" + left).ConfigureAwait(false);

            // Once, because it is of the project. The terminal and the web console show no standard output.
            outcome?.Noticed(enrolled[0], left);
        }

        // Every one was in its projects already, so there is no project to include it in and no roster that changed.
        if (enrolled.Count > 0 && enrolled.TrueForAll(already.ContainsKey))
        {
            await output.WriteLineAsync(
                $"\nEnrolled {entries.Length} {(entries.Length == 1 ? "repository" : "repositories")} ({written} files written)."
                + (olderPeers ? $" Last, run /parley:write-peers in each one {OlderPeersWhere}." : string.Empty))
                .ConfigureAwait(false);

            return 0;
        }

        var named = project?.Name.Value;

        const string Serve =
            "     Served at every logon by `parley autostart install`; a machine whose entry already serves the\n" +
            "     manifest (`parley autostart status` says) picks this up within seconds and needs nothing.\n";

        // There is one registry per machine, so no step points a project at one.
        var start = named is null
            ? $"  1. Include {(already.Count > 0 ? "each of the others" : "each")} in a project, by picking it in the terminal or the web console, or with:\n" +
              "       parley enroll <folder> --into <project>\n"
            : byAddress is not null
                ? $"  1. This machine's node, which starts the agent when work for it arrives in {named}.\n"
                  + "     One that runs already picks this up within seconds. `parley autostart status` says whether Parley starts at every logon.\n"
                  + "     If not: `parley autostart install --hidden`, with `--agent-only` too on a machine with no projects of its own.\n"
            : $"  1. A broker{(nodeChanged ? " and this machine's node" : string.Empty)} for {named}.\n" + Serve;

        // Including starts each agent, so the only step for the person is chasing whichever did not come up.
        var started = enrolled.Count + waiting.Count;
        var unsettled = named is null ? 0 : started - registered;

        var chase = unsettled > 0
            ? $"  2. {unsettled} of {started} did not register above. Open those repositories,\n"
              + "     or enrol each of them again: enrolling a repository twice changes nothing the second time.\n"
            : string.Empty;

        await output.WriteLineAsync(
            $"\nEnrolled {entries.Length} repositories ({written} files written, "
            + $"{registered} registered).\n\n" +
            "Next, in this order:\n" +
            start +
            chase +
            (olderPeers
                ? $"  {(unsettled > 0 ? 3 : 2)}. Last, /parley:write-peers in each one {OlderPeersWhere}.\n"
                : string.Empty)).ConfigureAwait(false);

        return 0;
    }

    // The agents here that are in a project at another address than this one, or than this machine's own project when it is null.
    // A node joins a project at one (MachineNode).
    private static List<string> AtAnotherAddress(string registry, string project, string? address) =>
        NodeCatalogue.TryReadFrom(registry, out var catalogue, out _)
            ? Included(catalogue, project, broker => broker is not null && !string.Equals(broker, address, StringComparison.Ordinal))
            : [];

    // The agents here that are in a project at this address.
    private static List<string> AtAddress(string registry, string project, string address) =>
        NodeCatalogue.TryReadFrom(registry, out var catalogue, out _)
            ? Included(catalogue, project, broker => string.Equals(broker, address, StringComparison.Ordinal))
            : [];

    private static List<string> Included(NodeCatalogue catalogue, string project, Func<string?, bool> at) =>
        [.. catalogue.Identities
            .Where(agent => catalogue.ProjectsOf(agent).TryGetValue(project, out var inclusion) && at(inclusion.Broker))
            .Select(agent => catalogue.NameOf(agent) ?? agent.ToString()).Order(StringComparer.Ordinal)];

    /// <summary>Why the registry these rows would make is too large for any reader, or null when it fits.</summary>
    /// <param name="node">The registry as read.</param>
    /// <param name="nodeText">The text it was read from, or null.</param>
    /// <param name="nodeHeld">Its hold, or null.</param>
    /// <param name="nodePath">Where it is.</param>
    /// <param name="entries">The rows about to be enrolled.</param>
    /// <param name="project">The project they are included in, or null.</param>
    /// <param name="byAddress">The address that project is reached at, or null.</param>
    /// <returns>The refusal, in words, or null.</returns>
    private static string? WouldBeTooLarge(
        JsonObject node,
        string? nodeText,
        FileStream? nodeHeld,
        string nodePath,
        IReadOnlyList<EnrollmentEntry> entries,
        ProjectSettings? project,
        string? byAddress)
    {
        var trial = (JsonObject)node.DeepClone();
        var agents = Enrolment.AgentsOf(trial, nodePath);

        foreach (var entry in entries)
        {
            var identity = AgentIdentity.Mint();

            try
            {
                var declared = EnrollmentPlan.IdentityIn(
                    LocalOpen.ReadText(Path.Combine(entry.Workspace, LaunchConfiguration.FileName), json: true).Text);

                identity = declared.Known ? declared : identity;
            }
            catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or JsonException)
            {
                // Tried as a new agent: the write itself refuses the file in its own words.
            }

            _ = AgentsRegistry.Enrol(agents, identity, entry.Agent, entry.Workspace, launchNamesProjects: false, entry.Command);

            if (project is not null && AgentsRegistry.Include(agents, identity, project.Name, byAddress)
                && entry.Owns is { Length: > 0 } owns)
            {
                _ = AgentsRegistry.SetOwns(agents, identity, project.Name, owns.Trim());
            }
        }

        try
        {
            Enrolment.RefuseTooLarge(nodePath, trial, nodeText, nodeHeld);

            return null;
        }
        catch (RegistryTooLargeException tooLarge)
        {
            return tooLarge.Message;
        }
    }

    /// <summary>Whether the registry already includes an agent in a project.</summary>
    private static bool InProject(JsonObject agents, AgentIdentity identity, ProjectName project) =>
        identity.Known
        && agents[identity.ToString()] is JsonObject agent
        && agent["projects"] is JsonObject projects
        && projects.ContainsKey(project.Value);

    /// <summary>What a surface says, before it includes agents in this computer's own project, of those that leave another computer's one.</summary>
    /// <param name="agents">The agents to include.</param>
    /// <param name="project">The project.</param>
    /// <returns>The sentences, or null when none of them leaves one.</returns>
    public static string? Leaving(IReadOnlyList<RegisteredAgent> agents, string project)
    {
        ArgumentNullException.ThrowIfNull(agents);

        return Leaving(agents, project, alone: agents.Count == 1);
    }

    /// <summary>As <see cref="Leaving(IReadOnlyList{RegisteredAgent}, string)"/>, for repositories picked by their folders.</summary>
    /// <param name="workspaces">The folders to enrol.</param>
    /// <param name="registered">This machine's registry, as <see cref="Registered"/> reads it.</param>
    /// <param name="project">The project.</param>
    /// <returns>The sentences, or null when none of them holds an agent that leaves one.</returns>
    /// <remarks>Which agent a folder holds is read as the enrolment reads it: by the identity in its launch configuration.</remarks>
    public static string? LeavingFrom(IReadOnlyList<string> workspaces, IReadOnlyList<RegisteredAgent> registered, string project)
    {
        ArgumentNullException.ThrowIfNull(workspaces);
        ArgumentNullException.ThrowIfNull(registered);

        var held = workspaces
            .Select(workspace => EnrollmentPlan.IdentityIn(Enrolment.ReadLaunchText(workspace)))
            .Where(identity => identity.Known)
            .ToHashSet();

        return Leaving([.. registered.Where(agent => held.Contains(agent.Identity))], project, alone: workspaces.Count == 1);
    }

    private static string? Leaving(IReadOnlyList<RegisteredAgent> agents, string project, bool alone)
    {

        var leaving = agents.Where(agent => agent.Elsewhere.Contains(project, StringComparer.Ordinal)).Select(agent => agent.Name).ToList();

        return leaving switch
        {
            [] => null,
            [var one] => $"{(alone ? "It" : one)} is in the {project} of another computer now, and leaves that one. "
                + $"What it owes there stays there. It cannot go back while this computer has a project of that name.",
            [.. var first, var last] => $"{string.Join(", ", first)} and {last} are in the {project} of another computer now, and leave that one. "
                + "What they owe there stays there. They cannot go back while this computer has a project of that name.",
        };
    }

    /// <summary>That an agent leaves another computer's project for this computer's own one of the same name.</summary>
    /// <param name="agents">The registry's agents, before the change.</param>
    /// <param name="identity">The agent.</param>
    /// <param name="project">The project.</param>
    /// <param name="own">Where this computer's own project is, or null when that is not known.</param>
    /// <param name="done">Whether it is being done, rather than described.</param>
    /// <returns>What to say, or null when it moves from nowhere.</returns>
    internal static string? MovesHere(JsonObject agents, AgentIdentity identity, ProjectName project, string? own, bool done) =>
        AddressIn(agents, identity, project) is { } from && !string.Equals(from, own, StringComparison.Ordinal)
            ? $"It {(done ? "was" : "is")} in the {project.Value} at {Quoting.Flat(from)}. It moves to this computer's own project of that name. "
                + "What it owes there stays there. It cannot go back while this computer has a project of that name."
            : null;

    private static string? AddressIn(JsonObject agents, AgentIdentity identity, ProjectName project) =>
        InProject(agents, identity, project)
        && agents[identity.ToString()]!["projects"]![project.Value] is JsonObject inclusion
        && inclusion["broker"] is JsonValue broker
        && broker.TryGetValue<string>(out var address)
            ? address
            : null;

    /// <summary>Takes this machine's agent out of one project, and changes nothing else.</summary>
    /// <param name="folder">The checkout.</param>
    /// <param name="project">The project it leaves, which need no longer be one this machine names.</param>
    /// <param name="nodeConfig">This machine's registry.</param>
    /// <param name="output">Where to report.</param>
    /// <param name="error">Where to say why not.</param>
    /// <param name="manifestPath">The machine's root, for the gate.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <returns>The exit code.</returns>
    /// <remarks>
    /// <b>A project that is gone can still be left.</b> A membership outlives the project it names when the project is
    /// removed or renamed, and leaving is how a person tidies it, so the name is read as a name and not looked up.
    /// </remarks>
    private static async Task<int> LeaveAsync(
        string? folder,
        string project,
        Resolved nodeConfig,
        TextWriter output,
        TextWriter error,
        string? manifestPath,
        CancellationToken cancellationToken)
    {
        if (folder is null || !ProjectName.TryCreate(project, out var name))
        {
            return await UsageAsync(error).ConfigureAwait(false);
        }

        return await EditRegistryAsync(
            folder,
            nodeConfig,
            output,
            error,
            manifestPath,
            (agents, identity) => AgentsRegistry.Exclude(agents, identity, name)
                ? null
                : $"it is not in {Quoting.Quoted(name.Value)} on this machine. Nothing was changed.",
            $"Left {Quoting.Quoted(name.Value)} on this machine. Its other projects, its name and the repository are as they were.",
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Gives an enrolled agent a new name on this machine.</summary>
    private static Task<int> RenameAsync(
        string folder,
        string name,
        Resolved nodeConfig,
        TextWriter output,
        TextWriter error,
        string? manifestPath,
        CancellationToken cancellationToken) =>
        EditRegistryAsync(
            folder,
            nodeConfig,
            output,
            error,
            manifestPath,
            (agents, identity) => AgentsRegistry.Rename(agents, identity, name),
            $"Renamed it {Quoting.Quoted(name)} on this machine. Every project it is in sees the new name from its "
            + "next start, with nothing it said or was asked lost.",
            cancellationToken);

    /// <summary>Removes an agent from this machine's registry; refused while it is in a project.</summary>
    private static Task<int> ForgetAsync(
        string folder,
        Resolved nodeConfig,
        TextWriter output,
        TextWriter error,
        string? manifestPath,
        CancellationToken cancellationToken) =>
        EditRegistryAsync(
            folder,
            nodeConfig,
            output,
            error,
            manifestPath,
            AgentsRegistry.Forget,
            "Removed it from this machine's registry. The repository is as it was.",
            cancellationToken);

    /// <summary>One change to one enrolled agent in this machine's registry, found by the identity its checkout declares.</summary>
    /// <param name="folder">The checkout.</param>
    /// <param name="nodeConfig">This machine's registry.</param>
    /// <param name="output">Where to report.</param>
    /// <param name="error">Where to say why not.</param>
    /// <param name="manifestPath">The machine's root, for the gate.</param>
    /// <param name="act">The change, which says why not or returns null when it was made.</param>
    /// <param name="done">What to say once it is written.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <returns>The exit code.</returns>
    /// <remarks>
    /// <para>
    /// <b>The repository is read and never written.</b> Leaving, renaming and forgetting are this machine's business,
    /// and the repository's file is shared by every machine with a copy.
    /// </para>
    /// <para>
    /// <b>An agent enrolled from another folder is refused rather than changed.</b> Its entry names that folder, and
    /// a change asked of this one would be a change to an agent the person was not looking at.
    /// </para>
    /// </remarks>
    private static async Task<int> EditRegistryAsync(
        string folder,
        Resolved nodeConfig,
        TextWriter output,
        TextWriter error,
        string? manifestPath,
        Func<JsonObject, AgentIdentity, string?> act,
        string done,
        CancellationToken cancellationToken)
    {
        if (!LocalOpen.FolderThere(folder))
        {
            await error.WriteLineAsync($"{folder} is not a directory.").ConfigureAwait(false);

            return Usage;
        }

        // The entry's folder is a full path, so a relative one is resolved before the two are compared, as --move does
        // (review, round 20, PR #122); compared as given, a rename from inside the checkout said it was enrolled elsewhere.
        folder = Path.GetFullPath(folder);

        if (!LaunchConfiguration.TryRead(folder, out var declared, out var unreadable))
        {
            await error.WriteLineAsync($"{unreadable} Nothing was changed.").ConfigureAwait(false);

            return Config;
        }

        if (!declared.Identity.Known)
        {
            await error.WriteLineAsync(
                $"{folder} declares no {LaunchConfiguration.IdentityMember}, so it is not enrolled. Nothing was changed.")
                .ConfigureAwait(false);

            return Config;
        }

        IDisposable? gateTaken;
        IDisposable lockTaken;

        var nodePath = ResolveNodeConfig(nodeConfig.Value);

        try
        {
            gateTaken = await Catalogues.GateAsync(manifestPath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception busy) when (busy is IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync(Held(busy)).ConfigureAwait(false);

            return Busy;
        }

        using var gate = gateTaken;

        try
        {
            lockTaken = await Enrolment.LockAsync(nodePath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception busy) when (busy is IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync(Held(busy)).ConfigureAwait(false);

            return Busy;
        }

        using var nodeLock = lockTaken;
        FileStream? heldTaken;

        try
        {
            heldTaken = await Enrolment.HoldAsync(nodePath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception unopened) when (unopened is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            await error.WriteLineAsync(
                $"This machine's Agents registry could not be opened: {unopened.Message} Nothing was changed.")
                .ConfigureAwait(false);

            return unopened is InvalidDataException ? Config : Busy;
        }

        using var held = heldTaken;

        JsonObject? node;
        string? original = null;
        string? problem;

        try
        {
            if (held is not null)
            {
                original = await Enrolment.ReadHeldAsync(held, cancellationToken).ConfigureAwait(false);
            }

            node = ReadNode(nodePath, original, out problem);
        }
        catch (InvalidDataException tooLarge)
        {
            node = null;
            problem = tooLarge.Message;
        }

        JsonObject agents;

        try
        {
            agents = node is null
                ? throw new InvalidDataException(problem)
                : Enrolment.AgentsOf(node, nodePath);
        }
        catch (InvalidDataException unreadableRegistry)
        {
            // Said as the registry being unreadable, naming it, never as the checkout not being enrolled (round 9).
            await error.WriteLineAsync(
                $"This machine's Agents registry cannot be read: {unreadableRegistry.Message} Fix or move it first. Nothing was changed.")
                .ConfigureAwait(false);

            return Config;
        }

        if (agents[declared.Identity.ToString()] is not JsonObject entry)
        {
            await error.WriteLineAsync($"{folder} is not enrolled on this machine. Nothing was changed.")
                .ConfigureAwait(false);

            return Config;
        }

        if (entry["workspace"] is JsonValue listedAt
            && listedAt.TryGetValue<string>(out var elsewhere)
            && !LocalFolder.Same(elsewhere, folder))
        {
            await error.WriteLineAsync(
                $"this agent is enrolled from {Quoting.Flat(elsewhere)}, not {Quoting.Flat(folder)}. Enrol this folder "
                + "to repoint it. Nothing was changed.").ConfigureAwait(false);

            return Config;
        }

        if (act(agents, declared.Identity) is { } refused)
        {
            await error.WriteLineAsync($"{Quoting.Flat(folder)}: {refused}").ConfigureAwait(false);

            return Config;
        }

        try
        {
            await Enrolment.OverwriteRegistryAsync(held, nodePath, node!, original, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"Could not write {nodePath}: {ex.Message}").ConfigureAwait(false);

            return IoError;
        }

        await output.WriteLineAsync(done).ConfigureAwait(false);

        return 0;
    }

    /// <summary>
    /// Finds this machine's Agents registry.
    /// </summary>
    /// <remarks>
    /// Writing consent into a file the node does not read would leave a repository listed,
    /// apparently startable, and never started — with nothing to show why. The node is handed the
    /// path this produced, so the two cannot disagree.
    /// </remarks>
    private static string ResolveNodeConfig(string? resolved)
    {
        // Already resolved by the entry point, which applied the whole precedence chain. Reading the environment again
        // here would be a second resolution of one setting, and two of those disagree eventually.
        if (!string.IsNullOrWhiteSpace(resolved))
        {
            return resolved;
        }

        var configured = Environment.GetEnvironmentVariable(NodeCatalogue.PathVariable);

        return string.IsNullOrWhiteSpace(configured) ? NodeCatalogue.DefaultFileName : configured;
    }

    /// <summary>Reads the registry for writing, refusing rather than starting from blank.</summary>
    /// <param name="path">The registry file.</param>
    /// <param name="held">What its hold read, or null when it was not held: then it is read by path, if it is there.</param>
    /// <param name="problem">Why it cannot be read, in the reader's own words, when the result is null.</param>
    /// <returns>The registry, an empty one when there is no file, or null when it is there and cannot be read.</returns>
    /// <remarks>
    /// <para>
    /// An unreadable file is not an empty one, and treating it as one destroys it: the registry is the operator's only
    /// record of which repositories may be started with nobody watching.
    /// </para>
    /// <para>
    /// <b>One reading for a held file and one by path, asked of the reader's own rule</b>
    /// (<see cref="NodeCatalogue.Problem"/>; review, round 9, PR #122). The two parsers this replaced disagreed with the
    /// reader: an empty file, whitespace, a byte-order mark alone and JSON <c>null</c> read as empty here and were
    /// written over, and a folder at the path read as no file at all.
    /// </para>
    /// </remarks>
    private static JsonObject? ReadNode(string path, string? held, out string? problem)
    {
        try
        {
            var text = held ?? (File.Exists(path) ? StrictJson.ReadFile(path) : null);

            problem = NodeCatalogue.Problem(path, text);

            if (problem is not null)
            {
                return null;
            }

            return text is null ? [] : StrictJson.Parse(text) as JsonObject;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            problem = $"{path} could not be read: {ex.Message}";

            return null;
        }
    }

    /// <summary>
    /// Picks the standing-instructions file, preferring one that is already there.
    /// </summary>
    /// <remarks>
    /// A project that uses AGENTS.md and is given a CLAUDE.md beside it has gained a second file
    /// its agent may never read — which is the failure the pointer to <c>.parley/peers.md</c> exists to prevent, wearing
    /// a different hat.
    /// </remarks>
    /// <param name="workspace">The repository.</param>
    /// <param name="command">
    /// The launch command from enrolment or the registry, which says which runner reads the file; null for Claude Code.
    /// </param>
    /// <returns>The file the pointer goes into.</returns>
    public static string InstructionsFile(string workspace, string? command = null)
    {
        // Antigravity reads AGENTS.md and GEMINI.md and never CLAUDE.md (antigravity.google/docs/rules), so a pointer
        // there would be one its agent never reads. AGENTS.md comes first because it is the name §4.1.2 already uses.
        string[] candidates = AgentRunner.IsAntigravityCommand(command)
            ? ["AGENTS.md", "GEMINI.md"]
            : ["CLAUDE.md", "AGENTS.md"];

        foreach (var name in candidates)
        {
            var candidate = Path.Combine(workspace, name);

            // Asked of the file itself (LocalOpen.Itself): a link there is still the file to decline, and it is not
            // followed to find out.
            if (LocalOpen.Itself(candidate) != LocalOpenStatus.Missing)
            {
                return candidate;
            }
        }

        return Path.Combine(workspace, candidates[0]);
    }

    // Which repositories /parley:write-peers is still owed in: only one whose older section enrolment left alone. A
    // repository given the pointer needs nothing more, since no roster is written into it any longer.
    private const string OlderPeersWhere = "whose instructions file has an older ## Peers section, to move it to .parley/peers.md";

    // A refusal's reason as one sentence. Some reasons end in a period and some do not, and a period added to every
    // one printed two after half of them.
    private static string OneSentence(string reason) => reason.TrimEnd().TrimEnd('.') + ".";
}

/// <summary>One agent in this machine's Agents registry, as a surface offers it for a project.</summary>
/// <param name="Row">The row to hand <see cref="EnrollCommand.EnrolAsync"/> to include it, or null when it cannot be.</param>
/// <param name="Identity">Which agent, or the default when the entry's key is not an identity.</param>
/// <param name="Name">What this machine calls it, or null when the entry cannot be used.</param>
/// <param name="Projects">The projects it is already in on this machine.</param>
/// <param name="Problem">Why it cannot be included, or null.</param>
public sealed record RegisteredAgent(
    EnrollmentEntry? Row,
    AgentIdentity Identity,
    string? Name,
    IReadOnlyList<string> Projects,
    string? Problem)
{
    /// <summary>Those of <see cref="Projects"/> that it reaches at an address: another computer's.</summary>
    public IReadOnlyList<string> Elsewhere { get; init; } = [];

    /// <summary>Whether it is in this machine's own project of a name, and not in another computer's.</summary>
    /// <param name="project">The name.</param>
    /// <returns>True when including it there would change nothing.</returns>
    public bool IsInOwn(string project) =>
        Projects.Contains(project, StringComparer.Ordinal) && !Elsewhere.Contains(project, StringComparer.Ordinal);
}

/// <summary>One agent on this machine a project can include, as <see cref="EnrollCommand.Offered"/> offers it.</summary>
/// <param name="Agent">Its row in this machine's registry.</param>
/// <param name="UniqueName">Whether no other entry has its name, so it can be found by name alone.</param>
public sealed record OfferedAgent(RegisteredAgent Agent, bool UniqueName);
