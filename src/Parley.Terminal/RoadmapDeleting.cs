using Parley.Client;
using Parley.Core;
using Terminal.Gui.App;

namespace Parley.Terminal;

/// <summary>
/// Deleting an archived roadmap for good, behind its title typed back (SPEC.md §5.7).
/// </summary>
/// <remarks>
/// <para>
/// <b>The one file on this surface that deletes a roadmap</b>, and <c>SurfaceTests</c> holds it here, with its door: a
/// description of what goes and what stays, keeping it first, then the title typed. The broker compares the title too.
/// </para>
/// <para>
/// <b>Reached only from an archived roadmap</b> (<see cref="Archiving"/>), so a delete always follows a step the person
/// could have undone, and the broker refuses one that is not archived whatever route reaches it.
/// </para>
/// </remarks>
internal static class RoadmapDeleting
{
    /// <summary>What the dialogs are called.</summary>
    internal const string Title = "Delete this roadmap for good";

    /// <summary>Keeping it, which is what Enter does.</summary>
    internal const string Keep = "Keep it archived";

    /// <summary>Deleting it, which asks for its title next.</summary>
    internal const string Delete = "Delete it (permanent; its conversations stay)";

    /// <summary>What is asked for before anything is deleted.</summary>
    internal const string TypeItBack = "Type the roadmap's title to confirm:";

    /// <summary>What deleting does, said before the person chooses.</summary>
    private const string WhatDeletingDoes =
        "Deleting removes this roadmap and its items for good, and the record of the roadmap checks sent about it. "
        + "It cannot be undone. Every conversation its items began, and every check's conversation, stays as it is.";

    /// <summary>What is said when nothing was deleted.</summary>
    internal const string Kept = "Nothing was deleted.";

    /// <summary>What is said when the title typed was not the roadmap's.</summary>
    internal const string WrongTitle = "That is not this roadmap's title. Nothing was deleted.";

    /// <summary>Reads what deleting would lose, describes it, asks for the title, and deletes.</summary>
    /// <param name="app">The application the dialogs open in.</param>
    /// <param name="client">The operator's client for the project.</param>
    /// <param name="roadmap">The archived roadmap as read, whose revision the delete is checked against.</param>
    /// <param name="queue">Runs the reads and the operation off the loop.</param>
    /// <param name="done">Told what to say when it is over.</param>
    internal static void Open(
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

        queue(async t =>
        {
            // A check whose merge has not gone is never sent once its record goes, so the person is told which first.
            var checks = await BrokerDirectory.ReadAsync(async () =>
                await client.RoadmapChecksAsync(roadmap.Id, t).ConfigureAwait(false)).ConfigureAwait(false);

            var choosing = Prompting.Choose(Title, Describe(roadmap, checks.Value, checks.Reachable), [Keep, Delete]);
            var token = Prompting.Open(app, choosing);

            choosing.Done += (_, chosen) =>
            {
                Prompting.Close(app, token);

                if (chosen != Delete)
                {
                    _ = done(Kept);

                    return;
                }

                var typing = Prompting.Text(Title, TypeItBack);
                var typed = Prompting.Open(app, typing);

                typing.Done += (_, said) =>
                {
                    Prompting.Close(app, typed);

                    // Ordinal and exact, as every name typed back on this surface is.
                    if (said is null || !string.Equals(said, roadmap.Title, StringComparison.Ordinal))
                    {
                        _ = done(said is null ? Kept : WrongTitle);

                        return;
                    }

                    queue(async d =>
                    {
                        var change = await BrokerDirectory.ReadAsync(async () =>
                            await client.DeleteRoadmapAsync(roadmap.Id, roadmap.Revision, said, d).ConfigureAwait(false)).ConfigureAwait(false);

                        await done(
                            !change.Reachable
                                ? Safe.Text(change.Problem!)
                                : change.Value is { Done: true }
                                    ? $"Deleted {Archiving.Heading(roadmap)}. Its conversations are still in the project."
                                    : Safe.Text(change.Value?.Problem ?? "The broker did not delete it.")).ConfigureAwait(false);
                    });
                };
            };
        });
    }

    /// <summary>What is deleted and what stays, naming each check whose merge would never be sent.</summary>
    /// <param name="roadmap">The roadmap.</param>
    /// <param name="checks">The checks sent about it, or null when they could not be read.</param>
    /// <param name="read">Whether the checks were read.</param>
    /// <returns>The description, every line made safe to draw.</returns>
    internal static string Describe(Roadmap roadmap, IReadOnlyList<RoadmapCheck>? checks, bool read)
    {
        ArgumentNullException.ThrowIfNull(roadmap);

        var lines = new List<string> { Archiving.Heading(roadmap), string.Empty, WhatDeletingDoes };

        if (!read || checks is null)
        {
            lines.Add("Its checks could not be read, so a merge still to be sent may be lost.");
        }
        else
        {
            var unsent = checks.Where(c => c.Merge && c.MergedExchange is null).Select(c => Safe.Text(c.ConversationId)).ToList();

            if (unsent.Count > 0)
            {
                lines.Add("The coordinator's merge is not sent yet for the check in " + string.Join(", ", unsent)
                    + "; it never will be.");
            }
        }

        return string.Join(Environment.NewLine, lines);
    }
}
