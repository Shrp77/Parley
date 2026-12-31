using Parley.Setup;
using System.Diagnostics;
using System.Globalization;

namespace Parley.Cli;

/// <summary>
/// Installs and removes the thing that starts the broker when somebody logs in.
/// </summary>
/// <remarks>
/// <para>
/// SPEC.md §4 says the broker is long-lived — "a Windows Service, systemd unit, or launchd
/// agent" — and this implements it. A broker somebody has to remember to start is the worst thing
/// to leave to a README: it is discovered after a reboot, by an agent refusing to launch, in a
/// message about a broker the person had no reason to know about.
/// </para>
/// <para>
/// <b>User-level on every platform, and installable without elevation.</b> That is worth stating
/// because the opposite is widely assumed. A Windows scheduled task registered in the user's own
/// namespace, running as that user, needs no administrator — what needs one is
/// <c>/RL HIGHEST</c>, or running as SYSTEM, and a broker needs neither: it binds a loopback
/// port and writes to a file under the user's own profile.
/// </para>
/// <para>
/// <b>What that costs is honest and worth knowing.</b> A user-level supervisor starts the broker
/// at logon and stops it at logout. For a machine somebody works at, that is exactly right — the
/// agents are editor sessions and there are none when nobody is logged in. For a server that
/// answers questions with nobody signed in, it is wrong, and the answer there is a real Windows
/// Service or a system systemd unit, which does need privilege. <see cref="StatusAsync"/> says
/// which one is installed rather than leaving somebody to infer it.
/// </para>
/// </remarks>
public static class AutostartCommand
{
    private const int Usage = 64;          // EX_USAGE
    private const int Config = 78;         // EX_CONFIG
    private const int Unavailable = 69;    // EX_UNAVAILABLE

    /// <summary>
    /// Runs one autostart subcommand.
    /// </summary>
    /// <param name="action">install, remove or status.</param>
    /// <param name="root">Where this machine keeps its Parley files.</param>
    /// <param name="project">The one project to serve, or null to serve every project.</param>
    /// <param name="consoleOn">
    /// Where the installed entry should host the operator's console, or null to install one that
    /// hosts none.
    /// </param>
    /// <param name="nodeConfig">
    /// The node catalogue the installed entry should host this machine's agents from, or null to
    /// install a broker alone.
    /// </param>
    /// <param name="manifestToServe">
    /// The manifest the installed entry should serve every project of, or null to install one
    /// project (<paramref name="project"/>). The two are exclusive: an entry serves the
    /// manifest or one project, and the caller has decided which.
    /// </param>
    /// <param name="output">Where to report what happened.</param>
    /// <param name="error">Where to report why it could not.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <param name="hidden">
    /// Whether an installed entry should tell the broker to let go of its console window. A logon
    /// entry starts a console program in the person's own session, so without this one appears on
    /// their desktop at every logon.
    /// </param>
    /// <param name="agentOnly">
    /// Whether the entry is this machine's node alone, for a machine with no broker of its own: installed, removed or
    /// reported in place of the broker's.
    /// </param>
    /// <param name="removeEverything">Whether removing takes both entries, the broker's and the node's, as an uninstall does.</param>
    /// <returns>The exit code.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    public static async Task<int> RunAsync(
        string action,
        string root,
        string? project,
        string? nodeConfig,
        string? consoleOn,
        string? manifestToServe,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default,
        bool hidden = false,
        bool agentOnly = false,
        bool removeEverything = false)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (AutostartPlan.Detect() == Supervisor.Unsupported)
        {
            await error.WriteLineAsync(
                "Parley does not know how to start a broker automatically on this platform. " +
                "Run `parley serve` from whatever this system uses to keep a process running.")
                .ConfigureAwait(false);

            return Unavailable;
        }

        return action switch
        {
            "install" when agentOnly && BesideTheBrokers(EntryHere()) is { } refused => await RefuseAsync(refused, error).ConfigureAwait(false),

            "install" when agentOnly => await InstallNodeAsync(
                root, MachineCatalogue(nodeConfig, root), output, error, cancellationToken, hidden)
                .ConfigureAwait(false),

            "install" => await InstallAsync(
                root, project, nodeConfig, consoleOn, manifestToServe, output, error,
                cancellationToken, hidden)
                .ConfigureAwait(false),

            "remove" when removeEverything => await RemoveEverythingAsync(output, error, cancellationToken)
                .ConfigureAwait(false),

            "remove" when agentOnly => await RemoveNodeAsync(output, error, cancellationToken).ConfigureAwait(false),

            "remove" => await RemoveAsync(output, error, cancellationToken).ConfigureAwait(false),

            "status" => await StatusAsync(output, cancellationToken).ConfigureAwait(false),

            _ => await UnknownAsync(action, error).ConfigureAwait(false)
        };
    }

    /// <summary>Installs the entry that runs only this machine's node, for a machine with no broker of its own.</summary>
    /// <param name="root">This machine's root.</param>
    /// <param name="nodeConfig">This machine's Agents registry, absolute.</param>
    /// <param name="output">Where to report.</param>
    /// <param name="error">Where to report what failed.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <param name="hidden">Whether the node should let go of its console window.</param>
    /// <returns>The exit code.</returns>
    /// <remarks>
    /// <b>One entry, <see cref="AutostartPlan.NodeName"/>, for every project</b> (SPEC.md §4.1.2): the node it runs joins
    /// each project the registry includes an agent in, including one included after this was installed, so nothing here
    /// names a project or an address. The node keeps the connections of <c>parley connect</c> open; a tunnel of the person's own is theirs to keep up.
    /// </remarks>
    private static async Task<int> InstallNodeAsync(
        string root,
        string nodeConfig,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken,
        bool hidden)
    {
        var plan = AutostartPlan.DescribeNode(root, nodeConfig, hidden: hidden);

        _ = Directory.CreateDirectory(Path.GetDirectoryName(plan.LogPath)!);

        var installed = plan.Supervisor switch
        {
            Supervisor.ScheduledTask when OperatingSystem.IsWindows() =>
                await InstallScheduledTaskAsync(plan, error, cancellationToken).ConfigureAwait(false),

            Supervisor.SystemdUser =>
                await InstallSystemdAsync(plan, error, cancellationToken).ConfigureAwait(false),

            Supervisor.LaunchAgent =>
                await InstallLaunchAgentAsync(plan, error, cancellationToken).ConfigureAwait(false),

            _ => false
        };

        if (!installed)
        {
            return Unavailable;
        }

        await output.WriteLineAsync(
            $"This machine's node is running, and will start when you log in, as {Describe(plan.Supervisor, plan.Label)}. "
            + "There is no broker on this machine.").ConfigureAwait(false);
        await output.WriteLineAsync($"  runs:  {plan.CommandLine()}").ConfigureAwait(false);
        await output.WriteLineAsync($"  logs:  {plan.LogPath}").ConfigureAwait(false);
        await output.WriteLineAsync(
            $"  joins: every project this machine's Agents registry includes an agent in, from {nodeConfig}, "
            + "including one\n         included later.").ConfigureAwait(false);
        await output.WriteLineAsync(
            "  It starts at logon and stops at logout. It keeps the connections of `parley connect` open. A tunnel of your own is "
            + "yours\n  to keep up.").ConfigureAwait(false);

        return 0;
    }

    /// <summary>Removes the entry that runs only this machine's node.</summary>
    /// <param name="output">Where to report.</param>
    /// <param name="error">Where to report that there was none.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The exit code: 1 when there was nothing to remove.</returns>
    private static async Task<int> RemoveNodeAsync(TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (!await RemoveEntryAsync(AutostartPlan.DescribeNode("placeholder", "placeholder"), cancellationToken)
                .ConfigureAwait(false))
        {
            await error.WriteLineAsync("Nothing to remove: this machine's node is not registered to start at logon here.")
                .ConfigureAwait(false);

            return 1;
        }

        await output.WriteLineAsync(
            "Removed. A node that is already running keeps running, with its agents; stop it yourself.").ConfigureAwait(false);

        return 0;
    }

    /// <summary>Removes both entries, for an uninstall: neither being there is not a failure.</summary>
    /// <param name="output">Where to report.</param>
    /// <param name="error">Where to report what could not be removed.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The exit code.</returns>
    /// <remarks>
    /// <b>A machine has one or the other, and a reset must not have to know which.</b> A machine that only runs agents has no
    /// broker entry, and one with a broker has no node entry, so a missing entry is said and is not why this fails.
    /// </remarks>
    private static async Task<int> RemoveEverythingAsync(TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var removed = 0;

        foreach (var plan in new[] { AutostartPlan.Describe("placeholder"), AutostartPlan.DescribeNode("placeholder", "placeholder") })
        {
            if (await RemoveEntryAsync(plan, cancellationToken).ConfigureAwait(false))
            {
                removed++;
                await output.WriteLineAsync($"Removed {Describe(plan.Supervisor, plan.Label)}.").ConfigureAwait(false);
            }
        }

        if (removed == 0)
        {
            await error.WriteLineAsync("Nothing to remove: neither Parley's broker nor its node starts at logon here.")
                .ConfigureAwait(false);
        }
        else
        {
            await output.WriteLineAsync(
                "What is already running keeps running; stop it yourself when the agents attached to it are done.")
                .ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>Removes one entry from this platform's supervisor.</summary>
    /// <param name="plan">The entry.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>Whether there was one to remove.</returns>
    private static async Task<bool> RemoveEntryAsync(AutostartPlan plan, CancellationToken cancellationToken) =>
        plan.Supervisor switch
        {
            Supervisor.ScheduledTask when OperatingSystem.IsWindows() => ScheduledTasks.Delete(plan.Label),
            Supervisor.SystemdUser => await RemoveSystemdAsync(plan, cancellationToken).ConfigureAwait(false),
            Supervisor.LaunchAgent => await RemoveLaunchAgentAsync(plan, cancellationToken).ConfigureAwait(false),
            _ => false
        };

    /// <summary>Why the node's entry is not installed where the broker's is.</summary>
    /// <param name="entry">What starts Parley at logon here now.</param>
    /// <returns>Why, or null when it can be.</returns>
    /// <remarks>The broker runs a node, and a computer has one (SPEC.md 4.1.2): two would each be told to start the same agents.</remarks>
    internal static string? BesideTheBrokers(LogonEntry entry) => entry is LogonEntry.Broker
        ? "Parley's broker starts when you log in to this computer, and it runs this machine's node too, so there is nothing to add. "
            + "If it is not running now, start it: parley broker start\nTo have this computer run only agents instead, first: parley broker stop, then: parley autostart remove"
        : null;

    private static async Task<int> RefuseAsync(string why, TextWriter error)
    {
        await error.WriteLineAsync(why).ConfigureAwait(false);

        return Config;
    }

    private static async Task<int> UnknownAsync(string action, TextWriter error)
    {
        await error.WriteLineAsync(
            $"'{action}' is not something autostart does. It takes install, remove or status.")
            .ConfigureAwait(false);

        return Usage;
    }

    /// <summary>Installs the supervisor entry.</summary>
    /// <param name="root">Where this machine keeps its Parley files.</param>
    /// <param name="project">The one project to serve, or null to serve every project.</param>
    /// <param name="nodeConfig">The node catalogue to host from, or null for a broker alone.</param>
    /// <param name="consoleOn">Where the console should listen, or null to host none.</param>
    /// <param name="manifestToServe">The manifest to serve every project of, or null.</param>
    /// <param name="output">Where to report.</param>
    /// <param name="error">Where to report a failure.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <param name="hidden">Whether the entry should tell the broker to let go of its console window.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> InstallAsync(
        string root,
        string? project,
        string? nodeConfig,
        string? consoleOn,
        string? manifestToServe,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken,
        bool hidden)
    {
        // **The store and the endpoint come from a project or from nowhere.** A supervisor starts the
        // broker with no shell environment, so a variable read here would name something that is not
        // set at logon; what is used is the project `--project` selected.
        if (manifestToServe is null && string.IsNullOrWhiteSpace(project))
        {
            await error.WriteLineAsync(
                "This machine has no projects yet, so there is nothing for an entry to serve. Name "
                + "one in `parley`, then run this again — the entry will serve every "
                + "project on the machine, including any named afterwards.").ConfigureAwait(false);

            return Config;
        }

        // Absolute once, here, and the same string is both installed and reported. Resolving it
        // twice -- once into the entry and once into the line describing the entry -- is two
        // answers to one question that agree only while nothing changes the working directory
        // between them, and the report is the half nobody can check afterwards.
        var catalogue = nodeConfig is { Length: > 0 } named ? Path.GetFullPath(named) : null;

        // Read before the entry is replaced, because afterwards there is nothing to read. The
        // one thing a switch from a one-project entry to a manifest-serving one can lose is the
        // catalogue the old entry named on its command line. Said here, with the command that
        // fixes it, rather than left to arrive days later as a question nobody was started to answer.
        var replacing = manifestToServe is not null ? InstalledEntry.Installed() : null;

        var plan = manifestToServe is not null
            ? AutostartPlan.DescribeManifest(manifestToServe, executable: null, consoleOn, hidden)
            : AutostartPlan.Describe(root, project, executable: null, catalogue, consoleOn, hidden);

        // The directory, not the file. The broker creates the store on first run; what it cannot
        // do is create a directory that a supervisor will try to write a log into before it
        // starts.
        var directory = Path.GetDirectoryName(plan.LogPath);

        if (!string.IsNullOrEmpty(directory))
        {
            _ = Directory.CreateDirectory(directory);
        }

        var installed = plan.Supervisor switch
        {
            Supervisor.ScheduledTask when OperatingSystem.IsWindows() =>
                await InstallScheduledTaskAsync(plan, error, cancellationToken).ConfigureAwait(false),

            Supervisor.SystemdUser =>
                await InstallSystemdAsync(plan, error, cancellationToken).ConfigureAwait(false),

            Supervisor.LaunchAgent =>
                await InstallLaunchAgentAsync(plan, error, cancellationToken).ConfigureAwait(false),

            _ => false
        };

        if (!installed)
        {
            return Unavailable;
        }

        await output.WriteLineAsync(string.Create(
            CultureInfo.InvariantCulture,
            $"Parley's broker is running, and will start when you log in, as {Describe(plan.Supervisor)}."))
            .ConfigureAwait(false);

        await output.WriteLineAsync($"  runs:  {plan.CommandLine()}").ConfigureAwait(false);
        await output.WriteLineAsync($"  logs:  {plan.LogPath}").ConfigureAwait(false);

        // **Said outright rather than only inside the command line above.** It is in `runs:`, as
        // `--web-ui <url>` at the end of a line long enough that nobody reads to the end of it --
        // and it is the one thing this command prints that a person is going to type into a
        // browser, so it is not left only inside the command line.
        //
        // A statement about the entry, not about what is listening. The broker starts the web UI
        // and does not wait on it, so a held port leaves the broker serving and says so in the log
        // -- which is the line above this one. Claiming the page answers would be this command
        // reporting somebody else's success.
        await output.WriteLineAsync(WebUiLine(
            consoleOn, "none, because --no-web-ui was given. Re-run without it to add one."))
            .ConfigureAwait(false);

        // Which half was installed, said plainly, because the two are one entry and therefore
        // indistinguishable in a task list. A deployment whose node was left out looks identical
        // to one whose node is running, until a request to a repository nobody has open waits,
        // never collected, and is flagged.
        if (manifestToServe is not null)
        {
            await output.WriteLineAsync(
                $"  serves: every project in {Path.GetFullPath(manifestToServe)}, and a project " +
                "named later\n         is started within seconds, without reinstalling this.")
                .ConfigureAwait(false);

            // **One catalogue for the machine, named once.** A catalogue belongs to no project, so a
            // path per project would be this command reading a manifest field nothing else does, and
            // reporting it as fact.
            //
            // Resolved once into a local, for the reason the store path above it is: the line that
            // reports a path and the check that compares it are two answers to one question, and they
            // agree only while nothing moves underneath them.
            var hosting = MachineCatalogue(nodeConfig, manifestToServe);

            await output.WriteLineAsync($"  hosts: this machine's agents, from {hosting}")
                .ConfigureAwait(false);

            foreach (var line in ServedProjects(manifestToServe))
            {
                await output.WriteLineAsync(line).ConfigureAwait(false);
            }

            // A machine just installed names nothing, and the entry is waiting rather than broken: said, with the way on.
            if (Parley.Configuration.ProjectManifest.TryRead(manifestToServe, out var listedProjects, out _)
                && listedProjects.Count == 0)
            {
                await output.WriteLineAsync(
                    "  names: no project yet. Name the first one from `parley`;\n" +
                    "         it starts within seconds, and the web UI shows it.")
                    .ConfigureAwait(false);
            }

            // **What can be lost is specific:** the old entry hosted from one file and the new one
            // hosts from another, and every agent catalogued only in the old file stops being
            // startable at the next logon.
            if (replacing is { ServesManifest: false, NodeConfig: { Length: > 0 } dropped }
                && !SamePath(Path.GetFullPath(dropped), hosting))
            {
                await output.WriteLineAsync(
                    $"  WARNING: the entry this replaced started this machine's agents from {dropped}, " +
                    $"and this one\n         hosts from {hosting}. " +
                    "Anything catalogued only in the old file will not\n         be started. Re-run with " +
                    $"`--node-config {AutostartPlan.Quote(dropped)}` to keep the old one, or re-enrol " +
                    "those repositories.")
                    .ConfigureAwait(false);
            }
        }
        else if (catalogue is not null)
        {
            await output.WriteLineAsync($"  hosts: this machine's agents, from {catalogue}")
                .ConfigureAwait(false);
        }
        else
        {
            await output.WriteLineAsync(
                "  hosts: nothing. This entry starts the broker alone, so a request to a " +
                "repository\n         nobody has open waits, flagged, until somebody opens it. Install " +
                "with --node-config <path>\n         to have it start this machine's agents too.")
                .ConfigureAwait(false);
        }

        // Said every time rather than buried in documentation, because it is the one property of
        // this arrangement somebody can be surprised by -- and the surprise arrives days later,
        // on a machine nobody is signed into, as agents that will not answer.
        await output.WriteLineAsync(
            "  It starts at logon and stops at logout. A machine that must answer with nobody " +
            "signed in needs a system service instead, which does need administrator rights.")
            .ConfigureAwait(false);

        return 0;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task<bool> InstallScheduledTaskAsync(
        AutostartPlan plan, TextWriter error, CancellationToken cancellationToken)
    {
        await Task.CompletedTask.ConfigureAwait(false);

        try
        {
            ScheduledTasks.Register(plan.Label, plan.ScheduledTaskXml(CurrentUser()));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await error.WriteLineAsync(
                $"Could not register the scheduled task: {exception.Message}").ConfigureAwait(false);

            return false;
        }

        // Started here rather than left to the trigger, so that installing means the same thing
        // on all three supervisors. `systemctl --user enable --now` starts the unit and a launch
        // agent with RunAtLoad starts when it is bootstrapped; a logon trigger does not fire
        // until the next logon, so without this a successful install would leave nothing listening.
        try
        {
            ScheduledTasks.Start(plan.Label);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Registered, and that is the part that had to succeed -- the task will start at the
            // next logon whatever happened here. Reported rather than fatal, because failing the
            // install would throw away a correct registration over a broker that can be started
            // by hand.
            await error.WriteLineAsync(
                $"Registered the task, but could not start it now: {exception.Message}. It will " +
                "start at your next logon; until then run `parley serve` yourself.")
                .ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>Where the broker this entry starts will look for this machine's catalogue.</summary>
    /// <param name="nodeConfig">A catalogue named on this command line, or null.</param>
    /// <param name="manifestPath">The manifest the entry serves.</param>
    /// <returns>The absolute path.</returns>
    /// <remarks>
    /// <para>
    /// <b>Resolved with no environment, because the entry runs with none.</b> A supervisor starts
    /// the broker at logon, where nothing has set <c>PARLEY_NODE_CONFIG</c>. Reporting the path
    /// <i>this shell</i> would resolve would be a true-looking answer about a run that will not
    /// happen. So the variable is not consulted, and what is printed is what the logon broker gets.
    /// </para>
    /// <para>
    /// The lookup is <see cref="ProjectResolution.NodeConfig"/>'s rather than a second copy of the
    /// rule: one rule with two implementations agrees right up until it does not, and this one decides
    /// where consent to start an agent is read from.
    /// </para>
    /// </remarks>
    internal static string MachineCatalogue(string? nodeConfig, string manifestPath) =>
        Path.GetFullPath(
            ProjectResolution.NodeConfig(nodeConfig, _ => null, manifestPath).Value
            ?? Configuration.NodeCatalogue.DefaultFileName);

    /// <summary>Whether two resolved paths are the same file to this platform.</summary>
    /// <param name="left">One path.</param>
    /// <param name="right">The other.</param>
    /// <returns>True when they name the same thing.</returns>
    /// <remarks>
    /// Case-folded on Windows and not elsewhere, because the comparison decides whether to print a
    /// warning about agents that will stop being started — and a warning raised by nothing but the
    /// capitalisation of a drive letter is one somebody learns to ignore.
    /// </remarks>
    private static bool SamePath(string left, string right) =>
        string.Equals(
            left,
            right,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Every project this entry serves, with the store and endpoint each one names.</summary>
    /// <param name="manifestPath">The manifest the entry serves.</param>
    /// <returns>The lines to print, or nothing when the manifest cannot be read.</returns>
    /// <remarks>
    /// <para>
    /// <b>Both commands read this manifest and say what is in it</b>, so a two-project deployment
    /// does not print what a one-project deployment prints.
    /// </para>
    /// <para>
    /// <b>The paths, because they are rarely beside the manifest and a path somebody has to go and
    /// look up is a path they cannot check against what they meant.</b> The manifest is the only
    /// thing the entry itself names; the store is inside it, per project.
    /// </para>
    /// <para>
    /// There is one catalogue per machine, so the caller says it once above these lines rather than
    /// repeating one path under every project.
    /// </para>
    /// <para>
    /// Silent when the manifest cannot be read, because the callers have their own words for that and
    /// two messages about one file is how they come to disagree.
    /// </para>
    /// </remarks>
    internal static IReadOnlyList<string> ServedProjects(string manifestPath)
    {
        if (!Configuration.ProjectManifest.TryRead(manifestPath, out var projects, out _))
        {
            return [];
        }

        var lines = new List<string>();

        foreach (var project in projects)
        {
            lines.Add($"    {project.Name.Value}  {project.Endpoint}");
            lines.Add($"      store:     {project.Store}");

            // **The catalogue is said once for the machine, not here.** One catalogue per machine
            // means a path printed per project is either the same path repeated or a field nothing
            // reads. The store and endpoint really are per project.
        }

        return lines;
    }

    /// <summary>The account a scheduled task should run as.</summary>
    /// <returns>The user, qualified by domain where there is one.</returns>
    /// <remarks>
    /// Qualified, because a logon trigger names the account it triggers for and an unqualified
    /// name is ambiguous on a machine joined to a domain.
    /// </remarks>
    private static string CurrentUser() =>
        string.IsNullOrEmpty(Environment.UserDomainName)
            ? Environment.UserName
            : Environment.UserDomainName + "\\" + Environment.UserName;

    private static string Folders() => AutostartPlan.ProgramFolders(
        Environment.GetEnvironmentVariable("PATH"), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    private static string? Dotnet() => AutostartPlan.DotnetFolder(Environment.GetEnvironmentVariable("DOTNET_ROOT"));

    private static async Task<bool> InstallSystemdAsync(
        AutostartPlan plan, TextWriter error, CancellationToken cancellationToken)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(plan.UnitPath!)!);

        await File.WriteAllTextAsync(plan.UnitPath!, plan.SystemdUnit(Folders(), Dotnet()), cancellationToken)
            .ConfigureAwait(false);

        _ = await RunAsync("systemctl", ["--user", "daemon-reload"], cancellationToken)
            .ConfigureAwait(false);

        var enabled = await RunAsync(
            "systemctl", ["--user", "enable", "--now", plan.Label + ".service"], cancellationToken)
            .ConfigureAwait(false);

        if (enabled.ExitCode == 0)
        {
            return true;
        }

        // The unit file is left where it is. It is the useful artefact even when enabling
        // failed -- somebody without a user bus can still start it by hand, and deleting it
        // would leave them nothing to look at.
        await error.WriteLineAsync(
            $"Wrote {plan.UnitPath}, but could not enable it: {enabled.Output.Trim()}")
            .ConfigureAwait(false);

        return false;
    }

    private static async Task<bool> InstallLaunchAgentAsync(
        AutostartPlan plan, TextWriter error, CancellationToken cancellationToken)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(plan.UnitPath!)!);

        await File.WriteAllTextAsync(plan.UnitPath!, plan.LaunchAgentPlist(Folders(), Dotnet()), cancellationToken)
            .ConfigureAwait(false);

        // Unloaded first, so that reinstalling over a running agent replaces it rather than
        // being refused for already existing. The failure is ignored: not being loaded is the
        // ordinary case on a first install.
        var uid = await UidAsync(cancellationToken).ConfigureAwait(false);

        _ = await RunAsync(
            "launchctl", ["bootout", $"gui/{uid}/{plan.Label}"], cancellationToken)
            .ConfigureAwait(false);

        var loaded = await RunAsync(
            "launchctl", ["bootstrap", $"gui/{uid}", plan.UnitPath!], cancellationToken)
            .ConfigureAwait(false);

        if (loaded.ExitCode == 0)
        {
            return true;
        }

        await error.WriteLineAsync(
            $"Wrote {plan.UnitPath}, but could not load it: {loaded.Output.Trim()}")
            .ConfigureAwait(false);

        return false;
    }

    /// <summary>Removes the supervisor entry.</summary>
    /// <param name="output">Where to report.</param>
    /// <param name="error">Where to report a failure.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The exit code.</returns>
    /// <remarks>
    /// Removing the entry does not stop a broker that is already running. That is deliberate:
    /// stopping one would end every attached agent's session mid-exchange, and somebody removing
    /// an autostart entry is usually rearranging their machine rather than asking for that.
    /// </remarks>
    private static async Task<int> RemoveAsync(
        TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var plan = AutostartPlan.Describe("placeholder");

        var removed = plan.Supervisor switch
        {
            Supervisor.ScheduledTask when OperatingSystem.IsWindows() =>
                ScheduledTasks.Delete(plan.Label),

            Supervisor.SystemdUser => await RemoveSystemdAsync(plan, cancellationToken)
                .ConfigureAwait(false),

            Supervisor.LaunchAgent => await RemoveLaunchAgentAsync(plan, cancellationToken)
                .ConfigureAwait(false),

            _ => false
        };

        if (!removed)
        {
            await error.WriteLineAsync(
                "Nothing to remove: Parley's broker is not registered to start at logon here.")
                .ConfigureAwait(false);

            return 1;
        }

        await output.WriteLineAsync(
            "Removed. A broker that is already running keeps running; stop it yourself when the " +
            "agents attached to it are done.").ConfigureAwait(false);

        return 0;
    }

    /// <summary>Whether the supervisor has this entry enabled, or null when it could not be asked.</summary>
    /// <param name="plan">The entry.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>True, false, or null for could-not-tell.</returns>
    /// <remarks>
    /// <para>
    /// **Three answers, because two would have to lie about one of them.** A unit file that exists
    /// says an install got as far as writing it; whether the supervisor will act on it is a separate
    /// question, and on a machine with no systemd at all it is a question nothing can answer. The
    /// third answer is what keeps `status` from reporting good news it has not checked.
    /// </para>
    /// <para>
    /// `is-enabled` answers non-zero for a unit that exists and is disabled, which is the state this
    /// exists to catch, and also for one that is absent — harmless, since it is only asked when the
    /// file is there. A missing `systemctl` throws or exits non-zero with nothing on stdout, and that
    /// is the case told apart from a genuine "disabled" by there being no verdict to read.
    /// </para>
    /// </remarks>
    private static async Task<bool?> EnabledAsync(AutostartPlan plan, CancellationToken cancellationToken)
    {
        if (plan.Supervisor == Supervisor.LaunchAgent)
        {
            var listed = await RunAsync(
                "launchctl", ["print", $"gui/{await UidAsync(cancellationToken).ConfigureAwait(false)}/{plan.Label}"],
                cancellationToken).ConfigureAwait(false);

            return listed.Output.Length == 0 ? null : listed.ExitCode == 0;
        }

        var asked = await RunAsync(
            "systemctl", ["--user", "is-enabled", plan.Label + ".service"], cancellationToken)
            .ConfigureAwait(false);

        // No verdict at all is a machine that could not be asked -- no systemd, or no session bus.
        // A verdict of anything is an answer, and only "enabled" is a yes.
        var said = asked.Output.Trim();

        return said.Length == 0
            ? null
            : said.StartsWith("enabled", StringComparison.Ordinal);
    }

    private static async Task<bool> RemoveSystemdAsync(
        AutostartPlan plan, CancellationToken cancellationToken)
    {
        var disabled = await RunAsync(
            "systemctl", ["--user", "disable", plan.Label + ".service"], cancellationToken)
            .ConfigureAwait(false);

        // **Read before the delete, because the delete is what this reports.** Reporting only whether
        // `systemctl disable` succeeded would, on a machine where systemctl fails or is absent, delete
        // the unit file and then say there had been nothing to remove: the next thing the operator
        // does is look for what is still there. `RemoveLaunchAgentAsync` follows the same rule.
        var existed = File.Exists(plan.UnitPath);

        if (existed)
        {
            File.Delete(plan.UnitPath!);
        }

        _ = await RunAsync("systemctl", ["--user", "daemon-reload"], cancellationToken)
            .ConfigureAwait(false);

        return disabled.ExitCode == 0 || existed;
    }

    private static async Task<bool> RemoveLaunchAgentAsync(
        AutostartPlan plan, CancellationToken cancellationToken)
    {
        var uid = await UidAsync(cancellationToken).ConfigureAwait(false);

        var removed = await RunAsync(
            "launchctl", ["bootout", $"gui/{uid}/{plan.Label}"], cancellationToken)
            .ConfigureAwait(false);

        var existed = File.Exists(plan.UnitPath);

        if (existed)
        {
            File.Delete(plan.UnitPath!);
        }

        return removed.ExitCode == 0 || existed;
    }

    /// <summary>Which entry this machine has that starts Parley at logon.</summary>
    /// <returns>The broker's before the node's. Whether it is enabled is what <c>status</c> asks.</returns>
    internal static LogonEntry EntryHere() =>
        IsPresent(AutostartPlan.Describe("placeholder")) ? LogonEntry.Broker
        : IsPresent(AutostartPlan.DescribeNode("placeholder", "placeholder")) ? LogonEntry.Node
        : LogonEntry.None;

    private static bool IsPresent(AutostartPlan plan) => plan.Supervisor switch
    {
        Supervisor.ScheduledTask when OperatingSystem.IsWindows() => ScheduledTasks.Exists(plan.Label),
        _ => plan.UnitPath is { } unit && File.Exists(unit),
    };

    /// <summary>Reports whether the broker is registered to start at logon.</summary>
    /// <param name="output">Where to report.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>Zero if it is, one if it is not.</returns>
    private static async Task<int> StatusAsync(TextWriter output, CancellationToken cancellationToken)
    {
        var plan = AutostartPlan.Describe("placeholder");

        var present = IsPresent(plan);

        // **A unit file can exist and start nothing.** `install` writes the unit and then enables it,
        // and reports honestly when the enable fails -- "Wrote <path>, but could not enable it" -- so
        // this asks systemd rather than inferring from the file: "written but not enabled" and
        // "enabled" lead somewhere completely different and are indistinguishable from the outside.
        // Windows needs no such step -- `ScheduledTasks.Exists` asks the scheduler, which is the real
        // question there.
        var enabled = !present || plan.Supervisor == Supervisor.ScheduledTask
            ? null
            : await EnabledAsync(plan, cancellationToken).ConfigureAwait(false);

        // **A machine that only runs agents has the node's entry and no broker's**, and that is not something gone wrong:
        // said first, and as the answer, so "does not start on its own" is not read as the whole truth.
        var node = AutostartPlan.DescribeNode("placeholder", "placeholder");
        var nodePresent = IsPresent(node);

        if (nodePresent)
        {
            await output.WriteLineAsync(
                $"This machine's node starts at logon, as {Describe(node.Supervisor, node.Label)}: it joins every project "
                + "this machine's Agents registry includes an agent in.").ConfigureAwait(false);

            if (!present)
            {
                await output.WriteLineAsync("There is no broker entry on this machine, which only runs agents.")
                    .ConfigureAwait(false);

                return 0;
            }
        }

        await output.WriteLineAsync(
            (present, enabled) switch
            {
                (false, _) => "Parley's broker does not start on its own here. `parley autostart "
                    + "install` registers it; until then something has to run `parley serve`.",

                (true, false) => $"Parley's broker has an entry here -- {Describe(plan.Supervisor)} "
                    + "-- and it is NOT enabled, so it will not start at logon. Re-run `parley "
                    + "autostart install`, which says why if it cannot enable it.",

                (true, null) => $"Parley's broker has an entry here, as {Describe(plan.Supervisor)}. "
                    + "Whether it is enabled could not be checked on this machine, so this cannot "
                    + "say it will start at logon.",

                _ => $"Parley's broker starts at logon, as {Describe(plan.Supervisor)}.",
            })
            .ConfigureAwait(false);

        // What it serves, read back from the entry rather than remembered. The question is whether
        // the project somebody just named will come up at logon, and an entry for one project is
        // the one that will not.
        if (present && InstalledEntry.Installed() is { } entry)
        {
            await output.WriteLineAsync($"  serves: {entry.Serves}").ConfigureAwait(false);

            if (entry.ServesManifest && entry.Manifest is { Length: > 0 } served)
            {
                // **Said here as well, and read out of the entry rather than resolved in this shell.**
                // "Which file does the node read" is most of what somebody running this command is
                // asking, since it decides what can be started. The entry's own `--node-config` is
                // what the logon broker will see.
                await output.WriteLineAsync(
                    $"  hosts: this machine's agents, from {MachineCatalogue(entry.NodeConfig, served)}")
                    .ConfigureAwait(false);

                foreach (var line in ServedProjects(served))
                {
                    await output.WriteLineAsync(line).ConfigureAwait(false);
                }
            }

            // **Read out of the entry, for the same reason `install` says it: the address is in the
            // arguments and nowhere a person can see it.** This is the command somebody runs days
            // later to ask what is installed, which makes it the place they will look for the page's
            // address once they have forgotten it -- and an entry written with `--no-web-ui` answers
            // "why does that address not open" with a sentence instead of with nothing.
            await output.WriteLineAsync(WebUiLine(
                entry.Console,
                "none. This entry starts the broker without one; `parley autostart install` "
                + "registers one by default."))
                .ConfigureAwait(false);

            // **Said either way, because both states are a question somebody asks.** Without it, "why
            // does a black window appear when I log in" is answered by this line or by nothing; with
            // it, somebody wondering where the broker's output went is told it is in the log.
            await output.WriteLineAsync(
                entry.Hidden
                    ? "  window: none. The broker lets go of its console, so everything it says is "
                      + "in the log above."
                    : "  window: a console appears at logon. `parley autostart install --hidden` "
                      + "installs an entry without one.").ConfigureAwait(false);

            if (!entry.ServesManifest)
            {
                // `--project` is what narrows an entry, and omitting it is what widens one. The same
                // sentence lives in `Naming.cs`.
                await output.WriteLineAsync(
                    "  A project named after this entry was written is not served by it. " +
                    "Re-run\n  `parley autostart install` with no --project to have it serve every " +
                    "project on this machine.").ConfigureAwait(false);
            }
        }

        return present ? 0 : 1;
    }

    /// <summary>The line naming where the web UI an entry starts will listen.</summary>
    /// <param name="address">Where it listens, or null or empty when the entry starts none.</param>
    /// <param name="absent">What to say instead when there is none.</param>
    /// <returns>The line, ready to print.</returns>
    /// <remarks>
    /// <para>
    /// **One writer, because `install` and `status` answer the same question and would otherwise
    /// answer it in two spellings.** They differ in what they can say when there is no web UI --
    /// `install` knows `--no-web-ui` was given and `status` only sees an entry that names none --
    /// so that half is the caller's, and the key a person scans for is not.
    /// </para>
    /// <para>
    /// **It deliberately does not contain `--web-ui`.** `install.ps1` reads this command's output
    /// back and scrapes the address out of the `runs:` line by that flag; a second line carrying
    /// the spelling would give the scrape two things to match. `WebUiLineTests` pins it.
    /// </para>
    /// </remarks>
    internal static string WebUiLine(string? address, string absent) =>
        address is { Length: > 0 } front ? $"  web UI: {front}" : $"  web UI: {absent}";

    /// <summary>Names a supervisor's entry the way somebody would look for it.</summary>
    /// <param name="supervisor">The supervisor.</param>
    /// <param name="label">The entry's name: the broker's unless said.</param>
    /// <returns>Its name, and where to find it.</returns>
    internal static string Describe(Supervisor supervisor, string label = AutostartPlan.Name) => supervisor switch
    {
        Supervisor.ScheduledTask => $"a scheduled task called '{label}'",
        Supervisor.SystemdUser => $"the systemd user unit '{label}.service'",
        Supervisor.LaunchAgent => $"the launch agent '{label}'",
        _ => "nothing this build knows about"
    };

    /// <summary>The current user's numeric id, for launchd's domain syntax.</summary>
    /// <returns>The identifier.</returns>
    /// <remarks>
    /// launchd addresses a user's domain as <c>gui/&lt;uid&gt;</c> and there is no managed way to
    /// ask for it. Asked of <c>id</c> rather than of libc through an interop declaration, which
    /// would oblige the whole project to allow unsafe code for one integer -- a poor trade, and
    /// this file already shells out to three supervisors.
    /// </remarks>
    internal static async Task<string> UidAsync(CancellationToken cancellationToken)
    {
        var result = await RunAsync("id", ["-u"], cancellationToken).ConfigureAwait(false);

        return result.ExitCode == 0 ? result.Output.Trim() : "0";
    }

    /// <summary>Finds a program by name in the folders PATH names in full, and nowhere else.</summary>
    /// <param name="name">The program, such as <c>systemctl</c>.</param>
    /// <param name="path">The value of PATH.</param>
    /// <returns>Its full path, or null when no such folder holds one marked as a program.</returns>
    /// <remarks>
    /// <b>Never the folder the command is typed in.</b> Given a bare name, .NET looks in the current folder before PATH on
    /// Linux and macOS, so a file called <c>systemctl</c> in a repository somebody pulled would have run as the person. An
    /// empty or relative entry of PATH means the current folder too, and is passed over.
    /// </remarks>
    internal static string? OnPath(string name, string? path) =>
        (path ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(Path.IsPathFullyQualified)
            .Select(folder => Path.Combine(folder, name))
            .FirstOrDefault(Runnable);

    private static bool Runnable(string file)
    {
        try
        {
            return File.Exists(file)
                && (OperatingSystem.IsWindows()
                    || (File.GetUnixFileMode(file) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0);
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            // A link to a file that has gone exists by its name and has no mode.
            return false;
        }
    }

    /// <summary>Runs a supervisor's own command-line tool and collects what it said.</summary>
    /// <param name="fileName">The tool.</param>
    /// <param name="arguments">Its arguments, passed separately so nothing re-quotes them.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>Its exit code and its combined output.</returns>
    /// <remarks>
    /// Arguments go through <see cref="ProcessStartInfo.ArgumentList"/> rather than a single
    /// string, which is the whole reason this helper exists. A command line assembled by hand
    /// and re-parsed by the operating system is where the quoting defects live.
    /// </remarks>
    internal static async Task<(int ExitCode, string Output)> RunAsync(
        string fileName, string[] arguments, CancellationToken cancellationToken)
    {
        if (OnPath(fileName, Environment.GetEnvironmentVariable("PATH")) is not { } tool)
        {
            return (1, $"{fileName} is not on this machine's PATH");
        }

        // `CreateNoWindow` for the same reason the web UI child carries it: this runs `schtasks`,
        // `launchctl` or `systemctl`, and a console program started by a parent with no console of
        // its own is given a fresh window. Brief, and a flash nobody asked for is still a flash.
        var start = new ProcessStartInfo(tool)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(start);

            if (process is null)
            {
                return (1, $"could not start {fileName}");
            }

            var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            return (process.ExitCode,
                    (await stdout.ConfigureAwait(false)) + (await stderr.ConfigureAwait(false)));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A supervisor's tool that is not installed, or not on PATH. Reported as its own
            // failure rather than thrown, because "systemctl is not here" is a fact about the
            // machine and the caller prints it.
            return (1, exception.Message);
        }
    }
}
