using System.Globalization;
using Parley.Client;
using Parley.Client.Views;
using Parley.Core;
using Parley.Setup;

namespace Parley.Terminal;

/// <summary>Ticking agents, and starting, stopping and restarting them, one or many (SPEC.md §14, feature 079).</summary>
/// <remarks>
/// <b>The rule, the words and the acts are the web console's</b> (<see cref="AgentActs"/>, <see cref="AgentActing"/>): this decides only where
/// they are drawn. Whom an act reaches is decided again from a fresh read before the question is asked, and once more when it is done.
/// </remarks>
internal sealed partial class Shell
{
    /// <summary>What Space does on an agent's row.</summary>
    internal const string TickTitle = "Tick";

    /// <summary>What Space does on the row of an agent that is ticked.</summary>
    internal const string UntickTitle = "Take the tick off";

    /// <summary>What the menu offers on an agent that stops when its turn ends, to take the stop back.</summary>
    private const string CarryOnTitle = "Let it carry on";

    /// <summary>What the menu offers on an agent that stops when its turn ends, to cut it off.</summary>
    private const string StopNowTitle = "Stop it now (what it is doing is lost)";

    /// <summary>What the ticked agents' menu offers, to add them to another project.</summary>
    private const string AddToAProjectTitle = "Add to a project";

    /// <summary>What the ticked agents' menu offers, to write to them all.</summary>
    private const string WriteToThemTitle = "Start a conversation";

    /// <summary>What the ticked agents' menu offers, to tick everybody.</summary>
    private const string TickEveryTitle = "Tick every agent";

    /// <summary>What the ticked agents' menu offers, to take every tick off.</summary>
    private const string ClearTicksTitle = "Clear the ticks";

    private const string AddThem = "Add them";

    /// <summary>What the menus offer, to tick everybody who is stopped.</summary>
    /// <param name="stopped">How many are.</param>
    /// <returns>The label.</returns>
    private static string TickStoppedTitle(int stopped) => $"Tick the {stopped.ToString(CultureInfo.InvariantCulture)} stopped agents";

    /// <summary>What the message line holds: what was last said, or else what stands about the agents in view.</summary>
    private string OnTheLine => _said.Length > 0 ? _said : Safe.Text(AboutTheAgents() ?? string.Empty);

    /// <summary>How many agents are ticked, or who is stopping and stopped; null when there is neither, and outside a project's view.</summary>
    private string? AboutTheAgents() =>
        _place.Viewing != Viewing.Project ? null
            : Agents.Ticked.Count is > 0 and var ticked
                ? $"{ticked.ToString(CultureInfo.InvariantCulture)} ticked. Start, stop or restart {(ticked == 1 ? "it" : "them")}: Enter"
                : StopNotice.Of(Agents.Tickable, DateTimeOffset.UtcNow).Line();

    /// <summary>What a stopped agent's menu says first; null for any other.</summary>
    private static string? AboutTheStop(AgentEverywhere? agent) =>
        agent is not { Stopped: true } ? null
            : agent.Stopping ? StopNotice.Ending(agent, DateTimeOffset.UtcNow)
            : StopNotice.Of(agent, DateTimeOffset.UtcNow);

    /// <summary>Ticks the agent under the cursor, or takes its tick off.</summary>
    /// <returns>A completed task.</returns>
    internal Task TickSelected()
    {
        Agents.ToggleSelected(Catalogue());

        // What was said before is read by now, and the line is where the count goes.
        Said = string.Empty;

        return Task.CompletedTask;
    }

    private Task TickOnly(Func<AgentEverywhere, bool> which)
    {
        Agents.Tick(which, Catalogue());
        Said = string.Empty;

        return Task.CompletedTask;
    }

    /// <summary>What an agent the person stopped is offered before anything else.</summary>
    private IEnumerable<(string Label, Func<Task> Run)> OfAStopped(AgentEverywhere agent)
    {
        if (agent.Stopping)
        {
            yield return (CarryOnTitle, () => CarryOn(agent));
            yield return (StopNowTitle, () => AskAbout(AgentAct.Stop, [agent], cutOff: true));

            yield break;
        }

        if (AgentActs.Reaches(AgentAct.Start, agent))
        {
            yield return (StartThisTitle, () => StartThem([agent]));
        }

        if (Agents.Tickable.Count(one => one.AtRest) is > 1 and var stopped)
        {
            yield return (TickStoppedTitle(stopped), () => TickOnly(one => one.AtRest));
        }
    }

    /// <summary>Opens what can be done with the ticked agents.</summary>
    /// <param name="ticked">The agents.</param>
    /// <returns>When the menu is open.</returns>
    /// <remarks>An act that reaches none of them is left out, as every menu here leaves out what would do nothing.</remarks>
    private Task TickedMenu(IReadOnlyList<AgentEverywhere> ticked)
    {
        if (App is not { } app)
        {
            return Task.CompletedTask;
        }

        var entries = new List<(string Label, Func<Task> Run)>();

        foreach (var act in Enum.GetValues<AgentAct>())
        {
            var reached = ticked.Count(agent => AgentActs.Reaches(act, agent));

            if (reached > 0)
            {
                entries.Add((
                    $"{act} {reached.ToString(CultureInfo.InvariantCulture)}",
                    () => act == AgentAct.Start ? StartThem(ticked) : AskAbout(act, ticked)));
            }
        }

        entries.Add((AddToAProjectTitle, () => AddToAProject(ticked)));

        if (Seats is not null && Voice() is not null && ticked.Any(agent => !agent.Retired) && Current is { } project)
        {
            entries.Add((WriteToThemTitle, () =>
            {
                NameThenSpeak([.. ticked.Where(agent => !agent.Retired).Select(agent => agent.Name)], project);

                return Task.CompletedTask;
            }));
        }

        if (ticked.Count < Agents.Tickable.Count)
        {
            entries.Add((TickEveryTitle, () => TickOnly(_ => true)));
        }

        if (Agents.Tickable.Count(agent => agent.AtRest) is > 0 and var stopped)
        {
            entries.Add((stopped == 1 ? "Tick the stopped agent" : TickStoppedTitle(stopped), () => TickOnly(agent => agent.AtRest)));
        }

        entries.Add((ClearTicksTitle, () => TickOnly(_ => false)));

        var menu = Prompting.Choose(TickedTitle(ticked.Count), string.Empty, [.. entries.Select(entry => entry.Label)]);
        var opened = Prompting.Open(app, menu);

        menu.Done += (_, chosen) =>
        {
            Prompting.Close(app, opened);

            if (entries.FirstOrDefault(entry => entry.Label == chosen) is { Run: { } run })
            {
                _ = run();
            }
        };

        return Task.CompletedTask;
    }

    /// <summary>What the ticked agents' menu is called.</summary>
    /// <param name="ticked">How many there are.</param>
    /// <returns><c>5 ticked agents</c>.</returns>
    private static string TickedTitle(int ticked) =>
        ticked == 1 ? "1 ticked agent" : $"{ticked.ToString(CultureInfo.InvariantCulture)} ticked agents";

    /// <summary>Starts agents at once: nothing is lost by a start, so nothing is asked.</summary>
    private Task StartThem(IReadOnlyList<AgentEverywhere> agents)
    {
        if (Current is { } project)
        {
            Act(project, AgentAct.Start, agents, now: false, cutOff: false);
        }

        return Settled;
    }

    /// <summary>Asks whether to stop or restart agents, and does it when the person says so.</summary>
    /// <param name="act">The act.</param>
    /// <param name="agents">The agents.</param>
    /// <param name="cutOff">Whether it is about agents that are stopping already, which are then cut off.</param>
    /// <returns>When the read the question is made from has been asked for.</returns>
    private Task AskAbout(AgentAct act, IReadOnlyList<AgentEverywhere> agents, bool cutOff = false)
    {
        if (App is not { } app || Current is not { } project)
        {
            return Task.CompletedTask;
        }

        Queue(async token =>
        {
            var read = await AgentActing.ReadAsync(_directory, project.Name.Value, token).ConfigureAwait(false);

            // The read can land after the person has moved on, and the question would then be about agents no longer in view.
            if (Current?.Name != project.Name)
            {
                return;
            }

            var (found, missing) = AgentActing.Named(read, Known(agents), project.Name.Value);
            var plan = AgentActs.Plan(act, [.. found, .. agents.Where(agent => agent.In.Count == 0)], DateTimeOffset.UtcNow, project.Name.Value, cutOff);
            IReadOnlyList<string> notes =
            [
                .. missing.Take(AgentActs.MostNames).Select(name => $"{name} is in no project that could be read."),
                .. read.Unread.Select(one => $"{one.Project} could not be asked: {WorkNow.ProblemLine(one.Problem)}"),
            ];

            if (plan.Who.Count == 0)
            {
                Said = string.Join(' ', [$"There is nobody to {act.ToString().ToLowerInvariant()}.", .. plan.Left.Take(AgentActs.MostNames).Select(one => one.Why), .. notes]);
                await SelectAsync(project, token).ConfigureAwait(false);

                return;
            }

            var question = new ActQuestion(plan, notes, cutOff);
            var opened = Prompting.Open(app, question);

            question.Done += (_, now) =>
            {
                Prompting.Close(app, opened);

                if (now is { } cut)
                {
                    Act(project, act, agents, cut, cutOff);
                }
            };
        });

        return Task.CompletedTask;
    }

    /// <summary>Does it, says what became of it, takes the ticks off and reads the project again.</summary>
    private void Act(ProjectSettings project, AgentAct act, IReadOnlyList<AgentEverywhere> agents, bool now, bool cutOff) => Queue(async token =>
    {
        var done = await AgentActing.DoAsync(
            _directory, act, Known(agents), $"{act} chosen in the terminal", project.Name.Value, now, cutOff, token).ConfigureAwait(false);

        // One whose checkout is not set up has steps of its own, and only here is there room to say them.
        var steps = done.Done is [var only] && only.In.Select(at => at.Start).FirstOrDefault(start => start?.Setup is not null) is { } answer
            ? Starting.Read(only.On.Agent.Name, ProjectRead<StartAnswer>.Read(answer)).Problem
            : null;
        var never = AgentActs.Plan(act, agents.Where(agent => agent.In.Count == 0), DateTimeOffset.UtcNow).Left.Take(AgentActs.MostNames).Select(one => one.Why);

        Said = string.Join(' ', [steps ?? done.Says(), .. never]);

        if (Current?.Name == project.Name)
        {
            Agents.Tick(_ => false, Catalogue());
        }

        await SelectAsync(project, token).ConfigureAwait(false);
    });

    /// <summary>The names of the agents a project lists; one that never ran, or is retired, is in none to be asked for.</summary>
    private static IReadOnlyList<string> Known(IReadOnlyList<AgentEverywhere> agents) =>
        [.. agents.Where(agent => agent.In.Count > 0).Select(agent => agent.Name.Value)];

    /// <summary>Takes an agent's stop back while it still works.</summary>
    private Task CarryOn(AgentEverywhere agent)
    {
        if (Current is { } project)
        {
            Queue(async token =>
            {
                Said = (await AgentActing.CarryOnAsync(_directory, [agent.Name.Value], project.Name.Value, token).ConfigureAwait(false)).Says();

                await SelectAsync(project, token).ConfigureAwait(false);
            });
        }

        return Settled;
    }

    /// <summary>Adds the ticked agents to another project on this machine, once the person has chosen it and read what that does.</summary>
    private Task AddToAProject(IReadOnlyList<AgentEverywhere> agents)
    {
        if (App is not { } app || Current is not { } here)
        {
            return Task.CompletedTask;
        }

        var others = _directory.Read().Projects.Where(project => project.Name != here.Name).ToList();
        var catalogue = new Catalogue(ManifestPath, CataloguePath);

        if (others.Count == 0 || catalogue.Proposed() is not { } file)
        {
            Said = others.Count == 0 ? $"There is no other project to add {(agents.Count == 1 ? "it" : "them")} to." : Adding.NothingWritten;

            return Task.CompletedTask;
        }

        var picking = Prompting.Choose(
            AddToAProjectTitle,
            $"{AgentActs.Names(agents)} {(agents.Count == 1 ? "stays" : "stay")} in {Safe.Text(here.Name.Value)} as well.",
            [Adding.NotNow, .. others.Select(project => Safe.Text(project.Name.Value))]);
        var picked = Prompting.Open(app, picking);

        picking.Done += (_, chosen) =>
        {
            Prompting.Close(app, picked);

            if (others.FirstOrDefault(project => Safe.Text(project.Name.Value) == chosen) is { } into)
            {
                ConfirmAdding(into, [.. agents.Select(agent => IncludePick.Of(agent.Name.Value, EnrollCommand.Registered(file), into.Name.Value))], catalogue);
            }
        };

        return Task.CompletedTask;
    }

    private void ConfirmAdding(ProjectSettings into, IReadOnlyList<IncludePick> picks, Catalogue catalogue)
    {
        var can = picks.Where(pick => pick.Why is null).ToList();
        var cannot = string.Join(' ', picks.Where(pick => pick.Why is not null).Take(AgentActs.MostNames).Select(pick => $"{pick.Name}: {pick.Why}"));

        if (App is not { } app || can.Count == 0)
        {
            Said = $"{Adding.NothingWritten} {cannot}";

            return;
        }

        var asking = Prompting.Choose(
            $"Add to {Safe.Text(into.Name.Value)}",
            Safe.Text($"{AgentActs.Joined([.. can.Select(pick => pick.Agent!.Name!)])} {(can.Count == 1 ? "joins" : "join")} '{into.Name.Value}' under the "
                + $"{(can.Count == 1 ? "name it has" : "names they have")} on this machine, and {(can.Count == 1 ? "is" : "are")} started there. The repositories "
                + "change only where Parley's own files are missing.")
                + (EnrollCommand.Leaving([.. can.Select(pick => pick.Agent!)], into.Name.Value) is { } leaving ? "\n\n" + Safe.Text(leaving) : string.Empty)
                + (cannot.Length > 0 ? "\n\n" + Safe.Text("Left alone: " + cannot) : string.Empty),
            [Adding.NotNow, AddThem]);
        var opened = Prompting.Open(app, asking);

        asking.Done += (_, chosen) =>
        {
            Prompting.Close(app, opened);

            if (chosen == AddThem)
            {
                Queue(token => Adding.IncludeAsync(into, catalogue, [.. can.Select(pick => pick.Agent!)], AddedAsync, AddingAsync, token));
            }
        };
    }
}
