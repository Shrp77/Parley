using Parley.Client;
using Parley.Client.Views;
using Parley.Core;

namespace Parley.Terminal;

/// <summary>The person's move of an agent's repository (SPEC.md §14, feature 067): starting it, following its steps, and ending it.</summary>
internal sealed partial class Shell
{
    /// <summary>The steps of a move, while they are open.</summary>
    internal MoveView? MoveShown { get; private set; }

    private AgentRecord? SelectedRecord =>
        Agents.Selected is { } row ? Agents.Registry.FirstOrDefault(agent => agent.Name.Value == row.Name) : null;

    /// <summary>Starts a move of this agent's repository in every project that lists it, once the person has read what it does.</summary>
    /// <returns>When the description has been asked for.</returns>
    /// <remarks>As a freeze is chosen (<see cref="FreezeSelected"/>): the second entry of a menu that describes it, since cancelling undoes it.</remarks>
    private Task MoveSelected()
    {
        if (App is not { } app || Current is not { } project || SelectedRecord is not { } agent)
        {
            return Task.CompletedTask;
        }

        Queue(async token =>
        {
            var reach = await AgentMoving.ReachAsync(_directory, project.Name.Value, agent, token).ConfigureAwait(false);

            if (Current?.Name != project.Name)
            {
                return;
            }

            var menu = Prompting.Choose(Moves.Act, Safe.Text(Describing(reach)), [Moves.Leave, Moves.Start]);
            var opened = Prompting.Open(app, menu);

            menu.Done += (_, chosen) =>
            {
                Prompting.Close(app, opened);

                if (chosen == Moves.Start)
                {
                    StartMoving(project, agent.Name);
                }
            };
        });

        return Task.CompletedTask;
    }

    private static string Describing(MoveReach reach)
    {
        var role = reach.Agent.Name.Role;
        var points = Moves.Before(role, reach.Projects, reach.Agent.Turns?.RunningSince is not null, reach.StoppedIn).Select(point => $"{point.Strong} {point.Then}");

        return $"{Moves.Intro(role)} {string.Join(' ', points)} You can cancel the move at any step."
            + (reach.Unread.Count == 0 ? "" : $" {Moves.NotReached(reach.Unread)}");
    }

    private void StartMoving(ProjectSettings project, AgentName agent, RepositoryMove? standing = null) => Queue(async token =>
    {
        // Read now: the move may have ended since the steps were drawn, and starting one then would stop an agent that is done moving.
        if (standing is not null
            && !RunnerReading.KeptMoves(await RunnerReading.ReadAsync(_directory, token, project.Name).ConfigureAwait(false), [standing]).Any(standing.Same))
        {
            Said = Safe.Text(Moves.Over(standing.Role));

            await SelectAsync(project, token).ConfigureAwait(false);

            return;
        }

        var outcome = await AgentMoving.StartMoveAsync(_directory, project.Name.Value, agent, token).ConfigureAwait(false);

        Said = Safe.Text(Moves.NotStarted(outcome) ?? Moves.Started(HistoryText.Neutralised(agent.Role)));

        await SelectAsync(project, token).ConfigureAwait(false);

        // What the person waits for next is on the steps, so they open by themselves, as the console goes to its page.
        if (outcome.Any
            && Current?.Name == project.Name
            && MoveShown is null
            && Agents.Moves.FirstOrDefault(move => move.Is(project.Name.Value, agent.Value)) is { } started)
        {
            _ = ShowMove(started);
        }
    });

    /// <summary>Opens the steps of a move.</summary>
    /// <param name="move">The move.</param>
    /// <returns>A completed task.</returns>
    private Task ShowMove(RepositoryMove move)
    {
        if (App is not { } app)
        {
            return Task.CompletedTask;
        }

        // Chosen from a menu, it can have ended, or come further, while that stood open.
        if (Agents.Moves.FirstOrDefault(move.Same) is not { } standing)
        {
            Said = Safe.Text(Moves.Over(move.Role));

            return Task.CompletedTask;
        }

        move = standing;

        var view = new MoveView(move);
        var session = Prompting.Open(app, view);

        void Close()
        {
            MoveShown = null;
            Prompting.Close(app, session);
        }

        view.Copying += (_, _) => Said = Copier(app, Moves.Command) ? "The command was copied." : NotCopied;
        view.Closing += (_, _) => Close();
        view.StartingThere += (_, _) =>
        {
            var shown = view.Shows ?? move;

            if (ActsIn(shown) is var (project, agent))
            {
                StartMoving(project, agent, shown);
            }
        };
        view.Cancelling += (_, _) =>
        {
            if (ActsIn(view.Shows ?? move) is not var (project, agent))
            {
                return;
            }

            var was = view.Shows ?? move;

            Close();

            Queue(async token =>
            {
                var outcome = await AgentMoving.CancelMoveAsync(_directory, project.Name.Value, agent, token).ConfigureAwait(false);

                Said = Safe.Text(Moves.Cancelled(move.Role, outcome, was));

                if (Current is { } here)
                {
                    await SelectAsync(here, token).ConfigureAwait(false);
                }
            });
        };

        MoveShown = view;

        return Task.CompletedTask;
    }

    /// <summary>The project a move is acted on from, and the agent's name there: one that can be read, and the one in view first.</summary>
    private (ProjectSettings Project, AgentName Agent)? ActsIn(RepositoryMove move) =>
        move.ToActFrom(Current?.Name.Value)
            .Select(at => _directory.Find(at.Project) is { } project && AgentName.TryCreate(at.Name, out var agent)
                ? (project, agent)
                : ((ProjectSettings, AgentName)?)null)
            .FirstOrDefault(found => found is not null);

    /// <summary>Takes the moves from a read of every project, shows the open steps as they stand now, and says when one has ended.</summary>
    /// <param name="read">The read.</param>
    /// <returns>Whether what the pane says of them changed.</returns>
    private bool ShowMoves(RunnerRead read)
    {
        var before = Agents.Moves;
        var next = RunnerReading.KeptMoves(read, before);

        Agents.Moves = next;

        foreach (var gone in before.Where(move => !next.Any(move.Same)))
        {
            if (Done(gone) is { } done)
            {
                Said = Safe.Text(done);
            }
        }

        // By this read alone, whatever the one before held: steps opened as their move ended would otherwise say for good that it stands.
        if (MoveShown is { Ended: false, Shows: { } last } open)
        {
            if (next.FirstOrDefault(last.Same) is { } now)
            {
                Prompting.OnTheLoop(() => open.Follow(now));
            }
            else
            {
                var said = Done(last) ?? Moves.Over(last.Role);

                Prompting.OnTheLoop(() => open.End(said));
            }
        }

        return !string.Equals(Words(before), Words(next), StringComparison.Ordinal);

        // Null when the agent is not known to be in another folder.
        string? Done(RepositoryMove move)
        {
            if (read.MovedTo(move) is not { } folder)
            {
                return null;
            }

            var (strong, then) = Moves.Done(new RepositoryMoved(move, folder));

            return $"{strong} {then}";
        }

        static string Words(IReadOnlyList<RepositoryMove> moves) =>
            string.Join('\n', moves.Select(move => move.Key + " " + Moves.BannerTitle(move) + " " + Moves.InALine(move)));
    }
}
