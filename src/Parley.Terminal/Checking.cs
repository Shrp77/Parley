using Parley.Client;
using Parley.Client.Rendering;
using Parley.Client.Roadmaps;
using Parley.Core;
using Terminal.Gui.App;

namespace Parley.Terminal;

/// <summary>
/// Asking every agent how a roadmap stands, the coordinator's merge of the answers, and naming the coordinator, on the
/// terminal as on the web console (SPEC.md §5.7, feature 046).
/// </summary>
/// <remarks>
/// <para>
/// <b>The same words as the web console</b> (<see cref="CheckWords"/>, <see cref="CoordinatorWords"/>), shown whole before
/// anything is sent, with the safe choice first. Nothing is destroyed by any of these, so the deliberate act is choosing
/// the entry that does it, as a freeze's is.
/// </para>
/// <para>
/// <b>The merge by hand, picking an agent, is the web console's.</b> The terminal sends the coordinator's merge (recorded
/// with the check, or Merge now) and says how a check stands; picking another agent to merge is done on the check's Merge
/// page.
/// </para>
/// </remarks>
internal sealed partial class Shell
{
    /// <summary>The choice that changes nothing.</summary>
    private const string DoNotAsk = "Do not ask";

    /// <summary>The choice that closes a check's standing and sends nothing.</summary>
    private const string CloseCheck = "Close";

    /// <summary>The choice that leaves the coordinator as it is.</summary>
    private const string LeaveTheCoordinator = "Leave it as it is";

    /// <summary>What the row menu offers on an agent, to name it the coordinator or stop it being one.</summary>
    internal const string CoordinatorTitle = "Roadmap coordinator...";

    /// <summary>Asks every agent in the project how a roadmap stands, once the person has read what is sent.</summary>
    /// <param name="app">The application the dialogs open in.</param>
    /// <param name="project">The project.</param>
    /// <param name="client">Its broker.</param>
    /// <param name="roadmap">The roadmap.</param>
    private void AskAboutPlan(IApplication app, ProjectSettings project, BrokerClient client, Roadmap roadmap)
    {
        var me = PersonSeat.On(project.Name);

        Queue(async token =>
        {
            var roll = await BrokerDirectory.ReadAsync(async () => await client.RegistryAsync(token).ConfigureAwait(false)).ConfigureAwait(false);
            var waiting = await BrokerDirectory.ReadAsync(async () => await client.WaitingAsync(token).ConfigureAwait(false)).ConfigureAwait(false);
            var coordinator = await BrokerDirectory.ReadAsync(async () => await client.CoordinatorAsync(token).ConfigureAwait(false)).ConfigureAwait(false);

            if (Current?.Name != project.Name)
            {
                return;
            }

            if (roll.Value is null)
            {
                Said = Safe.Text(roll.Problem ?? "The agents could not be read, so nobody was asked.");

                return;
            }

            var agents = RoomRoster.NotInIt(roll.Value, [], me);

            if (agents.Count == 0)
            {
                Said = "There is no agent in this project to ask.";

                return;
            }

            var standing = ItemStates.Of(roadmap, waiting.Value, me);
            var words = CheckWords.Asking(roadmap, standing);
            var ask = $"Ask {agents.Count} agents";
            var askAndMerge = coordinator.Value is { } named ? $"Ask {agents.Count} agents, and have {named.Value} merge the answers" : null;

            var description =
                $"This sends every agent in the project ({agents.Count}: {string.Join(", ", agents.Select(a => a.Value))}) the message "
                + "below, from you, in a new conversation. An agent that is not running is started to read it. Nothing in the "
                + "roadmap changes.\n\n"
                + (coordinator.Value is { } who ? CoordinatorWords.WillMerge(who) : CoordinatorWords.NoCoordinator)
                + "\n\nThe message:\n\n" + words;

            var menu = Prompting.Choose(AskTitle(roadmap), Safe.Lines(description), askAndMerge is null ? [DoNotAsk, ask] : [DoNotAsk, askAndMerge, ask]);
            var opened = Prompting.Open(app, menu);

            menu.Done += (_, chosen) =>
            {
                Prompting.Close(app, opened);

                if (chosen != ask && chosen != askAndMerge)
                {
                    return;
                }

                var merge = chosen == askAndMerge;

                Queue(async inner => Said = Safe.Text(await SendCheckAsync(project, client, roadmap, standing, agents, words, merge, inner).ConfigureAwait(false)));
            };
        });
    }

    /// <summary>What the dialog that asks the agents is called.</summary>
    /// <param name="roadmap">The roadmap.</param>
    /// <returns>The title.</returns>
    private static string AskTitle(Roadmap roadmap) =>
        Safe.Text(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Ask the agents about #{roadmap.Number} {roadmap.Title}"));

    /// <summary>Sends the check's Request to each agent, then records the check with the broker.</summary>
    /// <param name="project">The project.</param>
    /// <param name="client">Its broker.</param>
    /// <param name="roadmap">The roadmap.</param>
    /// <param name="standing">Where its items stood when the person read them.</param>
    /// <param name="agents">Everybody asked.</param>
    /// <param name="words">What each is sent.</param>
    /// <param name="merge">Whether the coordinator merges the answers.</param>
    /// <param name="token">Cancels the sends.</param>
    /// <returns>What to say on the status line.</returns>
    private async Task<string> SendCheckAsync(
        ProjectSettings project,
        BrokerClient client,
        Roadmap roadmap,
        RoadmapStanding standing,
        IReadOnlyList<AgentName> agents,
        string words,
        bool merge,
        CancellationToken token)
    {
        if (VoiceIn(project) is not { } voice)
        {
            return "Nobody was asked: you hold no seat in this project.";
        }

        var conversation = CheckWords.Conversation(roadmap.Number, DateTime.Now);
        var reached = 0;

        foreach (var agent in agents)
        {
            // The sweep can release the seat while this runs, and nothing is sent under a name the book no longer holds.
            if (voice.Holding.Lost)
            {
                break;
            }

            if ((await voice.Speaking.RequestAsync(agent, words, conversation, token).ConfigureAwait(false))
                .StartsWith("Sent.", StringComparison.Ordinal))
            {
                reached++;
            }
        }

        if (reached == 0)
        {
            return "Nobody took the check, so nothing was started.";
        }

        var recorded = await BrokerDirectory.ReadAsync(async () =>
            await client.BeginRoadmapCheckAsync(
                roadmap.Id, conversation, merge, merge ? CheckWords.Opening(roadmap, standing, conversation) : null, token)
                .ConfigureAwait(false)).ConfigureAwait(false);

        var said = $"Asked {reached} of {agents.Count} agents in {conversation}.";

        return recorded.Value is { Refused: { Length: > 0 } why }
            ? said + " " + why
            : recorded.Problem is { Length: > 0 } problem
                ? said + " It was not recorded, so it will not merge by itself: " + problem
                : merge ? said + " The coordinator is sent the answers once all are in." : said;
    }

    /// <summary>Says how the newest check of a roadmap stands, and offers the coordinator's merge now when it has not gone.</summary>
    /// <param name="app">The application the dialogs open in.</param>
    /// <param name="project">The project.</param>
    /// <param name="client">Its broker.</param>
    /// <param name="roadmap">The roadmap.</param>
    private void MergePlanCheck(IApplication app, ProjectSettings project, BrokerClient client, Roadmap roadmap)
    {
        Queue(async token =>
        {
            var newest = await NewestCheckAsync(client, roadmap.Number, token).ConfigureAwait(false);

            if (Current?.Name != project.Name)
            {
                return;
            }

            if (newest is null)
            {
                Said = "Nobody has been asked about this roadmap yet. Ask the agents first.";

                return;
            }

            var check = await BrokerDirectory.ReadAsync(async () => await client.RoadmapCheckAsync(newest, token).ConfigureAwait(false)).ConfigureAwait(false);
            var coordinator = await BrokerDirectory.ReadAsync(async () => await client.CoordinatorAsync(token).ConfigureAwait(false)).ConfigureAwait(false);

            if (check.Value is not { } held)
            {
                Said = Safe.Text(check.Problem ?? $"{newest} was sent before checks were recorded. Merge it by hand on the web console.");

                return;
            }

            var now = coordinator.Value is { } who && held is { Merge: true, MergedExchange: null }
                ? $"Send {who.Value} the answers now"
                : null;

            var description = CoordinatorWords.Standing(held)
                + (now is null ? string.Empty
                    : $"\n\nMerge now: {coordinator.Value!.Value.Value} is sent the words you saw when you sent the check, then every "
                      + "answer that is in, quoted, and the names of the agents that have not answered yet.");

            var menu = Prompting.Choose(Safe.Text(newest), Safe.Lines(description), now is null ? [CloseCheck] : [CloseCheck, now]);
            var opened = Prompting.Open(app, menu);

            menu.Done += (_, chosen) =>
            {
                Prompting.Close(app, opened);

                if (now is null || chosen != now)
                {
                    return;
                }

                Queue(async inner =>
                {
                    var merged = await BrokerDirectory.ReadAsync(async () =>
                        await client.MergeCheckNowAsync(newest, inner).ConfigureAwait(false)).ConfigureAwait(false);

                    Said = Safe.Text(merged.Value is { SentExchange: { } sent }
                        ? $"Sent the coordinator the answers, in exchange #{sent.ToString(System.Globalization.CultureInfo.InvariantCulture)}."
                        : merged.Value?.Refused ?? merged.Problem ?? "Nothing was sent.");
                });
            };
        });
    }

    /// <summary>The newest conversation a check of this roadmap opened, found by its name among the newest few pages.</summary>
    /// <param name="client">The broker.</param>
    /// <param name="number">The roadmap's number.</param>
    /// <param name="token">Cancels the reads.</param>
    /// <returns>The conversation, or null when there is none or the list could not be read.</returns>
    private static async Task<string?> NewestCheckAsync(BrokerClient client, int number, CancellationToken token)
    {
        var prefix = CheckWords.Prefix(number);
        string? page = null;
        string? newest = null;

        for (var read = 0; read < 10; read++)
        {
            var next = page;
            var listed = await BrokerDirectory.ReadAsync(async () =>
                await client.ConversationsAsync(pageToken: next, includeArchived: true, cancellationToken: token).ConfigureAwait(false))
                .ConfigureAwait(false);

            if (listed.Value is not { } conversations)
            {
                break;
            }

            // The name ends in the time it was sent, to the second, so the greatest is the newest.
            foreach (var id in conversations.Items.Select(c => c.Id).Where(id => id.StartsWith(prefix, StringComparison.Ordinal)))
            {
                if (newest is null || string.CompareOrdinal(id, newest) > 0)
                {
                    newest = id;
                }
            }

            page = conversations.NextPageToken;

            if (string.IsNullOrEmpty(page))
            {
                break;
            }
        }

        return newest;
    }

    /// <summary>Names the agent on this row the coordinator, or stops it being one, once the person has read what it does.</summary>
    /// <returns>When the description is open.</returns>
    private Task CoordinateSelected()
    {
        if (App is not { } app
            || Current is not { } project
            || Agents.Selected is not { } row
            || !AgentName.TryCreate(row.Name, out var agent))
        {
            return Task.CompletedTask;
        }

        var client = OperatorIn(project);

        Queue(async token =>
        {
            var current = await BrokerDirectory.ReadAsync(async () => await client.CoordinatorAsync(token).ConfigureAwait(false)).ConfigureAwait(false);

            if (Current?.Name != project.Name)
            {
                return;
            }

            if (current.Problem is { Length: > 0 } problem)
            {
                Said = Safe.Text(problem);

                return;
            }

            var clearing = current.Value == agent;
            var act = clearing ? $"Stop {agent.Value} coordinating" : $"Make {agent.Value} the coordinator";
            var words = clearing
                ? CoordinatorWords.Clearing(agent.Value, project.Name.Value)
                : CoordinatorWords.Naming(agent.Value, project.Name.Value)
                  + (current.Value is { } other ? $" Now it is {other.Value}." : " Nobody is now.");

            var menu = Prompting.Choose(CoordinatorTitle, Safe.Lines(words), [LeaveTheCoordinator, act]);
            var opened = Prompting.Open(app, menu);

            menu.Done += (_, chosen) =>
            {
                Prompting.Close(app, opened);

                if (chosen != act)
                {
                    return;
                }

                Queue(async inner =>
                {
                    var set = await BrokerDirectory.ReadAsync(async () =>
                        await client.SetCoordinatorAsync(clearing ? null : agent, inner).ConfigureAwait(false)).ConfigureAwait(false);

                    Said = Safe.Text(set.Problem ?? set.Value
                        ?? (clearing ? CoordinatorWords.Cleared(agent.Value) : CoordinatorWords.Named(agent.Value)));
                });
            };
        });

        return Task.CompletedTask;
    }
}
