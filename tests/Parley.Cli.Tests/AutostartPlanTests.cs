using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// What autostart would install, checked without installing anything.
/// </summary>
/// <remarks>
/// <para>
/// This suite exists because the hand-written version of this command was wrong, and wrong in
/// the way command lines usually are. It wrapped an unspaced path in escaped quotes, which
/// <c>schtasks</c> refused with "Invalid argument/option" followed by the entire command line —
/// a message that reads as though the verb were wrong rather than the quoting.
/// </para>
/// <para>
/// So the composition is a pure function and this checks its output. Registering a task, writing
/// a unit file and loading a launch agent are all things a test cannot do to a developer's
/// machine without leaving something behind; rendering the text they would be given is both
/// testable and where the defects are.
/// </para>
/// </remarks>
[Unit]
public sealed class AutostartPlanTests
{
    // **The root, not a store.** An entry serves this machine's projects, or the one it names with
    // --project; neither a store nor a port appears in it, because both are a project's own.
    private const string Root = "/tmp/parley";

    private static AutostartPlan Plan(string? project = null) =>
        AutostartPlan.Describe(Root, project, executable: "/usr/local/bin/parley");

    [Fact]
    public void A_path_without_spaces_is_not_quoted()
    {
        // The defect this whole file is named after. Quoting is applied because a value needs it,
        // never because it might: schtasks parses the /TR value itself, and quotes around
        // something that did not need them make it reject the argument entirely.
        var command = Plan().CommandLine();

        Assert.DoesNotContain("\"", command, StringComparison.Ordinal);
        Assert.Contains("serve --config", command, StringComparison.Ordinal);
    }

    [Fact]
    public void A_path_with_spaces_is_quoted()
    {
        // The other half, and the reason quoting cannot simply be dropped. "C:/Program
        // Files/..." unquoted becomes two arguments, and the broker is handed a database path
        // that stops at the space — which it would then create, leaving an empty store beside a
        // full one.
        var plan = AutostartPlan.Describe(
            "C:/Some Folder/parley.db", executable: "C:/Program Files/parley/parley.exe");

        var command = plan.CommandLine();

        Assert.Contains("\"C:/Program Files/parley/parley.exe\"", command, StringComparison.Ordinal);
        // Through GetFullPath, because that is what the plan does and Windows normalises the
        // separators on the way. A literal here would pin one platform's spelling of a path.
        Assert.Contains(
            $"\"{Path.GetFullPath("C:/Some Folder/parley.db")}\"",
            command,
            StringComparison.Ordinal);

        // And it survives being taken apart again, which is what launchd needs.
        Assert.Contains(
            AutostartPlan.Split(plan.Arguments),
            part => part.Contains("Some Folder", StringComparison.Ordinal));
    }

    [Fact]
    public void The_store_is_made_absolute()
    {
        // A logon task has no working directory worth relying on, so a relative path installed
        // today names a different file tomorrow. The failure is quiet: a broker that comes up
        // healthy against an empty store, which looks exactly like every agent having lost its
        // registration.
        var plan = AutostartPlan.Describe("parley.db", executable: "parley");

        Assert.DoesNotContain("--db", plan.Arguments, StringComparison.Ordinal);
        Assert.Contains(Path.GetFullPath("parley.db"), plan.Arguments, StringComparison.Ordinal);
    }

    [Fact]
    public void The_log_sits_beside_the_store()
    {
        // A supervisor's stdout goes nowhere by default, so a broker that failed to start would
        // fail silently. At the root because that is the directory this machine's Parley files
        // already live in, and the one somebody hunting for the broker will already have open.
        var plan = Plan();

        Assert.Equal(Path.GetFullPath(Root), Path.GetDirectoryName(plan.LogPath));
    }

    [Fact]
    public void A_project_is_carried_when_one_was_named_and_no_endpoint_ever_is()
    {
        // **This asserted that `--listen` was carried into the entry.** It cannot be: an endpoint is a
        // project's own, recorded in its `project.json` and claimed when it was created, so an entry
        // that repeated one would be a second place the answer lives.
        //
        // What narrows an entry is the project. Asserted both ways, because an entry that quietly
        // served everything when it was asked for one project would be an installer describing a
        // deployment that is not the one running.
        Assert.DoesNotContain("--project", Plan().Arguments, StringComparison.Ordinal);
        Assert.DoesNotContain("--listen", Plan().Arguments, StringComparison.Ordinal);

        Assert.Contains("--project orders", Plan("orders").Arguments, StringComparison.Ordinal);
        Assert.DoesNotContain("--listen", Plan("orders").Arguments, StringComparison.Ordinal);
        Assert.DoesNotContain("--db", Plan("orders").Arguments, StringComparison.Ordinal);
    }

    [Fact]
    public void The_systemd_unit_restarts_a_broker_that_died_and_not_one_that_was_stopped()
    {
        var unit = Plan().SystemdUnit();

        // on-failure, not always. A broker that exited zero was stopped on purpose, and
        // restarting it would make stopping it impossible without disabling the unit as well.
        Assert.Contains("Restart=on-failure", unit, StringComparison.Ordinal);
        Assert.DoesNotContain("Restart=always", unit, StringComparison.Ordinal);

        // A user unit. The system equivalent starts before anybody logs in and needs root to
        // install, and the broker needs neither.
        Assert.Contains("WantedBy=default.target", unit, StringComparison.Ordinal);
        Assert.DoesNotContain("multi-user.target", unit, StringComparison.Ordinal);

        Assert.Contains("/usr/local/bin/parley serve --config", unit, StringComparison.Ordinal);
    }

    [Fact]
    public void An_entry_finds_the_programs_that_the_terminal_it_was_made_in_finds()
    {
        // An agent that ran in the person's terminal never started from Parley at sign-in (review, lens 3 on efe4fde8).
        var folders = AutostartPlan.ProgramFolders("/opt/50% \"x\"/bin:/tmp/x/bin:/dev/shm://tmp/x:/./TMP/x:/usr/../tmp/x:/opt/a/../b:.:bin::/usr/bin:/a\nExecStart=/b:/usr/bin", "/home/you/");

        Assert.Equal("/opt/50% \"x\"/bin:/opt/a/../b:/usr/bin:/home/you/.local/bin:/home/you/.dotnet/tools:/usr/local/bin:/bin", folders);
        Assert.Contains("\nEnvironment=\"PATH=/opt/50%% \\\"x\\\"/bin:/opt/a/../b:/usr/bin:", Plan().SystemdUnit(folders).ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains(
            "<key>PATH</key><string>/opt/50% &quot;x&quot;/bin:/opt/a/../b:/usr/bin:/home/you/.local/bin:", Plan().LaunchAgentPlist(folders), StringComparison.Ordinal);
        Assert.StartsWith("/home/you/.local/bin:", AutostartPlan.ProgramFolders(null, "/home/you"), StringComparison.Ordinal);
    }

    [Fact]
    public void An_entry_finds_a_dotnet_that_only_the_terminal_knows()
    {
        Assert.Contains("\nEnvironment=\"DOTNET_ROOT=/home/you/.dotnet\"\n", Plan().SystemdUnit("/bin", AutostartPlan.DotnetFolder("/home/you/.dotnet")).ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains(
            "<key>PATH</key><string>/bin</string><key>DOTNET_ROOT</key><string>/Users/you/.dotnet</string></dict>", Plan().LaunchAgentPlist("/bin", "/Users/you/.dotnet"), StringComparison.Ordinal);
        Assert.All((string?[])[null, "", ".dotnet", "/tmp/dotnet", "/a\nExecStart=/b"], root => Assert.Null(AutostartPlan.DotnetFolder(root)));
        Assert.DoesNotContain("DOTNET_ROOT", Plan().SystemdUnit("/bin"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_launch_agent_lists_its_arguments_separately()
    {
        // launchd takes an array rather than a command line, so a path with a space in it has to
        // survive being split. Checked as XML elements rather than as a substring, because a
        // command line that happened to appear inside one <string> would pass a looser check and
        // fail at load.
        var plan = AutostartPlan.Describe(
            "/Users/someone/Library/Application Support/parley.db", executable: "/usr/local/bin/parley");

        var plist = plan.LaunchAgentPlist();

        Assert.Contains("<string>/usr/local/bin/parley</string>", plist, StringComparison.Ordinal);
        Assert.Contains("<string>serve</string>", plist, StringComparison.Ordinal);
        Assert.Contains("<string>--config</string>", plist, StringComparison.Ordinal);
        Assert.Contains(
            $"<string>{Path.GetFullPath("/Users/someone/Library/Application Support/parley.db")}</string>",
            plist,
            StringComparison.Ordinal);

        // SuccessfulExit false, matching the systemd unit: a broker somebody stopped stays
        // stopped.
        Assert.Contains("<key>SuccessfulExit</key>", plist, StringComparison.Ordinal);
    }

    [Fact]
    public void A_label_with_markup_in_it_cannot_break_the_plist()
    {
        // The store path reaches the plist as XML content, and a path is user input in every
        // sense that matters -- somebody's directory can contain an ampersand. Unescaped it
        // produces a file launchd refuses to parse, and the symptom is an agent that never
        // loads with nothing anywhere saying why.
        var plan = AutostartPlan.Describe(
            "/tmp/odd & awkward/parley.db", executable: "/usr/local/bin/parley");

        var plist = plan.LaunchAgentPlist();

        Assert.Contains("&amp;", plist, StringComparison.Ordinal);

        // The unescaped ampersand, which is the thing launchd chokes on. This asserted the absence
        // of "awkward/parley.db" instead — a substring that survives escaping intact and is
        // *supposed* to, so the check only ever passed because Windows had rewritten the
        // separator to a backslash by the time it ran. Vacuous on one platform and wrong on the
        // other two, which is the worst of both: it was green everywhere anybody looked.
        Assert.DoesNotContain("odd & awkward", plist, StringComparison.Ordinal);
    }

    [Fact]
    public void This_platform_has_a_supervisor()
    {
        // Guards the whole suite against being vacuous on a platform nothing supports: every
        // check above would still pass against a plan that installs nothing.
        Assert.NotEqual(Supervisor.Unsupported, AutostartPlan.Detect());
    }

    [Fact]
    public void The_scheduled_task_survives_a_laptop()
    {
        // Three defaults would have killed a broker on a machine that moves, and none of them
        // would have looked like the task's fault. A scheduled task will not start on battery
        // and stops when the machine goes onto battery, both by default -- so a broker installed
        // at a desk would vanish on a train, and every agent would report a peer it could not
        // reach. The third is the execution time limit, which defaults to three days: long
        // enough that nobody connects the broker dying to the thing that started it.
        var xml = AutostartPlan
            .Describe("/tmp/parley/parley.db", executable: "/usr/local/bin/parley")
            .ScheduledTaskXml(@"EXAMPLE\someone");

        Assert.Contains(
            "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>",
            xml, StringComparison.Ordinal);

        Assert.Contains(
            "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>",
            xml, StringComparison.Ordinal);

        Assert.Contains("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>", xml, StringComparison.Ordinal);
    }

    [Fact]
    public void The_scheduled_task_asks_for_no_privilege_it_does_not_need()
    {
        // A broker binds a loopback port and writes under the user's own profile. Registering it
        // to run with the highest available privileges would mean it ran elevated for ever
        // after, for nothing -- and would make the install itself require a consent prompt.
        var xml = AutostartPlan
            .Describe("/tmp/parley/parley.db", executable: "/usr/local/bin/parley")
            .ScheduledTaskXml(@"EXAMPLE\someone");

        Assert.Contains("<RunLevel>LeastPrivilege</RunLevel>", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("HighestAvailable", xml, StringComparison.Ordinal);

        // InteractiveToken is what lets this register without a stored password.
        Assert.Contains("<LogonType>InteractiveToken</LogonType>", xml, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_supervisor_is_told_where_to_put_the_output()
    {
        // A supervisor runs a program, not a command line, so a broker started at logon has
        // nowhere for its output to go unless it writes somewhere itself. Without this a broker
        // that failed to start under a scheduled task would fail silently, and the symptom would
        // be agents refusing to launch a week later.
        var plan = AutostartPlan.Describe("/tmp/parley/parley.db", executable: "/usr/local/bin/parley");

        Assert.Contains("--log", plan.Arguments, StringComparison.Ordinal);
        Assert.Contains(plan.LogPath, plan.Arguments, StringComparison.Ordinal);
    }

    [Fact]
    public void One_entry_starts_the_broker_and_this_machine_s_node()
    {
        // The whole point of naming the catalogue in the entry: a deployment is a broker and a
        // node, and installing them as two supervisor entries is two things to install, remove,
        // and find already removed. One process hosts both, so one entry starts both.
        var plan = AutostartPlan.Describe(
            Root, executable: "/usr/local/bin/parley", nodeConfig: "/tmp/parley/node.json");

        Assert.Contains("serve --config", plan.Arguments, StringComparison.Ordinal);
        Assert.Contains("--with-node", plan.Arguments, StringComparison.Ordinal);
    }

    [Fact]
    public void The_catalogue_is_written_into_the_entry_absolute()
    {
        // The same argument the store has already won, applied to the other file this needs. A
        // logon task has no working directory worth relying on, so `node.json` installed today
        // names a different file tomorrow -- and the failure is silent in the worst way, because
        // an absent catalogue reads as a machine with no agents listed on it and joins happily
        // to say so.
        var plan = AutostartPlan.Describe(
            Root, executable: "/usr/local/bin/parley", nodeConfig: "node.json");

        Assert.Contains(
            $"--node-config {Path.GetFullPath("node.json")}", plan.Arguments, StringComparison.Ordinal);
    }

    [Fact]
    public void A_catalogue_with_a_space_in_its_path_is_quoted_like_the_store()
    {
        // %APPDATA% on Windows is under "C:/Users/<name>/AppData", which has no space -- but
        // "Program Files" and "My Documents" both do, and a catalogue path is chosen by whoever
        // installs. Unquoted it becomes two arguments and --node-config takes the first half.
        var plan = AutostartPlan.Describe(
            Root,
            executable: "/usr/local/bin/parley",
            nodeConfig: "C:/Some Folder/node.json");

        Assert.Contains(
            $"\"{Path.GetFullPath("C:/Some Folder/node.json")}\"",
            plan.Arguments,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_spaced_catalogue_survives_the_launchd_round_trip_as_one_argument()
    {
        // The plist takes an array, so the command line this class quoted is taken apart again --
        // and a --node-config that came back as two entries would hand the node the first half of
        // a path, which it would read as an absent catalogue and start nothing from.
        var plan = AutostartPlan.Describe(
            "/tmp/parley/parley.db",
            executable: "/usr/local/bin/parley",
            nodeConfig: "/tmp/Some Folder/node.json");

        var parts = AutostartPlan.Split(plan.Arguments);
        var at = parts.ToList().IndexOf("--node-config");

        Assert.True(at >= 0, "the catalogue flag did not survive the split");
        Assert.Equal(Path.GetFullPath("/tmp/Some Folder/node.json"), parts[at + 1]);
    }

    [Fact]
    public void A_catalogue_path_cannot_break_out_of_the_task_definition()
    {
        // XML metacharacters are legal in a path on the platforms this installs a plist and a
        // unit file on, and both of those are documents rather than command lines. An unescaped
        // one does not fail loudly: it produces a task definition that is either rejected as
        // malformed or, worse, parsed as something other than what was meant.
        var plan = AutostartPlan.Describe(
            "/tmp/parley/parley.db",
            executable: "/usr/local/bin/parley",
            nodeConfig: "/tmp/a&b<c>/node.json");

        var xml = plan.ScheduledTaskXml(@"EXAMPLE\someone");

        Assert.DoesNotContain("a&b<c>", xml, StringComparison.Ordinal);
        Assert.Contains("a&amp;b&lt;c&gt;", xml, StringComparison.Ordinal);
    }

    [Fact]
    public void No_catalogue_installs_a_broker_that_hosts_nothing()
    {
        // Not a default worth guessing at. Every resolution of the catalogue ends at `node.json`
        // relative to somewhere, and writing that into a logon task records a machine as able to
        // start agents it will never find. A broker alone is the honest install, and the command
        // says so rather than leaving it to be discovered.
        var plan = AutostartPlan.Describe(Root, executable: "/usr/local/bin/parley");

        Assert.DoesNotContain("--with-node", plan.Arguments, StringComparison.Ordinal);
        Assert.DoesNotContain("--node-config", plan.Arguments, StringComparison.Ordinal);
    }
}
