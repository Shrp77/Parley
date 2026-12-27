using Parley.Client.Rendering;
using Parley.Core;

namespace Parley.Client.Views;

/// <summary>One agent, as a project view shows it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Standing">The one phrase pairing what it has done with what can be done to it.</param>
/// <param name="Running">Whether the broker holds an open connection for it right now.</param>
/// <param name="EverRun">Whether anything has ever registered under this name.</param>
/// <param name="StartableHere">Whether this project's catalogue permits starting it.</param>
/// <param name="Retired">Whether a person retired it.</param>
/// <param name="Tier">Its tier, or a mark when only the catalogue knows it.</param>
/// <param name="Owns">What it says it is for, or that it has said nothing.</param>
/// <param name="Workspace">Where it runs, as the registry or the catalogue records it.</param>
/// <param name="Seat">Whether this is a person's seat rather than an agent.</param>
/// <param name="Held">Whether its runner cannot take turns, so <paramref name="Standing"/> gives that reason (feature 049).</param>
/// <param name="FinishingUnattached">Whether it can be stopped though it reads as not running (<see cref="AgentRecord.FinishingUnattached"/>).</param>
/// <remarks>
/// <see cref="Seat"/> is carried rather than derived again by each caller because it decides what
/// may be done to a row: a seat is never offered for retiring or purging, whoever holds it.
/// </remarks>
public sealed record AgentStanding(
    string Name,
    string Standing,
    bool Running,
    bool EverRun,
    bool StartableHere,
    bool Retired,
    string Tier,
    string Owns,
    string Workspace,
    bool Seat,
    bool Held = false,
    bool FinishingUnattached = false);

/// <summary>
/// What an agent's row says, in words somebody can act on without reading the specification.
/// </summary>
/// <remarks>
/// <para>
/// Phrases name the fact rather than the mechanism, because the mechanism is two files a person did
/// not write. There are exactly two facts to convey, and every phrase below is one or both of them:
/// </para>
/// <list type="bullet">
/// <item><description>has anything ever run under this name;</description></item>
/// <item><description>can anything on this machine start it.</description></item>
/// </list>
/// <para>
/// <b>The second is not the same as "is it startable".</b> The registry's own presence says a node
/// is connected, and a node starts only the roles its catalogue names — so an agent can read as
/// present-and-idle to the registry while nothing here is permitted to start it. That gap is
/// exactly what <c>not in this catalogue</c> was trying to say and failing to.
/// </para>
/// <para>
/// <b>Retirement outranks everything and is said alone.</b> It is a decision rather than an
/// observation, and an agent that is both retired and startable is not a case anybody needs the
/// detail of: nothing will be routed to it either way.
/// </para>
/// </remarks>
public static class Standing
{
    /// <summary>The person, at a screen and in use (SPEC.md §14).</summary>
    public const string Here = "here";

    /// <summary>The person, at no screen just now — still there, still asked (SPEC.md §14).</summary>
    public const string Away = "away";

    /// <summary>Running only as a process Parley did not start, so Parley cannot give it turns (SPEC.md §11.7).</summary>
    public const string Outside = "open outside Parley, so Parley cannot give it turns";

    /// <summary>Running as a process a node that is gone started, so Parley cannot give it turns or stop it (SPEC.md §11.1).</summary>
    public const string Left = "left running by a node that is gone, so Parley cannot give it turns";

    /// <summary>A person retired it.</summary>
    public const string Retired = "retired";

    /// <summary>
    /// A person has frozen it and its process has ended (SPEC.md §14): nothing starts it until they unfreeze it or the broker
    /// next starts, which a logon brings.
    /// </summary>
    public const string Frozen = "frozen by you; nothing starts it until you unfreeze it or the broker next starts";

    /// <summary>As <see cref="Frozen"/>, and the person asked that a logon not lift it (SPEC.md §14).</summary>
    public const string FrozenKept = "frozen by you, and stays frozen when the broker starts again; nothing starts it until you unfreeze it";

    /// <summary>A person has frozen it and its process has not ended yet: its node waits for the turn (SPEC.md §14).</summary>
    public const string Freezing = "frozen by you, stopping once its turn ends";

    /// <summary>
    /// A person has frozen it and a process a node that is gone left is still running: nothing holds that process to stop it,
    /// so only a person's Kill ends it (SPEC.md §11.1, §14).
    /// </summary>
    public const string FrozenLeft = "frozen by you; left running by a node that is gone, so only Kill ends it";

    /// <summary>A person has frozen it and a session opened outside Parley is still attached, which Parley cannot end (§11.7).</summary>
    public const string FrozenOutside = "frozen by you; open outside Parley, so Parley cannot end it";

    /// <summary>A person is moving its repository, so it is frozen until that is over (SPEC.md §14).</summary>
    public const string Moving = Moves.State;

    /// <summary>Whether a standing phrase says the agent is frozen, in any of its ways. One being moved is: the move is a freeze.</summary>
    /// <param name="standing">The phrase.</param>
    /// <returns><see langword="true"/> for a frozen agent.</returns>
    public static bool IsFrozen(string standing) =>
        standing is Frozen or FrozenKept or Freezing or FrozenLeft or FrozenOutside or Moving;

    /// <summary>A turn is running for it now (SPEC.md §11.6).</summary>
    public const string Working = "working";

    /// <summary>Its last turn had a tool call refused for want of permission, and only a person can get it past that.</summary>
    public const string StoppedRefused = "stopped on a refused permission";

    /// <summary>It is attached with no turn running, and its turns are reported, so that is known.</summary>
    public const string Ready = "idle";

    /// <summary>It is attached to the broker now, and nobody reports whether it is in a turn.</summary>
    public const string Running = "running";

    /// <summary>Registered before, not attached now, and this machine may start it.</summary>
    public const string Idle = "not running, can be started";

    /// <summary>Registered before, not attached now, and nothing here may start it.</summary>
    /// <remarks>
    /// The honest reading of an agent the registry knows and the catalogue does not: it exists
    /// because somebody opened its repository once, and it will exist again when somebody does.
    /// Naming the catalogue here would be naming the mechanism again.
    /// </remarks>
    public const string OnlyWhenOpened = "not running, and only runs when somebody opens it";

    /// <summary>Registered before, and its machine is not reachable.</summary>
    public const string NoMachine = "not running, and its machine is not connected";

    /// <summary>Nothing has ever run under this name, but this machine may start it.</summary>
    public const string NeverRun = "never run yet, can be started";

    /// <summary>Nothing has ever run under this name and nothing here may start it.</summary>
    /// <remarks>
    /// Reachable only from a hand-edited catalogue naming a role it does not hold a workspace for,
    /// which is why it says what to do rather than only what is true.
    /// </remarks>
    public const string NeverRunStuck = "never run yet, and nothing here can start it";

    /// <summary>
    /// Joins a registry to a catalogue's roles, keyed by agent name.
    /// </summary>
    /// <param name="registry">What the broker said, or null when it could not be asked.</param>
    /// <param name="catalogued">The roles this project's catalogue names.</param>
    /// <param name="seatAdapter">The adapter a person's seat registers under.</param>
    /// <param name="machine">
    /// The machine whose catalogue <paramref name="catalogued"/> is. Passed rather than read from
    /// <c>MachineName.Current</c>, because this is a pure view function and a machine-wide static
    /// inside one is a hidden input — the kind a test fixture has to be bent around rather than
    /// simply given.
    /// </param>
    /// <returns>One row per name in either, ordered by name.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="catalogued"/> is null.</exception>
    /// <remarks>
    /// <para>
    /// Takes the roles as plain strings rather than a catalogue object. What this needs is the set of
    /// role names; a file reader answers that question and several others, and its callers reach it
    /// from different places. Narrowing the parameter to what is used keeps both callers honest about
    /// what they are passing.
    /// </para>
    /// <para>
    /// A catalogue name that is not a well-formed agent name still gets a row, saying so. Dropping
    /// it would hide a hand-edited file's mistake in the one place somebody would look for it, and
    /// the node will refuse to start it for the same reason.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<AgentStanding> Join(
        IReadOnlyList<AgentRecord>? registry,
        IReadOnlySet<string> catalogued,
        string seatAdapter,
        string machine)
    {
        ArgumentNullException.ThrowIfNull(catalogued);
        ArgumentException.ThrowIfNullOrWhiteSpace(machine);

        var rows = new List<AgentStanding>();

        // **`catalogued` holds roles and a registration is named `role@machine`**, so a role is matched
        // against `name.Role`, and registered roles are compared as roles, never as full names.
        //
        // The catalogue passed here is one machine's, so a role in it makes an agent startable only
        // when the agent is on that machine -- comparing roles alone would call a namesake on another
        // box startable here.
        //
        // **Passed in rather than read from `MachineName.Current`.** This is a pure view function and
        // a machine-wide static inside one is a hidden input.
        var here = machine;

        foreach (var agent in registry ?? [])
        {
            var seat = string.Equals(agent.Adapter, seatAdapter, StringComparison.Ordinal);

            var startable = catalogued.Contains(agent.Name.Role)
                && string.Equals(agent.Name.Machine, here, StringComparison.Ordinal);
            var retired = agent.Status == AgentStatus.Retired;
            var running = agent.Presence == AgentPresence.Running;

            // The person reads here or away and nothing else: whether anybody is there is the one fact a
            // peer asking them needs.
            var standing = seat ? (agent.Presence == AgentPresence.Here ? Here : Away)
                    : agent.Move is not null && !retired ? Moving

                    // A freeze outranks what the turns say, but not what holds the process: "stopping once its turn ends"
                    // is true only of a process a node holds (review, lens 3 run B on d99806d9).
                    : agent.Frozen && !retired
                        ? (!running ? (agent.KeepFrozen ? FrozenKept : Frozen)
                            : agent.Unsupervised ? FrozenLeft
                            : agent.OpenOutside ? FrozenOutside
                            : Freezing)
                    : agent.Unsupervised && !retired ? Left
                    : agent.OpenOutside && !retired ? Outside
                    : !retired && FromTurns(agent, running) is { } turn ? turn
                    : Phrase(retired, running, agent.Presence, startable, everRun: true);

            rows.Add(new AgentStanding(
                agent.Name.Value,
                standing,
                running,
                EverRun: true,
                startable,
                retired,
                agent.Tier.ToString().ToLowerInvariant(),
                (Roster.HasStatedWhatItOwns(agent) ? agent.Owns ?? string.Empty : "not stated")
                    + Roster.PendingMark(agent),
                agent.Workspace ?? "—",
                seat,
                // Held when the phrase chosen above is its runner's or its setup's reason, so the flag cannot disagree with the words.
                Held: !seat && HeldReason(agent) is { } held && string.Equals(standing, held, StringComparison.Ordinal),
                agent.FinishingUnattached));
        }

        // Roles registered *here*, because a role registered on another machine is not this
        // catalogue's entry already showing: this machine can still start its own.
        var registered = new HashSet<string>(
            (registry ?? [])
                .Where(a => string.Equals(a.Name.Machine, here, StringComparison.Ordinal))
                .Select(a => a.Name.Role),
            StringComparer.Ordinal);

        foreach (var role in catalogued.Where(role => !registered.Contains(role)))
        {
            rows.Add(new AgentStanding(
                role,
                NeverRun,
                Running: false,
                EverRun: false,
                StartableHere: true,
                Retired: false,
                "—",
                "not stated",
                "—",
                Seat: false));
        }

        return [.. rows.OrderBy(row => row.Name, StringComparer.Ordinal)];
    }

    /// <summary>Why nothing runs for an agent that has work: its runner's reason, its setup's, or that it waits for memory; null when none holds.</summary>
    private static string? HeldReason(AgentRecord agent) =>
        RunnerHolds.HeldBy(agent) is { } runner ? RunnerHolds.Reason(runner.Kind)
        : SetupHolds.HeldBy(agent) is { } setup ? SetupHolds.Reason(setup.Kind)
        : MemoryHolds.HeldBy(agent) is not null ? MemoryHolds.Reason
        : null;

    /// <summary>What its turns say about an agent, when anybody reports them.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="running">Whether it is attached.</param>
    /// <returns>The phrase, or null when its turns say nothing and its presence decides.</returns>
    private static string? FromTurns(AgentRecord agent, bool running)
    {
        var turns = agent.Turns ?? TurnStanding.Unreported;

        if (!turns.Reported)
        {
            return null;
        }

        if (turns.RunningSince is not null)
        {
            return Working;
        }

        // Its runner cannot take turns: that reason, instead of anything but working (SPEC.md §11.6). Without the time a
        // usage limit resets, so one reason is one heading; the terminal's row and the board say when.
        if (HeldReason(agent) is { } held)
        {
            return held;
        }

        // Not idle: its turn ended while work it started runs on, and it takes that up itself (SPEC.md §11.6).
        if (running && turns.BackgroundTasks > 0)
        {
            return Activities.WaitingOnBackground(turns.BackgroundTasks);
        }

        if (turns.LastEnded is not null && turns.LastPermissionDenials > 0)
        {
            return StoppedRefused;
        }

        return running ? Ready : null;
    }

    /// <summary>The phrase for one agent.</summary>
    /// <param name="retired">Whether it is retired.</param>
    /// <param name="running">Whether it is attached now.</param>
    /// <param name="presence">What the broker observes about it.</param>
    /// <param name="startable">Whether this project's catalogue names its role.</param>
    /// <param name="everRun">Whether anything has ever registered under the name.</param>
    /// <returns>The phrase.</returns>
    internal static string Phrase(
        bool retired, bool running, AgentPresence presence, bool startable, bool everRun)
    {
        if (retired)
        {
            return Retired;
        }

        if (running)
        {
            return Running;
        }

        if (!everRun)
        {
            return startable ? NeverRun : NeverRunStuck;
        }

        // Order matters: the catalogue is checked before the machine, because "nothing here can
        // start it" is true whether or not a node happens to be connected, and telling somebody
        // their machine is disconnected when connecting it would change nothing sends them to fix
        // the wrong thing.
        if (!startable)
        {
            return OnlyWhenOpened;
        }

        return presence == AgentPresence.Stranded ? NoMachine : Idle;
    }
}
