using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Configuration;
using Parley.Core;
using Parley.Client;
using Parley.Client.Rendering;
using Parley.Client.Seating;
using Parley.Client.Views;
using Parley.Setup;
using Parley.Web.Pages.Shared;
using Parley.Web.Seating;

namespace Parley.Web.Pages;

/// <summary>One project's row, and what its broker said when asked.</summary>
/// <param name="Project">What the manifest says about it.</param>
/// <param name="Health">What it speaks, or why it did not answer; null while it has not been asked.</param>
/// <param name="Summary">What is in it; null while it has not been asked.</param>
/// <param name="FileProblems">How many file problems wait for the person; null when not asked or not known.</param>
public sealed record ProjectRowState(ProjectSettings Project, ProjectHealth? Health, ProjectSummary? Summary, int? FileProblems = null);

/// <summary>One agent as the grid draws it.</summary>
/// <param name="Project">The project it is registered in.</param>
/// <param name="Agent">The agent.</param>
/// <param name="State">Its presence, which the filter chooses by.</param>
/// <param name="Now">What it is doing now, which the row says.</param>
/// <param name="Coordinates">Whether it is that project's coordinator, who merges its roadmap checks (SPEC.md §5.7).</param>
public sealed record AgentRow(string Project, AgentRecord Agent, string State, Parley.Client.Views.AgentNow Now, bool Coordinates = false);

/// <summary>One agent, as the agents grid draws it: a line, however many projects list it.</summary>
/// <param name="Name">The agent's name, <c>role@machine</c>, which is what makes two projects' rows the one agent.</param>
/// <param name="Rows">The agent in each project that lists it and the filters leave in, in the machine's order.</param>
/// <remarks>
/// An agent is the repository somebody opened, and a repository may be enrolled in several projects, so the view is
/// agent-centric: the projects are on the line, never a line each.
/// </remarks>
public sealed record AgentLine(AgentName Name, IReadOnlyList<AgentRow> Rows)
{
    /// <summary>The row that says what the agent is doing: the most active of them, since one process serves every project.</summary>
    public AgentRow Best => Rows.OrderBy(row => row.Now.Rank).First();

    /// <summary>What the agent says it owns, from the first project that has it said.</summary>
    public string Owns => Rows.Select(row => row.Agent.Owns).FirstOrDefault(owns => !string.IsNullOrWhiteSpace(owns)) ?? string.Empty;

    /// <summary>Makes a line of every agent the rows are of, most active first.</summary>
    /// <param name="rows">An agent's row in each project that lists it, for every agent, in any order.</param>
    /// <returns>One line for each agent name, then by machine and role.</returns>
    /// <remarks>
    /// The name is the whole of the identity here: <c>role@machine</c> is one repository on one machine, whichever projects
    /// it is enrolled in. Rows keep the order they were given, which is the machine's order of projects.
    /// </remarks>
    public static IReadOnlyList<AgentLine> Group(IEnumerable<AgentRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        return
        [
            .. rows
                .GroupBy(row => row.Agent.Name.Value, StringComparer.Ordinal)
                .Select(group => new AgentLine(group.First().Agent.Name, [.. group]))
                .OrderBy(line => line.Best.Now.Rank)
                .ThenBy(line => line.Name.Machine, StringComparer.Ordinal)
                .ThenBy(line => line.Name.Role, StringComparer.Ordinal)
        ];
    }
}

/// <summary>A project whose agents could not be read.</summary>
/// <param name="Project">The project.</param>
/// <param name="Problem">Why, in the broker's own words.</param>
public sealed record UnreadProject(string Project, string? Problem);

/// <summary>An agent enrolled on this machine that no project's broker lists: in no project yet, or not started in one.</summary>
/// <param name="Name">Its name, the role this machine's registry gives it at this machine.</param>
/// <param name="Projects">The projects this machine's registry includes it in, which may be none.</param>
/// <remarks>
/// A row of the grid like any other (the owner, exchange #91: every agent a row), so it can be ticked and included in a
/// project from the same bar. It has no state a broker reported, so it is never drawn with one.
/// </remarks>
public sealed record LocalAgent(AgentName Name, IReadOnlyList<string> Projects);

/// <summary>An agent on this machine that a project's Register dialog offers to add to it.</summary>
/// <param name="Agent">Its entry in this machine's Agents registry.</param>
/// <param name="Name">Its whole name, to tick; null when the Add page could not find it by name, so it is offered by its
/// identity instead.</param>
/// <param name="Label">What it is called on screen, neutralised.</param>
/// <param name="Folder">Its folder, written with this machine's one kind of slash and neutralised, for showing only.</param>
/// <remarks>
/// The Add page looks a ticked name up again in the registry and refuses a name two entries share, so a shared name, or one
/// that is not a name, is never a box to tick: it links to the Enrol page by its identity, which tells the two apart. The
/// label and folder come from a file on this machine that a hand edit can put anything in, so they are drawn neutralised.
/// </remarks>
public sealed record RegisterPick(RegisteredAgent Agent, AgentName? Name, string Label, string Folder);

/// <summary>A place the folder dialog offers to start from.</summary>
/// <param name="Kind">What it is, one of <see cref="FolderPlaceKind"/>, which the page draws an icon for.</param>
/// <param name="Name">What it is called on screen.</param>
/// <param name="Path">The folder; empty for this computer's drives.</param>
public sealed record FolderPlace(string Kind, string Name, string Path)
{
    /// <summary>The folder as the page draws it, neutralised; <see cref="Path"/> is only ever asked for.</summary>
    /// <remarks>A home folder or the registry's folders can hold any name a program on this machine gave them.</remarks>
    public string Shown => HistoryText.Neutralised(Path);
}

/// <summary>One step of the folder dialog's trail.</summary>
/// <param name="Name">The step's name, neutralised, which is all the page draws.</param>
/// <param name="Full">The step's folder as it is, which the page only asks for; empty for a locked step.</param>
/// <param name="Locked">Whether the step is above the folders another device may browse, so it is drawn and never
/// pressed.</param>
public sealed record FolderCrumb(string Name, string Full, bool Locked = false);

/// <summary>The kinds of place the folder dialog offers, each drawn with its own icon.</summary>
/// <remarks>One list, read by the handler that offers the places and the page that draws their icons, so the two agree.</remarks>
public static class FolderPlaceKind
{
    /// <summary>This computer's drives, or its root.</summary>
    public const string Computer = "computer";

    /// <summary>The home folder of the account the console runs as.</summary>
    public const string Home = "home";

    /// <summary>The deepest folder holding every agent's folder on this machine.</summary>
    public const string Repositories = "repositories";

    /// <summary>A folder Settings allows another device to browse inside, offered only to that device.</summary>
    public const string Allowed = "allowed";

    /// <summary>The folder last chosen in this browser. Never sent by the console: the page adds it from what the browser
    /// remembers, and it is looked up as a typed path is when chosen.</summary>
    public const string Last = "last";
}

/// <summary>The agents grid: a line for each agent, and the projects that could not be read.</summary>
/// <param name="Lines">The agents the filters leave in.</param>
/// <param name="Unread">The projects whose registry could not be read, so their agents are not known.</param>
/// <param name="ByName">Whether to list them A to Z rather than by what they are doing.</param>
/// <param name="Unlisted">Whether the look at the projects that chose which to read left one or more out because they could not
/// be read, taken from the same look as the projects read.</param>
/// <param name="Local">This machine's enrolled agents that no broker read lists, which the filters leave in.</param>
/// <param name="Unusable">Each entry in this machine's registry that cannot be used, with why.</param>
/// <param name="CoordinatorOf">The project whose Agents grid this is, which draws a Coordinator column for it; null on All
/// Agents, where a coordinator belongs to no one project the grid shows.</param>
/// <param name="CoordinatorKnown">Whether that project's coordinator was read. A column drawn from a failed read would offer to
/// name one with nobody marked, hiding who it is, so its cells then say it could not be read and offer nothing.</param>
public sealed record AgentTable(
    IReadOnlyList<AgentLine> Lines,
    IReadOnlyList<UnreadProject> Unread,
    bool ByName = false,
    bool Unlisted = false,
    IReadOnlyList<LocalAgent>? Local = null,
    IReadOnlyList<RegisteredAgent>? Unusable = null,
    string? CoordinatorOf = null,
    bool CoordinatorKnown = false)
{
    /// <summary>Every agent as all its projects have it, which decides what the bar's buttons reach (feature 079).</summary>
    public IReadOnlyList<AgentEverywhere> Agents { get; init; } = [];

    /// <summary>The agents ticked before anything is pressed, for a link that opens the list with some ticked.</summary>
    public string? Tick { get; init; }

    /// <summary>Whether it is drawn with the page, which then draws <see cref="Stops"/> in its own place.</summary>
    public bool Drawn { get; init; }

    /// <summary>Who of these agents is stopping or stopped, for the notice above the list.</summary>
    /// <remarks>Whatever the filters leave out: a stopped agent is no less stopped for not being shown.</remarks>
    public required StopShown Stops { get; init; }

    /// <summary>The agents a line stands for: two when two repositories share a name in two projects.</summary>
    /// <param name="line">The line.</param>
    /// <returns>They, none for one retired in every project.</returns>
    public IReadOnlyList<AgentEverywhere> Of(AgentLine line)
    {
        ArgumentNullException.ThrowIfNull(line);

        return
        [
            .. Agents.Where(agent => agent.In.Any(at => line.Rows.Any(row =>
                string.Equals(row.Project, at.Project, StringComparison.Ordinal) && row.Agent.Name == at.Agent.Name))),
        ];
    }

    /// <summary>Every row, in the order the grid draws them: by state, then name; or A to Z.</summary>
    /// <remarks>
    /// One flat list (the owner, exchange #91): by state is an order, not sections. An agent only this machine knows has no
    /// reported state, so by state it comes last.
    /// </remarks>
    public IReadOnlyList<(AgentLine? Line, LocalAgent? Local)> Rows
    {
        get
        {
            var local = (Local ?? []).Select(agent => (Line: (AgentLine?)null, Local: (LocalAgent?)agent, Rank: int.MaxValue, Name: agent.Name));
            var lines = Lines.Select(line => (Line: (AgentLine?)line, Local: (LocalAgent?)null, Rank: line.Best.Now.Rank, line.Name));
            var all = lines.Concat(local);

            var ordered = ByName
                ? all.OrderBy(row => row.Name.Role, StringComparer.Ordinal).ThenBy(row => row.Name.Machine, StringComparer.Ordinal)
                : all.OrderBy(row => row.Rank)
                    .ThenBy(row => row.Line is { } line ? AgentStateMark.Order(line.Best.Now.Mark) : int.MaxValue)
                    .ThenBy(row => row.Name.Role, StringComparer.Ordinal)
                    .ThenBy(row => row.Name.Machine, StringComparer.Ordinal);

            return [.. ordered.Select(row => (row.Line, row.Local))];
        }
    }
}

/// <summary>One exchange a stalled agent owes, as Held-up work lists it.</summary>
/// <param name="Item">The exchange.</param>
/// <param name="Collected">Whether the agent has collected what it owes an answer to.</param>
public sealed record HeldUpLine(WorkItem Item, bool Collected);

/// <summary>One agent holding up work, and each exchange it owes that was read, oldest first.</summary>
/// <param name="Agent">The agent, as the graph draws it.</param>
/// <param name="Lines">What it owes that was read and the filters leave in.</param>
public sealed record HeldUpAgent(WorkingAgent Agent, IReadOnlyList<HeldUpLine> Lines)
{
    /// <summary>The agent, with what it holds and what waits for it as one list, oldest first.</summary>
    /// <param name="agent">A stalled agent.</param>
    /// <returns>Its lines.</returns>
    /// <remarks>One list rather than the graph's two, because the person is judging each piece by its age and its ask; the
    /// line says whether it was collected.</remarks>
    public static HeldUpAgent Of(WorkingAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return new HeldUpAgent(
            agent,
            [.. agent.Current.Select(item => new HeldUpLine(item, true))
                .Concat(agent.Queued.Select(item => new HeldUpLine(item, false)))
                .OrderBy(line => line.Item.Sent)
                .ThenBy(line => line.Item.Exchange)]);
    }

    /// <summary>How many it owes that are not listed: past the bound of what is read, or in a conversation that could not
    /// be read, or left out by a filter.</summary>
    public int NotListed => Math.Max(0, (Agent.Stalled?.Owes ?? 0) - Lines.Count);
}

/// <summary>All Agents' Held-up work: every agent holding up work, and the projects that could not be read.</summary>
/// <param name="Agents">The stalled agents the filters leave in, alarmed first, and the calm ones after them when
/// <paramref name="Calm"/> is on.</param>
/// <param name="Problems">Each project that could not be read, or not in full.</param>
/// <param name="Now">When it was read, for how long each exchange has waited.</param>
/// <param name="Filtered">Whether a filter is on, so an empty view says no match rather than nothing held up.</param>
/// <param name="Calm">Whether the person asked for the calm cases too: work owed by an agent waiting on somebody else, or
/// one Parley cannot tell is working (the owner, exchange #71).</param>
/// <param name="Unlisted">Whether the look at the projects that chose what to read left one out because it could not be read.</param>
/// <param name="Outside">The projects outside the view's project that could not be read, or not in full. Whether an agent is
/// stalled is decided across every project it serves, so one of them can change what the view lists.</param>
/// <param name="NotFound">The project the view was opened inside when it is no longer found on this machine: left out of the
/// list of projects, or gone. Null otherwise.</param>
public sealed record HeldUpView(
    IReadOnlyList<HeldUpAgent> Agents, IReadOnlyList<ProjectProblem> Problems, DateTimeOffset Now, bool Filtered, bool Calm = false, bool Unlisted = false,
    IReadOnlyList<ProjectProblem>? Outside = null, string? NotFound = null)
{
    /// <summary>The projects outside the view's project that could not be read, or not in full.</summary>
    public IReadOnlyList<ProjectProblem> NotReadOutside => Outside ?? [];

    /// <summary>The agents holding up work: nothing will move it on its own.</summary>
    public IReadOnlyList<HeldUpAgent> Alarmed => [.. Agents.Where(a => a.Agent.Stalled is { Alarm: true })];

    /// <summary>The agents that owe work and are waiting, or are not known to be working: listed only when
    /// <see cref="Calm"/> is on, and never called stalled.</summary>
    public IReadOnlyList<HeldUpAgent> Waiting => [.. Agents.Where(a => a.Agent.Stalled is { Alarm: false })];

    /// <summary>Whether something was not read: a project unreachable or read only in part, or one the list of projects left
    /// out. The one value every empty sentence is decided from, so none claims all was read when it was not.</summary>
    public bool SomethingUnread => Problems.Count > 0 || NotReadOutside.Count > 0 || Unlisted;
}

/// <summary>One agent's card on Held-up work.</summary>
/// <param name="Held">The agent and the exchanges it owes.</param>
/// <param name="Head">The id of its heading, which names the card to a screen reader.</param>
/// <param name="Now">When it was read, for how long each exchange has waited.</param>
/// <remarks>Its own partial so the alarmed cards and the calm ones are drawn by one piece of markup, and cannot come to offer
/// different things for the same exchange.</remarks>
public sealed record HeldUpCard(HeldUpAgent Held, string Head, DateTimeOffset Now);

/// <summary>How many agents are holding up work, for the link to Held-up work on All Agents' By state view.</summary>
/// <param name="Agents">How many agents the filters leave in whose work nothing will move on its own.</param>
/// <param name="Href">The Held-up work view, with the same project and search.</param>
/// <param name="SomethingUnread">Whether a project, in the view or outside it, could not be read or listed, so who is held up
/// is not fully known.</param>
public sealed record HeldUpCount(int Agents, string Href, bool SomethingUnread = false);

/// <summary>
/// The projects this machine is configured for.
/// </summary>
/// <remarks>
/// The only page that is not scoped to one project, because it is the page you choose one from.
/// Everything below it names the project it belongs to: SPEC.md §4.1 gives each its own store and
/// endpoint, so two projects may each hold an agent called <c>orders</c> and a view that merged
/// them would show colliding names with nothing to say which environment each belonged to.
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
/// <param name="seats">The seats this console is holding.</param>
public sealed class IndexModel(BrokerDirectory directory, SeatBook seats) : PageModel
{
    private FolderLimit? _browsing;

    /// <summary>How far this request may browse this machine's folders, read once a request.</summary>
    /// <remarks>The page reads it to leave Browse out where browsing is turned off; the folder handler reads it again
    /// itself, because the page's answer only decides what is offered.</remarks>
    public FolderLimit Browsing => _browsing ??= FolderLimit.For(HttpContext, directory);

    /// <summary>The projects named in this machine's manifest.</summary>
    public IReadOnlyList<ProjectSettings> Projects { get; private set; } = [];

    /// <summary>Why the manifest could not be read, when it could not.</summary>
    public string? ManifestProblem { get; private set; }

    /// <summary>Which tab is showing: <c>projects</c> (the default) or <c>agents</c>.</summary>
    /// <remarks>
    /// A query value rather than script, so a tab is a link that works with none, survives the page's own
    /// reload and can be bookmarked.
    /// </remarks>
    [BindProperty(SupportsGet = true)]
    public string? Tab { get; set; }

    /// <summary>Whether the agents tab is the one showing.</summary>
    public bool AgentsTab => string.Equals(Tab, "agents", StringComparison.Ordinal);

    /// <summary>Text the rows must contain, in any of their columns; empty for every row.</summary>
    /// <remarks>
    /// The filters are a form that reads the page again with a query string, so they work with no script, survive the
    /// page's own reload and can be bookmarked. They narrow what is drawn and nothing else.
    /// </remarks>
    [BindProperty(SupportsGet = true)]
    public string? Q { get; set; }

    /// <summary>Projects: <c>up</c> for those whose broker answered, <c>down</c> for those that did not.</summary>
    /// <remarks>Applied by the page as the answers arrive, because the server does not wait to be told.</remarks>
    [BindProperty(SupportsGet = true)]
    public string? Status { get; set; }

    /// <summary>Agents: the one project to show, or empty for all.</summary>
    /// <remarks>Not called <c>project</c>, which the frame reads as "the page is inside that project".</remarks>
    [BindProperty(SupportsGet = true)]
    public string? Scope { get; set; }

    /// <summary>Agents: the one state to show, or empty for all.</summary>
    [BindProperty(SupportsGet = true)]
    public string? State { get; set; }

    /// <summary>Agents: <c>name</c> to list them A to Z; anything else orders them by what they are doing.</summary>
    /// <remarks>
    /// Feature 042, the person's feedback: by state is how somebody sees at a glance what is working and what is stopped;
    /// A to Z is how they find one. Both are one flat list of rows (the owner, exchange #91). In the address, so it works
    /// with no script and the page's own refresh keeps it.
    /// </remarks>
    [BindProperty(SupportsGet = true)]
    public string? By { get; set; }

    /// <summary>Whether the agents are listed A to Z rather than grouped by state.</summary>
    public bool ByName => string.Equals(By, "name", StringComparison.Ordinal);

    /// <summary>Whether the view is Held-up work: every agent holding up work, and what that work is (feature 044).</summary>
    public bool ByHeld => string.Equals(By, "held", StringComparison.Ordinal);

    /// <summary>The project the agents view is inside, when it is: the one named by <c>project</c>, as every project page names it.</summary>
    /// <remarks>
    /// Registering an agent is done in the context of a project, so the register form is offered only here. Without
    /// it the view is every project's agents, to look at and filter.
    /// </remarks>
    public ProjectSettings? InProject { get; private set; }

    /// <summary>The project Held-up work was opened inside when it is no longer found on this machine, left out of the list
    /// of projects or gone; null otherwise.</summary>
    public string? NotFoundProject { get; private set; }

    /// <summary>The projects the text filter leaves in.</summary>
    public IReadOnlyList<ProjectSettings> ShownProjects => [.. Projects.Where(Matches)];

    /// <summary>The filter's word for an agent with a turn running.</summary>
    private const string WorkingState = "working";

    /// <summary>The states an agent can be shown in, for the filter.</summary>
    public static IReadOnlyList<string> States { get; } =
    [
        WorkingState,
        .. Enum.GetValues<AgentPresence>()
            .Where(presence => presence is not (AgentPresence.Here or AgentPresence.Away))
            .Select(presence => presence.ToString().ToLowerInvariant()),
        "retired"
    ];

    /// <summary>The projects whose agents the agents grid asks about, in the machine's order.</summary>
    public IReadOnlyList<ProjectSettings> ScopedProjects =>
        [.. Projects.Where(p => string.IsNullOrEmpty(Scope) || Scope == p.Name.Value)];

    private static bool Contains(string? haystack, string needle) =>
        haystack?.Contains(needle, StringComparison.OrdinalIgnoreCase) == true;

    private bool Matches(ProjectSettings project) =>
        string.IsNullOrWhiteSpace(Q)
        || Contains(project.Name.Value, Q.Trim()) || Contains(project.Description, Q.Trim()) || Contains(project.Endpoint, Q.Trim());

    private bool Matches(AgentRow row)
    {
        if (!string.IsNullOrEmpty(State) && State != row.State && !(State == WorkingState && row.Now.Working))
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(Q)
               || Contains(row.Agent.Name.Value, Q.Trim()) || Contains(row.Agent.Owns, Q.Trim()) || Contains(row.Project, Q.Trim());
    }

    /// <summary>The name typed in the create form.</summary>
    [BindProperty, FromForm]
    public string? NewProject { get; set; }

    /// <summary>The description typed in the create form, or empty.</summary>
    [BindProperty, FromForm]
    public string? NewDescription { get; set; }

    /// <summary>What creating a project said, when one was tried.</summary>
    [TempData]
    public string? Outcome { get; set; }

    /// <summary>Whether <see cref="Outcome"/> is a refusal.</summary>
    [TempData]
    public bool Refused { get; set; }

    /// <summary>When this page was built.</summary>
    /// <remarks>
    /// A page that refreshes itself and does not say when it last did leaves a reader unable to
    /// tell a live tab from one left open since yesterday — and the two look identical, which is
    /// the whole problem. Said on every list view for that reason, including this one, where what
    /// goes stale is the manifest rather than a broker's answer.
    /// </remarks>
    public DateTimeOffset AsOf { get; private set; }

    /// <summary>The protocol version this console was built against.</summary>
    public static string ConsoleSpeaks => ProtocolVersion.Current;

    /// <summary>Reads the manifest and draws the page, without asking any broker anything.</summary>
    /// <remarks>
    /// <para>
    /// A broker that is down costs the page its timeout, and a machine with several of them down would make the
    /// page wait for the slowest. Nothing needed to draw a row depends on what a broker says, so the rows are drawn
    /// at once with an intermediate status and the page fills each in as that project answers
    /// (<see cref="OnGetRowAsync"/>, <see cref="OnGetAgentTableAsync"/>).
    /// </para>
    /// <para>
    /// Whether a project answers is a fact about now, so the status filter is applied by the page as the answers
    /// arrive: a server that had to ask before it could filter would be back to waiting.
    /// </para>
    /// </remarks>
    public async Task OnGetAsync()
    {
        // The projects and why any were left out, from one look, so the two cannot disagree.
        var look = directory.Read();
        Projects = look.Projects;
        ManifestProblem = look.Problem;
        AsOf = DateTimeOffset.Now;

        ScopeToTheProjectItIsIn();

        // This machine's own file, read here and nowhere else on the page: what is offered to include in a project is an
        // agent a person enrolled on this machine, by the name it has here (SPEC.md §4.1.2). Nothing is asked of a broker.
        if (AgentsTab)
        {
            // A console with no deployment root has no registry, so nothing is offered; the Enrol page says why.
            OnThisMachine = WebCatalogue.Path(directory) is { } registry ? EnrollCommand.Registered(registry) : [];
            RegisterPicks = InProject is { } here ? PicksFor(OnThisMachine, here.Name.Value) : [];

            if (Drawn && !ByHeld)
            {
                Table = await TableAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Whether to draw the agents with the page, waiting for every broker, for a browser with no script to fill them in.</summary>
    [BindProperty(SupportsGet = true)]
    public bool Drawn { get; set; }

    /// <summary>Which agents the list opens with ticked: <see cref="TickStopped"/>, or none.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Tick { get; set; }

    /// <summary>The value of <see cref="Tick"/> that ticks every agent the person stopped.</summary>
    public const string TickStopped = "stopped";

    /// <summary>The agents, when they are drawn with the page.</summary>
    public AgentTable? Table { get; private set; }

    /// <summary>The address of this list as it is, for a page that comes back to it; without what a link asked to tick.</summary>
    public string Here => Parley.Web.Pages.Shared.FilterChips.Without(Request, "tick");

    /// <summary>The address of the agents list.</summary>
    /// <param name="project">The project, or none for every project's.</param>
    /// <returns>The address.</returns>
    public static string AgentsOf(string? project) =>
        project is { Length: > 0 } ? $"/?tab=agents&project={Uri.EscapeDataString(project)}" : "/?tab=agents";

    /// <summary>The agents in this machine's Agents registry, usable or not, for a project's Register panel to offer.</summary>
    public IReadOnlyList<RegisteredAgent> OnThisMachine { get; private set; } = [];

    /// <summary>The agents on this machine that are not in the project this page is inside, for its Register dialog.</summary>
    /// <remarks>Empty on All Agents, which registers nothing.</remarks>
    public IReadOnlyList<RegisterPick> RegisterPicks { get; private set; } = [];

    /// <summary>What the Register dialog offers, by the rule every surface offers agents by.</summary>
    /// <param name="registered">This machine's registry.</param>
    /// <param name="project">The project the page is inside.</param>
    /// <returns>A pick for each agent offered.</returns>
    private static List<RegisterPick> PicksFor(IReadOnlyList<RegisteredAgent> registered, string project) =>
        [.. EnrollCommand.Offered(registered, project).Select((OfferedAgent offered) =>
        {
            var agent = offered.Agent;
            AgentName? name = offered.UniqueName && MachineName.TryNameHere(agent.Name, out var whole) ? whole : null;
            var label = name?.Role ?? HistoryText.Neutralised(agent.Name ?? agent.Identity.ToString());

            return new RegisterPick(agent, name, label, HistoryText.Neutralised(FolderLimit.OneKindOfSlash(agent.Row!.Workspace)));
        })];

    /// <summary>Holds the agents tab to the project it was opened inside, when the address names one.</summary>
    /// <remarks>
    /// Run by the page and by the answer that fills its grid alike. The grid's answer is a named handler, which does not run
    /// <see cref="OnGetAsync"/>, so "Agents in alpha" once listed every project's agents and reported other projects' failures.
    /// </remarks>
    private void ScopeToTheProjectItIsIn()
    {
        if (AgentsTab && directory.Find(Request.Query["project"].ToString()) is { } inside)
        {
            InProject = inside;
            Scope = inside.Name.Value;
        }
    }

    /// <summary>Asks one project's broker what it says, and draws that project's row.</summary>
    /// <param name="name">The project.</param>
    /// <returns>The row, as a fragment to put in place of the one drawn without an answer.</returns>
    /// <remarks>
    /// <para>
    /// <c>implements</c> is asked here, before any page offers a read that could be misread. A contract whose version
    /// cannot be discovered is one nobody can rely on, and without it a broker of the wrong version is
    /// indistinguishable from one that is switched off.
    /// </para>
    /// <para>
    /// A mismatch is named rather than refused: what a version disagreement means for any particular read is not
    /// knowable from the numbers, and a console that locked the operator out would remove the view at the moment it is
    /// most needed. The questions are asked at once, so a project that is down costs one timeout rather than the sum
    /// of them.
    /// </para>
    /// </remarks>
    public async Task<IActionResult> OnGetRowAsync(string? name)
    {
        if (directory.Find(name) is not { } project)
        {
            return NotFound();
        }

        var token = HttpContext.RequestAborted;
        var broker = new BrokerClient(directory.ClientFor(project));

        var registry = BrokerDirectory.ReadAsync(async () => await broker.RegistryAsync(token).ConfigureAwait(false));

        var conversations = BrokerDirectory.ReadAsync(async () =>
            await broker.ConversationsAsync(includeArchived: true, cancellationToken: token).ConfigureAwait(false));

        // What agents have put forward for the person to decide. Unknown when the broker cannot say, which
        // is not the same as none.
        var proposals = BrokerDirectory.ReadAsync(async () =>
            await broker.ProposalCountAsync(ProposalState.Waiting, token).ConfigureAwait(false));

        var implemented = BrokerDirectory.ReadAsync(async () =>
            await broker.ImplementsAsync(token).ConfigureAwait(false));

        // What sweeps of the file location found, in the row because this page does not wait for the frame's banner
        // (SPEC.md §9.5). Unknown by the same rule.
        var problems = Parley.Client.Files.FileProblemSaid.WaitingAsync(broker, token);

        await Task.WhenAll(registry, conversations, proposals, implemented, problems).ConfigureAwait(false);

        var agents = await registry.ConfigureAwait(false);
        var counted = await conversations.ConfigureAwait(false);
        var said = await implemented.ConfigureAwait(false);

        var summary = ProjectsView.Summarise(
            agents.Value?.Where(agent => !agent.Facilitator && agent.Name.Role != "human-user").ToList(),
            counted.Value?.Items.Count,
            counted.Value?.Items.Count(c => c.Archived) ?? 0,
            agents.Problem ?? counted.Problem,
            await proposals.ConfigureAwait(false) is { Reachable: true } waiting ? waiting.Value : null);

        var health = new ProjectHealth(said.Value?.Protocol, said.Problem, said.Value?.BrokerVersion, said.Value?.StoreProblems);

        return Partial("_ProjectRow", new ProjectRowState(project, health, summary, await problems.ConfigureAwait(false)));
    }

    /// <summary>Takes the person's seats and counts what is waiting for them, for the page to show once it has loaded.</summary>
    /// <returns>The count, whether every project answered, and whether the console is connected to any project.</returns>
    /// <remarks>
    /// The frame does this while it draws, on every page that waits for it; this page does not wait, so it asks here
    /// instead. A render counts as the person being at the console unless it is the page reloading itself. With no project
    /// there is nothing to be connected to, so that is not said to be missing.
    /// </remarks>
    public async Task<IActionResult> OnGetPresenceAsync()
    {
        var (waiting, certain) = await PersonSeats.PresenceAsync(
            seats, directory, HttpContext.RequestAborted,
            person: !Request.Query.ContainsKey(PersonSeats.Reloaded)).ConfigureAwait(false);

        return new JsonResult(new { waiting, certain, connected = directory.Projects.Count == 0 || seats.Seats().Count > 0 });
    }

    /// <summary>The file problems that wait in every project, for a page whose frame waits for no broker (feature 084).</summary>
    /// <returns>A line for each project that has some.</returns>
    public async Task<IActionResult> OnGetFileProblemsAsync() =>
        Partial("_FileProblems", await FileProblemBanner.CountAsync(directory, null, HttpContext.RequestAborted).ConfigureAwait(false));

    /// <summary>The banners saying where Claude cannot take turns (feature 049), for this page to draw once it has loaded.</summary>
    /// <param name="banners">The console's banners.</param>
    /// <returns>The region's markup.</returns>
    /// <remarks>
    /// The frame draws what was last read on this page, which does not wait for brokers, so this page asks for a fresh read
    /// once it has loaded and again while it stays open. Without it, the page a person keeps open would never show a sign-out.
    /// </remarks>
    public async Task<IActionResult> OnGetRunnerBannersAsync([FromServices] RunnerBanners banners)
    {
        var shown = await banners.NowAsync(wait: true, HttpContext.RequestAborted).ConfigureAwait(false);

        return Partial("_RunnerBanners", SaysWhoIsStopped ? shown with { Stops = null } : shown);
    }

    /// <summary>Whether this view is the agents list, which says itself who is stopping and who is stopped.</summary>
    public bool SaysWhoIsStopped => AgentsTab && !ByHeld;

    /// <summary>Says which projects' brokers are rewriting their stores, for every page to show while it is open.</summary>
    /// <returns>A sentence for each, or none.</returns>
    /// <remarks>
    /// <b>Read from the seats' streams and never from a broker</b> (lens 3 run 128): a rewrite holds every call a broker
    /// takes, so a page asking one would wait the rewrite out and say it only once it was over. The page already on the
    /// screen asks this while the next page or a send waits, which is when saying it helps. Not a touch: asking is not the
    /// person doing anything.
    /// </remarks>
    public IActionResult OnGetTidying() =>
        new JsonResult(seats.Seats()
            .Where(hold => hold.Tidying)
            .Select(hold => hold.Project)
            .Distinct(StringComparer.Ordinal)
            .Select(PersonSeats.TidyingSays)
            .ToList());

    /// <summary>A new token for the forms of a page already open, for a post whose own token this console refused.</summary>
    /// <param name="antiforgery">Writes the token, and the cookie it goes with.</param>
    /// <returns>The field's name and the token.</returns>
    /// <remarks>
    /// It gives away nothing a page does not: every page with a form carries one, and a request another site starts is refused
    /// before it gets here (<see cref="ConsoleHost"/>). Asked here rather than by reading the page again, because opening a
    /// page can take the person's seat and record mail as delivered.
    /// </remarks>
    public IActionResult OnGetFormToken([FromServices] IAntiforgery antiforgery)
    {
        ArgumentNullException.ThrowIfNull(antiforgery);

        var tokens = antiforgery.GetAndStoreTokens(HttpContext);

        return new JsonResult(new { name = tokens.FormFieldName, value = tokens.RequestToken });
    }

    /// <summary>Lists the folders in one directory of this machine, for the folder dialog on the register form.</summary>
    /// <param name="path">The directory; empty for the drives, or the root on a machine without them.</param>
    /// <returns>The directory, the one above it, the folders in it with whether each is a repository, and whether the list
    /// was cut at <see cref="FolderCap"/>; for the drives, also the places the dialog offers to start from.</returns>
    /// <remarks>
    /// <para>
    /// Folders only, never a file's name or contents, and hidden and system folders are left out. Every name and path is
    /// sent twice: neutralised, which is all the page draws, and as it is, which the page only asks for again. Every path
    /// looked up, asked for or offered as a place, passes <see cref="RefusalFor"/> first.
    /// </para>
    /// <para>
    /// <b>Another device sees only what Settings allows it</b> (<see cref="FolderLimit"/>, exchange #119). With a limit, the
    /// top of the dialog is the allowed folders rather than the drives, the trail above an allowed folder cannot be pressed,
    /// and Up from an allowed folder goes back to that list. With browsing turned off nothing is listed at all.
    /// </para>
    /// </remarks>
    public IActionResult OnGetFolders(string? path)
    {
        var limit = FolderLimit.For(HttpContext, directory);

        if (string.IsNullOrWhiteSpace(path))
        {
            if (limit.Limits)
            {
                return AllowedFolders(limit);
            }

            var roots = OperatingSystem.IsWindows()
                ? DriveInfo.GetDrives().Where(drive => drive.IsReady).Select(drive => drive.Name)
                : ["/"];

            return new JsonResult(new
            {
                path = string.Empty,
                shown = string.Empty,
                crumbs = Array.Empty<FolderCrumb>(),
                parent = (string?)null,
                folders = roots.Select(name => new { name = HistoryText.Neutralised(name), full = name, shownFull = HistoryText.Neutralised(name), repo = false }),
                capped = false,
                error = (string?)null,
                places = FolderPlaces(),
                limited = false,
            });
        }

        var wanted = path.Trim();

        if (RefusalFor(wanted) is { } refused)
        {
            return Unlisted(wanted, refused, limit.Limits);
        }

        if (Path.IsPathFullyQualified(wanted) && limit.BrowseRefusal(wanted) is { } outside)
        {
            return Unlisted(wanted, outside, limited: true);
        }

        // Fully qualified, not merely rooted: C:src and \src would be read against the console's own folder or drive.
        if (!Path.IsPathFullyQualified(wanted))
        {
            return Unlisted(wanted, OperatingSystem.IsWindows() ? "Type the whole path, starting with the drive." : "Type the whole path, starting with /.", limit.Limits);
        }

        if (!Directory.Exists(wanted))
        {
            return Unlisted(wanted, "There is no such folder.", limit.Limits);
        }

        var here = Path.GetFullPath(wanted);

        // From an allowed folder, Up goes back to the list of them: the folder above is not this device's to open.
        var parent = limit.Limits && limit.IsTop(here)
            ? string.Empty
            : Path.GetDirectoryName(here.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? string.Empty;
        var crumbs = Crumbs(here, limit);

        try
        {
            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            };

            // One more than the cap is read, so the reply can say the list was cut without counting every folder.
            var folders = Directory.EnumerateDirectories(here, "*", options)
                // For another device, a child that is a link to a folder outside the allowed ones is left out, and its
                // .git never looked at (review, lens 1 run 1).
                .Where(full => !limit.Limits || limit.BrowseRefusal(full) is null)
                .Select(full => new
                {
                    // Drawn by the page as the folder's name, so neutralised; the path sent back is kept as it is.
                    name = HistoryText.Neutralised(Path.GetFileName(full)),
                    full,
                    shownFull = HistoryText.Neutralised(full),
                    // A child, or its .git, that is a link off this machine is listed and never looked into.
                    repo = LocalOpen.Entry(Path.Combine(full, ".git")) == LocalOpenStatus.Opened,
                })
                .OrderBy(folder => folder.name, StringComparer.OrdinalIgnoreCase)
                .Take(FolderCap + 1)
                .ToList();

            var capped = folders.Count > FolderCap;

            return new JsonResult(new { path = here, shown = HistoryText.Neutralised(here), crumbs, parent, folders = folders.Take(FolderCap), capped, error = (string?)null, limited = limit.Limits });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new JsonResult(new { path = here, shown = HistoryText.Neutralised(here), crumbs, parent, folders = Array.Empty<object>(), capped = false, error = "That folder cannot be read.", limited = limit.Limits });
        }
    }

    /// <summary>The folder dialog's top for another device with a limit: the allowed folders, or why there are none.</summary>
    /// <param name="limit">The limit for this request.</param>
    /// <returns>The allowed folders that are there, listed and offered as places.</returns>
    private JsonResult AllowedFolders(FolderLimit limit)
    {
        if (limit.Reach == FolderReach.Nowhere)
        {
            return Unlisted(string.Empty, FolderLimit.TurnedOff, limited: true);
        }

        var allowed = limit.Folders
            .Where(folder => RefusalFor(folder) is null && LocalOpen.Folder(folder) == LocalOpenStatus.Opened)
            .ToList();

        return new JsonResult(new
        {
            path = string.Empty,
            shown = string.Empty,
            crumbs = Array.Empty<FolderCrumb>(),
            parent = (string?)null,
            folders = allowed.Select(full => new
            {
                name = HistoryText.Neutralised(Path.GetFileName(Path.TrimEndingDirectorySeparator(full)) is { Length: > 0 } leaf ? leaf : full),
                full,
                shownFull = HistoryText.Neutralised(full),
                repo = LocalOpen.Entry(Path.Combine(full, ".git")) == LocalOpenStatus.Opened,
            }),
            capped = false,
            error = allowed.Count == 0 ? $"No folder other devices may browse is set, or none of them can be opened. Check Settings on {Parley.Core.MachineName.Current} itself." : null,
            places = allowed.Select(full => new FolderPlace(
                FolderPlaceKind.Allowed,
                Path.GetFileName(Path.TrimEndingDirectorySeparator(full)) is { Length: > 0 } leaf ? leaf : full,
                full)).ToList(),
            limited = true,
        });
    }

    /// <summary>The folder dialog's answer for a path it lists nothing in, saying why.</summary>
    /// <param name="wanted">The path as asked for, sent back as it is and, to be drawn, neutralised.</param>
    /// <param name="error">The sentence to show.</param>
    /// <param name="limited">Whether this request is held to the limit Settings sets for other devices.</param>
    private static JsonResult Unlisted(string wanted, string error, bool limited) =>
        new(new
        {
            path = wanted,
            shown = HistoryText.Neutralised(wanted),
            crumbs = Array.Empty<FolderCrumb>(),
            parent = (string?)null,
            folders = Array.Empty<object>(),
            capped = false,
            error,
            limited,
        });

    /// <summary>The steps of a folder's path, from its root down to it, for the dialog's trail.</summary>
    /// <param name="here">A fully qualified folder.</param>
    /// <param name="limit">The limit for this request: steps above an allowed folder are drawn and cannot be pressed.</param>
    /// <returns>Each step's name to draw, neutralised, and its folder as it is, to ask for.</returns>
    /// <remarks>
    /// Made here rather than by splitting the path in the page, because a neutralised path is not the same length as the
    /// path, so the page could not split the two alike, and every name it draws must be the neutralised one.
    /// </remarks>
    private static List<FolderCrumb> Crumbs(string here, FolderLimit limit)
    {
        var root = Path.GetPathRoot(here) ?? string.Empty;
        var steps = new List<FolderCrumb>();

        for (var at = Path.TrimEndingDirectorySeparator(here); at.Length > root.Length; at = Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(at) ?? root))
        {
            steps.Add(new FolderCrumb(HistoryText.Neutralised(Path.GetFileName(at)), at));
        }

        if (root.Length > 0)
        {
            // C:\ is drawn C:, and / as itself.
            var name = root.Length > 1 ? root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : root;
            steps.Add(new FolderCrumb(HistoryText.Neutralised(name.Length > 0 ? name : root), root));
        }

        steps.Reverse();

        if (!limit.Limits)
        {
            return steps;
        }

        // Every step above the first allowed one is shown and never offered, and its folder is not sent: the page has
        // nothing to ask for there.
        var top = steps.FindIndex(step => limit.IsTop(step.Full));

        return [.. steps.Select((step, i) => i < top || top < 0 ? new FolderCrumb(step.Name, string.Empty, Locked: true) : step)];
    }

    /// <summary>The most folders the folder dialog is sent from one directory.</summary>
    private const int FolderCap = 500;

    /// <summary>Why a path may not be looked up for the folder dialog, or null when it may.</summary>
    /// <param name="path">A path asked for, or one offered as a place.</param>
    /// <returns>The sentence to show, or null.</returns>
    /// <remarks>
    /// <para>
    /// Never looked up when it, or a link along it, leads off this machine: the lookup itself would offer the person's
    /// credentials there (<see cref="OffMachineLinks"/>).
    /// </para>
    /// <para>
    /// <b>Where a path off this machine is refused.</b> Both what is asked for and every place offered pass here before
    /// anything asks the disk about them. The folder limit for another device is judged beside it, by
    /// <see cref="FolderLimit.BrowseRefusal"/>.
    /// </para>
    /// </remarks>
    private string? RefusalFor(string path) =>
        OffMachineLinks.LeadsOffThisMachine(path) ? LocalPath.OffThisMachine : null;

    /// <summary>The places the folder dialog offers to start from: this computer, the home folder, and the folder holding
    /// this machine's agents.</summary>
    /// <returns>Each place that passes <see cref="RefusalFor"/> and is there.</returns>
    /// <remarks>
    /// <b>Repositories</b> is the deepest folder holding every agent's folder in this machine's Agents registry, which is
    /// usually where a person keeps their checkouts; it is left out when there is none, or it is a drive's root, which This
    /// computer already offers. A place is checked as a typed path is, before it is looked for, so a home folder or a
    /// registry naming another machine is never asked about. The browser adds the folder last chosen, which it remembers.
    /// </remarks>
    private List<FolderPlace> FolderPlaces()
    {
        var places = new List<FolderPlace> { new(FolderPlaceKind.Computer, "This computer", string.Empty) };

        void Offer(string kind, string name, string? folder)
        {
            if (folder is { Length: > 0 } && RefusalFor(folder) is null && LocalOpen.Entry(folder) == LocalOpenStatus.Opened)
            {
                places.Add(new FolderPlace(kind, name, folder));
            }
        }

        Offer(FolderPlaceKind.Home, "Home", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

        Offer(FolderPlaceKind.Repositories, "Repositories", FolderLimit.Repositories(directory));

        return places;
    }

    /// <summary>The longest one project's broker is waited for, so one that is down delays the grid by no more than this.</summary>
    private static readonly TimeSpan BrokerPatience = TimeSpan.FromSeconds(6);

    /// <summary>Asks every project's broker for its agents at once, and draws a line for each agent.</summary>
    /// <returns>The grid's lines the filters leave in, as a fragment the page puts in place of what it showed.</returns>
    /// <remarks>
    /// <para>
    /// <b>One answer for the whole grid, so the page can refresh it in place.</b> The grid used to be a place held for each
    /// project and filled as it answered, and the page reloaded to refresh, so every refresh drew "Reading…" first. The page
    /// now asks for this on a timer and swaps the lines only when they differ.
    /// </para>
    /// <para>
    /// Each broker is read at the same time and given <see cref="BrokerPatience"/>, so a project that is down is said and the
    /// others are drawn.
    /// </para>
    /// </remarks>
    public async Task<IActionResult> OnGetAgentTableAsync()
    {
        ScopeToTheProjectItIsIn();

        return Partial("_AgentLines", await TableAsync().ConfigureAwait(false));
    }

    private async Task<AgentTable> TableAsync()
    {
        var token = HttpContext.RequestAborted;

        // One look at the projects: which are read and whether any was left out, so the fragment says what it read.
        var look = directory.Read();
        var scoped = look.Projects.Where(project => string.IsNullOrEmpty(Scope) || Scope == project.Name.Value);

        var reads = await Task.WhenAll(scoped.Select(async project =>
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(BrokerPatience);

            try
            {
                var client = new BrokerClient(directory.ClientFor(project));
                var read = await BrokerDirectory.ReadAsync(async () =>
                    await client.RegistryAsync(limit.Token).ConfigureAwait(false))
                    .ConfigureAwait(false);

                // Who merges this project's roadmap checks (SPEC.md §5.7), marked on its row; unread, nobody is marked.
                var coordinator = read.Value is null
                    ? null
                    : await BrokerDirectory.ReadAsync(async () =>
                        await client.CoordinatorAsync(limit.Token).ConfigureAwait(false)).ConfigureAwait(false);

                return (Project: project.Name.Value, Read: read, Coordinator: coordinator?.Value,
                    CoordinatorRead: coordinator?.Reachable ?? false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                return (Project: project.Name.Value, Read: ProjectRead<IReadOnlyList<AgentRecord>>.Unreachable("Its broker did not answer in time."),
                    Coordinator: (AgentName?)null, CoordinatorRead: false);
            }
        })).ConfigureAwait(false);

        // A turn is reported to the project that asked for it alone (SPEC.md §11.6), so an agent is shown working in each
        // project it is in. With every project read, the others' rows are already here.
        var everywhere = reads.Where(read => read.Read.Value is not null).Select(read => new ProjectRows(read.Project, read.Read.Value)).ToList();

        // A stop is the agent's, so what the bar's buttons reach is decided over every project, the ones left out here too.
        if (!string.IsNullOrEmpty(Scope) && everywhere is [var one])
        {
            everywhere = [.. (await TurnsElsewhere.ReadAsync(
                directory, look.Projects.First(project => project.Name.Value == one.Project), one.Agents!, token).ConfigureAwait(false)).Projects];
        }

        var shown = reads
            .Where(read => read.Read.Value is not null)
            .Select(read => (read.Project, read.Coordinator, Agents: TurnsElsewhere.Merge(
                read.Read.Value!,
                [.. everywhere.Where(other => other.Project != read.Project).SelectMany(other => other.Agents ?? [])])))
            .ToList();

        var now = DateTimeOffset.UtcNow;

        var rows = shown
            .SelectMany(read => read.Agents
                .Where(agent => !agent.Facilitator && agent.Name.Role != "human-user")
                .Select(agent => new AgentRow(read.Project, agent, Roster.State(agent), Parley.Client.Views.Activities.Now(agent, now),
                    read.Coordinator == agent.Name)))
            .ToList();

        var lines = AgentLine.Group(rows.Where(Matches));

        // This machine's own registry, for the agents no broker lists: each is a row too, so it can be ticked and included.
        // Every name a broker listed counts, filtered out or not, so an agent a filter hides is never drawn as only this
        // machine's.
        var registered = WebCatalogue.Path(directory) is { } registry ? EnrollCommand.Registered(registry) : [];
        var listed = rows.Select(row => row.Agent.Name.Value).ToHashSet(StringComparer.Ordinal);

        var agents = AgentEverywhere.Of(
            everywhere.SelectMany(read => (read.Agents ?? []).Select(agent => new AgentIn(read.Project, agent))), InProject?.Name.Value);
        var here = InProject?.Name.Value;

        return new AgentTable(
            lines,
            [.. reads.Where(read => read.Read.Value is null).Select(read => new UnreadProject(read.Project, read.Read.Problem))],
            ByName,
            look.Problem is not null,
            [.. LocalOnly(registered, listed).Where(Matches)],
            [.. registered.Where(agent => agent.Row is null)],
            InProject?.Name.Value,
            InProject is { } inside && reads.Any(read => read.Project == inside.Name.Value && read.CoordinatorRead))
        {
            Agents = agents,
            Stops = new StopShown(
                StopNotice.Of(agents.Where(agent => here is null || agent.In.Any(at => at.Project == here)), now), Here, here),
            Drawn = Drawn,
            Tick = Tick,
        };
    }

    /// <summary>This machine's usable agents that no broker read lists, each by the name it has here.</summary>
    /// <param name="registered">This machine's registry.</param>
    /// <param name="listed">The names the brokers listed.</param>
    /// <returns>The rest.</returns>
    private static IEnumerable<LocalAgent> LocalOnly(IReadOnlyList<RegisteredAgent> registered, HashSet<string> listed) =>
        registered
            .Where(agent => agent.Row is not null && agent.Problem is null)
            .Select(agent => MachineName.TryNameHere(agent.Name, out var name) ? new LocalAgent(name, agent.Projects) : null)
            .OfType<LocalAgent>()
            .Where(agent => !listed.Contains(agent.Name.Value));

    /// <summary>Whether the filters leave in an agent only this machine knows.</summary>
    /// <remarks>It has no state, so a state filter leaves it out; a project filter keeps it only when it is included there.</remarks>
    private bool Matches(LocalAgent agent)
    {
        if (!string.IsNullOrEmpty(State))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(Scope) && !agent.Projects.Contains(Scope, StringComparer.Ordinal))
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(Q)
               || Contains(agent.Name.Value, Q.Trim()) || agent.Projects.Any(project => Contains(project, Q.Trim()));
    }

    /// <summary>Reads every project and lists every agent holding up work, with each exchange it owes.</summary>
    /// <returns>The view's cards, as a fragment the page puts in place and refreshes.</returns>
    /// <remarks>
    /// <para>
    /// <b>Stalled is the graph's rule</b> (<see cref="WorkNow.Stalled"/>), read through the graph's own reading
    /// (<see cref="WorkReading"/>), and always from every project: an agent at work in one project is not holding up what it
    /// owes in another, so the project filter narrows what is listed, never who counts as stalled.
    /// </para>
    /// <para>
    /// <b>Reading changes nothing</b>, as the graph's does, and the view offers only links and one button: every act keeps
    /// the confirmation of the page it leads to (the owner, exchange #71). The button is Close without answering, on the
    /// person's own Request, which submits the Inbox's own form for it (SPEC.md §10.2's <c>close_request</c>).
    /// </para>
    /// <para>
    /// <b>The calm cases only when asked for</b> (the owner, exchange #71): an agent waiting on somebody else, open outside
    /// Parley, left running by a node that is gone, or whose turns nobody reports, owes work that something may yet move, so it
    /// is listed only with <paramref name="calm"/> on, the switch the person's browser remembers, and drawn as calm.
    /// </para>
    /// </remarks>
    /// <param name="calm">Whether to list the calm cases too.</param>
    public async Task<IActionResult> OnGetHeldUpAsync([FromQuery] bool calm = false)
    {
        var (agents, problems, outside, now, unlisted) = await HeldUpAsync(calm).ConfigureAwait(false);

        // Opened inside a project, the scope is where the page is, not a filter the person chose, so an empty view there says
        // nothing is held up rather than that nothing matches.
        var filtered = (InProject is null && NotFoundProject is null && !string.IsNullOrEmpty(Scope)) || !string.IsNullOrWhiteSpace(Q);

        return Partial("_HeldUp", new HeldUpView(agents, problems, now, filtered, calm, unlisted, outside, NotFoundProject));
    }

    /// <summary>How many agents are holding up work, for the By state view's link to Held-up work.</summary>
    /// <returns>The link, as a fragment the page puts in place; empty when nothing is held up.</returns>
    /// <remarks>
    /// <b>Held up is the view's own count</b> (the owner, exchange #71): the agents Held-up work lists with its switch off,
    /// under the same project and search, so the link never promises more or less than the view it opens. Nothing at all is
    /// drawn when nothing is held up, so a calm deployment has nothing to read past (FR-024). Where a project, in the view or
    /// outside it, could not be read, the link's accessible name says the count may be short (lens 1, round 17 on PR 120).
    /// </remarks>
    public async Task<IActionResult> OnGetHeldCountAsync()
    {
        var (agents, problems, outside, _, unlisted) = await HeldUpAsync(calm: false).ConfigureAwait(false);
        var unread = problems.Count > 0 || outside.Count > 0 || unlisted;

        // A project no longer found has nothing of its own to count, and a link would open a view of no project.
        if (agents.Count == 0 || NotFoundProject is not null)
        {
            return Content(string.Empty, "text/html");
        }

        var query = new List<KeyValuePair<string, string?>> { new("tab", "agents") };

        if (InProject is { } inside)
        {
            query.Add(new("project", inside.Name.Value));
        }

        query.Add(new("by", "held"));

        if (InProject is null && !string.IsNullOrEmpty(Scope))
        {
            query.Add(new("scope", Scope));
        }

        if (!string.IsNullOrWhiteSpace(Q))
        {
            query.Add(new("q", Q));
        }

        return Partial("_HeldLink", new HeldUpCount(agents.Count, "/" + QueryString.Create(query), unread));
    }

    /// <summary>Reads every project and decides, by the graph's rule, who is holding up work, as the filters leave them.</summary>
    /// <param name="calm">Whether the calm cases are kept as well as the alarmed ones.</param>
    /// <returns>The agents, the projects in the view and outside it not read in full, when, and whether the list of projects
    /// left one out.</returns>
    private async Task<(List<HeldUpAgent> Agents, List<ProjectProblem> Problems, List<ProjectProblem> Outside, DateTimeOffset Now, bool Unlisted)> HeldUpAsync(bool calm)
    {
        ScopeToTheProjectItIsIn();

        // Opened inside a project that is no longer found, left out of the list or gone, the view stays that project's, as the
        // graph keeps a chosen project that was left out: widening to every project would list other projects' work under its
        // name (lens 1, pass 3 on PR 120). Only a name in the grammar is kept, so nothing else is ever drawn as one.
        if (AgentsTab && InProject is null && ProjectName.TryCreate(Request.Query["project"].ToString(), out var asked))
        {
            NotFoundProject = asked.Value;
            Scope = asked.Value;
        }

        var now = DateTimeOffset.UtcNow;
        var (inputs, unlisted) = await WorkReading.ReadAsync(directory, now, HttpContext.RequestAborted).ConfigureAwait(false);
        var q = Q?.Trim() ?? string.Empty;

        // The project filter is the graph's own: an agent is kept only when it owes work in that project, counted there.
        // A project the list of projects left out could not be read at all, so whether an agent is stopped in it is not known (FR-025); taken
        // from the look that chose what to read, never asked again.
        var agents = WorkNow.Stalled(inputs, now, string.IsNullOrEmpty(Scope) ? null : [Scope], unlisted)
            .Where(agent => calm || agent.Stalled is { Alarm: true })
            .Select(HeldUpAgent.Of)
            .Select(agent => Searched(agent, q))
            .OfType<HeldUpAgent>()
            .ToList();

        // Every project's problem counts, not only the view's: who is stalled is decided across every project an agent serves,
        // so a project outside the view that could not be read can change what the view lists.
        var all = inputs
            .Where(i => i.Problem is not null)
            .Select(i => new ProjectProblem(i.Project, i.Problem!, i.Agents is null))
            .ToList();
        bool InView(ProjectProblem p) => string.IsNullOrEmpty(Scope) || Scope == p.Project;

        return (agents, [.. all.Where(InView)], [.. all.Where(p => !InView(p))], now, unlisted);
    }

    /// <summary>An agent's card as the search leaves it, or null when it leaves nothing of it.</summary>
    /// <remarks>The search keeps every line of an agent whose name matches, else the lines whose project, conversation or ask
    /// does. The project filter was applied when the agents were chosen.</remarks>
    private static HeldUpAgent? Searched(HeldUpAgent agent, string q)
    {
        if (q.Length == 0 || agent.Agent.Posts.Any(p => Contains(p.Name, q)))
        {
            return agent;
        }

        List<HeldUpLine> lines = [.. agent.Lines.Where(l => Contains(l.Item.Project, q) || Contains(l.Item.Conversation, q) || Contains(l.Item.Whole, q))];

        return lines.Count == 0 ? null : agent with { Lines = lines };
    }

    /// <summary>Names a new project on this machine.</summary>
    /// <returns>A redirect back to the projects tab, saying what came of it.</returns>
    /// <remarks>
    /// <para>
    /// Through <see cref="ProjectCommand"/>, the one implementation <c>parley</c> and <c>parley-terminal</c> share, so
    /// the console cannot disagree with them about what a project is. Creating is not destructive, so it takes no typed
    /// name; removing and renaming stay in the terminal.
    /// </para>
    /// <para>
    /// A refusal comes back in the command's own words, as the terminal does, because a summary of "invalid" would
    /// drop the rule that was broken.
    /// </para>
    /// </remarks>
    public async Task<IActionResult> OnPostCreateAsync()
    {
        var manifest = directory.ManifestPath;

        if (!ProjectName.TryCreate(NewProject, out var name))
        {
            Refused = true;
            Outcome = $"{NewProject} is not a name a project can have. Nothing has been created.";
        }
        else if (manifest is null)
        {
            Refused = true;
            Outcome = "This console cannot name a project.";
        }
        else
        {
            var said = new StringWriter();
            var complained = new StringWriter();
            var description = string.IsNullOrWhiteSpace(NewDescription) ? null : NewDescription.Trim();

            var code = await ProjectCommand.RunAsync(
                ["add", name.Value], manifest, new ProjectFields(description), said, complained,
                cancellationToken: HttpContext.RequestAborted).ConfigureAwait(false);

            Refused = code != 0;
            Outcome = code == 0
                ? $"Created {name.Value}. The broker starts it within seconds."
                : string.Join(' ', complained.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(line => line.Trim()));
        }

        return RedirectToPage("/Index");
    }

    /// <summary>The project whose coordinator the Agents grid's Coordinator column changes.</summary>
    [BindProperty, FromForm]
    public string? CoordinatorProject { get; set; }

    /// <summary>The agent a click in the Coordinator column names, when it was not the coordinator.</summary>
    [BindProperty, FromForm]
    public string? Coordinate { get; set; }

    /// <summary>The agent a click in the Coordinator column stops being coordinator, when it was.</summary>
    [BindProperty, FromForm]
    public string? Uncoordinate { get; set; }

    /// <summary>Names or clears the project's coordinator from the Coordinator column of its Agents grid.</summary>
    /// <returns>The project's Agents grid again, saying what happened.</returns>
    /// <remarks>
    /// <para>
    /// <b>One click, as the person asked</b> (the owner's request, 2026-12-03): the coordinator is the project's, so it is chosen
    /// in the project's list of agents. Not destructive: it changes who is sent a roadmap check's answers to merge and gives
    /// the agent nothing it may do (SPEC.md §5.7), and a second click undoes it. The column's heading and each cell's label
    /// say what a click does before it is clicked.
    /// </para>
    /// <para>
    /// The cell says which way it goes (<see cref="Coordinate"/> or <see cref="Uncoordinate"/>) rather than toggling what the
    /// broker holds, so a page drawn before somebody else changed it cannot turn a click into the opposite act.
    /// </para>
    /// </remarks>
    public async Task<IActionResult> OnPostCoordinatorAsync()
    {
        var project = directory.Find(CoordinatorProject);

        if (project is null)
        {
            Refused = true;
            Outcome = "That project is not on this machine. Nothing changed.";

            return RedirectToPage("/Index", new { tab = "agents" });
        }

        var naming = Coordinate is { Length: > 0 };
        var subject = naming ? Coordinate : Uncoordinate;

        if (!AgentName.TryCreate(subject, out var agent))
        {
            Refused = true;
            // Not repeated back: it is whatever the form carried, of any length.
            Outcome = "That is not a name an agent can have. Nothing changed.";
        }
        else
        {
            var broker = new BrokerClient(directory.ClientFor(project));
            var token = HttpContext.RequestAborted;

            var read = await BrokerDirectory.ReadAsync(async () => naming
                ? await CoordinatorActs.NameAsync(broker, agent, token).ConfigureAwait(false)
                : await CoordinatorActs.ClearAsync(broker, agent, token).ConfigureAwait(false)).ConfigureAwait(false);

            (Outcome, Refused) = read.Reachable ? read.Value : (read.Problem ?? "Its broker did not answer. Nothing changed.", true);
        }

        return RedirectToPage("/Index", new
        {
            tab = "agents",
            project = project.Name.Value,
            q = string.IsNullOrEmpty(Q) ? null : Q,
            state = string.IsNullOrEmpty(State) ? null : State,
            by = string.IsNullOrEmpty(By) ? null : By,
        });
    }
}
