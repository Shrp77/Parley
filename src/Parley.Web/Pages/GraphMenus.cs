using Parley.Client.Rendering;
using Parley.Client.Views;
using Parley.Core;

namespace Parley.Web.Pages;

/// <summary>One entry in the menu a node of the graph opens (feature 044).</summary>
/// <param name="Label">What it says.</param>
/// <param name="Href">Where it goes: a page the console already has, read with a GET.</param>
/// <param name="Icon">Its glyph's name in the console's icon font.</param>
/// <param name="External">Whether it leaves the console (a background task's web address), so it opens in a new tab with no
/// referrer.</param>
public sealed record GraphEntry(string Label, string Href, string Icon, bool External = false);

/// <summary>What each node of the graph offers: links to the pages that already do each thing, and nothing else.</summary>
/// <remarks>
/// <para>
/// <b>Every entry is a door, never the act</b> (the owner's approval, exchange #71). Start, Stop, Restart, Freeze and Unfreeze go to
/// <c>Projects/Act</c>, which describes the act and asks before anything happens; Move and Spin off go to their own pages,
/// which show what would happen first. Retire, Purge and Kill are not offered: they stay on the agent's page, behind the
/// typed name.
/// </para>
/// <para>
/// <b>Every act on an agent is read from one decision</b> (<see cref="WorkingAgent.Offers"/>), made across every project that
/// serves it whatever the filter chose, never from one project's row: Start, Stop and Restart where that decision says, each
/// in the project it names, and the links in its home, named for it where it serves several. Only Freeze and Unfreeze read
/// each project's row (<see cref="Freezes"/>), because a freeze is kept per project. <c>OfferedActsReadOneDecisionTests</c>
/// fails a menu or card that reads a row any other way. Reply is not offered on a piece
/// of work, as the owner decided: the graph draws exchanges whose next word is the agent's, and an open exchange has one edge,
/// on whoever holds that word (SPEC.md §7.2), so the person's reply to a question is found in the conversation, which Open
/// reaches.
/// </para>
/// <para>
/// Here rather than in the page so each node's entries are one list, held by one set of tests, and the picture's menus, the
/// list after it and All Agents' Held-up work cannot come to offer different things.
/// </para>
/// </remarks>
public static class GraphMenus
{
    /// <summary>Parley's own entries: the Inbox and each project's Health.</summary>
    /// <param name="projects">The projects the console serves.</param>
    /// <returns>The entries.</returns>
    public static IReadOnlyList<GraphEntry> Root(IReadOnlyList<string> projects)
    {
        ArgumentNullException.ThrowIfNull(projects);

        return
        [
            new GraphEntry("Inbox", "/Inbox", "inbox"),
            .. projects.Select(p => new GraphEntry(
                projects.Count == 1 ? "Health" : $"Health of {p}", $"/Projects/Health?project={Enc(p)}", "info")),
        ];
    }

    /// <summary>Open its page, in its home.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The entry, named for its project where the agent serves several.</returns>
    public static GraphEntry Page(WorkingAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        var home = agent.Offers.Home;

        return new GraphEntry(
            "Open its page" + agent.Offers.In(home), $"/Projects/Agent?project={Enc(home.Project)}&agent={Enc(home.Name)}", "description");
    }

    /// <summary>Where an agent's page is, in its home.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The address.</returns>
    public static string AgentPage(WorkingAgent agent) => Page(agent).Href;

    /// <summary>What Send it a Request says, and where its conversation is started: its home.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The label, the project and the agent's name there.</returns>
    public static (string Label, string Project, string Name) Request(WorkingAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        var home = agent.Offers.Home;

        return ("Send it a Request" + agent.Offers.In(home), home.Project, home.Name);
    }

    /// <summary>An agent's entries, after Open its page and the Request form, which the page draws itself.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The entries: Start, Stop and Restart where its offers say, Freeze or Unfreeze in each project it serves, what
    /// it is responsible for and its conversations.</returns>
    /// <remarks>Freeze is per project, as a freeze is kept (SPEC.md §14); Start, Stop and Restart each act in the project the
    /// agent-wide decision names; the rest open in its home.</remarks>
    public static IReadOnlyList<GraphEntry> Agent(WorkingAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        var offers = agent.Offers;
        var home = offers.Home;
        var at = $"project={Enc(home.Project)}";
        var who = Enc(home.Name);
        var entries = new List<GraphEntry>();

        if (Start(agent) is { } start)
        {
            entries.Add(start);
        }

        if (offers.Stop is { } stop)
        {
            entries.Add(new GraphEntry("Stop after its turn" + offers.In(stop), Act(stop, "stop"), "remove"));
        }

        if (offers.Restart is { } restart)
        {
            entries.Add(new GraphEntry("Restart after its turn" + offers.In(restart), Act(restart, "restart"), "chevron_right"));
        }

        if (Unknown(agent) is { } unknown)
        {
            entries.Add(unknown);
        }

        if (Move(agent) is { } move)
        {
            entries.Add(move);
        }

        entries.AddRange(Freezes(agent));
        entries.Add(new GraphEntry("What it is responsible for" + offers.In(home), $"/Projects/Ownership?{at}#agent-{who}", "description"));
        entries.Add(Conversations(agent));

        return entries;
    }

    /// <summary>Its conversations, in its home.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The entry, named for its project where the agent serves several.</returns>
    public static GraphEntry Conversations(WorkingAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        var home = agent.Offers.Home;

        return new GraphEntry(
            "Its conversations" + agent.Offers.In(home), $"/Projects/Agents?project={Enc(home.Project)}&participant={Enc(home.Name)}", "chat_bubble");
    }

    /// <summary>Freeze or Unfreeze in each project the agent serves, whatever the filter chose.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>One entry for each project: Unfreeze where it is frozen there, Freeze elsewhere.</returns>
    /// <remarks>The one place a project's own row is read for an act: a freeze is kept per project (SPEC.md §14), so each is
    /// lifted where it was recorded.</remarks>
    public static IReadOnlyList<GraphEntry> Freezes(WorkingAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return [.. FreezeEntries(agent).Select(f => f.Entry)];
    }

    /// <summary>The Unfreeze entries alone, for Held-up work, where a frozen agent is offered what lifts its freeze.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>An Unfreeze for each project it is frozen in.</returns>
    public static IReadOnlyList<GraphEntry> Unfreezes(WorkingAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return [.. FreezeEntries(agent).Where(f => f.Unfreeze).Select(f => f.Entry)];
    }

    /// <summary>The steps of the move of its repository, where a person is making one.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The entry, in its home, or null.</returns>
    public static GraphEntry? Move(WorkingAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return agent.Offers is { Moving: true, Home: { } home }
            ? new GraphEntry(Parley.Client.Views.Moves.See, Projects.MoveModel.Steps(home), "open_in_new")
            : null;
    }

    // Not while its repository is being moved: the move's own page ends that, and says what to do with the folder first.
    private static IEnumerable<(bool Unfreeze, GraphEntry Entry)> FreezeEntries(WorkingAgent agent) =>
        agent.Offers.Moving ? [] : agent.Posts.Select(post => (post.Frozen, new GraphEntry(
            (post.Frozen ? "Unfreeze" : "Freeze")
                + $" {(string.Equals(post.Name, agent.Name, StringComparison.Ordinal) ? "" : post.Name + " ")}in {post.Project}",
            Act(new ActIn(post.Project, post.Name), post.Frozen ? "unfreeze" : "freeze"),
            post.Frozen ? "check" : "warning")));

    /// <summary>Start it, for a stalled agent a start can be asked for.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The entry, in the project the agent-wide decision names, or null.</returns>
    /// <remarks>
    /// <b>A stalled agent only</b> (the owner, exchange #71, 2026-12-01): an agent at work needs no start, and the menu is not
    /// where agents are started in general. Stalled means an alarmed stall: an agent drawn calm, such as one waiting on
    /// another agent with everything it owes collected and read, is offered no start, since starting it would only have it
    /// wait again. <see cref="AgentOffers.Start"/> is narrower than the agent's page, since its rows
    /// are one process: none is offered while, in any project it serves, it is frozen, open outside Parley, left running by a
    /// node that is gone or running, or while any project's registry could not be read or a project could not be listed, where
    /// a freeze is not known (FR-025). The link
    /// is to the Start page, which describes the act and asks before anything is sent; nothing starts from here.
    /// </remarks>
    public static GraphEntry? Start(WorkingAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        // It waits for memory and goes on by itself; only the person may send it on sooner (feature 078).
        if (agent.Stalled is not null && agent.Offers.Anyway is { } anyway)
        {
            return new GraphEntry(MemoryHolds.Act + agent.Offers.In(anyway), Act(anyway, "start-anyway"), "chevron_right");
        }

        // Not one whose checkout is not set up: its menu and card say what fixes it instead (feature 065).
        return agent.Stalled is { Alarm: true, Setup: null } && agent.Offers.Start is { } post
            ? new GraphEntry("Start it" + agent.Offers.In(post), Act(post, "start"), "chevron_right")
            : null;
    }

    /// <summary>Why Start or Restart is not offered while a registry could not be read or a project could not be listed, as a
    /// line that opens the agent's page; only for an agent that would otherwise have been offered one.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="startOnly">Whether only a withheld Start counts, for Held-up work, whose card offers no Restart.</param>
    /// <returns>The entry, or null where nothing the surface offers was withheld.</returns>
    /// <remarks>Said rather than left out, so the person knows why the acts are missing and where to go instead; never said
    /// about an act the surface would not have shown anyway.</remarks>
    public static GraphEntry? Unknown(WorkingAgent agent, bool startOnly = false)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return (!startOnly || agent.Offers.StartWithheld) && agent.Offers.Unknown is { } why
            ? new GraphEntry($"{why}. See its page", AgentPage(agent), "info")
            : null;
    }

    private static string Act(ActIn at, string action) =>
        $"/Projects/Act?project={Enc(at.Project)}&action={action}&subject={Enc(at.Name)}";

    /// <summary>A held-up exchange's links on All Agents' Held-up work.</summary>
    /// <param name="item">The exchange.</param>
    /// <returns>Open the conversation at it, move it, and close the conversation it is in.</returns>
    /// <remarks>
    /// <b>What the console has for work overtaken by events</b>, as the owner asked: nothing closes one exchange between two
    /// agents (SPEC.md §10.2's <c>close_request</c> is for a Request the person is a party to), so the third entry closes the
    /// conversation, through the force-conclude page that says what closing does and asks for a reason first. A Request the
    /// person sent is offered <c>close_request</c> as well, beside these, as a button rather than a link
    /// (<see cref="ClosesWithoutAnswering"/>), since the Inbox's Close it submits is a POST.
    /// </remarks>
    public static IReadOnlyList<GraphEntry> HeldUp(WorkItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        var work = Work(item);

        return
        [
            work[0],
            work[1],
            new GraphEntry(
                "Close its conversation",
                $"/Projects/Act?project={Enc(item.Project)}&action=forceconclude&subject={Enc(item.Conversation)}",
                "close"),
        ];
    }

    /// <summary>Whether Held-up work offers Close without answering on an exchange: the person's own Request, still
    /// unanswered.</summary>
    /// <param name="item">The exchange.</param>
    /// <returns>True when the person sent its Request.</returns>
    /// <remarks>
    /// <b>The person's own Request only</b> (the owner, exchange #71, 2026-12-01). SPEC.md §10.2's <c>close_request</c>
    /// closes a Request the person is a party to and refuses any other, so a Request between two agents is never offered it:
    /// that one is closed by its receiver, or with its conversation. Where who asked was not read, nothing is offered, since
    /// the broker's refusal would be the person's first sight of the rule.
    /// </remarks>
    public static bool ClosesWithoutAnswering(WorkItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        return item.From is { } from && PersonSeat.Is(from);
    }

    /// <summary>A held or queued exchange's entries.</summary>
    /// <param name="item">The exchange.</param>
    /// <returns>Open the conversation at it, move it, and spin off a new conversation from it.</returns>
    /// <remarks>Opened at its Request, the message that began it; where that was not read, at the conversation, and a
    /// spin-off then starts from the conversation as a whole, as its page allows.</remarks>
    public static IReadOnlyList<GraphEntry> Work(WorkItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        var at = $"project={Enc(item.Project)}&id={Enc(item.Conversation)}";

        return
        [
            new GraphEntry("Open at this exchange", $"/Conversations/Detail?{at}{(item.Request is { } m ? $"#m{m}" : "")}", "chat_bubble"),
            new GraphEntry("Move to another conversation", $"/Conversations/Move?{at}&x={item.Exchange}", "chevron_right"),
            new GraphEntry("Spin off a new conversation", $"/Conversations/SpinOff?{at}{(item.Request is { } from ? $"&from={from}" : "")}", "add"),
        ];
    }

    /// <summary>A background task's entries.</summary>
    /// <param name="agent">The agent running it.</param>
    /// <param name="task">The task, or null where the node named none and a stand-in is drawn.</param>
    /// <param name="atTask">Where the task's row is on the agent's page, which a link to a conversation or file falls back to.</param>
    /// <returns>The link the agent gave for it, where it gave one, then the agent's page.</returns>
    public static IReadOnlyList<GraphEntry> Task(WorkingAgent agent, BackgroundTask? task, string atTask)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(atTask);

        var entries = new List<GraphEntry>();

        if (task?.Link is { } link)
        {
            var (href, external) = TaskLinks.Href(link, agent.TasksProject, atTask);

            if (href is not null)
            {
                entries.Add(new GraphEntry($"Open {TaskWords.Link(link)}", href, "chevron_right", external));
            }
        }

        entries.Add(new GraphEntry("Open the agent", TaskPage(agent), "description"));

        return entries;
    }

    /// <summary>The agent's page in the project that named its tasks, where every one of them is listed.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The address.</returns>
    public static string TaskPage(WorkingAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        var post = agent.Posts.FirstOrDefault(p => p.Project == agent.TasksProject);

        return post is null ? AgentPage(agent) : $"/Projects/Agent?project={Enc(post.Project)}&agent={Enc(post.Name)}";
    }

    private static string Enc(string value) => Uri.EscapeDataString(value);
}
