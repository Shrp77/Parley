namespace Parley.Core;

/// <summary>An open Request an agent holds: it collected it and has sent no Result, or it asked it, collected the reply and owes the next
/// word (SPEC.md §11.6).</summary>
/// <param name="Agent">The agent.</param>
/// <param name="Conversation">The conversation the Request is in.</param>
/// <param name="Exchange">The exchange.</param>
public readonly record struct HeldRequest(AgentName Agent, string Conversation, long Exchange)
{
    /// <summary>Who holds what, among open exchanges.</summary>
    /// <param name="open">The open exchanges.</param>
    /// <returns>Each held Request, by exchange number.</returns>
    /// <remarks>
    /// An agent holds a Request it has collected and not sent a Result for, whoever has the next word: a progress note does not end the
    /// work. One that holds none in a conversation, and owes the next word there on a Request of its own whose reply it has collected
    /// (SPEC.md §5.6), holds that one.
    /// </remarks>
    public static IReadOnlyList<HeldRequest> Of(IEnumerable<OpenWork> open)
    {
        ArgumentNullException.ThrowIfNull(open);

        var all = open.ToList();
        var received = all.Where(work => work.Collected)
            .Select(work => new HeldRequest(work.Receiver, work.Conversation, work.Exchange))
            .ToList();
        var holders = received.Select(request => (request.Agent, request.Conversation)).ToHashSet();

        return
        [
            .. received.Concat(all
                    .Where(work => work.ReplyRead && work.OwedBy == work.Requester
                        && !holders.Contains((work.Requester, work.Conversation)))
                    .Select(work => new HeldRequest(work.Requester, work.Conversation, work.Exchange)))
                .OrderBy(request => request.Exchange),
        ];
    }
}

/// <summary>An open exchange, with what decides who holds it.</summary>
/// <param name="Exchange">The exchange.</param>
/// <param name="Conversation">The conversation it is in.</param>
/// <param name="Requester">Who asked.</param>
/// <param name="Receiver">Who was asked.</param>
/// <param name="OwedBy">Who has the next word.</param>
/// <param name="Collected">Whether the receiver has collected the Request.</param>
/// <param name="ReplyRead">Whether the requester has collected the newest message sent to it on this exchange.</param>
public sealed record OpenWork(
    long Exchange, string Conversation, AgentName Requester, AgentName Receiver, AgentName OwedBy, bool Collected, bool ReplyRead);

/// <summary>Where one agent is at work.</summary>
/// <param name="Agent">The agent.</param>
/// <param name="Conversation">The conversation.</param>
/// <param name="Exchange">The exchange, or null when the agent named only the conversation.</param>
/// <param name="Linked">Whether the agent said so itself, with a task's link, rather than holding the Request while busy.</param>
public sealed record WorkPlace(AgentName Agent, string Conversation, long? Exchange, bool Linked);

/// <summary>What the state tags of a project's conversations are drawn from.</summary>
/// <param name="Working">Each conversation somebody is at work on, and who.</param>
/// <param name="WaitingOnPerson">Each conversation in which the person has the next word on an open exchange.</param>
/// <param name="Unknown">The agents nobody can say are at work or not.</param>
public sealed record ConversationsAtWork(
    IReadOnlyDictionary<string, IReadOnlyList<AgentName>> Working,
    IReadOnlySet<string> WaitingOnPerson,
    IReadOnlySet<AgentName> Unknown);

/// <summary>Says which conversations agents are at work on (SPEC.md §11.6).</summary>
/// <remarks>
/// <para>
/// <b>One rule, for the broker and for every surface.</b> An agent works on a conversation while it is busy and holds an open Request
/// there; while a task of its runs that it linked to an exchange there, open or closed, or to the conversation; and, once such a task
/// has ended, until the turn that reads the result has ended.
/// </para>
/// <para>
/// A turn, or a task with no link, of an agent that holds nothing there is no evidence, and nothing is claimed for it.
/// </para>
/// </remarks>
public static class ConversationWork
{
    /// <summary>Where each agent is at work.</summary>
    /// <param name="agents">The agents of one project.</param>
    /// <param name="held">The open Requests they hold, in the conversations asked about.</param>
    /// <param name="conversationOf">Which conversation of the same project an exchange is in, or null for one that is not asked about or
    /// does not exist. Numbers repeat between projects, so it never looks in another.</param>
    /// <returns>One entry for each agent and place. A place found both ways is there once each way.</returns>
    public static IReadOnlyList<WorkPlace> Of(
        IEnumerable<AgentAtWork> agents, IEnumerable<HeldRequest> held, Func<long, string?> conversationOf)
    {
        ArgumentNullException.ThrowIfNull(agents);
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(conversationOf);

        var holds = held.ToLookup(request => request.Agent);
        var places = new List<WorkPlace>();

        foreach (var agent in agents)
        {
            if (agent.Now is Busy.Turn or Busy.Background)
            {
                places.AddRange(holds[agent.Agent].Select(request =>
                    new WorkPlace(agent.Agent, request.Conversation, request.Exchange, Linked: false)));
            }

            foreach (var link in agent.Links)
            {
                if (link.Kind == TaskLinkKind.Conversation)
                {
                    places.Add(new WorkPlace(agent.Agent, link.Target, null, Linked: true));
                }
                else if (ExchangeOf(link) is { } number && conversationOf(number) is { } conversation)
                {
                    places.Add(new WorkPlace(agent.Agent, conversation, number, Linked: true));
                }
            }
        }

        return [.. places.Distinct()];
    }

    /// <summary>The exchange a link names.</summary>
    /// <param name="link">The link.</param>
    /// <returns>Its number, or null for a link to anything else.</returns>
    public static long? ExchangeOf(TaskLink link)
    {
        ArgumentNullException.ThrowIfNull(link);

        return link.Kind == TaskLinkKind.Exchange
            && long.TryParse(link.Target, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
                ? number
                : null;
    }
}
