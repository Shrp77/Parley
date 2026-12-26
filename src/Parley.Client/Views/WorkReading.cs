using Parley.Client.Rendering;
using Parley.Core;

namespace Parley.Client.Views;

/// <summary>Reads what the picture of work under way, All Agents' Held-up work and Start everything (the console's and the
/// terminal's) are drawn from: each project's registry, its wait-for graph, and what the agents drawn owe (feature 044).</summary>
/// <remarks>
/// <para>
/// <b>One reading for every surface that draws held-up work</b>: the web console's graph and Held-up work, and the terminal's
/// Start everything, are drawn from the same facts, and <see cref="WorkNow"/>'s one rule decides who is stalled on each.
/// </para>
/// <para>
/// <b>Reading changes nothing</b>: registries, wait-for graphs, locating an exchange and a whole export are operator reads
/// that take no delivery, so opening either view never marks anything as seen.
/// </para>
/// <para>
/// <b>Only drawn agents cost a read of their conversations.</b> Each project's registry and wait-for graph are read; what an
/// agent owes is read only for an agent the picture draws (at work, or owing work nothing is doing), and for no more than
/// <see cref="MostExchanges"/> exchanges in <see cref="MostConversations"/> conversations a project, so a deployment of idle
/// agents owing nothing costs two small reads a project.
/// </para>
/// </remarks>
public static class WorkReading
{
    /// <summary>The most conversations one project's drawn agents are read in.</summary>
    public const int MostConversations = 30;

    /// <summary>The most exchanges one project's drawn agents are read for.</summary>
    public const int MostExchanges = 100;

    /// <summary>Reads every project the directory serves.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="now">Now.</param>
    /// <param name="token">Cancels the reads.</param>
    /// <returns>What each project's broker returned, in the directory's order, and whether the list of projects read left
    /// one out.</returns>
    /// <remarks>
    /// <b>Every project is read whatever a filter chooses.</b> Whether a stalled agent is waiting on somebody, or left work
    /// uncollected, is decided across every project that serves it (<see cref="WorkNow.Build"/>), so a filter that left a
    /// project's owed work unread would let the graph and Held-up work disagree about the same agent. A filter chooses only
    /// what is drawn.
    /// <para>
    /// <b>The projects read and whether any was left out come from one look</b> (lens 1, round 6 on #120): a project the list
    /// left out may hold a stop, and a second look after the reads could find it repaired and say nothing was left out of
    /// a list that never read it.
    /// </para>
    /// </remarks>
    public static async Task<WorkReadings> ReadAsync(BrokerDirectory directory, DateTimeOffset now, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(directory);

        var look = directory.Read();
        var read = new List<(string Name, BrokerClient Broker, IReadOnlyList<AgentRecord>? Agents, IReadOnlyList<WaitingEdge>? Waiting, string? Problem)>();

        foreach (var served in look.Projects)
        {
            // A read the browser gave up on stops here, before it asks the next broker: a read of a project whose broker
            // never answers is cancelled with the request, and is caught below as that project's problem, so without this
            // every project after it would still be asked for a page nobody will draw (lens 1 on #120).
            token.ThrowIfCancellationRequested();

            var broker = new BrokerClient(directory.ClientFor(served));

            var roster = await BrokerDirectory.ReadAsync(async () =>
                await broker.RegistryAsync(token).ConfigureAwait(false)).ConfigureAwait(false);

            // The wait-for graph is read for every project whose registry answered, not only where an agent is at work: an
            // agent owing work that nothing is doing is found only here.
            var waiting = roster.Value is null
                ? null
                : await BrokerDirectory.ReadAsync(async () =>
                    await broker.WaitingAsync(token).ConfigureAwait(false)).ConfigureAwait(false);

            read.Add((served.Name.Value, broker, roster.Value, waiting?.Value, roster.Problem ?? waiting?.Problem));
        }

        // Who is drawn is decided across every project, as the picture groups an agent: what it owes in a project where
        // its row reads idle is still read when it works, or owes, in another.
        var drawn = WorkNow.DrawnByProject([.. read.Select(r => (r.Name, r.Agents, r.Waiting))], now);
        var working = WorkNow.AtWorkByProject([.. read.Select(r => (r.Name, r.Agents, r.Waiting))], now);
        var first = WorkNow.TurnsOnTheReadByProject([.. read.Select(r => (r.Name, r.Agents, r.Waiting))], now);
        var inputs = new List<WorkInput>();

        foreach (var (name, broker, roster, waiting, problem1) in read)
        {
            token.ThrowIfCancellationRequested();

            var owed = new List<OwedWork>();
            var problem = problem1;

            var shown = drawn[name];

            if (waiting is not null && shown.Count > 0)
            {
                problem ??= await ReadOwedAsync(broker, waiting, shown, first[name], working[name], owed, token).ConfigureAwait(false);
            }

            inputs.Add(new WorkInput(name, roster, owed, problem, waiting));
        }

        return new WorkReadings(inputs, look.Problem is not null);
    }

    /// <summary>Reads what the drawn agents owe in one project: the exchanges waiting on them, and for each, whether they
    /// have collected the message they owe an answer to.</summary>
    /// <returns>Why it could not be read in full, or null.</returns>
    /// <remarks>
    /// <para>
    /// <b>The bound is spent where the verdict turns on it</b> (the owner's decision, lens 1 on PR 120). First the agents
    /// whose verdict turns on what they owe being read in full: waiting on somebody, with no earlier reason to decide them
    /// (<see cref="WorkNow.TurnsOnTheReadByProject"/>, the rule the verdict uses). Then every other agent not at work, then
    /// agents at work, whom nothing read can make stalled.
    /// </para>
    /// <para>
    /// <b>Round by round within each tier</b>: each owner's oldest exchange, then each owner's next, and so on, so a few
    /// exchanges are read in full before a long backlog takes the rest. The conversations are exported in the order their
    /// exchanges were located, so the cap on conversations follows the same order.
    /// </para>
    /// </remarks>
    private static async Task<string?> ReadOwedAsync(
        BrokerClient broker,
        IReadOnlyList<WaitingEdge> waiting,
        HashSet<string> busy,
        HashSet<string> first,
        HashSet<string> working,
        List<OwedWork> owed,
        CancellationToken token)
    {
        var exchanges = waiting
            .Where(e => busy.Contains(e.WaitedOn.Value))
            .Select(e => (e.ExchangeId, Owner: e.WaitedOn))
            .Distinct()
            .GroupBy(e => e.Owner)
            .SelectMany(owner => owner.OrderBy(e => e.ExchangeId).Select((e, round) => (Exchange: e, Round: round)))
            .OrderBy(e => first.Contains(e.Exchange.Owner.Value) ? 0 : working.Contains(e.Exchange.Owner.Value) ? 2 : 1)
            .ThenBy(e => e.Round)
            .ThenBy(e => e.Exchange.ExchangeId)
            .Select(e => e.Exchange)
            .ToList();

        // No more than a bounded number: a peer can send an agent any number of requests, and each refresh of every open view
        // would otherwise read them all.
        string? problem = exchanges.Count > MostExchanges
            ? $"Only {MostExchanges} of the {exchanges.Count} exchanges its agents owe are shown: those of agents whose state depends on them first, then other agents not at work, then agents at work, so some agents may show none of their work."
            : null;
        var byConversation = new Dictionary<string, List<(long ExchangeId, AgentName Owner)>>(StringComparer.Ordinal);

        foreach (var exchange in exchanges.Take(MostExchanges))
        {
            token.ThrowIfCancellationRequested();

            var located = await BrokerDirectory.ReadAsync(async () =>
                await broker.LocateExchangeAsync(exchange.ExchangeId, token).ConfigureAwait(false)).ConfigureAwait(false);

            if (located.Value is not { } conversation)
            {
                // Work left out of the picture is said, never dropped in silence.
                problem ??= located.Problem;

                continue;
            }

            if (!byConversation.TryGetValue(conversation, out var list))
            {
                if (byConversation.Count >= MostConversations)
                {
                    problem ??= $"Only {MostConversations} of the conversations its agents owe work in are shown, in the same order as their exchanges.";

                    continue;
                }

                byConversation[conversation] = list = [];
            }

            list.Add(exchange);
        }

        foreach (var (conversation, list) in byConversation)
        {
            token.ThrowIfCancellationRequested();

            var export = await BrokerDirectory.ReadAsync(async () =>
                await broker.ExportAsync(conversation, token).ConfigureAwait(false)).ConfigureAwait(false);

            if (export.Value is null)
            {
                problem ??= export.Problem;

                continue;
            }

            foreach (var (exchangeId, owner) in list)
            {
                var messages = export.Value.Messages.Where(m => m.ExchangeId == exchangeId).ToList();
                var last = messages.Where(m => m.To == owner).MaxBy(m => m.Id);

                if (last is null)
                {
                    continue;
                }

                var request = messages.Where(m => m.Type == MessageType.Request).MinBy(m => m.Id);
                var ask = Payload.Read(request?.PayloadJson).Said;

                // The latest message to it is what it has or has not collected. When that is a later message than the
                // Request (an answer to its own question, say), it took the work before and a reply is what waits.
                var reply = request is not null && last.Id != request.Id;

                // Where the agent sent the Request itself, the other side asked a question back and that is whose word waits;
                // "asked by" itself would name nobody to judge the work by.
                var askedBy = request?.From == owner ? last.From : request?.From;

                owed.Add(new OwedWork(
                    exchangeId, owner, conversation, ask, request?.CreatedUtc ?? last.CreatedUtc, last.DeliveredUtc is not null, reply,
                    request?.Id, request?.From, askedBy));
            }
        }

        return problem;
    }
}

/// <summary>What one reading of every project found.</summary>
/// <param name="Inputs">What each project's broker returned.</param>
/// <param name="Unlisted">Whether the look at the projects that chose what to read left one out because it could not be read,
/// so whether an agent is stopped in it is not known (FR-025).</param>
/// <remarks>Both from the same look at the projects (<see cref="BrokerDirectory.Read"/>), so neither page asks again.</remarks>
public sealed record WorkReadings(IReadOnlyList<WorkInput> Inputs, bool Unlisted);
