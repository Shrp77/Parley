using Parley.Core;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary><c>parley connect you@devbox</c> records a connection once each step has worked, and says what is wrong when one has not (feature 082).</summary>
[Integration]
public sealed class OneCommandConnectsToAnotherComputerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("parley-connect-").FullName;
    private readonly PretendSsh _ssh = new();
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();
    private readonly HashSet<string> _silent = [];
    private readonly int _one = Connections.FreePort(new HashSet<int>());
    private readonly int _two;

    public OneCommandConnectsToAnotherComputerTests()
    {
        _two = Connections.FreePort(new HashSet<int> { _one });
        Answers("storefront");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Registry => Path.Combine(_folder, "node.json");

    private string Kept => Connections.Beside(Registry);

    public void Dispose()
    {
        _output.Dispose();
        _error.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private static AccessAnswer Answer(params ProjectHere[] projects) => new("0.88.0", ProtocolVersion.Current, "devbox", projects);

    private void Answers(params string[] projects) =>
        _ssh.Said = PretendSsh.Answer(Answer([.. projects.Select((name, at) => new ProjectHere(name, at == 0 ? _one : _two))]));

    private ConnectCommand Command(params ProjectSettings[] here) => new(_ssh, Registry, here, _output, _error)
    {
        Answers = (_, project, _) => Task.FromResult(_silent.Contains(project) ? "no" : null),
        OpensWithin = TimeSpan.FromSeconds(5),
        KeptWithin = TimeSpan.FromMilliseconds(100),
    };

    private IReadOnlyList<Connection> Read()
    {
        Assert.True(Connections.TryRead(Kept, out var all, out var problem), problem);

        return all;
    }

    [Fact]
    public async Task It_gives_the_open_half_of_a_new_key_and_keeps_where_each_project_is()
    {
        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));

        Assert.Equal($"{MachineName.Current}\nssh-ed25519 AAAA parley\n", Assert.Single(_ssh.Sent));
        var kept = Assert.Single(Read());
        Assert.Equal(("devbox", "devbox", "you"), (kept.Computer, kept.Address, kept.Account));
        Assert.Equal([new ConnectedProject("storefront", _one, _one)], kept.Projects);
        Assert.Contains("Connected to devbox.", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("parley autostart install --agent-only --hidden", _output.ToString(), StringComparison.Ordinal);

        // It was tried through ports of its own, and nothing of that is left.
        Assert.NotEqual(_one, Assert.Single(_ssh.Tunnels).To.Projects[0].Here);
        Assert.True(_ssh.Tunnels[0].Ended.IsCompleted);
    }

    [Fact]
    public async Task Run_again_it_keeps_each_port_and_adds_what_is_new()
    {
        _ = await Command().ConnectAsync("you@devbox", Ct);
        var before = Read()[0].Projects[0];
        Answers("storefront", "catalogue");

        // The node holds the port by now.
        await using var node = _ssh.Open(Read()[0], "key").ConfigureAwait(false);
        Assert.Equal(0, await Command().ConnectAsync("you@DEVBOX", Ct));

        var kept = Assert.Single(Read());
        Assert.Equal(before, kept.Projects[0]);
        Assert.Equal("catalogue", kept.Projects[1].Name);
        Assert.Contains("catalogue, new", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Parley keeps this open", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_port_that_is_taken_here_is_not_used_and_a_name_that_is_here_is_said()
    {
        var own = new ProjectSettings(ProjectName.Create("storefront"), "parley.db", $"http://127.0.0.1:{_one}", null);

        Assert.Equal(0, await Command(own).ConnectAsync("you@devbox", Ct));

        Assert.NotEqual(_one, Read()[0].Projects[0].Here);
        Assert.Contains("agents here cannot join it, because this computer has a project of that name", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_has_not_worked_is_said_and_nothing_is_kept()
    {
        async Task Refused(string typed, string says)
        {
            _ = _error.GetStringBuilder().Clear();
            Assert.NotEqual(0, await Command().ConnectAsync(typed, Ct));
            Assert.Contains(says, _error.ToString(), StringComparison.Ordinal);
            Assert.Empty(Read());
        }

        var good = _ssh.Said;

        await Refused("devbox", "parley connect you@devbox");
        await Refused("you@-oProxyCommand=calc", "does not say an account and a computer");
        _ssh.Said = new SshSaid(127, "sh: parley: not found\n", string.Empty);
        await Refused("you@devbox", "Parley there did not answer");
        _ssh.Said = new SshSaid(255, string.Empty, "you@devbox: Permission denied (password).");
        await Refused("you@devbox", "did not accept you with that password");
        _ssh.Said = PretendSsh.Answer(Answer() with { Problem = "Open Terminal (Admin)." });
        await Refused("you@devbox", "devbox gave no access. Open Terminal (Admin).");
        _ssh.Said = PretendSsh.Answer(Answer(new ProjectHere("storefront", _one)) with { Protocol = "0.1" });
        await Refused("you@devbox", "do not understand each other");
        _ssh.Said = PretendSsh.Answer(Answer());
        await Refused("you@devbox", "has no project yet");
        _ssh.Said = good;
        _ = _silent.Add("storefront");
        await Refused("you@devbox", "Parley is not running there");
        _ssh.Refuses = new SshSaid(255, string.Empty, "Permission denied (publickey).");
        await Refused("you@devbox", "no longer accepts this computer");
        Assert.NotEqual(0, await new ConnectCommand(null, Registry, [], _output, _error).ConnectAsync("you@devbox", Ct));
        Assert.Contains("This computer has no SSH", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Removed_here_its_key_is_gone_and_what_is_left_there_is_said()
    {
        _ = await Command().ConnectAsync("you@devbox", Ct);
        var key = Connections.KeyOf(Kept, "devbox");
        Assert.True(File.Exists(key));

        Assert.Null(await Command().RemoveAsync("buildbox", Ct));
        Assert.Equal(0, await Command().RemoveAsync("DevBox", Ct));

        Assert.Empty(Read());
        Assert.False(File.Exists(key) || File.Exists(key + ".pub"));
        Assert.Contains($"run this on devbox: parley connect --remove {MachineName.Current}", _output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"version":"0.88.0","protocol":"0.41","computer":"dev box","projects":[]}""")]
    [InlineData("""{"version":"0.88.0","protocol":"0.41","computer":"devbox","projects":[{"name":"A b","port":19100}]}""")]
    [InlineData("""{"version":"0.88.0","protocol":"0.41","computer":"devbox","projects":[{"name":"acme","port":22}]}""")]
    [InlineData("""{"version":"0.88.0","protocol":"0.41","computer":"devbox","projects":[{"name":"acme","port":19100},{"name":"acme","port":19101}]}""")]
    [InlineData("""{"version":"0.88.0\u001b[2J","protocol":"0.41","computer":"devbox","projects":[]}""")]
    [InlineData("""{"version":"0.88.0","protocol":"0.41","computer":"devbox","projects":[null]}""")]
    [InlineData("""{"version":"0.88.0","protocol":"0.41","computer":"devbox"}""")]
    [InlineData("[]")]
    [InlineData("{")]
    public void An_answer_with_a_value_that_cannot_be_one_is_none(string json) =>
        Assert.False(ConnectCommand.TryReadAnswer($"{AccessHere.AnswerMark}{json}\n", out _));

    [Theory]
    [InlineData("""[{"computer":"devbox","address":"-oProxyCommand=calc","account":"you","projects":[]}]""")]
    [InlineData("""[{"computer":"devbox","address":"devbox","account":"-v","projects":[]}]""")]
    [InlineData("""[{"computer":"devbox","address":"devbox","account":"you","projects":[{"name":"acme","there":19100,"here":80}]}]""")]
    [InlineData("""[{"computer":"devbox","address":"devbox","account":"you"}]""")]
    [InlineData("""[null]""")]
    [InlineData("nothing")]
    public async Task A_file_that_was_changed_is_not_used_and_not_written_over(string held)
    {
        await File.WriteAllTextAsync(Kept, held, Ct);

        Assert.False(Connections.TryRead(Kept, out var none, out var problem));
        Assert.Empty(none);
        Assert.NotNull(problem);
        await Assert.ThrowsAsync<IOException>(() => Connections.ChangeAsync(Kept, all => all, Ct));
        Assert.Equal(held, await File.ReadAllTextAsync(Kept, Ct));
    }

    [Theory]
    [InlineData("you@devbox", "you", "devbox")]
    [InlineData(@"corp\you@devbox.local", @"corp\you", "devbox.local")]
    [InlineData("you@example.com@192.0.2.7", "you@example.com", "192.0.2.7")]
    [InlineData("you@", null, null)]
    [InlineData("@devbox", null, null)]
    [InlineData("-l@devbox", null, null)]
    [InlineData("you@dev box", null, null)]
    [InlineData("you@devbox\n", null, null)]
    public void What_is_typed_is_a_plain_account_and_a_plain_computer(string typed, string? account, string? address)
    {
        Assert.Equal(account is not null, Connections.TryReadTarget(typed, out var who, out var where));

        if (account is not null)
        {
            Assert.Equal((account, address), (who, where));
        }
    }
}
