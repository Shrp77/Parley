using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Parley.Client;
using Parley.Client.Rendering;
using Parley.Client.Views;
using Parley.Core;

namespace Parley.Web.Pages;

/// <summary>The picture of what is being worked on now, drawn as a fragment for the panel every page can open (spec 041,
/// reworked by feature 042).</summary>
/// <remarks>
/// <para>
/// <b>Reading it changes nothing</b>: it reads each project's registry, its wait-for graph and the conversations its working
/// agents owe answers in, all operator reads, and takes no delivery, so opening the panel never marks anything as seen. The
/// collapsed panel asks for nothing; the console's script fetches this only while it is open.
/// </para>
/// <para>
/// <b>Only drawn agents cost a read of their conversations.</b> Each project's registry and wait-for graph are read; what an
/// agent owes is read only for an agent the picture draws (at work, or owing work nothing is doing, feature 044), and no
/// more than <see cref="MostConversations"/> conversations a project, so a deployment of idle agents owing nothing costs two
/// small reads a project.
/// </para>
/// <para>
/// A fragment with no layout, fetched by the console's own script and put in place. The filter's choices are sent back as
/// <c>project</c> and <c>agent</c>; the panel's script keeps them. Freeze and Unfreeze are links to the console's own
/// confirmation page, so the picture posts nothing itself.
/// </para>
/// </remarks>
/// <param name="directory">The projects and their brokers.</param>
public sealed class GraphModel(BrokerDirectory directory) : PageModel
{
    /// <summary>The most conversations one project's working agents are read in.</summary>
    private const int MostConversations = 30;

    /// <summary>The most exchanges one project's working agents are read for.</summary>
    private const int MostExchanges = 100;

    /// <summary>The picture, once read.</summary>
    public WorkPicture Picture { get; private set; } = WorkNow.Build([], DateTimeOffset.Now);

    /// <summary>When the brokers answered.</summary>
    public DateTimeOffset AsOf { get; private set; }

    /// <summary>The projects chosen in the filter.</summary>
    public IReadOnlyList<string> ChosenProjects { get; private set; } = [];

    /// <summary>The agents chosen in the filter.</summary>
    public IReadOnlyList<string> ChosenAgents { get; private set; } = [];

    /// <summary>Reads every project this console serves.</summary>
    /// <param name="project">The projects chosen in the filter; none is every project.</param>
    /// <param name="agent">The agents chosen in the filter; none is every agent.</param>
    /// <param name="narrow">Whether the panel is as narrow as a phone, so the picture is drawn in one column.</param>
    /// <param name="fold">The agents the person folded in the picture.</param>
    /// <returns>The fragment.</returns>
    public async Task<IActionResult> OnGetAsync(
        [FromQuery] string[]? project, [FromQuery] string[]? agent, [FromQuery] bool narrow = false, [FromQuery] string[]? fold = null)
    {
        var token = HttpContext.RequestAborted;
        var now = DateTimeOffset.UtcNow;
        var served = directory.Projects.Select(p => p.Name.Value).ToHashSet(StringComparer.Ordinal);

        ChosenProjects = [.. (project ?? []).Where(served.Contains).Distinct(StringComparer.Ordinal)];
        // Held to the name grammar, so a chip never draws a character that could reorder or hide its text.
        ChosenAgents = [.. (agent ?? []).Where(a => AgentName.TryCreate(a, out _)).Distinct(StringComparer.Ordinal).Take(200)];

        var read = new List<(string Name, BrokerClient Broker, IReadOnlyList<AgentRecord>? Agents, IReadOnlyList<WaitingEdge>? Waiting, string? Problem)>();

        foreach (var served1 in directory.Projects)
        {
            var broker = new BrokerClient(directory.ClientFor(served1));

            var roster = await BrokerDirectory.ReadAsync(async () =>
                await broker.RegistryAsync(token).ConfigureAwait(false)).ConfigureAwait(false);

            // The wait-for graph is read for every project whose registry answered, not only where an agent is at work: an
            // agent owing work that nothing is doing is found only here (feature 044).
            var waiting = roster.Value is null
                ? null
                : await BrokerDirectory.ReadAsync(async () =>
                    await broker.WaitingAsync(token).ConfigureAwait(false)).ConfigureAwait(false);

            read.Add((served1.Name.Value, broker, roster.Value, waiting?.Value, roster.Problem ?? waiting?.Problem));
        }

        // Who is drawn is decided across every project, as the picture groups an agent: what it owes in a project where
        // its row reads idle is still read when it works, or owes, in another.
        var drawn = WorkNow.DrawnByProject([.. read.Select(r => (r.Name, r.Agents, r.Waiting))], now);
        var inputs = new List<WorkInput>();

        foreach (var (name, broker, agents, waiting, problem1) in read)
        {
            var owed = new List<OwedWork>();
            var problem = problem1;

            var shown = drawn[name]
                .Where(a => ChosenAgents.Count == 0 || ChosenAgents.Contains(a))
                .ToHashSet(StringComparer.Ordinal);

            if (waiting is not null && shown.Count > 0 && (ChosenProjects.Count == 0 || ChosenProjects.Contains(name)))
            {
                problem ??= await ReadOwedAsync(broker, waiting, shown, owed, token).ConfigureAwait(false);
            }

            inputs.Add(new WorkInput(name, agents, owed, problem, waiting));
        }

        // Held to the name grammar and bounded, as the filter's agents are: only a name that could be drawn is looked up.
        var folded = (fold ?? []).Where(a => AgentName.TryCreate(a, out _)).Distinct(StringComparer.Ordinal).Take(200).ToHashSet(StringComparer.Ordinal);

        Picture = WorkNow.Build(inputs, now, ChosenProjects, ChosenAgents, narrow, folded);
        AsOf = DateTimeOffset.Now;

        return Page();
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
        // refresh of every open panel would otherwise read them all.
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
                    request?.Id));
            }
        }

        return problem;
    }
}
