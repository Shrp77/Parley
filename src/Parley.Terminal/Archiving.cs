using System.Globalization;
using Parley.Client;
using Parley.Client.Roadmaps;
using Parley.Core;
using Terminal.Gui.App;

namespace Parley.Terminal;

/// <summary>
/// Archiving a roadmap, the list of archived ones, and restoring one (SPEC.md §5.7).
/// </summary>
/// <remarks>
/// <para>
/// <b>The one file on this surface that archives or restores a roadmap</b>, and <c>SurfaceTests</c> holds them here.
/// Neither is destructive: each is undone by the other, so each is one act behind a description, with keeping it as it is
/// first. Deleting an archived roadmap is, and lives in <see cref="RoadmapDeleting"/>, behind its title typed.
/// </para>
/// <para>
/// <b>An archived roadmap is shown read-only</b>, in the choice that offers Restore and Delete: its items, where each
/// stands, and their conversations. It cannot be edited, checked or have an item started until it is restored, so nothing
/// here offers those.
/// </para>
/// </remarks>
internal static class Archiving
{
    /// <summary>What archiving is called, in the dialog and the roadmap view.</summary>
    internal const string ArchiveTitle = "Archive this roadmap";

    /// <summary>What the list of archived roadmaps is called.</summary>
    internal const string ListTitle = "Archived roadmaps";

    /// <summary>What one archived roadmap, shown read-only, is called.</summary>
    internal const string ShowTitle = "An archived roadmap";

    /// <summary>Keeping it as it is, which is what Enter does.</summary>
    internal const string Keep = "Keep it in the list";

    /// <summary>Archiving it.</summary>
    internal const string ArchiveIt = "Archive it (can be restored)";

    /// <summary>Leaving the list or an archived roadmap without changing anything.</summary>
    internal const string Leave = "Leave it archived";

    /// <summary>Restoring it.</summary>
    internal const string Restore = "Restore it to the list";

    /// <summary>Going on to delete it, which asks for its title next.</summary>
    internal const string Delete = "Delete it for good...";

    /// <summary>What archiving does, said before the person chooses.</summary>
    private const string WhatArchivingDoes =
        "Archiving takes this roadmap out of the project's list of roadmaps. Nothing else changes: its items, their "
        + "conversations and any work in them stay as they are. You can restore it from Archived roadmaps (F7).";

    /// <summary>What is said when an edit, a check or a merge reaches a roadmap that was archived since it was read.</summary>
    internal const string RestoreFirst = "That roadmap is archived. Restore it first.";

    /// <summary>What is said when nothing was changed.</summary>
    internal const string Kept = "Nothing changed.";

    /// <summary>What is said when there is no archived roadmap.</summary>
    internal const string NoneArchived = "No roadmap in this project is archived.";

    /// <summary>The most items an archived roadmap's description lists: the dialog cannot scroll, and cuts its tail.</summary>
    private const int ItemsShown = 12;

    /// <summary>Asks whether to archive a roadmap, and archives it.</summary>
    /// <param name="app">The application the dialogs open in.</param>
    /// <param name="client">The operator's client for the project.</param>
    /// <param name="roadmap">The roadmap as read, whose revision the archive is checked against.</param>
    /// <param name="queue">Runs the operation off the loop.</param>
    /// <param name="done">Told what to say when it is over.</param>
    internal static void Archive(
        IApplication app,
        BrokerClient client,
        Roadmap roadmap,
        Action<Func<CancellationToken, Task>> queue,
        Func<string, Task> done)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(roadmap);
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(done);

        var choosing = Prompting.Choose(
            ArchiveTitle,
            Heading(roadmap) + Environment.NewLine + Environment.NewLine + WhatArchivingDoes,
            [Keep, ArchiveIt]);
        var token = Prompting.Open(app, choosing);

        choosing.Done += (_, chosen) =>
        {
            Prompting.Close(app, token);

            if (chosen != ArchiveIt)
            {
                _ = done(Kept);

                return;
            }

            queue(async t =>
            {
                var change = await BrokerDirectory.ReadAsync(async () =>
                    await client.ArchiveRoadmapAsync(roadmap.Id, roadmap.Revision, t).ConfigureAwait(false)).ConfigureAwait(false);

                await done(Said(change, $"Archived {Heading(roadmap)}. Restore it from Archived roadmaps (F7).")).ConfigureAwait(false);
            });
        };
    }

    /// <summary>Lists the archived roadmaps, and opens the one chosen.</summary>
    /// <param name="app">The application the dialogs open in.</param>
    /// <param name="client">The operator's client for the project.</param>
    /// <param name="me">The person's seat in the project, from whose side each item's standing is read.</param>
    /// <param name="queue">Runs the reads and the operation off the loop.</param>
    /// <param name="done">Told what to say when it is over.</param>
    /// <returns>When the read has been queued.</returns>
    internal static Task OpenAsync(
        IApplication app,
        BrokerClient client,
        AgentName me,
        Action<Func<CancellationToken, Task>> queue,
        Func<string, Task> done)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(done);

        queue(async t =>
        {
            var read = await BrokerDirectory.ReadAsync(async () =>
                await client.ArchivedRoadmapsAsync(t).ConfigureAwait(false)).ConfigureAwait(false);

            if (!read.Reachable)
            {
                await done($"The archived roadmaps could not be read: {Safe.Text(read.Problem!)}").ConfigureAwait(false);

                return;
            }

            var archived = read.Value!;

            if (archived.Count == 0)
            {
                await done(NoneArchived).ConfigureAwait(false);

                return;
            }

            var rows = new List<string> { Leave };
            rows.AddRange(archived.Select(Row));

            var choosing = Prompting.Choose(
                ListTitle,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{archived.Count} roadmap{(archived.Count == 1 ? " is" : "s are")} archived. Choose one to read it, restore it or delete it."),
                rows);
            var token = Prompting.Open(app, choosing);

            choosing.Done += (_, chosen) =>
            {
                Prompting.Close(app, token);

                var at = chosen is null ? -1 : rows.IndexOf(chosen) - 1;

                if (at < 0)
                {
                    _ = done(Kept);

                    return;
                }

                Show(app, client, archived[at].Id, me, queue, done);
            };
        });

        return Task.CompletedTask;
    }

    /// <summary>Shows one archived roadmap read-only, offering Restore and Delete.</summary>
    /// <param name="app">The application the dialogs open in.</param>
    /// <param name="client">The operator's client for the project.</param>
    /// <param name="roadmapId">The roadmap.</param>
    /// <param name="me">The person's seat in the project.</param>
    /// <param name="queue">Runs the reads and the operation off the loop.</param>
    /// <param name="done">Told what to say when it is over.</param>
    /// <remarks>Also how the surface opens an archived roadmap reached from one of its items' conversations.</remarks>
    internal static void Show(
        IApplication app,
        BrokerClient client,
        long roadmapId,
        AgentName me,
        Action<Func<CancellationToken, Task>> queue,
        Func<string, Task> done)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(done);

        queue(async t =>
        {
            var read = await BrokerDirectory.ReadAsync(async () =>
                await client.RoadmapAsync(roadmapId, t).ConfigureAwait(false)).ConfigureAwait(false);

            if (read.Value is not { } roadmap)
            {
                await done(Safe.Text(read.Problem ?? "That roadmap could not be read; it may have been deleted.")).ConfigureAwait(false);

                return;
            }

            // Without the wait-for graph an item reads "could not be read", never "not started" (SPEC.md §5.7).
            var waiting = await BrokerDirectory.ReadAsync(async () =>
                await client.WaitingAsync(t).ConfigureAwait(false)).ConfigureAwait(false);

            var choosing = Prompting.Choose(ShowTitle, Describe(roadmap, ItemStates.Of(roadmap, waiting.Value, me)), [Leave, Restore, Delete]);
            var token = Prompting.Open(app, choosing);

            choosing.Done += (_, chosen) =>
            {
                Prompting.Close(app, token);

                switch (chosen)
                {
                    case Restore:
                        queue(async r =>
                        {
                            var change = await BrokerDirectory.ReadAsync(async () =>
                                await client.RestoreRoadmapAsync(roadmap.Id, r).ConfigureAwait(false)).ConfigureAwait(false);

                            await done(Said(change, $"Restored {Heading(roadmap)} to the project's list.")).ConfigureAwait(false);
                        });
                        break;

                    case Delete:
                        RoadmapDeleting.Open(app, client, roadmap, queue, done);
                        break;

                    default:
                        _ = done(Kept);
                        break;
                }
            };
        });
    }

    /// <summary>A roadmap's number and title, made safe to draw.</summary>
    /// <param name="roadmap">The roadmap.</param>
    /// <returns>The heading.</returns>
    internal static string Heading(Roadmap roadmap)
    {
        ArgumentNullException.ThrowIfNull(roadmap);

        return Safe.Text(string.Create(CultureInfo.InvariantCulture, $"#{roadmap.Number} {roadmap.Title}"));
    }

    /// <summary>One archived roadmap in the list.</summary>
    /// <param name="summary">The roadmap.</param>
    /// <returns>Its row, made safe to draw.</returns>
    internal static string Row(RoadmapSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);

        var when = summary.ArchivedUtc is { } at
            ? " - archived " + at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : string.Empty;

        return Safe.Text(ItemWording.Row(summary) + when);
    }

    /// <summary>An archived roadmap, read-only: its heading, then each item, where it stands and its conversation.</summary>
    /// <param name="roadmap">The roadmap.</param>
    /// <param name="standing">Where each item stands.</param>
    /// <returns>The description, every line made safe to draw.</returns>
    internal static string Describe(Roadmap roadmap, RoadmapStanding standing)
    {
        ArgumentNullException.ThrowIfNull(roadmap);
        ArgumentNullException.ThrowIfNull(standing);

        var rows = PlanView.Rows(standing);
        var lines = new List<string>
        {
            Heading(roadmap) + " (archived)",
            "Read-only. Restore it to edit it, ask about it or start an item.",
            string.Empty,
        };

        lines.AddRange(rows.Take(ItemsShown));

        if (rows.Count > ItemsShown)
        {
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"... and {rows.Count - ItemsShown} more item(s)."));
        }

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>What a change came to, as one sentence.</summary>
    private static string Said(ProjectRead<RoadmapChange> change, string done) =>
        !change.Reachable
            ? Safe.Text(change.Problem!)
            : change.Value is { Done: true }
                ? done
                : Safe.Text(change.Value?.Problem ?? "The broker did not do it.");
}
