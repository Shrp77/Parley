using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace Parley.Cli;

/// <summary>Runs the broker as a child process, and runs it again when it crashes.</summary>
/// <remarks>
/// <para>
/// <b>The Windows entry needs this, and only it.</b> systemd and launchd start a service again themselves. Task Scheduler has a
/// setting that reads as if it did the same, and it does not: a task whose program ended with an error was never run again
/// (tried 2026-12-25). It is for a task that could not be started.
/// </para>
/// <para>
/// <b>Only a crash is started again.</b> Zero is a broker that was stopped, and Parley's own codes (64, 69, 74, 78) are a broker
/// that said why it will not run, which it would say again for ever.
/// </para>
/// <para>
/// <b>It does next to nothing on purpose.</b> The usual cause of a crash is a machine with no memory left, so this waits on
/// one thread it already has, and treats being refused a process as one more try.
/// </para>
/// </remarks>
internal static class BrokerWatcher
{
    /// <summary>The flag on <c>serve</c> that runs it under a watcher.</summary>
    internal const string Flag = Parley.Setup.AutostartPlan.RestartAfterCrash;

    /// <summary>The flag the watcher gives its broker, which then stops when the watcher has gone.</summary>
    internal const string ChildFlag = "--until-input-closes";

    /// <summary>The option that tells a broker when the one before it crashed, so that it can be said to the person.</summary>
    internal const string CrashedAt = "--crashed-at";

    /// <summary>The wait before the first try. An install that ends both processes ends the second within it.</summary>
    internal static readonly TimeSpan First = TimeSpan.FromSeconds(5);

    /// <summary>The longest wait between tries.</summary>
    internal static readonly TimeSpan Longest = TimeSpan.FromMinutes(1);

    /// <summary>How long a broker has to run before the next crash is treated as a first one.</summary>
    internal static readonly TimeSpan Settled = TimeSpan.FromMinutes(5);

    /// <summary>Whether a broker that ended with this code crashed.</summary>
    /// <param name="exitCode">The code.</param>
    /// <returns>Whether it is one that Windows gives a process that did not choose its own.</returns>
    internal static bool Crashed(int exitCode) => exitCode is < 0 or > 255;

    /// <summary>Runs the broker until it ends without crashing.</summary>
    /// <param name="run">Runs it once, given when the one before crashed or null, and gives its exit code.</param>
    /// <param name="say">Writes a line to the broker's log.</param>
    /// <param name="wait">Waits.</param>
    /// <param name="clock">Times each run.</param>
    /// <returns>The last exit code.</returns>
    internal static int Run(Func<DateTimeOffset?, int> run, Action<string> say, Action<TimeSpan> wait, TimeProvider clock)
    {
        var next = First;
        DateTimeOffset? crashed = null;

        while (true)
        {
            var began = clock.GetTimestamp();
            string ended;

            try
            {
                var exitCode = run(crashed);

                if (!Crashed(exitCode))
                {
                    return exitCode;
                }

                crashed = clock.GetUtcNow();
                ended = string.Create(CultureInfo.InvariantCulture, $"the broker crashed (0x{exitCode:X8})");
            }
            catch (Exception refused) when (refused is Win32Exception or OutOfMemoryException or IOException)
            {
                ended = $"the broker could not be started ({refused.GetType().Name})";
            }

            if (clock.GetElapsedTime(began) >= Settled)
            {
                next = First;
            }

            say(string.Create(
                CultureInfo.InvariantCulture,
                $"{clock.GetUtcNow():yyyy-MM-ddTHH:mm:ss.fffZ} watcher: {ended}. Starting it again in {next.TotalSeconds:0} seconds."));
            wait(next);

            next = next * 2 < Longest ? next * 2 : Longest;
        }
    }

    /// <summary>Runs this program's own <c>serve</c> under a watcher.</summary>
    /// <param name="arguments">The arguments this process was given.</param>
    /// <param name="logPath">The broker's log, or null to say nothing.</param>
    /// <param name="hidden">Whether the broker gets no console window.</param>
    /// <returns>The broker's last exit code.</returns>
    internal static int Serve(IEnumerable<string> arguments, string? logPath, bool hidden)
    {
        var program = Environment.ProcessPath ?? throw new InvalidOperationException("This process has no file to start the broker from.");
        var passed = arguments.Where(argument => argument != Flag).Append(ChildFlag).ToList();

        return Run(
            crashed =>
            {
                // Its input is a pipe nothing is written to. It closes when this process ends, however it ends, and the broker
                // then stops, so stopping the entry stops both.
                var start = new ProcessStartInfo(program)
                {
                    UseShellExecute = false,
                    CreateNoWindow = hidden,
                    RedirectStandardInput = true,
                };

                foreach (var argument in passed)
                {
                    start.ArgumentList.Add(argument);
                }

                if (crashed is { } at)
                {
                    start.ArgumentList.Add(CrashedAt);
                    start.ArgumentList.Add(at.ToString("O", CultureInfo.InvariantCulture));
                }

                using var broker = Process.Start(start) ?? throw new IOException("no process was started");

                broker.WaitForExit();

                return broker.ExitCode;
            },
            line => Append(logPath, line),
            Thread.Sleep,
            TimeProvider.System);
    }

    // The broker holds the log while it runs, so it is opened for each line, and only while no broker runs.
    private static void Append(string? logPath, string line)
    {
        if (string.IsNullOrWhiteSpace(logPath))
        {
            return;
        }

        try
        {
            File.AppendAllText(logPath, line + Environment.NewLine);
        }
        catch (Exception unwritten) when (unwritten is IOException or UnauthorizedAccessException)
        {
            // The broker is started again whether or not that can be said.
        }
    }
}
