using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Parley.Configuration;
using Parley.Core;

namespace Parley.Headless;

/// <summary>
/// One agent, started once and kept alive across many turns.
/// </summary>
/// <remarks>
/// <para>
/// A process started
/// per message can answer a bounded factual question — the envelope of §5.3 carries the ask
/// back, so a cold reader has what it needs — but it cannot hold a position
/// across turns. It cannot remember why it asked a clarification, cannot get better at its own
/// domain by answering thirty questions about it, and cannot negotiate a contested boundary,
/// which is the case the protocol exists for.
/// </para>
/// <para>
/// So the process stays up and the turns arrive over its standard input. A resident agent keeps
/// one conversation for its whole life: it accumulates its own diplomatic history, separate from
/// whatever a person is doing in that repository, and every turn lands in a session that
/// remembers the last one.
/// </para>
/// <para>
/// <b>Standard input is the turn channel.</b> It is how a turn is delivered, and it stays open
/// for exactly as long as the agent should live. Closing it is how the agent is told to quit.
/// </para>
/// <para>
/// Standard output is drained continuously by a background pump rather than read per turn. With
/// a long-lived process that is not a nicety: a pipe nobody is reading fills, and a full pipe
/// blocks the writer, so an unread agent wedges at exactly the moment it has most to say.
/// </para>
/// </remarks>
public sealed class ResidentAgent : IAsyncDisposable
{
    /// <summary>How long the end of an ended process's standard error is waited for.</summary>
    /// <remarks>Something it started can hold the pipe open after it has gone.</remarks>
    private static readonly TimeSpan LastWords = TimeSpan.FromSeconds(2);

    private readonly Process _process;
    private readonly RunnerKind _kind;
    private readonly SemaphoreSlim _turnLock = new(1, 1);

    // The end of standard error. Nothing an agent *says* is here: that travels as messages under §9.4's retention. What this
    // holds is the runner failing: a command not found, a bad flag, an account that is not signed in. Without it a node says
    // only that an agent died, which names the symptom and hides the cause.
    private readonly StderrTail _errors = new();
    private readonly TimeProvider _clock;
    private readonly Task _outputPump;
    private readonly Task _errorPump;
    private readonly Task _endPump;
    private readonly TaskCompletionSource _watched = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Whether this node ended the process, set before it is told to go, so an ending nobody asked for is told apart.
    private volatile bool _toldToGo;

    private volatile string? _sessionId;
    private volatile bool _stopping;
    private volatile bool _startAskedWhileStopping;

    // What the agent does on its own (OwnWork). Read and written on the pump, except as each says.
    private readonly Channel<Func<OwnWork, Task>> _notices =
        Channel.CreateUnbounded<Func<OwnWork, Task>>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _noticePump;
    private readonly Lock _ownLock = new();
    // The count and the list together, replaced whole, so a reader never sees one without the other.
    private volatile BackgroundSnapshot _background = BackgroundSnapshot.None;
    // Whether a task left the list since the last result, under _ownLock: the turn that ends next is the one that read it.
    private bool _taskEndedSinceResult;
    // When the count last fell to none, by the clock's timestamp; 0 when it never did.
    private long _backgroundEnded;
    private volatile bool _answeredOnce;
    private volatile OwnWork? _watch;
    private TaskCompletionSource<RunnerEvent?>? _ownTurn;
    private Task _ownTurnTask = Task.CompletedTask;

    // Whether an own turn holds the agent's turn lock right now, and the own turns waiting to be handed it, both under
    // _ownLock. A turn that has ended and a turn that holds the lock are different things: one queued behind another has its
    // result and does not hold it. A turn that ends with another waiting hands the lock over without releasing it, so the
    // lock is never free between two own turns for a given turn or an init to mistake.
    private bool _ownHolds;
    private readonly Queue<TaskCompletionSource> _ownQueue = new();

    // Where a given turn stands, all under _ownLock. _reply is the turn's reply, set from when its prompt is written until a
    // reply is read off the process or the turn stops waiting: a result is paired with the turn waiting for one, never
    // queued for whichever turn comes next. _givenAnswered says the reply has been read while the turn still holds the
    // agent: between that on the pump and the turn letting go on another thread, an init is a turn of the agent's own, and
    // it queues behind the given turn, which hands it the agent. _initWhileHeld says an init was read while a turn held the
    // agent and was not counted as a turn of the agent's own: a turn the runner began as the given turn's prompt arrived,
    // into which it folds that prompt and answers both with one result, tagged with the turn's origin.
    private TaskCompletionSource<RunnerEvent?>? _reply;
    private bool _givenAnswered;
    private bool _initWhileHeld;

    // Replies owed to nobody, all under _ownLock: how many prompts were written whose turns gave up waiting before a reply
    // came, signalled each time one is paid or the output ends; and, so a reply that will never come is told apart from one
    // that is slow, how many results had been read when the last prompt was written. Lines read is read without the lock.
    private int _owed;
    private TaskCompletionSource _owedChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _results;
    private long _resultsAtLastPrompt = -1;
    private long _prompts;
    private long _lines;

    // Read and written only on the pump.
    private readonly AntigravityTurns _turnsOfAgy = new();

    // Whether the runner has said that it began a turn since its last result, under _ownLock.
    private bool _begunSinceResult;
    private bool _outputEnded;

    // What the runner last said on its own account, both read and written only on the pump: the error on the turn's latest
    // top-level assistant line, null once it goes on after one; and when the usage limit it was last refused under resets, until
    // a model answers.
    private string? _runnerError;
    private DateTimeOffset? _limitResets;

    // Whether the runner can take turns, as it last showed; null until it has shown either. Written on the pump.
    private volatile RunnerStanding? _standing;

    private ResidentAgent(
        AgentName name, string workspace, Process process, RunnerKind kind, TimeProvider clock)
    {
        Name = name;
        Workspace = workspace;
        _process = process;
        _kind = kind;
        _clock = clock;

        _noticePump = Task.Run(PumpNoticesAsync);
        _outputPump = Task.Run(PumpOutputAsync);
        _errorPump = Task.Run(PumpErrorAsync);
        _endPump = Task.Run(TellOfTheEndAsync);
    }

    /// <summary>Which runner this process is (SPEC.md §11.1).</summary>
    public RunnerKind Runner => _kind;

    /// <summary>How many background tasks the agent last said it has running (SPEC.md §11.6).</summary>
    public int BackgroundTasks => _background.Count;

    /// <summary>Whether the agent has background work, or it ended so lately that the agent may not have taken it up yet.</summary>
    /// <remarks>
    /// The runner says its tasks have ended a moment before it begins the turn that takes up what they found. In that moment
    /// the agent has neither, and reads as idle.
    /// </remarks>
    public bool HasBackgroundWork =>
        BackgroundTasks > 0
        || (Volatile.Read(ref _backgroundEnded) is not 0 and var ended && _clock.GetElapsedTime(ended) < TakesItUpWithin);

    private static readonly TimeSpan TakesItUpWithin = TimeSpan.FromSeconds(5);

    /// <summary>What the agent last said it has running in the background: the count, and each task it could name.</summary>
    public BackgroundSnapshot Background => _background;

    /// <summary>Whether the agent's runner can take turns, as it last showed, or null until it has (SPEC.md §11.6).</summary>
    public RunnerStanding? Standing => _standing;

    /// <summary>How many results the agent has given, of any turn: what <see cref="TurnSettledAsync"/> counts from.</summary>
    public long ResultsGiven
    {
        get
        {
            lock (_ownLock)
            {
                return _results;
            }
        }
    }

    private long PromptsGiven
    {
        get
        {
            lock (_ownLock)
            {
                return _prompts;
            }
        }
    }

    /// <summary>How long an agent that gave a result, with a reply still owed, is given to say that it began the next turn.</summary>
    private static readonly TimeSpan Breath = TimeSpan.FromSeconds(5);

    /// <summary>Waits until the agent has finished with a given turn that ran out of time, or its process ends.</summary>
    /// <param name="late">How the turn came out: timed out.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>A task that completes when the agent is in no turn, has been given another prompt, or is gone.</returns>
    /// <remarks>
    /// <para>
    /// <b>Asked of the agent, and not counted in results</b>, because the next result need not be this turn's: one queued behind another, or
    /// given while the agent was in a turn of its own, took that turn's result for its own end, and read as idle while the agent worked on it.
    /// </para>
    /// <para>
    /// A prompt the runner folded into a turn of its own is never answered by itself, and one it queued begins a turn a moment after that
    /// result. The two look alike until the runner says it began, so a reply still owed is given <see cref="Breath"/>. A later prompt is
    /// written only once this one is accounted for, so it ends the wait too.
    /// </para>
    /// </remarks>
    public async Task GivenTurnSettledAsync(TurnOutcome late, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(late);

        var rested = false;

        while (true)
        {
            Task changed;
            bool working;

            lock (_ownLock)
            {
                working = RunnerInATurn;

                if (_outputEnded || _prompts > late.Prompts || (!working && (_owed == 0 || rested)))
                {
                    return;
                }

                changed = _owedChanged.Task;
            }

            rested = false;

            if (working)
            {
                await changed.WaitAsync(cancellationToken).ConfigureAwait(false);
                continue;
            }

            try
            {
                await changed.WaitAsync(Breath, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                rested = true;
            }
        }
    }

    /// <summary>Waits until the agent gives a result after <paramref name="seen"/>, or its process ends: the end of a turn of its own.</summary>
    /// <param name="seen">How many results it had given, from <see cref="ResultsGiven"/>, before the turn began.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>A task that completes when the agent has finished something since, or is gone.</returns>
    /// <remarks>
    /// <b>A turn that ran past its time is still running</b> (SPEC.md §11.6). The node stops waiting for its reply so
    /// the stream stays in step, but the agent is left at work, and saying the turn had ended then read as the agent idle
    /// while it worked: the person's graph hid it among the agents not working. Its end is said once this completes, when
    /// the agent has answered or gone. No time bound: nothing times out, and a turn that never ends is still shown as one.
    /// </remarks>
    public async Task TurnSettledAsync(long seen, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            Task changed;

            lock (_ownLock)
            {
                if (_results > seen || _outputEnded)
                {
                    return;
                }

                changed = _owedChanged.Task;
            }

            await changed.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>How long a turn the agent began on its own is waited for before it is reported timed out.</summary>
    /// <remarks>The node's patience with a turn it gave; a node sets it to the same.</remarks>
    public TimeSpan OwnTurnPatience { get; set; } = TimeSpan.FromMinutes(20);

    /// <summary>Tells someone what the agent does on its own: its background work and the turns it begins itself.</summary>
    /// <param name="watch">Who to tell.</param>
    /// <remarks>
    /// Background work already running, how the runner stands, and that the process has ended are told at once, so a watch set a moment after the
    /// start misses nothing that counts.
    /// </remarks>
    public void Watch(OwnWork watch)
    {
        ArgumentNullException.ThrowIfNull(watch);

        _watch = watch;

        if (_background is { Count: > 0 } running)
        {
            Notify(w => w.BackgroundChanged(running));
        }

        if (_standing is { } standing)
        {
            Notify(w => w.RunnerStood?.Invoke(standing) ?? Task.CompletedTask);
        }

        _ = _watched.TrySetResult();
    }

    /// <summary>Gets who this agent is, as the registry names it.</summary>
    public AgentName Name { get; }

    /// <summary>The launch token this process was started with, or <see langword="null"/> for none (SPEC.md §11.7).</summary>
    /// <remarks>Kept so a node rejoining a broker can tell it again which processes it started.</remarks>
    public string? IssuedToken { get; private init; }

    /// <summary>Gets the directory the agent runs in.</summary>
    public string Workspace { get; }

    /// <summary>Gets the runner's own identifier for the conversation, once it has reported one.</summary>
    /// <remarks>
    /// Useful for an operator who wants to open the same conversation by hand and read what the
    /// agent has been saying. It is reported by the runner rather than chosen here, because a
    /// resident agent that is restarted gets a new one and pretending otherwise would mislead.
    /// </remarks>
    public string? SessionId => _sessionId;

    /// <summary>Gets the operating system's identifier of the agent's process, or 0 once it cannot be read.</summary>
    /// <remarks>
    /// So a node can tell a process it hosts from one a node that is gone left behind, and never end the first as the second
    /// (SPEC.md §11.1).
    /// </remarks>
    public int ProcessId
    {
        get
        {
            try
            {
                return _process.Id;
            }
            catch (InvalidOperationException)
            {
                return 0;
            }
        }
    }

    /// <summary>Gets whether the agent is being stopped: its input is closed and its process may not have exited yet.</summary>
    /// <remarks>
    /// A process in this state is still alive and can take nothing. Whoever is asked to start the agent meanwhile must not hand
    /// it a turn, which would come back as a process that died, with the start it was asked for never made.
    /// </remarks>
    public bool IsStopping => _stopping;

    /// <summary>Gets or sets whether a start was asked for while the agent was being stopped, so whoever is stopping it starts it again.</summary>
    public bool StartAskedWhileStopping
    {
        get => _startAskedWhileStopping;
        set => _startAskedWhileStopping = value;
    }

    /// <summary>Gets whether the agent is in a turn, whoever began it, one that is no longer waited for included.</summary>
    /// <remarks>
    /// What ending the process now would cut off. A turn that ran past its time, or whose project this node has left, holds the
    /// agent no more and is still the agent at work, so the lock alone does not say it.
    /// </remarks>
    public bool IsAtWork
    {
        get
        {
            if (!IsAlive)
            {
                return false;
            }

            lock (_ownLock)
            {
                return _turnLock.CurrentCount == 0 || RunnerInATurn;
            }
        }
    }

    /// <summary>Gets whether the agent's process is still running.</summary>
    public bool IsAlive
    {
        get
        {
            try
            {
                return !_process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    /// <summary>Gets the end of what the runner wrote to standard error, a few lines, with what may be a credential left out.</summary>
    /// <returns>The lines, oldest first, or an empty string.</returns>
    /// <remarks>
    /// The only form of it that is kept or given out (<see cref="StderrTail"/>). It is still another program's text, so
    /// whoever prints it neutralises it.
    /// </remarks>
    public string Diagnostics() => string.Join(Environment.NewLine, _errors.Lines());

    /// <summary>
    /// Starts an agent and leaves it running.
    /// </summary>
    /// <param name="name">Who is being started.</param>
    /// <param name="command">What to run.</param>
    /// <param name="workspace">The directory to run it in.</param>
    /// <param name="clock">The clock turns are measured against.</param>
    /// <param name="environment">
    /// Added to what the process inherits — the launch token a node gives each process it starts (SPEC.md §11.7).
    /// </param>
    /// <returns>The running agent.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    /// <exception cref="DirectoryNotFoundException">The workspace does not exist.</exception>
    /// <exception cref="InvocationFailedException">The runner could not be started.</exception>
    /// <remarks>
    /// The workspace is checked before launching rather than after failing. A registry entry can
    /// name a directory that has since moved, and the process-start failure for that is an
    /// obscure platform error; telling an operator which of the two is wrong is the whole
    /// difference between a fixable fleet and a mysterious one.
    /// </remarks>
    public static ResidentAgent Start(
        AgentName name,
        InvocationCommand command,
        string workspace,
        TimeProvider clock,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentException.ThrowIfNullOrWhiteSpace(workspace);

        if (!Directory.Exists(workspace))
        {
            throw new DirectoryNotFoundException(
                $"The registry says {name.Value} works in '{workspace}', and that directory does " +
                "not exist. It cannot be started until the registry and the disk agree.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = command.FileName,
            WorkingDirectory = workspace,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var argument in command.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        // Added to what the process inherits, never in place of it: the agent's own tools need PATH and the rest.
        foreach (var (key, value) in environment ?? new Dictionary<string, string>())
        {
            startInfo.Environment[key] = value;
        }

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };

        try
        {
            process.Start();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            process.Dispose();

            throw new InvocationFailedException(
                $"Could not start {name.Value}: '{command.FileName}' would not run in " +
                $"'{workspace}'. {ex.Message}",
                ex);
        }

        return new ResidentAgent(name, workspace, process, command.Kind, clock)
        {
            IssuedToken = environment is not null && environment.TryGetValue(Parley.Core.LaunchToken.Variable, out var token)
                ? token
                : null,
        };
    }

    /// <summary>
    /// Gives the agent a turn and waits for it to finish.
    /// </summary>
    /// <param name="text">What to say to it.</param>
    /// <param name="timeout">How long to wait before giving up on this turn.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>What the turn cost and how it ended.</returns>
    /// <exception cref="ArgumentException"><paramref name="text"/> is empty.</exception>
    /// <remarks>
    /// <para>
    /// One turn at a time. Two turns in flight would interleave on one stream with no way to tell
    /// whose result was whose, and the agent would be answering two prompts in one context.
    /// </para>
    /// <para>
    /// <b>A timeout does not kill the agent.</b> The process holds the agent's entire accumulated context, and discarding that because one
    /// turn ran long is a far worse trade than waiting. So a timed-out turn is recorded and left:
    /// the exchange is unharmed — still owed, still open, tried again — and the result that
    /// eventually arrives is discarded before the next turn rather than being read as its answer.
    /// Without that bookkeeping the stream desynchronises and every later turn reads the previous
    /// turn's reply. An agent that does not take its prompt within the timeout is another matter, and is ended.
    /// </para>
    /// </remarks>
    public Task<TurnOutcome> TakeTurnAsync(
        string text, TimeSpan timeout, CancellationToken cancellationToken = default) =>
        TakeTurnAsync(text, timeout, static () => Task.CompletedTask, cancellationToken);

    /// <summary>
    /// Gives the agent a turn, saying when it actually begins, and waits for it to finish.
    /// </summary>
    /// <param name="text">What to say to it.</param>
    /// <param name="timeout">How long to wait before giving up on this turn.</param>
    /// <param name="began">Run once the turn holds the agent, before anything is said to it.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>What the turn cost and how it ended.</returns>
    /// <remarks>
    /// <b>A turn begins when it holds the agent, not when it is asked for.</b> A second wake while a turn runs queues
    /// behind it, and a start reported at the asking put the turn's end — start plus <see cref="TurnOutcome.Elapsed"/>,
    /// which is measured from here — before the work it picked up, so a turn stopped on a refused permission would never
    /// be flagged or shown stopped.
    /// </remarks>
    public async Task<TurnOutcome> TakeTurnAsync(
        string text, TimeSpan timeout, Func<Task> began, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentNullException.ThrowIfNull(began);

        await _turnLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        var started = _clock.GetTimestamp();

        try
        {
            // **A turn given to a process that has gone never began**, so it is not said to have. A turn queued behind a stop
            // reaches here once the stop has ended the process; telling the broker it had begun read there as the asking
            // answered, and a person's start of an agent that was still stopping was then forgotten.
            if (!IsAlive)
            {
                return Died(started);
            }

            await began().ConfigureAwait(false);

            if (!IsAlive)
            {
                return Died(started);
            }

            // **Nothing is said while a reply is still owed to nobody** (lens 1 run 102): the agent is working on a prompt
            // a turn gave up on, and a prompt written now would be answered by that reply. So the turn waits for it, for
            // as long as the turn itself may take, and ends timed out with nothing said if it does not come.
            switch (await DiscardAbandonedResultsAsync(timeout, cancellationToken).ConfigureAwait(false))
            {
                case Drained.Died:
                    return Died(started);
                case Drained.StillOwed:
                    return new TurnOutcome(
                        Completed: false, IsError: false, StopReason: null,
                        _clock.GetElapsedTime(started), CostUsd: 0, ModelTurns: 0,
                        PermissionDenials: 0, TimedOut: true, ProcessDied: false) { Prompts = PromptsGiven };
            }

            var message = BuildTurnMessage(text, _kind);

            // **The caller's cancel never interrupts the prompt half-way** (lens 1 run 129). Standard input flushes on
            // every write, so a cancel seen by the flush, or by the write's own flush on Windows, came after the line had
            // gone: the agent answered a prompt nobody was owed and every later turn stayed one reply behind. So the cancel
            // is looked at before anything is said, when nothing is owed, and after the whole line is, when the reply is.
            cancellationToken.ThrowIfCancellationRequested();

            // From here the next reply that is not the agent's own business is this turn's: replies owed to nobody were
            // drained above, before anything was said.
            var reply = new TaskCompletionSource<RunnerEvent?>(TaskCreationOptions.RunContinuationsAsynchronously);
            long prompt;

            lock (_ownLock)
            {
                if (_outputEnded)
                {
                    return Died(started);
                }

                prompt = ++_prompts;
                _reply = reply;
                _givenAnswered = false;
                _resultsAtLastPrompt = _results;
            }

            var sending = SendAsync(message.ToJsonString());

            try
            {
                await sending.WaitAsync(timeout, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                return Died(started);
            }
            catch (TimeoutException)
            {
                // **An agent that will not take its prompt is ended, unlike one that runs long.** It is owed no reply, so
                // it is not busy: it has stopped reading its input, for as long as a whole turn may take. And part of the
                // line may already be in the pipe, so whatever is written next joins it as one broken line, and no turn
                // could be put to it again. The context a timeout keeps alive is out of reach, so the process is killed and
                // the turn is reported as its death, which is what the node replaces on the next wake. The kill is also
                // what ends the write, which a cancel cannot reach on every platform.
                //
                // Said to be this node's doing, or the log would tell a person that it ended by itself. Not when it had
                // already gone: that ending is its own.
                if (IsAlive)
                {
                    _toldToGo = true;
                }

                Kill();

                try
                {
                    // Bounded too: another child started at the same moment can inherit the pipe and keep it open.
                    await Quietly(sending).WaitAsync(timeout, CancellationToken.None).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                }

                return Died(started);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                // The caller's, while the line went: it is said, so its reply is owed to nobody, as below.
                _ = StopWaiting(reply);
                cancellationToken.ThrowIfCancellationRequested();
            }

            try
            {
                return await reply.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false) is { } evt
                    ? Completed(evt, started)
                    : Died(started);
            }
            catch (TimeoutException)
            {
                // This turn ran past its timeout. The agent is left alive deliberately -- see the remarks -- and its
                // eventual result is owed to nobody, unless it was read in the moment the wait ran out.
                if (StopWaiting(reply))
                {
                    return await reply.Task.ConfigureAwait(false) is { } late ? Completed(late, started) : Died(started);
                }

                return new TurnOutcome(
                    Completed: false, IsError: false, StopReason: null,
                    _clock.GetElapsedTime(started), CostUsd: 0, ModelTurns: 0,
                    PermissionDenials: 0, TimedOut: true, ProcessDied: false) { Prompts = prompt };
            }
            catch (OperationCanceledException)
            {
                // The caller's, after the prompt was written: a node stopping while the process lives on, as a project
                // restarted under `serve` does. The agent still answers, and that answer is owed to nobody either.
                // Uncounted, it was read as the next turn's, and every turn after stayed one reply behind (lens 1 run 101).
                _ = StopWaiting(reply);

                throw;
            }
        }
        finally
        {
            // Letting go, or handing over to a turn of the agent's own that began after this turn's reply was read, is one
            // act under _ownLock, as it is between two own turns (RunOwnTurnAsync): the agent is never free in between for
            // an init to find it held by nobody, or for a stop to close its input mid-work.
            lock (_ownLock)
            {
                _reply = null;
                _givenAnswered = false;
                _initWhileHeld = false;

                if (_ownQueue.Count > 0)
                {
                    _ownHolds = true;
                    _ = _ownQueue.Dequeue().TrySetResult();
                }
                else
                {
                    _turnLock.Release();
                }
            }
        }
    }

    /// <summary>
    /// Tells the agent to quit, and waits for it to.
    /// </summary>
    /// <param name="grace">How long to allow before killing it.</param>
    /// <param name="cancellationToken">Cancels the wait, after which the agent is killed.</param>
    /// <returns><see langword="true"/> if it exited on its own.</returns>
    /// <remarks>
    /// Closing standard input is the polite form and the runner honours it: end of input is end
    /// of conversation, and the process exits zero. The kill is the fallback for an agent wedged
    /// mid-turn, which cannot be ruled out — a turn holds no lock the shutdown can wait on,
    /// because waiting for one would let a stuck agent block the whole fleet from stopping.
    /// </remarks>
    public async Task<bool> ShutdownAsync(
        TimeSpan grace, CancellationToken cancellationToken = default)
    {
        _stopping = true;

        if (!IsAlive)
        {
            return true;
        }

        _toldToGo = true;

        try
        {
            _process.StandardInput.Close();
        }
        catch (Exception ex)
            when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Already gone, or still being written to. The wait below settles it either way.
            //
            // **InvalidOperationException is the one this method's own design makes ordinary.** A
            // StreamWriter refuses Close() while an asynchronous write is still in flight, saying "the
            // stream is currently in use by a previous operation" — and the remark above deliberately
            // declines to synchronise a shutdown against a turn, because waiting on a turn's lock would
            // let one wedged agent stop the whole fleet from stopping. Dispatching a turn and stopping
            // the agent are therefore allowed to collide, and this is what the collision throws.
            //
            // Swallowing it is right rather than merely convenient: closing standard input is only the
            // polite form of stopping, and everything that actually guarantees the process is gone —
            // the bounded wait, then Kill — is below and runs regardless.
            //
            // Left uncaught it would escape ShutdownAsync into whoever is stopping the fleet, so one
            // agent being mid-turn could abandon the stop of every agent after it.
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(grace);

        try
        {
            await _process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);

            return true;
        }
        catch (OperationCanceledException)
        {
            Kill();

            return false;
        }
    }

    /// <summary>Kills the agent's process and everything it started.</summary>
    /// <remarks>
    /// Never throws for a kill that failed. Both callers have something still to settle after it, a bounded wait on the
    /// write the kill was meant to end or the shutdown's answer, and a kill that escaped would leave the write pending and
    /// the stop of every agent after this one abandoned.
    /// </remarks>
    private void Kill()
    {
        try
        {
            _process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            // It exited before the kill.
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or AggregateException)
        {
            // The system refused the kill, for the process or one it started. Nothing more can be done from here; what the
            // caller waits on next is bounded.
        }
    }

    private static JsonObject BuildTurnMessage(string text, RunnerKind kind) =>
        kind == RunnerKind.Antigravity
            ? new JsonObject
            {
                ["event"] = "user",
                ["message"] = new JsonObject
                {
                    ["content"] = text,
                },
            }
            : new JsonObject
            {
                ["type"] = "user",
                ["message"] = new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray(
                        new JsonObject { ["type"] = "text", ["text"] = text })
                },
            };

    /// <summary>Writes one line to the agent's standard input, whole.</summary>
    /// <param name="line">The line.</param>
    /// <returns>A task that completes when the line has gone.</returns>
    /// <remarks>
    /// Given no token on purpose: a write stopped part-way leaves part of a line in the pipe. Its caller bounds the wait.
    /// </remarks>
    private async Task SendAsync(string line)
    {
        await _process.StandardInput.WriteLineAsync(line.AsMemory(), CancellationToken.None).ConfigureAwait(false);
        await _process.StandardInput.FlushAsync(CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Stops a given turn waiting for its reply, counting the reply owed to nobody unless it has come.</summary>
    /// <param name="reply">The turn's reply.</param>
    /// <returns><see langword="true"/> when the reply came, or the output ended, before the turn stopped waiting.</returns>
    /// <remarks>
    /// One act under <c>_ownLock</c>, as the pump pairs a result with the waiting turn: a result read as the wait runs out
    /// is either this turn's or owed to nobody, never both and never neither.
    /// </remarks>
    private bool StopWaiting(TaskCompletionSource<RunnerEvent?> reply)
    {
        lock (_ownLock)
        {
            if (ReferenceEquals(_reply, reply))
            {
                _reply = null;
            }

            if (reply.Task.IsCompleted)
            {
                return true;
            }

            _owed++;

            return false;
        }
    }

    /// <summary>Waits until no turn is in progress, then tells the agent to quit, whatever that turn showed.</summary>
    /// <param name="grace">How long to allow it to exit once told, before killing it.</param>
    /// <param name="cancellationToken">Cancels the wait for the turn, which leaves the agent running.</param>
    /// <param name="letFinish">
    /// Asked about once a second while the agent works on past the time its turn was given: whether to go on waiting. Left out,
    /// such a turn is not waited for.
    /// </param>
    /// <returns><see langword="true"/> if it exited on its own.</returns>
    public Task<bool> ShutdownWhenIdleAsync(
        TimeSpan grace, CancellationToken cancellationToken = default, Func<bool>? letFinish = null) =>
        ShutdownWhenIdleAsync(grace, static () => true, cancellationToken, letFinish);

    /// <summary>
    /// Waits until no turn is in progress, then tells the agent to quit while still holding the turn, so none can begin
    /// between the two (SPEC.md §11.1: a person's stop or restart, and the node's own retry of a runner).
    /// </summary>
    /// <param name="grace">How long to allow it to exit once told, before killing it.</param>
    /// <param name="stillWanted">
    /// Asked once the turn is over and while it is held; false leaves the agent running. It must not wait for anything that
    /// waits for a turn.
    /// </param>
    /// <param name="cancellationToken">Cancels the wait for the turn, which leaves the agent running.</param>
    /// <param name="letFinish">
    /// Asked about once a second while the agent works on past the time its turn was given: whether to go on waiting. Left out,
    /// such a turn is not waited for.
    /// </param>
    /// <returns><see langword="true"/> if it exited on its own; false if it was killed or left running.</returns>
    /// <remarks>
    /// <para>
    /// <b>The opposite choice to <see cref="ShutdownAsync"/>, and for the opposite reason.</b> That method refuses to
    /// wait on a turn, because stopping a fleet must not be held up by one wedged agent. A person's stop or restart is not
    /// a fleet stopping: it is one agent, and doing it mid-turn would discard the work in flight. So this waits for the turn.
    /// </para>
    /// <para>
    /// <b>A turn past its time lets go of the agent while the agent works on</b>, so the lock does not say that it is over. A
    /// stop that lets the agent finish goes on waiting then (SPEC.md §11.1), and so does the replacement of one whose repository
    /// was moved. Whoever would not wait cancels this and ends the process with <see cref="ShutdownAsync"/>.
    /// </para>
    /// <para>
    /// <b>The turn is held across the stop.</b> Waiting for the lock and then releasing it before stopping would leave a
    /// window in which a queued turn starts and is then killed. A turn queued behind this finds the process gone and
    /// reports it, as any turn given to a departed resident does; the broker asks for a start once the process has gone, if
    /// the mail the turn was for is still uncollected (SPEC.md §11.1).
    /// </para>
    /// </remarks>
    public async Task<bool> ShutdownWhenIdleAsync(
        TimeSpan grace, Func<bool> stillWanted, CancellationToken cancellationToken = default, Func<bool>? letFinish = null)
    {
        ArgumentNullException.ThrowIfNull(stillWanted);

        await _turnLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            // A dead one is not waited for, though something it started may hold its output open.
            while (letFinish?.Invoke() == true && IsAlive && IsRunnerInATurn(out var changed))
            {
                _ = await Task.WhenAny(changed, Task.Delay(TimeSpan.FromSeconds(1), cancellationToken)).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }

            return stillWanted() && await ShutdownAsync(grace, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            lock (_ownLock)
            {
                // An init read meanwhile was no given turn's: the next one must not take that turn's result for its reply (Pair).
                _initWhileHeld = false;
                _turnLock.Release();
            }
        }
    }

    // Whether the runner is in a turn, by what it was given and what it has said since its last result: a prompt, or word that
    // it began a turn (its first init announces the runner, not a turn). Never by which turn here waits for it, or stopped
    // waiting: a turn gives up in several ways, and a prompt folded into the agent's own turn never gets a result of its own
    // (Pair). Read under _ownLock.
    private bool RunnerInATurn =>
        !_outputEnded && (_results == _resultsAtLastPrompt || (_answeredOnce && _begunSinceResult));

    // The same, and what completes when it gives a result or ends.
    private bool IsRunnerInATurn(out Task changed)
    {
        lock (_ownLock)
        {
            changed = _owedChanged.Task;

            return RunnerInATurn;
        }
    }

    /// <summary>Stops the agent and releases the process.</summary>
    /// <returns>A task that completes when it has stopped.</returns>
    public async ValueTask DisposeAsync()
    {
        await ShutdownAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);

        // Awaited rather than abandoned, so the pipes are drained and the reader tasks are not
        // left running against a disposed process.
        await Task.WhenAll(Quietly(_outputPump), Quietly(_errorPump)).ConfigureAwait(false);

        // A turn of its own ended with the output, which completed it; it releases the agent before the lock goes. Its last
        // report is made before the queue closes.
        await Quietly(Volatile.Read(ref _ownTurnTask)).ConfigureAwait(false);

        // So is that its process ended, if nobody asked it to. Bounded, for a process the system would not let this end.
        _ = _watched.TrySetResult();
        await Quietly(_endPump.WaitAsync(LastWords * 2)).ConfigureAwait(false);
        _ = _notices.Writer.TryComplete();
        await Quietly(_noticePump).ConfigureAwait(false);

        _turnLock.Dispose();
        _process.Dispose();
    }

    /// <summary>Reads standard output for the process's whole life, publishing each event.</summary>
    /// <returns>A task that completes at end of stream.</returns>
    private async Task PumpOutputAsync()
    {
        try
        {
            while (await _process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                // Any line at all says the runner is not idle, whether or not it is a protocol event.
                _ = Interlocked.Increment(ref _lines);

                if (line.Length == 0 || line[0] != '{')
                {
                    continue;
                }

                // A runner is free to write things that are not protocol events. Skipping is right:
                // refusing would let one stray line end an otherwise healthy agent.
                if (RunnerEvent.Read(line, _kind) is { } evt)
                {
                    Take(_kind == RunnerKind.Antigravity ? _turnsOfAgy.OfItsTurn(evt) : evt);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }
        finally
        {
            // A given turn waiting for its reply, a drain waiting for a reply owed, and a turn the agent began on its own
            // all end with the process.
            lock (_ownLock)
            {
                _outputEnded = true;
                _ = _reply?.TrySetResult(null);
                _reply = null;
                OwedChanged();
                _ = _ownTurn?.TrySetResult(null);
            }
        }
    }

    /// <summary>Wakes whoever waits on the replies owed to nobody. Called under <c>_ownLock</c>.</summary>
    private void OwedChanged()
    {
        var changed = _owedChanged;
        _owedChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = changed.TrySetResult();
    }

    /// <summary>Takes one event as it arrives: notes what it says the agent is doing, and pairs a result with its turn.</summary>
    /// <param name="evt">The event.</param>
    /// <remarks>
    /// <para>
    /// <b>Read as it arrives, turn or no turn</b> (SPEC.md §11.6). An agent that starts sub-agents or commands in the
    /// background ends its turn with its reply while they run; when they finish, the runner begins a turn of its own,
    /// with nobody's prompt, and ends it with a result whose <c>origin</c> says why: <c>task-notification</c> for finished
    /// work, <c>peer</c> for a sub-agent handing back its report, and whatever kind a later runner adds. Read only inside
    /// given turns, that result waited for the next one, which took it as its own reply at once: the agent read as idle
    /// while it worked on the person's message, and every turn after was one reply behind.
    /// </para>
    /// <para>
    /// <b>A turn of its own begins at its <c>init</c>, held like a given turn</b>, so one given meanwhile queues behind it
    /// and its prompt is not written while the runner works. Only once the agent has answered something, so a runner
    /// announcing itself at launch is not a turn; and only when no given turn holds the agent, whose own <c>init</c> this
    /// would be.
    /// </para>
    /// </remarks>
    private void Take(RunnerEvent evt)
    {
        Observe(evt);

        if (evt is { Type: "system", Subtype: "background_tasks_changed", Tasks: { } tasks })
        {
            var now = new BackgroundSnapshot(tasks, evt.Listed ?? []);

            // Told when the count or what names the tasks changes, and not when the runner says the same again.
            if (now != _background)
            {
                lock (_ownLock)
                {
                    now = now with { Sequence = BackgroundSnapshot.NextSequence() };

                    if (now.Count == 0)
                    {
                        Volatile.Write(ref _backgroundEnded, _clock.GetTimestamp());
                    }

                    _taskEndedSinceResult |= _background.Listed.Select(task => task.Id).Except(now.Listed.Select(task => task.Id)).Any();
                    _background = now;
                    Notify(w => w.BackgroundChanged(now));
                }

                if (now.Count == 0)
                {
                    _ = SayIdleUnlessTakenUpAsync(now.Sequence);
                }
            }

            return;
        }

        // The runner says a limit's standing when it changes, not every turn, so it is kept from one turn to the next, until
        // the runner says otherwise or a model answers.
        if (evt is { Type: "rate_limit_event", Limit: { } limit })
        {
            _limitResets = limit.Rejected ? limit.Resets : null;

            return;
        }

        // A sub-agent's line is not this turn's: the agent may well finish without it.
        if (evt is { Type: "assistant", OfSubAgent: false })
        {
            _runnerError = evt.Error;

            // A model answering is the limit lifted, whether or not the runner said so: a later limit with no word of when it
            // resets must not be held to an earlier one's reset, which may be weeks off.
            if (evt.Error is null)
            {
                _limitResets = null;
            }

            // A model's own line is the proof that the runner works, and it comes long before the turn's end. Told once, and
            // again only after a problem. A line carrying any error is not one, whatever the error.
            if (evt.Error is null && _standing is null or { Problem: not null })
            {
                Stand(null);
            }

            return;
        }

        if (evt is { Type: "system", Subtype: "init" })
        {
            _runnerError = null;

            lock (_ownLock)
            {
                _begunSinceResult = true;
            }

            if (_answeredOnce)
            {
                BeginOwnTurn();
            }
        }

        if (evt.Type == "result")
        {
            // Every time, not only the first: each failed turn may carry a later reset.
            if (evt.IsError && Stopped(evt.Result) is { } problem)
            {
                Stand(problem);
            }

            _runnerError = null;

            Pair(evt);
            _answeredOnce = true;

            lock (_ownLock)
            {
                SayTurnOver();
            }
        }
    }

    /// <summary>Says that the results of the tasks that ended are read, or that no turn is to read them. Called under <c>_ownLock</c>.</summary>
    private void SayTurnOver()
    {
        if (!_taskEndedSinceResult)
        {
            return;
        }

        _taskEndedSinceResult = false;

        var over = _background with { Sequence = BackgroundSnapshot.NextSequence(), TurnOver = true };

        Notify(w => w.BackgroundChanged(over));
    }

    /// <summary>Says that the agent is idle once its last task has ended and it began no turn to take it up.</summary>
    /// <param name="ended">The number of the snapshot in which nothing ran any more.</param>
    /// <returns>A task that completes when it has looked.</returns>
    /// <remarks>
    /// A node reports only what changes, and a turn that never begins changes nothing: without this, a conversation whose helper ended
    /// would read as worked on for as long as the agent rests (SPEC.md §11.6). A turn that runs then says it as it ends.
    /// </remarks>
    private async Task SayIdleUnlessTakenUpAsync(long ended)
    {
        await Task.Delay(TakesItUpWithin, _clock).ConfigureAwait(false);

        lock (_ownLock)
        {
            if (_background.Sequence == ended && !RunnerInATurn)
            {
                SayTurnOver();
            }
        }
    }

    private void Stand(RunnerProblem? problem)
    {
        var standing = new RunnerStanding(problem, BackgroundSnapshot.NextSequence());

        _standing = standing;
        Notify(w => w.RunnerStood?.Invoke(standing) ?? Task.CompletedTask);
    }

    /// <summary>Why the runner could not take the turn that just failed, or null when it is an ordinary failed turn.</summary>
    /// <param name="words">The turn's result text, which is the runner's own when its error was the last thing said.</param>
    /// <returns>The problem, or null.</returns>
    /// <remarks>
    /// <para>
    /// <b>Decided by the <c>error</c> member the runner puts on its own line, never by any text</b> (SPEC.md §11.6). A model
    /// writes the content of a line and cannot write its members, so nothing an agent or a peer says can raise one. An error
    /// this does not know, including one a later runner adds, is an ordinary failed turn.
    /// </para>
    /// <para>
    /// The runner's vocabulary, so it is here beside the rest of what reads its output: a second runner's errors are named
    /// where its own lines are read.
    /// </para>
    /// </remarks>
    private RunnerProblem? Stopped(string? words)
    {
        RunnerProblemKind? kind = _runnerError switch
        {
            "authentication_failed" => RunnerProblemKind.SignedOut,
            "billing_error" => RunnerProblemKind.OutOfCredit,
            "rate_limit" => RunnerProblemKind.UsageLimit,
            _ => null,
        };

        if (kind is not { } known)
        {
            return null;
        }

        var now = _clock.GetUtcNow();

        // A reset already past is an earlier limit's, and says nothing about this one.
        return RunnerProblem.Create(known, words, _limitResets is { } at && at > now ? at : null, now);
    }

    /// <summary>Gives a result to the turn it ends, or discards it when no turn waits for it.</summary>
    /// <param name="result">The result.</param>
    /// <remarks>
    /// <para>
    /// <b>Paired by where the turns stand, never by counting.</b> A result with an origin of any kind ends a turn the
    /// runner began itself, and one without ends a prompt's turn. But the runner folds a prompt that arrives while it is
    /// starting or running a turn of its own into that turn, and answers both with the one tagged result: a prompt written
    /// as a turn of its own began, which the node could not count while the given turn held the agent, was never answered,
    /// and the given turn waited out its time, after which every later turn waited the same for that reply and said
    /// nothing. So while a given turn waits, a tagged result answers it too when an init was read while it held the agent,
    /// which is the turn the prompt was folded into; a tagged result whose turn began before then is the agent's own.
    /// </para>
    /// <para>
    /// <b>A result no turn waits for is discarded</b>, paying a reply owed to nobody when it is a prompt's. Queued for the
    /// next given turn, it was read as that turn's reply at once, and every reply after went to the turn after its own.
    /// </para>
    /// </remarks>
    private void Pair(RunnerEvent result)
    {
        var own = result.OriginKind is not null;

        lock (_ownLock)
        {
            _results++;
            _begunSinceResult = false;

            // Whoever waits for the agent to finish a turn that ran out of time is woken by every result (TurnSettledAsync).
            OwedChanged();

            if (_reply is { } reply && (!own || _initWhileHeld))
            {
                // The waiting given turn's reply, or the turn of the agent's own its prompt was folded into. Read here
                // before the turn itself reads it and lets go.
                _reply = null;
                _givenAnswered = true;
                _ = reply.TrySetResult(result);

                return;
            }

            // A turn of the agent's own ends at its result; with no given turn waiting, an untagged one is the turn of a
            // prompt nobody waits for any more, which began when the agent was free and was taken for one of its own.
            _ = _ownTurn?.TrySetResult(result);

            if (!own && _owed > 0)
            {
                _owed--;
                OwedChanged();
            }
        }
    }

    /// <summary>Starts accounting for a turn the agent began on its own, unless a given turn holds the agent.</summary>
    /// <remarks>
    /// <b>An own turn that starts as the last one ends queues behind it.</b> The result completes the turn on the pump, and
    /// the turn lets go of the agent a moment later on another thread, so an <c>init</c> read in between found the agent held
    /// and was dropped: that turn was never reported, and the agent read as idle while it worked. A turn is told apart from
    /// a given one's own <c>init</c> by the held turn already being over, and the new one waits for it.
    /// </remarks>
    private void BeginOwnTurn()
    {
        TaskCompletionSource<RunnerEvent?> ending;
        TaskCompletionSource? handOver = null;

        // Taking the lock, reading who holds it and queuing behind that holder are one act under _ownLock, as letting go or
        // handing over is in RunOwnTurnAsync: in any gap between them an init finds the agent held by nobody and is dropped.
        lock (_ownLock)
        {
            if (_stopping)
            {
                return;
            }

            var holds = _turnLock.Wait(0);

            if (!holds)
            {
                // Held by a turn that is over and about to let go, and by nothing else: a turn of the agent's own whose
                // result has come, or a given turn whose reply has been read. A given turn's own init, or a turn still
                // running, is dropped as before, and noted: it may be a turn of the agent's own that the given turn's
                // prompt is folded into, whose one tagged result then answers that turn too (Pair).
                if (!_givenAnswered && (!_ownHolds || _ownTurn is not { Task.IsCompleted: true }))
                {
                    _initWhileHeld = true;

                    return;
                }

                // A second init while the own turn queued behind a given turn still waits for its result is dropped: it would
                // replace that turn's ending, which could then end only by running out of patience, with the agent held for
                // each in turn. Once that turn has its result, the next init is a turn of its own and queues behind it, as
                // between two own turns; dropped, it was never told, whenever the given turn was slow to let go.
                if (_givenAnswered && _ownQueue.Count > 0 && _ownTurn is not { Task.IsCompleted: true })
                {
                    return;
                }

                handOver = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _ownQueue.Enqueue(handOver);
            }

            ending = new TaskCompletionSource<RunnerEvent?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ownTurn = ending;
            _ownHolds |= holds;
        }

        Volatile.Write(ref _ownTurnTask, RunOwnTurnAsync(ending, _clock.GetTimestamp(), _clock.GetUtcNow(), handOver?.Task));
    }

    /// <summary>Holds the agent for a turn of its own until its result, its process's end, or the patience runs out.</summary>
    /// <param name="ending">Completed by the pump with the turn's result, or null when the process ended.</param>
    /// <param name="started">When it began, on the clock turns are measured against.</param>
    /// <param name="began">When it began, as a time to report.</param>
    /// <param name="handedOver">Completed when the turn before it passes it the agent, or <see langword="null"/> when it already
    /// holds the agent.</param>
    /// <returns>A task that completes when the agent is released.</returns>
    private async Task RunOwnTurnAsync(
        TaskCompletionSource<RunnerEvent?> ending, long started, DateTimeOffset began, Task? handedOver)
    {
        if (handedOver is not null)
        {
            await handedOver.ConfigureAwait(false);
        }

        try
        {
            // What its end is counted from, should it run past the patience (TurnSettledAsync).
            var seen = ResultsGiven;

            Notify(w => w.TurnBegan(began));

            TurnOutcome outcome;

            try
            {
                outcome = await ending.Task.WaitAsync(OwnTurnPatience).ConfigureAwait(false) is { } result
                    ? Completed(result, started)
                    : Died(started);
            }
            catch (TimeoutException)
            {
                outcome = new TurnOutcome(
                    Completed: false, IsError: false, StopReason: null,
                    _clock.GetElapsedTime(started), CostUsd: 0, ModelTurns: 0,
                    PermissionDenials: 0, TimedOut: true, ProcessDied: false);

                // The agent is let go so a given turn is not held up behind it, but it is still at work: its end is said once
                // its result comes or its process ends, never at the patience (TurnSettledAsync's remarks).
                // Not on this turn's own ending, which nothing completes once the agent is let go and another turn holds it: on
                // the next result the agent gives, whichever turn it ends, or its process's end.
                _ = EndWhenSettledAsync(seen, started, began, outcome);

                return;
            }

            Notify(w => w.TurnEnded(began, outcome));
        }
        finally
        {
            lock (_ownLock)
            {
                _initWhileHeld = false;

                if (_ownQueue.Count > 0)
                {
                    // The next own turn already has its result: it is handed the agent as it stands, still held.
                    _ = _ownQueue.Dequeue().TrySetResult();
                }
                else
                {
                    _ownHolds = false;

                    if (ReferenceEquals(_ownTurn, ending))
                    {
                        _ownTurn = null;
                    }

                    try
                    {
                        _turnLock.Release();
                    }
                    catch (ObjectDisposedException)
                    {
                        // Disposed while it was held: the agent is gone, and nothing waits on it.
                    }
                }
            }
        }
    }

    /// <summary>Says a turn of the agent's own that ran past the patience has ended, once the agent has finished.</summary>
    /// <param name="seen">The results it had given when the turn began.</param>
    /// <param name="started">When it began, on the clock turns are measured against.</param>
    /// <param name="began">When the turn began, which pairs the end with its start.</param>
    /// <param name="outcome">How it is reported: timed out, with how long it really ran and not how long it was waited for.</param>
    /// <returns>A task that completes when the end has been queued.</returns>
    private async Task EndWhenSettledAsync(long seen, long started, DateTimeOffset began, TurnOutcome outcome)
    {
        await TurnSettledAsync(seen).ConfigureAwait(false);

        var ran = outcome with { Elapsed = _clock.GetElapsedTime(started) };

        Notify(w => w.TurnEnded(began, ran));
    }

    /// <summary>Queues one call to whoever watches, so calls are made in order and never on the pump.</summary>
    /// <param name="call">The call.</param>
    private void Notify(Func<OwnWork, Task> call) => _ = _notices.Writer.TryWrite(call);

    /// <summary>Makes the queued calls, one at a time, dropping any that fail.</summary>
    /// <returns>A task that completes when the queue is closed and empty.</returns>
    private async Task PumpNoticesAsync()
    {
        await foreach (var call in _notices.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            if (_watch is not { } watch)
            {
                continue;
            }

#pragma warning disable CA1031 // A report must never stall or end the agent, whatever went wrong making it.
            try
            {
                await call(watch).ConfigureAwait(false);
            }
            catch (Exception)
            {
            }
#pragma warning restore CA1031
        }
    }

    /// <summary>Reads standard error, keeping only its end.</summary>
    /// <returns>A task that completes at end of stream.</returns>
    /// <remarks>Read in pieces and not in lines, so a line that never ends is not held whole.</remarks>
    private async Task PumpErrorAsync()
    {
        var piece = new char[1024];

        try
        {
            while (await _process.StandardError.ReadAsync(piece.AsMemory()).ConfigureAwait(false) is > 0 and var read)
            {
                _errors.Take(piece.AsSpan(0, read));
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }

        _errors.End();
    }

    /// <summary>Tells whoever watches that the process ended, when nobody here had asked it to.</summary>
    /// <returns>A task that completes once it is told, or there is nothing to tell.</returns>
    /// <remarks>
    /// An agent whose runner cannot run ends within a second of its start, and every turn given to it after that ends as
    /// one whose process died. What it wrote to standard error is the only word of why.
    /// </remarks>
    private async Task TellOfTheEndAsync()
    {
        await _process.WaitForExitAsync().ConfigureAwait(false);

        if (_toldToGo)
        {
            return;
        }

        _ = await Task.WhenAny(_errorPump, Task.Delay(LastWords)).ConfigureAwait(false);

        var ending = new ProcessEnding(_process.ExitCode, _errors.Lines());

        // Told to nobody, it would be dropped: a process can end before anybody has begun to watch it.
        await _watched.Task.ConfigureAwait(false);
        Notify(w => w.ProcessEnded?.Invoke(ending) ?? Task.CompletedTask);
    }

    /// <summary>How draining the results owed to nobody ended.</summary>
    private enum Drained
    {
        /// <summary>None is owed: the agent's next reply is the next turn's.</summary>
        InStep,

        /// <summary>One is still owed when the turn's own time ran out: the agent is still working on it.</summary>
        StillOwed,

        /// <summary>The agent's output ended: it is gone.</summary>
        Died,
    }

    /// <summary>Waits for the replies owed to turns that already gave up waiting, which the pump discards as they come.</summary>
    /// <param name="timeout">How long the turn waiting on them may take.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>Whether the stream is back in step, still owed a reply, or ended.</returns>
    /// <remarks>
    /// <para>
    /// <b>Never given up while the agent works.</b> The count is what keeps every later turn from reading the reply
    /// before its own; set to zero while a reply was still coming, every turn after stayed one reply behind for good
    /// (lens 1 run 102), and quiet is no sign it is not coming: a runner says nothing while one long command runs.
    /// </para>
    /// <para>
    /// <b>Given up when it will never come.</b> A prompt folded into a turn the runner began itself is answered by that
    /// turn's tagged result and never on its own, so a count kept for it waited for ever, and every later turn waited its
    /// whole time and said nothing. When the runner has ended a turn since the last prompt was written and has said
    /// nothing at all for the whole of this wait, it has taken every prompt it was given and is idle: what is owed is
    /// forgotten, and the turn goes on. A runner that worked through the wait, or has not ended a turn since, is still
    /// owed, as before.
    /// </para>
    /// </remarks>
    private async Task<Drained> DiscardAbandonedResultsAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);

        var heard = Interlocked.Read(ref _lines);

        while (true)
        {
            Task changed;

            lock (_ownLock)
            {
                if (_owed == 0)
                {
                    return Drained.InStep;
                }

                if (_outputEnded)
                {
                    return Drained.Died;
                }

                changed = _owedChanged.Task;
            }

            try
            {
                await changed.WaitAsync(deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                lock (_ownLock)
                {
                    if (_owed == 0)
                    {
                        return Drained.InStep;
                    }

                    if (_outputEnded)
                    {
                        return Drained.Died;
                    }

                    if (Interlocked.Read(ref _lines) == heard && _results > _resultsAtLastPrompt)
                    {
                        _owed = 0;

                        return Drained.InStep;
                    }
                }

                return Drained.StillOwed;
            }
        }
    }

    /// <summary>Notes anything from an event that is worth keeping.</summary>
    /// <param name="evt">The event.</param>
    private void Observe(RunnerEvent evt)
    {
        // Matched on the subtype rather than the type. A runner emits several kinds of `system`
        // event -- hook notifications among them -- and only `init` carries the session.
        if (evt is { Type: "system", Subtype: "init", SessionId: { Length: > 0 } id })
        {
            _sessionId = id;
        }
    }

    /// <summary>Builds the outcome from a result event.</summary>
    /// <param name="evt">The result.</param>
    /// <param name="started">When the turn began.</param>
    /// <returns>What the turn cost.</returns>
    private TurnOutcome Completed(RunnerEvent evt, long started) =>
        new(Completed: true,
            evt.IsError,
            StopReason: evt.StopReason ?? evt.Subtype,
            _clock.GetElapsedTime(started),
            evt.CostUsd,
            evt.ModelTurns,
            evt.PermissionDenials,
            TimedOut: false,
            ProcessDied: false,
            evt.Result)
        {
            RefusedKinds = RefusedTools.Kinds(evt.Refused ?? []),
        };

    private TurnOutcome Died(long started) =>
        new(Completed: false, IsError: true,
            StopReason: _stopping ? "shutting down" : "process died",
            _clock.GetElapsedTime(started), CostUsd: 0, ModelTurns: 0,
            PermissionDenials: 0, TimedOut: false, ProcessDied: true);

    /// <summary>What a turn uses from one line of a runner's output, read out in full when the line arrives.</summary>
    /// <remarks>
    /// <para>
    /// <b>Not read through <c>StrictJson</c>.</b> That refusal exists for files: so two readers of one file cannot
    /// disagree on a member named twice, and so a lazily built node cannot throw when somebody first indexes it, after
    /// the parse and outside its catch. Here the pump is a line's only reader and takes every field it will ever use at
    /// the parse, under one catch, so neither can happen. Refusing costs a reply: a result line skipped leaves its turn
    /// to time out, its reply is counted owed to nobody and never comes, and every later turn waits on it (lens 1 run
    /// 132). So a member named twice reads as its last copy, a member whose name is not valid text is passed over, a field
    /// that cannot be decoded reads as absent, and only a line that is not JSON at all is skipped.
    /// </para>
    /// <para>
    /// Nothing else is kept, so nothing in the line is decoded later: a lone surrogate escape in a nested object, which
    /// the runtime throws <see cref="InvalidOperationException"/> for when it decodes the name, faulted the pump, and
    /// every turn after read as a dead process while the process lived.
    /// </para>
    /// </remarks>
    /// <param name="Type">The event's type, <c>result</c> for a turn's end.</param>
    /// <param name="Subtype">The event's subtype.</param>
    /// <param name="SessionId">The session an <c>init</c> event names.</param>
    /// <param name="IsError">Whether the turn ended in error.</param>
    /// <param name="StopReason">Why the turn stopped.</param>
    /// <param name="CostUsd">What the turn cost.</param>
    /// <param name="ModelTurns">How many model turns it took.</param>
    /// <param name="PermissionDenials">How many tool calls were refused permission.</param>
    /// <param name="Result">The reply.</param>
    /// <param name="Tasks">
    /// How many background tasks a <c>background_tasks_changed</c> event lists, or null when the line has no list.
    /// </param>
    /// <param name="OriginKind">
    /// What started the turn a result ends, when the runner says: <c>task-notification</c> for a turn the agent began on
    /// its own because background work it started finished, <c>peer</c> for one a sub-agent began by handing back its
    /// report, or any other kind: a result with one ends a turn the runner began itself.
    /// </param>
    /// <param name="Listed">
    /// Each task that list names, by the runner's id, kind and label (feature 043), at most
    /// <see cref="BackgroundTaskText.MostTasks"/>; null when the line has no list.
    /// </param>
    /// <param name="Error">The runner's own error on an <c>assistant</c> line, or null on a line a model wrote.</param>
    /// <param name="OfSubAgent">Whether the line is a sub-agent's, which names the tool call that started it.</param>
    /// <param name="Limit">The usage limit's standing a <c>rate_limit_event</c> line gives, or null.</param>
    /// <param name="RefusedStep">The number of an Antigravity step that ended because a tool was refused permission, or null.</param>
    /// <param name="Refused">
    /// What was refused, by name alone (<see cref="RefusedTools"/>): one for each of a result's refusals, or the one tool of a
    /// <paramref name="RefusedStep"/>; null for one with no plain name.
    /// </param>
    internal sealed record RunnerEvent(
        string? Type, string? Subtype, string? SessionId, bool IsError, string? StopReason, double CostUsd,
        int ModelTurns, int PermissionDenials, string? Result, int? Tasks = null, string? OriginKind = null,
        IReadOnlyList<BackgroundTask>? Listed = null, string? Error = null, bool OfSubAgent = false,
        LimitStanding? Limit = null, int? RefusedStep = null, IReadOnlyList<string?>? Refused = null)
    {
        /// <summary>Reads one line.</summary>
        /// <param name="line">The line.</param>
        /// <param name="kind">Which runner's stream protocol the line speaks.</param>
        /// <returns>The event, or null when the line is not a JSON object.</returns>
        /// <remarks>
        /// <para>
        /// <b>Read forward, once, taking only the top-level members a turn uses and passing over everything else.</b>
        /// A document built of the line lost a result whose refused tool call carried an input nested past its default
        /// depth of 64, which the model writes: the turn timed out, its reply was owed and never came, and the refusal
        /// went unflagged (lens 2 run 139). Raising that depth to the line's length kept every line but made the build's
        /// CPU time grow with the square of the depth, on this agent's pump: 200,000 deep took fifteen seconds and a
        /// line of a megabyte nearly two minutes (lens 1 run 135). A forward reader passing over a value costs time in
        /// proportion to its length whatever its depth, so no depth is refused and none is slow.
        /// </para>
        /// <para>
        /// A member named twice reads as its last copy, a member whose name is not valid text is passed over (each name
        /// is decoded on its own, so one cannot spoil another: lens 1 run 133), and a field that cannot be decoded reads
        /// as absent. Passing over a value still checks it is JSON, as does the read past the end, so a line that is not
        /// JSON at all is skipped as before.
        /// </para>
        /// </remarks>
        internal static RunnerEvent? Read(string line, RunnerKind kind = RunnerKind.Claude) =>
            kind == RunnerKind.Antigravity ? ReadAntigravity(line) : ReadClaude(line);

        private static RunnerEvent? ReadClaude(string line)
        {
            try
            {
                // A line cannot nest deeper than it is long, so no bound short of every line's length is needed.
                var reader = new Utf8JsonReader(
                    Encoding.UTF8.GetBytes(line), new JsonReaderOptions { MaxDepth = int.MaxValue });

                if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                {
                    return null;
                }

                string? type = null, subtype = null, sessionId = null, stopReason = null, result = null, origin = null;
                string? error = null;
                bool isError = false, ofSubAgent = false;
                LimitStanding? limit = null;
                double cost = 0, turns = 0;
                IReadOnlyList<string?> denials = [];
                int? tasks = null;
                List<BackgroundTask>? listed = null;

                while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                {
                    var name = Name(ref reader);

                    reader.Read();

                    switch (name)
                    {
                        case "type": type = String(ref reader); break;
                        case "subtype": subtype = String(ref reader); break;
                        case "session_id": sessionId = String(ref reader); break;
                        case "is_error": isError = reader.TokenType == JsonTokenType.True; break;
                        case "stop_reason": stopReason = String(ref reader); break;
                        case "total_cost_usd": cost = Number(ref reader); break;
                        case "num_turns": turns = Number(ref reader); break;
                        case "permission_denials": denials = Refusals(ref reader, "tool_name"); break;
                        case "result": result = String(ref reader); break;
                        case "tasks" when reader.TokenType == JsonTokenType.StartArray:
                            listed = [];
                            tasks = List(ref reader, listed);
                            break;
                        case "origin": origin = Kind(ref reader); break;
                        case "error":
                            // One that is not a string this can read is still an error, so the line is not a model's.
                            error = reader.TokenType == JsonTokenType.Null ? null : String(ref reader) ?? string.Empty;
                            break;
                        case "parent_tool_use_id": ofSubAgent = reader.TokenType == JsonTokenType.String; break;
                        case "rate_limit_info": limit = Standing(ref reader); break;
                    }

                    // Past whatever value is left; nothing for a value already read to its end.
                    reader.Skip();
                }

                // Nothing but whitespace may follow the object.
                if (reader.Read())
                {
                    return null;
                }

                return new RunnerEvent(
                    type, subtype, sessionId, isError, stopReason, cost, (int)turns, denials.Count, result, tasks, origin, listed,
                    error, ofSubAgent, limit, Refused: denials);
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
            {
                return null;
            }
        }

        private static RunnerEvent? ReadAntigravity(string line)
        {
            try
            {
                var reader = new Utf8JsonReader(
                    Encoding.UTF8.GetBytes(line), new JsonReaderOptions { MaxDepth = int.MaxValue });

                if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                {
                    return null;
                }

                string? eventName = null, sessionId = null;
                var result = default(AntigravityResult);
                (int Number, string? Tool)? refusedStep = null;

                while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                {
                    var name = Name(ref reader);

                    reader.Read();

                    switch (name)
                    {
                        case "event": eventName = String(ref reader); break;
                        case "conversation_id": sessionId = String(ref reader); break;
                        case "result" when reader.TokenType == JsonTokenType.StartObject:
                            result = ReadAntigravityResult(ref reader);
                            break;
                        case "step_update" when reader.TokenType == JsonTokenType.StartObject:
                            refusedStep = ReadRefusedStep(ref reader);
                            break;
                    }

                    // Past whatever value is left; nothing for a value already read to its end.
                    reader.Skip();
                }

                // Nothing but whitespace may follow the object.
                if (reader.Read())
                {
                    return null;
                }

                // Mapped onto the events Take reads, so the node is one machine whatever runner it holds. It gives no cost and no
                // origin, so every result ends a turn the node gave and none is taken for one the runner began itself. A
                // result's numbers are the session's so far, which AntigravityTurns makes the turn's own.
                return eventName switch
                {
                    "init" => new RunnerEvent(
                        "system", "init", sessionId, IsError: false, StopReason: null,
                        CostUsd: 0, ModelTurns: 0, PermissionDenials: 0, Result: null),
                    "result" => new RunnerEvent(
                        "result",
                        result.Status,
                        result.SessionId ?? sessionId,
                        IsError: result.Error is not null
                            || !string.Equals(result.Status, AntigravitySuccess, StringComparison.Ordinal),
                        StopReason: result.FinishedReason ?? result.Status,
                        CostUsd: 0,
                        ModelTurns: result.Turns,
                        PermissionDenials: result.Denied?.Count ?? 0,
                        Result: result.Response ?? result.Error,
                        Refused: result.Denied),
                    _ => new RunnerEvent(
                        eventName, null, sessionId, IsError: false, StopReason: null,
                        CostUsd: 0, ModelTurns: 0, PermissionDenials: 0, Result: null,
                        RefusedStep: refusedStep?.Number, Refused: refusedStep is { } step ? [step.Tool] : null),
                };
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
            {
                return null;
            }
        }

        /// <summary>How the message begins of a step Antigravity ended because no rule allowed its tool, as 1.6.4 writes it.</summary>
        private const string AntigravityRefused = "permission check failed for ";

        // The step's number and its tool's name when it ended in that error, whatever else it holds; left on the object's end.
        private static (int Number, string? Tool)? ReadRefusedStep(ref Utf8JsonReader reader)
        {
            var number = 0;
            string? state = null, message = null, tool = null;

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = Name(ref reader);

                reader.Read();

                switch (name)
                {
                    case "step_index": number = (int)Number(ref reader); break;
                    case "state": state = String(ref reader); break;
                    case "tool_name": tool = RefusedTools.Plain(String(ref reader)); break;
                    case "tool_info": message = Member(ref reader, "error", "message"); break;
                }

                reader.Skip();
            }

            return state == "ERROR" && message?.StartsWith(AntigravityRefused, StringComparison.Ordinal) == true ? (number, tool) : null;
        }

        // The string an object holds at one member of another, or null; every other member is passed over, and it is left on the
        // object's end.
        private static string? Member(ref Utf8JsonReader reader, string outer, string inner)
        {
            string? found = null;

            if (reader.TokenType != JsonTokenType.StartObject)
            {
                return null;
            }

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = Name(ref reader);

                reader.Read();

                if (name == outer && reader.TokenType == JsonTokenType.StartObject)
                {
                    while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                    {
                        var member = Name(ref reader);

                        reader.Read();

                        if (member == inner)
                        {
                            found = String(ref reader);
                        }

                        reader.Skip();
                    }
                }

                reader.Skip();
            }

            return found;
        }

        /// <summary>The status Antigravity gives a turn that succeeded; any other ends it in error.</summary>
        private const string AntigravitySuccess = "SUCCESS";

        /// <summary>What an Antigravity <c>result</c> object says, as far as a turn's end uses it.</summary>
        /// <param name="SessionId">Its <c>conversation_id</c>.</param>
        /// <param name="Status">Its <c>status</c>: <c>SUCCESS</c>, <c>ERROR</c>, <c>CANCELED</c> and others.</param>
        /// <param name="FinishedReason">Its <c>finished_reason</c>, which the runner leaves out of a turn that ended normally.</param>
        /// <param name="Response">Its <c>response</c>, the reply to this turn alone.</param>
        /// <param name="Error">Its <c>error</c>, present only on a failure; a value that is not a string reads as empty.</param>
        /// <param name="Turns">Its <c>num_turns</c>, which the runner adds up across a session's turns.</param>
        /// <param name="Denied">The <c>action</c> of each entry of its <c>denied_actions</c>, which are the session's so far.</param>
        private readonly record struct AntigravityResult(
            string? SessionId, string? Status, string? FinishedReason, string? Response, string? Error, int Turns,
            IReadOnlyList<string?>? Denied);

        // Left on the object's end, as Take's other readers leave theirs.
        private static AntigravityResult ReadAntigravityResult(ref Utf8JsonReader reader)
        {
            string? sessionId = null, status = null, finished = null, response = null, error = null;
            double turns = 0;
            IReadOnlyList<string?>? denied = null;

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = Name(ref reader);

                reader.Read();

                switch (name)
                {
                    case "conversation_id": sessionId = String(ref reader); break;
                    case "status": status = String(ref reader); break;
                    case "finished_reason": finished = String(ref reader); break;
                    case "response": response = String(ref reader); break;
                    case "error":
                        // An error of a shape this does not read is still an error.
                        error = reader.TokenType == JsonTokenType.Null ? null : String(ref reader) ?? string.Empty;
                        break;
                    case "num_turns": turns = Number(ref reader); break;
                    case "denied_actions": denied = Refusals(ref reader, "action"); break;
                }

                reader.Skip();
            }

            return new AntigravityResult(sessionId, status, finished, response, error, (int)turns, denied);
        }

        private static string? Name(ref Utf8JsonReader reader)
        {
            try
            {
                return reader.GetString();
            }
            catch (InvalidOperationException)
            {
                // A lone surrogate escape in the name: passed over, its value with it.
                return null;
            }
        }

        private static string? String(ref Utf8JsonReader reader)
        {
            try
            {
                return reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            }
            catch (InvalidOperationException)
            {
                // A lone surrogate escape in the value: absent, rather than the whole event lost.
                return null;
            }
        }

        private static double Number(ref Utf8JsonReader reader) =>
            reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out var number) ? number : 0;

        // An object's `kind` member, every other member passed over; left on the object's end. Null for anything else.
        private static string? Kind(ref Utf8JsonReader reader)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                return null;
            }

            string? kind = null;

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = Name(ref reader);

                reader.Read();

                if (name == "kind")
                {
                    kind = String(ref reader);
                }

                reader.Skip();
            }

            return kind;
        }

        // A limit's standing: whether the runner is refused under it, and when it resets (Unix seconds), every other member
        // passed over; left on the object's end. Null for anything but an object; a time no calendar holds reads as none.
        private static LimitStanding? Standing(ref Utf8JsonReader reader)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                return null;
            }

            var rejected = false;
            DateTimeOffset? resets = null;

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = Name(ref reader);

                reader.Read();

                switch (name)
                {
                    case "status": rejected = String(ref reader) == "rejected"; break;
                    case "resetsAt":
                        resets = Number(ref reader) is > 0 and <= LastSecond and var seconds
                            ? DateTimeOffset.FromUnixTimeSeconds((long)seconds)
                            : null;
                        break;
                }

                reader.Skip();
            }

            return new LimitStanding(rejected, resets);
        }

        // The last second of the year 9999, past which a time cannot be made.
        private const double LastSecond = 253_402_300_799;

        // A background_tasks_changed list: every element counted, and each object with an id the node would hold named, to the
        // bound; left on the array's end. Only task_id, task_type and description are read; everything else is passed over.
        private static int List(ref Utf8JsonReader reader, List<BackgroundTask> listed)
        {
            var count = 0;

            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                count++;

                if (reader.TokenType != JsonTokenType.StartObject)
                {
                    reader.Skip();
                    continue;
                }

                string? id = null, type = null, description = null;

                while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                {
                    var name = Name(ref reader);

                    reader.Read();

                    switch (name)
                    {
                        case "task_id": id = String(ref reader); break;
                        case "task_type": type = String(ref reader); break;
                        case "description": description = String(ref reader); break;
                    }

                    reader.Skip();
                }

                if (listed.Count < BackgroundTaskText.MostTasks && BackgroundTaskText.IsTaskId(id))
                {
                    var kind = type switch
                    {
                        "local_agent" => TaskKind.Agent,
                        "local_bash" => TaskKind.Command,
                        _ => TaskKind.Other,
                    };

                    listed.Add(new BackgroundTask(id!, kind, BackgroundTaskText.Name(description).Text));
                }
            }

            return count;
        }

        // One for each of the array's elements: the plain name an object has at that member, and null for any other. All else in
        // an element is passed over, what the call was to do with it; left on the array's end.
        private static List<string?> Refusals(ref Utf8JsonReader reader, string member)
        {
            List<string?> refusals = [];

            if (reader.TokenType != JsonTokenType.StartArray)
            {
                return refusals;
            }

            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                string? kind = null;

                if (reader.TokenType == JsonTokenType.StartObject)
                {
                    while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                    {
                        var name = Name(ref reader);

                        reader.Read();

                        if (name == member)
                        {
                            kind = RefusedTools.Plain(String(ref reader));
                        }

                        reader.Skip();
                    }
                }

                refusals.Add(kind);
                reader.Skip();
            }

            return refusals;
        }
    }

    /// <summary>Where the runner says its usage limit stands.</summary>
    /// <param name="Rejected">Whether it is being refused under the limit.</param>
    /// <param name="Resets">When the limit resets, or null when it gave no time.</param>
    internal sealed record LimitStanding(bool Rejected, DateTimeOffset? Resets);

    /// <summary>Awaits a pump, discarding any failure.</summary>
    /// <param name="pump">The pump task.</param>
    /// <returns>A task that completes when the pump does, however it does.</returns>
    private static async Task Quietly(Task pump)
    {
        try
        {
            await pump.ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception)
#pragma warning restore CA1031
        {
            // The process is going away and the pump's failure is a consequence of that, not a
            // cause worth reporting over the shutdown that provoked it.
        }
    }

    /// <summary>Renders the agent for a log line.</summary>
    /// <returns>Its name and where it runs.</returns>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Name.Value} in {Workspace}");
}
