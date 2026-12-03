using System.Text.RegularExpressions;
using Parley.Cli.Tests;
using Parley.Configuration;
using Parley.Core;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>
/// That the console writes an accepted line into this machine's Agents registry, as the agent's inclusion in the project
/// it has open, and into no repository file (SPEC.md §4.1.2; feature 034, T037 and T038).
/// </summary>
/// <remarks>
/// <para>
/// <b>020's quickstart walk found the first of these, and nothing in the suite could have.</b> The console asked for the
/// wrong launch entry, and every other test here runs against a broker that does not answer, which is deliberate and
/// right for what those tests check: each asserts a guard applied before anything is sent. The write is downstream of a
/// registry read, so no test that refuses to let the registry answer can reach it. <see cref="OwnershipConsole"/> exists
/// for this one gap.
/// </para>
/// <para>
/// <b>A window onto a broker is no project's name.</b> A machine with no project of its own shows a broker reached by
/// address as <see cref="ProjectManifest.WindowName"/>; the agent's inclusion is under the project's real name, which that
/// broker's own registry says through the person's seat. Both survived mutation in PR #103's fifth round, which is why
/// the window case is held here through the page itself.
/// </para>
/// </remarks>
[Integration]
public sealed class TheConsoleWritesForItsProjectTests
{
    private static string Agent() => $"orders@{MachineName.Current}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A checkout holding only its identity, as every enrolment leaves it.</summary>
    private static (string Folder, AgentIdentity Identity) Repository()
    {
        var at = Path.Combine(Path.GetTempPath(), "parley-console-owns-" + Guid.NewGuid().ToString("N")[..8]);
        var identity = AgentIdentity.Mint();

        _ = Directory.CreateDirectory(at);
        File.WriteAllText(
            Path.Combine(at, ".mcp.json"),
            $$"""{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "parleyAgentId": "{{identity}}" }""");

        return (at, identity);
    }

    [Fact]
    public async Task A_line_accepted_on_the_page_is_written_into_this_machines_inclusion_and_no_repository_file()
    {
        var (workspace, identity) = Repository();
        var file = await File.ReadAllBytesAsync(Path.Combine(workspace, ".mcp.json"), Ct);

        try
        {
            using var console = new OwnershipConsole();
            console.Broker.Agent = Agent();
            console.Broker.Workspace = workspace;
            MachineRegistry.Enrol(console.Registry, identity, "orders", workspace, (OwnershipConsole.Project, null), ("beta", "Payroll."));

            using var client = console.CreateClient();

            var body = await AcceptAsync(client, OwnershipConsole.Project, "The ordering service and its refunds, not the ledger.");

            Assert.DoesNotContain("Not recorded", body, StringComparison.Ordinal);
            Assert.Equal(
                "The ordering service and its refunds, not the ledger.",
                MachineRegistry.OwnsIn(console.Registry, identity, OwnershipConsole.Project));
            Assert.Equal("Payroll.", MachineRegistry.OwnsIn(console.Registry, identity, "beta"));
            Assert.Equal(file, await File.ReadAllBytesAsync(Path.Combine(workspace, ".mcp.json"), Ct));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task A_window_onto_a_broker_writes_under_the_projects_real_name()
    {
        // The broker's registry holds human-user@alpha, so the window's write lands in alpha's inclusion. Must fail
        // against writing under the window's name, which no inclusion holds, and against guessing a project.
        var (workspace, identity) = Repository();

        try
        {
            using var console = new OwnershipConsole(ProjectManifest.WindowName);
            console.Broker.Agent = Agent();
            console.Broker.Seat = PersonSeat.Role + "@" + OwnershipConsole.Project;
            MachineRegistry.Enrol(console.Registry, identity, "orders", workspace, (OwnershipConsole.Project, null), ("beta", null));

            using var client = console.CreateClient();

            var body = await AcceptAsync(client, ProjectManifest.WindowName, "Orders only.");

            Assert.DoesNotContain("Not recorded", body, StringComparison.Ordinal);
            Assert.Equal("Orders only.", MachineRegistry.OwnsIn(console.Registry, identity, OwnershipConsole.Project));
            Assert.Null(MachineRegistry.OwnsIn(console.Registry, identity, "beta"));
            Assert.False(MachineRegistry.Includes(console.Registry, identity, ProjectManifest.WindowName));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task A_window_whose_broker_has_no_seat_writes_nothing()
    {
        var (workspace, identity) = Repository();

        try
        {
            using var console = new OwnershipConsole(ProjectManifest.WindowName);
            console.Broker.Agent = Agent();
            MachineRegistry.Enrol(console.Registry, identity, "orders", workspace, (OwnershipConsole.Project, null));

            var before = await File.ReadAllBytesAsync(console.Registry, Ct);

            using var client = console.CreateClient();

            var body = await AcceptAsync(client, ProjectManifest.WindowName, "Orders only.");

            Assert.Contains("Not recorded", body, StringComparison.Ordinal);
            Assert.Empty(console.Broker.Recorded);
            Assert.Equal(before, await File.ReadAllBytesAsync(console.Registry, Ct));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task A_line_overwritten_while_it_is_recorded_is_written_again_once_recorded()
    {
        // The serve pass can write the agent's own words over the registry between this page's write and its record,
        // and accept them; the person's record then wins in the store, so the registry must be put right too, or the
        // agent's next attach carries the words the person overruled (review, lens 1 run 79).
        var (workspace, identity) = Repository();

        try
        {
            using var console = new OwnershipConsole();
            console.Broker.Agent = Agent();
            MachineRegistry.Enrol(console.Registry, identity, "orders", workspace, (OwnershipConsole.Project, null));
            console.Broker.DuringRecord = () => Assert.Null(Parley.Setup.OwnershipLine.WriteAsync(
                console.Registry, OwnershipConsole.Project, AgentName.Create(Agent()), default, null, "Orders, and tax.").GetAwaiter().GetResult());

            using var client = console.CreateClient();

            var body = await AcceptAsync(client, OwnershipConsole.Project, "Orders only.");

            Assert.DoesNotContain("Not recorded", body, StringComparison.Ordinal);
            Assert.Equal("Orders only.", MachineRegistry.OwnsIn(console.Registry, identity, OwnershipConsole.Project));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task The_registry_is_written_before_the_record_and_the_record_says_it_was_composed()
    {
        // What a person types on this page is their own line, so it is recorded as theirs, with no conversation and no
        // proposed length, because there was no proposal (0.29.0's lens 2).
        var (workspace, identity) = Repository();

        try
        {
            using var console = new OwnershipConsole();
            console.Broker.Agent = Agent();
            MachineRegistry.Enrol(console.Registry, identity, "orders", workspace, (OwnershipConsole.Project, null));

            using var client = console.CreateClient();

            var body = await AcceptAsync(client, OwnershipConsole.Project, "Invoicing.");

            var recorded = Assert.Single(console.Broker.Recorded);

            Assert.Equal("Invoicing.", recorded.Statement);
            Assert.Equal(Parley.Transport.OwnershipSource.Composed, recorded.Source);
            Assert.Equal(0, recorded.ProposedLength);
            Assert.Empty(recorded.ConversationId);

            // Pending, and the page says when peers read it: within a minute, with nothing restarted.
            Assert.Contains("within a minute", body, StringComparison.Ordinal);
            Assert.DoesNotContain("because the line comes from its launch configuration", body, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task An_agent_not_in_the_project_on_this_machine_is_not_applied_and_nothing_is_written()
    {
        // FR-018: no inclusion, no line, and no inclusion made; a late acceptance must not undo a withdrawal.
        var (workspace, identity) = Repository();

        try
        {
            using var console = new OwnershipConsole();
            console.Broker.Agent = Agent();
            MachineRegistry.Enrol(console.Registry, identity, "orders", workspace, ("beta", null));

            var before = await File.ReadAllBytesAsync(console.Registry, Ct);

            using var client = console.CreateClient();

            var body = await AcceptAsync(client, OwnershipConsole.Project, "Everything.");

            Assert.Contains("Not recorded", body, StringComparison.Ordinal);
            Assert.Contains("not applied", body, StringComparison.Ordinal);
            Assert.Empty(console.Broker.Recorded);
            Assert.Equal(before, await File.ReadAllBytesAsync(console.Registry, Ct));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task An_agent_on_another_machine_is_refused_and_its_line_stays_pending()
    {
        // Plan decision 7: its line is in that machine's registry, which this console cannot write.
        var (workspace, identity) = Repository();

        try
        {
            using var console = new OwnershipConsole();
            console.Broker.Agent = "orders@server-b";
            MachineRegistry.Enrol(console.Registry, identity, "orders", workspace, (OwnershipConsole.Project, null));

            var before = await File.ReadAllBytesAsync(console.Registry, Ct);

            using var client = console.CreateClient();

            var body = await AcceptAsync(client, OwnershipConsole.Project, "Everything.", "orders@server-b");

            Assert.Contains("Not recorded", body, StringComparison.Ordinal);
            Assert.Contains("stays pending", body, StringComparison.Ordinal);
            Assert.Empty(console.Broker.Recorded);
            Assert.Equal(before, await File.ReadAllBytesAsync(console.Registry, Ct));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task A_line_for_an_agent_whose_name_was_swapped_here_lands_on_its_own_checkout()
    {
        // Review, round 20: orders and billing swap names here before either attaches again, so the broker's row for
        // orders is still the first checkout. Found by name, the person's line went into the other checkout's inclusion.
        var (first, firstIdentity) = Repository();
        var (second, secondIdentity) = Repository();

        try
        {
            using var console = new OwnershipConsole();
            console.Broker.Agent = Agent();
            console.Broker.Workspace = first;
            console.Broker.Identity = firstIdentity.ToString();
            MachineRegistry.Enrol(console.Registry, firstIdentity, "billing", first, (OwnershipConsole.Project, null));
            MachineRegistry.Enrol(console.Registry, secondIdentity, "orders", second, (OwnershipConsole.Project, null));

            using var client = console.CreateClient();

            var body = await AcceptAsync(client, OwnershipConsole.Project, "Orders only.");

            Assert.DoesNotContain("Not recorded", body, StringComparison.Ordinal);
            Assert.Equal("Orders only.", MachineRegistry.OwnsIn(console.Registry, firstIdentity, OwnershipConsole.Project));
            Assert.Null(MachineRegistry.OwnsIn(console.Registry, secondIdentity, OwnershipConsole.Project));
        }
        finally
        {
            Directory.Delete(first, recursive: true);
            Directory.Delete(second, recursive: true);
        }
    }

    [Fact]
    public async Task A_line_for_an_agent_whose_name_another_checkout_now_holds_is_refused_and_nothing_is_written()
    {
        // The row's checkout is not in this registry any more, and another took its name: that one is a different agent.
        var (first, firstIdentity) = Repository();
        var (second, secondIdentity) = Repository();

        try
        {
            using var console = new OwnershipConsole();
            console.Broker.Agent = Agent();
            console.Broker.Workspace = first;
            console.Broker.Identity = firstIdentity.ToString();
            MachineRegistry.Enrol(console.Registry, secondIdentity, "orders", second, (OwnershipConsole.Project, null));

            var before = await File.ReadAllBytesAsync(console.Registry, Ct);

            using var client = console.CreateClient();

            var body = await AcceptAsync(client, OwnershipConsole.Project, "Orders only.");

            Assert.Contains("Not recorded", body, StringComparison.Ordinal);
            Assert.Contains("is a different agent from the one this machine now calls 'orders'", body, StringComparison.Ordinal);
            Assert.Empty(console.Broker.Recorded);
            Assert.Equal(before, await File.ReadAllBytesAsync(console.Registry, Ct));
        }
        finally
        {
            Directory.Delete(first, recursive: true);
            Directory.Delete(second, recursive: true);
        }
    }

    /// <summary>Accepts a line on the Act page as a person would, and returns what the page said.</summary>
    private static async Task<string> AcceptAsync(HttpClient client, string project, string line, string? agent = null)
    {
        using var response = await PostAsync(
            client,
            $"/Projects/Act?project={project}&action=ownership&subject={agent ?? Agent()}",
            new() { ["Text"] = line });

        return System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<HttpResponseMessage> PostAsync(
        HttpClient client, string path, Dictionary<string, string> fields)
    {
        var token = TestContext.Current.CancellationToken;

        using var page = await client.GetAsync(new Uri(path, UriKind.Relative), token);

        var html = await page.Content.ReadAsStringAsync(token);

        var value = Regex.Match(
            html,
            """name="__RequestVerificationToken"[^>]*value="([^"]+)""",
            RegexOptions.None,
            TimeSpan.FromSeconds(2)).Groups[1].Value;

        Assert.NotEmpty(value);

        fields["__RequestVerificationToken"] = value;

        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent(fields),
        };

        if (page.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            request.Headers.Add(
                "Cookie", string.Join("; ", cookies.Select(one => one.Split(';')[0])));
        }

        return await client.SendAsync(request, token);
    }
}
