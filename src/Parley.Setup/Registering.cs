using Grpc.Core;
using Grpc.Net.Client;
using Parley.Core;
using Wire = Parley.Transport;

namespace Parley.Setup;

/// <summary>What became of trying to leave an enrolled agent registered.</summary>
/// <param name="Registered">Whether the agent was seen in the registry afterwards.</param>
/// <param name="Says">A sentence for whoever ran the command.</param>
/// <param name="Stopped">Whether it was left as it is because the person stopped it.</param>
/// <remarks>
/// Two fields rather than a sentence the caller parses, for the reason <c>Answered</c> gives: a
/// caller deciding by matching the first word of a message is a coupling that breaks silently the
/// first time somebody rewords it.
/// </remarks>
internal sealed record Registration(bool Registered, string Says, bool Stopped = false);

/// <summary>
/// Starting an agent once, so that it registers itself.
/// </summary>
/// <remarks>
/// <para>
/// <b>Enrolment is not finished until the agent has attached at least once.</b> Until then §14
/// counts its name as unroutable, and <em>every</em> message type is refused. So a repository that
/// has been enrolled and never opened is not a quiet agent; it is one nothing can address at all.
/// </para>
/// <para>
/// <b>Nothing here writes a registration, and nothing may.</b> SPEC.md §12.3 makes registration the
/// adapter's own act on attach and Principle III takes identity from the launch environment, so the
/// only honest way to leave an agent registered is to start it and let it register itself. What
/// this does is ask, and then look.
/// </para>
/// <para>
/// <b>It costs a process launch and no model tokens.</b> The node's start and the turn it dispatches
/// afterwards are separate calls, and only the second spends anything — the adapter attaches, and
/// <c>BrokerRuntime.AttachAsync</c> registers an agent it does not know. That is what makes doing
/// this for twenty repositories affordable.
/// </para>
/// </remarks>
internal static class Registering
{
    /// <summary>How long to wait for a started agent to appear in the registry.</summary>
    /// <remarks>
    /// A cold start is a process launching, a server connecting and a stream being accepted. Thirty
    /// seconds is generous for that and short enough that twenty repositories in a row is not an
    /// afternoon. Running out of it is <em>not</em> a failure — see <see cref="StartAsync"/>.
    /// </remarks>
    internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>How long to keep asking a node that does not yet know the agent.</summary>
    /// <remarks>
    /// <para>
    /// <b>Enrolment writes the catalogue and asks for the start in the same breath, and the node reads
    /// its catalogue on a poll.</b> So the first ask reliably reaches a node that has not read the new
    /// entry yet and answers that it cannot start the role; that answer is not final, so the ask repeats.
    /// </para>
    /// <para>
    /// The node polls every two seconds and then rejoins, so fifteen is several of its cycles: long enough
    /// that a machine under load still catches up, short enough that a role no node will ever start is
    /// reported within the run. Only the first agent of a batch pays for it; by the second the node knows
    /// them all.
    /// </para>
    /// </remarks>
    internal static readonly TimeSpan CatchUp = TimeSpan.FromSeconds(15);

    /// <summary>What is said of an agent the person stopped, which enrolling again leaves stopped (SPEC.md §14).</summary>
    internal const string StaysStopped = "written. " + EnrollCommand.LeftStopped;

    /// <summary>What is said of an agent while the node has not yet taken its start.</summary>
    /// <remarks>
    /// Short, because it is drawn beside the agent's name in a pane half a screen wide: progress belongs on
    /// the agent's row rather than on a status line.
    /// </remarks>
    internal const string WaitingForNode = "waiting for the node";

    /// <summary>What is said of an agent that has been started and has not registered yet.</summary>
    /// <param name="waited">How many seconds it has been waited for.</param>
    /// <returns>For example <c>registering (7s of 30s)</c>.</returns>
    /// <remarks>
    /// The seconds are what make it a status rather than a message: a line that changes is a process that is
    /// alive, and one that sits unchanged for thirty seconds is indistinguishable from a hang.
    /// </remarks>
    internal static string WaitingToRegister(int waited) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"registering ({waited}s of {(int)Patience.TotalSeconds}s)");

    /// <summary>How often to look while waiting.</summary>
    private static readonly TimeSpan Glance = TimeSpan.FromMilliseconds(500);

    /// <summary>How long any one call to the broker may take.</summary>
    /// <remarks>
    /// <b>Without this, enrolment hangs.</b> A gRPC call with no deadline against an endpoint
    /// nothing is listening on does not fail — it waits, and the command waits with it, having
    /// already written every file.
    /// </remarks>
    private static readonly TimeSpan Reach = TimeSpan.FromSeconds(5);

    /// <summary>How long asking for a start may take.</summary>
    /// <remarks>
    /// Longer than <see cref="Reach"/>: the broker holds the answer for up to five seconds while the node reads whether the
    /// checkout is set up (SPEC.md §10.2), and giving up at that same moment calls a start that was made refused.
    /// </remarks>
    private static readonly TimeSpan StartReach = TimeSpan.FromSeconds(15);

    /// <summary>What is said when the wait ran out.</summary>
    /// <remarks>
    /// <b>"I do not know", never "it did not happen".</b> A run that reported failure for an agent
    /// that registered a second later would send somebody to fix what was already working.
    /// </remarks>
    internal const string NotSeen =
        "started, but it had not registered before this stopped waiting. Check it shortly; "
        + "re-running enrolment changes nothing if it did.";

    /// <summary>Why a project's broker cannot be enrolled into, or null when it can.</summary>
    /// <param name="endpoint">The project's broker.</param>
    /// <param name="project">The project's name, for the sentence.</param>
    /// <param name="cancellationToken">Stops the probe.</param>
    /// <returns>The reason, or null.</returns>
    /// <remarks>
    /// <para>
    /// <b>Asked before anything is written, because enrolment depends on the answer.</b> Adding
    /// an agent has to leave it registered, registering is the agent attaching, and attaching needs
    /// a broker — so a run that cannot reach one cannot finish the job, and writing the files anyway
    /// would leave an enrolled agent nothing can address.
    /// </para>
    /// <para>
    /// Only asked when a project was resolved. A machine that names none has no endpoint to ask.
    /// </para>
    /// <para>
    /// <b>An address a person gave is also asked which project it is</b> (FR-016), by its person's seat
    /// (<see cref="BrokerProject.FromSeat"/>): a typed address that reaches another project's broker would otherwise include
    /// the agent in the named project and offer it to the wrong one. Refused before anything is recorded. A project this
    /// machine describes is not asked: its address came from its own file.
    /// </para>
    /// </remarks>
    /// <param name="confirm">Whether the broker's registry must say it is <paramref name="project"/>'s, for an address given.</param>
    /// <param name="elsewhere">What to do when it does not answer, for a broker that is not started here, or null.</param>
    internal static async Task<string?> UnreachableAsync(
        string endpoint, string project, CancellationToken cancellationToken = default, bool confirm = false, string? elsewhere = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);

        GrpcChannel channel;

        try
        {
            channel = GrpcChannel.ForAddress(endpoint);
        }
        catch (Exception malformed) when (malformed is ArgumentException or UriFormatException)
        {
            // An address with no scheme, or one that is not an address at all. Reported rather than
            // thrown: this runs among the manifest's other refusals, and one of them throwing would
            // take the whole run down where every other says what is wrong with it.
            return $"the broker for '{project}' is recorded as '{endpoint}', which is not an "
                + $"address this can reach: {malformed.Message}";
        }

        try
        {
            var registry = await operatorsOf(channel).DescribeRegistryAsync(
                new Wire.Empty(),
                deadline: DateTime.UtcNow.Add(Reach),
                cancellationToken: cancellationToken);

            if (!confirm)
            {
                return null;
            }

            return BrokerProject.FromSeat(registry.Rows.Select(row => row.Name)) switch
            {
                { } serves when string.Equals(serves, project, StringComparison.Ordinal) => null,

                { } serves => $"the broker at {endpoint} serves '{serves}', not '{project}': give '{serves}' with "
                    + $"--into, or the address of '{project}''s broker.",

                null => $"the broker at {endpoint} does not say which project it serves, so it cannot be confirmed as "
                    + $"'{project}''s.",
            };
        }
        catch (RpcException failure)
        {
            return $"the broker for '{project}' at {endpoint} did not answer ({failure.StatusCode}). "
                + (elsewhere ?? "Start it first: enrolling leaves each agent registered, and that cannot be done without one.");
        }
        finally
        {
            channel.Dispose();
        }

        static Wire.Operators.OperatorsClient operatorsOf(GrpcChannel channel) => new(channel);
    }

    /// <summary>Starts an agent and waits for it to register itself.</summary>
    /// <param name="endpoint">The project's broker.</param>
    /// <param name="agent">The agent to start.</param>
    /// <param name="clock">Measures the wait.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <param name="saying">Told what it is waiting on and for how long, or null.</param>
    /// <returns>Whether it registered, and what to say about it.</returns>
    /// <exception cref="ArgumentException">The endpoint is blank.</exception>
    internal static async Task<Registration> StartAsync(
        string endpoint,
        AgentName agent,
        TimeProvider clock,
        CancellationToken cancellationToken = default,
        Action<string>? saying = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);
        ArgumentNullException.ThrowIfNull(clock);

        using var channel = GrpcChannel.ForAddress(endpoint);
        var operators = new Wire.Operators.OperatorsClient(channel);

        // Asked again until the node has had time to read the catalogue this run just wrote -- see
        // `CatchUp` for why the first answer cannot be trusted.
        var giveUp = clock.GetUtcNow() + CatchUp;
        var notSetUp = false;

        while (true)
        {
            try
            {
                // Only the person's own start ends a stop (SPEC.md §14), and this one is the enrolment's.
                if (await StoppedAsync(operators, agent, cancellationToken).ConfigureAwait(false))
                {
                    return new Registration(true, StaysStopped, Stopped: true);
                }

                var asked = await operators.StartAsync(
                    new Wire.StartRequest { Agent = agent.Value, Because = "it was just enrolled" },
                    deadline: DateTime.UtcNow.Add(StartReach),
                    cancellationToken: cancellationToken);

                if (asked.Changed)
                {
                    break;
                }

                notSetUp = asked.SetupProblem is not null;
            }
            catch (RpcException late) when (late.StatusCode == StatusCode.DeadlineExceeded)
            {
                // No answer in time is not a refusal: the node may have been asked, so this looks for the agent as ever.
                break;
            }
            catch (RpcException failure)
            {
                // It attached to this project before its node joined it, so the broker takes its process for one that nobody runs.
                if (failure.StatusCode == StatusCode.FailedPrecondition
                    && await RunsAsync(operators, agent, cancellationToken).ConfigureAwait(false))
                {
                    return new Registration(true, "written and registered.");
                }

                return new Registration(false, $"written, but the broker refused the start: {Quoting.Said(failure.Status.Detail)}");
            }

            if (clock.GetUtcNow() >= giveUp && notSetUp)
            {
                return new Registration(
                    false, "written, but this machine's node reads its setup as not right and did not start it. `parley agents` says why.");
            }

            if (clock.GetUtcNow() >= giveUp)
            {
                // The node holds this machine but still does not name the role among what it can launch,
                // or there is no node at all. Both mean nothing here will run it, and both are worth
                // saying plainly rather than as a failure: the two files are written and correct.
                return new Registration(
                    false,
                    "written, but this machine's node did not start it. Nothing will register it "
                    + "until its repository is opened.");
            }

            saying?.Invoke(WaitingForNode);

            await Task.Delay(Glance, cancellationToken).ConfigureAwait(false);
        }

        return await WaitAsync(operators, agent, clock, cancellationToken, saying).ConfigureAwait(false);
    }

    private static async Task<bool> StoppedAsync(Wire.Operators.OperatorsClient operators, AgentName agent, CancellationToken cancellationToken)
    {
        try
        {
            var registry = await operators.DescribeRegistryAsync(
                new Wire.Empty(), deadline: DateTime.UtcNow.Add(Reach), cancellationToken: cancellationToken);

            return registry.Rows.Any(row => row.HeldFor is Wire.HoldReason.Person && string.Equals(row.Name, agent.Value, StringComparison.Ordinal));
        }
        catch (RpcException late) when (late.StatusCode == StatusCode.DeadlineExceeded)
        {
            // Not the start's own silence, after which the agent is looked for: here nothing has been asked of the node yet.
            throw new RpcException(new Status(StatusCode.Unavailable, "it did not say in time whether you stopped the agent"));
        }
    }

    /// <summary>Whether an agent is attached, and so registered, and not held by a move.</summary>
    private static async Task<bool> RunsAsync(Wire.Operators.OperatorsClient operators, AgentName agent, CancellationToken cancellationToken)
    {
        try
        {
            var registry = await operators.DescribeRegistryAsync(
                new Wire.Empty(), deadline: DateTime.UtcNow.Add(Reach), cancellationToken: cancellationToken);

            return registry.Rows.Any(row => row.Connected && row.Move is null && string.Equals(row.Name, agent.Value, StringComparison.Ordinal));
        }
        catch (RpcException)
        {
            // The refusal is what is said then.
            return false;
        }
    }

    /// <summary>Which of these roles of this machine the broker has no registration for.</summary>
    /// <param name="endpoint">The broker.</param>
    /// <param name="roles">The roles.</param>
    /// <param name="cancellationToken">Stops the question.</param>
    /// <returns>Those it does not know, or none when it did not say.</returns>
    internal static async Task<IReadOnlyList<string>> MissingAsync(string endpoint, IReadOnlyList<string> roles, CancellationToken cancellationToken)
    {
        try
        {
            using var channel = GrpcChannel.ForAddress(endpoint);
            var registry = await new Wire.Operators.OperatorsClient(channel).DescribeRegistryAsync(
                new Wire.Empty(), deadline: DateTime.UtcNow.Add(Reach), cancellationToken: cancellationToken);

            return [.. roles.Where(role => !registry.Rows.Any(row =>
                string.Equals(row.Name, $"{role}@{MachineName.Current}", StringComparison.Ordinal)))];
        }
        catch (RpcException) when (!cancellationToken.IsCancellationRequested)
        {
            // The starts that follow ask the same broker, and say what is wrong with it.
            return [];
        }
    }

    /// <summary>Looks until the agent is in the registry, or until patience runs out.</summary>
    /// <param name="operators">The broker.</param>
    /// <param name="agent">Who to look for.</param>
    /// <param name="clock">Measures the wait.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <param name="saying">Told how long it has been waiting, or null.</param>
    /// <returns>Whether it appeared.</returns>
    /// <remarks>
    /// Polled rather than awaited on an event, because there is no event: registration happens
    /// inside the broker when a stream is accepted, and nothing on the operator surface reports it.
    /// A watcher would be a better shape and a larger change.
    /// </remarks>
    private static async Task<Registration> WaitAsync(
        Wire.Operators.OperatorsClient operators,
        AgentName agent,
        TimeProvider clock,
        CancellationToken cancellationToken,
        Action<string>? saying)
    {
        var began = clock.GetUtcNow();
        var deadline = began + Patience;

        while (true)
        {
            try
            {
                var registry = await operators.DescribeRegistryAsync(
                    new Wire.Empty(),
                    deadline: DateTime.UtcNow.Add(Reach),
                    cancellationToken: cancellationToken);

                if (registry.Rows.Any(row =>
                    string.Equals(row.Name, agent.Value, StringComparison.Ordinal)))
                {
                    return new Registration(true, "written and registered.");
                }
            }
            catch (RpcException failure)
            {
                // The broker answered the start and has stopped answering. Reported as unknown for
                // the same reason a timeout is: the agent may well have registered.
                return new Registration(
                    false, $"started, but the broker stopped answering: {Quoting.Said(failure.Status.Detail)}");
            }

            if (clock.GetUtcNow() >= deadline)
            {
                return new Registration(false, NotSeen);
            }

            saying?.Invoke(WaitingToRegister((int)(clock.GetUtcNow() - began).TotalSeconds));

            await Task.Delay(Glance, cancellationToken).ConfigureAwait(false);
        }
    }
}
