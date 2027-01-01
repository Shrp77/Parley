using System.Text.Json;
using Parley.Client.Rendering;
using Parley.Core;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>The computer the projects are on gives another one access, says who has it, and takes it back (feature 082).</summary>
[Integration]
public sealed class AnotherComputerIsGivenAccessTests : IDisposable
{
    private static readonly string Key =
        "ecdsa-sha2-nistp384 " + Convert.ToBase64String([0, 0, 0, 19, .. "ecdsa-sha2-nistp384"u8, 0, 0, 0, 8, .. "nistp384"u8, 0, 0, 0, 97, 4, .. Enumerable.Repeat((byte)7, 96)]);

    private readonly string _folder = Directory.CreateTempSubdirectory("parley-access-").FullName;
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();
    private readonly KeysFile _keys;

    public AnotherComputerIsGivenAccessTests() => _keys = new KeysFile(Path.Combine(_folder, "authorized_keys"), OfAdministrators: false);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly ProjectSettings[] Projects =
    [
        Project("storefront", "http://127.0.0.1:19101"), Project("catalogue", "http://127.0.0.1:19100"), Project("acme", "http://192.0.2.7:19100"),
        Project("alpha", "http://127.0.0.1:443"),
    ];

    private static ProjectSettings Project(string name, string endpoint) =>
        new(ProjectName.Create(name), "parley.db", endpoint, null);

    public void Dispose()
    {
        _output.Dispose();
        _error.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private Task<int> Accept(string sent, params ProjectSettings[] projects) =>
        AccessHere.AcceptAsync(new StringReader(sent), _keys, Path.Combine(_folder, "lock"), projects, _output, _error, Ct);

    [Fact]
    public async Task It_writes_the_key_and_answers_with_what_may_be_reached()
    {
        Assert.Equal(0, await Accept($"laptop\r\n{Key} you@laptop\r\n", Projects));

        var line = Assert.Single(_output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        Assert.StartsWith(AccessHere.AnswerMark, line, StringComparison.Ordinal);
        var answer = JsonSerializer.Deserialize<AccessAnswer>(line[AccessHere.AnswerMark.Length..], AccessHere.Shape)!;

        // One whose broker is on another address is not on this computer's own ports.
        // The other computer takes no answer with a port that a system keeps for itself.
        Assert.Equal([new ProjectHere("catalogue", 19100), new ProjectHere("storefront", 19101)], answer.Projects);
        Assert.Equal((ProtocolVersion.Current, MachineName.Current), (answer.Protocol, answer.Computer));
        Assert.Equal([19100, 19101], Assert.Single(GivenAccess.List(_keys.Read())).Ports);
    }

    [Fact]
    public async Task What_another_program_writes_meanwhile_is_kept()
    {
        const string Theirs = "ssh-ed25519 AAAATheirs person@elsewhere\n";
        await File.WriteAllTextAsync(_keys.Path, "ssh-ed25519 AAAAOld person@old\n", Ct);
        var writes = new FileStream(_keys.Path, FileMode.Create, FileAccess.Write, FileShare.Read);

        // It has emptied the file and writes it only now, as a shell does whose first command is slow.
        var ends = new Thread(() =>
        {
            Thread.Sleep(300);
            writes.Write(System.Text.Encoding.ASCII.GetBytes(Theirs));
            writes.Dispose();
        });
        ends.Start();

        await _keys.ChangeAsync(before => [.. before, .. "ours\n"u8], Path.Combine(_folder, "lock"), Ct);
        ends.Join();

        Assert.Equal(Theirs + "ours\n", await File.ReadAllTextAsync(_keys.Path, Ct));
    }

    [Fact]
    public async Task What_a_program_that_emptied_it_writes_a_moment_later_is_kept()
    {
        await File.WriteAllTextAsync(_keys.Path, string.Empty, Ct);
        var ends = Task.Run(async () => { await Task.Delay(100, Ct); await File.WriteAllTextAsync(_keys.Path, "theirs\n", Ct); }, Ct);

        await _keys.ChangeAsync(before => [.. before, .. "ours\n"u8], Path.Combine(_folder, "lock"), Ct);
        await ends;

        Assert.Equal("theirs\nours\n", await File.ReadAllTextAsync(_keys.Path, Ct));
    }

    [Fact]
    public async Task A_link_in_a_folder_that_is_one_is_followed_as_the_server_does()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows may refuse to make a link, and follows this one in another way.");

        string In(params string[] parts) => Path.Combine([_folder, .. parts]);
        _ = Directory.CreateDirectory(In("dot", "pkg", "ssh"));
        _ = Directory.CreateDirectory(In("dot", "pkg", "keys"));
        _ = Directory.CreateDirectory(In("keys"));
        await File.WriteAllTextAsync(In("dot", "pkg", "keys", "ak"), "theirs\n", Ct);
        await File.WriteAllTextAsync(In("keys", "ak"), "unrelated\n", Ct);
        _ = Directory.CreateSymbolicLink(In(".ssh"), "dot/pkg/ssh");
        _ = File.CreateSymbolicLink(In("dot", "pkg", "ssh", "authorized_keys"), "../keys/ak");

        await new KeysFile(In(".ssh", "authorized_keys"), OfAdministrators: false).ChangeAsync(before => [.. before, .. "ours\n"u8], In("lock"), Ct);

        Assert.Equal("theirs\nours\n", await File.ReadAllTextAsync(In("dot", "pkg", "keys", "ak"), Ct));
        Assert.Equal("unrelated\n", await File.ReadAllTextAsync(In("keys", "ak"), Ct));
        Assert.NotNull(new FileInfo(In(".ssh", "authorized_keys")).LinkTarget);
    }

    [Fact]
    public async Task A_link_to_a_device_is_refused_and_the_device_stays()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows keeps its devices in no folder.");
        _ = File.CreateSymbolicLink(_keys.Path, "/dev/null");

        var refused = await Assert.ThrowsAsync<IOException>(() => _keys.ChangeAsync(_ => [.. "ours\n"u8], Path.Combine(_folder, "lock"), Ct));

        Assert.Contains("leads to /dev/null", refused.Message, StringComparison.Ordinal);
        Assert.Equal("/dev/null", new FileInfo(_keys.Path).LinkTarget);
    }

    [Fact]
    public async Task What_another_program_wrote_after_it_was_read_is_kept()
    {
        await File.WriteAllTextAsync(_keys.Path, "old\n", Ct);
        var first = true;

        await _keys.ChangeAsync(
            before =>
            {
                if (first)
                {
                    first = false;
                    File.AppendAllText(_keys.Path, "theirs\n");
                }

                return [.. before, .. "ours\n"u8];
            },
            Path.Combine(_folder, "lock"),
            Ct);

        Assert.Equal("old\ntheirs\nours\n", await File.ReadAllTextAsync(_keys.Path, Ct));
        Assert.Empty(Directory.GetFiles(_folder, "*.parley"));
    }

    [Fact]
    public async Task With_no_project_it_says_so_and_gives_nothing()
    {
        Assert.Equal(0, await Accept($"laptop\n{Key}\n"));

        Assert.Contains("\"projects\":[]", _output.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(_keys.Path));
    }

    [Theory]
    [InlineData("laptop\n")]
    [InlineData("-x\nKEY\n")]
    [InlineData("laptop\ncommand=\"calc\" KEY\n")]
    [InlineData("laptop\nssh-ed25519 AAAA\n")]
    public async Task What_is_not_a_name_and_a_key_is_refused_and_nothing_is_written(string sent)
    {
        Assert.NotEqual(0, await Accept(sent.Replace("KEY", Key, StringComparison.Ordinal), Projects));
        Assert.NotEqual(0, await Accept($"laptop\n{Key} {new string('x', 9000)}", Projects));
        _ = _error.GetStringBuilder().Clear();
        Assert.Equal(0, await Accept(string.Empty, Projects));
        Assert.Empty(_error.ToString() + _output);

        Assert.False(File.Exists(_keys.Path));
        Assert.Empty(_output.ToString());
    }

    [Fact]
    public async Task Who_has_access_is_said_and_can_be_taken_back()
    {
        await File.WriteAllTextAsync(_keys.Path, "ssh-rsa AAAA you@elsewhere\n", Ct);
        _ = await Accept($"laptop\n{Key}\n", Projects);
        _ = _output.GetStringBuilder().Clear();

        Assert.Equal(0, await AccessHere.ListAsync(_keys, Projects, _output, _error));
        Assert.Contains($"laptop, since {LocalTime.DayMonthYear(DateTimeOffset.Now)}: catalogue, storefront", _output.ToString(), StringComparison.Ordinal);

        Assert.Equal(0, await AccessHere.RemoveAsync("laptop", _keys, Path.Combine(_folder, "lock"), _output, _error, Ct));
        Assert.Equal("ssh-rsa AAAA you@elsewhere\n", await File.ReadAllTextAsync(_keys.Path, Ct));

        // The line that stays may be a key on the computer that was lost, so the person is told, and where it is.
        Assert.Contains("Only that key was taken away.", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains($"Take the line of that key out of {_keys.Path} too", _output.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, await AccessHere.RemoveAsync("laptop", _keys, Path.Combine(_folder, "lock"), _output, _error, Ct));

        _ = _output.GetStringBuilder().Clear();
        Assert.Equal(0, await AccessHere.ListAsync(_keys, Projects, _output, _error));
        Assert.StartsWith("No other computer", _output.ToString(), StringComparison.Ordinal);
    }

    private Task<int> RemoveAsWell(int? ended) => RemoveAsWell(ended is { } code ? new EndedConnections(code, ["laptop"]) : null, "laptop");

    private Task<int> RemoveAsWell(EndedConnections? ended, string typed) =>
        AccessHere.RemoveAsWellAsync(ended, typed, _keys, Path.Combine(_folder, "lock"), _output, _error, Ct);

    [Fact]
    public async Task Of_two_that_connect_to_each_other_both_are_ended()
    {
        _ = await Accept($"laptop\n{Key}\n", Projects);

        Assert.Equal(0, await RemoveAsWell(0));
        Assert.Contains("laptop can no longer connect with the key that Parley made.", _output.ToString(), StringComparison.Ordinal);

        // One that never had access here is not made a failure of ending the connection to it.
        Assert.Equal(0, await RemoveAsWell(0));
        Assert.Equal(73, await RemoveAsWell(73));
        Assert.Empty(_error.ToString());
        Assert.Equal(1, await RemoveAsWell(null));
    }

    [Theory]
    [InlineData(0, 73)]
    [InlineData(65, 65)]
    public async Task Access_that_cannot_be_looked_up_is_said_and_never_taken_for_none(int ended, int code)
    {
        // Too large to be a file of keys, which is refused on every system as a file of somebody else is.
        await using (var file = File.Create(_keys.Path))
        {
            file.SetLength(5 * 1024 * 1024);
        }

        Assert.Equal(code, await RemoveAsWell(ended));
        Assert.StartsWith("laptop may still be able to connect to this computer. ", _error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("can no longer connect", _output.ToString(), StringComparison.Ordinal);
    }
}
