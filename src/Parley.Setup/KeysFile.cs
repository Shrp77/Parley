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
    public const int Largest = 4 * 1024 * 1024;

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
    public byte[] Read()
    {
        try
        {
            using var file = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            if (file.Length > Largest)
            {
                throw new IOException($"{Path} is too large to be a file of keys.");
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

        var before = Read();
        var after = change(before);

        if (after.AsSpan().SequenceEqual(before))
        {
            return;
        }

        var target = new FileInfo(Path).LinkTarget is null ? Path : File.ResolveLinkTarget(Path, returnFinalTarget: true)!.FullName;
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

            await ReplaceAsync(pending, target, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            try
            {
                File.Delete(pending);
            }
            catch (Exception left) when (left is IOException or UnauthorizedAccessException)
            {
                // Why it could not be changed is what a person needs to hear.
            }

            throw;
        }
    }

    // Windows refuses it while another program reads the file, which takes a moment.
    internal static async Task ReplaceAsync(string pending, string file, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(pending, file, overwrite: true);

                return;
            }
            catch (Exception busy) when (attempt < 20 && busy is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }
        }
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
