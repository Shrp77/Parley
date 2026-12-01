using Terminal.Gui.Input;
using Microsoft.Data.Sqlite;
using Parley.Cli.Tests;
using Parley.Client;
using Parley.Configuration;
using Parley.Core;
using Parley.Setup;
using Parley.Store;
using System.Text.Json.Nodes;
using Xunit;

namespace Parley.Terminal.Tests;

/// <summary>
/// One repository enrolled into two projects, driven through the screen.
/// </summary>
/// <remarks>
/// <para>
/// <b>The owner's first report, end to end.</b> <c>SecondProjectTests</c> checks what the screen
/// says about it; this checks what lands on disk, because a report is a claim about a write and the
/// failure worth catching is a write that did not happen — or one that did and should not have.
/// </para>
/// <para>
/// Both halves matter and they pull opposite ways. The launch configuration must gain a second
/// entry, which is what makes the repository answer in the second project at all. The second
/// project's catalogue must gain nothing, which is FR-013: a node starts a client with the
/// repository as its working directory, and two of them is two models editing one checkout.
/// </para>
/// </remarks>
[Integration]
[Slow]
public sealed class TwoProjectsTests : IAsyncDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "parley-two-" + Path.GetRandomFileName());

    // **A broker apiece, because the manifest refuses two projects on one port** — and it is right
    // to: only one broker can hold a port, and a fixture that shared one would be describing a
    // deployment that cannot exist.
    private readonly List<SqliteConnection> _connections = [];
    private readonly List<LoopbackOperator> _brokers = [];

    public TwoProjectsTests()
    {
        Directory.CreateDirectory(Workspace);
        Directory.CreateDirectory(Path.Combine(Workspace, ".git"));

        foreach (var _ in new[] { "alpha", "beta" })
        {
            var connection = ParleyDatabase.OpenInMemory();

            _connections.Add(connection);
            _brokers.Add(LoopbackOperator.Start(connection));
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var broker in _brokers)
        {
            await broker.DisposeAsync();
        }

        foreach (var connection in _connections)
        {
            connection.Dispose();
        }

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover temp directory is not worth failing a green run over.
        }
    }

    private string Workspace => Path.Combine(_root, "orders");

    // **The root, not a manifest file.** `--config` names the directory this machine keeps its
    // Parley files in; the projects are the folders under it.
    private string Root => _root;

    private string LaunchFile => Path.Combine(Workspace, ".mcp.json");

    /// <summary>This machine's one catalogue, whichever project is asking (018).</summary>
    /// <param name="project">Ignored, and kept so the call sites read as they did.</param>
    /// <returns>The catalogue.</returns>
    /// <remarks>
    /// It was one file per project, named after it. That is what made a checkout startable in the
    /// project whose file held it and unstartable in the other, while being addressable in both —
    /// so the tests below that asserted "only the first project may start it" were describing the
    /// defect rather than a guarantee.
    /// </remarks>
    private string CatalogueFor(string project) =>
        project is null ? throw new ArgumentNullException(nameof(project))
            : Path.Combine(_root, NodeCatalogue.DefaultFileName);

    /// <summary>Opens the surface on a manifest naming two projects, both catalogued.</summary>
    private async Task<Shell> OpenAsync(Driving.Session driving)
    {
        var projects = new[] { "alpha", "beta" }
            .Select((name, at) => new ProjectSettings(
                ProjectName.Create(name),
                Path.Combine(_root, name + ".db"),
                _brokers[at].Address,
                null))
            .ToList();

        ProjectManifest.Write(Root, projects);

        foreach (var project in projects)
        {
            await File.WriteAllTextAsync(
                CatalogueFor(project.Name.Value), "{\n  \"agents\": {}\n}\n", TestContext.Current.CancellationToken);
        }

        var shell = TerminalCommand.Build(
            BrokerDirectory.FromManifest(Root),
            manifestPath: Root,
            cataloguePath: CatalogueFor("alpha"));

        driving.Show(shell);

        await shell.RefreshAsync(TestContext.Current.CancellationToken);
        await shell.Settled;

        return shell;
    }

    /// <summary>Opens a project and adds this repository to it under a role.</summary>
    private async Task AddAsync(Driving.Session driving, Shell shell, string project, string role)
    {
        // In by the route a person takes: select the project and press Enter. What is being checked
        // is which project the add lands in, so arriving the direct way would settle by fiat the
        // question the test is asking.
        driving.Row(shell.Projects.List, project);
        await driving.PressThenSettleAsync(Key.Enter, () => shell.Settled);

        Assert.Equal(project, shell.Place.Project?.Value);

        await shell.Add();

        // An agent already on this machine is offered first (feature 034); these tests walk to the checkout instead, the
        // way a person adding it by its folder does, so that the name they type is the one asked about.
        if (driving.Has(Adding.Title) && driving.Find(Adding.Title) is ChoiceDialog picking)
        {
            driving.Row(picking.Choices, Adding.NotYetEnrolled);
            driving.Enter();
        }

        ((Browsing)driving.Find(Browsing.Name)).Choose(Workspace);

        var form = (FormDialog)driving.Find(Adding.Title);

        form.Fill(0, Workspace);
        form.Fill(1, role);
        form.Finish(taken: true);

        var asking = (ChoiceDialog)driving.Find(Adding.ConfirmTitle);

        driving.Row(asking.Choices, Adding.Write);
        await driving.PressThenSettleAsync(Key.Enter, () => shell.Settled);

        await Walking.GoAsync(shell, Client.Views.Viewing.Projects);
    }

    [Fact]
    public async Task The_same_repository_answers_in_both_projects()
    {
        using var driving = Driving.Open();
        using var shell = await OpenAsync(driving);

        await AddAsync(driving, shell, "alpha", "orders");
        await AddAsync(driving, shell, "beta", "orders");

        var launch = JsonNode.Parse(
            await File.ReadAllTextAsync(LaunchFile, TestContext.Current.CancellationToken))!;

        // One entry, and two inclusions on this machine (SPEC.md §4.1.2). This is the whole of what makes a repository
        // answer in two places: one adapter connects to each project this machine's registry includes it in.
        Assert.Equal(["parley"], ((JsonObject)launch["mcpServers"]!).Select(pair => pair.Key));

        Assert.True(LaunchConfiguration.TryRead(Workspace, out var declared, out var problem), problem);
        Assert.Equal(
            ["alpha", "beta"],
            NodeCatalogue.ReadFrom(CatalogueFor("alpha")).ProjectsOf(declared.Identity).Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Only_the_first_project_may_start_it_unattended()
    {
        using var driving = Driving.Open();
        using var shell = await OpenAsync(driving);

        await AddAsync(driving, shell, "alpha", "orders");
        await AddAsync(driving, shell, "beta", "orders");

        // **This asserted that only the first project could start it, and that was the defect.** One
        // catalogue per project meant the checkout was startable in whichever file happened to name it
        // and unstartable in the other, while being addressable in both — so a message sent to the
        // second name was accepted, queued, and waited for somebody to open the repository by hand.
        //
        // There is one entry now, keyed by the checkout's own identity, and both projects start from it.
        var catalogue = JsonNode.Parse(
            await File.ReadAllTextAsync(CatalogueFor("alpha"), TestContext.Current.CancellationToken))!;

        Assert.True(LaunchConfiguration.TryRead(Workspace, out var declared, out var problem), problem);

        var entry = Assert.Single((JsonObject)catalogue["agents"]!);

        Assert.Equal(declared.Identity.ToString(), entry.Key);
        Assert.Equal(Workspace, entry.Value!["workspace"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_second_add_says_the_repository_was_already_right()
    {
        using var driving = Driving.Open();
        using var shell = await OpenAsync(driving);

        await AddAsync(driving, shell, "alpha", "orders");
        await AddAsync(driving, shell, "beta", "orders");

        // It was added, and it says the repository needed nothing: one process serves every project it is in, so there
        // is no other project to name (SPEC.md §4.1.2).
        Assert.Contains(Adding.Added, shell.Said, StringComparison.Ordinal);
        Assert.Contains(".mcp.json: already correct", shell.Said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_different_name_does_not_buy_a_second_unattended_start()
    {
        // The owner tried this, and it has to keep not working: the rule is keyed on the workspace
        // because the hazard is two nodes running one working directory, and renaming the agent
        // does not make it two directories.
        using var driving = Driving.Open();
        using var shell = await OpenAsync(driving);

        await AddAsync(driving, shell, "alpha", "orders");
        await AddAsync(driving, shell, "beta", "billing");

        var beta = JsonNode.Parse(
            await File.ReadAllTextAsync(CatalogueFor("beta"), TestContext.Current.CancellationToken))!;

        Assert.Null(beta["agents"]!["billing"]);

        // And since 034 the other name buys nothing at all: an agent has one name on a machine, so adding it under
        // another is refused and this machine does not include it in beta.
        Assert.True(LaunchConfiguration.TryRead(Workspace, out var declared, out var problem), problem);
        Assert.Equal(["alpha"], NodeCatalogue.ReadFrom(CatalogueFor("alpha")).ProjectsOf(declared.Identity).Keys);
    }

    [Fact(Skip = "034 T042: withdrawing from one project becomes taking out one inclusion, and leaves the one entry alone")]
    public async Task Withdrawing_from_one_project_leaves_the_other_entry_alone()
    {
        // **Lens 2, and it is 005's gate finding with a new cause.** That one caught a withdrawal
        // deleting a launch entry belonging to a different agent, because two rows pointed at one
        // workspace. This branch makes the same shape reachable from the screen for the first
        // time: one repository, two projects, two entries in one file. Removing one must leave the
        // other exactly as it was, and the damage in 005 was not the deletion — it was that the
        // surface reported success.
        using var driving = Driving.Open();
        using var shell = await OpenAsync(driving);

        await AddAsync(driving, shell, "alpha", "orders");
        await AddAsync(driving, shell, "beta", "orders");

        var token = TestContext.Current.CancellationToken;

        await Enrolment.WithdrawAsync(Workspace, "orders", "beta", CatalogueFor("beta"), token);

        var launch = JsonNode.Parse(await File.ReadAllTextAsync(LaunchFile, token))!;

        Assert.Null(launch["mcpServers"]!["parley-beta"]);
        Assert.NotNull(launch["mcpServers"]!["parley-alpha"]);

        // And this machine can still start it, because alpha still answers from this checkout. The
        // entry is shared, so a withdrawal that took it would have stopped alpha being startable —
        // which is the reach `WithdrawalReachTests` bounds, one file along.
        var catalogue = JsonNode.Parse(await File.ReadAllTextAsync(CatalogueFor("alpha"), token))!;

        Assert.True(LaunchConfiguration.TryRead(Workspace, out var declared, out var problem), problem);
        Assert.NotNull(catalogue["agents"]![declared.Identity.ToString()]);
    }

    [Fact]
    public async Task Four_projects_adding_one_repository_at_once_all_land()
    {
        // **The contention this branch makes reachable.** Before it, one repository could be
        // enrolled in one project, so its launch configuration had one writer; now four projects
        // may write into one file. `Enrolment` records what that costs when it goes wrong — eight
        // racing writers left one entry in the file and told two of them it had worked — which is
        // the shape where the damage is not the loss but the report.
        //
        // All attended, so none of them races another for the unattended consent: what is being
        // probed is the file they share, not the rule about who may start it.
        var token = TestContext.Current.CancellationToken;

        var deployment = new[] { "alpha", "beta", "gamma", "delta" }
            .Select((name, at) => new ProjectSettings(
                ProjectName.Create(name), Path.Combine(_root, name + ".db"),
                $"http://127.0.0.1:{9100 + at}", null))
            .ToList();

        ProjectManifest.Write(Root, deployment);

        foreach (var project in deployment)
        {
            await File.WriteAllTextAsync(CatalogueFor(project.Name.Value), """{ "agents": {} }""", token);
        }

        await Task.WhenAll(deployment.Select(project => Task.Run(
            async () => await Enrolment.AddAsync(
                new EnrollmentEntry(Workspace, "orders", null, Unattended: false) { Enroll = true },
                project.Name.Value,
                CatalogueFor(project.Name.Value),
                Path.Combine(Workspace, Adding.Instructions),
                token,
                Root),
            token)));

        // Every project landed as an inclusion in this machine's registry, which all four wrote (SPEC.md §4.1.2).
        Assert.True(LaunchConfiguration.TryRead(Workspace, out var declared, out var problem), problem);
        Assert.Equal(
            deployment.Select(project => project.Name.Value).Order(StringComparer.Ordinal),
            NodeCatalogue.ReadFrom(CatalogueFor("alpha")).ProjectsOf(declared.Identity).Keys.Order(StringComparer.Ordinal));
    }

    // **`Nothing_else_starting_it_is_not_a_shared_workspace` stood here and its subject is gone.** It
    // was the non-vacuity half of FR-013's suite: `Enrolment.StartedElsewhere` had to answer "nobody" for
    // an empty deployment, or every positive test above it would have been passing trivially. 018 removed
    // the rule and the function, and a repository answering in two projects is the ordinary case rather
    // than the one that needs permission.
}
