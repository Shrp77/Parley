using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Parley.Setup;

namespace Parley.Cli;

/// <summary>Keeps the connections to other computers open while this machine's node runs (feature 082).</summary>
/// <param name="ssh">This computer's SSH, or null when it has none.</param>
/// <param name="file">The file of connections.</param>
/// <param name="output">Where to report.</param>
/// <remarks>
/// <b>The file is watched</b>, as the Agents registry is: a computer connected while this runs is reached at once, and one that was removed is let go. A file
/// that cannot be read changes nothing until it can. One that is not there costs a look every two seconds and nothing else.
/// <b>One node of a machine keeps a connection.</b> It holds a file for as long, which the system lets go of when the node ends in any way. A second
/// node waits for that, and an SSH that is noted while nobody holds the file was left behind. One whose connection is no longer recorded is ended by
/// whichever node looks next, because nobody will open that connection again and find it.
/// </remarks>
internal sealed class ConnectionKeeper(ISsh? ssh, string file, TextWriter output)
{
    /// <summary>How often the file is looked at.</summary>
    internal TimeSpan LooksEvery { get; init; } = ServeCommand.WatchInterval;

    /// <summary>How long after an end it is opened again at first, which doubles each time.</summary>
    internal TimeSpan FirstWait { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Set once this machine's node is asked to stop, which is before its connections are let go: its agents finish what they are doing first.</summary>
    internal CancellationToken NodeStops { get; init; }

    /// <summary>How long that has to arrive before a connection that ended is spoken of. A Ctrl+C ends SSH as well, and may reach it first.</summary>
    internal TimeSpan SaysAfter { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest wait.</summary>
    internal static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(30);

    // One that held this long was open, so the next end is a new one.
    private static readonly TimeSpan Held = TimeSpan.FromMinutes(1);

    // In place of a number, from before SSH is started until its number is known.
    private const string Starting = "starting";

    /// <summary>Keeps them open until stopped, and leaves no process behind.</summary>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>A task that completes once every connection has ended.</returns>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var kept = new Dictionary<string, (Connection Of, CancellationTokenSource Stop, Task Task)>(StringComparer.OrdinalIgnoreCase);
        string? said = null;

        try
        {
            while (true)
            {
                if (Connections.TryRead(file, out var wanted, out var problem))
                {
                    var recorded = wanted;

                    if (wanted.Count > 0 && ssh is null)
                    {
                        problem = SshWords.NotHere;
                        wanted = [];
                    }

                    foreach (var (address, one) in kept.Where(one => !wanted.Any(want => SameAs(want, one.Value.Of))).ToList())
                    {
                        await EndAsync(one).ConfigureAwait(false);
                        _ = kept.Remove(address);
                    }

                    foreach (var want in wanted.Where(want => !kept.ContainsKey(want.Address)))
                    {
                        var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        kept[want.Address] = (want, stop, KeepAsync(want, stop.Token));
                    }

                    EndUnrecorded(recorded);
                }

                if (problem is not null && problem != said)
                {
                    await output.WriteLineAsync(Inert.Line(problem)).ConfigureAwait(false);
                }

                said = problem;
                await Task.Delay(LooksEvery, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The node ends.
        }
        finally
        {
            foreach (var one in kept.Values)
            {
                await EndAsync(one).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Waits until each connection is open, or was given time enough.</summary>
    /// <param name="most">How long.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>A task that completes then, and at once when there is none.</returns>
    public async Task OpenAsync(TimeSpan most, CancellationToken cancellationToken)
    {
        var began = Stopwatch.StartNew();

        while (ssh is not null && began.Elapsed < most && Connections.TryRead(file, out var wanted, out _)
            && wanted.Any(one => one.Projects.Count > 0 && !Connections.IsListening(one.Projects[0].Here)))
        {
            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool SameAs(Connection one, Connection other) =>
        string.Equals(one.Address, other.Address, StringComparison.OrdinalIgnoreCase) && one.Account == other.Account && one.Projects.SequenceEqual(other.Projects);

    private static async Task EndAsync((Connection Of, CancellationTokenSource Stop, Task Task) one)
    {
        await one.Stop.CancelAsync().ConfigureAwait(false);
        await one.Task.ConfigureAwait(false);
        one.Stop.Dispose();
    }

    private async Task KeepAsync(Connection to, CancellationToken cancellationToken)
    {
        var key = Connections.KeyOf(file, to.Address);
        var wait = FirstWait;
        string? said = null;
        using var mine = await HoldAsync(to, key, cancellationToken).ConfigureAwait(false);

        while (!cancellationToken.IsCancellationRequested)
        {
            var began = Stopwatch.StartNew();
            string why;

            try
            {
                EndLeftBehind(key);

                // Looked at first, because once SSH was started a port in use says that it is connected.
                if (to.Opened.Any(project => Connections.IsListening(project.Here)))
                {
                    throw new PortTakenException();
                }

                // Noted first, or one that is ended by force in between leaves an SSH that nobody finds.
                Write(key, Starting, DateTime.UtcNow);
                var tunnel = ssh!.Open(to, key);
                await using var ends = tunnel.ConfigureAwait(false);
                Note(key, tunnel.Process);
                var opened = OpenedAsync(to, tunnel, said is not null, cancellationToken);
                var ended = await tunnel.Ended.WaitAsync(cancellationToken).ConfigureAwait(false);

                if (await opened.ConfigureAwait(false))
                {
                    said = null;
                }

                why = SshWords.Why(ended, to.Account, to.Address, byKey: true);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (PortTakenException)
            {
                why = SshWords.PortTaken(to.Address);
            }
#pragma warning disable CA1031 // One computer that cannot be reached must not end the node, whatever the reason.
            catch (Exception failed)
#pragma warning restore CA1031
            {
                why = $"SSH could not be started: {Inert.Line(failed.Message)}";
            }

            // Once for each reason, or a computer that is off would fill the log.
            if (why != said && !await StopsAsync(cancellationToken).ConfigureAwait(false))
            {
                said = why;
                await output.WriteLineAsync($"{to.Computer} is not connected. Parley goes on trying. {why}").ConfigureAwait(false);
            }

            wait = began.Elapsed > Held ? FirstWait : wait;

            try
            {
                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            wait = wait * 2 < LongestWait ? wait * 2 : LongestWait;
        }

        if (mine is not null)
        {
            // Stopped before it opened one of its own, it still holds what another node left.
            _ = EndAndForget(key);
        }
    }

    private async Task<bool> StopsAsync(CancellationToken cancellationToken)
    {
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, NodeStops);

        try
        {
            await Task.Delay(SaysAfter, either.Token).ConfigureAwait(false);

            return false;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
    }

    // Held until the connection is let go. Null when it was cancelled, or when no file can be held here, which must not keep it from being opened.
    private async Task<FileStream?> HoldAsync(Connection to, string key, CancellationToken cancellationToken)
    {
        for (var tries = 0; !cancellationToken.IsCancellationRequested; tries++)
        {
            if (TryHold(key, out var held))
            {
                return held;
            }

            // The second time, because a command looks for a moment whether it is held.
            if (tries == 1)
            {
                await output.WriteLineAsync($"{to.Computer}: another node on this computer keeps this connection open. This one takes over when that one ends.")
                    .ConfigureAwait(false);
            }

            try
            {
                await Task.Delay(LooksEvery, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        return null;
    }

    // Whether no other node keeps it. What is held is null where it cannot be known.
    private static bool TryHold(string key, out FileStream? held)
    {
        held = null;

        try
        {
            Ssh.MakeFolderOf(key);
            held = new FileStream(key + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Whether a node of this machine keeps the connection of a key.</summary>
    /// <param name="key">The file of the key.</param>
    /// <returns>Whether one does now.</returns>
    internal static bool IsKept(string key)
    {
        if (!File.Exists(key + ".lock"))
        {
            return false;
        }

        var free = TryHold(key, out var held);
        held?.Dispose();

        return !free;
    }

    /// <summary>Waits until no node keeps the connection of a key, and ends the SSH that one which was ended by force left behind for it.</summary>
    /// <param name="key">The file of the key, whose connection is no longer recorded.</param>
    /// <param name="within">How long a node has to see that, which looks every two seconds.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>Whether it is let go. Otherwise the node that keeps it, or the next one, does that later.</returns>
    /// <remarks><b>Waited for, and not left to the node</b>: one that is ended by force before it has looked would leave its SSH open, after the person
    /// was told that the connection is gone.</remarks>
    internal static async Task<bool> LetGoAsync(string key, TimeSpan within, CancellationToken cancellationToken)
    {
        for (var began = Stopwatch.StartNew(); !LetGo(key);)
        {
            if (began.Elapsed > within)
            {
                return false;
            }

            try
            {
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        return true;
    }

    // Whether no node keeps it. One that a node keeps is that node's to end.
    private static bool LetGo(string key)
    {
        if (!TryHold(key, out var held))
        {
            return false;
        }

        using (held)
        {
            return EndAndForget(key);
        }
    }

    // Whether it is gone. One that may not be ended here, as when an administrator started it, stays noted for whoever may.
    private static bool EndAndForget(string key)
    {
        EndLeftBehind(key);

        if (IsHeld(key))
        {
            return false;
        }

        Forget(key);

        return true;
    }

    private void EndUnrecorded(IReadOnlyList<Connection> recorded)
    {
        try
        {
            var keys = Path.GetDirectoryName(Connections.KeyOf(file, "any"))!;

            if (!Directory.Exists(keys))
            {
                return;
            }

            var known = recorded.Select(one => Connections.KeyOf(file, one.Address)).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var key in Directory.EnumerateFiles(keys, "to-*.running").Select(note => note[..^".running".Length]).Where(key => IsNamedAsKey(key) && !known.Contains(key)).ToList())
            {
                _ = LetGo(key);
            }
        }
        catch (Exception unread) when (unread is IOException or UnauthorizedAccessException)
        {
            // Looked at again in a moment.
        }
    }

    // As Connections.KeyOf names one. A key called no more than "to-" is a part of every other's name, and would find every SSH.
    private static bool IsNamedAsKey(string key) =>
        Path.GetFileName(key) is ['t', 'o', '-', .. { Length: 64 } hash] && hash.All(char.IsAsciiHexDigit);

    private async Task<bool> OpenedAsync(Connection to, ITunnel tunnel, bool again, CancellationToken cancellationToken)
    {
        while (to.Projects.Count > 0 && !tunnel.Ended.IsCompleted && !cancellationToken.IsCancellationRequested)
        {
            if (Connections.IsListening(to.Projects[0].Here))
            {
                await output.WriteLineAsync($"{to.Computer}: connected{(again ? " again" : string.Empty)}.").ConfigureAwait(false);

                return true;
            }

            _ = await Task.WhenAny(tunnel.Ended, Task.Delay(200, CancellationToken.None)).ConfigureAwait(false);
        }

        return false;
    }

    /// <summary>Whether an SSH that a node of this machine started for a key still runs.</summary>
    /// <param name="key">The file of the key.</param>
    /// <returns>Whether it does.</returns>
    internal static bool IsHeld(string key) => WithNoted(key, _ => { });

    // A node that was ended by force leaves its SSH running, which holds the ports.
    private static void EndLeftBehind(string key) => WithNoted(key, left =>
    {
        left.Kill();
        _ = left.WaitForExit(5000);
    });

    // Its number alone may be another program's by now, so it is also known by when it started or by the key it was given. The time alone is not
    // enough: Linux works it out from the clock, and two programs can read it on either side of a full second, or the clock may have been set. One whose
    // number was never noted is the SSH that was started then with this key.
    private static bool WithNoted(string key, Action<Process> does)
    {
        try
        {
            if (!File.Exists(key + ".running"))
            {
                return false;
            }

            var noted = File.ReadAllText(key + ".running").Split(' ');

            if (noted.Length == 2 && noted[0] == Starting && long.TryParse(noted[1], NumberStyles.None, CultureInfo.InvariantCulture, out var from))
            {
                return WithStarted(key, from, does);
            }

            if (noted.Length != 2 || !int.TryParse(noted[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                || !long.TryParse(noted[1], NumberStyles.None, CultureInfo.InvariantCulture, out var started))
            {
                return false;
            }

            using var process = Process.GetProcessById(id);

            if (!string.Equals(process.ProcessName, "ssh", StringComparison.OrdinalIgnoreCase)
                || (Seconds(process.StartTime) - started is < -1 or > 1 && !CommandLineOf.Names(process, key)))
            {
                return false;
            }

            does(process);

            return true;
        }
        catch (Exception gone) when (gone is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or Win32Exception)
        {
            // It has ended, or is not this account's.
            return false;
        }
    }

    // Within a minute of the note, so that one which `parley connect` tries with the same key later is left alone.
    private static bool WithStarted(string key, long from, Action<Process> does)
    {
        var any = false;

        foreach (var process in Process.GetProcessesByName("ssh"))
        {
            using (process)
            {
                try
                {
                    if (Seconds(process.StartTime) - from is >= -1 and <= 60 && CommandLineOf.Names(process, key))
                    {
                        does(process);
                        any = true;
                    }
                }
                catch (Exception gone) when (gone is InvalidOperationException or Win32Exception)
                {
                    // It has ended, or is not this account's.
                }
            }
        }

        return any;
    }

    private static void Note(string key, int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            Write(key, id.ToString(CultureInfo.InvariantCulture), process.StartTime);
        }
        catch (Exception gone) when (gone is ArgumentException or InvalidOperationException)
        {
            // It ended at once. The note that one is starting would find the next SSH with this key, which may be `parley connect`'s.
            Forget(key);
        }
        catch (Win32Exception)
        {
            // Its start cannot be read. It is still found by its key.
        }
    }

    // Beside it and then in its place, so that a node which is ended meanwhile leaves the one note or the other and never an empty one.
    private static void Write(string key, string what, DateTime started)
    {
        try
        {
            // Never through a link that stands there.
            File.Delete(key + ".noting");
            File.WriteAllText(key + ".noting", string.Create(CultureInfo.InvariantCulture, $"{what} {Seconds(started)}"));
            File.Move(key + ".noting", key + ".running", overwrite: true);
        }
        catch (Exception kept) when (kept is IOException or UnauthorizedAccessException)
        {
            // Without it the connection works all the same.
        }
    }

    private static void Forget(string key)
    {
        try
        {
            File.Delete(key + ".noting");
            File.Delete(key + ".running");
        }
        catch (Exception kept) when (kept is IOException or UnauthorizedAccessException)
        {
            // It names a process that has ended.
        }
    }

    private sealed class PortTakenException : Exception;

    private static long Seconds(DateTime started) => started.ToUniversalTime().Ticks / TimeSpan.TicksPerSecond;
}
