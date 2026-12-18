using Parley.Configuration;
using Parley.Core;
using Parley.Headless;

namespace Parley.Cli;

/// <summary>What a node read of one checkout, as it tells a broker (SPEC.md §11.6).</summary>
/// <param name="Problem">Why the agent's tools would have no name, or null when they would.</param>
/// <param name="Sequence">When it was read, in the order every reading of this node is numbered.</param>
/// <param name="Starting">Whether the agent is being started now.</param>
/// <param name="UncommittedMove">Whether the checkout's last commit still holds a file from before the Agents registry.</param>
internal sealed record SetupStanding(SetupProblem? Problem, long Sequence, bool Starting, bool UncommittedMove);

/// <summary>
/// The checkouts of one node whose setup is wrong, read again until each is right (feature 065, SPEC.md §11.6).
/// </summary>
/// <param name="clock">What time it is, and what wakes it.</param>
/// <param name="tell">Tells every project that starts a checkout what was read of it.</param>
/// <param name="ended">Whether the node has stopped, and looks at nothing more.</param>
/// <param name="uncommitted">Whether a folder's last commit can undo its setup.</param>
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
    Func<bool> ended,
    Func<string, CancellationToken, Task<bool>> uncommitted)
{
    /// <summary>How often a wrong setup is read again.</summary>
    internal static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(10);

    /// <summary>How long a file caught part-way through being written is given before it is read once more.</summary>
    internal static readonly TimeSpan ReadAgain = TimeSpan.FromMilliseconds(400);

    /// <summary>How often a commit that can undo a setup is looked at again, and the least time between two looks at any.</summary>
    internal static readonly TimeSpan CommitEvery = TimeSpan.FromMinutes(1);

    private readonly Lock _lock = new();
    private readonly Dictionary<AgentIdentity, Held> _held = [];
    private readonly Dictionary<AgentIdentity, Noted> _noted = [];
    private readonly Dictionary<AgentIdentity, DateTimeOffset> _looked = [];
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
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
        var problem = Read(identity, registry, folder);

        if (problem is not null && !Holds(identity, problem.Kind))
        {
            await Task.Delay(ReadAgain, clock, cancellationToken).ConfigureAwait(false);
            sequence = BackgroundSnapshot.NextSequence();
            problem = Read(identity, registry, folder);
        }

        lock (_lock)
        {
            // A look at its commits said the old reason meanwhile, at a higher number: said after that, this is the later word.
            if (_held.TryGetValue(identity, out var said) && said.Sequence > sequence)
            {
                sequence = BackgroundSnapshot.NextSequence();
            }

            if (problem is null)
            {
                _ = _held.Remove(identity);

                return (new SetupStanding(null, sequence, Starting: true, _noted.ContainsKey(identity)), false);
            }

            var newly = !_held.TryGetValue(identity, out var was) || was.Problem.Kind != problem.Kind;
            _held[identity] = new Held(registry, folder, problem, sequence);
            Run();

            return (new SetupStanding(problem, sequence, Starting: false, _noted.ContainsKey(identity)), newly);
        }
    }

    /// <summary>What this holds of a checkout, for a project that has just joined and heard none of it.</summary>
    /// <param name="identity">The checkout.</param>
    /// <returns>The standing as last read, or null when there is nothing to tell.</returns>
    public SetupStanding? Standing(AgentIdentity identity)
    {
        lock (_lock)
        {
            var note = _noted.TryGetValue(identity, out var noted);

            return _held.TryGetValue(identity, out var held)
                ? new SetupStanding(held.Problem, held.Sequence, Starting: false, note)
                : note ? new SetupStanding(null, noted!.Sequence, Starting: false, UncommittedMove: true) : null;
        }
    }

    /// <summary>Looks, apart from any turn, at whether commits can undo these checkouts' setups.</summary>
    /// <param name="registry">Where this machine's Agents registry is.</param>
    /// <param name="folders">Each checkout and its folder.</param>
    /// <returns>A task that completes when each has been looked at.</returns>
    /// <remarks>One at a time, and not one looked at in the last minute: a node joins once for each of its projects.</remarks>
    public async Task LookAtCommitsAsync(string registry, IReadOnlyList<(AgentIdentity Identity, string Folder)> folders)
    {
        foreach (var (identity, folder) in folders)
        {
            await _oneAtATime.WaitAsync().ConfigureAwait(false);

            try
            {
                var now = clock.GetUtcNow();

                lock (_lock)
                {
                    if (_looked.TryGetValue(identity, out var last) && now - last < CommitEvery)
                    {
                        continue;
                    }

                    _looked[identity] = now;
                }

                var undoes = await uncommitted(folder, CancellationToken.None).ConfigureAwait(false);

                // The note is for a setup that works, and telling it, or that it has gone, says the setup was read: so it is,
                // by the whole rule, and twice before it is called wrong.
                var wrong = undoes || Notes(identity) ? Read(identity, registry, folder) : null;

                if (wrong is not null)
                {
                    await Task.Delay(ReadAgain, clock).ConfigureAwait(false);
                    wrong = Read(identity, registry, folder);
                }

                undoes &= wrong is null;
                SetupStanding changed;

                lock (_lock)
                {
                    // Numbered once git has answered, so a start read meanwhile does not make this the older word.
                    var sequence = BackgroundSnapshot.NextSequence();

                    if (undoes == _noted.ContainsKey(identity))
                    {
                        continue;
                    }

                    if (undoes)
                    {
                        _noted[identity] = new Noted(registry, folder, sequence);
                        Run();
                    }
                    else
                    {
                        _ = _noted.Remove(identity);
                    }

                    // What is held is said as it was, at this number, and looked at again on its own time (LookAgainAsync).
                    var problem = _held.TryGetValue(identity, out var held) ? held.Problem : wrong;

                    if (problem is not null)
                    {
                        _held[identity] = new Held(registry, folder, problem, sequence);
                        Run();
                    }

                    changed = new SetupStanding(problem, sequence, Starting: false, undoes);
                }

                await tell(identity, changed).ConfigureAwait(false);
            }
            finally
            {
                _ = _oneAtATime.Release();
            }
        }
    }

    /// <summary>Reads what is held once more, and tells what changed.</summary>
    /// <returns>A task that completes when it has been told.</returns>
    internal async Task LookAgainAsync()
    {
        List<(AgentIdentity Identity, Held Held)> held;
        List<IGrouping<string, (AgentIdentity Identity, Noted Note)>> notes;

        lock (_lock)
        {
            // Kept while no project is joined: a broker out of reach comes back, and is told then (AnnounceSetupsAsync). Let go
            // only once the registry, read now, has the agent in no project.
            foreach (var (gone, registry) in _held.Select(entry => (entry.Key, entry.Value.Registry))
                         .Concat(_noted.Select(entry => (entry.Key, entry.Value.Registry))).ToList())
            {
                if (ended() || (NodeCatalogue.TryReadFrom(registry, out var catalogue, out _) && catalogue.ProjectsOf(gone).Count == 0))
                {
                    _ = _held.Remove(gone);
                    _ = _noted.Remove(gone);
                }
            }

            held = [.. _held.Select(entry => (entry.Key, entry.Value))];
            notes = [.. _noted.Select(entry => (Identity: entry.Key, Note: entry.Value)).GroupBy(entry => entry.Note.Registry)];
        }

        foreach (var (identity, was) in held)
        {
            var sequence = BackgroundSnapshot.NextSequence();
            var problem = Read(identity, was.Registry, was.Folder);
            SetupStanding changed;

            lock (_lock)
            {
                // A start read it meanwhile, and what that found stands.
                if (problem == was.Problem || !_held.TryGetValue(identity, out var now) || !ReferenceEquals(now, was))
                {
                    continue;
                }

                if (problem is null)
                {
                    _ = _held.Remove(identity);
                }
                else
                {
                    _held[identity] = was with { Problem = problem, Sequence = sequence };
                }

                changed = new SetupStanding(problem, sequence, Starting: false, _noted.ContainsKey(identity));
            }

            await tell(identity, changed).ConfigureAwait(false);
        }

        foreach (var of in notes)
        {
            await LookAtCommitsAsync(of.Key, [.. of.Select(entry => (entry.Identity, entry.Note.Folder))]).ConfigureAwait(false);
        }
    }

    /// <summary>Why a checkout's tools would have no name, or null when they would have this agent's.</summary>
    private static SetupProblem? Read(AgentIdentity identity, string registry, string folder)
    {
        // Where the registry has it now, when that can be read: the person may have just said it moved.
        if (NodeCatalogue.TryReadFrom(registry, out var catalogue, out _) && catalogue.WorkspaceFor(identity) is { Length: > 0 } moved)
        {
            folder = moved;
        }

        if (LocalOpen.Folder(folder) != LocalOpenStatus.Opened)
        {
            return SetupProblem.Create(SetupProblemKind.FolderMissing, folder);
        }

        var setup = CheckoutSetup.Read(folder, registry);

        // Two agents in one folder: its tools would take the other's name, and this one's messages would wait unread.
        return setup.Wrong is { } wrong ? SetupProblem.Create(wrong, setup.Path, setup.Detail)
            : setup.Identity != identity ? SetupProblem.Create(SetupProblemKind.OtherFolder, setup.Path)
            : null;
    }

    private bool Holds(AgentIdentity identity, SetupProblemKind kind)
    {
        lock (_lock)
        {
            return _held.TryGetValue(identity, out var held) && held.Problem.Kind == kind;
        }
    }

    private bool Notes(AgentIdentity identity)
    {
        lock (_lock)
        {
            return _noted.ContainsKey(identity);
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
                if (_held.Count == 0 && _noted.Count == 0)
                {
                    _running = false;

                    return;
                }
            }
        }
    }

    private sealed record Held(string Registry, string Folder, SetupProblem Problem, long Sequence);

    private sealed record Noted(string Registry, string Folder, long Sequence);
}
