using System.Globalization;
using Grpc.Core;
using Parley.Headless;
using Wire = Parley.Transport;

namespace Parley.Cli;

/// <summary>Tells the broker when a turn this node gives begins and ends (SPEC.md §11.6).</summary>
/// <param name="nodes">The node's client.</param>
/// <param name="machine">This node's machine.</param>
/// <param name="output">Where a report that could not be sent is noted.</param>
/// <remarks>
/// <para>
/// <b>Why it exists</b>: when a turn ends with a command refused for want of permission and nothing reaches the
/// broker, the person's screen reads "working" for as long as nobody looks. The node knows how long the turn ran,
/// how it ended and what was refused, so it tells the broker.
/// </para>
/// <para>
/// <b>A report never fails the turn it describes.</b> Each is sent with a short deadline and any failure is noted and
/// dropped: a broker that is gone must not hold up an agent's work or make a finished turn look like a failed one.
/// The end is reported even when the turn throws, so the broker is not left holding a turn that will never end.
/// </para>
/// <para>
/// <b>A deadline that passed is tried again</b> (lens 1 run 115), for up to <see cref="Persistence"/>: a broker that
/// answers nothing for seconds is rewriting its store (SPEC.md §9.1), and holds every call until it finishes. A turn's
/// end or a launch dropped then was a wake that never came, or an agent read as open outside Parley. A broker that is
/// gone refuses at once, and is not retried.
/// </para>
/// </remarks>
internal sealed class TurnReporter(Wire.Nodes.NodesClient nodes, string machine, TextWriter output)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    /// <summary>Gets the machine this reports for.</summary>
    internal string Machine => machine;

    /// <summary>How long a report whose deadline passed goes on being tried.</summary>
    /// <remarks>
    /// Several times the longest rewrite measured (19 s, a 445 MB store on a busy disk; lens 1 run 115), and short enough
    /// that a broker which takes a report and never answers holds this node's next start for a minute, not for good:
    /// reports to other projects run under the start's gate (NodeCommand's TellJoinedAsync).
    /// </remarks>
    internal static readonly TimeSpan Persistence = TimeSpan.FromMinutes(1);

    /// <summary>Sends a report, again while its deadline passes and <see cref="Persistence"/> lasts.</summary>
    /// <typeparam name="T">The reply.</typeparam>
    /// <param name="send">The call, given its deadline.</param>
    /// <param name="stillTrue">
    /// Whether what it reports is still so, asked before each retry; <see langword="null"/> when it cannot stop being so.
    /// </param>
    /// <returns>The reply.</returns>
    /// <exception cref="RpcException">
    /// The broker refused it, it timed out for the whole of <see cref="Persistence"/>, or it stopped being true.
    /// </exception>
    private static async Task<T> PatientlyAsync<T>(Func<DateTime, Task<T>> send, Func<bool>? stillTrue = null)
    {
        var until = DateTime.UtcNow.Add(Persistence);

        while (true)
        {
            try
            {
                return await send(DateTime.UtcNow.Add(Patience)).ConfigureAwait(false);
            }
            catch (RpcException timedOut) when (timedOut.StatusCode == StatusCode.DeadlineExceeded
                                                 && DateTime.UtcNow < until
                                                 && (stillTrue?.Invoke() ?? true))
            {
                // Held up, not gone: round again.
            }
        }
    }

    /// <summary>Runs a turn, reporting its start and its end.</summary>
    /// <param name="agent">The agent whose turn it is.</param>
    /// <param name="turn">The turn, handed what to call once it actually begins.</param>
    /// <returns>What the turn came to.</returns>
    /// <remarks>
    /// <b>The start is reported when the turn begins, not when it is asked for</b>: a turn queued behind another for the
    /// same agent would otherwise be reported as starting early, and its end — the start plus the time it ran — would
    /// land before the work it took, so a stop on a refused permission would never be flagged. A
    /// turn that never began, cancelled while it queued, is reported not at all.
    /// <para>
    /// <b>A turn that ran out of time is reported ended only once <paramref name="settled"/> says the agent finished</b>
    /// (SPEC.md §11.6). The node stops waiting for its reply, but the agent is still at work; reporting the end then read
    /// as the agent idle while it worked, and the person's graph hid it among the agents not working.
    /// </para>
    /// </remarks>
    /// <param name="settled">
    /// For a turn that ran out of time, a task that completes once the agent has really finished, or null to report the end
    /// at once.
    /// </param>
    internal async Task<TurnOutcome> RunAsync(
        Parley.Core.AgentName agent,
        Func<Func<Task>, Task<TurnOutcome>> turn,
        Func<TurnOutcome, Task?>? settled = null)
    {
        ArgumentNullException.ThrowIfNull(turn);

        DateTimeOffset? began = null;

        async Task Began()
        {
            began = DateTimeOffset.UtcNow;

            await SendAsync(new Wire.TurnReport
            {
                Machine = machine,
                Agent = agent.Value,
                Started = new Wire.TurnStarted { StartedUtc = Stamp(began.Value) },
            }).ConfigureAwait(false);
        }

        TurnOutcome? outcome = null;

        try
        {
            outcome = await turn(Began).ConfigureAwait(false);

            return outcome;
        }
        finally
        {
            if (began is { } started)
            {
                if (outcome is { TimedOut: true } late && settled?.Invoke(late) is { } settling)
                {
                    try
                    {
                        await settling.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // The node is stopping: the end is said now, as it was before, rather than never.
                    }

                    // How long it really ran. A broker dates the turn's end from this (SPEC.md §11.6): given the node's patience
                    // instead, an end came before messages the agent collected in that same turn.
                    outcome = late with { Elapsed = DateTimeOffset.UtcNow - started };
                }

                await ReportEndAsync(agent, started, outcome).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Reports that an agent began a turn on its own, because background work it started finished (SPEC.md §11.6).</summary>
    /// <param name="agent">The agent, as this project names it.</param>
    /// <param name="began">When the turn began.</param>
    /// <returns>A task that completes when it has been reported, or could not be.</returns>
    internal Task BeganOnItsOwnAsync(Parley.Core.AgentName agent, DateTimeOffset began) =>
        SendAsync(new Wire.TurnReport
        {
            Machine = machine,
            Agent = agent.Value,
            Started = new Wire.TurnStarted { StartedUtc = Stamp(began) },
        });

    /// <summary>Reports that a turn an agent began on its own ended.</summary>
    /// <param name="agent">The agent, as this project names it.</param>
    /// <param name="began">When the turn began, which pairs the end with its start.</param>
    /// <param name="outcome">How it ended.</param>
    /// <returns>A task that completes when it has been reported, or could not be.</returns>
    internal Task EndedOnItsOwnAsync(Parley.Core.AgentName agent, DateTimeOffset began, TurnOutcome outcome) =>
        ReportEndAsync(agent, began, outcome);

    /// <summary>Reports what an agent has running in the background now: how many tasks, and each by the runner's id,
    /// kind and label (SPEC.md §11.6).</summary>
    /// <param name="agent">The agent, as this project names it.</param>
    /// <param name="work">What it has running.</param>
    /// <param name="stillTrue">Whether this is still the one to say, asked before a retry; null to always retry.</param>
    /// <returns>A task that completes when it has been reported, or could not be.</returns>
    internal Task BackgroundAsync(Parley.Core.AgentName agent, Parley.Headless.BackgroundSnapshot work, Func<bool>? stillTrue = null)
    {
        ArgumentNullException.ThrowIfNull(work);

        var background = new Wire.BackgroundWork { Tasks = work.Count, Sequence = work.Sequence, TurnOver = work.TurnOver };

        background.Running.AddRange(work.Listed.Select(task => new Wire.RunningTask
        {
            Id = task.Id,
            Kind = task.Kind switch
            {
                Parley.Core.TaskKind.Agent => Wire.TaskKind.Agent,
                Parley.Core.TaskKind.Command => Wire.TaskKind.Command,
                _ => Wire.TaskKind.Other,
            },
            Label = task.Name,
        }));

        return SendAsync(
            new Wire.TurnReport
            {
                Machine = machine,
                Agent = agent.Value,
                Background = background,
            },
            stillTrue);
    }

    /// <summary>Reports whether an agent's runner can take turns (SPEC.md §11.6).</summary>
    /// <param name="agent">The agent, as this project names it.</param>
    /// <param name="standing">How the runner stands.</param>
    /// <returns>A task that completes when it has been reported, or could not be.</returns>
    /// <remarks>Retried whatever has been said since: the broker drops one older than it holds.</remarks>
    internal Task RunnerAsync(Parley.Core.AgentName agent, Parley.Headless.RunnerStanding standing)
    {
        ArgumentNullException.ThrowIfNull(standing);

        return SendAsync(new Wire.TurnReport
        {
            Machine = machine,
            Agent = agent.Value,
            Runner = new Wire.RunnerStanding
            {
                RunnerProblem = standing.Problem is { } problem ? Said(problem) : null,
                Sequence = standing.Sequence,
            },
        });
    }

    /// <summary>Answers whether an agent may start a heavy command.</summary>
    /// <param name="token">The question's.</param>
    /// <param name="wait">Why it may not yet, or null when it may.</param>
    /// <param name="woken">Whether this node gives it a turn when there is room.</param>
    /// <returns>A task that completes when it has been answered, or could not be: then the broker lets the command run.</returns>
    internal async Task AnswerRoomAsync(string token, Parley.Core.MemoryWait? wait, bool woken)
    {
        try
        {
            _ = await nodes.AnswerRoomAsync(
                new Wire.RoomAnswer { Token = token, Answer = new Wire.AskRoomReply { Wait = Said(wait), Woken = woken } },
                deadline: DateTime.UtcNow.AddSeconds(5)).ConfigureAwait(false);
        }
        catch (RpcException)
        {
            // The one who asked has gone on by now.
        }
    }

    /// <summary>Answers how this machine's memory stands.</summary>
    /// <param name="token">The question's.</param>
    /// <param name="report">The answer.</param>
    /// <returns>A task that completes when it has been answered, or could not be: then the person is told that it did not answer.</returns>
    internal Task AnswerMemoryAsync(string token, Parley.Core.MemoryReport report) =>
        AnswerAsync(new Wire.MemoryAnswer { Token = token, Report = Said(report) });

    /// <summary>Answers whether a kind of command was forgotten.</summary>
    /// <param name="token">The question's.</param>
    /// <param name="forgot">Whether anything was known of it.</param>
    /// <returns>As <see cref="AnswerMemoryAsync"/>.</returns>
    internal Task AnswerForgetAsync(string token, bool forgot) => AnswerAsync(new Wire.MemoryAnswer { Token = token, Forgot = forgot });

    private async Task AnswerAsync(Wire.MemoryAnswer answer)
    {
        try
        {
            _ = await nodes.AnswerMemoryAsync(answer, deadline: DateTime.UtcNow.AddSeconds(5)).ConfigureAwait(false);
        }
        catch (RpcException)
        {
            // The one who asked has gone on by now.
        }
    }

    private static Wire.MemoryReport Said(Parley.Core.MemoryReport report) => new()
    {
        AtUtc = Stamp(report.At),
        Count = report.Count switch
        {
            Parley.Core.MemoryCount.Promised => Wire.MemoryCount.Promised,
            Parley.Core.MemoryCount.AvailableAndSwap => Wire.MemoryCount.AvailableAndSwap,
            _ => Wire.MemoryCount.NotRead,
        },
        LimitBytes = report.LimitBytes,
        LeftBytes = report.LeftBytes,
        SetAsideBytes = report.SetAsideBytes,
        RamBytes = report.RamBytes,
        AvailableBytes = report.AvailableBytes,
        HoldBelowBytes = report.HoldBelowBytes,
        ReleaseAtBytes = report.ReleaseAtBytes,
        GuessBytes = report.GuessBytes,
        RunsNeeded = report.RunsNeeded,
        Waiting =
        {
            report.Waiting.Select(one => new Wire.MemoryWaiter
            {
                Agent = one.Agent, SinceUtc = Stamp(one.Since), NeedsBytes = one.NeedsBytes, Kind = one.Kind,
                ExpectsBytes = one.ExpectsBytes, Learnt = one.Learnt, Command = one.Command,
            }),
        },
        Holders =
        {
            report.Holders.Select(one => new Wire.MemoryHolder
            {
                Program = one.Program, Processes = one.Processes, Bytes = one.Bytes, OfAnAgent = one.OfAnAgent,
            }),
        },
        Points =
        {
            report.Points.Select(one => new Wire.MemoryPoint
            {
                AtUtc = Stamp(one.At), LeftBytes = one.LeftBytes, AvailableBytes = one.AvailableBytes, Held = one.Held,
            }),
        },
        Kinds =
        {
            report.Kinds.Select(one => new Wire.MemoryKind
            {
                Kind = one.Kind, Repository = one.Repository, SetsAsideBytes = one.SetsAsideBytes, Runs = one.Runs, Known = one.Known,
            }),
        },
    };

    private static Wire.MemoryWait? Said(Parley.Core.MemoryWait? wait) => wait is { } waits
        ? new Wire.MemoryWait { SinceUtc = Stamp(waits.Since), FreeBytes = waits.FreeBytes, NeedsBytes = waits.NeedsBytes, Opened = waits.Opened }
        : null;

    /// <summary>Reports that an agent's start or turn waits for memory, or that it no longer does.</summary>
    /// <param name="agent">The agent, as this project names it.</param>
    /// <param name="wait">The wait, or null when nothing of it waits.</param>
    /// <param name="sequence">When it was read: the broker drops one older than it holds.</param>
    /// <returns>A task that completes when it has been reported, or could not be.</returns>
    internal Task MemoryAsync(string agent, Parley.Core.MemoryWait? wait, long sequence) => SendAsync(new Wire.TurnReport
    {
        Machine = machine,
        Agent = agent,
        Memory = new Wire.MemoryStanding
        {
            Wait = Said(wait),
            Sequence = sequence,
        },
    });

    /// <summary>Reports whether an agent's checkout is set up (SPEC.md §11.6).</summary>
    /// <param name="agent">The agent, as this project names it.</param>
    /// <param name="identity">Its identity, by which a broker finds one it still holds under an older name.</param>
    /// <param name="standing">What was read.</param>
    /// <param name="kept">Whether the start just asked for is kept until no project says that the agent is stopped.</param>
    /// <returns>A task that completes when it has been reported, or could not be.</returns>
    /// <remarks>Retried whatever has been said since: the broker drops one older than it holds.</remarks>
    internal Task SetupAsync(Parley.Core.AgentName agent, Parley.Core.AgentIdentity identity, SetupStanding standing, bool kept = false)
    {
        ArgumentNullException.ThrowIfNull(standing);

        return SendAsync(new Wire.TurnReport
        {
            Machine = machine,
            Agent = agent.Value,
            Setup = new Wire.SetupStanding
            {
                SetupProblem = standing.Problem is { } problem ? Said(problem) : null,
                Sequence = standing.Sequence,
                Starting = standing.Starting,
                Identity = identity.ToString(),
                Folder = standing.Folder,
                Kept = kept,
            },
        });
    }

    private static Wire.SetupProblem Said(Parley.Core.SetupProblem problem) => new()
    {
        Kind = problem.Kind switch
        {
            Parley.Core.SetupProblemKind.OldFormat => Wire.SetupProblemKind.OldFormat,
            Parley.Core.SetupProblemKind.FileMissing => Wire.SetupProblemKind.FileMissing,
            Parley.Core.SetupProblemKind.FileUnreadable => Wire.SetupProblemKind.FileUnreadable,
            Parley.Core.SetupProblemKind.RefusedSetting => Wire.SetupProblemKind.RefusedSetting,
            Parley.Core.SetupProblemKind.SettingTwice => Wire.SetupProblemKind.SettingTwice,
            Parley.Core.SetupProblemKind.NoIdentity => Wire.SetupProblemKind.NoIdentity,
            Parley.Core.SetupProblemKind.RegistryUnreadable => Wire.SetupProblemKind.RegistryUnreadable,
            Parley.Core.SetupProblemKind.NotEnrolled => Wire.SetupProblemKind.NotEnrolled,
            Parley.Core.SetupProblemKind.OtherFolder => Wire.SetupProblemKind.OtherFolder,
            Parley.Core.SetupProblemKind.FolderMissing => Wire.SetupProblemKind.FolderMissing,
            Parley.Core.SetupProblemKind.FileHeld => Wire.SetupProblemKind.FileHeld,
            Parley.Core.SetupProblemKind.FolderUnreadable => Wire.SetupProblemKind.FolderUnreadable,
            Parley.Core.SetupProblemKind.RunnerSettingsUnreadable => Wire.SetupProblemKind.RunnerSettingsUnreadable,
            _ => Wire.SetupProblemKind.Unspecified,
        },
        Path = problem.Path,
        Detail = problem.Detail,
        CalledThere = problem.CalledThere,
    };

    private static Wire.RunnerProblem Said(Parley.Core.RunnerProblem problem) => new()
    {
        Kind = problem.Kind switch
        {
            Parley.Core.RunnerProblemKind.SignedOut => Wire.RunnerProblemKind.SignedOut,
            Parley.Core.RunnerProblemKind.OutOfCredit => Wire.RunnerProblemKind.OutOfCredit,
            Parley.Core.RunnerProblemKind.UsageLimit => Wire.RunnerProblemKind.UsageLimit,
            _ => Wire.RunnerProblemKind.Unspecified,
        },
        Message = problem.Message,
        ResetsUtc = problem.Resets is { } resets ? Stamp(resets) : string.Empty,
    };

    private Task ReportEndAsync(Parley.Core.AgentName agent, DateTimeOffset started, TurnOutcome? outcome) =>
        SendAsync(new Wire.TurnReport
        {
            Machine = machine,
            Agent = agent.Value,
            Ended = new Wire.TurnEnded
            {
                StartedUtc = Stamp(started),
                // Never below nothing, which a clock set back would give: a broker ignores such an end, and the turn would read as running.
                ElapsedMs = (long)Math.Max(0, (outcome?.Elapsed ?? (DateTimeOffset.UtcNow - started)).TotalMilliseconds),
                Clean = outcome?.Succeeded ?? false,
                TimedOut = outcome?.TimedOut ?? false,
                ProcessDied = outcome?.ProcessDied ?? false,
                PermissionDenials = outcome?.PermissionDenials ?? 0,
                CostUsd = outcome?.CostUsd ?? 0,
                ModelTurns = outcome?.ModelTurns ?? 0,
            },
        });

    /// <summary>Tells the broker this node is about to start an agent, and gives back what to start it with.</summary>
    /// <param name="agent">The agent about to be started.</param>
    /// <param name="sequence">The node's reading number for this launch, taken before the process starts and given to every
    /// project told of it (<see cref="ReportRunningAsync"/>); 0 to take the next.</param>
    /// <param name="freshStart">Whether the agent was not running and is started, rather than restarted (SPEC.md §11.6).</param>
    /// <returns>The environment to add to the process: its launch token.</returns>
    /// <remarks>
    /// <b>Reported before the process starts</b>, so the broker knows the token when the adapter presents it; and, like a
    /// turn report, never allowed to stop the launch — a broker that did not hear it reads the agent as open outside
    /// Parley, which is honest about what it knows. A fresh token each launch, so a process left from an earlier launch of
    /// the agent cannot pass for the new one.
    /// </remarks>
    internal async Task<IReadOnlyDictionary<string, string>> LaunchAsync(
        Parley.Core.AgentName agent, long sequence = 0, bool freshStart = false)
    {
        var token = Guid.NewGuid().ToString("N");

        // Taken once, before the process starts: every reading it makes is numbered after, whichever try lands.
        if (sequence <= 0)
        {
            sequence = Parley.Headless.BackgroundSnapshot.NextSequence();
        }

#pragma warning disable CA1031 // A report must never stop a launch, whatever went wrong sending it.
        try
        {
            _ = await PatientlyAsync(async deadline => await nodes.ReportLaunchAsync(
                    new Wire.LaunchReport
                    {
                        Machine = machine,
                        Agent = agent.Value,
                        Token = token,
                        Sequence = sequence,
                        FreshStart = freshStart,
                    },
                    deadline: deadline))
                .ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            var why = failure is RpcException rpc
                ? rpc.Status.Detail is { Length: > 0 } detail ? detail : rpc.StatusCode.ToString()
                : failure.Message;

            await output.WriteLineAsync($"  {agent.Value}: could not tell the broker it was starting it — {Inert.Line(why)}")
                .ConfigureAwait(false);
        }
#pragma warning restore CA1031

        return new Dictionary<string, string> { [Parley.Core.LaunchToken.Variable] = token };
    }

    /// <summary>Tells a broker this node has joined the launch token of every agent it still runs on this machine.</summary>
    /// <param name="residents">The agents running here.</param>
    /// <returns>A task that completes when each has been reported.</returns>
    /// <remarks>
    /// <b>A broker that restarted knows no launch</b> (SPEC.md §11.7): its tokens are in memory. Without this, every
    /// process the node started before the restart read as open outside Parley on reattaching, and could be neither woken
    /// nor started (lens 1 run 104). Like a launch report, a failed one stops nothing.
    /// </remarks>
    internal async Task ReannounceAsync(
        IEnumerable<(Parley.Core.AgentIdentity Identity, Parley.Headless.ResidentAgent Resident, string Role)> residents)
    {
        foreach (var (identity, resident, role) in residents)
        {
            if (resident.IsAlive
                && resident.IssuedToken is { Length: > 0 } token
                && string.Equals(resident.Name.Machine, machine, StringComparison.Ordinal))
            {
                // Numbered before the reading below is taken, so that reading is sent at no less than the launch's number.
                var sequence = Parley.Headless.BackgroundSnapshot.NextSequence();

                await ReportRunningAsync(identity, role, token, resident.Workspace, () => Current(resident, token), sequence)
                    .ConfigureAwait(false);

                // A rejoin clears the broker's count of background work; work still running would read as idle until it
                // ended, which has no bound (review, lens 1 run 2 on ae1d0e0f).
                if (!Parley.Core.AgentName.TryJoin(role, machine, out var named))
                {
                    continue;
                }

                // The broker forgot it when the node left. Only a problem: nothing is what it holds already.
                if (resident.Standing is { Problem: not null } standing)
                {
                    await RunnerAsync(named, standing).ConfigureAwait(false);
                }

                if (resident.Background is { Count: > 0 } work)
                {
                    // **Sent at the launch's number when it was read before it.** The broker that lost the node takes the
                    // announcement as a new launch and holds nothing running at that number, and a reading numbered earlier
                    // lost to it: the agent read as idle while its work ran. Read after the number was taken, so a reading the
                    // runner makes after this one is numbered higher still and wins wherever it lands.
                    var sent = work.Sequence >= sequence ? work : work with { Sequence = sequence };

                    // Not retried once it has moved: a retry landing behind the pump's newer report would show work that has
                    // ended (review, lens 1 run B on d99806d9). The same snapshot, not an equal one, is what was read.
                    await BackgroundAsync(named, sent, () => ReferenceEquals(resident.Background, work)).ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>Tells this node's broker that a process it can start is running, under the name this project gives it.</summary>
    /// <param name="identity">The checkout.</param>
    /// <param name="role">What this project calls it.</param>
    /// <param name="token">The token the process was started with.</param>
    /// <param name="workspace">The checkout's folder, which the broker holds the name to (lens 2 run 111).</param>
    /// <param name="stillRunning">Whether the process started with <paramref name="token"/> is still the one running.</param>
    /// <param name="sequence">The node's reading number to announce it at; 0 to take the next.</param>
    /// <param name="freshStart">Whether the process was just started for an agent that was not running (SPEC.md §11.6).</param>
    /// <returns>A task that completes when it has been reported, or could not be.</returns>
    /// <remarks>
    /// <para>
    /// One checkout is one process in every project that enrols it, and the project that started it is not the only one
    /// that must know it is Parley's (lens 1 run 107). Like a launch report, a failed one stops nothing.
    /// </para>
    /// <para>
    /// <b>One number for every try.</b> The process is running and its runner's readings are numbered meanwhile, so a retry
    /// taking a new number could rank above a reading made after the first try and clear the work it shows.
    /// </para>
    /// <para>
    /// <b>Not tried again once the process it names has been replaced</b> (lens 2 run 119): a report held up by a rewrite
    /// and sent again after a restart had reported the new token would file the old one last, and the process running
    /// would read as open outside Parley.
    /// </para>
    /// </remarks>
    internal async Task ReportRunningAsync(
        Parley.Core.AgentIdentity identity,
        string role,
        string token,
        string workspace,
        Func<bool> stillRunning,
        long sequence = 0,
        bool freshStart = false)
    {
        if (!Parley.Core.AgentName.TryJoin(role, machine, out var named))
        {
            return;
        }

        if (sequence <= 0)
        {
            sequence = Parley.Headless.BackgroundSnapshot.NextSequence();
        }

#pragma warning disable CA1031 // A report must never stop the node, whatever went wrong sending it.
        try
        {
            _ = await PatientlyAsync(async deadline => await nodes.ReportLaunchAsync(
                    new Wire.LaunchReport
                    {
                        Machine = machine,
                        Agent = named.Value,
                        Token = token,
                        Identity = identity.ToString(),
                        Workspace = workspace,
                        // Numbered like a launch: to a project that had not heard of this process it is one, and the last
                        // process's late reading must lose to it there too (lens 1 run 3 on #115). For a process the
                        // broker already knows it changes nothing.
                        Sequence = sequence,
                        FreshStart = freshStart,
                    },
                    deadline: deadline),
                    stillRunning)
                .ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            await output.WriteLineAsync(
                    $"  {named.Value}: could not tell the broker it is running it — {Inert.Line(failure.Message)}")
                .ConfigureAwait(false);
        }
#pragma warning restore CA1031
    }

    /// <summary>Whether a process is still running and is the one started with a token.</summary>
    /// <param name="resident">The process.</param>
    /// <param name="token">The token.</param>
    /// <returns>Whether a report of that token is still true.</returns>
    internal static bool Current(Parley.Headless.ResidentAgent resident, string token) =>
        resident.IsAlive && string.Equals(resident.IssuedToken, token, StringComparison.Ordinal);

    /// <summary>Tells the broker where each agent of the project is and whether it runs (SPEC.md §14).</summary>
    /// <param name="agents">The agents.</param>
    /// <param name="sequence">When they were read, in the order every reading of this node is numbered.</param>
    /// <param name="answers">The token of the question this answers, or empty.</param>
    /// <returns>Whether it was told.</returns>
    internal async Task<bool> PlacesAsync(IReadOnlyCollection<AgentIs> agents, long sequence, string answers)
    {
        var report = new Wire.PlacesReport
        {
            Machine = machine, Sequence = sequence, Answers = answers, AnyCase = Parley.Configuration.LocalFolder.AnyCase,
        };

        foreach (var agent in agents)
        {
            if (Parley.Core.AgentName.TryJoin(agent.Role, machine, out var named))
            {
                report.Places.Add(new Wire.AgentPlace
                {
                    Agent = named.Value, Identity = agent.Identity.ToString(), Folder = agent.Folder, Running = agent.Running,
                    Found = agent.Found,
                });
            }
        }

#pragma warning disable CA1031 // A report that cannot be sent is noted, as every report from a node is.
        try
        {
            _ = await PatientlyAsync(async deadline => await nodes.ReportPlacesAsync(report, deadline: deadline)).ConfigureAwait(false);

            return true;
        }
        catch (Exception failure)
        {
            var why = failure is RpcException rpc
                ? rpc.Status.Detail is { Length: > 0 } detail ? detail : rpc.StatusCode.ToString()
                : failure.Message;

            await output.WriteLineAsync($"  could not tell the broker where its agents are — {Inert.Line(why)}").ConfigureAwait(false);

            return false;
        }
#pragma warning restore CA1031
    }

    /// <summary>Runs a turn through a reporter when there is one, and plainly when there is not.</summary>
    /// <param name="reporter">The reporter, or null.</param>
    /// <param name="asked">The name the asking project gave the agent, which the turn is reported under.</param>
    /// <param name="turn">The turn, handed what to call once it actually begins.</param>
    /// <param name="settled">For a turn that ran out of time, what completes once the agent has really finished.</param>
    /// <returns>What the turn came to.</returns>
    internal static Task<TurnOutcome> Run(
        TurnReporter? reporter,
        Parley.Core.AgentName asked,
        Func<Func<Task>, Task<TurnOutcome>> turn,
        Func<TurnOutcome, Task?>? settled = null) =>
        reporter is null ? turn(static () => Task.CompletedTask) : reporter.RunAsync(asked, turn, settled);

    private static string Stamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

#pragma warning disable CA1031 // A report must never fail a turn, whatever went wrong sending it.
    private async Task SendAsync(Wire.TurnReport report, Func<bool>? stillTrue = null)
    {
        try
        {
            _ = await PatientlyAsync(async deadline => await nodes.ReportTurnAsync(report, deadline: deadline), stillTrue)
                .ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            var why = failure is RpcException rpc
                ? rpc.Status.Detail is { Length: > 0 } detail ? detail : rpc.StatusCode.ToString()
                : failure.Message;

            await output.WriteLineAsync($"  {report.Agent}: could not report its turn to the broker — {Inert.Line(why)}")
                .ConfigureAwait(false);
        }
    }
#pragma warning restore CA1031
}
