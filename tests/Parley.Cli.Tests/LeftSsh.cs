using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>An SSH that runs and is noted for a key, as one that a node which was ended by force left behind.</summary>
/// <remarks>The real one, because Parley ends nothing that is not called <c>ssh</c>. It waits for a server on loopback that never says a word.</remarks>
internal sealed class LeftSsh : IDisposable
{
    private readonly TcpListener _silent = new(IPAddress.Loopback, 0);
    private readonly Process _ssh;

    private LeftSsh(string ssh, string key, bool numbered, int later)
    {
        _silent.Start();
        var start = new ProcessStartInfo(ssh) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true, RedirectStandardOutput = true };

        foreach (var argument in new[]
        {
            "-N", "-T", "-F", "none", "-i", key, "-o", "BatchMode=yes", "-o", "UserKnownHostsFile=none", "-o", "GlobalKnownHostsFile=none",
            "-p", ((IPEndPoint)_silent.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture), "-l", "you", "127.0.0.1",
        })
        {
            start.ArgumentList.Add(argument);
        }

        _ssh = Process.Start(start)!;
        Note = key + ".running";
        _ = Directory.CreateDirectory(Path.GetDirectoryName(key)!);
        File.WriteAllText(
            Note, string.Create(CultureInfo.InvariantCulture, $"{(numbered ? _ssh.Id : "starting")} {(_ssh.StartTime.ToUniversalTime().Ticks / TimeSpan.TicksPerSecond) + later}"));
    }

    /// <summary>Where it is noted.</summary>
    public string Note { get; }

    /// <summary>Whether it has ended.</summary>
    public bool Ended => _ssh.HasExited;

    /// <summary>Starts one, or skips the test where there is no SSH.</summary>
    /// <param name="key">The file of the key.</param>
    /// <param name="numbered">Whether the node lived long enough to note its number.</param>
    /// <param name="later">How many seconds after its start the note says that it started.</param>
    /// <returns>It, running.</returns>
    public static LeftSsh Start(string key, bool numbered = true, int later = 0)
    {
        var ssh = AutostartCommand.OnPath(OperatingSystem.IsWindows() ? "ssh.exe" : "ssh", Environment.GetEnvironmentVariable("PATH"));
        Assert.SkipWhen(ssh is null, "This computer has no SSH.");

        return new LeftSsh(ssh!, key, numbered, later);
    }

    public void Dispose()
    {
        if (!_ssh.HasExited)
        {
            _ssh.Kill();
            _ = _ssh.WaitForExit(5000);
        }

        _ssh.Dispose();
        _silent.Dispose();
    }
}
