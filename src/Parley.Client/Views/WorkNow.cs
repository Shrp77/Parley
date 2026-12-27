using Parley.Client.Rendering;
using Parley.Core;

namespace Parley.Client.Views;

/// <summary>One exchange an agent owes an answer on, as one project's broker holds it.</summary>
/// <param name="Exchange">The exchange.</param>
/// <param name="Owner">The agent that owes the answer.</param>
/// <param name="Conversation">The conversation it is in.</param>
/// <param name="Ask">What was asked, as written; empty when it could not be read.</param>
/// <param name="Sent">When the exchange's Request was sent, which is the order work arrived in.</param>
/// <param name="Collected">Whether the agent has collected the latest message on it addressed to it.</param>
/// <param name="AnswerWaits">Whether that latest message answers a question the agent asked, so the work was collected
/// before and an answer to its question is what waits.</param>
/// <param name="Request">The message id of the exchange's Request, or null when it was not read: where the conversation is
/// opened at, and what a spin-off starts from.</param>
/// <param name="From">Who sent the exchange's Request, or null when it was not read: who asked, which is half of judging
/// whether held-up work still matters.</param>
/// <param name="AskedBy">Whose word waits for the agent's answer, or null when it was not read: who sent the Request, except
/// where the agent sent it itself and the other side asked a question back, when it is that other side.</param>
public sealed record OwedWork(
    long Exchange,
    AgentName Owner,
    string Conversation,
    string Ask,
    DateTimeOffset Sent,
    bool Collected,
    bool AnswerWaits = false,
    long? Request = null,
    AgentName? From = null,
    AgentName? AskedBy = null);

/// <summary>What one project's broker returned, for the picture of work under way.</summary>
/// <param name="Project">The project.</param>
/// <param name="Agents">Its registry, or null when it could not be read.</param>
/// <param name="Owed">What the agents it draws owe.</param>
/// <param name="Problem">Why something could not be read, or null.</param>
/// <param name="Waiting">Its wait-for graph, or null when it was not read: how many exchanges each agent owes, and whom an
/// agent is itself waiting on (feature 044).</param>
public sealed record WorkInput(
    string Project,
    IReadOnlyList<AgentRecord>? Agents,
    IReadOnlyList<OwedWork> Owed,
    string? Problem,
    IReadOnlyList<WaitingEdge>? Waiting = null);

/// <summary>One piece of work in the picture.</summary>
/// <param name="Project">The project it is in.</param>
/// <param name="Conversation">The conversation it is in.</param>
/// <param name="Exchange">The exchange.</param>
/// <param name="Ask">What was asked, on one line and cut to fit; empty when it could not be read.</param>
/// <param name="Whole">What was asked, for the tooltip and the list.</param>
/// <param name="Sent">When it arrived.</param>
/// <param name="AnswerWaits">Whether an answer to the agent's own question on it is what waits.</param>
/// <param name="Request">The message id of its Request, or null when it was not read.</param>
/// <param name="From">Who sent its Request, or null when it was not read.</param>
/// <param name="AskedBy">Whose word waits for the agent's answer, or null when it was not read (<see cref="OwedWork.AskedBy"/>).</param>
public sealed record WorkItem(
    string Project,
    string Conversation,
    long Exchange,
    string Ask,
    string Whole,
    DateTimeOffset Sent,
    bool AnswerWaits,
    long? Request = null,
    AgentName? From = null,
    AgentName? AskedBy = null)
{
    /// <summary>Whether the agent sent the exchange's Request itself and owes an answer to a question asked back on it.</summary>
    public bool QuestionBack => AskedBy is { } by && From is { } from && by != from;

    /// <summary>The conversation's name as it is drawn: each control character neutralised one for one.</summary>
    /// <remarks>A broker's text is somebody else's, so a name that carried a direction override could reorder the line it is
    /// drawn in (lens 2 on #120). <see cref="Conversation"/> stays as sent, for the links that open it.</remarks>
    public string ConversationShown => HistoryText.Neutralised(Conversation);
}

/// <summary>Where one agent serves.</summary>
/// <param name="Project">The project.</param>
/// <param name="Name">Its name in that project, which may differ from its name in another.</param>
/// <remarks>
/// <b>No act is decided here</b> (lens 1, round 3 on #120). Whether Start, Stop or Restart may be offered is one decision for
/// the agent, across every project's row (<see cref="AgentOffers"/>); a flag on one row read alone offered a restart in a
/// project whose row was free while the person had stopped the agent in another.
/// </remarks>
public sealed record AgentPost(string Project, string Name);

/// <summary>Where an act the agent-wide decision chose is asked: a project, and the agent's name there.</summary>
/// <param name="Project">The project.</param>
/// <param name="Name">The agent's name in that project.</param>
/// <remarks>
/// <b>No row's facts</b> (lens 3, round 6 on #120): a decision that handed one out would let a surface decide from one row
/// again; this carries only where to send the person.
/// </remarks>
public sealed record ActIn(string Project, string Name);

/// <summary>What an agent may be offered, decided once for the agent across every project that serves it, whatever the
/// filter chose (feature 044, FR-025).</summary>
/// <param name="Home">Where its page, the Request form, what it is responsible for and its conversations open: a project the
/// filter left, at work there first, then by its standing's rank, then where it owes the most.</param>
/// <param name="Start">Where Start it is offered, or null. For an agent the person stopped, once nothing of it works, since a start is
/// what ends the stop. For any other, a stalled agent with no process running in any project, no row held, open outside Parley or left
/// running by a node that is gone, and every project listed and its registry read. In the first project whose node can start it.</param>
/// <param name="Stop">Where Stop is offered, or null: its process runs, Parley started it and a node holds it, and the person has not
/// stopped it already.</param>
/// <param name="Restart">Where Restart is offered, or null: where its process runs, and only when no row is held and
/// every project's registry was read.</param>
/// <param name="Turn">Where a person's Start gives it a turn rather than a process, or null: its process is attached under a
/// node with nothing to do, the guards <paramref name="Start"/> has hold, and its runner can take turns (feature 049).</param>
/// <param name="Held">Whether it is held from starting: the person stopped it, its repository is being moved, or the broker restarts, in any project it serves.</param>
/// <param name="Projects">How many projects serve it, so a link names its project where there is more than one.</param>
/// <param name="Unread">Every project the console serves whose registry could not be read, in order: whether the agent is stopped
/// there is not known, so neither Restart nor the Start of one that is not known to be stopped is offered while there is one.</param>
/// <param name="Unlisted">Whether the console's list of projects left one out because it could not be read, so whether it is stopped
/// there is not known either.</param>
/// <param name="Withheld">Whether Start or Restart would have been offered but for <paramref name="Unread"/> or
/// <paramref name="Unlisted"/>: the only agent whose menu says why.</param>
/// <param name="StartWithheld">Whether Start in particular would have been offered but for them: the only agent whose
/// Held-up card says why, since the card offers no Restart.</param>
/// <remarks>
/// <b>One process, so one decision</b> (SPEC.md §4.1.1, §14). Every row of an agent is the same repository on the same
/// machine, and the filter only chooses what is drawn, so it cannot change what is offered. A stop is kept in each
/// project's registry, so a registry, or a project, that could not be read may hold one, and it withholds both a start and a
/// restart; any other part of a read that failed or was bounded says nothing about a stop and withholds nothing. Every
/// surface that offers an act on an agent reads it here, and <see cref="AgentActing"/> decides it again when it is asked.
/// </remarks>
public sealed record AgentOffers(
    ActIn Home,
    ActIn? Start,
    ActIn? Stop,
    ActIn? Restart,
    bool Held,
    int Projects,
    IReadOnlyList<string> Unread,
    bool Unlisted = false,
    bool Withheld = false,
    bool StartWithheld = false,
    ActIn? Turn = null)
{
    /// <summary>Gets whether a person is moving its repository in any project it serves (SPEC.md §14), so that its steps, and not
    /// a start, are what moves it on.</summary>
    public bool Moving { get; init; }

    /// <summary>Gets where <see cref="MemoryHolds.Act"/> is asked for one whose own work waits for memory; null for any other, as it stands where a start
    /// would: letting through the command of a session opened beside an agent does nothing for what that agent owes.</summary>
    public ActIn? Anyway { get; init; }

    /// <summary>Why Start or Restart is withheld, in one plain line, or null where nothing was withheld.</summary>
    public string? Unknown => Withheld && Missing is { } missing ? missing + ", so it may be stopped there" : null;

    /// <summary>Which projects could not be read, in plain words, or null where every one was.</summary>
    /// <remarks>Neutralised as it is built: a project's name keeps to its grammar today, but the line is drawn text and must
    /// not depend on where every part of it came from.</remarks>
    internal string? Missing
    {
        get
        {
            if (Unread.Count == 0 && !Unlisted)
            {
                return null;
            }

            var named = Unread.Count == 0 ? null
                : (Unread.Count == 1 ? Unread[0] : string.Join(", ", Unread.Take(Unread.Count - 1)) + " and " + Unread[^1]) + " could not be read";
            var why = (named, Unlisted) switch
            {
                (null, _) => "A project, or more than one, could not be listed",
                (_, true) => named + " and a project, or more than one, could not be listed",
                _ => named,
            };

            return HistoryText.Neutralised(why);
        }
    }

    /// <summary>Where a link opens, in words, where the agent serves more than one project: <c> in alpha</c>; else nothing.</summary>
    /// <param name="at">Where it opens.</param>
    /// <returns>The words, with a leading space, or empty.</returns>
    public string In(ActIn at)
    {
        ArgumentNullException.ThrowIfNull(at);

        return Projects > 1 ? $" in {at.Project}" : "";
    }
}

/// <summary>Why an agent that owes work is drawn though nothing runs for it (feature 044).</summary>
/// <param name="Owes">How many open exchanges wait on it, across the projects drawn.</param>
/// <param name="Reason">Why nothing is doing them, as the console says it, in the order they are tried: <c>its repository is being moved</c>, <c>left running by a
/// node that is gone, Parley cannot tell whether it is working</c> and <c>open outside Parley, Parley cannot tell whether it is
/// working</c> (each led by <c>stopped by you, </c> where the person stopped it), <c>stopped by you</c>, <c>held while Parley restarts</c>, <c>stranded, its machine's node is gone</c>,
/// a runner that cannot take turns in <see cref="RunnerHolds.State"/>'s words (feature 049),
/// <c>stopped, N permissions refused</c> (<c>1 permission</c> for one), <c>waiting on R</c> or <c>waiting on you</c> (with
/// <c> and N more</c> for several), <c>running, whether it is working is not known</c>, <c>idle</c> and <c>not running</c>.
/// Alarmed: stopped by the person, stranded, a runner that cannot take turns, stopped, idle and not running.</param>
/// <param name="Mark">The console's mark for that state.</param>
/// <param name="Alarm">Whether nothing will move the work on its own, so it is drawn as a stall and first. False for an agent
/// waiting on somebody else, which is doing what it should, for one whose repository the person is moving, and for one whose turns nobody reports, which is not known.</param>
/// <param name="Partial">Whether fewer of the exchanges it owes were read than it owes, a read bounded or failed, so what was
/// sent to it is not all known.</param>
public sealed record AgentStall(int Owes, string Reason, string Mark, bool Alarm, bool Partial = false)
{
    /// <summary>Gets why its runner cannot take turns, where that is the reason (feature 049); null otherwise.</summary>
    /// <remarks>Its words are <see cref="Reason"/>; this says which banner it belongs to, and that Sign in again, not Start it,
    /// is what moves it.</remarks>
    public RunnerProblem? Runner { get; init; }

    /// <summary>Gets what is wrong with its checkout, where that is the reason (feature 065); null otherwise.</summary>
    public SetupProblem? Setup { get; init; }

    /// <summary>Gets what it waits for, where its start or turn is held until its machine has memory (feature 078); null otherwise.</summary>
    public MemoryWait? Memory { get; init; }

    /// <summary>How much it owes, in words: <c>owes 3 exchanges</c>, and <c>, not all read</c> where they were not.</summary>
    public string OwesWords =>
        (Owes == 1 ? "owes 1 exchange" : $"owes {Owes.ToString(System.Globalization.CultureInfo.InvariantCulture)} exchanges")
        + (Partial ? ", not all read" : "");

    /// <summary>The line a stalled agent's box draws under its state: <c>OWES 3 · NOT BEING WORKED ON</c>, or
    /// <c>OWES 3+ · NOT BEING WORKED ON</c> where not all it owes was read; where Claude cannot take its turns, that reason
    /// instead: <c>OWES 3 · CAN'T SIGN IN</c>, <c>· OUT OF CREDIT</c> or <c>· USAGE LIMIT</c> (feature 049); where its checkout is not set up,
    /// <c>OWES 3 · SEE WHAT TO DO</c>, since the line above it says the reason (feature 065).</summary>
    /// <remarks>Short enough for the box: the plus says there may be more than was read, and the words, the tooltip and the list
    /// say "not all read".</remarks>
    public string Tag =>
        $"OWES {Owes.ToString(System.Globalization.CultureInfo.InvariantCulture)}" + (Partial ? "+" : "") + (Runner?.Kind switch
        {
            RunnerProblemKind.SignedOut => " · CAN'T SIGN IN",
            RunnerProblemKind.OutOfCredit => " · OUT OF CREDIT",
            RunnerProblemKind.UsageLimit => " · USAGE LIMIT",
            _ when Setup is not null => " · SEE WHAT TO DO",
            _ => Alarm ? " · NOT BEING WORKED ON" : "",
        });

    /// <summary>The whole sentence, for the tooltip and the list.</summary>
    public string Words => $"{Mark} {Reason} — {OwesWords}{(Alarm ? ", not being worked on" : "")}";
}

/// <summary>An agent at work, with what it holds, what waits for it and what it runs in the background.</summary>
/// <param name="Name">The agent's name where it is busiest.</param>
/// <param name="Now">Its standing, the busiest across the projects it serves.</param>
/// <param name="Current">Work it has collected and not yet answered.</param>
/// <param name="Queued">Work sent to it that it has not collected, oldest first.</param>
/// <param name="Background">How many background tasks its node last said it has running (SPEC.md §11.6).</param>
/// <param name="Posts">Every project it serves, whatever the filter chose: its home first, then the projects chosen, then
/// the rest. Every act is in <paramref name="Offers"/>.</param>
/// <param name="Offers">What it may be offered, decided across every project's row.</param>
/// <param name="Key">What makes it one agent, which the filter cannot change: its identity and machine, or its name where
/// it presented no identity. Its fold and its boxes are found again by it.</param>
/// <param name="Folded">Whether the person folded it, so nothing under it is drawn; the list still holds it all.</param>
/// <param name="Tasks">Each background task by name, as far as its node named them: the agent's words where it gave
/// them, else the runner's. Fewer than <paramref name="Background"/> when the node named fewer.</param>
/// <param name="TasksProject">The project whose broker named them, so a task's link to a conversation or a file is
/// opened there; a conversation's name is unique only within its project.</param>
/// <param name="Stalled">Why it is drawn though nothing runs for it, or null for an agent at work.</param>
/// <param name="PartlyRead">Whether fewer of what it owes were read than it owes, so what it holds and what waits for it are
/// shown only in part: a surface never says it holds nothing on what was read.</param>
/// <param name="FilterHidesRows">Whether the filter left out some of the projects (or names) it serves, so what it holds and
/// what waits for it are drawn only for what is chosen: a surface says "in what is chosen", never that it holds nothing.</param>
public sealed record WorkingAgent(
    string Name,
    AgentNow Now,
    IReadOnlyList<WorkItem> Current,
    IReadOnlyList<WorkItem> Queued,
    int Background,
    IReadOnlyList<AgentPost> Posts,
    AgentOffers Offers,
    string Key,
    bool Folded = false,
    IReadOnlyList<BackgroundTask>? Tasks = null,
    string TasksProject = "",
    AgentStall? Stalled = null,
    bool PartlyRead = false,
    bool FilterHidesRows = false)
{
    /// <summary>The task drawn as the background box at <paramref name="index"/>, or null when the node did not name one
    /// there and a surface draws a plain stand-in.</summary>
    /// <param name="index">Which box, from zero.</param>
    /// <returns>The task, or null.</returns>
    public BackgroundTask? TaskAt(int index) => Tasks is { } tasks && index < tasks.Count ? tasks[index] : null;
}

/// <summary>What a box in the picture stands for.</summary>
public enum WorkBoxKind
{
    /// <summary>Parley itself, at the top.</summary>
    Root,

    /// <summary>An agent at work.</summary>
    Agent,

    /// <summary>Work the agent holds, or a box saying it holds none.</summary>
    Now,

    /// <summary>Work waiting for the agent.</summary>
    Queued,

    /// <summary>One background task.</summary>
    Task,

    /// <summary>Held work there was no room to draw, counted.</summary>
    MoreHeld,

    /// <summary>Queued work there was no room to draw, counted.</summary>
    MoreQueued,

    /// <summary>Background tasks there was no room to draw, counted.</summary>
    MoreTasks,

    /// <summary>Work it owes that was not read, so what is drawn above is not all of it (<see cref="WorkingAgent.PartlyRead"/>).</summary>
    NotRead
}

/// <summary>A box in the drawn picture.</summary>
/// <param name="Kind">What it stands for.</param>
/// <param name="X">Left edge.</param>
/// <param name="Y">Top edge.</param>
/// <param name="Width">Width.</param>
/// <param name="Height">Height.</param>
/// <param name="Agent">The agent it belongs to; null for the root.</param>
/// <param name="Index">Which of the agent's items it is, in its kind; for a box that counts, how many it stands for.</param>
public sealed record WorkBox(WorkBoxKind Kind, int X, int Y, int Width, int Height, int? Agent, int Index);

/// <summary>A line between boxes, as an SVG path.</summary>
/// <param name="Kind"><c>agent</c> for the line joining agents, <c>now</c> for an agent's work, <c>task</c> for its
/// background tasks; the stylesheet draws each its own way.</param>
/// <param name="Path">The SVG path.</param>
public sealed record WorkEdge(string Kind, string Path);

/// <summary>A project that could not be read, or not in full.</summary>
/// <param name="Project">The project.</param>
/// <param name="Problem">Why, as the read said.</param>
/// <param name="Unreachable">Whether nothing of it could be read (its registry), rather than only part.</param>
public sealed record ProjectProblem(string Project, string Problem, bool Unreachable);

/// <summary>The picture of what is being worked on now.</summary>
/// <param name="Working">The agents drawn: stalled ones first, then those at work, then those that owe work and are waiting
/// on somebody or not known to be working.</param>
/// <param name="Hidden">How many agents the filters leave in are at work in no project and owe nothing in what is chosen,
/// and are left out.</param>
/// <param name="Outside">The agents at work that the filter leaves out, each where it is at work, in order of name.</param>
/// <param name="Projects">Every project the console serves, for the filter.</param>
/// <param name="Agents">Every agent name that could be at work, for the filter.</param>
/// <param name="Problems">Each project that could not be read, or not in full.</param>
/// <param name="Boxes">Where each box is drawn.</param>
/// <param name="Edges">The lines between them.</param>
/// <param name="Width">The picture's width.</param>
/// <param name="Height">The picture's height.</param>
public sealed record WorkPicture(
    IReadOnlyList<WorkingAgent> Working,
    int Hidden,
    IReadOnlyList<ActIn> Outside,
    IReadOnlyList<string> Projects,
    IReadOnlyList<string> Agents,
    IReadOnlyList<ProjectProblem> Problems,
    IReadOnlyList<WorkBox> Boxes,
    IReadOnlyList<WorkEdge> Edges,
    int Width,
    int Height);

/// <summary>Builds the picture of what is being worked on now from each project's registry and what its agents owe.</summary>
/// <remarks>
/// <para>
/// <b>Work under way, and work owed that nothing is doing.</b> The picture is for what Parley is doing now; which agents
/// are in which project is read better on the agents' pages. An agent is in it while a turn runs or its node says it has
/// background work running, and also while an open exchange waits on it and neither runs (feature 044): a stall left the
/// picture empty, the one case the person most needed to see. Every other agent is counted as hidden.
/// </para>
/// <para>
/// <b>A stall says why in the console's own words, and never claims what is not known</b> (SPEC.md §11.6): an agent open
/// outside Parley is not called stopped, and one waiting on another participant, or whose turns nobody reports, is drawn
/// without the stall's alarm.
/// </para>
/// <para>
/// <b>What it holds is a reading, not a report.</b> A turn does not say which conversation it is for (SPEC.md §11.6), so
/// what an agent is shown holding is what it collected and has not answered, and what is queued is what was sent to it and
/// not collected, in the order it arrived. Parley does not decide the order an agent takes its work in.
/// </para>
/// <para>
/// <b>One agent across projects is one repository on one machine</b> (SPEC.md §4.1.1), not one name: two repositories
/// that share a name in two projects are two agents, and one repository named differently in two projects is one. A row
/// with no identity can only be matched by name. The rule is the one a stop uses to find an agent in every project.
/// </para>
/// </remarks>
public static class WorkNow
{
    /// <summary>The picture's width with two columns under each agent.</summary>
    public const int Wide = 640;

    /// <summary>The picture's width with one column, for a panel as narrow as a phone.</summary>
    /// <remarks>Fitted to a phone's width, two columns would draw text too small to read.</remarks>
    public const int Narrow = 340;

    /// <summary>The most held items drawn under one agent; the rest are counted.</summary>
    public const int MostHeld = 3;

    /// <summary>The most queued items drawn under one agent; the rest are counted.</summary>
    public const int MostQueued = 5;

    /// <summary>The most background tasks drawn under one agent; the rest are counted in a box that opens the agent's page,
    /// where they are listed in full.</summary>
    /// <remarks>Five, as the person asked: a picture the person drags cannot scroll a list inside a box, so the long list
    /// belongs on the page.</remarks>
    public const int MostTasks = 5;

    /// <summary>The most characters of an ask drawn on a box.</summary>
    public const int AskShown = 46;

    /// <summary>The most characters of a name drawn on a box.</summary>
    public const int NameShown = 34;

    /// <summary>The most characters of an ask kept for the tooltip and the list.</summary>
    public const int WholeShown = 2000;

    private const int Column = 290;
    private const int Left = 20;
    private const int Right = Wide - Left - Column;

    /// <summary>Builds the picture.</summary>
    /// <param name="inputs">What each project's broker returned.</param>
    /// <param name="now">Now.</param>
    /// <param name="projects">The projects chosen in the filter; none chosen is every project.</param>
    /// <param name="agents">The agent names chosen in the filter; none chosen is every agent.</param>
    /// <param name="narrow">Whether to draw one column, for a narrow panel.</param>
    /// <param name="folded">The agents the person folded, by <see cref="WorkingAgent.Key"/>, so only their own box is drawn.</param>
    /// <param name="unlisted">Whether the console's list of projects left one out because it could not be read
    /// (<c>BrokerDirectory.ManifestProblem</c>), so whether an agent is stopped in it is not known.</param>
    /// <returns>The picture.</returns>
    public static WorkPicture Build(
        IReadOnlyList<WorkInput> inputs,
        DateTimeOffset now,
        IReadOnlyCollection<string>? projects = null,
        IReadOnlyCollection<string>? agents = null,
        bool narrow = false,
        IReadOnlyCollection<string>? folded = null,
        bool unlisted = false)
    {
        ArgumentNullException.ThrowIfNull(inputs);

        var allProjects = inputs.Select(i => i.Project).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var allAgents = inputs
            .SelectMany(i => i.Agents ?? [])
            .Where(Counts)
            .Select(a => a.Name.Value)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        var problems = inputs
            .Where(i => i.Problem is not null)
            .Select(i => new ProjectProblem(i.Project, i.Problem!, i.Agents is null))
            .ToList();

        // Every project's rows, grouped into agents before the filter is applied: whether an agent is at work, and why one is
        // stalled, is decided across every project that serves it, as Held-up work decides it, and the filter only chooses
        // what is drawn. Filtering first drew an agent at work in one project as an idle stall in another.
        var rows = inputs
            .SelectMany(i => (i.Agents ?? []).Where(Counts).Select(a => (Input: i, Agent: a)))
            .GroupBy(r => Key(r.Agent), StringComparer.Ordinal);

        // A project whose registry could not be read may hold a stop of any agent, so no Start or Restart is offered while
        // there is one (FR-025). A stop is kept in the registry, so a bounded or failed read of work withholds nothing.
        var unread = inputs
            .Where(i => i.Agents is null)
            .Select(i => i.Project)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        var working = new List<WorkingAgent>();
        var hidden = 0;
        var outside = new List<ActIn>();

        foreach (var group in rows)
        {
            var all = group.Select(r => (r.Input, r.Agent, Now: Activities.Now(r.Agent, now))).ToList();
            var standings = all
                .Where(s => projects is not { Count: > 0 } || projects.Contains(s.Input.Project))
                .Where(s => agents is not { Count: > 0 } || agents.Contains(s.Agent.Name.Value))
                .ToList();

            if (standings.Count == 0)
            {
                // Left out whole, but never in silence while it works: a filter that hides the work reads as no work (exchange #228).
                if (all.Where(s => AtWork(s.Now)).OrderBy(s => s.Now.Working ? 0 : 1).ThenBy(s => s.Input.Project, StringComparer.Ordinal)
                    .FirstOrDefault() is { Agent: { } busy } at)
                {
                    outside.Add(new ActIn(at.Input.Project, busy.Name.Value));
                }

                continue;
            }

            var atWork = all.Any(s => AtWork(s.Now));
            var owes = standings.Sum(s => Owes(s.Input.Waiting, s.Agent.Name));

            // Drawn for what the filter leaves: an agent at work, decided across every project it serves as at work is, so
            // one at work in a project the filter leaves out is drawn at work rather than counted as not working; or work
            // owed in a chosen project; or a start or a command that waits for memory, which is not nothing to do.
            if (!atWork && owes == 0 && !all.Any(s => MemoryHolds.HeldBy(s.Agent) is not null))
            {
                hidden++;

                continue;
            }

            var uncollected = all.Any(s => s.Input.Owed.Any(o => o.Owner == s.Agent.Name && !o.Collected));

            var partial = NotAllRead([.. all.Select(s => (s.Input, s.Agent))]);
            var stall = atWork ? null : Stall([.. all.Select(s => (s.Agent, s.Input.Waiting ?? []))], owes, uncollected, partial);
            // Its home, where its links open: a project the filter left, at work there first, then by its standing's rank, then
            // where it owes the most, so its conversations open where its work is. Ranked as though nobody had stopped it: a stop
            // may be recorded in a project the agent owes nothing in.
            var best = standings
                .OrderBy(s => s.Now.Working ? 0 : 1)
                .ThenBy(s => s.Agent.Stopped ? Activities.Now(s.Agent with { HeldUtc = null, HeldFor = null }, now).Rank : s.Now.Rank)
                .ThenByDescending(s => Owes(s.Input.Waiting, s.Agent.Name))
                .ThenBy(s => s.Input.Project, StringComparer.Ordinal)
                .First();
            var busiest = all.OrderBy(s => s.Now.Working ? 0 : 1).ThenBy(s => s.Now.Rank).First();
            var owed = standings
                .SelectMany(s => s.Input.Owed.Where(o => o.Owner == s.Agent.Name).Select(o => (s.Input.Project, Owed: o)))
                .ToList();

            // One process, so the same tasks in every project that serves it; the agent's own words are in whichever
            // project it said them through, so the project where it named most itself is drawn, then the one naming most.
            var named = all
                .OrderByDescending(s => s.Agent.Turns?.Named.Count(t => t.Said) ?? 0)
                .ThenByDescending(s => s.Agent.Turns?.Named.Count(t => t.Name.Length > 0) ?? 0)
                .ThenBy(s => s.Input.Project, StringComparer.Ordinal)
                .First();

            var key = group.Key;
            var (posts, offers) = Offer(
                [.. all.Select(s => (s.Input.Project, s.Agent))], best.Input.Project, standings.Select(s => s.Input.Project), stall is { Alarm: true }, unread, unlisted);

            working.Add(new WorkingAgent(
                best.Agent.Name.Value,
                // One process, so its standing is its busiest in any project, chosen or not.
                stall is null ? busiest.Now : new AgentNow(stall.Words, stall.Alarm ? 1 : 2, Mark: stall.Mark),
                [.. owed.Where(o => o.Owed.Collected).OrderBy(o => o.Owed.Sent).Select(o => Item(o.Project, o.Owed))],
                [.. owed.Where(o => !o.Owed.Collected).OrderBy(o => o.Owed.Sent).Select(o => Item(o.Project, o.Owed))],
                all.Max(s => s.Agent.Turns?.BackgroundTasks ?? 0),
                posts,
                offers,
                key,
                folded is { Count: > 0 } && folded.Contains(key),
                named.Agent.Turns?.Named ?? [],
                named.Input.Project,
                stall,
                partial,
                // At work is decided across every project, but what it holds is drawn for what is chosen only.
                standings.Count < all.Count));
        }

        // A stall first, so it is the most visible thing in the picture; then work under way; then work owed by an agent
        // waiting on somebody else or not known to be working.
        working.Sort((a, b) =>
        {
            var byWork = Order(a).CompareTo(Order(b));

            return byWork != 0 ? byWork : string.CompareOrdinal(a.Name, b.Name);
        });

        var (boxes, edges, height) = narrow ? LayNarrow(working) : LayWide(working);

        outside.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));

        return new WorkPicture(working, hidden, outside, allProjects, allAgents, problems, boxes, edges, narrow ? Narrow : Wide, height);
    }

    /// <summary>Cuts what was asked to one line that fits a box.</summary>
    /// <param name="ask">What was asked.</param>
    /// <returns>Its first line, each unprintable character a space, cut at <see cref="AskShown"/> characters with an ellipsis.</returns>
    public static string AskLine(string ask)
    {
        ArgumentNullException.ThrowIfNull(ask);

        return Shorten(HistoryText.Neutralised(ask.Split('\n', 2)[0]).Trim(), AskShown);
    }

    /// <summary>The most characters of what a broker said about a project that could not be read that are drawn.</summary>
    public const int ProblemShown = 500;

    /// <summary>What a broker, or a read, said about a project that could not be read, as it is drawn.</summary>
    /// <param name="problem">What was said.</param>
    /// <returns>It cut at <see cref="ProblemShown"/> characters with an ellipsis, and each unprintable character a space.</returns>
    /// <remarks>A broker's refusal is somebody else's text, and an entity-encoded direction override is still applied by a
    /// browser, so it is neutralised; and a refusal of any length is drawn on every refresh, so it is cut.</remarks>
    public static string ProblemLine(string problem)
    {
        ArgumentNullException.ThrowIfNull(problem);

        var cut = HistoryText.Cut(problem, ProblemShown);

        return HistoryText.Neutralised(cut.Length < problem.Length ? cut + "…" : cut);
    }

    /// <summary>Cuts a name to what fits on a box.</summary>
    /// <param name="name">An agent's or a conversation's name.</param>
    /// <returns>The name, cut at <see cref="NameShown"/> characters with an ellipsis.</returns>
    /// <remarks>The whole name is in the box's tooltip and the list.</remarks>
    public static string NameLine(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        return Shorten(name, NameShown);
    }

    /// <summary>Every agent the picture draws with a stall, in the picture's order: first those holding up work, whose
    /// stall raises the alarm, then the calm ones, which owe work while waiting on somebody or while Parley cannot tell
    /// whether they are working.</summary>
    /// <param name="inputs">What each project's broker returned, every project the console serves.</param>
    /// <param name="now">Now.</param>
    /// <param name="projects">The projects chosen; none chosen is every project. An agent is listed only when it owes work in
    /// one of them, with what it owes there.</param>
    /// <param name="unlisted">Whether the console's list of projects left one out because it could not be read.</param>
    /// <returns>The stalled agents, each with what it owes that was read.</returns>
    /// <remarks>
    /// <b>The graph's own rule, never a second copy</b> (the owner, exchange #71): All Agents' Held-up work lists exactly the
    /// agents the graph draws as stalled, under the same project filter, so the two cannot come to disagree about whether an
    /// agent is holding work up. It is decided across every project given whatever is chosen, as the picture is: an agent at
    /// work in one project is not holding up what it owes in another, since one process serves them all.
    /// </remarks>
    public static IReadOnlyList<WorkingAgent> Stalled(
        IReadOnlyList<WorkInput> inputs, DateTimeOffset now, IReadOnlyCollection<string>? projects = null, bool unlisted = false)
    {
        ArgumentNullException.ThrowIfNull(inputs);

        return [.. Build(inputs, now, projects, unlisted: unlisted).Working.Where(agent => agent.Stalled is not null)];
    }

    /// <summary>The most characters of an ask shown on a line of held-up work.</summary>
    /// <remarks>Longer than a box's <see cref="AskShown"/>: judging whether work was overtaken by events needs the gist of
    /// what was asked, and the line has a page's width rather than a box's.</remarks>
    public const int GistShown = 240;

    /// <summary>What was asked, cut short for a line of held-up work.</summary>
    /// <param name="whole">What was asked, already neutralised (<see cref="WorkItem.Whole"/>).</param>
    /// <returns>Its runs of spaces made one, cut at <see cref="GistShown"/> characters with an ellipsis.</returns>
    public static string Gist(string whole)
    {
        ArgumentNullException.ThrowIfNull(whole);

        return Shorten(string.Join(' ', whole.Split(' ', StringSplitOptions.RemoveEmptyEntries)), GistShown);
    }

    /// <summary>How long work has waited, in words a person reads at a glance.</summary>
    /// <param name="since">When it was sent.</param>
    /// <param name="now">Now.</param>
    /// <returns>For example <c>under a minute</c>, <c>5 minutes</c>, <c>3 hours</c> or <c>2 days</c>.</returns>
    /// <remarks>Whole units, the largest that fits: whether work is stale is a question of days or hours, and
    /// <c>50h03m</c> asks the reader to do the sum.</remarks>
    public static string Waited(DateTimeOffset since, DateTimeOffset now)
    {
        var span = now - since;

        static string Of(double count, string unit)
        {
            var whole = (long)Math.Floor(count);

            return whole == 1 ? $"1 {unit}" : $"{whole.ToString(System.Globalization.CultureInfo.InvariantCulture)} {unit}s";
        }

        return span < TimeSpan.FromMinutes(1) ? "under a minute"
            : span < TimeSpan.FromHours(1) ? Of(span.TotalMinutes, "minute")
            : span < TimeSpan.FromDays(1) ? Of(span.TotalHours, "hour")
            : Of(span.TotalDays, "day");
    }

    /// <summary>Whether an agent is at work: a turn runs, or its node says background work runs.</summary>
    /// <param name="agent">The agent's registry row.</param>
    /// <param name="now">Now.</param>
    /// <returns>True when the picture shows it.</returns>
    /// <remarks>Lets a reader ask a broker what an agent owes only for the agents the picture will show.</remarks>
    public static bool IsAtWork(AgentRecord agent, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return Counts(agent) && AtWork(Activities.Now(agent, now));
    }

    /// <summary>Each project's rows for the agents the picture will draw: every row of an agent at work in any project, or
    /// owed an answer on an open exchange in any project.</summary>
    /// <param name="rosters">Each project's registry and wait-for graph, either null where it could not be read.</param>
    /// <param name="now">Now.</param>
    /// <returns>For each project, the names of its rows that belong to an agent the picture draws.</returns>
    /// <remarks>
    /// <b>Decided across projects, as the picture groups them</b> (<see cref="Build"/>): a given turn is reported only to the
    /// project that gave it, so an agent working on one project's turn reads idle in the others, and what it owes there
    /// would otherwise never be read for the agent the picture draws as working (lens 1 run 3 on #115). What a stalled agent
    /// owes is read as an agent at work's is (feature 044): one process owing in one project is drawn with what it owes in
    /// every other.
    /// </remarks>
    public static IReadOnlyDictionary<string, HashSet<string>> DrawnByProject(
        IReadOnlyList<(string Project, IReadOnlyList<AgentRecord>? Agents, IReadOnlyList<WaitingEdge>? Waiting)> rosters,
        DateTimeOffset now) =>
        ByProject(rosters, (agent, waiting) => AtWork(Activities.Now(agent, now)) || Owes(waiting, agent.Name) > 0);

    /// <summary>Each project's rows for the agents at work in any project: a turn runs for them, or background work.</summary>
    /// <param name="rosters">Each project's registry and wait-for graph, either null where it could not be read.</param>
    /// <param name="now">Now.</param>
    /// <returns>For each project, the names of its rows that belong to an agent at work somewhere.</returns>
    /// <remarks>
    /// <b>What the bounded read of owed work spends last on</b> (lens 1 on PR 120): an agent at work is not stalled whatever it
    /// owes, so a reader spends the last of its bound on it (<see cref="TurnsOnTheReadByProject"/> says who comes first).
    /// Decided across projects, as <see cref="DrawnByProject"/> is: one process at work anywhere is at work in
    /// every project that serves it.
    /// </remarks>
    public static IReadOnlyDictionary<string, HashSet<string>> AtWorkByProject(
        IReadOnlyList<(string Project, IReadOnlyList<AgentRecord>? Agents, IReadOnlyList<WaitingEdge>? Waiting)> rosters,
        DateTimeOffset now) =>
        ByProject(rosters, (agent, _) => AtWork(Activities.Now(agent, now)));

    /// <summary>Each project's rows for the agents whose verdict turns on what they owe being read in full: not at work, waiting
    /// on somebody, and with no reason that comes before waiting (left running, open outside Parley, stopped by the person, stranded, refused
    /// permissions) to decide them.</summary>
    /// <param name="rosters">Each project's registry and wait-for graph, either null where it could not be read.</param>
    /// <param name="now">Now.</param>
    /// <returns>For each project, the names of its rows that belong to such an agent.</returns>
    /// <remarks>
    /// <b>Where a bounded read of owed work is spent first</b> (the owner's decision, lens 1 on PR 120): whether such an agent is
    /// calm or a stall turns on whether all it owes was read, while every other agent's verdict does not. Decided by the rule
    /// the verdict itself uses, across every project as an agent is grouped, so the two cannot drift.
    /// </remarks>
    public static IReadOnlyDictionary<string, HashSet<string>> TurnsOnTheReadByProject(
        IReadOnlyList<(string Project, IReadOnlyList<AgentRecord>? Agents, IReadOnlyList<WaitingEdge>? Waiting)> rosters,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(rosters);

        var rows = rosters
            .SelectMany(r => (r.Agents ?? []).Where(Counts).Select(a => (r.Project, Agent: a, Waiting: r.Waiting ?? [])))
            .ToList();
        var picked = rows
            .GroupBy(r => Key(r.Agent), StringComparer.Ordinal)
            .Where(g => !g.Any(r => AtWork(Activities.Now(r.Agent, now)))
                && TurnsOnTheRead([.. g.Select(r => (r.Agent, r.Waiting))]))
            .Select(g => g.Key)
            .ToHashSet(StringComparer.Ordinal);

        return rosters.ToDictionary(
            r => r.Project,
            r => rows.Where(x => x.Project == r.Project && picked.Contains(Key(x.Agent)))
                .Select(x => x.Agent.Name.Value)
                .ToHashSet(StringComparer.Ordinal),
            StringComparer.Ordinal);
    }

    private static Dictionary<string, HashSet<string>> ByProject(
        IReadOnlyList<(string Project, IReadOnlyList<AgentRecord>? Agents, IReadOnlyList<WaitingEdge>? Waiting)> rosters,
        Func<AgentRecord, IReadOnlyList<WaitingEdge>?, bool> picks)
    {
        ArgumentNullException.ThrowIfNull(rosters);

        var rows = rosters.SelectMany(r => (r.Agents ?? []).Where(Counts).Select(a => (r.Project, Agent: a, r.Waiting))).ToList();
        var drawn = rows
            .Where(r => picks(r.Agent, r.Waiting))
            .Select(r => Key(r.Agent))
            .ToHashSet(StringComparer.Ordinal);

        return rosters.ToDictionary(
            r => r.Project,
            r => rows.Where(x => x.Project == r.Project && drawn.Contains(Key(x.Agent)))
                .Select(x => x.Agent.Name.Value)
                .ToHashSet(StringComparer.Ordinal),
            StringComparer.Ordinal);
    }

    private static string Shorten(string text, int most)
    {
        var e = System.Globalization.StringInfo.GetTextElementEnumerator(text);
        var cut = 0;
        var count = 0;

        while (e.MoveNext())
        {
            if (++count > most - 1)
            {
                return string.Concat(text.AsSpan(0, cut), "…");
            }

            cut = e.ElementIndex + e.GetTextElement().Length;
        }

        return text;
    }

    /// <summary>What makes two rows one agent, as text: <c>identity@machine</c>, or its name where it presented no identity.
    /// The one key: rows are grouped by it, a fold is kept by it, and <see cref="WorkingAgent.Key"/> is it.</summary>
    /// <remarks>
    /// <para>
    /// Never the name where an identity is known: the name drawn is the one in the project the filter leaves first, so a fold
    /// keyed by it was lost when the filter changed (lens 1, round 3 on #120).
    /// </para>
    /// <para>
    /// The two shapes cannot meet: an identity is 36 characters, longer than a role may be (<see cref="AgentName"/>).
    /// </para>
    /// </remarks>
    internal static string Key(AgentRecord agent) =>
        agent.Identity.Known ? $"{agent.Identity}@{agent.Name.Machine}" : agent.Name.Value;

    /// <summary>Whether a surface counts the agent: the person, Parley and a retired agent are never held up.</summary>
    internal static bool Counts(AgentRecord agent) =>
        !agent.Facilitator && !PersonSeat.Is(agent.Name) && agent.Status != AgentStatus.Retired;

    private static bool AtWork(AgentNow now) =>
        now.Working || string.Equals(now.Mark, Activities.BackgroundMark, StringComparison.Ordinal);

    /// <summary>How many open exchanges wait on the agent in one project's wait-for graph, which holds one edge for each, on
    /// whoever holds the next word (SPEC.md §7.2).</summary>
    internal static int Owes(IReadOnlyList<WaitingEdge>? waiting, AgentName agent) =>
        waiting is null ? 0 : waiting.Where(e => e.WaitedOn == agent).Select(e => e.ExchangeId).Distinct().Count();

    /// <summary>Where an agent sorts: a stall, then work under way, then background work, then work owed by an agent
    /// waiting on somebody or not known to be working.</summary>
    private static int Order(WorkingAgent agent) => agent.Stalled switch
    {
        { Alarm: true } => 0,
        null => agent.Now.Working ? 1 : 2,
        _ => 3,
    };

    /// <summary>Whether a text names one agent as <see cref="WorkingAgent.Key"/> writes it: an identity and a machine, or an
    /// agent's name.</summary>
    /// <param name="candidate">What a browser sent back, for a fold.</param>
    /// <returns>True when it could be a key; only such a text is looked up.</returns>
    public static bool IsAgentKey(string? candidate)
    {
        if (AgentName.TryCreate(candidate, out _))
        {
            return true;
        }

        var at = candidate?.LastIndexOf('@') ?? -1;

        return at > 0
            && AgentIdentity.TryRead(candidate![..at], out var identity)
            && string.Equals(identity.ToString(), candidate[..at], StringComparison.Ordinal)
            && AgentName.TryJoin("a", candidate[(at + 1)..], out _);
    }

    /// <summary>Whether this row's broker can stop its process at its turn's end: its process runs, and its own row is not
    /// held.</summary>
    /// <remarks>Only what one row decides. That a node holds the process is the agent-wide check in <see cref="Offer"/>
    /// (no row open outside Parley or left running), which is asked first, and a retired row is never among the rows
    /// (<see cref="Counts"/>).</remarks>
    private static bool Held(AgentRecord agent) =>
        agent.Presence == AgentPresence.Running && !agent.Held;

    /// <summary>Whether this row's broker could ask its node for a start: no process is connected and its machine's node can
    /// start one.</summary>
    /// <remarks>Only what one row decides. No row held, open outside Parley or left running is the agent-wide check in
    /// <see cref="Offer"/>, which is asked first, and a retired row is never among the rows (<see cref="Counts"/>).</remarks>
    private static bool CanAsk(AgentRecord agent) =>
        agent.Presence == AgentPresence.Startable;

    /// <summary>Where one agent serves, and what it may be offered, decided once across every project's row.</summary>
    /// <param name="rows">Every project's row of the agent, whatever the filter chose.</param>
    /// <param name="home">Its home: the project the filter left that its links open in.</param>
    /// <param name="chosen">The projects the filter left.</param>
    /// <param name="stalled">Whether it is drawn with an alarmed stall, the only agent offered Start; a calm one is not.</param>
    /// <param name="unread">Every project whose registry could not be read.</param>
    /// <param name="unlisted">Whether the list of projects left one out because it could not be read.</param>
    /// <remarks>
    /// <para>
    /// <b>Decided across every project, as its stall is</b> (lens 1, rounds 2 to 5 on #120). The rows are one process, so a
    /// stop in one project, a process open outside Parley in one or one left running by a node that is gone holds for the
    /// agent. A start beside a process that runs would put a second model in a checkout that has one, and a restart would run
    /// an agent the person stopped (SPEC.md §14). A project whose registry, or which itself, could not be read may hold a
    /// stop, so it withholds both as well, and only an agent that would otherwise have been offered one is told why. Rows are
    /// read from several brokers at different moments, so one may say left running while another says a start can be asked;
    /// each guard stands alone for that reason.
    /// </para>
    /// <para>
    /// <b>One the person stopped is offered Start and nothing else</b>, once nothing of it works: a start ends the stop in every
    /// project, so one that could not be read does not withhold it, and it is offered though the filter left the project out.
    /// </para>
    /// <para>
    /// <b>Its home first, then the projects chosen, then the rest</b>, so where an act may be asked in several projects it is
    /// asked in the one the person is looking at.
    /// </para>
    /// </remarks>
    private static (List<AgentPost> Posts, AgentOffers Offers) Offer(
        IReadOnlyList<(string Project, AgentRecord Agent)> rows,
        string home,
        IEnumerable<string> chosen,
        bool stalled,
        IReadOnlyList<string> unread,
        bool unlisted)
    {
        var drawn = chosen.ToHashSet(StringComparer.Ordinal);
        var ordered = rows
            .OrderBy(r => string.Equals(r.Project, home, StringComparison.Ordinal) ? 0 : drawn.Contains(r.Project) ? 1 : 2)
            .ThenBy(r => r.Project, StringComparer.Ordinal)
            .ToList();
        var posts = ordered.Select(r => new AgentPost(r.Project, r.Agent.Name.Value)).ToList();

        var stopped = rows.Any(r => r.Agent.Stopped);
        var anyHeld = rows.Any(r => r.Agent.Held);
        var moving = rows.Any(r => r.Agent.Move is not null);
        var working = rows.Any(r => r.Agent.Turns?.RunningSince is not null);
        var nodeless = rows.Any(r => r.Agent.OpenOutside || r.Agent.Unsupervised);
        var running = rows.Any(r => r.Agent.Presence == AgentPresence.Running);

        // A turn for an agent its runner holds would meet the same refusal; its node starts it again once Claude works
        // (feature 049). Restart stays, since a person may restart it once they have signed in.
        var runnerHeld = rows.Any(r => RunnerHolds.HeldBy(r.Agent) is not null);

        ActIn? First(Func<AgentRecord, bool> may) =>
            ordered.FindIndex(r => may(r.Agent)) is var at and >= 0 ? new ActIn(posts[at].Project, posts[at].Name) : null;

        var known = unread.Count == 0 && !unlisted;

        // Said again by the person's own start, so nothing unread withholds it. One attached still is ending, and is started once it has.
        var startAgain = stopped && !moving && !nodeless && !working
            ? First(agent => agent.Presence is AgentPresence.Startable or AgentPresence.Running)
            : null;

        // What every row alone allows; then nothing of it while whether it is stopped somewhere is not known.
        var mayStart = stalled && !anyHeld && !nodeless && !running ? First(CanAsk) : null;
        var held = nodeless ? null : First(Held);
        var stop = nodeless || stopped ? null
            : held ?? First(agent => (agent.FinishingUnattached && !agent.Held) || (MemoryHolds.HeldBy(agent) is not null && !agent.OpenOutside));
        var mayRestart = anyHeld ? null : held;
        var mayTurn = stalled && !anyHeld && !nodeless && !runnerHeld ? First(Held) : null;
        var withheld = !known && (mayStart is not null || mayRestart is not null);

        return (posts, new AgentOffers(
            new ActIn(posts[0].Project, posts[0].Name),
            startAgain ?? (known ? mayStart : null),
            stop,
            known ? mayRestart : null,
            anyHeld,
            posts.Count,
            unread,
            unlisted,
            withheld,
            !known && mayStart is not null,
            known ? mayTurn : null)
        {
            Moving = moving,
            Anyway = anyHeld ? null : First(agent => MemoryHolds.HeldBy(agent) is not null),
        });
    }

    /// <summary>Why an agent is at rest though it owes an answer, and what it may be offered, for one agent and whomever it waits
    /// on elsewhere.</summary>
    /// <param name="rows">Every project's row of the agent, each with its project.</param>
    /// <param name="home">The project it is shown in, where an act is asked first.</param>
    /// <param name="unread">Every project whose registry could not be read.</param>
    /// <param name="unlisted">Whether the list of projects left one out because it could not be read.</param>
    /// <param name="now">Now.</param>
    /// <returns>Its rest, or null while it is at work in any project, or where that is not known.</returns>
    /// <remarks>
    /// <b>The stall's own reasons and the one decision about offers</b>, asked of one agent. It says only that nothing is doing the
    /// work, not that the work is held up, which is <see cref="Stalled"/>'s to say: that also asks whom the agent waits on, in
    /// every conversation.
    /// </remarks>
    internal static (AgentStall Stall, AgentOffers Offers)? AtRest(
        IReadOnlyList<(string Project, AgentRecord Agent)> rows,
        string home,
        IReadOnlyList<string> unread,
        bool unlisted,
        DateTimeOffset now)
    {
        if (rows.Count == 0 || rows.Any(r => !Counts(r.Agent) || AtWork(Activities.Now(r.Agent, now))))
        {
            return null;
        }

        var stall = Stall([.. rows.Select(r => (r.Agent, (IReadOnlyList<WaitingEdge>)[]))], 1, uncollected: false, partial: false);

        // A move is calm and still nothing running, so a conversation it owes an answer says so. Not beside a process nobody gives
        // turns to: whether that one is working is not known.
        var moving = rows.Any(r => r.Agent.Move is not null) && !rows.Any(r => r.Agent.OpenOutside || r.Agent.Unsupervised);

        return stall.Alarm || moving
            ? (stall, Offer(rows, home, [home], stalled: true, unread, unlisted).Offers)
            : null;
    }

    /// <summary>Why an agent that owes work has nothing running for it: the first reason that holds, across its rows, which
    /// are one process.</summary>
    /// <remarks>
    /// <para>
    /// First the two kinds of process no node gives a turn: whether they are working is not known (SPEC.md §11.6), so they
    /// are drawn without the alarm, saying Parley cannot tell, and saying stopped by you too where the person stopped one, since a
    /// stop ends only what a node holds. Then a stop, because nothing else matters until the person starts it. Then a machine
    /// whose node is gone: no process is connected, so nothing is working, and nothing can start one.
    /// </para>
    /// <para>
    /// A runner that cannot take turns comes next (feature 049): Claude is signed out, out of credit or at a limit on its
    /// machine, so no turn will run to ask again. A last turn that ended on refused permissions follows, ahead of waiting, as a stop and a stranded machine do: only
    /// the person can move it, whatever else it waits on (the owner's decision, lens 1 on PR 120).
    /// </para>
    /// <para>
    /// An agent waiting on somebody else on an open exchange has ended its turn to wait, which is what it should do, so it
    /// is drawn without the alarm, unless work sent to it waits uncollected, which waiting does not explain, or not all it owes
    /// could be read, so whether any waits uncollected is not known; then the reasons after waiting decide, as they would for an
    /// agent waiting on nobody. One running under a node that reports no turns is drawn without the alarm, since nothing is
    /// known.
    /// </para>
    /// </remarks>
    private static AgentStall Stall(
        IReadOnlyList<(AgentRecord Agent, IReadOnlyList<WaitingEdge> Waiting)> rows, int owes, bool uncollected, bool partial)
    {
        if (Decided(rows, owes, partial) is { } decided)
        {
            return decided;
        }

        var on = WaitsOn(rows);

        // Not all it owes was read, so whether work sent to it waits uncollected is not known: like work left uncollected,
        // that loses the calm of waiting, and the checks after it decide (lens 1 on PR 120). It forces no stall: an agent
        // whose turns nobody reports stays calm, since whether it is working is not known.
        if (on.Count > 0 && !uncollected && !partial)
        {
            var who = PersonSeat.Is(on[0]) ? "you" : on[0].Role;
            var more = on.Count > 1 ? $" and {(on.Count - 1).ToString(System.Globalization.CultureInfo.InvariantCulture)} more" : "";

            return new AgentStall(owes, $"waiting on {who}{more}", Activities.RunningMark, Alarm: false);
        }

        var running = rows.Where(r => r.Agent.Presence == AgentPresence.Running).ToList();

        if (running.Any(r => !(r.Agent.Turns ?? TurnStanding.Unreported).Reported))
        {
            return new AgentStall(owes, "running, whether it is working is not known", Activities.RunningMark, Alarm: false, partial);
        }

        return running.Count > 0
            ? new AgentStall(owes, "idle", Activities.StoppedMark, Alarm: true, partial)
            : new AgentStall(owes, "not running", Activities.StoppedMark, Alarm: true, partial);
    }

    /// <summary>Whether fewer of what an agent owes were read than it owes, in any project that serves it: the read bounded at
    /// 100 exchanges and 30 conversations, or failed, or a project whose registry answered and whose wait-for graph did not,
    /// which leaves what it owes there unknown, never zero.</summary>
    /// <remarks>
    /// <b>One answer for the agent, at work or not</b> (lens 1 on PR 120): a stalled agent's wait cannot be judged calm on it,
    /// and an agent at work cannot be drawn holding nothing on it. Both read this, so they cannot come to disagree.
    /// </remarks>
    private static bool NotAllRead(IReadOnlyList<(WorkInput Input, AgentRecord Agent)> rows) =>
        rows.Any(s =>
            (s.Input.Waiting is null && s.Input.Problem is not null)
            || Owes(s.Input.Waiting, s.Agent.Name) > s.Input.Owed.Count(o => o.Owner == s.Agent.Name));

    /// <summary>Whom an agent waits on, across its rows: everyone holding the next word on an exchange it is waiting on.</summary>
    private static List<AgentName> WaitsOn(IReadOnlyList<(AgentRecord Agent, IReadOnlyList<WaitingEdge> Waiting)> rows) =>
        [
            .. rows
                .SelectMany(r => r.Waiting.Where(e => e.Waiter == r.Agent.Name && e.WaitedOn != r.Agent.Name).Select(e => e.WaitedOn))
                .Distinct()
                .OrderBy(a => a.Value, StringComparer.Ordinal),
        ];

    /// <summary>Whether an agent's verdict turns on its owed work being read in full: it waits on somebody, and no reason that
    /// comes before waiting (<see cref="Decided"/>) already decides it. One rule with <see cref="Stall"/>, so a reader that
    /// spends a bounded read on these first cannot drift from the verdict it serves.</summary>
    private static bool TurnsOnTheRead(IReadOnlyList<(AgentRecord Agent, IReadOnlyList<WaitingEdge> Waiting)> rows) =>
        Decided(rows, 0, partial: false) is null && WaitsOn(rows).Count > 0;

    /// <summary>The reasons that come before waiting, which nothing read of the agent's owed work can change: being moved, left running,
    /// open outside Parley, stopped by the person, stranded, a checkout that is not set up, a runner that cannot take turns, a wait for memory, refused permissions. Null where none holds.</summary>
    private static AgentStall? Decided(
        IReadOnlyList<(AgentRecord Agent, IReadOnlyList<WaitingEdge> Waiting)> rows, int owes, bool partial)
    {
        // A person is moving its folder: what that waits for is on its own page, and nothing is wrong.
        if (rows.Any(r => r.Agent.Move is not null))
        {
            return new AgentStall(owes, "its repository is being moved", Activities.NotRunningMark, Alarm: false, partial);
        }

        var stopped = rows.Any(r => r.Agent.Stopped);
        var first = stopped ? "stopped by you, " : "";

        if (rows.Any(r => r.Agent.Unsupervised))
        {
            return new AgentStall(owes, first + "left running by a node that is gone, Parley cannot tell whether it is working", Activities.OutsideMark, Alarm: false, partial);
        }

        if (rows.Any(r => r.Agent.OpenOutside))
        {
            return new AgentStall(owes, first + "open outside Parley, Parley cannot tell whether it is working", Activities.OutsideMark, Alarm: false, partial);
        }

        if (stopped)
        {
            return new AgentStall(owes, "stopped by you", Activities.StoppedMark, Alarm: true, partial);
        }

        // Ended with the broker, which starts it again by itself.
        if (rows.Any(r => r.Agent.Held))
        {
            return new AgentStall(owes, "held while Parley restarts", Activities.StoppedMark, Alarm: true, partial);
        }

        if (rows.All(r => r.Agent.Presence == AgentPresence.Stranded))
        {
            return new AgentStall(owes, "stranded, its machine's node is gone", Activities.StoppedMark, Alarm: true, partial);
        }

        // Its checkout is not set up (feature 065): nothing runs it, and nothing can until a person puts that right.
        if (SetupHolds.HeldAcross(rows.Select(r => r.Agent)) is { } setup)
        {
            return new AgentStall(owes, SetupHolds.Reason(setup.Kind), Activities.StoppedMark, Alarm: true, partial) { Setup = setup };
        }

        var running = rows.Where(r => r.Agent.Presence == AgentPresence.Running).ToList();

        // Its runner cannot take turns (feature 049): ahead of refused permissions, since no turn will run to ask again,
        // and after a stop, which is the person's own choice and says more than the reason does.
        if (running.Select(r => RunnerHolds.HeldBy(r.Agent)).FirstOrDefault(p => p is not null) is { } problem)
        {
            return new AgentStall(owes, RunnerHolds.State(problem, PersonClock.Here), Activities.StoppedMark, Alarm: true, partial)
            {
                Runner = problem,
            };
        }

        // Its start or turn waits for memory (feature 078): ahead of a refusal, since whoever asked again has acted on that, and
        // calm, since it goes on by itself.
        if (rows.Select(r => MemoryHolds.HeldBy(r.Agent)).FirstOrDefault(w => w is not null) is { } wait)
        {
            return new AgentStall(owes, MemoryHolds.State(wait), Activities.RunningMark, Alarm: false, partial) { Memory = wait };
        }

        var refused = running.Select(r => r.Agent.Turns?.LastPermissionDenials ?? 0).DefaultIfEmpty(0).Max();

        if (refused > 0)
        {
            var count = refused == 1 ? "1 permission" : $"{refused.ToString(System.Globalization.CultureInfo.InvariantCulture)} permissions";

            return new AgentStall(owes, $"stopped, {count} refused", Activities.StoppedMark, Alarm: true, partial);
        }

        return null;
    }

    private static WorkItem Item(string project, OwedWork owed) =>
        new(project, owed.Conversation, owed.Exchange, AskLine(owed.Ask), Whole(owed.Ask), owed.Sent, owed.AnswerWaits, owed.Request, owed.From, owed.AskedBy ?? owed.From);

    /// <summary>What was asked, for the tooltip and the list: neutralised, and cut where a message is long, since every
    /// refresh of every open panel draws it.</summary>
    private static string Whole(string ask)
    {
        var cut = HistoryText.Cut(ask, WholeShown);

        return HistoryText.Neutralised(cut.Length < ask.Length ? cut + "…" : cut);
    }

    /// <summary>The boxes under one agent, in order, with how tall each is: what it holds, what waits, then its background
    /// tasks, each kind bounded and the rest counted.</summary>
    private static IEnumerable<(WorkBoxKind Kind, int Height, int Index)> Under(WorkingAgent agent, bool tasks)
    {
        if (agent.Folded)
        {
            yield break;
        }

        if (!tasks)
        {
            // An agent at work with nothing collected still gets a box saying so; a stalled one does not, since nothing it
            // holds is what its own box already says.
            for (var i = 0; i < Math.Max(agent.Stalled is null ? 1 : 0, Math.Min(agent.Current.Count, MostHeld)); i++)
            {
                yield return (WorkBoxKind.Now, 70, i);
            }

            if (agent.Current.Count > MostHeld)
            {
                yield return (WorkBoxKind.MoreHeld, 30, agent.Current.Count - MostHeld);
            }

            for (var i = 0; i < Math.Min(agent.Queued.Count, MostQueued); i++)
            {
                yield return (WorkBoxKind.Queued, 66, i);
            }

            if (agent.Queued.Count > MostQueued)
            {
                yield return (WorkBoxKind.MoreQueued, 30, agent.Queued.Count - MostQueued);
            }

            // What was read is drawn; that more was not is said, so nothing drawn claims to be all it holds or owes.
            if (agent.PartlyRead && agent.Current.Count + agent.Queued.Count > 0)
            {
                yield return (WorkBoxKind.NotRead, 30, 0);
            }

            yield break;
        }

        for (var i = 0; i < Math.Min(agent.Background, MostTasks); i++)
        {
            yield return (WorkBoxKind.Task, 44, i);
        }

        if (agent.Background > MostTasks)
        {
            yield return (WorkBoxKind.MoreTasks, 30, agent.Background - MostTasks);
        }
    }

    /// <summary>Lays the picture out in one column: Parley, then each agent with its work and then its background tasks
    /// under it, joined by a line down the left margin.</summary>
    private static (List<WorkBox> Boxes, List<WorkEdge> Edges, int Height) LayNarrow(List<WorkingAgent> working)
    {
        var boxes = new List<WorkBox>();
        var edges = new List<WorkEdge>();
        const int rail = 32;
        const int itemX = 44;
        const int itemW = Narrow - itemX - 12;

        boxes.Add(new WorkBox(WorkBoxKind.Root, 20, 16, 240, 52, null, 0));
        var y = 100;
        var from = 42;

        for (var a = 0; a < working.Count; a++)
        {
            var agent = working[a];
            var h = AgentHeight(agent);

            edges.Add(new WorkEdge("agent", $"M 20 {from} L 10 {from} L 10 {y + 30} L 20 {y + 30}"));
            boxes.Add(new WorkBox(WorkBoxKind.Agent, 20, y, Narrow - 32, h, a, 0));

            var iy = y + h + 16;

            foreach (var tasks in new[] { false, true })
            {
                var path = new System.Text.StringBuilder(tasks ? $"M {rail} {iy - 12}" : $"M {rail} {y + h}");
                var any = false;

                foreach (var (kind, height, index) in Under(agent, tasks))
                {
                    boxes.Add(new WorkBox(kind, itemX, iy, itemW, height, a, index));
                    path.Append($" L {rail} {iy + 20} L {itemX} {iy + 20} M {rail} {iy + 20}");
                    iy += height + 12;
                    any = true;
                }

                if (any)
                {
                    edges.Add(new WorkEdge(tasks ? "task" : "now", path.ToString()));
                }
            }

            from = y + 30;
            y = agent.Folded ? y + h + 24 : iy + 28;
        }

        return (boxes, edges, Math.Max(y - 16, 100));
    }

    /// <summary>Lays the picture out top to bottom: Parley, then each agent with its work down the left and its background
    /// tasks down the right.</summary>
    private static (List<WorkBox> Boxes, List<WorkEdge> Edges, int Height) LayWide(List<WorkingAgent> working)
    {
        var boxes = new List<WorkBox>();
        var edges = new List<WorkEdge>();
        const int rootW = 240;
        const int agentW = 320;
        const int mid = Wide / 2;

        boxes.Add(new WorkBox(WorkBoxKind.Root, mid - (rootW / 2), 16, rootW, 52, null, 0));
        var y = 116;
        var spineFrom = 68;

        for (var a = 0; a < working.Count; a++)
        {
            var agent = working[a];
            var h = AgentHeight(agent);

            edges.Add(new WorkEdge("agent", $"M {mid} {spineFrom} L {mid} {y}"));
            boxes.Add(new WorkBox(WorkBoxKind.Agent, mid - (agentW / 2), y, agentW, h, a, 0));

            var top = y + h + 36;
            var bottoms = new int[2];

            // Down the left what it holds and what waits for it; down the right its background tasks.
            foreach (var tasks in new[] { false, true })
            {
                var x = tasks ? Right : Left;
                var gap = tasks ? 12 : 14;
                var at = top;

                foreach (var (kind, height, index) in Under(agent, tasks))
                {
                    boxes.Add(new WorkBox(kind, x, at, Column, height, a, index));
                    at += height + gap;
                }

                if (at > top)
                {
                    var turn = tasks ? mid + 60 : mid - 60;
                    var down = x + 24;
                    edges.Add(new WorkEdge(tasks ? "task" : "now", $"M {turn} {y + h} L {turn} {y + h + 18} L {down} {y + h + 18} L {down} {at - gap}"));
                }

                bottoms[tasks ? 1 : 0] = at;
            }

            spineFrom = y + h;
            // A folded agent has nothing under it, so the next one follows close.
            y = agent.Folded ? y + h + 36 : Math.Max(bottoms[0], bottoms[1]) + 40;
        }

        return (boxes, edges, Math.Max(y - 20, 100));
    }

    /// <summary>How tall an agent's box is: a stalled agent's has a third line, for what it owes.</summary>
    private static int AgentHeight(WorkingAgent agent) => agent.Stalled is null ? 60 : 78;
}
