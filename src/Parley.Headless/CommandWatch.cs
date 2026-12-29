namespace Parley.Headless;

/// <summary>What one heavy command takes, from when it was let through until it ends (SPEC.md §11.6).</summary>
/// <remarks>
/// <para>
/// <b>The command is the first process that the agent itself starts after it was let through.</b> The node does not start it, the
/// runner does, so nothing names it. What another command of the agent starts meanwhile is not it. While two are there nobody can say which it is, and if that lasts nothing is learnt: a wrong
/// amount would hold work or let it through for ten runs.
/// </para>
/// <para>
/// <b>What it started is remembered</b>, because a shell may end before the program it started, which then has no parent left.
/// </para>
/// <para>
/// <b>Nothing that ran before it is ever counted.</b> The system gives an ended process's id to a new one, and what the ended one
/// started long ago still names that id as its parent.
/// </para>
/// </remarks>
/// <param name="list">Lists the processes, or null where they cannot be.</param>
/// <param name="reserved">What one process has reserved.</param>
public sealed class CommandWatch(Func<IReadOnlyList<ListedProcess>?> list, Func<int, long> reserved)
{
    /// <summary>How many looks a command has to appear in.</summary>
    internal const int LooksToAppear = 10;

    /// <summary>How many looks it must be seen in before it is worth learning from. A mistake in a command ends it at once.</summary>
    internal const int LooksToCount = 2;

    private static readonly string[] Shells = ["cmd", "powershell", "pwsh", "sh", "bash", "dash", "zsh"];

    private readonly HashSet<int> _before = [];
    private readonly HashSet<int> _unclear = [];
    private readonly HashSet<int> _its = [];
    private int _agent;
    private int _runner;
    private int _command;
    private int _looks;
    private int _seen;
    private long _most;
    private long _now;

    /// <summary>Initializes a new instance of the <see cref="CommandWatch"/> class that reads this machine.</summary>
    public CommandWatch()
        : this(ProcessTree.List, ProcessTree.Reserved)
    {
    }

    /// <summary>The most it had reserved, or 0 when it was not seen for long enough or could not be told apart.</summary>
    public long Most => _seen >= LooksToCount ? Interlocked.Read(ref _most) : 0;

    /// <summary>What it has reserved now. Once it has ended, more than anything could be expected to take: nothing is still to come.</summary>
    public long Taken => Interlocked.Read(ref _now);

    /// <summary>Notes what runs before the command does.</summary>
    /// <param name="agent">The agent's process.</param>
    /// <returns>Whether it can be watched.</returns>
    public bool Begin(int agent)
    {
        if (agent <= 0 || list() is not { } listed)
        {
            return false;
        }

        _agent = agent;
        _runner = Runner(listed, agent);
        _before.UnionWith(listed.Select(process => process.Id));

        return true;
    }

    /// <summary>Looks once.</summary>
    /// <param name="others">What each other watch of this agent has taken for its own command, 0 for one that has none yet.</param>
    /// <returns>Whether to look again.</returns>
    public bool Look(IReadOnlyCollection<int> others)
    {
        ArgumentNullException.ThrowIfNull(others);

        if (list() is not { } listed)
        {
            return false;
        }

        // An id that is gone may be given to something new.
        _before.IntersectWith(listed.Select(process => process.Id));

        if (_command != 0 && !listed.Any(process => process.Id == _command))
        {
            if (_seen >= LooksToCount)
            {
                _ = Interlocked.Exchange(ref _now, long.MaxValue);

                return false;
            }

            // Too short to be worth learning from, and as likely one of the runner's own hooks: the command may be still to come.
            _its.Clear();
            (_command, _seen) = (0, 0);
            _ = Interlocked.Exchange(ref _most, 0);
            _ = Interlocked.Exchange(ref _now, 0);
        }

        if (_command == 0 && !Find(listed, others))
        {
            return ++_looks < LooksToAppear;
        }

        _its.IntersectWith(listed.Select(process => process.Id));

        var since = listed.Where(process => !_before.Contains(process.Id)).ToList();

        foreach (var root in _its.ToList())
        {
            _its.UnionWith(ProcessTree.Under(since, root));
        }

        var now = _its.Sum(reserved);
        _ = Interlocked.Exchange(ref _now, now);
        _ = Interlocked.Exchange(ref _most, Math.Max(_most, now));
        _seen++;

        return true;
    }

    /// <summary>The process it took for its command, or 0.</summary>
    public int Command => _command;

    // An agent installed as a script runs under a shell that started only it, beside the console's own process
    // that Windows puts there. Where some other program stands between, nothing is found and the first guess stands.
    private static int Runner(IReadOnlyList<ListedProcess> listed, int agent)
    {
        var seen = new HashSet<int>();

        while (seen.Add(agent)
            && Shells.Any(shell => Called(listed.FirstOrDefault(process => process.Id == agent), shell))
            && listed.Where(process => process.Parent == agent && process.Id != agent && !Called(process, "conhost")).ToList() is [var only])
        {
            agent = only.Id;
        }

        return agent;
    }

    private static bool Called(ListedProcess process, string name) =>
        string.Equals(Path.GetFileNameWithoutExtension(process.Name), name, StringComparison.OrdinalIgnoreCase);

    // The new ones the agent started itself: whatever those started is theirs.
    private bool Find(IReadOnlyList<ListedProcess> listed, IReadOnlyCollection<int> others)
    {
        var under = ProcessTree.Under([.. listed.Where(process => !_unclear.Contains(process.Id))], _agent).ToHashSet();
        var tops = listed
            .Where(process => under.Contains(process.Id) && !_before.Contains(process.Id) && !others.Contains(process.Id)
                && process.Parent == _runner)
            .Select(process => process.Id)
            .Distinct()
            .ToList();

        // While another watch has none either, a new one may be the command of either, now and later: neither takes it.
        if (others.Contains(0))
        {
            _unclear.UnionWith(tops);

            return false;
        }

        // With two there, one of them may be gone at the next look.
        if (tops.Count != 1)
        {
            return false;
        }

        _command = tops[0];
        _ = _its.Add(_command);

        return true;
    }
}
