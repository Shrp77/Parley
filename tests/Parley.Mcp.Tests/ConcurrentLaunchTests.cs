using System.Diagnostics;
using Xunit;

namespace Parley.Mcp.Tests;

/// <summary>
/// Several servers attaching to one broker at the same moment.
/// </summary>
/// <remarks>
/// <para>
/// The reboot the deployment of §1 implies: every agent has its own process, so a machine coming
/// back starts all of them at once.
/// </para>
/// <para>
/// <b>Only one process opens the store, so a migration race has nowhere to occur.</b> Were each
/// server to open the database itself, two would read an empty schema version, both would apply the
/// first migration, and the loser would exit with "table agents already exists".
/// </para>
/// <para>
/// Six simultaneous attaches is worth checking against a different hazard: they all
/// register, all refresh an ownership statement, and all open a held stream, through one gate on
/// one connection. A deadlock or a lost registration there would present as one repository that
/// came up and one that did not.
/// </para>
/// <para>
/// <b>Real processes, and that is not incidental.</b> The same race written with threads inside
/// one process did not reproduce the original: four hundred attempts against the unfixed
/// migrator all passed, while twelve pairs of real processes failed two of them. Whatever
/// serialises work within a process hides exactly the interleaving that matters, so an
/// in-process version would have been a check that passed while testing nothing — and would have
/// been written first, because it is the easier one to write.
/// </para>
/// </remarks>
[Integration]
[Slow]
public sealed class ConcurrentLaunchTests : IDisposable
{
    // Six at a time, ten times over, because the window is narrow and a test that catches a
    // race only sometimes reports green on a broken migrator. One round of six caught the
    // unfixed version about a third of the time; ten independent rounds is what turns that into
    // a check worth having. The whole thing still runs in a few seconds, because a server that
    // starts is stopped immediately rather than waited on.
    private const int Servers = 6;
    private const int Rounds = 10;

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "parley-launch-" + Guid.NewGuid().ToString("N"));

    public ConcurrentLaunchTests() => Directory.CreateDirectory(_directory);

    /// <summary>Starts a broker over a fresh store, as `parley serve` does.</summary>
    /// <param name="databasePath">Where to put it.</param>
    /// <returns>The running broker.</returns>
    private static async Task<Parley.Server.ParleyServer> BrokerAsync(string databasePath)
    {
        var runtime = Parley.Server.BrokerRuntime.Open(
            Parley.Core.ProjectName.Create("test"), databasePath, Parley.Broker.BrokerOptions.Default, TimeProvider.System);

        return await Parley.Server.ParleyServer.StartAsync(runtime, "http://127.0.0.1:0");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Under the temporary path and named for a GUID. Leaving it is untidy; failing a
            // passing test over a handle the operating system has not released would be worse.
        }
    }

    /// <summary>
    /// Finds the server binary beside the tests, and how to run it.
    /// </summary>
    /// <returns>The executable to launch and the argument to pass it, if any.</returns>
    /// <remarks>
    /// <para>
    /// The native apphost when there is one, and <c>dotnet parley-mcp.dll</c> otherwise. The
    /// fallback is not hypothetical tidiness: the apphost is platform-specific and a build that
    /// suppresses it would turn this into a red test on one CI platform and green on the other
    /// two, which reads as a product defect and is not one.
    /// </para>
    /// <para>
    /// <b>From the server's own output directory, not from beside the tests.</b> A copy beside
    /// the tests breaks because this project references Parley.Server — that brings
    /// a framework reference to ASP.NET Core, whose shared framework supplies
    /// Microsoft.Extensions.Hosting, so the package copy stops being written to the output. The
    /// tests run fine on the shared framework; the MCP server is a plain console apphost and
    /// cannot find it, and fails at startup with a missing-assembly error naming a package it
    /// does reference.
    /// </para>
    /// <para>
    /// Launching what is actually shipped is the better arrangement anyway. A copy of the server
    /// assembled by a test project's dependency graph is not the thing users run.
    /// </para>
    /// </remarks>
    internal static (string FileName, string? Argument) ServerBinary()
    {
        var directory = ServerOutput();
        var apphost = Path.Combine(
            directory, OperatingSystem.IsWindows() ? "parley-mcp.exe" : "parley-mcp");

        if (File.Exists(apphost))
        {
            return (apphost, null);
        }

        var library = Path.Combine(directory, "parley-mcp.dll");

        Assert.True(File.Exists(library), $"expected the server beside the tests in {directory}");

        return ("dotnet", library);
    }

    /// <summary>Finds the MCP server's own build output.</summary>
    /// <returns>The directory it was built into.</returns>
    private static string ServerOutput()
    {
        var here = new DirectoryInfo(
            Path.GetDirectoryName(typeof(ConcurrentLaunchTests).Assembly.Location)!);

        // Up to the repository, identified by the solution file rather than by counting
        // directories: the depth differs between a plain build and a published one.
        var root = here;

        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Parley.slnx")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);

        // The same configuration and framework this test was built into, taken from its own
        // path so a Release run does not go looking in a Debug folder.
        var configuration = here.Parent!.Name;
        var framework = here.Name;

        return Path.Combine(root.FullName, "src", "Parley.Mcp", "bin", configuration, framework);
    }

    /// <summary>Starts one adapter in its checkout, on a machine whose registry is the rig's.</summary>
    /// <param name="server">The binary.</param>
    /// <param name="rig">The machine.</param>
    /// <param name="checkout">The checkout's folder.</param>
    /// <returns>The process.</returns>
    /// <remarks>
    /// Every <c>PARLEY_</c> variable this process inherited is cleared first, so a developer's own registry is never
    /// read, and only the rig's root and registry are named.
    /// </remarks>
    internal static Process Launch((string FileName, string? Argument) server, RegistryRig rig, string checkout)
    {
        var start = new ProcessStartInfo(server.FileName)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = checkout
        };

        if (server.Argument is { } argument)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var inherited in start.Environment.Keys.Where(key => key.StartsWith("PARLEY_", StringComparison.Ordinal)).ToList())
        {
            start.Environment.Remove(inherited);
        }

        start.Environment[Parley.Configuration.NodeCatalogue.PathVariable] = rig.Registry;
        start.Environment[Parley.Configuration.ProjectManifest.PathVariable] = rig.Root;
        start.Environment[Parley.Core.MachineName.Variable] = TestMachine.Name;

        return Process.Start(start)!;
    }

    [Fact]
    public async Task Every_server_attaching_at_once_comes_up()
    {
        var server = ServerBinary();
        using var rig = new RegistryRig();
        var checkouts = Enumerable.Range(0, Servers)
            .Select(i => (Role: $"repo-{i}", Checkout: rig.Checkout($"repo-{i}")))
            .ToList();

        foreach (var (role, (folder, identity)) in checkouts)
        {
            rig.Enrol(identity, role, folder);
        }

        for (var round = 0; round < Rounds; round++)
        {
            var databasePath = Path.Combine(_directory, $"round-{round}", "parley.db");

            await using var broker = await BrokerAsync(databasePath);

            var endpoint = broker.Addresses[0];
            var processes = new List<(string Agent, Process Process)>();

            // A line for each, so that the attach actually writes it. Registration is an insert that does nothing when the
            // name is known, but the ownership statement is refreshed on every attach — so this is a second write in the
            // start-up path, and the whole point of this test is that six of them at once against a new file all come up.
            foreach (var (role, (_, identity)) in checkouts)
            {
                rig.Include(identity, "test", endpoint, $"Everything to do with {role}.");
            }

            try
            {
                foreach (var (role, (folder, _)) in checkouts)
                {
                    processes.Add((role, Launch(server, rig, folder)));
                }

                // An adapter whose broker refused it still runs, so coming up is read from the broker: every one attached.
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);

                while (processes.Any(p => broker.Runtime.SessionsFor(Parley.Core.AgentName.Create(p.Agent + "@" + TestMachine.Name)) == 0)
                       && processes.All(p => !p.Process.HasExited)
                       && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(50, TestContext.Current.CancellationToken);
                }

                var absent = processes
                    .Where(p => broker.Runtime.SessionsFor(Parley.Core.AgentName.Create(p.Agent + "@" + TestMachine.Name)) == 0)
                    .Select(p => p.Agent)
                    .ToList();

                Assert.True(absent.Count == 0, $"round {round}: never attached: {string.Join(", ", absent)}");

                // Stdin is closed rather than the process being waited on, because a server
                // that got past start-up serves until its client closes the pipe and would
                // otherwise be waited on until the timeout. Closing it is what a client does on
                // shutdown, and it turns "still healthy" into an exit code: a server that came
                // up exits 0, and one that could not exits 74 having said why on stderr.
                foreach (var (_, process) in processes)
                {
                    process.StandardInput.Close();
                }

                var died = new List<string>();

                foreach (var (agent, process) in processes)
                {
                    Assert.True(
                        process.WaitForExit(TimeSpan.FromSeconds(30)),
                        $"{agent} never exited after its input closed");

                    if (process.ExitCode != 0)
                    {
                        died.Add($"{agent} exited {process.ExitCode}: " +
                                 process.StandardError.ReadToEnd().Trim());
                    }
                }

                Assert.True(
                    died.Count == 0,
                    $"round {round}: {died.Count} of {Servers} servers failed to start. " +
                    string.Join(" | ", died));
            }
            finally
            {
                foreach (var (_, process) in processes)
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }

                    process.WaitForExit(TimeSpan.FromSeconds(10));
                    process.Dispose();
                }
            }
        }
    }
}
