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
    private readonly int _one = FreeForABroker(0);
    private readonly int _two;

    public OneCommandConnectsToAnotherComputerTests()
    {
        _two = FreeForABroker(_one);
        Answers("storefront");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // One that Parley gives a project, because no other port of the other computer is opened here under its own number.
    private static int FreeForABroker(int not)
    {
        while (true)
        {
            var port = Random.Shared.Next(PortLedger.BandFirst + 100, PortLedger.BandLast + 1);

            if (port != not && Connections.IsFree(port))
            {
                return port;
            }
        }
    }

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

    private ConnectCommand Command(params ProjectSettings[] here) => new(_ssh, Registry, () => here, _output, _error)
    {
        Answers = (_, project, _) => Task.FromResult(_silent.Contains(project) ? "no" : null),
        EntryHere = () => LogonEntry.None,
        OpensWithin = TimeSpan.FromSeconds(5),
        KeptWithin = TimeSpan.FromMilliseconds(100),
        InterruptedWithin = TimeSpan.Zero,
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

        Assert.Equal($"{MachineName.Current}\n{PretendSsh.OpenHalf}\n", Assert.Single(_ssh.Sent));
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
        await using var kept = new FileStream(Connections.KeyOf(Kept, "devbox") + ".lock", FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(0, await Command().ConnectAsync("you@DEVBOX", Ct));

        var now = Assert.Single(Read());
        Assert.Equal(before, now.Projects[0]);
        Assert.Equal("catalogue", now.Projects[1].Name);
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
    public async Task A_name_that_two_computers_have_comes_with_the_command_that_says_which()
    {
        _ssh.Said = PretendSsh.Answer(Answer(new ProjectHere("storefront", _one)) with { Computer = "buildbox" });
        Assert.Equal(0, await Command().ConnectAsync("you@buildbox", Ct));
        _ = _output.GetStringBuilder().Clear();
        Answers("storefront", "catalogue");

        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));

        var here = Read().Single(one => one.Computer == "devbox").Projects.Single(one => one.Name == "storefront").Address;
        Assert.Contains(
            $"  storefront: buildbox has a project of that name too. Agents here can be in one of the two, not in both. To add one to this one: parley enroll <folder> --into storefront --broker {here}{Environment.NewLine}",
            _output.ToString(),
            StringComparison.Ordinal);
        Assert.Contains($"  catalogue{Environment.NewLine}", _output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("cannot join", _output.ToString(), StringComparison.Ordinal);

        // With one here in the other's, the node would join neither.
        var theirs = Read().Single(one => one.Computer == "buildbox").Projects[0].Address;
        await File.WriteAllTextAsync(
            Registry,
            """{"agents": {"9f2c1a77-3b41-4e0e-8a6f-7c4b2d9e5011": {"name": "orders", "command": "claude", "projects": {"storefront": {"broker": "ADDRESS"}}}}}"""
                .Replace("ADDRESS", theirs, StringComparison.Ordinal),
            Ct);
        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));
        Assert.Contains(
            "agents here are in the project of that name on buildbox, and all agents of this computer must be in the same one of the two. "
                + $"To move them to this one, run this for each of them: parley enroll <folder> --into storefront --broker {here}{Environment.NewLine}",
            _output.ToString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_port_that_a_project_of_this_computer_has_is_given_up_and_it_is_said()
    {
        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));
        Assert.Equal(_one, Read()[0].Projects[0].Here);
        var own = new ProjectSettings(ProjectName.Create("orders"), "parley.db", $"http://127.0.0.1:{_one}", null);

        // Neither broker runs, so nothing but the project's own file says whose the port is.
        Assert.Equal(0, await Command(own).ConnectAsync("you@devbox", Ct));

        Assert.NotEqual(_one, Read()[0].Projects[0].Here);
        Assert.Contains("parley enroll <folder> --into storefront", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nobody_is_told_to_add_an_agent_again_to_a_project_whose_name_one_here_has()
    {
        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));
        var own = new ProjectSettings(ProjectName.Create("storefront"), "parley.db", $"http://127.0.0.1:{_one}", null);

        Assert.Equal(0, await Command(own).ConnectAsync("you@devbox", Ct));

        Assert.NotEqual(_one, Read()[0].Projects[0].Here);
        Assert.DoesNotContain("--into storefront", _output.ToString(), StringComparison.Ordinal);
    }

    // Whoever has the other computer would choose what answers here at an address that a person or a program knows, such as the console's.
    [Theory]
    [InlineData(5280)]
    [InlineData(5432)]
    [InlineData(PortLedger.BandFirst - 1)]
    [InlineData(PortLedger.BandLast + 1)]
    public async Task The_other_computer_chooses_no_port_here(int port)
    {
        _ssh.Said = PretendSsh.Answer(Answer(new ProjectHere("storefront", port)));

        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));

        var kept = Assert.Single(Read()[0].Projects);
        Assert.Equal(port, kept.There);
        Assert.NotEqual(port, kept.Here);
    }

    // Its agents are told of the port still, so whatever answers there would get them.
    [Theory]
    [InlineData("acme")]
    [InlineData("storefront")]
    public async Task A_port_that_agents_here_were_told_of_is_not_used_and_whom_to_add_again_is_said(string known)
    {
        await File.WriteAllTextAsync(
            Registry,
            """{"agents": {"9f2c1a77-3b41-4e0e-8a6f-7c4b2d9e5011": {"name": "orders", "command": "claude", "projects": {"KNOWN": {"broker": "http://localhost:PORT"}}}}}"""
                .Replace("KNOWN", known, StringComparison.Ordinal).Replace("PORT", $"{_one}", StringComparison.Ordinal),
            Ct);

        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));

        // One of the same name may be another computer's, so a person says that it is that one.
        Assert.NotEqual(_one, Read()[0].Projects[0].Here);
        Assert.Equal(known == "storefront", _output.ToString().Contains("parley enroll <folder> --into storefront", StringComparison.Ordinal));

        // Said until they are.
        _ = _output.GetStringBuilder().Clear();
        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));
        Assert.Equal(known == "storefront", _output.ToString().Contains("parley enroll <folder> --into storefront", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_port_that_another_program_took_since_is_given_up_and_it_is_said()
    {
        _ = await Command().ConnectAsync("you@devbox", Ct);
        using var another = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, _one);
        another.Start();
        var had = $"http://127.0.0.1:{_one}";

        ConnectCommand Again(bool trialAnswers) => new(_ssh, Registry, () => [], _output, _error)
        {
            Answers = (address, project, _) => Task.FromResult(address == had || (project == "storefront" && !trialAnswers) ? "no" : null),
            OpensWithin = TimeSpan.FromSeconds(5),
            KeptWithin = TimeSpan.FromMilliseconds(100),
        };

        // Its broker there is only down, so nothing says whose the port is, and the agents that know it keep it.
        Answers("storefront", "catalogue");
        Assert.Equal(0, await Again(trialAnswers: false).ConnectAsync("you@devbox", Ct));
        Assert.Equal(_one, Read()[0].Projects[0].Here);

        Assert.Equal(0, await Again(trialAnswers: true).ConnectAsync("you@devbox", Ct));
        Assert.NotEqual(_one, Read()[0].Projects[0].Here);
        Assert.Contains("parley enroll <folder> --into storefront", _output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("--into catalogue", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_computer_at_a_new_address_keeps_its_ports_here()
    {
        var own = new ProjectSettings(ProjectName.Create("acme"), "parley.db", $"http://127.0.0.1:{_one}", null);
        _ = await Command(own).ConnectAsync("you@devbox", Ct);
        var before = Assert.Single(Read());
        Assert.NotEqual(_one, before.Projects[0].Here);

        // Another one that calls itself the same is not it.
        Assert.NotEqual(0, await Command(own).ConnectAsync("you@192.0.2.7", Ct));
        Assert.Contains("shows another fingerprint", _error.ToString(), StringComparison.Ordinal);
        Assert.Equal("devbox", Assert.Single(Read()).Address);

        _ssh.OneComputer = true;
        Assert.Equal(0, await Command(own).ConnectAsync("you@192.0.2.7", Ct));

        var now = Assert.Single(Read());
        Assert.Equal("192.0.2.7", now.Address);
        Assert.Equal(before.Projects, now.Projects);
        Assert.False(File.Exists(Connections.KeyOf(Kept, "devbox")));
        Assert.True(File.Exists(Connections.KeyOf(Kept, "192.0.2.7")));
    }

    [Theory]
    [InlineData(LogonEntry.Broker, true)]
    [InlineData(LogonEntry.Node, true)]
    [InlineData(LogonEntry.None, false)]
    public async Task That_it_is_open_after_a_restart_is_said_only_when_Parley_starts_by_itself(object entry, bool starts)
    {
        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));
        using var node = await Connections.HoldAsync(Connections.KeyOf(Kept, "devbox"), Ct);
        using var open = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, Read()[0].Projects[0].Here);
        open.Start();
        var again = new ConnectCommand(_ssh, Registry, () => [], _output, _error)
        {
            Answers = (_, _, _) => Task.FromResult<string?>(null),
            Holds = _ => true,
            EntryHere = () => (LogonEntry)entry,
            OpensWithin = TimeSpan.FromSeconds(5),
            KeptWithin = TimeSpan.FromSeconds(5),
        };

        Assert.Equal(0, await again.ConnectAsync("you@devbox", Ct));

        Assert.Equal(starts, _output.ToString().Contains("also after a restart", StringComparison.Ordinal));
        Assert.Equal(!starts, _output.ToString().Contains("Parley keeps this open while it runs", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(LogonEntry.Broker, true, "parley broker start")]
    [InlineData(LogonEntry.Broker, false, "parley broker start")]
    [InlineData(LogonEntry.None, true, "parley autostart install --hidden")]
    [InlineData(LogonEntry.None, false, "parley autostart install --agent-only --hidden")]
    [InlineData(LogonEntry.Node, false, "parley autostart install --agent-only --hidden")]
    [InlineData(LogonEntry.Node, true, "parley autostart install --agent-only --hidden")]
    public async Task The_command_that_starts_Parley_never_gives_a_computer_two_nodes(object entry, bool own, string command)
    {
        ProjectSettings[] here = own ? [new(ProjectName.Create("acme"), "parley.db", $"http://127.0.0.1:{_one}", null)] : [];
        var connect = new ConnectCommand(_ssh, Registry, () => here, _output, _error)
        {
            Answers = (_, _, _) => Task.FromResult<string?>(null),
            EntryHere = () => (LogonEntry)entry,
            OpensWithin = TimeSpan.FromSeconds(5),
            KeptWithin = TimeSpan.FromMilliseconds(100),
        };

        Assert.Equal(0, await connect.ConnectAsync("you@devbox", Ct));

        Assert.EndsWith($"at every sign-in: {command}", _output.ToString().TrimEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_that_is_away_keeps_its_port_and_that_is_said()
    {
        var own = new ProjectSettings(ProjectName.Create("acme"), "parley.db", $"http://127.0.0.1:{_one}", null);
        _ = await Command(own).ConnectAsync("you@devbox", Ct);
        var before = Read()[0].Projects[0];
        Assert.NotEqual(_one, before.Here);

        _ssh.Said = PretendSsh.Answer(Answer(new ProjectHere("catalogue", _two)));
        Assert.Equal(0, await Command(own).ConnectAsync("you@devbox", Ct));

        Assert.Equal(["catalogue", "storefront"], Read()[0].Projects.Select(project => project.Name));
        Assert.Contains("devbox does not have these now: storefront.", _output.ToString(), StringComparison.Ordinal);

        Answers("storefront");
        Assert.Equal(0, await Command(own).ConnectAsync("you@devbox", Ct));
        Assert.Equal(before, Read()[0].Projects[0]);
    }

    [Fact]
    public async Task A_project_that_is_away_does_not_lead_to_the_one_that_has_its_port_there_now()
    {
        Answers("storefront", "catalogue");
        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));
        var away = Read()[0].Projects[1];

        _ssh.Said = PretendSsh.Answer(Answer(new ProjectHere("storefront", _one), new ProjectHere("acme", away.There)));
        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));

        var now = Read()[0];
        var acme = now.Projects.Single(project => project.Name == "acme");
        var opened = Ssh.ToOpen(now, "key").Where(one => one.StartsWith("127.0.0.1:", StringComparison.Ordinal)).ToList();

        // Its port here is kept for it, and nothing answers there until it is back.
        Assert.Contains(away, now.Projects);
        Assert.Equal([$"127.0.0.1:{_one}:127.0.0.1:{_one}", $"127.0.0.1:{acme.Here}:127.0.0.1:{away.There}"], opened);
    }

    [Fact]
    public async Task A_removal_waits_for_the_node_and_ends_what_it_left_when_it_was_ended_by_force()
    {
        Answers("storefront");
        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));
        var key = Connections.KeyOf(Kept, "devbox");
        using var left = LeftSsh.Start(key);
        var node = new FileStream(key + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        var removes = Command().RemoveAsync("devbox", Ct);
        await Task.Delay(300, Ct);
        Assert.False(removes.IsCompleted);
        Assert.False(left.Ended);

        // The node is gone before it has looked.
        await node.DisposeAsync();
        Assert.Equal(0, (await removes)?.Code);
        Assert.True(left.Ended);
        Assert.DoesNotContain("has not closed", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_computer_that_is_reached_at_a_new_address_lets_go_of_the_old_connection()
    {
        Answers("storefront");
        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));
        using var left = LeftSsh.Start(Connections.KeyOf(Kept, "devbox"));
        _ssh.OneComputer = true;

        Assert.Equal(0, await Command().ConnectAsync("you@192.0.2.20", Ct));

        Assert.Equal("192.0.2.20", Assert.Single(Read()).Address);
        Assert.True(left.Ended);
    }

    [Fact]
    public async Task A_removal_that_a_node_does_not_follow_says_so()
    {
        Answers("storefront");
        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));
        await using var node = new FileStream(Connections.KeyOf(Kept, "devbox") + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var removal = new ConnectCommand(_ssh, Registry, () => [], _output, _error) { LetsGoWithin = TimeSpan.FromMilliseconds(100) };

        Assert.Equal(0, (await removal.RemoveAsync("devbox", Ct))?.Code);

        Assert.Contains("has not closed the connection to devbox yet", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_connection_that_is_kept_open_leaves_the_persons_list_of_fingerprints_as_it_is()
    {
        Answers("storefront");
        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));

        // Without it SSH adds and removes the other computer's keys in known_hosts by itself, with nobody there.
        Assert.Contains("UpdateHostKeys=no", Ssh.ToOpen(Read()[0], "key"));
        Assert.Contains("IdentityFile=none", Ssh.ToOpen(Read()[0], "key"));
    }

    [Fact]
    public async Task A_computer_that_gets_the_number_another_one_had_is_still_known_by_its_name()
    {
        Answers("storefront");
        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));

        // SSH before 8.5 checks the number too, and refuses it for good after a router has given it to another computer.
        Assert.Contains("CheckHostIP=no", Ssh.ToAsk("you", "devbox"));
        Assert.Contains("CheckHostIP=no", Ssh.ToOpen(Read()[0], "key"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_a_port_that_is_opened_is_taken_for_the_nodes_own(bool opened)
    {
        Answers("storefront", "catalogue");
        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));
        var had = Read()[0].Projects[1];

        if (!opened)
        {
            _ssh.Said = PretendSsh.Answer(Answer(new ProjectHere("storefront", _one), new ProjectHere("acme", had.There)));
            Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));
        }

        using var another = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, had.Here);
        another.Start();
        var again = new ConnectCommand(_ssh, Registry, () => [], _output, _error)
        {
            Answers = (address, _, _) => Task.FromResult(address == had.Address ? "no" : null),
            Holds = _ => true,
            OpensWithin = TimeSpan.FromSeconds(5),
            KeptWithin = TimeSpan.FromMilliseconds(100),
        };

        Assert.Equal(0, await again.ConnectAsync("you@devbox", Ct));
        Assert.Equal(opened, Read()[0].Projects.Single(project => project.Name == "catalogue").Here == had.Here);
    }

    [Fact]
    public async Task A_second_account_of_a_computer_takes_nothing_from_the_first()
    {
        _ = await Command().ConnectAsync("you@devbox", Ct);

        Assert.NotEqual(0, await Command().ConnectAsync("ana@devbox", Ct));
        Assert.Single(_ssh.Sent);
        _ssh.OneComputer = true;
        Assert.NotEqual(0, await Command().ConnectAsync("ana@192.0.2.7", Ct));

        Assert.Equal("you", Assert.Single(Read()).Account);
        Assert.Contains("connects to devbox as you already", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_port_the_system_keeps_for_itself_is_given_up()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows keeps ports for itself.");

        var port = Enumerable.Range(1024, 64000).FirstOrDefault(Connections.IsReserved);
        Assert.SkipWhen(port == 0, "This computer keeps none now.");
        await Connections.ChangeAsync(Kept, _ => [new Connection("devbox", "devbox", "you", [new ConnectedProject("storefront", _one, port)])], Ct);

        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));

        Assert.NotEqual(port, Read()[0].Projects[0].Here);
        Assert.Contains("parley enroll <folder> --into storefront", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_connection_that_was_made_while_a_password_was_waited_for_loses_nothing()
    {
        // Both computers have a project on the same port, as most do.
        _ssh.Meanwhile = () => Connections.ChangeAsync(
            Kept, _ => [new Connection("buildbox", "buildbox", "you", [new ConnectedProject("catalogue", _one, _one)])], Ct);

        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));

        Assert.Equal(["buildbox", "devbox"], Read().Select(one => one.Computer));
        Assert.Equal(_one, Read()[0].Projects[0].Here);
        Assert.NotEqual(_one, Read()[1].Projects[0].Here);
    }

    [Fact]
    public async Task What_could_not_be_read_again_is_not_written()
    {
        _ = await Command().ConnectAsync("you@devbox", Ct);

        await Assert.ThrowsAsync<IOException>(() => Connections.ChangeAsync(
            Kept, all => [.. all, new Connection("buildbox", "buildbox", "you", [new ConnectedProject("catalogue", _one, all[0].Projects[0].Here)])], Ct));

        Assert.Equal("devbox", Assert.Single(Read()).Computer);
    }

    [Fact]
    public void Windows_words_for_a_port_in_use_are_not_taken_for_access_that_was_refused()
    {
        var said = new SshSaid(255, string.Empty, "bind [127.0.0.1]:28301: Permission denied\r\nchannel_setup_fwd_listener_tcpip: cannot listen to port: 28301");

        Assert.Contains("is used by another program", SshWords.Why(said, "you", "devbox", byKey: true), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("you@devbox: Permission denied (publickey).", true)]
    [InlineData("you@devbox: Permission denied (publickey,gssapi-with-mic).", true)]
    [InlineData("Permission denied, please try again.\r\nyou@devbox: Permission denied (publickey,password).", false)]
    [InlineData("you@devbox: Permission denied (publickey,keyboard-interactive).", false)]
    [InlineData("Permission denied, please try again.\r\nReceived disconnect from 192.0.2.1 port 22:2: Too many authentication failures", false)]
    public void A_password_is_not_blamed_where_the_computer_takes_only_keys(string error, bool onlyKeys)
    {
        var why = SshWords.Why(new SshSaid(255, string.Empty, error), "you", "devbox");

        Assert.Equal(onlyKeys, why.Contains("takes no password, only a key", StringComparison.Ordinal));
        Assert.Equal(!onlyKeys, why.Contains("with that password", StringComparison.Ordinal));
    }

    [Fact]
    public void Too_many_keys_are_not_a_wrong_password_and_are_left_out_the_second_time()
    {
        var said = new SshSaid(255, string.Empty, "Received disconnect from 192.0.2.1 port 22:2: Too many authentication failures");

        Assert.True(SshWords.HadTooManyKeys(said));
        Assert.Contains("Take those that are not for devbox out of the agent", SshWords.Why(said, "you", "devbox"), StringComparison.Ordinal);
        Assert.Contains("did not accept you with that password", SshWords.Why(said with { WithKeys = false }, "you", "devbox"), StringComparison.Ordinal);
        Assert.Contains("PubkeyAuthentication=no", Ssh.ToAsk("you", "devbox", withKeys: false));
        Assert.DoesNotContain("PubkeyAuthentication=no", Ssh.ToAsk("you", "devbox"));
    }

    [Fact]
    public void The_fingerprints_of_a_computer_are_read_without_those_that_were_revoked() =>
        Assert.Equal(
            ["ssh-ed25519 AAAA", "ecdsa-sha2-nistp256 BBBB"],
            Ssh.Keys("# Host devbox found: line 3\r\n|1|x=|y= ssh-ed25519 AAAA\r\n@revoked devbox ssh-rsa CCCC\ndevbox ecdsa-sha2-nistp256 BBBB a comment\n\n"));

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
        Assert.True(File.Exists(Connections.KeyOf(Kept, "devbox")), "devbox may hold this key since an earlier try");
        await Refused("you@buildbox", "did not accept you with that password");
        Assert.False(File.Exists(Connections.KeyOf(Kept, "buildbox")) || File.Exists(Connections.KeyOf(Kept, "buildbox") + ".pub"));
        _ssh.Said = PretendSsh.Answer(Answer() with { Problem = "Open Terminal (Admin)." });
        await Refused("you@devbox", "devbox gave no access. Open Terminal (Admin).");
        _ssh.Said = PretendSsh.Answer(Answer() with { Computer = MachineName.Current });
        await Refused("you@devbox", $"Both computers are called {MachineName.Current}");
        _ssh.Said = PretendSsh.Answer(Answer(new ProjectHere("storefront", _one)) with { Protocol = "0.1" });
        await Refused("you@devbox", "do not understand each other");
        _ssh.Said = PretendSsh.Answer(Answer());
        await Refused("you@devbox", "Parley has no project on devbox in the account you.");
        _ssh.Said = good;
        _ = _silent.Add("storefront");
        await Refused("you@devbox", "none of its projects answers. If Parley is not running on devbox, start it there");
        _ssh.Refuses = new SshSaid(255, string.Empty, "Permission denied (publickey).");
        await Refused("you@devbox", "its SSH server did not let this computer in with the key");
        Assert.NotEqual(0, await new ConnectCommand(null, Registry, () => [], _output, _error).ConnectAsync("you@devbox", Ct));
        Assert.Contains("This computer has no SSH", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Removed_here_its_key_is_gone_and_what_is_left_there_is_said()
    {
        _ = await Command().ConnectAsync("you@devbox", Ct);
        var key = Connections.KeyOf(Kept, "devbox");
        Assert.True(File.Exists(key));

        Assert.Null(await Command().RemoveAsync("buildbox", Ct));
        Assert.Equal(0, (await Command().RemoveAsync("DevBox", Ct))?.Code);

        Assert.Empty(Read());
        Assert.False(File.Exists(key) || File.Exists(key + ".pub"));
        Assert.Contains($"run this on devbox: parley connect --remove {MachineName.Current}", _output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Removed_by_its_address_a_computer_that_connects_here_too_loses_its_access_or_it_is_said(bool canBeRead)
    {
        var keys = new KeysFile(Path.Combine(_folder, "authorized_keys"), OfAdministrators: false);
        var changing = Path.Combine(_folder, "lock");
        var acme = new ProjectSettings(ProjectName.Create("acme"), "parley.db", $"http://127.0.0.1:{_two}", null);
        Assert.Equal(0, await AccessHere.AcceptAsync(new StringReader($"devbox\n{PretendSsh.OpenHalf}\n"), keys, changing, [acme], _output, _error, Ct));
        Assert.Equal("devbox", Assert.Single(GivenAccess.List(keys.Read())).Computer);
        Assert.Equal(0, await Command().ConnectAsync("you@192.0.2.20", Ct));

        if (!canBeRead)
        {
            // Too large to be a file of keys, which is refused on every system.
            await using var file = File.OpenWrite(keys.Path);
            file.SetLength(5 * 1024 * 1024);
        }

        var ended = await Command().RemoveAsync("192.0.2.20", Ct);
        var code = await AccessHere.RemoveAsWellAsync(ended, "192.0.2.20", keys, changing, _output, _error, Ct);

        Assert.Empty(Read());

        if (canBeRead)
        {
            Assert.Equal(0, code);
            Assert.Empty(GivenAccess.List(keys.Read()));
            Assert.Contains("devbox can no longer connect with the key that Parley made.", _output.ToString(), StringComparison.Ordinal);
        }
        else
        {
            // The connection is gone by now, so its address would find nobody the next time.
            Assert.Equal(73, code);
            Assert.StartsWith("devbox may still be able to connect to this computer. ", _error.ToString(), StringComparison.Ordinal);
            Assert.EndsWith($"parley connect --remove devbox{Environment.NewLine}", _error.ToString(), StringComparison.Ordinal);
        }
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

    [Fact]
    public void No_address_has_its_key_where_a_half_of_another_one_goes()
    {
        string[] files = [.. new[] { "acme", "acme.pub", "acme.lock", "acme.running", "acme." }.Select(address => Connections.KeyOf(Kept, address))];

        Assert.Equal(Connections.KeyOf(Kept, "acme"), Connections.KeyOf(Kept, "ACME"));
        Assert.All(files, file => Assert.Matches("^to-[0-9a-f]{64}$", Path.GetFileName(file)));
        Assert.Equal(files.Length, files.Distinct().Count());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_was_interrupted_is_not_explained_as_a_failure(bool asked)
    {
        // SSH gets the same Ctrl+C, and here it ends before this command has heard of it.
        using var interrupted = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _ssh.Said = asked ? new SshSaid(130, string.Empty, string.Empty) : PretendSsh.Answer(Answer(new ProjectHere("storefront", _one)));
        _ssh.Refuses = asked ? null : new SshSaid(255, string.Empty, string.Empty);
        void Later() => interrupted.CancelAfter(TimeSpan.FromMilliseconds(200));
        _ssh.Meanwhile = () =>
        {
            if (asked)
            {
                Later();
            }

            return Task.CompletedTask;
        };
        _ssh.Opening = Later;
        var connect = new ConnectCommand(_ssh, Registry, () => [], _output, _error) { EntryHere = () => LogonEntry.None, InterruptedWithin = TimeSpan.FromSeconds(30) };

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connect.ConnectAsync("you@devbox", interrupted.Token));

        Assert.Equal(string.Empty, _error.ToString());
    }

    [Fact]
    public async Task Two_that_connect_at_once_make_one_key()
    {
        _ = await Task.WhenAll(Command().ConnectAsync("you@devbox", Ct), Command().ConnectAsync("you@devbox", Ct));

        Assert.Equal(1, _ssh.Made);
        Assert.Equal(2, _ssh.Sent.Count);
    }

    [Fact]
    public async Task A_key_that_was_deleted_while_it_connected_is_said_and_nothing_is_kept()
    {
        _ssh.Meanwhile = () =>
        {
            File.Delete(Connections.KeyOf(Kept, "devbox"));

            return Task.CompletedTask;
        };

        Assert.NotEqual(0, await Command().ConnectAsync("you@devbox", Ct));
        Assert.Contains("Connect again", _error.ToString(), StringComparison.Ordinal);
        Assert.Empty(Read());
    }

    [Theory]
    [InlineData(300, false)]
    [InlineData(4000, true)]
    public async Task A_removal_is_said_as_it_was_while_another_program_reads_the_key(int milliseconds, bool stays)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses to delete a file that is read.");
        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));
        var key = Connections.KeyOf(Kept, "devbox");
        var reads = new FileStream(key, FileMode.Open, FileAccess.Read, FileShare.Read);
        
        // A thread of its own, because a busy machine gives a task its turn too late.
        var ends = new Thread(() => { Thread.Sleep(milliseconds); reads.Dispose(); });
        ends.Start();

        Assert.Equal(0, (await Command().RemoveAsync("devbox", Ct))?.Code);
        Assert.Empty(Read());
        Assert.Contains("no longer connects to devbox", _output.ToString(), StringComparison.Ordinal);
        Assert.Equal(stays, _error.ToString().Contains($"Delete it yourself: {key}", StringComparison.Ordinal));
        Assert.Equal(stays, File.Exists(key));
        ends.Join();
    }

    [Fact]
    public async Task One_that_is_refused_leaves_the_key_of_one_that_was_let_in()
    {
        var good = _ssh.Said;
        var first = true;
        _ssh.Meanwhile = async () =>
        {
            if (first)
            {
                first = false;
                Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));
                _ssh.Said = new SshSaid(255, string.Empty, "you@devbox: Permission denied (password).");
            }
        };

        Assert.NotEqual(0, await Command().ConnectAsync("you@devbox", Ct));
        Assert.True(File.Exists(Connections.KeyOf(Kept, Assert.Single(Read()).Address)));
        Assert.Equal(0, good.Code);
    }

    [Fact]
    public async Task What_this_computers_ssh_makes_is_a_key_that_parley_takes()
    {
        Assert.SkipWhen(Ssh.Find() is null, "This computer has no SSH.");

        var file = Path.Combine(Path.GetDirectoryName(Kept)!, "made", "key");
        Assert.Null(await Ssh.Find()!.MakeKeyAsync(file, Ct));

        var open = await File.ReadAllTextAsync(file + ".pub", Ct);
        Assert.StartsWith("ecdsa-sha2-nistp384 ", open, StringComparison.Ordinal);
        Assert.True(GivenAccess.IsPair(await File.ReadAllTextAsync(file, Ct), open));

        // An OpenSSH before 7.8 writes another form without it, which is taken for half a key and made again each time.
        Assert.Contains("-o", GivenAccess.KeyOptions);
    }

    [Fact]
    public void A_half_that_was_cut_short_is_no_pair()
    {
        var body = PretendSsh.ClosedHalf.Split('\n')[1];
        var whole = Convert.FromBase64String(body);

        Assert.True(GivenAccess.IsPair(PretendSsh.ClosedHalf, PretendSsh.OpenHalf));
        Assert.All(Enumerable.Range(0, whole.Length), length => Assert.False(GivenAccess.IsPair(Convert.ToBase64String(whole[..length]), PretendSsh.OpenHalf)));
    }

    [Theory]
    [InlineData(".pub", "")]
    [InlineData(".pub", "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIAEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB connection")]
    [InlineData("", "")]
    [InlineData("", "-----BEGIN OPENSSH PRIVATE KEY-----\nb3BlbnNzaC1r")]
    public async Task Halves_that_do_not_fit_are_made_again(string half, string holds)
    {
        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));
        await File.WriteAllTextAsync(Connections.KeyOf(Kept, "devbox") + half, holds, Ct);

        Assert.Equal(0, await Command().ConnectAsync("you@devbox", Ct));
        Assert.Equal(PretendSsh.ClosedHalf, await File.ReadAllTextAsync(Connections.KeyOf(Kept, "devbox"), Ct));
        Assert.EndsWith($"\n{PretendSsh.OpenHalf}\n", _ssh.Sent[^1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\u0001 {0}\nGoodbye from parley-connect host\n")]
    [InlineData("parley-connect is used here. {0}\n")]
    [InlineData("{0}\u001b[0m\n")]
    [InlineData("{0}\r\nparley-connect {{}}\r\n")]
    public void An_answer_is_found_between_what_a_sign_in_prints(string around)
    {
        const string Json = """{"version":"0.88.0","protocol":"0.41","computer":"devbox","projects":[]}""";

        Assert.True(ConnectCommand.TryReadAnswer(around.Replace("{0}", AccessHere.AnswerMark + Json, StringComparison.Ordinal).Replace("{{}}", "{}", StringComparison.Ordinal), out var answer));
        Assert.Equal("devbox", answer.Computer);
    }

    [Fact]
    public void An_answer_is_found_after_what_a_sign_in_prints_without_ending_its_line()
    {
        const string Json = """{"version":"0.88.0","protocol":"0.41","computer":"devbox","projects":[]}""";

        Assert.True(ConnectCommand.TryReadAnswer($"Welcome\n\u001b]0;devbox\u0007{AccessHere.AnswerMark}{Json}\n", out var answer));
        Assert.Equal("devbox", answer.Computer);
    }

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
    [InlineData("you", "parley connect you@devbox")]
    [InlineData("Zoë Smith", "parley connect \"Zoë Smith@devbox\"")]
    [InlineData(@"corp\you", "parley connect \"corp\\you@devbox\"")]
    public void A_command_that_is_said_can_be_typed_as_it_stands(string account, string typed) =>
        Assert.EndsWith(typed, SshWords.Why(new SshSaid(255, string.Empty, "Permission denied (publickey)."), account, "devbox", byKey: true), StringComparison.Ordinal);

    [Theory]
    [InlineData("you@devbox", "you", "devbox")]
    [InlineData(@"corp\you@devbox.local", @"corp\you", "devbox.local")]
    [InlineData("you@example.com@192.0.2.7", "you@example.com", "192.0.2.7")]
    [InlineData("Zoë Smith@devbox", "Zoë Smith", "devbox")]
    [InlineData("you -v@devbox", null, null)]
    [InlineData("you @devbox", null, null)]
    [InlineData("you$(calc)@devbox", null, null)]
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
