using System.Globalization;
using Parley.Core;

namespace Parley.Client.Views;

/// <summary>An open Request in a conversation, and the message that is its entry there.</summary>
/// <param name="Exchange">The exchange.</param>
/// <param name="Entry">The exchange's first message in this conversation: its Request.</param>
public readonly record struct OpenRequest(long Exchange, long Entry);

/// <summary>How many agents are at work, or are not, in the parts a narrow surface may shorten.</summary>
/// <param name="Count">How many.</param>
/// <param name="Agents">For example <c>agents are</c>, which may be left out of sight where there is no room.</param>
/// <param name="Doing">For example <c>not working</c>, which with the count is always shown.</param>
public readonly record struct AgentCount(int Count, string Agents, string Doing)
{
    /// <inheritdoc/>
    public override string ToString() => $"{Count.ToString(CultureInfo.InvariantCulture)} {Agents} {Doing}";
}

/// <summary>What one agent is doing about the open Requests of a conversation, said on one of them (feature 076).</summary>
/// <param name="Agent">The agent, as this conversation names it.</param>
/// <param name="On">The Request it is said on.</param>
/// <param name="Also">The other open Requests here that it holds, oldest first.</param>
/// <param name="Busy">What it has running, or null when it has stopped.</param>
/// <param name="Resting">That it owes a word and is not working, or null while it is at work.</param>
/// <remarks>
/// <para>
/// <b>One entry an agent, on one Request.</b> A turn and a helper say nothing of which Request they are for (SPEC.md §11.6), so an
/// agent that holds several is shown on the newest, with the others named, rather than claimed for each.
/// </para>
/// <para>
/// <b>Whether it is busy is <see cref="Activities"/>' and whether it has stopped is <see cref="NotWorkingHere"/>'s.</b> This only says
/// where, for both surfaces.
/// </para>
/// </remarks>
public sealed record WorkHere(
    AgentName Agent, OpenRequest On, IReadOnlyList<OpenRequest> Also, Activity? Busy, NotWorkingHere? Resting)
{
    /// <summary>Gets how many sub-agents and commands it has running.</summary>
    public int Helpers => Busy?.BackgroundTasks ?? 0;

    /// <summary>Who is at work on this conversation's open Requests, and who owes a word on one and is not working.</summary>
    /// <param name="export">The conversation.</param>
    /// <param name="waiting">The project's wait-for graph.</param>
    /// <param name="activity">What each agent is doing, from <see cref="Activities.Of"/>.</param>
    /// <param name="resting">Who is not working, from <see cref="NotWorkingHere.Of"/>.</param>
    /// <returns>One entry for each agent, in the order of the Requests they are said on.</returns>
    /// <remarks>
    /// <para>
    /// <b>An agent holds a Request it has collected and not sent a Result for</b> (SPEC.md §5.0), whoever sent it and whoever has the
    /// next word: a progress note does not end the work. One that holds none here, and owes the next word on a Request of its own whose
    /// reply it has collected (§5.6), is said on that one.
    /// </para>
    /// <para>
    /// The same agent, with the same helpers, is said in every conversation where it holds a Request.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<WorkHere> Of(
        ConversationExport export,
        IReadOnlyList<WaitingEdge> waiting,
        IReadOnlyDictionary<AgentName, Activity> activity,
        IReadOnlyList<NotWorkingHere> resting)
    {
        ArgumentNullException.ThrowIfNull(export);
        ArgumentNullException.ThrowIfNull(waiting);
        ArgumentNullException.ThrowIfNull(activity);
        ArgumentNullException.ThrowIfNull(resting);

        var open = export.Exchanges.Where(e => e.State == ExchangeState.Open).Select(e => e.ExchangeId).ToHashSet();
        var threads = export.Messages.Where(message => open.Contains(message.ExchangeId))
            .GroupBy(message => message.ExchangeId)
            .ToDictionary(thread => thread.Key, thread => thread.OrderBy(message => message.Id).ToList());
        var held = threads.Values.Select(thread => thread[0])
            .Where(first => first is { Type: MessageType.Request, DeliveredUtc: not null })
            .OrderBy(first => first.Id)
            .ToLookup(first => first.To, first => new OpenRequest(first.ExchangeId, first.Id));

        var found = new List<WorkHere>();

        foreach (var (agent, doing) in activity)
        {
            if (doing.Doing is not (Doing.Working or Doing.Background))
            {
                continue;
            }

            var holds = held[agent].ToList();

            if (holds.Count == 0)
            {
                holds = OwnRequests(agent);
            }

            if (holds.Count > 0)
            {
                found.Add(new WorkHere(agent, holds[^1], holds[..^1], doing, null));
            }
        }

        // One read may still find an agent resting while another has it at work: what it is doing wins.
        found.AddRange(resting
            .Where(rest => threads.ContainsKey(rest.Exchange) && found.All(entry => entry.Agent != rest.Agent))
            .Select(rest => new WorkHere(
                rest.Agent,
                new OpenRequest(rest.Exchange, threads[rest.Exchange][0].Id),
                [.. held[rest.Agent].Where(other => other.Exchange != rest.Exchange)],
                null,
                rest))
            .ToList());

        return [.. found.OrderBy(entry => entry.On.Entry).ThenBy(entry => entry.Agent.Value, StringComparer.Ordinal)];

        List<OpenRequest> OwnRequests(AgentName agent) =>
        [
            .. waiting
                .Where(edge => edge.WaitedOn == agent && threads.TryGetValue(edge.ExchangeId, out var thread)
                    && thread[0] is { Type: MessageType.Request } first && first.From == agent
                    && thread.FindLast(message => message.To == agent) is { DeliveredUtc: not null })
                .Select(edge => new OpenRequest(edge.ExchangeId, threads[edge.ExchangeId][0].Id))
                .Distinct()
                .OrderBy(request => request.Entry),
        ];
    }

    /// <summary>What follows the agent's name while it is at work.</summary>
    public const string IsWorking = "is working on this";

    /// <summary>How many agents are at work, or are not, as said before their names.</summary>
    /// <param name="alike">The agents, all at work or all resting. Not empty.</param>
    /// <returns>For example <c>2 agents are working</c> or <c>1 agent is not working</c>, in its parts.</returns>
    /// <remarks>Where it is not known that one has stopped, it claims no more than that agent's own notice does.</remarks>
    public static AgentCount AgentsSay(IReadOnlyList<WorkHere> alike)
    {
        ArgumentNullException.ThrowIfNull(alike);

        var agents = alike.Count == 1 ? "agent" : "agents";
        var are = alike.Count == 1 ? "agent is" : "agents are";

        return alike.All(entry => entry.Busy is not null) ? new(alike.Count, are, "working")
            : alike.Any(entry => entry.Resting?.Reason == RestReason.Unsure) ? new(alike.Count, agents, "may not be working")
            : alike.All(entry => entry.Resting?.Reason == RestReason.Memory) ? new(alike.Count, are, MemoryHolds.Reason)
            // One that waits for memory has work and goes on by itself, so it is never counted as not working.
            : alike.Any(entry => entry.Resting?.Reason == RestReason.Memory) ? new(alike.Count, are, "held up")
            : new(alike.Count, are, "not working");
    }

    /// <summary>What is said before the numbers of the other Requests an agent holds.</summary>
    /// <param name="others">How many others.</param>
    /// <returns>For example <c>It also holds exchange</c>, which its number follows.</returns>
    public static string AlsoHolds(int others) => others == 1 ? "It also holds exchange" : "It also holds exchanges";

    /// <summary>What is said after the other Requests an agent at work holds.</summary>
    /// <param name="others">How many others.</param>
    /// <returns>The sentence.</returns>
    public static string CannotTell(int others) =>
        others == 1 ? "Parley can’t tell which one it is on." : "Parley can’t tell which of them it is on.";

    /// <summary>How many helpers, as the button that lists them says it.</summary>
    /// <param name="helpers">How many.</param>
    /// <returns>For example <c>3 helpers</c>.</returns>
    public static string HelpersSay(int helpers) =>
        helpers == 1 ? "1 helper" : helpers.ToString(CultureInfo.InvariantCulture) + " helpers";

    /// <summary>What an agent at work is said to be doing, on a surface that writes it in lines.</summary>
    /// <param name="name">The agent's name, as the surface shows it.</param>
    /// <param name="now">Now, for how long its turn has run.</param>
    /// <returns>For example <c>◆ orders is working on this with 3 helpers, 6m</c>, then a line for the others it holds.</returns>
    /// <remarks>Only for an entry whose <see cref="Busy"/> is not null.</remarks>
    public IReadOnlyList<string> Lines(string name, DateTimeOffset now)
    {
        if (Busy is not { } busy)
        {
            return [];
        }

        var first = $"{Activities.Mark(busy)} {name} {IsWorking}"
            + (Helpers > 0 ? $" with {HelpersSay(Helpers)}" : string.Empty)
            + (busy is { Doing: Doing.Working, Since: { } since } ? $", {Activities.For(since, now)}" : string.Empty);

        if (Also.Count == 0)
        {
            return [first];
        }

        var numbers = Also.Select(other => "#" + other.Exchange.ToString(CultureInfo.InvariantCulture)).ToList();
        var others = numbers.Count == 1 ? numbers[0] : string.Join(", ", numbers[..^1]) + " and " + numbers[^1];

        return [first, $"{AlsoHolds(Also.Count)} {others}, above. {CannotTell(Also.Count)}"];
    }
}
