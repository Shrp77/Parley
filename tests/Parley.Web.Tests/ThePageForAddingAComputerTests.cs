using System.Net;
using Parley.Web.AddComputer;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>The page that takes the person through adding a computer (feature 083).</summary>
[Integration]
public sealed class ThePageForAddingAComputerTests
{
    private const string Chosen = "os=windows&into=storefront&had=devbox&had=buildbox&agent=claude&agent=agy";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Startable(Wire.RegistryRow row) => row.Presence = Wire.AgentPresence.Startable;

    [Fact]
    public async Task Computers_leads_to_it_also_when_there_is_no_computer_yet()
    {
        using var console = new MemoryConsole();
        Assert.Contains("href=\"/Computers/Add\"", await PageAsync(console, "/Computers"), StringComparison.Ordinal);

        console.Agents[MemoryConsole.Storefront] = console.Agents[MemoryConsole.Catalogue] = [];
        Assert.Contains("href=\"/Computers/Add\"", await PageAsync(console, "/Computers"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_first_step_keeps_which_computers_were_connected()
    {
        using var console = new MemoryConsole { Rows = { ["inventory@buildbox"] = Startable } };
        var page = await PageAsync(console, "/Computers/Add");

        Assert.Contains("What kind of computer is the new one?", page, StringComparison.Ordinal);
        Assert.Contains("name=\"had\" value=\"buildbox\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"had\" value=\"laptop\"", page, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public async Task Every_step_is_drawn_and_none_of_them_asks_for_a_password_or_shows_a_port(int step)
    {
        using var console = new MemoryConsole();
        var page = await PageAsync(console, $"/Computers/Add?step={step}&{Chosen}");
        var main = page[page.IndexOf("data-add-computer", StringComparison.Ordinal)..page.IndexOf("data-says-it", StringComparison.Ordinal)];

        Assert.Contains($", step {step} of 7: ", main, StringComparison.Ordinal);
        Assert.DoesNotContain("type=\"password\"", main, StringComparison.Ordinal);
        Assert.DoesNotContain("5411", main, StringComparison.Ordinal);
        Assert.DoesNotContain("method=\"post\"", main, StringComparison.Ordinal);
        Assert.DoesNotContain("**", main, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SshState.Off, "SSH is not on yet on devbox", "Start-Service sshd")]
    [InlineData(SshState.Unclear, "SSH could not be looked for", "Get-Service sshd")]
    [InlineData(SshState.On, "SSH is on already. Nothing to do here.", null)]
    public async Task The_third_step_says_whether_ssh_is_on(SshState state, string words, string? command)
    {
        using var console = new MemoryConsole { Computer = { Ssh = state } };
        var page = WebUtility.HtmlDecode(await PageAsync(console, $"/Computers/Add?step=3&{Chosen}"));

        Assert.Contains(words, page, StringComparison.Ordinal);
        Assert.Contains("What this opens.", page, StringComparison.Ordinal);
        Assert.Equal(command is null, !page.Contains("Add-WindowsCapability", StringComparison.Ordinal));

        if (command is not null)
        {
            Assert.Contains(command, Text(page), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_command_is_copied_as_one_text_with_its_line_breaks()
    {
        using var console = new MemoryConsole();
        var page = WebUtility.HtmlDecode(await PageAsync(console, $"/Computers/Add?step=4&{Chosen}"));

        Assert.Contains("git --version\ndotnet --version\nclaude --version\nagy --version</code>", Text(page, "</code>"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lines_for_the_settings_wait_for_the_folder_and_a_command_that_cannot_be_used_says_so()
    {
        using var console = new MemoryConsole();
        var without = WebUtility.HtmlDecode(await PageAsync(console, $"/Computers/Add?step=6&{Chosen}&other=make+%26%26+x"));

        Assert.Contains("The lines are not here yet.", without, StringComparison.Ordinal);
        Assert.Contains("role=\"alert\"", without, StringComparison.Ordinal);
        Assert.Contains(">make && x</textarea>", without, StringComparison.Ordinal);

        var with = WebUtility.HtmlDecode(await PageAsync(console, $"/Computers/Add?step=6&{Chosen}&folder=C%3A%5Csrc%5Corders&tool=go"));

        Assert.Contains("\"write_file(C:\\\\src\\\\orders)\"", with, StringComparison.Ordinal);
        Assert.Contains("(git status|Get-ChildItem|go (build|test))", with, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_last_step_waits_and_then_names_the_computer_that_came()
    {
        using var console = new MemoryConsole { Rows = { ["inventory@buildbox"] = Startable } };
        var address = $"/Computers/Add?step=7&{Chosen}";

        Assert.Contains("data-standing=\"waiting\"", await PageAsync(console, address), StringComparison.Ordinal);

        var late = await PageAsync(console, address + "&late=1");
        Assert.Contains("The new computer is not here yet", late, StringComparison.Ordinal);
        Assert.True(late.IndexOf("It is not connected to devbox", StringComparison.Ordinal) < late.IndexOf("Parley does not run there", StringComparison.Ordinal));

        // One that can no longer be asked is said while the page waits: its script swaps the part only when the standing changes.
        console.Down = MemoryConsole.Catalogue;
        Assert.Contains("data-standing=\"waiting;?catalogue\"", await PageAsync(console, address), StringComparison.Ordinal);
        console.Down = 0;

        console.Rows["inventory@laptop"] = Startable;
        var here = await PageAsync(console, address);

        Assert.Contains("<h2>laptop is connected</h2>", here, StringComparison.Ordinal);
        Assert.Contains("Its first agent, inventory, is in catalogue.", here, StringComparison.Ordinal);
        Assert.Contains("/Computers?name=laptop", here, StringComparison.Ordinal);
        Assert.DoesNotContain("buildbox is connected", here, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_that_may_have_been_there_before_is_asked_about_and_the_steps_stay(bool unread)
    {
        // A known computer that woke meanwhile was called the new one, and the command for the new one was gone (review, lens 1 on efe4fde8).
        using var console = new MemoryConsole { Down = unread ? MemoryConsole.Catalogue : 0 };
        var first = await PageAsync(console, "/Computers/Add");
        Assert.Equal(unread, first.Contains("catalogue could not be read", StringComparison.Ordinal));

        var began = string.Concat(System.Text.RegularExpressions.Regex.Matches(first, "name=\"(had|away|missed)\" value=\"([^\"]*)\"").Select(field => $"&{field.Groups[1]}={field.Groups[2]}"));
        console.Down = 0;
        console.Rows["inventory@buildbox"] = Startable;
        var address = $"/Computers/Add?step=7&os=windows&into=storefront&agent=claude{began}";
        var woke = await PageAsync(console, address);

        Assert.Contains("<b>buildbox is connected</b>You may have had this computer before.", woke, StringComparison.Ordinal);
        Assert.Contains("data-standing=\"waiting;buildbox\"", woke, StringComparison.Ordinal);
        Assert.Contains("Waiting for the new computer", woke, StringComparison.Ordinal);
        Assert.Contains("parley enroll . --into storefront", Text(woke), StringComparison.Ordinal);

        console.Agents[MemoryConsole.Storefront] = ["orders@devbox", "orders@tablet"];
        console.Rows["orders@tablet"] = Startable;
        var here = await PageAsync(console, address);
        Assert.Contains("<h2>tablet is connected</h2>", here, StringComparison.Ordinal);

        // It stays: it may be the new one after all, and nothing below is left to go on with (review, round 2 lens 1 on 023e8ca2).
        Assert.Contains("<b>buildbox is connected</b>You may have had this computer before. </span>", here, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Coming_back_after_adding_one_begins_with_the_next()
    {
        using var console = new MemoryConsole();

        var first = await PageAsync(console, $"/Computers/Add?step=1&{Chosen}&had=devbox&again=laptop");
        Assert.DoesNotContain("name=\"again\"", first, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"had\"", first, StringComparison.Ordinal);
        Assert.Contains("name=\"had\"", await PageAsync(console, $"/Computers/Add?step=1&{Chosen}&had=devbox"), StringComparison.Ordinal);

        // Also by the row of steps, which names no computer (review, round 3 lens 1 on f292d0ff).
        console.Rows["inventory@laptop"] = Startable;
        first = await PageAsync(console, $"/Computers/Add?step=1&{Chosen}&had=devbox&folder=C%3A%5Csrc%5Corders");
        Assert.DoesNotContain("name=\"had\"", first, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"folder\"", first, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Steps_whose_command_lacks_a_name_cannot_be_saved()
    {
        using var console = new MemoryConsole { Computer = { Who = "O'Brien" } };

        Assert.DoesNotContain("Save the steps", await PageAsync(console, $"/Computers/Add?step=4&{Chosen}"), StringComparison.Ordinal);
        Assert.Contains("<h1", await PageAsync(console, $"/Computers/Add?step=4&{Chosen}&as=file"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agent_that_was_refused_a_permission_or_is_held_by_its_setup_is_not_said_to_be_well()
    {
        using var console = new MemoryConsole();
        var address = $"/Computers/Add?step=7&{Chosen}";
        console.Rows["inventory@laptop"] = row => (row.Presence, row.TurnsReported, row.LastTurnPermissionDenials) = (Wire.AgentPresence.Startable, true, 2);

        var stopped = await PageAsync(console, address);
        Assert.Contains("laptop is connected, but inventory was refused something", stopped, StringComparison.Ordinal);

        // One that was refused a tool may have gone on and answered: nothing here tells the two apart (review, round 4 lens 1 on 306023dd).
        Assert.DoesNotContain("stopped without an answer", stopped, StringComparison.Ordinal);
        Assert.Contains("The file <code>parley-node.log</code> on laptop has the kind of tool it tried", stopped, StringComparison.Ordinal);
        Assert.Matches("<form method=\"post\" action=\"/Projects/ActMany\\?handler=Start\"><input type=\"hidden\" name=\"agent\" value=\"inventory@laptop\"", stopped);
        Assert.Contains("name=\"back\" value=\"/Computers/Add?step=7", stopped, StringComparison.Ordinal);

        // Its process stays for the next work: it had a green tick then, and a start did nothing (review, round 3 lens 3 on f292d0ff).
        console.Rows["inventory@laptop"] = row => (row.Presence, row.TurnsReported, row.LastTurnPermissionDenials) = (Wire.AgentPresence.Running, true, 2);
        var runs = WebUtility.HtmlDecode(await PageAsync(console, address));
        Assert.Contains("laptop is connected, but inventory was refused something", runs, StringComparison.Ordinal);
        Assert.Contains("/Projects/ActMany?act=restart&agent=inventory@laptop&within=catalogue", runs, StringComparison.Ordinal);
        Assert.Contains("If it did not answer, restart it then.", runs, StringComparison.Ordinal);
        Assert.DoesNotContain("Start inventory again", runs, StringComparison.Ordinal);
        Assert.Contains("Claude Code does not allow Parley’s tools", runs, StringComparison.Ordinal);

        // A restart would end what still runs behind it.
        console.Rows["inventory@laptop"] = row => (row.Presence, row.TurnsReported, row.LastTurnPermissionDenials, row.BackgroundTasks) = (Wire.AgentPresence.Running, true, 2, 1);
        Assert.Contains("<h2>laptop is connected</h2>", await PageAsync(console, address), StringComparison.Ordinal);

        console.Rows["inventory@laptop"] = row => (row.Presence, row.TurnsReported, row.SetupProblem) = (
            Wire.AgentPresence.Startable, true, new Wire.SetupProblem { Kind = Wire.SetupProblemKind.RunnerSettingsUnreadable, Path = "settings.json" });
        Assert.Contains("laptop is connected, but its agent has not started", await PageAsync(console, address), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_that_does_not_answer_is_said_and_the_page_is_drawn()
    {
        using var console = new MemoryConsole { Down = MemoryConsole.Catalogue };

        Assert.Contains("catalogue could not be read", await PageAsync(console, $"/Computers/Add?step=7&{Chosen}"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(3, "turn-on-ssh-on-devbox.txt", "Start-Service sshd", "parley connect")]
    [InlineData(5, "add-computer-to-devbox.txt", "parley connect you@devbox", "Start-Service sshd")]
    public async Task The_steps_can_be_saved_as_text(int step, string name, string holds, string lacks)
    {
        using var console = new MemoryConsole();
        using var client = console.CreateClient();
        using var response = await client.GetAsync(new Uri($"/Computers/Add?step={step}&{Chosen}&as=file", UriKind.Relative), Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(name, response.Content.Headers.ContentDisposition?.FileName);
        Assert.Contains(holds, text, StringComparison.Ordinal);
        Assert.DoesNotContain(lacks, text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("&account=you&host=DEVBOX", false)]
    [InlineData("&host=login.example.net", true)]
    [InlineData("&account=other", true)]
    public async Task An_address_that_the_page_was_given_is_not_said_to_be_this_computers(string given, bool warns)
    {
        // A link that somebody else wrote had the person type their password for this computer to another (review, lens 2 on efe4fde8).
        using var console = new MemoryConsole();

        foreach (var kind in new[] { string.Empty, "&as=file" })
        {
            var text = WebUtility.HtmlDecode(await PageAsync(console, $"/Computers/Add?step=5&{Chosen}{given}{kind}"));
            Assert.Equal(warns, text.Contains("Whoever has the computer it names gets the password you type.", StringComparison.Ordinal));
            Assert.Equal(!warns && kind.Length == 0, text.Contains("These two are filled in from devbox.", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(SshState.On)]
    [InlineData(SshState.Off)]
    public async Task The_way_back_from_turning_ssh_on_is_there(SshState state)
    {
        using var console = new MemoryConsole { Computer = { Ssh = state } };

        Assert.Contains("Stop-Service sshd", Text(await PageAsync(console, $"/Computers/Add?step=3&{Chosen}")), StringComparison.Ordinal);
    }

    /// <summary>What a script reads as the text of a page.</summary>
    private static string Text(string page, string keep = "\0") =>
        System.Text.RegularExpressions.Regex.Replace(page, $"<(?!{System.Text.RegularExpressions.Regex.Escape(keep.TrimStart('<'))})[^>]*>", string.Empty);

    private static async Task<string> PageAsync(MemoryConsole console, string path)
    {
        using var client = console.CreateClient();

        return (await client.GetStringAsync(new Uri(path, UriKind.Relative), Ct)).Replace("&#x2019;", "’", StringComparison.Ordinal).ReplaceLineEndings("\n");
    }
}
