using System.Diagnostics;
using System.Globalization;
using System.Text;
using Parley.Setup;

namespace Parley.Cli;

/// <summary>What a run of SSH came to.</summary>
/// <param name="Code">Its exit code: 255 when SSH itself failed, otherwise the other computer's.</param>
/// <param name="Output">What the other computer printed.</param>
/// <param name="Error">The last of what was printed as an error.</param>
/// <param name="WithKeys">Whether SSH offered the other computer any key, so that too many tries can have been the keys'.</param>
internal sealed record SshSaid(int Code, string Output, string Error, bool WithKeys = true);

/// <summary>A connection that is open, or is being opened.</summary>
internal interface ITunnel : IAsyncDisposable
{
    /// <summary>What it came to, once it has ended.</summary>
    Task<SshSaid> Ended { get; }

    /// <summary>The process that holds it.</summary>
    int Process { get; }
}

/// <summary>What Parley asks of this computer's SSH.</summary>
internal interface ISsh
{
    /// <summary>Makes a key with no password, which only this account can read.</summary>
    /// <param name="file">Where.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>Why it could not be made, or null.</returns>
    Task<string?> MakeKeyAsync(string file, CancellationToken cancellationToken);

    /// <summary>Has the other computer's Parley give this one access. SSH itself asks the person what it must.</summary>
    /// <param name="account">The account there.</param>
    /// <param name="address">The computer.</param>
    /// <param name="input">What Parley there reads.</param>
    /// <param name="error">Where to show what SSH says as it says it.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>What came of it.</returns>
    Task<SshSaid> AskAsync(string account, string address, string input, TextWriter error, CancellationToken cancellationToken);

    /// <summary>Whether two addresses lead to one computer.</summary>
    /// <param name="one">An address.</param>
    /// <param name="other">Another.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>Whether the person accepted one and the same fingerprint for both.</returns>
    Task<bool> IsSameAsync(string one, string other, CancellationToken cancellationToken);

    /// <summary>Opens a connection that leads ports here to ports there, and asks nobody anything.</summary>
    /// <param name="to">The computer, and the ports.</param>
    /// <param name="key">The file of the key.</param>
    /// <returns>The connection. It may not be open yet.</returns>
    ITunnel Open(Connection to, string key);
}

/// <summary>This computer's own <c>ssh</c> and <c>ssh-keygen</c> (feature 082).</summary>
/// <remarks>
/// <para>
/// <b>Started with a list of arguments and never through a shell</b>, and found only in the folders PATH names in full. The person's own settings of
/// SSH are left out of it (<c>-F none</c>), so nothing there can open another port or send Parley elsewhere.
/// </para>
/// <para>
/// <b>Parley never sees a password.</b> SSH asks for it at the terminal itself, not through the streams that are read here.
/// </para>
/// </remarks>
internal sealed class Ssh : ISsh
{
    /// <summary>What the other computer runs.</summary>
    /// <remarks>
    /// <b>A line for each way, because that is what every shell reads</b>: PowerShell before 7 has no <c>||</c>, and <c>cmd</c> stops at the end of the first.
    /// The second is for a sign-in on Linux or macOS that does not know the folder of .NET's tools: SSH starts in the account's own folder. The
    /// third is for one that does not know .NET itself, where that is in the folder Microsoft's own script puts it. Where one of them
    /// was found, nothing is left for the next to read, and <c>--accept</c> then says nothing. That one was not found goes with the
    /// answer, where nobody is shown it.
    /// </remarks>
    internal const string Accepts = "parley connect --accept 2>&1\n.dotnet/tools/parley connect --accept 2>&1\nDOTNET_ROOT=$HOME/.dotnet .dotnet/tools/parley connect --accept 2>&1";

    /// <summary>The most of an answer that is read.</summary>
    internal const int MostRead = 64 * 1024;

    private const int MostSaid = 16 * 1024;

    private readonly string _ssh, _keygen;

    private Ssh(string ssh, string keygen) => (_ssh, _keygen) = (ssh, keygen);

    /// <summary>Finds it.</summary>
    /// <returns>This computer's SSH, or null when it has none.</returns>
    public static Ssh? Find()
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        var end = OperatingSystem.IsWindows() ? ".exe" : string.Empty;

        return AutostartCommand.OnPath("ssh" + end, path) is { } ssh && AutostartCommand.OnPath("ssh-keygen" + end, path) is { } keygen
            ? new Ssh(ssh, keygen)
            : null;
    }

    /// <summary>A computer's fingerprint is looked up by the name it was given, and not by its number on the network as well.</summary>
    /// <remarks>SSH does so by itself since 8.5. An older one also records the number, and then refuses a computer that got the number another one
    /// had, although its own fingerprint is right: connecting again would not mend that.</remarks>
    private static readonly string[] ByNameAlone = ["-o", "CheckHostIP=no"];

    /// <summary>The arguments that ask the other computer for access.</summary>
    /// <param name="account">The account there.</param>
    /// <param name="address">The computer.</param>
    /// <param name="withKeys">Whether SSH offers the person's own keys before it asks for the password.</param>
    /// <returns>Them.</returns>
    internal static string[] ToAsk(string account, string address, bool withKeys = true) =>
        ["-T", "-F", "none", .. ByNameAlone, .. withKeys ? Array.Empty<string>() : ["-o", "PubkeyAuthentication=no"], "-o", "ConnectTimeout=15", "-l", account, "--", address, Accepts];

    /// <summary>The arguments that keep a connection open.</summary>
    /// <remarks>Only its own key, which "none" beside it says: SSH would offer the person's own ones if the file were gone. No question, and only a computer whose fingerprint was accepted. It runs with
    /// nobody there, so it leaves the person's list of fingerprints as it is, which SSH would otherwise rewrite. It ends when a port cannot be opened, and
    /// about a minute after the other computer went silent.</remarks>
    internal static string[] ToOpen(Connection to, string key) =>
    [
        "-N", "-T", "-F", "none", "-i", key, "-o", "IdentityFile=none",
        "-o", "IdentitiesOnly=yes", "-o", "IdentityAgent=none", "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes",
        "-o", "UpdateHostKeys=no", .. ByNameAlone,
        "-o", "ExitOnForwardFailure=yes", "-o", "ServerAliveInterval=15", "-o", "ServerAliveCountMax=3", "-o", "ConnectTimeout=15",
        .. to.Opened.SelectMany(project => new[]
        {
            "-L", string.Create(CultureInfo.InvariantCulture, $"127.0.0.1:{project.Here}:127.0.0.1:{project.There}"),
        }),
        "-l", to.Account, "--", to.Address,
    ];

    /// <summary>Makes the folder that a key goes in, for this account alone.</summary>
    /// <param name="key">The file of the key.</param>
    internal static void MakeFolderOf(string key)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(key))!;

        _ = OperatingSystem.IsWindows()
            ? Directory.CreateDirectory(folder)
            : Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <inheritdoc/>
    public async Task<string?> MakeKeyAsync(string file, CancellationToken cancellationToken)
    {
        MakeFolderOf(file);

        using var made = Start(_keygen, ["-q", .. GivenAccess.KeyOptions, "-N", string.Empty, "-C", "connection", "-f", file]);
        made.StandardInput.Close();

        var said = await SaidAsync(made, null, cancellationToken).ConfigureAwait(false);

        return said.Code == 0 ? null : said.Error.Length > 0 ? said.Error : said.Output;
    }

    /// <inheritdoc/>
    public async Task<SshSaid> AskAsync(string account, string address, string input, TextWriter error, CancellationToken cancellationToken)
    {
        var said = await AskOnceAsync(ToAsk(account, address), input, error, cancellationToken).ConfigureAwait(false);

        if (!SshWords.HadTooManyKeys(said))
        {
            return said;
        }

        // An agent that holds many keys uses up every try before a password is asked for.
        var again = await AskOnceAsync(ToAsk(account, address, withKeys: false), input, error, cancellationToken).ConfigureAwait(false);

        return again.Code == 255 && SshWords.TakesOnlyKeys(again.Error) ? said : again with { WithKeys = false };
    }

    private async Task<SshSaid> AskOnceAsync(string[] arguments, string input, TextWriter error, CancellationToken cancellationToken)
    {
        using var asked = Start(_ssh, arguments, alone: false);

        try
        {
            await asked.StandardInput.WriteAsync(input.AsMemory(), cancellationToken).ConfigureAwait(false);
            asked.StandardInput.Close();
        }
        catch (IOException)
        {
            // It ended before it read this. Why is in what it said.
        }

        return await SaidAsync(asked, error, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<bool> IsSameAsync(string one, string other, CancellationToken cancellationToken)
    {
        var keys = await KnownAsync(one, cancellationToken).ConfigureAwait(false);

        return (await KnownAsync(other, cancellationToken).ConfigureAwait(false)).Any(keys.Contains);
    }

    /// <inheritdoc/>
    public ITunnel Open(Connection to, string key) => new Tunnel(Start(_ssh, ToOpen(to, key)));

    private async Task<IReadOnlyList<string>> KnownAsync(string address, CancellationToken cancellationToken)
    {
        using var asked = Start(_keygen, ["-F", address.ToLowerInvariant()]);
        asked.StandardInput.Close();

        return Keys((await SaidAsync(asked, null, cancellationToken).ConfigureAwait(false)).Output);
    }

    /// <summary>The keys among the lines of a file of known computers.</summary>
    /// <param name="lines">The lines: names, the type and the key. One with a mark before it, such as a key that was revoked, is none.</param>
    /// <returns>The type and the key of each.</returns>
    internal static IReadOnlyList<string> Keys(string lines) =>
    [
        .. lines.Split('\n')
            .Where(line => line.Length > 0 && line[0] is not ('#' or '@'))
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(words => words.Length >= 3)
            .Select(words => $"{words[1]} {words[2]}"),
    ];

    private static Process Start(string program, IReadOnlyList<string> arguments, bool alone = true)
    {
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,

            // Its own console that nobody sees, or a node with no window would open one for each connection. Not where SSH asks the person.
            CreateNoWindow = alone,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return Process.Start(start) ?? throw new InvalidOperationException($"{program} did not start.");
    }

    private static async Task<SshSaid> SaidAsync(Process process, TextWriter? error, CancellationToken cancellationToken)
    {
        try
        {
            var output = ReadAsync(process.StandardOutput, null, MostRead, keepsStart: true, cancellationToken);
            var wrong = ReadAsync(process.StandardError, error, MostSaid, keepsStart: false, cancellationToken);

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            return new SshSaid(process.ExitCode, await output.ConfigureAwait(false), (await wrong.ConfigureAwait(false)).Trim());
        }
        catch
        {
            End(process);

            throw;
        }
    }

    // Read to the end whatever its length, or a process that prints more than is kept would never end.
    private static async Task<string> ReadAsync(TextReader from, TextWriter? also, int most, bool keepsStart, CancellationToken cancellationToken)
    {
        var kept = new StringBuilder();
        var read = new char[1024];

        while (await from.ReadAsync(read, cancellationToken).ConfigureAwait(false) is > 0 and var length)
        {
            if (also is not null)
            {
                // By the piece and not by the line: a question has no line end.
                await also.WriteAsync(Shown(read.AsSpan(0, length)).AsMemory(), cancellationToken).ConfigureAwait(false);
                await also.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            _ = kept.Append(read, 0, length);

            if (kept.Length > most)
            {
                _ = keepsStart ? kept.Remove(most, kept.Length - most) : kept.Remove(0, kept.Length - most);
            }
        }

        return kept.ToString();
    }

    // What another computer prints before anybody has signed in must not drive this terminal.
    private static string Shown(ReadOnlySpan<char> said)
    {
        var plain = new StringBuilder(said.Length);

        foreach (var one in said)
        {
            _ = plain.Append(one is '\n' or '\r' or '\t' || !(char.IsControl(one) || IsUnseen(one)) ? one : ' ');
        }

        return plain.ToString();
    }

    // One that turns the order of a line round could make it say something else.
    private static bool IsUnseen(char one) =>
        char.GetUnicodeCategory(one) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    private static void End(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception over) when (over is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // It has ended.
        }
    }

    private sealed class Tunnel : ITunnel
    {
        private readonly Process _process;

        public Tunnel(Process process)
        {
            _process = process;
            Process = process.Id;
            process.StandardInput.Close();
            Ended = SaidAsync(process, null, CancellationToken.None);
        }

        public Task<SshSaid> Ended { get; }

        public int Process { get; }

        public async ValueTask DisposeAsync()
        {
            End(_process);
            _ = await Ended.ConfigureAwait(false);
            _process.Dispose();
        }
    }
}
