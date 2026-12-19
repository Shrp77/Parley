using Parley.Configuration;
using Parley.Core;
using Parley.Headless;

namespace Parley.Cli;

/// <summary>What a node read of one checkout, as it tells a broker (SPEC.md §11.6).</summary>
/// <param name="Problem">Why the agent's tools would have no name, or null when they would.</param>
/// <param name="Sequence">When it was read, in the order every reading of this node is numbered.</param>
/// <param name="Starting">Whether the agent is being started now.</param>
internal sealed record SetupStanding(SetupProblem? Problem, long Sequence, bool Starting);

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
/// frozen, asks for the start.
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

    /// <summary>How long a file caught part-way through being written is given before it is read once more.</summary>
    internal static readonly TimeSpan ReadAgain = TimeSpan.FromMilliseconds(400);

    /// <summary>How long one checkout's files are waited for.</summary>
    /// <remarks>With <see cref="ReadAgain"/>, shorter than the broker listens for the answer to a start or a restart
    /// (<c>BrokerRuntime.SetupPatience</c>), or the person is told one was asked for that was refused.</remarks>
    internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    private readonly Lock _lock = new();
    private readonly Dictionary<AgentIdentity, Held> _held = [];
    private readonly Dictionary<string, Task> _stuck = new(StringComparer.OrdinalIgnoreCase);
    private bool _running;

    /// <summary>Reads a checkout the node is about to start, and holds it when it is wrong.</summary>
    /// <param name="identity">The checkout.</param>
    /// <param name="registry">Where this machine's Agents registry is.</param>
    /// <param name="folder">Its folder, as the registry last gave it.</param>
    /// <param name="cancellationToken">Cancels the wait before a second read.</param>
    /// <returns>What to tell, and whether this holds it for a reason it was not held for before.</returns>
    /// <remarks>One failed read is not a reason: an editor or git may be part-way through writing the file.</remarks>
    public async Task<(SetupStanding Standing, bool Newly)> LookAsync(
        AgentIdentity identity, string registry, string folder, CancellationToken cancellationToken)
    {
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
                _ = _held.Remove(identity);

                return (new SetupStanding(null, sequence, Starting: true), false);
            }

            var newly = !_held.TryGetValue(identity, out var was) || was.Problem.Kind != problem.Kind;
            _held[identity] = new Held(registry, folder, problem, sequence);
            Run();

            return (new SetupStanding(problem, sequence, Starting: false), newly);
        }
    }

    /// <summary>What this holds of a checkout, for a project that has just joined and heard none of it.</summary>
    /// <param name="identity">The checkout.</param>
    /// <returns>The standing as last read, or null when there is nothing to tell.</returns>
    public SetupStanding? Standing(AgentIdentity identity)
    {
        lock (_lock)
        {
            return _held.TryGetValue(identity, out var held) ? new SetupStanding(held.Problem, held.Sequence, Starting: false) : null;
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
        var (problem, inNoProject, _) = await ReadAsync(identity, was.Registry, was.Folder).ConfigureAwait(false);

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

        await tell(identity, new SetupStanding(problem, sequence, Starting: false)).ConfigureAwait(false);
    }

    /// <summary>Reads a checkout, for no longer than <see cref="Patience"/>.</summary>
    /// <remarks>A program that holds a file open can make the next open of it wait until it lets go, and an agent can do that with
    /// its own. Waited for here, it would keep every other agent's setup from being read. A file given up on is not opened again
    /// while that open still waits, so it costs one thread and not one at every look.</remarks>
    private async Task<Reading> ReadAsync(AgentIdentity identity, string registry, string folder)
    {
        // Which file is being opened now, for when that one is given up on.
        var at = registry;

        Reading? Open(string file)
        {
            lock (_lock)
            {
                if (_stuck.TryGetValue(file, out var waiting))
                {
                    if (!waiting.IsCompleted)
                    {
                        return HeldOpen(file);
                    }

                    _ = _stuck.Remove(file);
                }

                at = file;

                return null;
            }
        }

        // On a thread of its own: one that waits for a pool thread would be taken for one that waits for a file.
        var read = Task.Factory.StartNew(
            () => Read(identity, registry, folder, Open), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        try
        {
            return await read.WaitAsync(Patience).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            lock (_lock)
            {
                _stuck[at] = read;

                return HeldOpen(at);
            }
        }
    }

    private static Reading HeldOpen(string file) =>
        new(SetupProblem.Create(SetupProblemKind.FileHeld, file), InNoProject: false, GivenUpOn: true);

    /// <summary>Why a checkout's tools would have no name, or null when they would have this agent's.</summary>
    /// <param name="identity">The checkout.</param>
    /// <param name="registry">Where this machine's Agents registry is.</param>
    /// <param name="folder">Its folder, as the registry last gave it.</param>
    /// <param name="open">Told each file before it is opened, and gives the answer for one that is still being waited for.</param>
    private static Reading Read(AgentIdentity identity, string registry, string folder, Func<string, Reading?> open)
    {
        if (open(registry) is { } registryHeld)
        {
            return registryHeld;
        }

        var inNoProject = false;

        // Where the registry has it now, when that can be read: the person may have just said it moved.
        if (NodeCatalogue.TryReadFrom(registry, out var catalogue, out _))
        {
            inNoProject = catalogue.ProjectsOf(identity).Count == 0;
            folder = catalogue.WorkspaceFor(identity) is { Length: > 0 } moved ? moved : folder;
        }

        if (LocalOpen.Folder(folder) != LocalOpenStatus.Opened)
        {
            return new(SetupProblem.Create(SetupProblemKind.FolderMissing, folder), inNoProject);
        }

        // Looking for the file opens it already, so it is named before that.
        if (open(Path.Combine(folder, LaunchConfiguration.FileName)) is { } fileHeld)
        {
            return fileHeld with { InNoProject = inNoProject };
        }

        var setup = CheckoutSetup.Read(folder, registry);

        // Two agents in one folder: its tools would take the other's name, and this one's messages would wait unread.
        return new(
            setup.Wrong is { } wrong ? SetupProblem.Create(wrong, setup.Path, setup.Detail)
                : setup.Identity != identity ? SetupProblem.Create(SetupProblemKind.OtherFolder, setup.Path)
                : null,
            inNoProject);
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
    private sealed record Reading(SetupProblem? Problem, bool InNoProject, bool GivenUpOn = false);

    private sealed record Held(string Registry, string Folder, SetupProblem Problem, long Sequence);
}
