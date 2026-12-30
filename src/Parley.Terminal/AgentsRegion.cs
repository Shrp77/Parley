using Parley.Client.Rendering;
using Parley.Client.Seating;
using Parley.Client.Views;
using Parley.Configuration;
using Parley.Core;
using Terminal.Gui.Drawing;
using Terminal.Gui.Views;

namespace Parley.Terminal;

/// <summary>
/// Who is in the selected project: what its broker's registry holds, and what its catalogue says
/// this machine could start.
/// </summary>
/// <remarks>
/// <para>
/// <b>Two sources, one list, and every difference between them said in words.</b> The registry
/// holds agents that have registered themselves (SPEC.md §12.3) and the catalogue holds what a
/// node may start; they are not the same set and the places they differ are the interesting ones.
/// An agent just added from this surface is in the catalogue and not yet in the registry, and an
/// agent in the registry but not this catalogue is §17 question 13's misleading <c>startable</c>,
/// which this list makes visible.
/// </para>
/// <para>
/// The state of a row present in both comes from <see cref="Roster.State"/> rather than from a
/// word chosen here. Two surfaces deriving presence separately is how they come to disagree about
/// who was available to ask, which SC-005 forbids, and the shared derivation is most of the reason
/// <c>Parley.Client</c> exists.
/// </para>
/// <para>
/// <b>Startable is not absent.</b> An agent nobody is running, on a machine whose node is
/// connected, can be started by that node when a question arrives; an agent whose machine is
/// unreachable cannot. Both look like "not here" and only one of them means a peer cannot be
/// asked, so the words are kept apart.
/// </para>
/// </remarks>
internal sealed class AgentsRegion : FrameView
{
    /// <summary>What this region is called, in the status line and to a test.</summary>
    internal const string RegionTitle = "Agents";

    /// <summary>An agent this machine could start that has never registered itself.</summary>
    /// <remarks>
    /// The state of a row only the catalogue knows. The heading a person reads comes from
    /// <see cref="Standing"/>, which holds the wording.
    /// </remarks>
    internal const string CataloguedOnly = "catalogued, not yet registered";

    /// <summary>An agent the registry holds that this project's catalogue does not name.</summary>
    internal const string NotCatalogued = "not in this catalogue";

    /// <summary>What a row says of an entry in this machine's registry that cannot be used, before why.</summary>
    internal const string Unusable = "this machine cannot use its entry";

    /// <summary>A person holding a seat rather than an agent.</summary>
    internal const string Seated = "seat";

    /// <summary>The heading the seats are grouped under.</summary>
    /// <remarks>
    /// Their own group rather than a state they share with software. A seat is a person, and filing
    /// one under a state a process can be in would answer a different question from the one being
    /// asked. No standing is quoted here on purpose: <c>SurfaceAgreementTests</c> forbids either
    /// surface writing one as a literal, and it does not read a comment differently from code —
    /// which is what makes it a check rather than a habit.
    /// </remarks>
    internal const string Seats = "you — the person, not an agent";

    /// <summary>What is shown before anything has been read.</summary>
    internal const string Nothing =
        "No agent is registered in this project and its catalogue names none. Press Alt+a to make a "
        + "repository on this machine one.";

    private readonly GuardedList _list = Lists.Filling(Colours.Agents);

    private List<AgentRow> _rows = [];
    private List<AgentStanding> _standing = [];

    /// <summary>
    /// What each drawn line is: an agent, or a heading and no agent.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A map rather than an offset.</b> Grouping puts a heading above each set of agents, so the
    /// distance between a line and its agent is not constant, and an offset would name the agent above
    /// the one highlighted. In this region that is the difference between retiring the right agent
    /// and the wrong one.
    /// </para>
    /// <para>
    /// Null for a heading and for a broker's complaint, which is what makes both unselectable
    /// without a second list of exceptions to keep in step.
    /// </para>
    /// </remarks>
    private List<AgentRow?> _at = [];

    /// <summary>What colour each drawn line earns when it is a heading, null when it is not.</summary>
    /// <remarks>
    /// <b>A heading takes the colour of the state it names.</b> Two states a person has to tell apart
    /// must not be the same colour (<c>ColourSaysNothingNewTests</c>), and the state is also written
    /// out in words, so it survives the colour being stripped.
    /// </remarks>
    private List<Color?> _tone = [];

    /// <summary>What is happening to each agent right now, by role, while something is working on it.</summary>
    /// <remarks>
    /// <b>On the agent's own row.</b> Enrolling several agents starts and waits for each in turn. The
    /// row is where somebody is already looking for an agent's state, so progress goes there, and the
    /// message line is left for what went wrong.
    /// </remarks>
    private readonly Dictionary<string, string> _activity = new(StringComparer.Ordinal);
    private readonly Lock _activityGate = new();
    private string? _problem;
    private string? _project;

    /// <summary>Held while the rows are built and swapped, so a key pressed during a read never draws older ticks or rows over newer ones.</summary>
    /// <remarks>Never taken by the drawing thread's draw, which takes only the list's own guard.</remarks>
    private readonly Lock _showing = new();

    /// <summary>The agents that are ticked, by the name on their row, in the project shown. Replaced whole, never changed.</summary>
    private HashSet<string> _ticks = new(StringComparer.Ordinal);

    internal AgentsRegion()
    {
        HotKeySpecifier = Plain.NoHotKey;
        Title = RegionTitle;
        CanFocus = true;
        SetScheme(Colours.Region(Colours.Agents));
        Add(_list);
        Lists.Tint(_list, Tint);

        // Headings and a broker's complaint are lines with no agent behind them, and the map says
        // which those are. Read through the same field `Selected` reads, so the cursor can never
        // rest somewhere this region would answer null for.
        _list.Skip = row => row >= 0 && row < _at.Count && _at[row] is null;
    }

    /// <summary>The rows as drawn, in order.</summary>
    internal IReadOnlyList<AgentRow> Rows => _rows;

    /// <summary>The registry behind those rows, as it was last read.</summary>
    /// <remarks>
    /// <b>Kept because a row is what a person reads and not what a decision may be made from.</b> A
    /// row's ownership cell is a sentence — <c>"not stated"</c> where an agent has said nothing — so
    /// anything acting on the line itself has to ask the record, or it ends up writing the words
    /// <c>not stated</c> into somebody's launch configuration. Held as one reference and replaced
    /// wholesale for the reason <c>GuardedList</c> exists: a reader sees the rows as they were or as
    /// they now are, never a half-swapped pair.
    /// </remarks>
    internal IReadOnlyList<AgentRecord> Registry { get; private set; } = [];

    /// <summary>Every agent as every project that could be read has it.</summary>
    /// <remarks>Set by the surface with <see cref="Holds"/>, from the same read: one process serves an agent in all its projects, so
    /// what may be done to it is decided from all of them (SPEC.md §14).</remarks>
    internal IReadOnlyList<AgentEverywhere> Everywhere { get; set; } = [];

    /// <summary>Puts the cursor on an agent, if it is listed.</summary>
    /// <param name="name">The agent's whole name.</param>
    internal void Pick(string name)
    {
        var at = _at.FindIndex(row => string.Equals(row?.Name, name, StringComparison.Ordinal));

        if (at >= 0)
        {
            _list.SelectedItem = at;
        }
    }

    /// <summary>The agents that are ticked, in the order drawn.</summary>
    internal IReadOnlyList<AgentEverywhere> Ticked => [.. _rows.Where(row => _ticks.Contains(row.Name)).Select(Of).OfType<AgentEverywhere>()];

    /// <summary>Every agent on this list that can be ticked, in the order drawn: not a person, and not an entry that cannot be used.</summary>
    internal IReadOnlyList<AgentEverywhere> Tickable => [.. _rows.Select(Of).OfType<AgentEverywhere>()];

    /// <summary>The agent under the cursor, as every project has it, or null.</summary>
    internal AgentEverywhere? SelectedEverywhere => Selected is { } row ? Of(row) : null;

    /// <summary>Whether the agent under the cursor is ticked.</summary>
    internal bool SelectedTicked => Selected is { } row && _ticks.Contains(row.Name);

    /// <summary>Ticks exactly the agents chosen and draws the boxes again.</summary>
    /// <param name="which">Whether an agent is to be ticked.</param>
    /// <param name="catalogue">What this machine can start now.</param>
    internal void Tick(Func<AgentEverywhere, bool> which, NodeCatalogue catalogue)
    {
        ArgumentNullException.ThrowIfNull(which);

        lock (_showing)
        {
            _ticks = [.. _rows.Where(row => Of(row) is { } agent && which(agent)).Select(row => row.Name)];
            Redraw(catalogue);
        }
    }

    /// <summary>Ticks the agent under the cursor, or takes its tick off.</summary>
    /// <param name="catalogue">What this machine can start now.</param>
    internal void ToggleSelected(NodeCatalogue catalogue)
    {
        lock (_showing)
        {
            if (Selected is { } row && Of(row) is not null)
            {
                _ticks = [.. _ticks.Contains(row.Name) ? _ticks.Where(name => name != row.Name) : _ticks.Append(row.Name)];
                Redraw(catalogue);
            }
        }
    }

    /// <summary>A row's agent, as every project has it; from this project's row alone where no read of them all has it.</summary>
    /// <param name="row">The row.</param>
    /// <returns>The agent, or null for a person and for an entry that cannot be used.</returns>
    private AgentEverywhere? Of(AgentRow row)
    {
        if (row.Seat || (!AgentName.TryCreate(row.Name, out var name) && !MachineName.TryNameHere(row.Name, out name)))
        {
            return null;
        }

        if (Registry.FirstOrDefault(agent => agent.Name.Value == row.Name) is not { } record)
        {
            // Known to this machine alone, so it never ran, unless the project could not be read. An entry that cannot be used has no standing.
            return _problem is null && _standing.Any(standing => standing.Name == row.Name) ? new AgentEverywhere(name, []) : null;
        }

        // Retired here is retired to this project, whatever another one says of it.
        if (record.Status == AgentStatus.Retired)
        {
            return new AgentEverywhere(name, []) { Retired = true };
        }

        return Anywhere(record) ?? new AgentEverywhere(name, [new AgentIn(_project ?? string.Empty, record)]);
    }

    private AgentEverywhere? Anywhere(AgentRecord record) => Everywhere.FirstOrDefault(agent => agent.Is(record));

    /// <summary>What is said above the rows while an agent is being added, or null when none is.</summary>
    internal string? Enrolling { get; set; }

    /// <summary>Every machine and reason Claude cannot take turns for, among the agents of every project (feature 049): a
    /// sign-in is a machine's, so each project's view shows the same lines.</summary>
    /// <remarks>Set by the surface from its read of every project (<see cref="RunnerReading"/>), before <see cref="Show"/>
    /// draws it: one line each above the rows, as the console's banner, saying the key that opens what to do.</remarks>
    internal IReadOnlyList<WorkHold> Holds { get; set; } = [];

    /// <summary>Every move of a repository that stands (feature 067), in every project: the folder is the machine's.</summary>
    /// <remarks>Set with <see cref="Holds"/>. A line above the rows says one only while the person has something to do for it; the
    /// agent's own row always does.</remarks>
    internal IReadOnlyList<RepositoryMove> Moves { get; set; } = [];

    /// <summary>The move of the agent under the cursor, or null.</summary>
    internal RepositoryMove? SelectedMove => Selected is { } row ? MoveOf(row) : null;

    private RepositoryMove? MoveOf(AgentRow row) =>
        _project is { } project ? Moves.FirstOrDefault(move => move.Is(project, row.Name)) : null;

    /// <summary>The key for what to do when Claude cannot take turns, which the line names: <c>l</c>, as in log in.</summary>
    internal const char SignInKey = 'l';

    /// <summary>The line above the rows for one machine and reason.</summary>
    /// <param name="hold">The banner.</param>
    /// <returns><c>! Claude is signed out on devbox: billing can't take a turn. … What to do (Alt+l)</c>.</returns>
    private static string BannerLine(WorkHold hold)
    {
        ArgumentNullException.ThrowIfNull(hold);

        return Safe.Text($"! {hold.Title}: {hold.Body(PersonClock.Here)} {hold.Act} (Alt+{SignInKey})");
    }

    /// <summary>Whichever row the person is on, or null when they are on a heading.</summary>
    /// <remarks>
    /// Read through <see cref="_at"/> rather than by arithmetic. Headings and a broker's complaint
    /// are lines with no agent behind them, so "which agent is highlighted" has a null answer for
    /// some lines and no amount of index maths makes it otherwise.
    /// </remarks>
    internal AgentRow? Selected =>
        _list.SelectedItem is { } at && at >= 0 && at < _at.Count ? _at[at] : null;

    /// <summary>The list, so a test can pick a row by its text.</summary>
    internal ListView List => _list;

    /// <summary>Shows what is happening to one agent, on its row, and redraws.</summary>
    /// <param name="role">The agent's role.</param>
    /// <param name="activity">A few words, or null to take it off the row.</param>
    /// <param name="catalogue">What this machine can start now, read again because an agent being enrolled was
    /// not in it when the rows were last drawn.</param>
    internal void Activity(string role, string? activity, NodeCatalogue catalogue)
    {
        ArgumentNullException.ThrowIfNull(role);
        ArgumentNullException.ThrowIfNull(catalogue);

        lock (_activityGate)
        {
            if (activity is null)
            {
                _ = _activity.Remove(role);
            }
            else
            {
                _activity[role] = activity;
            }
        }

        Redraw(catalogue);
    }

    /// <summary>Draws the rows last shown again, with what is said above and on them as it stands now.</summary>
    /// <param name="catalogue">What this machine can start now.</param>
    internal void Redraw(NodeCatalogue catalogue)
    {
        lock (_showing)
        {
            Show(Registry, catalogue, _problem, _project);
        }
    }

    /// <summary>Takes every activity off the rows, once whatever was working has finished.</summary>
    /// <remarks>
    /// Not redrawn here: the caller reads the registry again next, and that draw is the one that says where
    /// each agent now stands.
    /// </remarks>
    internal void ClearActivity()
    {
        lock (_activityGate)
        {
            _activity.Clear();
        }
    }

    /// <summary>What is happening to an agent now, or null.</summary>
    /// <param name="role">The agent's role.</param>
    /// <returns>The words on its row.</returns>
    private string? ActivityOf(string role)
    {
        lock (_activityGate)
        {
            return _activity.TryGetValue(role, out var doing) ? doing : null;
        }
    }

    /// <summary>
    /// Joins a registry to a catalogue, keyed by agent name.
    /// </summary>
    /// <param name="registry">What the broker said, or null when it could not be asked.</param>
    /// <param name="catalogue">What this machine can start.</param>
    /// <param name="project">Which project is asking, which decides what each identity is called.</param>
    /// <returns>One row per name in either, and one per registry entry that cannot be used, ordered by name.</returns>
    /// <remarks>
    /// A registry entry that cannot be used, a name that is not a well-formed role among them, still gets a row, named by
    /// its identity and saying why. Dropping it would hide a hand-edited file's mistake in the one place somebody would
    /// look for it, and the node will refuse to start it for the same reason.
    /// </remarks>
    internal static IReadOnlyList<AgentRow> Join(
        IReadOnlyList<AgentRecord>? registry,
        NodeCatalogue catalogue,
        string? project = null)
    {
        ArgumentNullException.ThrowIfNull(catalogue);

        var rows = new List<AgentRow>();

        // What this machine can start for this project, which the repositories decide. The catalogue is
        // keyed by identity, and a role is what one project calls an agent.
        var catalogued = new HashSet<string>(catalogue.Announceable(project).Names, StringComparer.Ordinal);

        foreach (var agent in registry ?? [])
        {
            var seat = string.Equals(agent.Adapter, Seat.Adapter, StringComparison.Ordinal);
            var state = seat ? Seated : Roster.State(agent);

            // The catalogued set holds roles for this project, so the role is compared and the machine
            // checked beside it.
            if (!seat
                && !(catalogued.Contains(agent.Name.Role)
                     && string.Equals(agent.Name.Machine, NodeCatalogue.Machine, StringComparison.Ordinal)))
            {
                state = $"{state}, {NotCatalogued}";
            }

            // Every value here was written by somebody else: the name and the workspace by the
            // agent's own adapter, the ownership line by whoever wrote its launch configuration.
            // Neutralised as it enters the row rather than as it is drawn, because the row is what
            // the withdrawal dialog quotes back at the person about to purge it.
            rows.Add(new AgentRow(
                Safe.Text(agent.Name.Value),
                state,
                agent.Tier.ToString().ToLowerInvariant(),
                (Roster.HasStatedWhatItOwns(agent) ? Safe.Text(agent.Owns) : "not stated")
                    + Roster.PendingMark(agent),
                Safe.Text(agent.Workspace ?? "—"),
                seat));
        }

        // What is registered *here*, so a catalogued checkout is not listed a second time beside its own
        // registration. By identity first, because a repository renamed since it registered answers to a new
        // role while the broker still holds the old one until it attaches; by role for a registration that
        // presented no identity.
        var here = (registry ?? [])
            .Where(a => string.Equals(a.Name.Machine, NodeCatalogue.Machine, StringComparison.Ordinal))
            .ToList();

        var registered = new HashSet<string>(here.Select(a => a.Name.Role), StringComparer.Ordinal);
        var registeredIdentities = new HashSet<AgentIdentity>(here.Where(a => a.Identity.Known).Select(a => a.Identity));

        foreach (var role in catalogued.Where(role => !registered.Contains(role)))
        {
            // A catalogue holds roles, so the machine has to be put back before this is a name; the
            // workspace is where the agent would actually run.
            var workspace = catalogue.TryResolve(role, project, out var identity, out _)
                ? catalogue.WorkspaceFor(identity)
                : null;

            if (identity.Known && registeredIdentities.Contains(identity))
            {
                continue;
            }

            rows.Add(new AgentRow(
                Safe.Text(role),
                CataloguedOnly,
                "—",
                "not stated",
                Safe.Text(workspace ?? "—"),
                Seat: false));
        }

        // **An entry this machine cannot use is a row, named by its identity and saying why** (feature 034). A bad name,
        // an entry not yet moved or a hand edit offers nothing to any project, and leaving it out would hide the mistake in
        // the one place somebody would look for the agent. Its name is not shown: it is the part a hand edit got wrong, and
        // the problem names the field without repeating its value.
        foreach (var unusable in catalogue.Announceable(project).Unread)
        {
            rows.Add(new AgentRow(
                unusable.Identity.ToString(),
                $"{Unusable}: {Safe.Text(unusable.Problem ?? "it cannot be read")}",
                "—",
                "not stated",
                Safe.Text(unusable.Workspace ?? "—"),
                Seat: false));
        }

        // A key that is not an identity has nothing else to name it by, so it is shown as it is, neutralised.
        foreach (var key in catalogue.Unreadable)
        {
            rows.Add(new AgentRow(
                Safe.Text(key),
                $"{Unusable}: its key is not an identity",
                "—",
                "not stated",
                "—",
                Seat: false));
        }

        return [.. rows.OrderBy(row => row.Name, StringComparer.Ordinal)];
    }

    /// <summary>Draws a project's agents.</summary>
    /// <param name="registry">What the broker said, or null when it could not be asked.</param>
    /// <param name="catalogue">What this project's catalogue names.</param>
    /// <param name="problem">Why the broker could not be asked, or null when it could.</param>
    /// <param name="project">Which project is being shown, which decides what names this machine can start.</param>
    internal void Show(
        IReadOnlyList<AgentRecord>? registry,
        NodeCatalogue catalogue,
        string? problem,
        string? project = null)
    {
        lock (_showing)
        {
            ShowLocked(registry, catalogue, problem, project);
        }
    }

    private void ShowLocked(IReadOnlyList<AgentRecord>? registry, NodeCatalogue catalogue, string? problem, string? project)
    {
        var keep = Selected?.Name;

        // Built into locals and swapped in together. Assigned to the fields as they are computed,
        // a draw landing between two of them would colour this list from one registry while
        // reading its rows from another -- and `Selected` would name an agent by an offset
        // belonging to the previous read, which in this region is what a purge acts on.
        // **Parley is not an agent, so it is not on this pane** (SPEC.md principle 2.11, FR-005). Left out here, once,
        // rather than at each reader: the rows, the standings, the names offered as recipients and every action on a
        // row are all built from this, and a row for Parley would offer it retire, purge, instruct and "ask what it
        // owns" — each of which the broker refuses. It is shown where it acts: as the sender of its questions, and in
        // the ownership review. The filter comes before the rows are joined, so it is absent from them too.
        // One stopped in another project is stopped: its node starts it for none (SPEC.md §14).
        registry = registry?.Where(record => !record.Facilitator)
            .Select(record => !record.Stopped && record.Status != AgentStatus.Retired && Anywhere(record) is { Stopped: true } elsewhere
                ? record with { HeldUtc = elsewhere.StoppedUtc, HeldFor = HoldReason.Person }
                : record)
            .ToList();

        var rows = Join(registry, catalogue, project);

        // Ticks are for the project shown, and a broker that did not answer takes none away.
        if (!string.Equals(_project, project, StringComparison.Ordinal))
        {
            _ticks = new HashSet<string>(StringComparer.Ordinal);
        }
        else if (registry is not null)
        {
            _ticks = [.. rows.Select(row => row.Name).Where(_ticks.Contains)];
        }

        Registry = registry ?? [];
        _problem = problem;
        _project = project;

        var standing = Standing.Join(
            registry,
            new HashSet<string>(catalogue.Announceable(project).Names, StringComparer.Ordinal),
            Seat.Adapter,
            NodeCatalogue.Machine);

        var lines = new List<string>();
        var map = new List<AgentRow?>();
        var tone = new List<Color?>();

        if (problem is not null)
        {
            // Both, rather than one or the other. The catalogue is still true when the broker is
            // not answering, and saying only "not answering" would hide the half of the picture
            // this machine can still see.
            lines.Add(Safe.Text(problem));
            map.Add(null);
            tone.Add(Colours.Bad);
        }

        // **Claude cannot take turns on a machine** (feature 049): said above everything, in the colour of bad news, until
        // the agents can work. A line, not a row: nothing is done to a machine from here but what its key opens.
        foreach (var hold in Holds)
        {
            lines.Add(BannerLine(hold));
            map.Add(null);
            tone.Add(Colours.Bad);
        }

        // A repository being moved, only while the person has something to do for it: good news once the folder may be moved.
        foreach (var move in Moves.Where(Client.Views.Moves.NeedsThePerson))
        {
            lines.Add(Safe.Text($"{Client.Views.Moves.BannerTitle(move)}. {MoveView.Heading} (Alt+{SignInKey})"));
            map.Add(null);
            tone.Add(Client.Views.Moves.CanMove(move) ? Colours.Good : Colours.Warn);
        }

        // **An agent being added is on this pane while it is added.** A line above the rows, not a row: it has no
        // name the broker knows yet, so nothing can be done to it, and it is gone as soon as the add is over.
        if (Enrolling is { } enrolling)
        {
            lines.Add(Safe.Text(enrolling));
            map.Add(null);
            tone.Add(Colours.Warn);
        }

        if (rows.Count == 0)
        {
            if (problem is null && Enrolling is null)
            {
                lines.Add(Nothing);
                map.Add(null);
                tone.Add(null);
            }
        }
        else
        {
            foreach (var group in Grouped(rows, standing))
            {
                lines.Add(group.Heading);
                map.Add(null);
                tone.Add(Shade(group.Rows[0], standing));

                foreach (var row in group.Rows)
                {
                    lines.Add(Line(row, registry is not null && standing.Any(one => one.Name == row.Name)) + Doing(row));
                    map.Add(row);
                    tone.Add(null);
                }
            }
        }

        // The selection follows the agent rather than the position. A refresh that moved somebody's
        // highlight onto a different agent is how a destructive action gets taken against the wrong
        // one, and this region is where the destructive actions are.
        //
        // Grouping makes that matter more rather than less: an agent whose state changes moves to a
        // different group, so its line number changes for a reason that has nothing to do with the
        // person's cursor.
        var at = keep is null ? -1 : map.FindIndex(row => row?.Name == keep);

        // The map goes in with the rows, under the list's guard. A moment where one has been
        // swapped and the other has not is a moment where this region names the wrong agent.
        _list.Replace(
            [.. lines],
            at >= 0 ? at : map.FindIndex(row => row is not null) is var first && first >= 0 ? first : null,
            also: () =>
            {
                _rows = [.. rows];
                _standing = [.. standing];
                _at = map;
                _tone = tone;
            });
    }

    /// <summary>One heading and the agents under it.</summary>
    /// <param name="Heading">What the group is called.</param>
    /// <param name="Rows">Its agents, alphabetically.</param>
    internal sealed record AgentGroup(string Heading, IReadOnlyList<AgentRow> Rows);

    /// <summary>Groups agents by where they stand, seats first.</summary>
    /// <param name="rows">Every agent.</param>
    /// <param name="standings">What the shared derivation says about each.</param>
    /// <returns>The groups, in the order they are drawn.</returns>
    /// <remarks>
    /// <para>
    /// <b>The state is the heading, not part of the row.</b> In the half-width pane a project view
    /// gives this region, a long agent name and a long standing together are over the width, so the
    /// standing would be the fact cut off. Said once above a group, it is always readable, and the
    /// rows below it are short enough to be scanned.
    /// </para>
    /// <para>
    /// <b>Seats first, and their own group.</b> A seat is a person rather than an agent, so
    /// grouping it under a state it shares with software would answer a different question from
    /// the one being asked. It is also what somebody looks for first, being their own.
    /// </para>
    /// <para>
    /// The remaining groups are ordered by how much they ask of the reader: what is running, what
    /// could be, what will not be, and what is retired. Alphabetical within a group,
    /// because the order of two agents in the same state carries no information and a stable order
    /// is what lets an eye return to where it was.
    /// </para>
    /// </remarks>
    internal static IReadOnlyList<AgentGroup> Grouped(
        IReadOnlyList<AgentRow> rows,
        IReadOnlyList<AgentStanding> standings)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(standings);

        var groups = rows
            .GroupBy(row => Heading(row, standings.FirstOrDefault(s => s.Name == row.Name)))
            .Select(group => new AgentGroup(
                group.Key,
                [.. group.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase)]))
            .ToList();

        return [.. groups.OrderBy(group => Rank(group.Heading)).ThenBy(
            group => group.Heading, StringComparer.Ordinal)];
    }

    /// <summary>Which group one agent belongs in.</summary>
    /// <param name="row">The agent.</param>
    /// <param name="standing">What the shared derivation says about it, when it says anything.</param>
    /// <returns>The heading.</returns>
    /// <remarks>
    /// A seat is filed by whether it can be taken rather than by a state software can be in, and
    /// everything else takes the shared derivation's own phrase — so a reworded standing moves its
    /// group rather than quietly growing a second one beside it.
    /// </remarks>
    private static string Heading(AgentRow row, AgentStanding? standing) =>
        row.Seat
            ? Seats
            : standing?.Standing ?? row.State;

    /// <summary>What colour a group's heading earns from the state it names.</summary>
    /// <param name="first">Any agent in the group; they all stand in the same place.</param>
    /// <param name="standings">What the shared derivation says about each agent.</param>
    /// <returns>The colour, or null when the state earns none.</returns>
    /// <remarks>
    /// Read from the typed standing rather than from the heading's words, for the reason the row
    /// colours were: these facts arrive as booleans, and matching the words back out would be a
    /// second derivation of something the shared one already decided.
    /// </remarks>
    private static Color? Shade(AgentRow first, IReadOnlyList<AgentStanding> standings)
    {
        var standing = standings.FirstOrDefault(s => s.Name == first.Name);

        return standing is null ? null
            : standing.Seat ? Colours.Seated
            : standing.Retired ? Colours.Bad
            : standing.Held || standing.Standing == Standing.Moving ? Colours.Warn
            : standing.Standing == Standing.Stopped ? Colours.Quiet
            : standing.Running ? Colours.Good
            : standing.StartableHere ? Colours.Warn
            : Colours.Quiet;
    }

    /// <summary>Where a group sits in the order.</summary>
    /// <param name="heading">The group's name.</param>
    /// <returns>Its rank, lower first.</returns>
    /// <remarks>
    /// Matched against the shared derivation's own phrases rather than re-deriving the state, so a
    /// reworded standing moves its group rather than silently falling to the end. Anything
    /// unrecognised sorts between "can be started" and "retired", which is where a state nobody has
    /// ranked yet is least misleading.
    /// </remarks>
    private static int Rank(string heading) => heading switch
    {
        Seats => 0,
        Standing.Working => 1,
        Standing.StoppedRefused => 1,
        Standing.Moving => 1,
        Standing.Stopping => 1,
        MemoryHolds.Reason => 1,
        RunnerHolds.SignedOutReason or RunnerHolds.OutOfCreditReason or RunnerHolds.UsageLimitReason => 1,
        Standing.Ready => 2,
        Standing.Running => 2,
        Standing.NeverRun => 3,
        Standing.Idle => 4,
        Standing.Stopped => 4,
        Standing.OnlyWhenOpened => 6,
        Standing.NoMachine => 7,
        Standing.NeverRunStuck => 8,
        Standing.Retired => 10,
        _ when SetupReasons.Contains(heading) => 1,
        _ => 5,
    };

    private static readonly HashSet<string> SetupReasons =
        new(Enum.GetValues<SetupProblemKind>().Select(SetupHolds.Reason), StringComparer.Ordinal);

    /// <summary>How one row reads.</summary>
    /// <param name="row">The row.</param>
    /// <param name="known">Whether it is an agent that can be ticked.</param>
    /// <returns>The line: the agent's name, indented under its group.</returns>
    /// <remarks>
    /// <para>
    /// <b>Its box and its name, and nothing else.</b> A person has no box, nor has an entry that cannot be used: nothing can be done
    /// to either together with others. The standing is the group's heading, and the ownership
    /// line and workspace are on the agent's own screen rather than crushed into a list in a pane
    /// half a screen wide.
    /// </para>
    /// <para>
    /// Indented by two, so a heading sits at column zero and an agent does not. That is the same
    /// rule the transcript uses to tell a header from a payload, and it survives colour being
    /// stripped — which is what makes it a rule rather than a decoration.
    /// </para>
    /// </remarks>
    private string Line(AgentRow row, bool known) =>
        "  " + (row.Seat || !known ? string.Empty : _ticks.Contains(row.Name) ? "[x] " : "[ ] ") + row.Name + (Coordinator is { } coordinator && string.Equals(coordinator.Value, row.Name, StringComparison.Ordinal)
            ? CoordinatorMark
            : string.Empty);

    /// <summary>What follows the name of the project's coordinator on its row (SPEC.md §5.7).</summary>
    internal const string CoordinatorMark = "  · coordinator";

    /// <summary>The project's coordinator, marked on its row, or null when none is named or it could not be read.</summary>
    /// <remarks>Set by the surface with each read of the project, before <see cref="Show"/> draws it.</remarks>
    internal AgentName? Coordinator { get; set; }

    /// <summary>What is happening to a row's agent, as it is appended to the row, or nothing.</summary>
    /// <param name="row">The row.</param>
    /// <returns><c>  — registering (7s of 30s)</c>, or empty.</returns>
    /// <remarks>
    /// Keyed by role, because an agent being enrolled is a catalogue row named by its role and an agent that
    /// has registered is a registry row named <c>role@machine</c> -- and it moves from one to the other in the
    /// middle of being watched.
    /// </remarks>
    private string Doing(AgentRow row)
    {
        var at = row.Name.IndexOf('@', StringComparison.Ordinal);
        var role = at < 0 ? row.Name : row.Name[..at];

        if (ActivityOf(role) is { } doing)
        {
            return $"  — {Safe.Text(doing)}";
        }

        // How long, on the row, because the heading already says what.
        var record = Registry.FirstOrDefault(record => record.Name.Value == row.Name);
        var turns = record?.Turns;

        // A person is moving its repository: whether its folder may be moved yet comes before anything else about it.
        if (MoveOf(row) is { } move)
        {
            return "  — " + Safe.Text(Client.Views.Moves.InALine(move));
        }

        // Under its own heading, and why it could not run otherwise is no news while the person keeps it stopped.
        if (record is { Stopped: true, Unsupervised: false, OpenOutside: false } && turns is not { RunningSince: not null })
        {
            return string.Empty;
        }

        // Its runner cannot take turns (feature 049): the reason, by the one rule every surface uses, after a running turn.
        if (turns is not { RunningSince: not null } && record is not null && RunnerHolds.HeldBy(record) is { } held)
        {
            return "  — " + Safe.Text(RunnerHolds.State(held, PersonClock.Here));
        }

        // Its checkout is not set up (feature 065): the reason, and what waits, as its banner counts it.
        if (record is not null && SetupHolds.HeldBy(record) is { } setup)
        {
            var owes = Holds.SelectMany(hold => hold.Agents).FirstOrDefault(agent => agent.Name == row.Name)?.Owes ?? 0;

            return "  — " + Safe.Text(SetupHolds.Reason(setup.Kind)
                + (owes > 0 ? $" · owes {owes.ToString(System.Globalization.CultureInfo.InvariantCulture)}" : string.Empty));
        }

        if (record is not null && MemoryHolds.HeldBy(record) is { } wait)
        {
            // Under its own heading that already says what; one open outside Parley stands under another.
            var state = MemoryHolds.State(wait);

            return "  — " + Safe.Text($"{(record.OpenOutside ? state : state[(MemoryHolds.Reason.Length + 1)..])}. {MemoryHolds.Amounts(wait)}");
        }

        return turns switch
        {
            { Reported: true, RunningSince: { } running } => "  — " + Activities.For(running, DateTimeOffset.UtcNow),

            // Waiting on its background work: the first task by name and how many more, so the row says what, not only
            // how many. Alt+B lists them all. Before a refused stop, as the heading decides it (AgentStanding): the agent
            // waiting on work it started is the one under that heading.
            { Reported: true, BackgroundTasks: > 0 } waiting => "  — " + Safe.Text(FirstOf(waiting)),
            { Reported: true, LastPermissionDenials: > 0, LastEnded: { } ended } => "  — " + Activities.For(ended, DateTimeOffset.UtcNow),
            _ => string.Empty,
        };
    }

    /// <summary>An agent's first background task by name, and how many more.</summary>
    /// <param name="turns">What its node last said.</param>
    /// <returns><c>Checking VAT on gift cards, +2 more</c>, or the stand-in for an unnamed task.</returns>
    private static string FirstOf(TurnStanding turns)
    {
        ArgumentNullException.ThrowIfNull(turns);

        var first = TaskWords.Name(turns.Named.Count > 0 ? turns.Named[0] : null);
        var more = turns.BackgroundTasks - 1;

        return more > 0 ? $"{first}, +{more} more" : first;
    }

    /// <summary>What colour a row earns from where its agent stands.</summary>
    /// <param name="row">Which row.</param>
    /// <returns>The colour, or null for a row that is not an agent.</returns>
    /// <remarks>
    /// <para>
    /// <b>State rather than identity here, and identity rather than state in the transcript.</b>
    /// <see cref="Palette"/> gives every agent a colour of its own and says what it is for: helping
    /// an eye follow one agent down a long conversation. That is the transcript's problem. The
    /// question this region answers is whether a peer can be asked anything right now, so the
    /// colour answers that one — eight identity hues here would be eight colours saying nothing
    /// about the only thing somebody is looking at the list to find out.
    /// </para>
    /// <para>
    /// Read from the typed standing rather than from the drawn phrase, because these facts arrive
    /// as booleans and matching the words back out would be a second derivation of something the
    /// shared one already decided.
    /// </para>
    /// </remarks>
    private Color? Tint(int row)
    {
        if (row < 0 || row >= _at.Count)
        {
            return null;
        }

        // A heading, or the reason the broker could not be asked. A heading names a state and
        // takes that state's colour; the complaint is bad news and takes the colour of bad news.
        if (_at[row] is not { } here)
        {
            return row < _tone.Count ? _tone[row] : null;
        }

        // **An agent under a heading takes no colour of its own.** The heading above it already says
        // where it stands, in words and in colour; painting the same fact onto every row beneath would
        // be a colour that says nothing new, which is the one thing Colours forbids.
        return null;
    }

    /// <summary>What the shared derivation says about each agent, in the order drawn.</summary>
    internal IReadOnlyList<AgentStanding> Standings => _standing;

    /// <summary>The standing of whichever agent the person is on, or null.</summary>
    internal AgentStanding? SelectedStanding =>
        Selected is { } row ? _standing.FirstOrDefault(s => s.Name == row.Name) : null;
}

/// <summary>One agent, as this region shows it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="State">Its state, in words, from the registry and the catalogue together.</param>
/// <param name="Tier">Its tier, or a mark when only the catalogue knows it.</param>
/// <param name="Owns">What it says it is for, or that it has said nothing.</param>
/// <param name="Workspace">Where it runs, as the registry or the catalogue records it.</param>
/// <param name="Seat">Whether this is a person's seat rather than an agent.</param>
/// <remarks>
/// <see cref="Seat"/> is carried rather than derived again by each caller because it decides what
/// may be done to a row: a seat is never offered for retiring or purging, whoever holds it.
/// </remarks>
internal sealed record AgentRow(
    string Name,
    string State,
    string Tier,
    string Owns,
    string Workspace,
    bool Seat);
