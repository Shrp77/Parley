using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Parley.Configuration;
using Parley.Core;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// That a web UI is announced only when it says it is serving, never because something answers at its address.
/// </summary>
/// <remarks>
/// <para>
/// <b>The defect.</b> The broker asks whether the web UI's address is taken, starts the web UI, and used to wait for a
/// connection to the address to be accepted. A program that took the address in between accepted that connection, and
/// the broker told the person to open it as this broker's web UI while the web UI failed to bind and exited (review,
/// lens 1 run B on 6561e9ea: two brokers on one port both announced, and a stand-in that bound late was announced three
/// times in three while the web UI logged AddressAlreadyInUse).
/// </para>
/// <para>
/// <b>The address is taken by this test, at the moment that matters.</b> The web UI writes its first line before it
/// builds its host and binds; the listener here is started inside the handler that reads that line, so it answers only
/// after the broker's check, which runs before the web UI is started at all. The port is this test's from the beginning
/// (<see cref="Reserved"/>), so the listener cannot come too late.
/// </para>
/// </remarks>
[Integration]
public sealed class AnAddressTakenAfterTheCheckTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"parley-taken-late-{Guid.NewGuid():N}");
    private readonly string _brokerAt = $"http://127.0.0.1:{Loopback.FreePort()}";
    private readonly int _webUiPort = Loopback.FreePort();

    public AnAddressTakenAfterTheCheckTests()
    {
        Directory.CreateDirectory(_root);

        var probe = ProjectName.Create("probe");

        ProjectManifest.Write(_root, [new ProjectSettings(probe, ProjectFolder.StoreFor(_root, probe), _brokerAt, null)]);
    }

    private string WebUiAt => $"http://127.0.0.1:{_webUiPort}";

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort; it is in a temporary directory.
        }
    }

    [Fact]
    public async Task A_web_ui_whose_address_another_program_takes_before_it_binds_is_not_announced()
    {
        // The line this listens on comes through the broker. On a loaded machine the web UI can fail to bind, and the broker
        // look for whoever holds the address, before the line is here: nothing answers yet, so the broker rightly names the
        // exit code instead. The case under test never happened then, so it is set up again.
        for (var attempt = 1; !await IsNotAnnouncedAsync(); attempt++)
        {
            Assert.True(attempt < 3, "the address was taken too late three times, so nothing was tested.");
        }
    }

    // False when the address was taken only after the broker had looked for whoever holds it.
    private async Task<bool> IsNotAnnouncedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var held = Reserved(_webUiPort);
        var said = new StringBuilder();
        var tookIt = false;

        // The real web UI, which says where it will listen before it builds its host.
        using var broker = ToolProcess.Launch(
            [("PATH", ChildLifetimeTests.WebUiOnPath())],
            "serve", "--config", _root, "--with-web-ui", "--web-ui", WebUiAt);

        void Keep(object sender, DataReceivedEventArgs line)
        {
            lock (said)
            {
                if (!tookIt && line.Data?.Contains("Parley web UI on", StringComparison.Ordinal) == true)
                {
                    held.Listen();
                    tookIt = true;
                }

                said.AppendLine(line.Data);
            }
        }

        broker.OutputDataReceived += Keep;
        broker.ErrorDataReceived += Keep;
        broker.BeginOutputReadLine();
        broker.BeginErrorReadLine();

        try
        {
            Assert.True(await Loopback.AnswersAsync(_brokerAt, ct), "the broker never answered.");

            var output = await BannerAsync(said, ct);
            bool taken;

            lock (said)
            {
                taken = tookIt;
            }

            Assert.True(taken, "the web UI never said where it would listen, so the address was never taken: " + output);
            Assert.Contains("Web UI:   did not start", output, StringComparison.Ordinal);

            if (output.Contains("did not start (parley-web-ui exited with code ", StringComparison.Ordinal))
            {
                return false;
            }

            Assert.Contains("already in use by another program", output, StringComparison.Ordinal);
            Assert.Contains("this broker's web UI is not running", output, StringComparison.Ordinal);
            Assert.Contains("The broker is still serving.", output, StringComparison.Ordinal);
            Assert.Contains("Stop that program, or give the web UI another address: for the logon task, `parley autostart install --web-ui <address>`; by hand, `parley serve --with-web-ui --web-ui <address>`.", output, StringComparison.Ordinal);
            Assert.DoesNotContain("Open that one in a browser", output, StringComparison.Ordinal);
            Assert.False(broker.HasExited, "the broker exited because its web UI could not bind.");

            return true;
        }
        finally
        {
            End(broker);
        }
    }

    [Fact]
    public async Task A_stand_in_that_binds_late_while_the_address_is_taken_is_not_announced()
    {
        // The reviewer's probe as it was run: a web UI that waits before it binds, and an address taken meanwhile.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in is a shell script.");

        var ct = TestContext.Current.CancellationToken;
        var standIn = Path.Combine(_root, "stand-in");

        Directory.CreateDirectory(standIn);

        // It says it is starting, waits a second and a half, and fails to bind as the real one does: with exit code 69.
        WriteScript(
            Path.Combine(standIn, "parley-web-ui"),
            "echo 'Parley web UI on its address. Ctrl+C stops it.'",
            "sleep 1.5",
            "echo 'The web UI did not start: Address already in use' >&2",
            "exit 69");

        using var held = Reserved(_webUiPort);
        var said = new StringBuilder();

        using var broker = ToolProcess.Launch(
            [("PATH", standIn + Path.PathSeparator + "/usr/bin:/bin")],
            "serve", "--config", _root, "--with-web-ui", "--web-ui", WebUiAt);

        void Keep(object sender, DataReceivedEventArgs line)
        {
            lock (said)
            {
                if (line.Data?.Contains("Parley web UI on", StringComparison.Ordinal) == true)
                {
                    held.Listen();
                }

                said.AppendLine(line.Data);
            }
        }

        broker.OutputDataReceived += Keep;
        broker.ErrorDataReceived += Keep;
        broker.BeginOutputReadLine();
        broker.BeginErrorReadLine();

        try
        {
            var output = await BannerAsync(said, ct);

            Assert.Contains("Web UI:   did not start", output, StringComparison.Ordinal);
            Assert.Contains("already in use by another program", output, StringComparison.Ordinal);
            Assert.DoesNotContain("Open that one in a browser", output, StringComparison.Ordinal);
        }
        finally
        {
            End(broker);
        }
    }

    [Fact]
    public async Task A_web_ui_is_announced_on_the_line_it_writes_when_it_is_serving()
    {
        // A stand-in that binds nothing at all and says it is serving: announced, because what it says is the answer.
        // Paired with the test above, where something answers at the address and nothing is announced.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in is a shell script.");

        var ct = TestContext.Current.CancellationToken;
        var standIn = Path.Combine(_root, "stand-in");

        Directory.CreateDirectory(standIn);

        // Reads its standard input until the broker closes it, as the real one does with --until-input-closes.
        WriteScript(
            Path.Combine(standIn, "parley-web-ui"),
            "echo 'a line of its own, passed on'",
            $"echo '{WebUiAddress.ServingMarker}{WebUiAt}'",
            "exec cat > /dev/null");

        var said = new StringBuilder();

        using var broker = ToolProcess.Launch(
            [("PATH", standIn + Path.PathSeparator + "/usr/bin:/bin")],
            "serve", "--config", _root, "--with-web-ui", "--web-ui", WebUiAt);

        void Keep(object sender, DataReceivedEventArgs line)
        {
            lock (said)
            {
                said.AppendLine(line.Data);
            }
        }

        broker.OutputDataReceived += Keep;
        broker.ErrorDataReceived += Keep;
        broker.BeginOutputReadLine();
        broker.BeginErrorReadLine();

        try
        {
            var output = await BannerAsync(said, ct);

            Assert.True(Loopback.CanBind(WebUiAt), "something listens at the address, so this proves nothing.");
            Assert.Contains($"Web UI:   {WebUiAt}", output, StringComparison.Ordinal);
            Assert.Contains("Open that one in a browser.", output, StringComparison.Ordinal);

            // Its other output reaches the broker's, and the line it is announced on does not.
            Assert.Contains("a line of its own, passed on", output, StringComparison.Ordinal);
            Assert.DoesNotContain(WebUiAddress.ServingMarker, output, StringComparison.Ordinal);
        }
        finally
        {
            End(broker);
        }
    }

    [Fact]
    public async Task What_the_web_ui_writes_on_its_errors_reaches_serves_error_output_and_its_log()
    {
        // The real web UI, failing to bind, says why on its standard error. That reaches serve's error output, never its
        // standard output, and the --log file, which is where a hidden logon task's broker keeps it: the web UI's errors
        // used to reach an inherited handle that such a broker points at nothing.
        var ct = TestContext.Current.CancellationToken;
        using var held = Reserved(_webUiPort);
        var said = new StringBuilder();
        var output = new StringBuilder();
        var errors = new StringBuilder();
        var log = Path.Combine(_root, "serve.log");
        var tookIt = false;

        using var broker = ToolProcess.Launch(
            [("PATH", ChildLifetimeTests.WebUiOnPath())],
            "serve", "--config", _root, "--with-web-ui", "--web-ui", WebUiAt, "--log", log);

        void Keep(StringBuilder into, DataReceivedEventArgs line)
        {
            lock (said)
            {
                if (!tookIt && line.Data?.Contains("Parley web UI on", StringComparison.Ordinal) == true)
                {
                    held.Listen();
                    tookIt = true;
                }

                said.AppendLine(line.Data);

                lock (into)
                {
                    into.AppendLine(line.Data);
                }
            }
        }

        broker.OutputDataReceived += (_, line) => Keep(output, line);
        broker.ErrorDataReceived += (_, line) => Keep(errors, line);
        broker.BeginOutputReadLine();
        broker.BeginErrorReadLine();

        try
        {
            _ = await BannerAsync(said, ct);

            const string why = "The web UI did not start on";
            var deadline = Stopwatch.StartNew();

            while (!Read(errors).Contains(why, StringComparison.Ordinal) && deadline.Elapsed < TimeSpan.FromSeconds(30))
            {
                await Task.Delay(100, ct);
            }

            Assert.True(Read(errors).Contains(why, StringComparison.Ordinal), "serve's error output never had the web UI's reason: " + Read(said));
            Assert.DoesNotContain(why, Read(output), StringComparison.Ordinal);

            // The log is opened, written and closed for each line, so it is read while serve runs.
            await using var logged = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(logged);

            Assert.Contains(why, await reader.ReadToEndAsync(ct), StringComparison.Ordinal);
        }
        finally
        {
            End(broker);
        }
    }

    // Bound and not listening: a connection is refused, so the broker's check finds the port free, and nobody else can bind it.
    // Bound only when the web UI's line was read, it could lose the port, and an exception in that handler ends the reading:
    // the test then saw nothing more and said that serve was silent for 60 seconds.
    private static Socket Reserved(int port)
    {
        var held = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { ExclusiveAddressUse = true };

        held.Bind(new IPEndPoint(IPAddress.Loopback, port));

        return held;
    }

    // A stand-in web UI. Serve asks the tool for its version as it starts, so that is answered and nothing else is.
    private static void WriteScript(string path, params string[] lines)
    {
        File.WriteAllLines(path, ["#!/bin/sh", "[ \"$1\" = --version ] && exit 0", .. lines]);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static async Task<string> BannerAsync(StringBuilder said, CancellationToken ct)
    {
        var deadline = Stopwatch.StartNew();

        // The closing rule, so the whole block is read: the reason is on the line after the address.
        while (!Read(said).Contains("no browser needed", StringComparison.Ordinal) && deadline.Elapsed < TimeSpan.FromSeconds(60))
        {
            await Task.Delay(100, ct);
        }

        var output = Read(said);

        Assert.True(output.Contains("Web UI:", StringComparison.Ordinal), "no Web UI line within 60s. It said: " + output);

        return output;
    }

    private static string Read(StringBuilder said)
    {
        lock (said)
        {
            return said.ToString();
        }
    }

    private static void End(Process broker)
    {
        if (!broker.HasExited)
        {
            broker.Kill(entireProcessTree: true);
            broker.WaitForExit(10_000);
        }
    }
}
