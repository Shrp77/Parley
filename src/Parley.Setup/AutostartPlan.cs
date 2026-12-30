using System.Globalization;
using System.Security;

namespace Parley.Setup;

/// <summary>
/// Which supervisor a platform uses to start a broker when somebody logs in.
/// </summary>
public enum Supervisor
{
    /// <summary>Nothing here knows how to do it.</summary>
    Unsupported = 0,

    /// <summary>A Windows scheduled task, triggered at logon.</summary>
    ScheduledTask,

    /// <summary>A systemd user unit.</summary>
    SystemdUser,

    /// <summary>A launchd agent in the user's own LaunchAgents.</summary>
    LaunchAgent
}

/// <summary>
/// What installing autostart would do, worked out before anything is done.
/// </summary>
/// <param name="Supervisor">Which supervisor this platform uses.</param>
/// <param name="Label">What the installed thing is called.</param>
/// <param name="Executable">The broker binary to run.</param>
/// <param name="Arguments">What to pass it.</param>
/// <param name="LogPath">Where its output goes.</param>
/// <param name="UnitPath">The file to write, for platforms that install a file.</param>
/// <remarks>
/// <para>
/// Separated from the doing so that the hard part can be tested. Nothing here registers
/// anything: it renders a task definition, a unit file or a property list, and every defect this
/// feature is likely to have is a quoting or path defect visible in that text. A design that
/// composed and executed in one step could only be tested by installing something.
/// </para>
/// <para>
/// <b>Everything is user-level, on every platform, and that is the decision rather than a
/// limitation.</b> A broker binds a loopback port and writes to a file under the user's own
/// profile; it needs no privilege it does not already have, and asking for some would mean
/// every future start ran elevated. The consequence is that it starts at logon and stops at
/// logout, which is right for a machine somebody works at and wrong for a server nobody logs
/// into — see the remarks on <see cref="Describe"/>.
/// </para>
/// </remarks>
public sealed record AutostartPlan(
    Supervisor Supervisor,
    string Label,
    string Executable,
    string Arguments,
    string LogPath,
    string? UnitPath)
{
    /// <summary>What the installed thing is called, on every platform.</summary>
    /// <remarks>
    /// <para>
    /// One name, so that finding it does not depend on knowing which platform installed it.
    /// Recognisable in a task list without being so generic that it collides with something
    /// else somebody installed.
    /// </para>
    /// <para>
    /// <b>One entry, which starts three things.</b> The process it launches hosts the broker, this
    /// machine's node, and the operator's console, so a deployment needs a single supervisor entry
    /// rather than one per part. The name is the handle by which <c>remove</c> finds what
    /// <c>install</c> left behind.
    /// </para>
    /// </remarks>
    public const string Name = "parley-broker";

    /// <summary>
    /// Works out what installing would do on this machine.
    /// </summary>
    /// <param name="root">Where this machine keeps its Parley files.</param>
    /// <param name="project">
    /// The one project this entry should serve, or null to serve every project on the machine.
    /// </param>
    /// <param name="executable">The broker binary, or null to use the running one.</param>
    /// <param name="nodeConfig">
    /// The node catalogue to host this machine's agents from, or null to install a broker that
    /// hosts no node.
    /// </param>
    /// <param name="consoleOn">
    /// Where the operator's console should listen, or null to install a broker that hosts none.
    /// </param>
    /// <param name="hidden">
    /// Whether the broker should let go of its console window. A logon entry starts a console
    /// program in the person's own session, so without this one appears on their desktop every time
    /// they log in.
    /// </param>
    /// <returns>The plan.</returns>
    /// <exception cref="ArgumentException"><paramref name="root"/> is blank.</exception>
    /// <remarks>
    /// <para>
    /// The root is required and is resolved to an absolute path. A logon task has no working
    /// directory worth relying on, so a relative path installed today would name a different
    /// folder tomorrow — and the failure is a broker that comes up healthy against an empty
    /// store, which reads as every agent having lost its registration.
    /// </para>
    /// <para>
    /// The executable defaults to the running process rather than to whatever is on PATH at
    /// logon. A logon task runs with a PATH the user did not choose and may not include the
    /// .NET tools directory; more to the point, the broker somebody is installing is the one
    /// they just ran.
    /// </para>
    /// </remarks>
    public static AutostartPlan Describe(
        string root,
        string? project = null,
        string? executable = null,
        string? nodeConfig = null,
        string? consoleOn = null,
        bool hidden = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);

        var machine = Path.GetFullPath(root);

        // At the root, because that is the directory this machine's Parley files already live in.
        var log = Path.Combine(machine, Name + ".log");

        // --log rather than a shell redirection, which is the shape this took first. A
        // supervisor's Exec action runs a program, not a command line, so redirecting means
        // wrapping the broker in cmd.exe or sh -c and quoting a path twice -- for the one
        // feature whose absence is silent. The broker writing its own log needs no wrapper on
        // any platform, and the same argument is testable everywhere.
        // A narrowed entry names a project; where its store is and what port it holds are that
        // project's own business.
        var arguments = project is { Length: > 0 } named
            ? string.Create(CultureInfo.InvariantCulture,
                $"serve --config {Quote(machine)} --project {Quote(named)} --log {Quote(log)}")
            : string.Create(CultureInfo.InvariantCulture,
                $"serve --config {Quote(machine)} --log {Quote(log)}");

        // The catalogue is written in absolute, for the same reason the store is: a logon task
        // has no working directory worth relying on.
        //
        // It is written into the entry at all rather than left to PARLEY_NODE_CONFIG because
        // whether a supervisor sees that variable depends on which supervisor it is -- a logon
        // task inherits the user's environment, a systemd user unit has its own -- and because
        // `setx` does not affect the session it is typed in, so the check somebody runs to
        // confirm it worked is made in the one process that cannot see it. An argument is read
        // the same way by all three, and is visible in `autostart status`.
        if (nodeConfig is { Length: > 0 } catalogue)
        {
            arguments = string.Create(CultureInfo.InvariantCulture,
                $"{arguments} --with-node --node-config {Quote(Path.GetFullPath(catalogue))}");
        }

        // The console, for the same reason as the node and with the same shape. A person's own
        // window is the one attachment nothing can give a turn to, so
        // the console is not a convenience beside the deployment — it is how a person takes part
        // in one without falling into that hole. An entry that started the broker and left the
        // console to be remembered would be an entry that works for agents and not for people.
        //
        // The address is written in whenever there is one, including the default. `autostart
        // status` prints these arguments, and "where is my console" answered by an absence is the
        // question this exists to stop being asked.
        if (consoleOn is { Length: > 0 } front)
        {
            arguments = string.Create(CultureInfo.InvariantCulture,
                $"{arguments} --with-web-ui --web-ui {Quote(front)}");
        }

        // **Last, so that `autostart status` reads it at the end where a person will see it.** The
        // entry starts a console program in somebody's own session, which is what puts a window on
        // their desktop at every logon; this is the broker letting go of it. Written into the
        // arguments rather than into the task's own settings because Task Scheduler's `Hidden` flag
        // controls whether the task is listed, not whether a window appears -- and because a systemd
        // unit and a launchd job read arguments too, while none of them shares that setting.
        if (hidden)
        {
            arguments = string.Create(CultureInfo.InvariantCulture, $"{arguments} --hidden");
        }

        return Compose(executable ?? Environment.ProcessPath ?? "parley", arguments, log);
    }

    /// <summary>
    /// Works out what installing an entry that serves the manifest would do on this machine.
    /// </summary>
    /// <param name="manifestPath">The manifest whose projects the entry serves.</param>
    /// <param name="executable">The broker binary, or null to use the running one.</param>
    /// <param name="consoleOn">
    /// Where the operator's console should listen, or null to install a broker that hosts none.
    /// </param>
    /// <param name="hidden">
    /// Whether the broker should let go of its console window, so that a logon does not put one on
    /// the person's desktop.
    /// </param>
    /// <returns>The plan.</returns>
    /// <exception cref="ArgumentException"><paramref name="manifestPath"/> is blank.</exception>
    /// <remarks>
    /// <para>
    /// <b>No store and no port, because each project holds its own.</b> SPEC.md §4.1 gives every
    /// project its own store and endpoint and says one process may host them all; <c>serve</c>
    /// with nothing named does exactly that.
    /// </para>
    /// <para>
    /// The manifest's path is written in, for the reason the catalogue is in
    /// <see cref="Describe"/>: whether a supervisor sees <c>PARLEY_CONFIG</c> depends on which
    /// supervisor it is, and an argument is read the same way by all three and is visible in
    /// <c>autostart status</c>. The log goes beside the manifest rather than beside a store,
    /// because there is no single store to be beside.
    /// </para>
    /// <para>
    /// <c>--with-node</c> is always written. With several projects the broker hosts a node in each
    /// one whose entry names a catalogue, so a project catalogued after this was installed is
    /// hosted within seconds, without the entry changing — the broker watches the manifest — and
    /// a manifest in which none is catalogued is reported by the broker rather than refused here.
    /// </para>
    /// </remarks>
    public static AutostartPlan DescribeManifest(
        string manifestPath,
        string? executable = null,
        string? consoleOn = null,
        bool hidden = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);

        // The root itself: its parent would put the broker's log beside the Parley folder.
        var root = Path.GetFullPath(manifestPath);

        var log = Path.Combine(root, Name + ".log");

        var arguments = string.Create(CultureInfo.InvariantCulture,
            $"serve --config {Quote(root)} --log {Quote(log)} --with-node");

        if (consoleOn is { Length: > 0 } front)
        {
            arguments = string.Create(CultureInfo.InvariantCulture,
                $"{arguments} --with-web-ui --web-ui {Quote(front)}");
        }

        // **Last, so that `autostart status` reads it at the end where a person will see it.** The
        // entry starts a console program in somebody's own session, which is what puts a window on
        // their desktop at every logon; this is the broker letting go of it. Written into the
        // arguments rather than into the task's own settings because Task Scheduler's `Hidden` flag
        // controls whether the task is listed, not whether a window appears -- and because a systemd
        // unit and a launchd job read arguments too, while none of them shares that setting.
        if (hidden)
        {
            arguments = string.Create(CultureInfo.InvariantCulture, $"{arguments} --hidden");
        }

        return Compose(executable ?? Environment.ProcessPath ?? "parley", arguments, log);
    }

    /// <summary>What asks <c>serve</c> to start its broker again after a crash.</summary>
    public const string RestartAfterCrash = "--restart-after-crash";

    // Before --hidden, which is written last so that a person reads it at the end.
    private static string WithRestart(string arguments) => arguments.EndsWith(" --hidden", StringComparison.Ordinal)
        ? $"{arguments[..^" --hidden".Length]} {RestartAfterCrash} --hidden"
        : $"{arguments} {RestartAfterCrash}";

    /// <summary>The plan for this platform, given what it runs and where it logs.</summary>
    /// <param name="binary">The broker binary.</param>
    /// <param name="arguments">What to pass it.</param>
    /// <param name="log">Where its output goes.</param>
    /// <param name="label">What the entry is called: the broker's, unless it is the node's.</param>
    /// <returns>The plan.</returns>
    /// <remarks>
    /// The one place the supervisor is chosen and the unit path derived.
    /// </remarks>
    private static AutostartPlan Compose(string binary, string arguments, string log, string label = Name) =>
        Detect() switch
        {
            // Task Scheduler does not start a crashed program again, so the broker is asked to run under a watcher that does.
            Setup.Supervisor.ScheduledTask => new AutostartPlan(
                Setup.Supervisor.ScheduledTask, label, binary,
                label == Name ? WithRestart(arguments) : arguments, log, null),

            Setup.Supervisor.SystemdUser => new AutostartPlan(
                Setup.Supervisor.SystemdUser, label, binary, arguments, log,
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".config", "systemd", "user", label + ".service")),

            Setup.Supervisor.LaunchAgent => new AutostartPlan(
                Setup.Supervisor.LaunchAgent, label, binary, arguments, log,
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library", "LaunchAgents", label + ".plist")),

            _ => new AutostartPlan(
                Setup.Supervisor.Unsupported, label, binary, arguments, log, null)
        };

    /// <summary>What the entry that runs only this machine's node is called.</summary>
    /// <remarks>
    /// <b>One, whatever the projects</b> (SPEC.md §4.1.2): the node is one process for the machine, with a loop for each
    /// project its Agents registry includes an agent in, so a checkout in two projects is one process. An entry per project
    /// would be two processes, and two tables of running agents.
    /// </remarks>
    public const string NodeName = "parley-node";

    /// <summary>Whether this entry runs only this machine's node, on a machine with no broker of its own.</summary>
    public bool IsNode => string.Equals(Label, NodeName, StringComparison.Ordinal);

    /// <summary>Works out what installing the entry that runs only this machine's node would do.</summary>
    /// <param name="root">This machine's root.</param>
    /// <param name="nodeConfig">This machine's Agents registry.</param>
    /// <param name="executable">The binary to run, or null for this one.</param>
    /// <param name="hidden">Whether the node should let go of its console window.</param>
    /// <returns>The plan.</returns>
    /// <exception cref="ArgumentException"><paramref name="root"/> or <paramref name="nodeConfig"/> is blank.</exception>
    /// <remarks>
    /// <para>
    /// <b>For a machine that only runs agents</b>: <c>parley up</c> with no project, which joins every project the
    /// registry includes an agent in, each at its own broker, most often through a tunnel. A machine with a broker of its own
    /// has no need of it: <see cref="Name"/>'s entry runs <c>serve --with-node</c>, which hosts the same node.
    /// </para>
    /// <para>
    /// <c>--keep-trying</c> is always written: nobody is watching this one, and a tunnel that comes up after the machine
    /// does is an ordinary start. The registry and the root are absolute for the reason <see cref="Describe"/> gives.
    /// </para>
    /// </remarks>
    public static AutostartPlan DescribeNode(string root, string nodeConfig, string? executable = null, bool hidden = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeConfig);

        var machine = Path.GetFullPath(root);
        var log = Path.Combine(machine, NodeName + ".log");

        var arguments = string.Create(CultureInfo.InvariantCulture,
            $"up --config {Quote(machine)} --keep-trying --node-config {Quote(Path.GetFullPath(nodeConfig))} --log {Quote(log)}");

        // Last, as on the broker's entry, so `autostart status` reads it where a person will see it.
        if (hidden)
        {
            arguments = string.Create(CultureInfo.InvariantCulture, $"{arguments} --hidden");
        }

        return Compose(executable ?? Environment.ProcessPath ?? "parley", arguments, log, NodeName);
    }

    /// <summary>Which supervisor this platform uses.</summary>
    /// <returns>The supervisor.</returns>
    /// <remarks>
    /// Named <c>Detect</c> rather than <c>Supervisor</c> because the record already has a
    /// property by that name. The two would be the same word meaning "which kind is this" and
    /// "which kind would this machine use", which is close enough to confuse and different
    /// enough to matter.
    /// </remarks>
    public static Supervisor Detect() =>
        OperatingSystem.IsWindows() ? Setup.Supervisor.ScheduledTask
        : OperatingSystem.IsMacOS() ? Setup.Supervisor.LaunchAgent
        : OperatingSystem.IsLinux() ? Setup.Supervisor.SystemdUser
        : Setup.Supervisor.Unsupported;

    /// <summary>Where anybody on the computer may make a folder.</summary>
    private static readonly string[] Temporary = ["/tmp", "/var/tmp", "/dev/shm", "/run/shm", "/private/tmp", "/private/var/tmp"];

    /// <summary>The folders an entry on Linux or macOS looks for programs in.</summary>
    /// <param name="path">The <c>PATH</c> of the terminal the entry is made in.</param>
    /// <param name="home">The person's home folder.</param>
    /// <returns>The value for the entry.</returns>
    /// <remarks>
    /// <b>A program started at sign-in there gets a short <c>PATH</c></b>, without the folders that agents and .NET tools are installed to, so an
    /// agent that ran in the person's terminal never started from Parley. Those two are added when the terminal lacks them. A folder that is
    /// not named in full would mean another one for each agent, and is left out, as is one with a sign that could end the line it is written on, and
    /// a temporary one: it is gone after a restart, and somebody else could then make it.
    /// </remarks>
    public static string ProgramFolders(string? path, string home)
    {
        ArgumentNullException.ThrowIfNull(home);

        var own = home.TrimEnd('/');

        return string.Join(':', (path ?? string.Empty).Split(':')
            .Concat([$"{own}/.local/bin", $"{own}/.dotnet/tools", "/usr/local/bin", "/usr/bin", "/bin"])
            .Where(Lasts)
            .Distinct(StringComparer.Ordinal));
    }

    /// <summary>The folder .NET is in, when only the terminal knows it.</summary>
    /// <param name="root">The <c>DOTNET_ROOT</c> of the terminal the entry is made in.</param>
    /// <returns>The value for the entry, or null.</returns>
    /// <remarks>A .NET unpacked in the person's own folder is found by this alone. Without it the entry's program ends at once, each time.</remarks>
    public static string? DotnetFolder(string? root) => root is not null && Lasts(root) ? root : null;

    private static bool Lasts(string folder)
    {
        // One folder can be written in many ways, and a Mac does not tell large letters from small ones.
        List<string> parts = [];

        foreach (var part in folder.Split('/').Where(static part => part is not ("" or ".")))
        {
            if (part != "..")
            {
                parts.Add(part);
            }
            else if (parts.Count > 0)
            {
                parts.RemoveAt(parts.Count - 1);
            }
        }

        var plain = '/' + string.Join('/', parts) + '/';

        return folder.StartsWith('/') && !folder.Any(char.IsControl) && !Temporary.Any(at => plain.StartsWith(at + '/', StringComparison.OrdinalIgnoreCase));
    }

    private static List<(string Name, string Value)> Given(string? folders, string? dotnet) =>
        [.. folders is null ? Array.Empty<(string, string)>() : [("PATH", folders)], .. dotnet is null ? Array.Empty<(string, string)>() : [("DOTNET_ROOT", dotnet)]];

    /// <summary>
    /// The systemd unit that runs this broker.
    /// </summary>
    /// <param name="folders">What <see cref="ProgramFolders"/> gave, or null to leave them to systemd.</param>
    /// <param name="dotnet">What <see cref="DotnetFolder"/> gave, or null.</param>
    /// <returns>The unit file's content.</returns>
    /// <remarks>
    /// <para>
    /// A user unit, under <c>~/.config/systemd/user</c>. The system equivalent would start
    /// before anybody logs in and would need root to install, and the broker needs neither.
    /// </para>
    /// <para>
    /// <c>Restart=on-failure</c> rather than <c>always</c>: a broker that exits zero was stopped
    /// deliberately, and restarting it would make stopping it impossible without also disabling
    /// the unit. One that dies is a different matter, and an adapter re-attaches when it comes
    /// back.
    /// </para>
    /// <para>
    /// <b>A node's entry is not restarted after exit 78.</b> A node that keeps trying waits out an unreachable broker by
    /// itself, so it exits 78 only when a broker refused it (another protocol, or a registry nobody can read), and starting
    /// it again every five seconds would say the same refusal for ever. launchd's plist leaves out <c>KeepAlive</c> for the
    /// same reason, as it cannot name an exit status.
    /// </para>
    /// </remarks>
    public string SystemdUnit(string? folders = null, string? dotnet = null) =>
        $"""
        [Unit]
        Description={(IsNode ? "Parley node: starts this machine's agents" : "Parley broker: the one process that owns the store")}
        Documentation=https://github.com/Shrp77/Parley

        [Service]
        Type=simple
        ExecStart={Executable} {Arguments}{string.Concat(Given(folders, dotnet).Select(one => $"\nEnvironment=\"{one.Name}={InUnit(one.Value)}\""))}
        Restart=on-failure
        RestartSec=5{(IsNode ? "\nRestartPreventExitStatus=78" : string.Empty)}
        StandardOutput=append:{LogPath}
        StandardError=append:{LogPath}

        [Install]
        WantedBy=default.target

        """;

    /// <summary>
    /// The launchd property list that runs this broker.
    /// </summary>
    /// <param name="folders">As for <see cref="SystemdUnit"/>.</param>
    /// <param name="dotnet">As for <see cref="SystemdUnit"/>.</param>
    /// <returns>The plist's content.</returns>
    /// <remarks>
    /// <c>RunAtLoad</c> with <c>KeepAlive</c> restricted to a failed exit, matching the systemd
    /// unit: a broker somebody stopped stays stopped.
    /// </remarks>
    public string LaunchAgentPlist(string? folders = null, string? dotnet = null) =>
        $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
            <key>Label</key>
            <string>{Escape(Label)}</string>
            <key>ProgramArguments</key>
            <array>
        {ProgramArguments()}
            </array>{(Given(folders, dotnet) is { Count: > 0 } given ? $"\n    <key>EnvironmentVariables</key><dict>{string.Concat(given.Select(one => $"<key>{one.Name}</key><string>{Escape(one.Value)}</string>"))}</dict>" : string.Empty)}
            <key>RunAtLoad</key>
            <true/>
            {(IsNode ? string.Empty : "<key>KeepAlive</key><dict><key>SuccessfulExit</key><false/></dict>")}
            <key>StandardOutPath</key>
            <string>{Escape(LogPath)}</string>
            <key>StandardErrorPath</key>
            <string>{Escape(LogPath)}</string>
        </dict>
        </plist>

        """;

    /// <summary>
    /// The executable and its arguments as one command line, for reporting.
    /// </summary>
    /// <returns>The command, quoted only where it needs to be.</returns>
    /// <remarks>
    /// Printed back to whoever ran the install so they can see what will run. Nothing parses it:
    /// every supervisor is handed the program and its arguments separately, which is what stops
    /// this being another place a path with a space in it can come apart.
    /// </remarks>
    public string CommandLine() =>
        $"{Quote(Executable)} {Arguments}";

    /// <summary>
    /// The scheduled task that runs this broker.
    /// </summary>
    /// <param name="user">The account the task runs as, as <c>DOMAIN\\user</c>.</param>
    /// <returns>The task definition, in Task Scheduler's own XML.</returns>
    /// <exception cref="ArgumentException"><paramref name="user"/> is blank.</exception>
    /// <remarks>
    /// <para>
    /// <b>Registered through the Task Scheduler API rather than through <c>schtasks.exe</c>,
    /// and that is what makes it installable without elevation.</b> The two are not equivalent:
    /// <c>schtasks /Create</c> refuses with "Access is denied" from an ordinary shell, while the
    /// same task registered through the API succeeds. Both were tried; the difference is not
    /// documented anywhere obvious and cost an afternoon.
    /// </para>
    /// <para>
    /// <b>Three of these settings exist because the defaults would kill a broker on a laptop.</b>
    /// A scheduled task will not start on battery and stops when the machine goes onto battery,
    /// both by default — so a broker installed on a workstation would come up at a desk and
    /// vanish on a train, and every agent would report that it could not be reached. The third
    /// is the execution time limit, which defaults to three days: long enough that nobody
    /// connects the broker dying to the task that started it.
    /// </para>
    /// <para>
    /// <c>LeastPrivilege</c>, explicitly. A broker binds a loopback port and writes under the
    /// user's own profile; a task registered to run with the highest available privileges would
    /// run elevated for ever after, for nothing.
    /// </para>
    /// </remarks>
    public string ScheduledTaskXml(string user)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(user);

        return $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Description>Parley broker: the one process that owns the store.</Description>
            <URI>\{Escape(Label)}</URI>
          </RegistrationInfo>
          <Triggers>
            <LogonTrigger>
              <Enabled>true</Enabled>
              <UserId>{Escape(user)}</UserId>
            </LogonTrigger>
          </Triggers>
          <Principals>
            <Principal id="Author">
              <UserId>{Escape(user)}</UserId>
              <LogonType>InteractiveToken</LogonType>
              <RunLevel>LeastPrivilege</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <StartWhenAvailable>true</StartWhenAvailable>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <Enabled>true</Enabled>
            <Hidden>false</Hidden>
          </Settings>
          <Actions Context="Author">
            <Exec>
              <Command>{Escape(Executable)}</Command>
              <Arguments>{Escape(Arguments)}</Arguments>
            </Exec>
          </Actions>
        </Task>
        """;
    }

    /// <summary>Quotes a value only if it contains something that needs it.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The value, quoted or not.</returns>
    public static string Quote(string value) =>
        value.Contains(' ', StringComparison.Ordinal) ? $"\"{value}\"" : value;

    // systemd reads % as the start of a name of its own, and \ and " as in a quoted text.
    private static string InUnit(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\"", "\\\"", StringComparison.Ordinal)
        .Replace("%", "%%", StringComparison.Ordinal);

    /// <summary>Escapes a value for XML content.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The escaped value.</returns>
    private static string Escape(string value) => SecurityElement.Escape(value) ?? value;

    /// <summary>Renders the executable and its arguments as plist array entries.</summary>
    /// <returns>The entries, one per line.</returns>
    /// <remarks>
    /// launchd takes an array rather than a command line, so the arguments are split here — and
    /// split on the quoting this class produced rather than naively on spaces, because a store
    /// path with a space in it would otherwise become two arguments and the broker would be
    /// handed a database it could not open.
    /// </remarks>
    private string ProgramArguments()
    {
        var parts = new List<string> { Executable };
        parts.AddRange(Split(Arguments));

        return string.Join(
            Environment.NewLine,
            parts.Select(p => $"        <string>{Escape(p)}</string>"));
    }

    /// <summary>Splits a command line, respecting the quoting <see cref="Quote"/> applies.</summary>
    /// <param name="arguments">The command line.</param>
    /// <returns>The arguments.</returns>
    /// <remarks>
    /// Public because it is half of a pair: this class quotes a command line and then takes it
    /// apart again for launchd, and a round trip that loses a path with a space in it is the
    /// defect worth checking directly rather than through the plist it ends up in.
    /// </remarks>
    public static IReadOnlyList<string> Split(string arguments)
    {
        var parts = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;

        foreach (var c in arguments)
        {
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (c == ' ' && !quoted)
            {
                if (current.Length > 0)
                {
                    parts.Add(current.ToString());
                    _ = current.Clear();
                }
            }
            else
            {
                _ = current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            parts.Add(current.ToString());
        }

        return parts;
    }
}
