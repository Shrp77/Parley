using System.Globalization;
using Parley.Core;

namespace Parley.Client.Views;

/// <summary>Every agent on one machine whose runner cannot take turns for one reason (feature 049, SPEC.md §11.6).</summary>
/// <param name="Machine">The machine, whose sign-in or account it is.</param>
/// <param name="Kind">Why.</param>
/// <param name="Agents">Who cannot work, in name order.</param>
/// <param name="Since">When a broker first heard of it, the earliest across the agents; null when no broker said.</param>
/// <param name="Resets">When a usage limit resets, the latest across the agents, since work waits for that; null when none said.</param>
/// <param name="Message">What the runner said, on one line and neutralised; empty when it said nothing.</param>
/// <remarks>Derived each time it is read, never kept: the broker holds the reasons, and the banner is only how they are grouped.</remarks>
public sealed record RunnerHold(
    string Machine,
    RunnerProblemKind Kind,
    IReadOnlyList<HeldAgent> Agents,
    DateTimeOffset? Since,
    DateTimeOffset? Resets,
    string Message)
    : WorkHold(Machine, Agents, Since)
{
    /// <inheritdoc/>
    public override string Key => RunnerHolds.KeyFor(Kind, Machine);

    /// <inheritdoc/>
    public override string Title => RunnerHolds.Title(this);

    /// <inheritdoc/>
    public override string Act => RunnerHolds.Act(this);

    /// <inheritdoc/>
    public override string DialogTitle => RunnerHolds.DialogTitle(this);

    /// <inheritdoc/>
    public override string Why => RunnerHolds.Why(this);

    /// <inheritdoc/>
    public override string Quoted => Message;

    /// <inheritdoc/>
    public override string Body(TimeZoneInfo zone) => RunnerHolds.Body(this, zone);

    /// <inheritdoc/>
    public override string Standing(TimeZoneInfo zone) => Since is { } since ? $"Since {RunnerHolds.At(since, zone)}." : "";

    /// <inheritdoc/>
    public override (IReadOnlyList<string> Steps, string? Command) Steps(TimeZoneInfo zone) => RunnerHolds.Steps(this, zone);

    /// <inheritdoc/>
    public override bool PastIt(HeldAgent agent, IReadOnlySet<string> read)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(read);

        return agent.Projects.Any(at => read.Contains(RunnerReading.Working(at.Project, at.Name)));
    }

    /// <inheritdoc/>
    public override string Done() => RunnerHolds.Done(this);
}

/// <summary>A banner that has gone because its cause has, said for a short while (feature 049, US2).</summary>
/// <param name="Was">The banner as it last stood.</param>
/// <param name="Cleared">When it was first seen gone.</param>
public sealed record RunnerCleared(WorkHold Was, DateTimeOffset Cleared);

/// <summary>What a surface says about runners that cannot take turns: the banners, and each agent's held-up words.</summary>
/// <remarks>
/// <para>
/// <b>One place for the words</b>, so the web console and the terminal say the same thing (FR-005, FR-012). Everything a runner
/// wrote is neutralised and on one line before it is returned.
/// </para>
/// <para>
/// <b>An agent is one process however many projects serve it</b> (SPEC.md §4.1.1), so it is named once in a banner, by its
/// identity and machine, and what it owes is added up across the projects.
/// </para>
/// </remarks>
public static class RunnerHolds
{
    /// <summary>The command the person runs to sign in again.</summary>
    public const string SignInCommand = "claude /login";

    /// <summary>Why an agent's runner holds it, or null: the one rule every surface uses (feature 049).</summary>
    /// <param name="agent">The agent's row.</param>
    /// <returns>The reason, only on a running agent that is not frozen.</returns>
    /// <remarks>
    /// <b>A running agent only</b>, because only a running one is retried and restarted once its runner works (SPEC.md §11.1).
    /// A broker can still hold a reason for an agent that has stopped: a turn that failed while a person's stop waited for it
    /// reports after the stop cleared the reason. Such an agent is not running, so it is said to be stopped and offered
    /// <i>Start it</i>, never promised a restart that will not come.
    /// </remarks>
    public static RunnerProblem? HeldBy(AgentRecord agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return agent.Presence == AgentPresence.Running && !agent.Frozen ? agent.Turns?.Problem : null;
    }

    /// <summary>Whether an agent is working again by its runner: running, not frozen or retired, its turns reported by a node
    /// that is here, and nothing holding it. Only such an agent may be said to have been restarted once its banner goes.</summary>
    /// <param name="agent">The agent's row.</param>
    /// <returns>True when it works.</returns>
    /// <remarks>
    /// Not merely <see cref="HeldBy"/> being null: a node that goes takes its reasons with it while the agent may still be
    /// attached, left running by a node that is gone, and that is not Claude working again.
    /// </remarks>
    public static bool WorksAgain(AgentRecord agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return agent.Presence == AgentPresence.Running && !agent.Frozen && !agent.Unsupervised
            && agent.Status != AgentStatus.Retired && agent.Turns is { Reported: true, Problem: null };
    }

    /// <summary>The key that names one banner, a machine and a reason: <c>SignedOut@devbox</c>.</summary>
    /// <param name="kind">The reason.</param>
    /// <param name="machine">The machine, neutralised as a banner holds it.</param>
    /// <returns>The key, which the page also uses as the banner's anchor.</returns>
    public static string KeyFor(RunnerProblemKind kind, string machine) => $"{kind}@{machine}";

    /// <summary>Groups every held agent the brokers report into one banner a machine and reason.</summary>
    /// <param name="projects">Each project read in full: its registry and its wait-for graph. A project whose registry or graph
    /// could not be read is left out, so a count is never said that was not read; the web console and the terminal then keep a
    /// banner they last showed only where no project read draws that machine and reason (<see cref="RunnerReading.Kept"/>).
    /// </param>
    /// <returns>The banners, by machine and then reason.</returns>
    public static IReadOnlyList<RunnerHold> From(
        IEnumerable<(string Project, IReadOnlyList<AgentRecord> Agents, IReadOnlyList<WaitingEdge> Waiting)> projects)
    {
        ArgumentNullException.ThrowIfNull(projects);

        var rows = projects
            .SelectMany(p => p.Agents
                .Where(WorkNow.Counts)
                .Where(agent => HeldBy(agent) is not null)
                .Select(agent => (p.Project, Agent: agent, Owes: WorkNow.Owes(p.Waiting, agent.Name))))
            .ToList();

        return
        [
            .. rows
                .GroupBy(r => (Machine: r.Agent.Name.Machine, r.Agent.Turns!.Problem!.Kind))
                .Select(group =>
                {
                    var agents = group
                        .GroupBy(r => WorkNow.Key(r.Agent), StringComparer.Ordinal)
                        .Select(one =>
                        {
                            var ordered = one.OrderBy(r => r.Project, StringComparer.Ordinal).ToList();

                            return new HeldAgent(
                                HistoryText.Neutralised(ordered[0].Agent.Name.Value),
                                ordered.Sum(r => r.Owes),
                                [.. ordered.Select(r => new ActIn(r.Project, r.Agent.Name.Value))]);
                        })
                        .OrderBy(agent => agent.Name, StringComparer.Ordinal)
                        .ToList();
                    var problems = group.Select(r => r.Agent.Turns!.Problem!).ToList();

                    return new RunnerHold(
                        HistoryText.Neutralised(group.Key.Machine),
                        group.Key.Kind,
                        agents,
                        problems.Min(p => p.Since),
                        problems.Max(p => p.Resets),
                        problems.Select(p => p.Message).FirstOrDefault(m => m.Length > 0) ?? "");
                })
                .OrderBy(hold => hold.Machine, StringComparer.Ordinal)
                .ThenBy(hold => hold.Kind),
        ];
    }

    /// <summary>The banner's heading: <c>Claude is signed out on devbox</c>.</summary>
    /// <param name="hold">The banner.</param>
    /// <returns>The words.</returns>
    public static string Title(RunnerHold hold)
    {
        ArgumentNullException.ThrowIfNull(hold);

        return hold.Kind switch
        {
            RunnerProblemKind.SignedOut => $"Claude is signed out on {hold.Machine}",
            RunnerProblemKind.OutOfCredit => $"Claude is out of credit on {hold.Machine}",
            _ => $"Claude reached a usage limit on {hold.Machine}",
        };
    }

    /// <summary>The banner's line: who cannot work, what waits, that nothing is lost, and what to do.</summary>
    /// <param name="hold">The banner.</param>
    /// <param name="zone">Where the reset time is said.</param>
    /// <returns>The words.</returns>
    public static string Body(RunnerHold hold, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(hold);
        ArgumentNullException.ThrowIfNull(zone);

        var who = Names(hold.Agents.Select(agent => agent.Role).ToList());
        var waiting = hold.Waiting switch
        {
            0 => "",
            1 => " 1 message is waiting for " + (hold.Agents.Count == 1 ? "it." : "them."),
            var n => $" {n.ToString(CultureInfo.InvariantCulture)} messages are waiting for " + (hold.Agents.Count == 1 ? "it." : "them."),
        };
        var act = hold.Kind switch
        {
            RunnerProblemKind.SignedOut => " Sign in again on " + hold.Machine + ", and Parley starts the work again.",
            RunnerProblemKind.OutOfCredit => " Add credit to the account Claude uses on " + hold.Machine + ", and Parley starts the work again.",
            _ when hold.Resets is { } at => $" Work starts again by itself at {At(at, zone)}. Nothing needs doing.",
            _ => " Work starts again by itself once the limit resets. Nothing needs doing.",
        };

        return $"{who} can't take a turn.{waiting} Nothing is lost.{act}";
    }

    /// <summary>The banner's one button: what the person does, or where they read the details.</summary>
    /// <param name="hold">The banner.</param>
    /// <returns>The label.</returns>
    public static string Act(RunnerHold hold)
    {
        ArgumentNullException.ThrowIfNull(hold);

        return Act(hold.Kind);
    }

    /// <summary>The act's label for a reason, on the banner and on each held agent's card.</summary>
    /// <param name="kind">The reason.</param>
    /// <returns>The words.</returns>
    public static string Act(RunnerProblemKind kind)
    {
        return kind switch
        {
            RunnerProblemKind.SignedOut => "Sign in again",
            RunnerProblemKind.OutOfCredit => "What to do",
            _ => "Details",
        };
    }

    /// <summary>The steps the dialog gives, in order, each one plain sentence; the command, where there is one, is apart.</summary>
    /// <param name="hold">The banner.</param>
    /// <param name="zone">Where the reset time is said.</param>
    /// <returns>The steps, and the command to copy for the first, or null.</returns>
    public static (IReadOnlyList<string> Steps, string? Command) Steps(RunnerHold hold, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(hold);
        ArgumentNullException.ThrowIfNull(zone);

        var them = Names(hold.Agents.Select(agent => agent.Role).ToList());
        var collect = hold.Waiting switch
        {
            0 => "",
            1 => ", and they pick up the 1 message waiting",
            var n => $", and they pick up their {n.ToString(CultureInfo.InvariantCulture)} messages",
        };
        var after = $"Parley tries again by itself every few minutes. Once Claude answers, it restarts {them}{collect}. Nothing to press.";

        return hold.Kind switch
        {
            RunnerProblemKind.SignedOut =>
                ([$"On {hold.Machine}, open a terminal and run this. A browser page opens. Sign in there, then close the terminal.", after],
                 SignInCommand),
            RunnerProblemKind.OutOfCredit =>
                ([$"Add credit to the account Claude uses on {hold.Machine}, where you manage that account.", after], null),
            _ =>
                ([hold.Resets is { } at
                    ? $"Wait. The limit resets at {At(at, zone)}, and Parley tries again from then by itself."
                    : "Wait. Parley tries again by itself every few minutes until the limit has reset.",
                  $"Once Claude answers, it restarts {them}{collect}."],
                 null),
        };
    }

    /// <summary>The dialog's heading.</summary>
    /// <param name="hold">The banner.</param>
    /// <returns>The words.</returns>
    public static string DialogTitle(RunnerHold hold)
    {
        ArgumentNullException.ThrowIfNull(hold);

        return hold.Kind switch
        {
            RunnerProblemKind.SignedOut => $"Sign in to Claude on {hold.Machine}",
            RunnerProblemKind.OutOfCredit => $"Claude is out of credit on {hold.Machine}",
            _ => $"Claude's usage limit on {hold.Machine}",
        };
    }

    /// <summary>Why, in the dialog's first lines, and that Parley never sees the sign-in.</summary>
    /// <param name="hold">The banner.</param>
    /// <returns>The words.</returns>
    public static string Why(RunnerHold hold)
    {
        ArgumentNullException.ThrowIfNull(hold);

        return hold.Kind switch
        {
            RunnerProblemKind.SignedOut =>
                $"Claude on {hold.Machine} is not signed in, or its sign-in ran out, so these agents could not start their turns. Parley never sees your "
                + "sign-in. You sign in with Claude itself, and Parley does the rest.",
            RunnerProblemKind.OutOfCredit =>
                $"The account Claude uses on {hold.Machine} has no credit left, so these agents could not start their turns. "
                + "Parley never sees the account. Once it has credit, Parley does the rest.",
            _ =>
                $"The account Claude uses on {hold.Machine} reached a usage limit, so these agents could not start their turns. "
                + "It clears by itself.",
        };
    }

    /// <summary>The agent's held-up words: <c>can't sign in to Claude</c>.</summary>
    /// <param name="problem">Why its runner cannot take turns.</param>
    /// <param name="zone">Where the reset time is said.</param>
    /// <returns>The words, which say the machine nowhere: the agent's name says it.</returns>
    public static string State(RunnerProblem problem, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(zone);

        return problem.Resets is { } at && problem.Kind == RunnerProblemKind.UsageLimit
            ? $"{Reason(problem.Kind)}, resets at {At(at, zone)}"
            : Reason(problem.Kind);
    }

    /// <summary>The reason alone, with no time in it: what a list of agents heads a held agent's group with, so the agents
    /// one reason holds share one heading (SPEC.md §11.6).</summary>
    /// <param name="kind">The reason.</param>
    /// <returns>The words.</returns>
    public static string Reason(RunnerProblemKind kind) => kind switch
    {
        RunnerProblemKind.SignedOut => SignedOutReason,
        RunnerProblemKind.OutOfCredit => OutOfCreditReason,
        _ => UsageLimitReason,
    };

    /// <summary>What a list says of an agent whose runner is signed out.</summary>
    public const string SignedOutReason = "can't sign in to Claude";

    /// <summary>What a list says of an agent whose runner is out of credit.</summary>
    public const string OutOfCreditReason = "Claude is out of credit";

    /// <summary>What a list says of an agent whose runner reached its usage limit.</summary>
    public const string UsageLimitReason = "Claude's usage limit reached";

    /// <summary>What one agent's waiting line says: <c>billing: 2 messages waiting</c>.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The words after its name.</returns>
    public static string Owes(HeldAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        return agent.Owes switch
        {
            0 => "nothing waiting",
            1 => "1 message waiting",
            var n => $"{n.ToString(CultureInfo.InvariantCulture)} messages waiting",
        };
    }

    /// <summary>The short line said once a banner has gone, because its runner works again.</summary>
    /// <param name="hold">The banner that went.</param>
    /// <returns>The words.</returns>
    public static string Done(RunnerHold hold)
    {
        ArgumentNullException.ThrowIfNull(hold);

        var opening = hold.Kind switch
        {
            RunnerProblemKind.SignedOut => $"Signed in on {hold.Machine}.",
            RunnerProblemKind.OutOfCredit => $"Claude has credit again on {hold.Machine}.",
            _ => $"Claude's usage limit on {hold.Machine} has reset.",
        };
        var them = Names(hold.Agents.Select(agent => agent.Role).ToList());
        var one = hold.Agents.Count == 1;
        var collect = hold.Waiting switch
        {
            0 => "",
            1 => $" and {(one ? "is" : "are")} collecting the 1 message waiting",
            var n => $" and {(one ? "is" : "are")} collecting {(one ? "its" : "their")} {n.ToString(CultureInfo.InvariantCulture)} messages",
        };

        return $"{opening} {them} {(one ? "was" : "were")} restarted{collect}.";
    }

    /// <summary>The time a limit resets, in the person's zone: today as <c>14:00</c>, another day with its date.</summary>
    /// <param name="at">When.</param>
    /// <param name="zone">Where it is said.</param>
    /// <returns>The words.</returns>
    public static string At(DateTimeOffset at, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);

        var local = TimeZoneInfo.ConvertTime(at, zone);
        var today = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).Date;

        return local.Date == today
            ? local.ToString("HH:mm", CultureInfo.InvariantCulture)
            : local.ToString("d MMM HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>Names in a sentence: <c>billing</c>, <c>billing and orders</c>, <c>billing, orders and website</c>.</summary>
    /// <param name="names">The names.</param>
    /// <returns>The words.</returns>
    public static string Names(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);

        return names.Count switch
        {
            0 => "No agent",
            1 => names[0],
            _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1],
        };
    }
}
