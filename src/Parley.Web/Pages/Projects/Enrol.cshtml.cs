using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Client;
using Parley.Configuration;
using Parley.Core;
using Parley.Setup;

namespace Parley.Web.Pages.Projects;

/// <summary>
/// Making repositories on this machine agents of a project: one repository named here, or the repositories in a folder.
/// </summary>
/// <remarks>
/// <para>
/// <b>The same act the terminal does, through the same code.</b> What is written is the repository's launch
/// configuration, its instructions file and a line in the machine's catalogue, all by <see cref="EnrollCommand"/>, which
/// the terminal and <c>parley enroll</c> also run. The console writes no registration, and cannot: an agent registers
/// itself when it is started under the identity its launch configuration fixes (SPEC.md §12.3), so the console asks
/// for a start and then looks.
/// </para>
/// <para>
/// <b>Nothing is written until the person has seen what would be.</b> A GET only describes. The files are written by
/// the POST it leads to, which says how many repositories and what that costs before it is pressed.
/// </para>
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
/// <param name="runs">Enrolments in progress, so the page can say what each is doing.</param>
public sealed class EnrolModel(BrokerDirectory directory, EnrolmentRuns runs) : PageModel
{
    /// <summary>The project the agents join.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Project { get; set; }

    /// <summary>A single repository's directory on this machine.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Workspace { get; set; }

    /// <summary>The role peers will address a single repository by.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Role { get; set; }

    /// <summary>A folder whose repositories are offered, when that is what is being done.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Folder { get; set; }

    /// <summary>The identity of an agent already on this machine, when one is being picked from its registry.</summary>
    /// <remarks>
    /// Only the identity travels: the agent's name and folder are read from this machine's registry on the GET that
    /// describes and again on the POST that writes, never taken from the browser.
    /// </remarks>
    [BindProperty(SupportsGet = true)]
    public string? Agent { get; set; }

    /// <summary>The agent picked from this machine's registry, once found.</summary>
    public RegisteredAgent? Picked { get; private set; }

    /// <summary>Whether an agent already on this machine, rather than a repository or a folder, is the subject.</summary>
    public bool AgentMode => !string.IsNullOrWhiteSpace(Agent);

    /// <summary>The repositories ticked in a folder's list.</summary>
    [BindProperty, FromForm]
    public List<string> Chosen { get; set; } = [];

    /// <summary>The project, once found.</summary>
    public ProjectSettings? Found { get; private set; }

    /// <summary>Whether a folder, rather than one repository, is the subject.</summary>
    public bool FolderMode => !string.IsNullOrWhiteSpace(Folder);

    /// <summary>Why the request cannot go ahead, in words.</summary>
    public IReadOnlyList<string> Problems { get; private set; } = [];

    /// <summary>The repositories a folder holds.</summary>
    public IReadOnlyList<EnrollmentEntry> Entries { get; private set; } = [];

    /// <summary>The file this machine starts its agents from, or empty when this console follows no deployment root.</summary>
    public string Catalogue { get; private set; } = string.Empty;

    /// <summary>The registry as the page names it: its path, or why this console has none.</summary>
    public string CatalogueShown => Catalogue.Length > 0 ? Catalogue : WebCatalogue.NoRoot;

    /// <summary>What came of enrolling, once it has been done.</summary>
    public IReadOnlyList<string> Said { get; private set; } = [];

    /// <summary>The enrolment under way, which the page asks about until it is over.</summary>
    public string? RunId { get; private set; }

    /// <summary>The repositories being enrolled, so the page can list them before any has said anything.</summary>
    public IReadOnlyList<string> Working { get; private set; } = [];

    /// <summary>Whether enrolling was attempted on this request.</summary>
    public bool Attempted { get; private set; }

    /// <summary>Which of the agents enrolled had registered by the time the page was drawn.</summary>
    public EnrolmentOutcome? Outcome { get; private set; }

    /// <summary>Describes what would be written, without writing it.</summary>
    /// <returns>The page, or a redirect when the project is not one this machine knows.</returns>
    public IActionResult OnGet()
    {
        if (!Prepare())
        {
            return RedirectToPage("/Index", new { tab = "agents" });
        }

        if (AgentMode)
        {
            Problems = PickedProblems();

            return Page();
        }

        if (OffThisMachine() || BeyondTheLimit())
        {
            return Page();
        }

        if (FolderMode)
        {
            // Every lookup here opens each part as itself (LocalOpen): this page is a GET a link in an agent's message can
            // reach while that agent flips its folder to a link to a share (review, lens 2 round 15).
            var there = Here(Folder!.Trim());

            Entries = there ? WithinTheLimit(EnrollCommand.Find(Folder.Trim(), Catalogue.Length > 0 ? Catalogue : null)) : [];

            if (!there)
            {
                Problems = [$"There is no directory at {Folder.Trim()}."];
            }
            else if (Entries.Count == 0)
            {
                Problems = [$"No git repositories directly under {Folder.Trim()}."];
            }
        }
        else
        {
            Problems = SingleProblems();
        }

        return Page();
    }

    /// <summary>Writes the files, starts each agent once and says what became of it.</summary>
    /// <returns>The page, saying what happened.</returns>
    /// <remarks>
    /// Slow on purpose to report: each agent is started and waited for in turn, up to a time limit, because a node
    /// reporting that it launched something says nothing about whether the agent attached and registered.
    /// </remarks>
    public IActionResult OnPostApply()
    {
        if (!Prepare())
        {
            return RedirectToPage("/Index", new { tab = "agents" });
        }

        List<EnrollmentEntry> wanted;

        if (AgentMode)
        {
            // Read from the registry again, at the moment of writing: the entry may have changed since the page was drawn.
            Problems = PickedProblems();

            if (Problems.Count > 0)
            {
                return Page();
            }

            wanted = [Picked!.Row!];
        }
        else if (OffThisMachine() || BeyondTheLimit())
        {
            return Page();
        }
        else if (FolderMode)
        {
            var ticked = Chosen.Select(Normal).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // Found again rather than carried from the form: what a repository is called and what it owns come from
            // the folder, never from the browser.
            wanted =
            [
                .. (Here(Folder!.Trim()) ? WithinTheLimit(EnrollCommand.Find(Folder.Trim(), Catalogue.Length > 0 ? Catalogue : null)) : [])
                    .Where(entry => ticked.Contains(Normal(entry.Workspace)))
                    .Select(entry => entry with { Enroll = true })
            ];

            if (wanted.Count == 0)
            {
                Problems = ["Nothing was ticked, so nothing was enrolled."];

                return Page();
            }
        }
        else
        {
            Problems = SingleProblems();

            if (Problems.Count > 0)
            {
                return Page();
            }

            // No ownership line: the agent reports what it owns once it has attached, and a person can change it.
            wanted =
            [
                new EnrollmentEntry(
                    OffMachineLinks.FullPath(Workspace!.Trim()), Role!, null, Unattended: true)
                {
                    Enroll = true,
                }
            ];
        }

        // Refused here, once what was asked for has been checked, so the person hears about the folder first and then
        // that this console has nowhere to record it.
        if (Catalogue.Length == 0)
        {
            Problems = [WebCatalogue.NoRoot];

            return Page();
        }

        var id = StartRun(runs, directory.ManifestPath, Found!, wanted, "Nothing was enrolled.");

        // A redirect, so reloading the page asks about the run again rather than enrolling a second time.
        return RedirectToPage(new { handler = "Running", run = id, project = Found!.Name.Value });
    }

    /// <summary>Begins enrolling the entries in a project, for this page to watch.</summary>
    /// <param name="runs">Enrolments in progress.</param>
    /// <param name="manifest">This machine's manifest, which says where its Agents registry is.</param>
    /// <param name="project">The project they join.</param>
    /// <param name="wanted">What to enrol, read from the folder or the registry on this request, never from the browser.</param>
    /// <param name="nothing">What the run says when nothing was enrolled.</param>
    /// <returns>The run's id, for <see cref="OnGetRunning"/>.</returns>
    /// <remarks>
    /// Begun here and finished beyond the request: each agent is started and waited for in turn, and a page that said
    /// nothing until the end left a browser's tab spinner as the only sign anything was happening. One place, because All
    /// Agents' Add to project runs the same enrolment for several agents and is watched on this page.
    /// </remarks>
    internal static string StartRun(
        EnrolmentRuns runs, string? manifest, ProjectSettings project, IReadOnlyList<EnrollmentEntry> wanted, string nothing)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(wanted);

        return runs.Start(
            wanted.Select(entry => entry.Agent),
            async outcome =>
            {
                var said = new StringWriter();
                var complained = new StringWriter();

                var code = await EnrollCommand.EnrolAsync(
                    [.. wanted],
                    describe: false,
                    ProjectResolution.NodeConfig(null, Environment.GetEnvironmentVariable, manifest),
                    said,
                    complained,
                    project,
                    manifest,
                    CancellationToken.None,
                    outcome).ConfigureAwait(false);

                var lines = complained.ToString().Split((char)10, StringSplitOptions.RemoveEmptyEntries)
                    .Select(line => line.Trim())
                    .Where(line => line.Length > 0)
                    .ToList();

                if (code != 0 || outcome.EnrolledAgents.Count == 0)
                {
                    lines.Add(nothing);
                }

                return lines;
            });
    }

    /// <summary>The page an enrolment is watched from while it runs.</summary>
    /// <param name="run">The run.</param>
    /// <returns>The page listing what each repository is doing, or back to the agents when there is no such run.</returns>
    public IActionResult OnGetRunning(string? run)
    {
        if (!Prepare() || runs.Progress(run) is not { } progress)
        {
            return RedirectToPage("/Index", new { tab = "agents" });
        }

        RunId = run;
        Working = [.. progress.Activity.Select(pair => pair.Key)];

        return Page();
    }

    /// <summary>What a run has said so far, for the page to show while it waits.</summary>
    /// <param name="run">The run.</param>
    /// <returns>Whether it is over, and what each repository is doing.</returns>
    public IActionResult OnGetProgress(string? run)
    {
        if (runs.Progress(run) is not { } progress)
        {
            return NotFound();
        }

        return new JsonResult(new
        {
            done = progress.Done,
            activity = progress.Activity.Select(pair => new { role = pair.Key, says = pair.Value }),
        });
    }

    /// <summary>What a finished run came to.</summary>
    /// <param name="run">The run.</param>
    /// <returns>The page saying what happened, or back to the agents when there is no such run.</returns>
    public IActionResult OnGetResult(string? run)
    {
        if (!Prepare() || runs.Finished(run) is not { } finished)
        {
            return RedirectToPage("/Index", new { tab = "agents" });
        }

        // Everything came up and nothing needs saying: the agents are what the person wants to see, so go there. The
        // page stays for the other cases, where something did not register and a person has to know which and why, or a
        // repository needs the person (an older Peers section to move, a .parley left alone), which no other page says.
        if (finished.Said.Count == 0
            && finished.Outcome.Unregistered.Count == 0
            && finished.Outcome.Notices.Count == 0
            && finished.Outcome.RegisteredAgents.Count > 0)
        {
            return RedirectToPage("/Index", new { tab = "agents", project = Found!.Name.Value });
        }

        Attempted = true;
        Outcome = finished.Outcome;
        Said = finished.Said;

        return Page();
    }

    // Before any lookup, because the lookup is what reaches the network: a link in an agent's message can carry either
    // field, and a GET would otherwise ask another machine about it with the person's credentials. The workspace's .git
    // and .mcp.json are read next, so a link there is refused too (OffMachineLinks).
    private bool OffThisMachine()
    {
        var workspace = Workspace?.Trim();

        // Each walked by opening every part as itself (LocalOpen): a GET from a link in an agent's message lands here
        // while that agent can flip its folder to a link to a share, and a check followed by a lookup lost that race.
        static bool Off(string? path) =>
            path is { Length: > 0 } && LocalOpen.Reach(path, out _) == LocalOpenStatus.OffThisMachine;

        if (!Off(Folder)
            && !Off(workspace)
            && !(workspace is { Length: > 0 }
                && (Off(Path.Combine(workspace, ".git")) || Off(Path.Combine(workspace, ".mcp.json")))))
        {
            // Then the owner's rule, said before the plan says it: only this machine's own disks.
            if ((LocalStorage.Problem(Folder) ?? LocalStorage.Problem(workspace)) is not { } notLocal)
            {
                return false;
            }

            Problems = [notLocal];
            Entries = [];

            return true;
        }

        Problems = [LocalPath.OffThisMachine];
        Entries = [];

        return true;
    }

    /// <summary>The repositories a folder search found that this request may reach.</summary>
    /// <param name="found">What the search found.</param>
    /// <returns>Those inside the allowed folders, where each really leads, for another device; all of them otherwise.</returns>
    /// <remarks>
    /// The search follows a link to wherever it points, so a link inside an allowed folder to a repository outside it is
    /// found and must be left out here, on the page and again when the ticked ones are enrolled (review, lens 1 run 1).
    /// </remarks>
    private List<EnrollmentEntry> WithinTheLimit(IReadOnlyList<EnrollmentEntry> found)
    {
        var limit = FolderLimit.For(HttpContext, directory);

        return [.. found.Where(entry => limit.EnrolRefusal(entry.Workspace) is null)];
    }

    /// <summary>Whether the folder or repository asked for is beyond what Settings lets another device reach, saying so.</summary>
    /// <returns>True when it is, with <see cref="Problems"/> saying why.</returns>
    /// <remarks>
    /// The folder dialog's limit held here too (<see cref="FolderLimit"/>, exchange #119): searching a folder for repositories
    /// lists what is in it, so it is browsing, and a repository typed by hand is held to the allowed folders as a browsed one
    /// is. With browsing turned off, one typed repository is still enrolled if it is inside the allowed folders, as Settings
    /// tells the person.
    /// </remarks>
    private bool BeyondTheLimit()
    {
        var limit = FolderLimit.For(HttpContext, directory);

        if (!limit.Limits)
        {
            return false;
        }

        var refused = FolderMode
            ? limit.BrowseRefusal(Folder!.Trim())
            : Workspace is { Length: > 0 } workspace && !string.IsNullOrWhiteSpace(workspace)
                ? limit.EnrolRefusal(workspace.Trim())
                : null;

        if (refused is null)
        {
            return false;
        }

        Problems = [refused];
        Entries = [];

        return true;
    }

    private IReadOnlyList<RegisteredAgent>? _registered;

    /// <summary>That the agent a folder holds leaves another computer's project of this name, or null when it does not.</summary>
    /// <param name="workspace">The folder.</param>
    /// <returns>The sentence, said before anything is written.</returns>
    public string? Leaves(string workspace) =>
        Catalogue.Length > 0 && Found is { } project
            ? EnrollCommand.LeavingFrom([workspace], _registered ??= EnrollCommand.Registered(Catalogue), project.Name.Value)
            : null;

    /// <summary>Finds the project and the catalogue file; false when the project is not one this machine knows.</summary>
    private bool Prepare()
    {
        Found = directory.Find(Project);

        if (Found is null)
        {
            return false;
        }

        // The same resolution retiring and purging withdraw from; empty when this console follows no deployment root, and
        // then nothing is offered or written (WebCatalogue.NoRoot).
        Catalogue = WebCatalogue.Path(directory) ?? string.Empty;

        Role = string.IsNullOrWhiteSpace(Role) ? Role : EnrollmentPlan.CorrectName(Role);

        return true;
    }

    /// <summary>Why one repository cannot be made an agent, or nothing when it can.</summary>
    /// <returns>The reasons.</returns>
    /// <remarks>
    /// Only the facts a directory and a name carry. Whether the repository's own files allow it is settled by the plan
    /// when it writes, since those files can change between this page and the button.
    /// </remarks>
    private List<string> SingleProblems()
    {
        var problems = new List<string>();
        var workspace = Workspace?.Trim() ?? string.Empty;

        if (workspace.Length == 0)
        {
            problems.Add("Name a repository directory on this machine.");
        }
        else if (!Here(workspace))
        {
            problems.Add($"There is no directory at {workspace}.");
        }
        else if (LocalOpen.Entry(Path.Combine(workspace, ".git")) != LocalOpenStatus.Opened)
        {
            problems.Add($"{workspace} is not a repository: it holds no .git.");
        }

        if (!EnrollmentPlan.IsWellFormedName(Role))
        {
            problems.Add("The role must be lowercase letters, digits and hyphens, starting with a letter.");
        }

        return problems;
    }

    /// <summary>Why the agent picked from this machine's registry cannot be included in the project, or nothing.</summary>
    /// <returns>The reasons.</returns>
    /// <remarks>
    /// <b>Found by identity in the registry, which is the one source of its name and folder</b> (SPEC.md §4.1.2), so a
    /// link carrying an identity can include only an agent a person on this machine enrolled, under the name it has here.
    /// </remarks>
    private List<string> PickedProblems()
    {
        if (Catalogue.Length == 0)
        {
            return [WebCatalogue.NoRoot];
        }

        Picked = EnrollCommand.Registered(Catalogue)
            .FirstOrDefault(agent => string.Equals(agent.Identity.ToString(), Agent?.Trim(), StringComparison.Ordinal));

        return Picked switch
        {
            null => ["This machine has no such agent in its registry."],
            { Problem: { } problem } => [$"This machine cannot use that agent's entry: {problem}"],
            _ when Picked.IsInOwn(Found!.Name.Value) =>
                [$"{Picked.Name} is already in {Found.Name.Value} on this machine."],
            _ => [],
        };
    }

    private static string Normal(string path) => OffMachineLinks.FullPath(path).Replace('\\', '/').TrimEnd('/');

    private static bool Here(string folder) => LocalOpen.FolderThere(folder);
}
