using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Parley.Setup;

/// <summary>The file in which this computer's SSH server looks for the keys that may sign in to this account.</summary>
/// <param name="Path">Where it is.</param>
/// <param name="OfAdministrators">Whether it is the one Windows keeps for every administrator, which only they may change.</param>
/// <remarks>
/// <b>Windows reads an administrator's keys from one file for all of them</b>, in ProgramData, and ignores the one in the account's own
/// folder. It refuses that file when anybody else may write to it. A server whose settings no longer name that file reads the
/// account's own, as every other system does.
/// </remarks>
public sealed record KeysFile(string Path, bool OfAdministrators)
{
    /// <summary>The most a file of keys may hold. More is not one a person keeps.</summary>
    private const int Largest = 4 * 1024 * 1024;

    private const string ForAdministrators = "administrators_authorized_keys";

    /// <summary>The one of the account this runs in.</summary>
    /// <returns>Where it is, whether or not it is there yet.</returns>
    public static KeysFile OfThisAccount()
    {
        if (OperatingSystem.IsWindows() && IsAdministrator())
        {
            var folder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ssh");

            if (NamesTheAdministrators(System.IO.Path.Combine(folder, "sshd_config")))
            {
                return new KeysFile(System.IO.Path.Combine(folder, ForAdministrators), OfAdministrators: true);
            }
        }

        return new KeysFile(
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "authorized_keys"), OfAdministrators: false);
    }

    /// <summary>Whether a server's settings send administrators to their own file.</summary>
    /// <param name="settings">The file of settings.</param>
    /// <returns>Whether a line that is not a comment names it. True where the file cannot be read, because that is how Windows installs it.</returns>
    internal static bool NamesTheAdministrators(string settings)
    {
        try
        {
            return File.ReadLines(settings).Any(line =>
                !line.TrimStart().StartsWith('#') && line.Contains(ForAdministrators, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception unread) when (unread is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>Reads it.</summary>
    /// <returns>What it holds, empty when it is not there.</returns>
    /// <exception cref="IOException">It cannot be read, or is far larger than a file of keys.</exception>
    /// <exception cref="UnauthorizedAccessException">This account may not read it.</exception>
    public byte[] Read() => Read(Path, FileShare.ReadWrite | FileShare.Delete);

    // With no writing shared, it is refused while another program writes it, which may have emptied it first.
    private const FileShare Alone = FileShare.Read | FileShare.Delete;

    private static byte[] Read(string from, FileShare shared)
    {
        try
        {
            using var file = new FileStream(from, FileMode.Open, FileAccess.Read, shared);

            if (file.Length > Largest)
            {
                throw new IOException($"{from} is too large to be a file of keys.");
            }

            var held = new byte[file.Length];
            file.ReadExactly(held);

            return held;
        }
        catch (Exception none) when (none is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
    }

    /// <summary>Changes it, with nobody else of Parley's changing it meanwhile.</summary>
    /// <param name="change">Gives what it should hold for what it holds.</param>
    /// <param name="lockFile">A file of Parley's own that is held while it changes. The administrators' file has one beside it instead.</param>
    /// <param name="cancellationToken">Ends the wait for the lock.</param>
    /// <returns>A task that completes once the file holds it.</returns>
    /// <remarks>
    /// <b>It is there whole or as it was.</b> The new contents go to a file beside it, with who may read it settled before anything is in it, and
    /// that takes its place. A link is followed, as the server follows it, so the file a person keeps elsewhere stays the one that is used.
    /// </remarks>
    public async Task ChangeAsync(Func<byte[], byte[]> change, string lockFile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);

        // Each administrator has a folder of Parley's own, and one file of keys is for all of them.
        var locked = OfAdministrators ? Path + ".parley-lock" : lockFile;

        _ = Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(locked))!);
        using var held = await HoldAsync(locked, cancellationToken).ConfigureAwait(false);

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (TryChange(change, mayBeEmpty: attempt >= 10))
                {
                    return;
                }
            }
            catch (Exception busy) when (attempt < 20 && busy is IOException or UnauthorizedAccessException)
            {
                // Another program has it open, which takes a moment.
            }

            if (attempt >= 20)
            {
                throw new IOException($"Another program keeps changing {Path}, or it leads to a file that cannot be found.");
            }

            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        }
    }

    // Whether it holds the change. False when another program wrote it meanwhile: that is read then, because what was read before would undo it.
    private bool TryChange(Func<byte[], byte[]> change, bool mayBeEmpty)
    {
        var before = Read(Path, Alone);

        // Another program that writes it may have emptied it a moment ago, which not every system lets this see.
        if (before.Length == 0 && !mayBeEmpty && File.Exists(Path))
        {
            return false;
        }

        var after = change(before);

        if (after.AsSpan().SequenceEqual(before))
        {
            return true;
        }

        var target = Target();

        // Some turn keys off with a link to /dev/null, and an administrator could replace that for the whole system.
        if (!OperatingSystem.IsWindows() && (target.StartsWith("/dev/", StringComparison.Ordinal) || target.StartsWith("/proc/", StringComparison.Ordinal)))
        {
            throw new IOException($"{Path} leads to {target}, which is no file of keys. Until it is one, nobody is let in here with a key.");
        }

        var folder = System.IO.Path.GetDirectoryName(target)!;

        if (!Directory.Exists(folder))
        {
            _ = OperatingSystem.IsWindows()
                ? Directory.CreateDirectory(folder)
                : Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var pending = $"{target}.{Guid.NewGuid():N}.parley";

        try
        {
            using (var file = New(pending, target))
            {
                file.Write(after);
                file.Flush(flushToDisk: true);
            }

            // What the server reads, and what is about to be replaced.
            if (!Read(Path, Alone).AsSpan().SequenceEqual(before) || !Read(target, Alone).AsSpan().SequenceEqual(before))
            {
                return false;
            }

            File.Move(pending, target, overwrite: true);

            return true;
        }
        finally
        {
            try
            {
                File.Delete(pending);
            }
            catch (Exception left) when (left is IOException or UnauthorizedAccessException)
            {
                // Why it could not be changed is what a person needs to hear.
            }
        }
    }

    // The file that is read through Path. .NET takes ".." out of a link's words, where Unix goes up from the folder that the link before it led to.
    private string Target()
    {
        if (OperatingSystem.IsWindows())
        {
            return new FileInfo(Path).LinkTarget is null ? Path : File.ResolveLinkTarget(Path, returnFinalTarget: true)!.FullName;
        }

        var left = new Stack<string>(System.IO.Path.GetFullPath(Path).Split('/').Reverse());
        var at = "/";

        for (var links = 0; left.TryPop(out var part);)
        {
            if (part == "..")
            {
                at = System.IO.Path.GetDirectoryName(at) ?? "/";
            }
            else if (part is not ("" or "."))
            {
                var next = System.IO.Path.Combine(at, part);

                if (new FileInfo(next).LinkTarget is not { } leads)
                {
                    at = next;

                    continue;
                }

                if (++links > 40)
                {
                    throw new IOException($"{Path} is a link that leads back to itself.");
                }

                at = leads.StartsWith('/') ? "/" : at;

                foreach (var one in leads.Split('/').Reverse())
                {
                    left.Push(one);
                }
            }
        }

        return at;
    }

    // Who may use it is what it was, or for a new one only this account; for the administrators' file always only they and the system.
    private FileStream New(string pending, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            return NewOnWindows(pending, target);
        }

        return new FileStream(pending, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            UnixCreateMode = File.Exists(target) ? File.GetUnixFileMode(target) : UnixFileMode.UserRead | UnixFileMode.UserWrite,
        });
    }

    [SupportedOSPlatform("windows")]
    private FileStream NewOnWindows(string pending, string target)
    {
        var who = new FileSecurity();
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

        if (!OfAdministrators && File.Exists(target))
        {
            who.SetSecurityDescriptorBinaryForm(
                new FileInfo(target).GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorBinaryForm(), AccessControlSections.Access);
        }
        else
        {
            who.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            who.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, AccessControlType.Allow));
            who.AddAccessRule(new FileSystemAccessRule(administrators, FileSystemRights.FullControl, AccessControlType.Allow));

            if (!OfAdministrators)
            {
                using var me = WindowsIdentity.GetCurrent();
                who.AddAccessRule(new FileSystemAccessRule(me.User!, FileSystemRights.FullControl, AccessControlType.Allow));
            }
        }

        return new FileInfo(pending).Create(
            FileMode.CreateNew, FileSystemRights.Write | FileSystemRights.ReadAttributes | FileSystemRights.Synchronize, FileShare.None, 4096, FileOptions.None, who);
    }

    // A window that was not opened as administrator still belongs to one: the server goes by the account.
    [SupportedOSPlatform("windows")]
    private static bool IsAdministrator()
    {
        using var me = WindowsIdentity.GetCurrent();
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

        return new WindowsPrincipal(me).IsInRole(administrators)
            || me.Claims.Any(claim => claim.Type == System.Security.Claims.ClaimTypes.DenyOnlySid && claim.Value == administrators.Value);
    }

    internal static async Task<FileStream> HoldAsync(string lockFile, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (attempt < 100)
            {
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
