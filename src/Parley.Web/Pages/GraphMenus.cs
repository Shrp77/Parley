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
/// <b>Stop and Restart only where the agent's page offers them</b> (<see cref="AgentPost.Stoppable"/>), so the graph never
/// offers an act its page would refuse; Start only on a stalled agent (<see cref="Start"/>). Reply is not offered on a piece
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

    /// <summary>Where an agent's page is, in the project it is busiest in.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The address.</returns>
    public static string AgentPage(WorkingAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        var home = agent.Posts[0];

        return $"/Projects/Agent?project={Enc(home.Project)}&agent={Enc(home.Name)}";
    }

    /// <summary>An agent's entries, after Open its page and the Request form, which the page draws itself.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The entries: Stop and Restart where its page offers them, Freeze or Unfreeze in each project it serves, what it
    /// is responsible for and its conversations.</returns>
    /// <remarks>Freeze is per project, as a freeze is kept (SPEC.md §14); the rest act where it is busiest, the project its
    /// page opens in.</remarks>
    public static IReadOnlyList<GraphEntry> Agent(WorkingAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        var home = agent.Posts[0];
        var at = $"project={Enc(home.Project)}";
        var who = Enc(home.Name);
        var entries = new List<GraphEntry>();

        if (Start(agent) is { } start)
        {
            entries.Add(start);
        }

        if (home.Stoppable)
        {
            entries.Add(new GraphEntry("Stop after its turn", $"/Projects/Act?{at}&action=stop&subject={who}", "remove"));
            entries.Add(new GraphEntry("Restart after its turn", $"/Projects/Act?{at}&action=restart&subject={who}", "chevron_right"));
        }

        foreach (var post in agent.Posts)
        {
            var named = string.Equals(post.Name, agent.Name, StringComparison.Ordinal) ? "" : post.Name + " ";
            var where = $" {named}in {post.Project}";

            entries.Add(new GraphEntry(
                (post.Frozen ? "Unfreeze" : "Freeze") + where,
                $"/Projects/Act?project={Enc(post.Project)}&action={(post.Frozen ? "unfreeze" : "freeze")}&subject={Enc(post.Name)}",
                post.Frozen ? "check" : "warning"));
        }

        entries.Add(new GraphEntry("What it is responsible for", $"/Projects/Ownership?{at}#agent-{who}", "description"));
        entries.Add(new GraphEntry("Its conversations", $"/Projects/Agents?{at}&participant={who}", "chat_bubble"));

        return entries;
    }

    /// <summary>Start it, for a stalled agent a start can be asked for.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The entry, in the first project where its row is startable, or null.</returns>
    /// <remarks>
    /// <b>A stalled agent only</b> (the owner, exchange #71, 2026-12-01): an agent at work needs no start, and the menu is not
    /// where agents are started in general. Startable is narrower than the agent's page (<see cref="AgentPost.Startable"/>):
    /// a frozen agent is offered Unfreeze instead, since the broker refuses its start, and an agent frozen in any project it
    /// serves is frozen here, since its rows are one process. The link is to the Start page, which
    /// describes the act and asks before anything is sent; nothing starts from here.
    /// </remarks>
    public static GraphEntry? Start(WorkingAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return agent.Stalled is not null && agent.Posts.FirstOrDefault(p => p.Startable) is { } post
            ? new GraphEntry("Start it", $"/Projects/Act?project={Enc(post.Project)}&action=start&subject={Enc(post.Name)}", "chevron_right")
            : null;
    }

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

        var post = agent.Posts.FirstOrDefault(p => p.Project == agent.TasksProject) ?? agent.Posts[0];

        return $"/Projects/Agent?project={Enc(post.Project)}&agent={Enc(post.Name)}";
    }

    private static string Enc(string value) => Uri.EscapeDataString(value);
}
