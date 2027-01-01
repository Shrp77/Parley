using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.AspNetCore.Http;
using Parley.Web.AddComputer;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>What the page for adding a computer takes from its address and puts into commands and rules (feature 083). A link can be written by anybody.</summary>
[Unit]
public sealed class ChoicesForAddingAComputerTests
{
    private const string Whole = "?step=5&os=windows&into=storefront&had=devbox&agent=claude";

    private static readonly string[] Served = ["catalogue", "storefront"];

    private static AddChoices Read(string address, MemoryConsole.PretendComputer? here = null) =>
        AddChoices.Read(new QueryCollection(QueryHelpers.ParseQuery(address)), Served, here ?? new MemoryConsole.PretendComputer(), new Reached([new ComputerThere("buildbox", [])], ["laptop"], ["catalogue"]));

    private static string Everything(string address, MemoryConsole.PretendComputer? here = null)
    {
        var choices = Read(address, here);
        var words = new StepWords(choices, here ?? new MemoryConsole.PretendComputer(), "0.89.0");

        return StepsFile.Write("Steps", [(4, words.Install()), (5, words.Connect(Served, saved: true)), (6, words.SetUp(saved: true)), (7, words.AddAgent(saved: true))]);
    }

    [Fact]
    public void What_is_chosen_comes_back_out_of_the_address_it_makes()
    {
        var first = Read("?step=6&os=windows&into=storefront&into=catalogue&had=devbox&agent=claude&agent=agy&account=ann&host=192.168.1.20"
            + "&folder=C%3A%5Csrc%5Corders&tool=node&tool=go&other=make+test%0A.%5Cgradlew+test&use=agy&again=laptop");
        var again = Read(first.Address(AddChoices.AddAgent)[AddChoices.Path.Length..]);

        Assert.Equal(AddChoices.AddAgent, again.Step);
        Assert.Equal(first.Address(1), again.Address(1));
        Assert.Equal(["catalogue", "storefront"], again.Projects);
        Assert.Equal(("ann", "192.168.1.20", @"C:\src\orders", "laptop"), (again.Account, again.Host, again.Folder, again.Again));
        Assert.Equal(["make test", @".\gradlew test"], again.Other);
        Assert.Same(AgentType.Antigravity, again.Use);
    }

    [Theory]
    [InlineData("", 1, false)]
    [InlineData("?step=2", 1, true)]
    [InlineData("?step=2&os=windows", 1, true)]
    [InlineData("?step=2&os=amiga&into=storefront", 1, true)]
    [InlineData("?step=2&os=windows&into=unknown", 1, true)]
    [InlineData("?step=2&os=windows&into=storefront", 2, false)]
    [InlineData("?step=3&os=windows&into=storefront", 2, true)]
    [InlineData("?step=3&os=windows&into=storefront&agent=other", 2, true)]
    [InlineData("?step=5&os=mac&into=storefront&agent=claude", 5, false)]
    [InlineData("?step=7&os=mac&into=storefront&agent=claude&host=-v", 5, true)]
    [InlineData("?step=6&os=mac&into=storefront&agent=claude", 7, false)]
    [InlineData("?step=99&os=mac&into=storefront&agent=claude", 1, false)]
    public void The_step_shown_is_the_first_that_lacks_something(string address, int step, bool says)
    {
        var read = Read(address);

        Assert.Equal(step, read.Step);
        Assert.Equal(says, read.Problem is not null);
    }

    [Fact]
    public void A_link_without_the_computers_that_were_here_counts_those_that_are()
    {
        Assert.Equal(["buildbox", "devbox"], Read("?step=1").Had);
        Assert.Equal(["laptop"], Read("?step=1").Away);
        Assert.Equal(["catalogue"], Read("?step=1").Missed);
        Assert.Contains("&away=laptop&missed=catalogue", Read("?step=1").Address(2), StringComparison.Ordinal);
        Assert.Empty(Read("?had=").Away);
        Assert.Equal(["laptop"], Read("?had=devbox&away=laptop&away=devbox&away=%3Bcalc&missed=unknown").Away);
        Assert.Empty(Read("?had=devbox&missed=unknown").Missed);
        Assert.Empty(Read("?had=").Had);
        Assert.Contains("had=", Read("?had=").Address(2), StringComparison.Ordinal);
        Assert.Equal(["laptop"], Read("?had=laptop&had=a%20b&had=%3Bcalc").Had);
    }

    // SC-002: no field can add a command, an option or a line.
    [Theory]
    [InlineData("account", "you;calc")]
    [InlineData("account", "-oProxyCommand=calc")]
    [InlineData("account", "you\ncalc")]
    [InlineData("account", "you`calc`")]
    [InlineData("account", "$(calc)")]
    [InlineData("account", "a@b\" & calc")]
    [InlineData("host", "devbox;calc")]
    [InlineData("host", "-oProxyCommand=calc")]
    [InlineData("host", "x@devbox")]
    [InlineData("host", "devbox calc")]
    [InlineData("host", "devbox\r\ncalc")]
    [InlineData("into", "storefront;calc")]
    [InlineData("again", "laptop;calc")]
    [InlineData("again", "**calc**")]
    [InlineData("folder", "C:\\src\\x) \"calc")]
    [InlineData("folder", "C:\\src\\*calc")]
    [InlineData("folder", "C:\\src\\[calc](https://example.com)")]
    [InlineData("folder", "C:\\src\\..\\calc")]
    [InlineData("folder", "C:\\src\ncalc")]
    [InlineData("folder", "\\\\server\\calc")]
    [InlineData("other", "make test; calc")]
    [InlineData("other", "make test|calc")]
    [InlineData("other", "make (calc)")]
    [InlineData("other", "make test\ncalc \"x\"")]
    [InlineData("tool", "calc")]
    [InlineData("use", "calc")]
    [InlineData("os", "calc")]
    [InlineData("step", "calc")]
    public void No_field_puts_anything_of_its_own_into_a_command(string field, string value)
    {
        var address = QueryHelpers.AddQueryString("?step=7&os=windows&into=storefront&had=devbox&agent=claude&agent=agy", field, value);

        Assert.DoesNotContain("calc", Everything(address), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("calc", Read(address).Address(AddChoices.AddAgent), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("you", "parley connect you@devbox")]
    [InlineData("Ann Lee", "parley connect \"Ann Lee@devbox\"")]
    [InlineData("CORP\\ann", "parley connect \"CORP\\ann@devbox\"")]
    public void The_account_of_this_computer_is_in_the_command(string who, string command) =>
        Assert.Contains(command, Everything(Whole, new() { Who = who }), StringComparison.Ordinal);

    [Fact]
    public void This_computer_is_never_the_one_that_gets_another_agent()
    {
        Assert.Null(Read(Whole + "&again=DevBox").Again);
        Assert.Equal("laptop", Read(Whole + "&again=laptop").Again);
    }

    [Theory]
    [InlineData(ComputerSystem.Windows)]
    [InlineData(ComputerSystem.Mac)]
    [InlineData(ComputerSystem.Linux)]
    public void Turning_ssh_off_ends_with_a_restart_as_a_connection_outlives_it(ComputerSystem system)
    {
        var words = new StepWords(Read(Whole), new MemoryConsole.PretendComputer { Is = system }, "0.89.0");
        var off = Assert.Single(words.Prepare(SshState.On).After.OfType<Folded>());

        Assert.Contains("Then restart devbox", Assert.IsType<Says>(off.Inside[^1]).Text, StringComparison.Ordinal);

        // Ubuntu's socket goes on taking sign-ins when only the package is removed. What is turned off so is not on again by an install alone.
        Assert.Equal(system == ComputerSystem.Linux, off.Inside.OfType<Typed>().Any(typed => typed.Lines.SequenceEqual(["sudo systemctl disable --now ssh.socket ssh.service"])));
        Assert.Equal(
            system == ComputerSystem.Linux,
            words.Prepare(SshState.Off).Parts[0].Do.OfType<Typed>().Any(typed => typed.Lines.SequenceEqual(["sudo apt install openssh-server && sudo systemctl enable --now ssh"])));
    }

    [Theory]
    [InlineData("windows", @"%APPDATA%\Parley", "Choose it in step 6, under **What may it run without asking?**")]
    [InlineData("mac", "~/Library/Application Support/Parley", "This page writes no rule for a command on a Mac.")]
    [InlineData("linux", "~/.config/Parley", "This page writes no rule for a command on Linux.")]
    public void An_agent_that_stopped_is_explained_by_what_the_new_computer_has(string system, string folder, string command)
    {
        var words = new StepWords(Read($"?step=7&os={system}&into=storefront&had=devbox&agent=agy"), new MemoryConsole.PretendComputer(), "0.89.0");

        Assert.Contains($"`{folder}`", words.WhatItTried("laptop", runs: false), StringComparison.Ordinal);
        Assert.Contains("Allow what it needs in the settings of Antigravity on laptop", words.WhatItTried("laptop", runs: false), StringComparison.Ordinal);
        Assert.Equal(["Antigravity does not allow Parley’s tools", "Antigravity does not allow a command"], words.WhyRefused().Select(why => why.Title));
        Assert.Contains(command, words.WhyRefused()[1].Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("windows")]
    [InlineData("mac")]
    [InlineData("linux")]
    public void Claude_Code_is_allowed_to_use_Parley_before_the_first_repository_is_added(string system)
    {
        // Started by Parley it asks nobody, and was refused parley_inbox at its first turn (review, round 5 lens 3 on 202fc613).
        var words = new StepWords(Read($"?step=4&os={system}&into=storefront&had=devbox&agent=claude"), new MemoryConsole.PretendComputer(), "0.89.0");
        var part = Assert.Single(words.Install().Parts, part => part.Title == "Say what Claude Code may do by itself");

        Assert.Contains(part.Do.OfType<Typed>(), typed => typed is { Program: "Claude Code", Here: false } && typed.Lines.SequenceEqual(["mcp__parley__*"]));
        Assert.Contains("mcp__parley__*", Everything($"?step=4&os={system}&into=storefront&had=devbox&agent=claude"), StringComparison.Ordinal);

        // The next lines are typed after this part, and Claude Code would take them as a message (review, round 6 lens 3 on 4187be36).
        Assert.Contains("type **/exit** and press Enter", Assert.IsType<Says>(part.Do[^1]).Text, StringComparison.Ordinal);

        // The card names the same part, at the step that has it.
        var why = words.WhyRefused();
        Assert.Equal(["Claude Code does not allow Parley’s tools", "Claude Code does not allow a command, or a change to a file"], why.Select(one => one.Title));
        Assert.Contains($"**{part.Title}** in step {words.Shown(AddChoices.Install)}", why[0].Text, StringComparison.Ordinal);
        Assert.All(why, one => Assert.Equal(AddChoices.Install, one.Show));
    }

    [Theory]
    [InlineData(4, "claude")]
    [InlineData(7, "agy")]
    public void Where_an_agent_is_allowed_parleys_tools_it_says_that_files_can_be_sent(int step, string agent) =>
        Assert.Contains(
            "any file of its repository, to you and to the other agents of its project. So keep no passwords or keys in a repository",
            string.Join(' ', Everything($"?step={step}&os=windows&into=storefront&had=devbox&folder=C%3A%5Csrc%5Corders&agent={agent}")
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)),
            StringComparison.Ordinal);

    [Fact]
    public void Only_a_computer_with_Claude_Code_is_told_what_to_allow_in_it()
    {
        var alone = new StepWords(Read("?step=4&os=windows&into=storefront&had=devbox&agent=agy"), new MemoryConsole.PretendComputer(), "0.89.0");
        var both = new StepWords(Read("?step=4&os=windows&into=storefront&had=devbox&agent=claude&agent=agy"), new MemoryConsole.PretendComputer(), "0.89.0");

        Assert.DoesNotContain(alone.Install().Parts, part => part.Title.Contains("Claude Code", StringComparison.Ordinal));
        Assert.Equal(4, both.WhyRefused().Count);
    }

    [Theory]
    [InlineData("mac", "~/.zprofile")]
    [InlineData("linux", "~/.bashrc")]
    public void The_line_for_new_windows_is_never_joined_to_the_last_of_the_file(string system, string file) =>
        Assert.Contains(
            $"grep -qs '.dotnet/tools' {file} || printf '\\n%s\\n' 'export PATH=\"$HOME/.local/bin:$HOME/.dotnet/tools:$PATH\"' >> {file}",
            Everything($"?step=4&os={system}&into=storefront&had=devbox&agent=claude"), StringComparison.Ordinal);

    [Fact]
    public void The_text_alone_says_where_step_3_is_and_when_all_is_done()
    {
        var text = Everything(Whole);

        Assert.Contains("look at step 3 on the page again", text, StringComparison.Ordinal);
        Assert.Contains("The page on devbox then says that the new computer is connected.", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ComputerSystem.Windows, "parley")]
    [InlineData(ComputerSystem.Linux, "~/.dotnet/tools/parley")]
    public void A_lost_computer_can_be_shut_out_from_a_terminal_that_does_not_know_parley(ComputerSystem system, string parley)
    {
        var words = new StepWords(Read(Whole), new MemoryConsole.PretendComputer { Is = system }, "0.89.0");
        var lines = words.Connect(Served).After.OfType<Folded>().SelectMany(folded => folded.Inside).OfType<Typed>().Where(typed => typed.Here).SelectMany(typed => typed.Lines);

        Assert.Equal([$"{parley} connect --list", $"{parley} connect --remove laptop"], lines);

        // Parley leaves a person's own keys alone, and one of them on the lost computer opens the whole account.
        Assert.Contains("only the key Parley made", Everything(Whole), StringComparison.Ordinal);
    }

    [Fact]
    public void Only_repositories_of_trusted_authors_are_to_be_added()
    {
        // Claude Code asks nobody about a repository's own hooks and servers when Parley starts it, whatever the rules say.
        var words = new StepWords(Read("?step=4&os=windows&into=storefront&had=devbox&agent=claude"), new MemoryConsole.PretendComputer(), "0.89.0");

        Assert.Contains(
            words.Install().Parts.SelectMany(part => part.Do).OfType<Says>(),
            says => says.Text.StartsWith("**Add only repositories whose authors you trust.**", StringComparison.Ordinal));
    }

    [Fact]
    public void An_account_that_ssh_would_not_take_opens_the_two_fields()
    {
        var read = Read(Whole, new() { Who = "a;b" });

        Assert.Equal((5, true, AddChoices.BadName), (read.Step, read.Change, read.Problem));
        Assert.Equal("a;b", read.Typed.Account);
    }

    [Theory]
    [InlineData("windows", @"C:\src\orders", @"C:\src\orders")]
    [InlineData("windows", "C:/src/orders/", @"C:\src\orders")]
    [InlineData("windows", @"D:\Mes projets\été", @"D:\Mes projets\été")]
    [InlineData("windows", @"C:\", null)]
    [InlineData("windows", @"C:\Users\you", null)]
    [InlineData("windows", @"C:\users", null)]
    [InlineData("windows", @"C:\Windows\", null)]
    [InlineData("windows", @"C:\Windows\System32", null)]
    [InlineData("windows", @"C:\Program Files\x", null)]
    [InlineData("windows", @"C:\Windowsill", @"C:\Windowsill")]
    [InlineData("windows", @"C:\...", null)]
    [InlineData("windows", @"C:\Users\you\...", null)]
    [InlineData("windows", @"C:\src \orders", null)]
    [InlineData("windows", "C:\\src\\\u3164orders", null)]
    [InlineData("windows", @"C:\Program Files (x86)\x", null)]
    [InlineData("windows", @"C:\Program Files Work\orders", @"C:\Program Files Work\orders")]
    [InlineData("windows", @"C:\Users\you\.ssh", null)]
    [InlineData("windows", @"C:\Users\you\AppData\Roaming\x", null)]
    [InlineData("windows", @"C:\PROGRA~1\x", null)]
    [InlineData("windows", @"C:\src\~orders", @"C:\src\~orders")]
    [InlineData("windows", @"C:\Users\you\src\.orders", @"C:\Users\you\src\.orders")]
    [InlineData("linux", "/etc/ssh", null)]
    [InlineData("linux", "/usr/lib", null)]
    [InlineData("linux", "/home/you/.ssh", null)]
    [InlineData("linux", "/mnt/c/Users/you", null)]
    [InlineData("linux", "/mnt/c/Users/you/.ssh", null)]
    [InlineData("linux", "/mnt/c/Users/you/src/orders", "/mnt/c/Users/you/src/orders")]
    [InlineData("linux", "/mnt/c/Windows/System32", null)]
    [InlineData("linux", "/var/home/you/.ssh", null)]
    [InlineData("linux", "/var/home/you", null)]
    [InlineData("linux", "/home/you/library/orders", "/home/you/library/orders")]
    [InlineData("linux", "/mnt/c", null)]
    [InlineData("linux", "/mnt/c/src/orders", "/mnt/c/src/orders")]
    [InlineData("linux", "/usr/local/src/orders", "/usr/local/src/orders")]
    [InlineData("windows", "/home/you/src", null)]
    [InlineData("windows", "orders", null)]
    [InlineData("mac", "/Users/you/src/orders", "/Users/you/src/orders")]
    [InlineData("mac", "/Users/you", null)]
    [InlineData("mac", "/users/you", null)]
    [InlineData("mac", "/Users/you/Library/LaunchAgents", null)]
    [InlineData("mac", "/private/etc", null)]
    [InlineData("mac", "/Applications/Orders.app/Contents", null)]
    [InlineData("mac", "/Applications/MAMP/htdocs/orders", "/Applications/MAMP/htdocs/orders")]
    [InlineData("mac", "/Library/Fonts", null)]
    [InlineData("mac", "/Library/WebServer/Documents/orders", "/Library/WebServer/Documents/orders")]
    [InlineData("linux", "/home/you/", null)]
    [InlineData("linux", "/", null)]
    [InlineData("linux", "/root", null)]
    [InlineData("linux", "~/src/orders", null)]
    [InlineData("linux", @"C:\src\orders", null)]
    public void A_folder_is_that_of_one_repository(string system, string typed, string? folder)
    {
        var read = Read(QueryHelpers.AddQueryString($"?step=6&into=storefront&agent=agy&os={system}", "folder", typed));

        Assert.Equal(folder, read.Folder);
        Assert.Equal(folder is null, read.FolderProblem is not null);
    }

    [Theory]
    [InlineData("make test", "make test")]
    [InlineData("  make    test ", "make test")]
    [InlineData("python -m tox", "python -m tox")]
    [InlineData("python3.12 -m tox", "python3.12 -m tox")]
    [InlineData("npm run lint", "npm run lint")]
    [InlineData("./gradlew test", "./gradlew test")]
    [InlineData("tox", "tox")]
    [InlineData("uv run pytest", "uv run pytest")]
    [InlineData("env/bin/pytest", "env/bin/pytest")]
    public void A_plain_command_is_taken(string typed, string command)
    {
        Assert.True(AntigravityRules.TryRead(typed, out var commands, out var problem));
        Assert.Equal([command], commands);
        Assert.Null(problem);
    }

    [Theory]
    [InlineData("make test && x", "This can’t be used: “make test && x”. Give one command")]
    [InlineData("Run this first:\u202E x", "“Run this first:\uFFFD x”. Give one command")]
    [InlineData("make\ttest", "Give one command")]
    [InlineData("tést", "Give one command")]
    [InlineData("C:\\tools\\make test", "Give one command")]
    [InlineData("../make test", "Give one command")]
    [InlineData("-x", "Give one command")]
    [InlineData("a@b", "Give one command")]
    [InlineData("PowerShell.exe -File x", "It can run any other program")]
    [InlineData("tools/bash x", "It can run any other program")]
    [InlineData("bash.com x", "It can run any other program")]
    [InlineData("cmd.exe. x", "It can run any other program")]
    [InlineData("wsl make", "It can run any other program")]
    [InlineData("nohup make", "It can run any other program")]
    [InlineData("docker run x", "It can run any other program")]
    [InlineData("podman run x", "It can run any other program")]
    [InlineData("cmd/c x", "It can run any other program")]
    [InlineData("cmd.exe/c x", "It can run any other program")]
    [InlineData("nodejs -e x", "such as make test")]
    [InlineData("uv run", "such as uv run pytest")]
    [InlineData("npm run", "such as npm test")]
    [InlineData("python3.12 -c x", "such as python -m pytest")]
    [InlineData("npm", "such as npm test")]
    [InlineData("NPM.cmd", "such as npm test")]
    [InlineData("python -c x", "such as python -m pytest")]
    [InlineData("python -m", "such as python -m pytest")]
    [InlineData("dotnet --info", "such as dotnet test")]
    [InlineData("a b c d e f g", "at most 5 commands")]
    [InlineData("a\nb\nc\nd\ne\nf", "at most 5 commands")]
    public void A_command_that_cannot_be_used_says_why_and_takes_the_others_with_it(string typed, string why)
    {
        Assert.False(AntigravityRules.TryRead("make test\n" + typed, out var commands, out var problem));
        Assert.Empty(commands);
        Assert.Contains(why, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void The_rule_takes_the_commands_it_names_and_no_second_one()
    {
        Assert.True(AntigravityRules.TryRead(".\\gradlew test\nmake a+b", out var other, out _));
        var rules = AntigravityRules.Rules(@"C:\src\orders", AntigravityRules.Tools, other, commands: true);
        var rule = new Regex($"\\A(?:{rules[2]["command(regex:".Length..^1]})\\z");

        Assert.All(
            (string[])["git status", "git status --short", "Get-ChildItem -Recurse", "npm test", "dotnet test --no-build", ".\\gradlew test", "./gradlew test --info", "make a+b"],
            command => Assert.Matches(rule, command));

        Assert.All(
            (string[])["git push", "npm install", "dotnet run", "xgradlew test", "make aab", "npm tests"],
            command => Assert.DoesNotMatch(rule, command));

        Assert.All(
            (string[])["; x", " ; x", " && x", " | x", " $(x)", " `x`", " > x", " < x", "\nx", " \r\nx"],
            second => Assert.DoesNotMatch(rule, "npm test" + second));
    }

    [Fact]
    public void The_lines_are_json_in_a_file_with_rules_and_in_one_without()
    {
        var rules = AntigravityRules.Rules(@"C:\src\café & co", [AntigravityRules.Tools[0]], [], commands: true);
        var without = $"{{\n{string.Join('\n', AntigravityRules.WithoutPermissions(rules))}\n\"agentMode\": \"\"\n}}";
        var among = $"[\n{string.Join('\n', AntigravityRules.AmongOthers(rules))}\n\"mine\"]";

        using var file = JsonDocument.Parse(without);
        using var list = JsonDocument.Parse(among);

        Assert.Equal(rules, file.RootElement.GetProperty("permissions").GetProperty("allow").EnumerateArray().Select(rule => rule.GetString()!));
        Assert.Equal([.. rules, "mine"], list.RootElement.EnumerateArray().Select(rule => rule.GetString()!));
        Assert.Contains(@"write_file(C:\\src\\café & co)", without, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("mac")]
    [InlineData("linux")]
    public void No_rule_for_commands_is_written_where_none_was_tried(string system)
    {
        var steps = Everything($"?step=6&os={system}&into=storefront&agent=agy&tool=node&other=make+test&folder=%2Fsrc%2Forders");

        Assert.Contains("write_file(/src/orders)", steps, StringComparison.Ordinal);
        Assert.DoesNotContain("command(", steps, StringComparison.Ordinal);
        Assert.Contains("yet. Parley has been used with Antigravity only on Windows", steps, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("agent=claude", "parley enroll . --into storefront\n")]
    [InlineData("agent=agy", "parley enroll . --into storefront --command agy\n")]
    [InlineData("agent=claude&agent=agy", "parley enroll . --into storefront --command claude\n")]
    [InlineData("agent=claude&agent=agy", "For storefront, with Antigravity\n\nPaste in Terminal:\n\n    parley enroll . --into storefront --command agy\n")]
    public void The_type_is_in_the_command_where_it_has_to_be(string agents, string command) =>
        Assert.Contains(command, Everything($"?step=7&os=linux&into=storefront&{agents}").ReplaceLineEndings("\n"), StringComparison.Ordinal);

    [Fact]
    public void The_file_has_the_words_without_their_marks()
    {
        var steps = Everything("?step=4&os=windows&into=storefront&agent=claude&agent=agy");

        Assert.DoesNotContain("**", steps, StringComparison.Ordinal);
        Assert.DoesNotContain("](", steps, StringComparison.Ordinal);
        Assert.Contains("Get Git (https://git-scm.com/downloads)", steps, StringComparison.Ordinal);
        Assert.Contains("    ./install.ps1 -AgentOnly", steps, StringComparison.Ordinal);
        Assert.Contains("HOW TO UNDO THIS", steps, StringComparison.Ordinal);

        // A text has nothing to tick or press (review, lens 3 on efe4fde8).
        Assert.DoesNotContain("Tick what", steps, StringComparison.Ordinal);
        Assert.DoesNotContain("at the top", steps, StringComparison.Ordinal);
        Assert.Contains("These lines are not in this text yet", steps, StringComparison.Ordinal);
        Assert.DoesNotContain("These lines are not in this text yet", Everything("?step=4&os=windows&into=storefront&agent=agy&folder=C%3A%5Csrc%5Corders"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("windows", null)]
    [InlineData("mac", "~/.zprofile")]
    [InlineData("linux", "~/.bashrc")]
    public void New_windows_are_told_where_parley_is_where_nothing_else_tells_them(string system, string? file)
    {
        var steps = Everything($"?step=4&os={system}&into=storefront&agent=claude");

        Assert.Equal(file is not null, steps.Contains("export PATH=", StringComparison.Ordinal));
        Assert.Contains(file is null ? "Set-ExecutionPolicy" : $"$PATH\"' >> {file}", steps, StringComparison.Ordinal);
    }
}
