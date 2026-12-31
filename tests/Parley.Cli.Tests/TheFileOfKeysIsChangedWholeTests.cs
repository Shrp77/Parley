using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>The file of keys is changed whole, by one at a time, and nobody new may read or write it (feature 082).</summary>
/// <remarks>Every file is the test's own: the machine's real one is never opened.</remarks>
[Integration]
public sealed class TheFileOfKeysIsChangedWholeTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("parley-keys-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Lock => Path.Combine(_folder, "parley", "keys.lock");

    private KeysFile File_(bool administrators = false) => new(Path.Combine(_folder, "ssh", "authorized_keys"), administrators);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task A_new_one_is_for_this_account_alone_and_nothing_is_left_beside_it()
    {
        var keys = File_();
        Assert.Empty(keys.Read());

        await keys.ChangeAsync(_ => "one\n"u8.ToArray(), Lock, Ct);
        await keys.ChangeAsync(held => [.. held, .. "two\n"u8], Lock, Ct);

        Assert.Equal("one\ntwo\n", Encoding.Latin1.GetString(keys.Read()));
        Assert.Equal([keys.Path], Directory.GetFiles(Path.GetDirectoryName(keys.Path)!));

        if (OperatingSystem.IsWindows())
        {
            using var me = WindowsIdentity.GetCurrent();
            Assert.Equal(new[] { "S-1-5-18", "S-1-5-32-544", me.User!.Value }.Order(StringComparer.Ordinal), Who(keys.Path));
        }
        else
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(keys.Path));
        }
    }

    [Fact]
    public async Task The_administrators_file_has_one_lock_for_all_of_them()
    {
        var keys = File_(administrators: true);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(keys.Path)!);
        Task changing;

        await using (new FileStream(keys.Path + ".parley-lock", FileMode.Create, FileAccess.ReadWrite, FileShare.None).ConfigureAwait(false))
        {
            changing = keys.ChangeAsync(held => held, Lock, Ct);
            Assert.NotSame(changing, await Task.WhenAny(changing, Task.Delay(300, Ct)));
        }

        await changing;
    }

    [Fact]
    public async Task On_windows_only_administrators_and_the_system_may_use_the_administrators_file()
    {
        // The file is theirs alone from the moment it is made, so an ordinary window cannot even put it in place. The smoke runner is one of them.
        Assert.SkipUnless(OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess, "Only an administrator on Windows can change this file.");

        var keys = File_(administrators: true);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(keys.Path)!);

        // As a file copied there by hand is: everybody who may use the folder may use it, and the server refuses it.
        await File.WriteAllTextAsync(keys.Path, "one\n", Ct);
        await keys.ChangeAsync(held => [.. held, .. "two\n"u8], Lock, Ct);

        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(["S-1-5-18", "S-1-5-32-544"], Who(keys.Path));
        }
    }

    [Fact]
    public async Task Many_at_once_lose_nothing()
    {
        var keys = File_();

        await Task.WhenAll(Enumerable.Range(0, 20).Select(at => Task.Run(
            () => keys.ChangeAsync(held => [.. held, .. Encoding.ASCII.GetBytes($"line {at}\n")], Lock, Ct), Ct)));

        Assert.Equal(20, Encoding.ASCII.GetString(keys.Read()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Distinct().Count());
    }

    [Fact]
    public async Task One_that_cannot_be_worked_out_leaves_the_file_as_it_was()
    {
        var keys = File_();
        await keys.ChangeAsync(_ => "one\n"u8.ToArray(), Lock, Ct);

        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => keys.ChangeAsync(_ => throw new InvalidOperationException(), Lock, Ct));

        Assert.Equal("one\n", Encoding.Latin1.GetString(keys.Read()));
    }

    [Fact]
    public async Task A_link_a_person_made_stays_and_the_file_it_leads_to_is_changed()
    {
        var keys = File_();
        var real = Path.Combine(_folder, "kept", "keys");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(real)!);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(keys.Path)!);
        await File.WriteAllTextAsync(real, "one\n", Ct);

        try
        {
            _ = File.CreateSymbolicLink(keys.Path, real);
        }
        catch (IOException) when (OperatingSystem.IsWindows())
        {
            Assert.Skip("This account may not make links.");
        }

        await keys.ChangeAsync(held => [.. held, .. "two\n"u8], Lock, Ct);

        Assert.Equal(real, new FileInfo(keys.Path).LinkTarget);
        Assert.Equal("one\ntwo\n", await File.ReadAllTextAsync(real, Ct));
    }

    [Theory]
    [InlineData("Match Group administrators\n  AuthorizedKeysFile __PROGRAMDATA__/ssh/administrators_authorized_keys\n", true)]
    [InlineData("#Match Group administrators\n#  AuthorizedKeysFile __PROGRAMDATA__/ssh/administrators_authorized_keys\n", false)]
    [InlineData(null, true)]
    public async Task The_servers_settings_say_which_file_administrators_have(string? settings, bool theirs)
    {
        var path = Path.Combine(_folder, "sshd_config");

        if (settings is not null)
        {
            await File.WriteAllTextAsync(path, settings, Ct);
        }

        Assert.Equal(theirs, KeysFile.NamesTheAdministrators(path));
    }

    [SupportedOSPlatform("windows")]
    private static IEnumerable<string> Who(string path) =>
        new FileInfo(path).GetAccessControl().GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>().Select(rule => rule.IdentityReference.Value).Distinct().Order(StringComparer.Ordinal);
}
