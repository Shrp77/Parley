using Parley.Client;
using Parley.Client.Rendering;
using Parley.Client.Views;
using Parley.Core;

namespace Parley.Web.Pages;

/// <summary>Reads what the picture of work under way, and All Agents' Held-up work, are drawn from: each project's registry,
/// its wait-for graph, and what the agents drawn owe (feature 044).</summary>
/// <remarks>
/// <para>
/// <b>One reading for both pages</b>, so the graph and Held-up work are drawn from the same facts and <see cref="WorkNow"/>'s
/// one rule decides who is stalled on both.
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

    /// <summary>Reads every project the console serves.</summary>
    /// <param name="directory">The projects and their brokers.</param>
    /// <param name="projects">The projects whose owed work is read; none is every project. Every registry and wait-for graph is
    /// read whatever is chosen, since who is drawn is decided across them all.</param>
    /// <param name="agents">The agent names whose owed work is read; none is every agent.</param>
    /// <param name="now">Now.</param>
    /// <param name="token">Cancels the reads.</param>
    /// <returns>What each project's broker returned, in the directory's order.</returns>
    public static async Task<IReadOnlyList<WorkInput>> ReadAsync(
        BrokerDirectory directory,
        IReadOnlyCollection<string> projects,
        IReadOnlyCollection<string> agents,
        DateTimeOffset now,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(agents);

        var read = new List<(string Name, BrokerClient Broker, IReadOnlyList<AgentRecord>? Agents, IReadOnlyList<WaitingEdge>? Waiting, string? Problem)>();

        foreach (var served in directory.Projects)
        {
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
        var inputs = new List<WorkInput>();

        foreach (var (name, broker, roster, waiting, problem1) in read)
        {
            var owed = new List<OwedWork>();
            var problem = problem1;

            var shown = drawn[name]
                .Where(a => agents.Count == 0 || agents.Contains(a))
                .ToHashSet(StringComparer.Ordinal);

            if (waiting is not null && shown.Count > 0 && (projects.Count == 0 || projects.Contains(name)))
            {
                problem ??= await ReadOwedAsync(broker, waiting, shown, owed, token).ConfigureAwait(false);
            }

            inputs.Add(new WorkInput(name, roster, owed, problem, waiting));
        }

        return inputs;
    }

    /// <summary>Reads what the drawn agents owe in one project: the exchanges waiting on them, and for each, whether they
    /// have collected the message they owe an answer to.</summary>
    /// <returns>Why it could not be read in full, or null.</returns>
    private static async Task<string?> ReadOwedAsync(
        BrokerClient broker, IReadOnlyList<WaitingEdge> waiting, HashSet<string> busy, List<OwedWork> owed, CancellationToken token)
    {
        var exchanges = waiting
            .Where(e => busy.Contains(e.WaitedOn.Value))
            .Select(e => (e.ExchangeId, Owner: e.WaitedOn))
            .Distinct()
            .OrderBy(e => e.ExchangeId)
            .ToList();

        // The oldest first, and no more than a bounded number: a peer can send an agent any number of requests, and each
        // refresh of every open view would otherwise read them all.
        string? problem = exchanges.Count > MostExchanges
            ? $"Only the oldest {MostExchanges} of {exchanges.Count} exchanges its working agents owe are shown."
            : null;
        var byConversation = new Dictionary<string, List<(long ExchangeId, AgentName Owner)>>(StringComparer.Ordinal);

        foreach (var exchange in exchanges.Take(MostExchanges))
        {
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
                    problem ??= $"Only the first {MostConversations} conversations its working agents owe work in are shown.";

                    continue;
                }

                byConversation[conversation] = list = [];
            }

            list.Add(exchange);
        }

        foreach (var (conversation, list) in byConversation)
        {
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

                owed.Add(new OwedWork(
                    exchangeId, owner, conversation, ask, request?.CreatedUtc ?? last.CreatedUtc, last.DeliveredUtc is not null, reply,
                    request?.Id, request?.From));
            }
        }

        return problem;
    }
}
