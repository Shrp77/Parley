using Parley.Configuration;
using Parley.Core;
using Parley.Headless;

namespace Parley.Cli;

/// <summary>What a node read of one checkout, as it tells a broker (SPEC.md §11.6).</summary>
/// <param name="Problem">Why the agent's tools would have no name, or null when they would.</param>
/// <param name="Sequence">When it was read, in the order every reading of this node is numbered.</param>
/// <param name="Starting">Whether the agent is being started now.</param>
internal sealed record SetupStanding(SetupProblem? Problem, long Sequence, bool Starting)
{
    /// <summary>Gets the folder that was read, or empty when this says nothing of one.</summary>
    public string Folder { get; init; } = string.Empty;

    /// <summary>Gets whether the agent may start in a mode of its runner that approves by itself, which the person is told and nothing is held for.</summary>
    public bool MayApproveItself { get; init; }
}

/// <summary>
/// The checkouts of one node whose setup is wrong, read again until each is right (feature 065, SPEC.md §11.6).
/// </summary>
/// <param name="clock">What time it is, and what wakes it.</param>
/// <param name="tell">Tells every project that starts a checkout what was read of it.</param>
/// <param name="ended">Whether the node has stopped, and looks at nothing more.</param>
/// <remarks>
/// <para>
/// <b>The node spends no turn on a checkout whose own tools would refuse it</b>, by the rule those tools use
/// (<see cref="CheckoutSetup"/>). A turn there collects nothing and ends cleanly, which looks like an agent with nothing to do.
/// </para>
/// <para>
/// <b>Nothing here starts an agent.</b> It says the setup is right, and the broker, which knows what waits and who is
/// stopped, asks for the start.
/// </para>
/// <para>Parley writes none of these files: it reads them, and the person puts them right.</para>
/// </remarks>
internal sealed class SetupWatch(
    TimeProvider clock,
    Func<AgentIdentity, SetupStanding, Task> tell,
    Func<bool> ended)
{
    /// <summary>How often a wrong setup is read again.</summary>
    internal static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(10);

    /// <summary>How often a folder nothing was found wrong with is looked for, so a person hears that it went before any work comes for its agent.</summary>
    internal static readonly TimeSpan LookForFolderEvery = TimeSpan.FromSeconds(30);

    /// <summary>How long a file caught part-way through being written is given before it is read once more.</summary>
    internal static readonly TimeSpan ReadAgain = TimeSpan.FromMilliseconds(400);

    /// <summary>How long one checkout's files are waited for.</summary>
    /// <remarks>With <see cref="ReadAgain"/>, shorter than the broker listens for the answer to a start or a restart
    /// (<c>BrokerRuntime.SetupPatience</c>), or the person is told one was asked for that was refused.</remarks>
    internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    /// <summary>Gets or sets where the home folder is that a runner keeps the person's settings in.</summary>
    internal Func<string?> Home { get; set; } = RunnerSettings.Home;

    private readonly Lock _lock = new();
    private readonly Dictionary<AgentIdentity, Held> _held = [];
    private readonly Dictionary<string, Task> _stuck = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<AgentIdentity, DateTimeOffset> _lookedFor = [];
    private readonly Dictionary<AgentIdentity, string> _found = [];
    private bool _running;

    /// <summary>Reads a checkout the node is about to start, and holds it when it is wrong.</summary>
    /// <param name="identity">The checkout.</param>
    /// <param name="registry">Where this machine's Agents registry is.</param>
    /// <param name="folder">Its folder, as the registry last gave it.</param>
    /// <param name="cancellationToken">Cancels the wait before a second read.</param>
    /// <returns>What to tell, and whether this holds it for a reason it was not held for before.</returns>
    /// <remarks>One failed read is not a reason: an editor or git may be part-way through writing the file.</remarks>
    public Task<(SetupStanding Standing, bool Newly)> LookAsync(
        AgentIdentity identity, string registry, string folder, CancellationToken cancellationToken) =>
        LookAsync(identity, registry, folder, starts: true, cancellationToken);

    private async Task<(SetupStanding Standing, bool Newly)> LookAsync(
        AgentIdentity identity, string registry, string folder, bool starts, CancellationToken cancellationToken)
    {
        // Let go before this reading is numbered, so nothing numbered after it says the folder is there because it was before.
        lock (_lock)
        {
            _ = _found.Remove(identity);
        }

        var sequence = BackgroundSnapshot.NextSequence();
        var reading = await ReadAsync(identity, registry, folder).ConfigureAwait(false);

        // One that was waited for has had its time.
        if (reading is { Problem: { } first, GivenUpOn: false } && !Holds(identity, first.Kind))
        {
            await Task.Delay(ReadAgain, clock, cancellationToken).ConfigureAwait(false);
            sequence = BackgroundSnapshot.NextSequence();
            reading = await ReadAsync(identity, registry, folder).ConfigureAwait(false);
        }

        var problem = reading.Problem;

        lock (_lock)
        {
            // The loop read it meanwhile, at a higher number: said after that, this is the later word.
            if (_held.TryGetValue(identity, out var said) && said.Sequence > sequence)
            {
                sequence = BackgroundSnapshot.NextSequence();
            }

            if (problem is null)
            {
                // Only a start tells that all is right. Anything else leaves what a start holds meanwhile to the loop, which tells it:
                // let go without a word, it would stand at the broker, and what waits for the agent with it.
                if (starts)
                {
                    _ = _held.Remove(identity);
                }

                return (new SetupStanding(null, sequence, Starting: true) { Folder = folder, MayApproveItself = reading.MayApproveItself }, false);
            }

            // The same reason at another path is new too: enrolled in a second folder that went missing, it would be told as the first.
            var newly = !_held.TryGetValue(identity, out var was)
                || was.Problem.Kind != problem.Kind
                || !string.Equals(was.Problem.Path, problem.Path, StringComparison.Ordinal);
            _held[identity] = new Held(registry, folder, problem, sequence);
            Run();

            return (new SetupStanding(problem, sequence, Starting: false) { Folder = folder }, newly);
        }
    }

    /// <summary>Looks whether a checkout's folder is there, when it is time to, and holds the agent when it is not.</summary>
    /// <param name="identity">The checkout.</param>
    /// <param name="registry">Where this machine's Agents registry is.</param>
    /// <param name="folder">Its folder, as the registry last gave it.</param>
    /// <param name="cancellationToken">Cancels the wait before a second read.</param>
    /// <returns>What to tell, or null when the folder is there, could not be looked at, or was looked for a moment ago.</returns>
    /// <remarks>
    /// Only whether it is there: the rest of a setup is read before a start, which is when it matters. Nothing is kept open after the
    /// look, so it never keeps the person from moving the folder.
    /// </remarks>
    public async Task<SetupStanding?> LookForAsync(
        AgentIdentity identity, string registry, string folder, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            var now = clock.GetUtcNow();

            if (_held.ContainsKey(identity)
                || (_lookedFor.TryGetValue(identity, out var last) && (now - last).Duration() < LookForFolderEvery))
            {
                return null;
            }

            _lookedFor[identity] = now;
        }

        var found = await BoundedAsync(
            folder,
            isHeld => isHeld(folder) ? LocalOpenStatus.Busy : LocalOpen.Folder(folder),
            static _ => LocalOpenStatus.Busy).ConfigureAwait(false);

        if (found == LocalOpenStatus.Opened)
        {
            lock (_lock)
            {
                if (!_held.ContainsKey(identity))
                {
                    _found[identity] = folder;
                }
            }
        }

        if (found != LocalOpenStatus.Missing)
        {
            return null;
        }

        // Read again, and once more a moment later, before anything is said: a checkout being replaced is missing for an instant.
        var (standing, newly) = await LookAsync(identity, registry, folder, starts: false, cancellationToken).ConfigureAwait(false);

        return newly ? standing : null;
    }

    /// <summary>Whether a checkout's folder was there when it was last looked for, so a broker forgets that it was missing before this node ran.</summary>
    /// <param name="identity">The checkout.</param>
    /// <param name="folder">Its folder in the registry now.</param>
    /// <returns>True when it was; false when it was not, or has not been looked for yet.</returns>
    public bool Found(AgentIdentity identity, string folder)
    {
        lock (_lock)
        {
            return _found.TryGetValue(identity, out var at) && string.Equals(at, folder, StringComparison.Ordinal);
        }
    }

    /// <summary>What this holds of a checkout, for a project that has just joined and heard none of it.</summary>
    /// <param name="identity">The checkout.</param>
    /// <returns>The standing as last read, or null when there is nothing to tell.</returns>
    public SetupStanding? Standing(AgentIdentity identity)
    {
        lock (_lock)
        {
            return _held.TryGetValue(identity, out var held)
                ? new SetupStanding(held.Problem, held.Sequence, Starting: false) { Folder = held.Folder }
                : null;
        }
    }

    /// <summary>Reads what is held once more, and tells what changed.</summary>
    /// <returns>A task that completes when it has been told.</returns>
    internal async Task LookAgainAsync()
    {
        List<(AgentIdentity Identity, Held Held)> held;

        lock (_lock)
        {
            if (ended())
            {
                _held.Clear();
            }

            held = [.. _held.Select(entry => (entry.Key, entry.Value))];
        }

        // Side by side: one whose files are held is waited for, and must not keep the rest waiting too.
        await Task.WhenAll(held.Select(one => LookAgainAsync(one.Identity, one.Held))).ConfigureAwait(false);
    }

    private async Task LookAgainAsync(AgentIdentity identity, Held was)
    {
        var sequence = BackgroundSnapshot.NextSequence();
        var (problem, inNoProject, _, _) = await ReadAsync(identity, was.Registry, was.Folder).ConfigureAwait(false);

        lock (_lock)
        {
            // A start read it meanwhile, and what that found stands.
            if (!_held.TryGetValue(identity, out var now) || !ReferenceEquals(now, was))
            {
                return;
            }

            // Kept while no project is joined: a broker out of reach comes back, and is told then (AnnounceSetupsAsync). Let go
            // only once the registry, read now, has the agent in no project.
            if (inNoProject)
            {
                _ = _held.Remove(identity);

                return;
            }

            if (problem == was.Problem)
            {
                return;
            }

            if (problem is null)
            {
                _ = _held.Remove(identity);
            }
            else
            {
                _held[identity] = was with { Problem = problem, Sequence = sequence };
            }
        }

        await tell(identity, new SetupStanding(problem, sequence, Starting: false) { Folder = was.Folder }).ConfigureAwait(false);
    }

    /// <summary>Reads the registry, for no longer than <see cref="Patience"/>.</summary>
    /// <param name="registry">Where this machine's Agents registry is.</param>
    /// <returns>What it holds now, or null when it cannot be read or another program is holding it.</returns>
    public Task<NodeCatalogue?> RegistryAsync(string registry) => BoundedAsync(
        registry,
        isHeld => !isHeld(registry) && NodeCatalogue.TryReadFrom(registry, out var catalogue, out _) ? catalogue : null,
        _ => null);

    /// <summary>Reads a checkout, for no longer than <see cref="Patience"/>.</summary>
    private Task<Reading> ReadAsync(AgentIdentity identity, string registry, string folder) => BoundedAsync(
        registry,
        isHeld =>
        {
            try
            {
                return Read(identity, registry, folder, isHeld);
            }
            catch (Exception failed) when (failed is IOException or UnauthorizedAccessException)
            {
                // A start awaits this in its node's own loop, so one agent's file must never end that loop.
                return new(
                    SetupProblem.Create(SetupProblemKind.FileUnreadable, Path.Combine(folder, LaunchConfiguration.FileName), failed.Message),
                    InNoProject: false);
            }
        },
        HeldOpen);

    /// <summary>Makes a reading of files, for no longer than <see cref="Patience"/>.</summary>
    /// <param name="first">The first file it opens.</param>
    /// <param name="read">The reading, which asks of each file before it opens it whether that is held, and stops there when it is.</param>
    /// <param name="held">What is answered when a file is given up on.</param>
    /// <remarks>A program that holds a file open can make the next open of it wait until it lets go, and an agent can do that with
    /// its own. Waited for here, it would keep every other agent's setup from being read. A file given up on is not opened again
    /// while that open still waits, so it costs one thread and not one at every look.</remarks>
    private async Task<T> BoundedAsync<T>(string first, Func<Func<string, bool>, T> read, Func<string, T> held)
    {
        // Which file is being opened now, for when that one is given up on.
        var at = first;
        var givenUp = false;

        bool IsHeld(string file)
        {
            lock (_lock)
            {
                // Given up on, it goes no further: waiting next for an agent's file, it would keep the one before it, which may be
                // the registry, held for every agent.
                if (givenUp || (_stuck.TryGetValue(file, out var waiting) && !waiting.IsCompleted))
                {
                    return true;
                }

                _ = _stuck.Remove(file);
                at = file;

                return false;
            }
        }

        // On a thread of its own: one that waits for a pool thread would be taken for one that waits for a file. What follows is
        // not run there: Windows takes back what a thread still waits for when it ends.
        var reading = Task.Factory.StartNew(
            () => read(IsHeld),
            CancellationToken.None,
            TaskCreationOptions.LongRunning | TaskCreationOptions.RunContinuationsAsynchronously,
            TaskScheduler.Default);

        try
        {
            return await reading.WaitAsync(Patience).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            lock (_lock)
            {
                givenUp = true;
                _stuck[at] = reading;

                return held(at);
            }
        }
    }

    private static Reading HeldOpen(string file) =>
        new(SetupProblem.Create(SetupProblemKind.FileHeld, file), InNoProject: false, GivenUpOn: true);

    /// <summary>Why a checkout's tools would have no name, or null when they would have this agent's.</summary>
    /// <param name="identity">The checkout.</param>
    /// <param name="registry">Where this machine's Agents registry is.</param>
    /// <param name="folder">Its folder, as the registry last gave it.</param>
    /// <param name="isHeld">Asked of each file before it is opened.</param>
    private Reading Read(AgentIdentity identity, string registry, string folder, Func<string, bool> isHeld)
    {
        if (isHeld(registry))
        {
            return HeldOpen(registry);
        }

        var inNoProject = false;
        string? called = null;

        // Where the registry has it now, when that can be read: the person may have just said it moved.
        if (NodeCatalogue.TryReadFrom(registry, out var catalogue, out _))
        {
            inNoProject = catalogue.ProjectsOf(identity).Count == 0;
            called = catalogue.NameOf(identity);
            folder = catalogue.WorkspaceFor(identity) is { Length: > 0 } moved ? moved : folder;
        }

        // Named before anything of the agent's is touched, its folder included: a folder that never answers must not be taken for
        // the registry, which every agent's reading needs.
        var file = Path.Combine(folder, LaunchConfiguration.FileName);

        if (isHeld(file))
        {
            return HeldOpen(file) with { InNoProject = inNoProject };
        }

        var opened = LocalOpen.Folder(folder);

        if (opened != LocalOpenStatus.Opened)
        {
            // Only one that is not there may be said to have moved.
            return new(
                SetupProblem.Create(
                    opened == LocalOpenStatus.Missing ? SetupProblemKind.FolderMissing : SetupProblemKind.FolderUnreadable, folder),
                inNoProject);
        }

        var setup = CheckoutSetup.Read(folder, registry);

        // Two agents in one folder: its tools would take the other's name, and this one's messages would wait unread.
        var problem = setup.Wrong is { } wrong ? SetupProblem.Create(wrong, setup.Path, setup.Detail, calledThere: called)
            : setup.Identity != identity ? SetupProblem.Create(SetupProblemKind.OtherFolder, setup.Path, calledThere: called)
            : null;

        // Its name is right. A runner that reads its servers from a file of its own needs that one right too, or it has no tools.
        if (problem is null && RunnerServers.FileOf(catalogue?.CommandFor(identity), folder) is { } servers)
        {
            if (isHeld(servers))
            {
                return HeldOpen(servers) with { InNoProject = inNoProject };
            }

            problem = RunnerServers.Problem(servers, called);
        }

        // Last, because it is the machine's and not this checkout's: what is wrong here is said of the agent first.
        var mayApproveItself = false;
        var command = catalogue?.CommandFor(identity);

        if (problem is null && RunnerSettings.FileOf(command, Home()) is { } settings)
        {
            if (isHeld(settings))
            {
                return HeldOpen(settings) with { InNoProject = inNoProject };
            }

            (problem, mayApproveItself) = RunnerSettings.Read(settings, command, called);
        }

        return new(problem, inNoProject, MayApproveItself: mayApproveItself);
    }

    private bool Holds(AgentIdentity identity, SetupProblemKind kind)
    {
        lock (_lock)
        {
            return _held.TryGetValue(identity, out var held) && held.Problem.Kind == kind;
        }
    }

    // Called with the lock held.
    private void Run()
    {
        if (!_running)
        {
            _running = true;
            _ = LoopAsync();
        }
    }

    private async Task LoopAsync()
    {
        while (true)
        {
            await Task.Delay(LookEvery, clock).ConfigureAwait(false);

#pragma warning disable CA1031 // Nobody awaits this, and one file that could not be looked at must not end the watch over the rest.
            try
            {
                await LookAgainAsync().ConfigureAwait(false);
            }
            catch
            {
                // Looked at again in ten seconds.
            }
#pragma warning restore CA1031

            lock (_lock)
            {
                if (_held.Count == 0)
                {
                    _running = false;

                    return;
                }
            }
        }
    }

    /// <param name="Problem">Why its tools would have no name, or null.</param>
    /// <param name="InNoProject">Whether the registry, read now, has the agent in no project.</param>
    /// <param name="GivenUpOn">Whether a file was waited for and not opened.</param>
    /// <param name="MayApproveItself">Whether its runner's settings leave it a mode that approves by itself.</param>
    private sealed record Reading(SetupProblem? Problem, bool InNoProject, bool GivenUpOn = false, bool MayApproveItself = false);

    private sealed record Held(string Registry, string Folder, SetupProblem Problem, long Sequence);
}
