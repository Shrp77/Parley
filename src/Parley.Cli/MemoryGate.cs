using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using Parley.Core;
using Parley.Headless;

namespace Parley.Cli;

/// <summary>Holds this machine's starts and turns while memory is low, and lets them through one at a time.</summary>
/// <remarks>
/// <para>
/// <b>One for each table of running agents</b>, so one for the machine: every project this process hosts shares that table, and
/// two queues would each let work through on the same free memory.
/// </para>
/// <para>
/// <b>Nothing is lost if the process ends.</b> What waits is work the store still holds, and the broker asks for it again when
/// it next starts (SPEC.md §14). A start a person asked for with nothing waiting is the exception.
/// </para>
/// </remarks>
internal sealed class MemoryGate
{
    private static readonly ConditionalWeakTable<ConcurrentDictionary<AgentIdentity, ResidentAgent>, MemoryGate> Gates = [];

    private readonly WorkQueue _queue;
    private readonly Lock _releasing = new();
    private bool _runs;

    private MemoryGate() => _queue = new WorkQueue(() => Read(), TimeProvider.System);

    /// <summary>How a new gate reads memory. Tests replace it, or their results would depend on the machine they run on.</summary>
    internal static Func<MachineMemory?> ReadByDefault { get; set; } = MachineMemory.Read;

    /// <summary>How this gate reads memory.</summary>
    internal Func<MachineMemory?> Read { get; set; } = ReadByDefault;

    /// <summary>How often a queue with work in it looks for room.</summary>
    internal TimeSpan Every { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>What waits, in the order it will go.</summary>
    internal IReadOnlyList<WaitingWork> Waiting => _queue.Waiting;

    /// <summary>The gate for a table of running agents.</summary>
    /// <param name="residents">The table.</param>
    /// <returns>Its gate.</returns>
    internal static MemoryGate For(ConcurrentDictionary<AgentIdentity, ResidentAgent> residents) =>
        Gates.GetValue(residents, static _ => new MemoryGate());

    /// <summary>Does work now if there is room, and otherwise when there is.</summary>
    /// <param name="agent">The agent it is for.</param>
    /// <param name="project">The project that asked, or null.</param>
    /// <param name="person">Whether a person asked.</param>
    /// <param name="go">The work.</param>
    /// <param name="output">Where to report.</param>
    /// <param name="cancellationToken">Ends with the node.</param>
    /// <returns>A task that completes once it is done or queued.</returns>
    internal async Task PassAsync(
        string agent, string? project, bool person, Func<Task> go, TextWriter output, CancellationToken cancellationToken)
    {
        var key = Key(agent, project);
        var waited = _queue.Waiting.Any(work => work.Key == key);

        if (await _queue.AskAsync(key, person, go).ConfigureAwait(false) || waited)
        {
            return;
        }

        await output.WriteLineAsync($"  {Inert.Line(agent)}: waiting for memory. {Said()}").ConfigureAwait(false);

        lock (_releasing)
        {
            if (_runs)
            {
                return;
            }

            _runs = true;
        }

        _ = ReleaseAsync(output, cancellationToken);
    }

    /// <summary>Takes an agent's waiting work out, as a stop or a freeze of it does.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="project">The project that asked, or null.</param>
    internal void Remove(string agent, string? project) => _ = _queue.Remove(Key(agent, project));

    private static string Key(string agent, string? project) => $"{project}/{agent}";

    private string Said()
    {
        if (Read() is not { } memory)
        {
            return string.Empty;
        }

        static string Gigabytes(long bytes) => (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture);

        return $"{Gigabytes(memory.FreeBytes)} GB is free, and it goes on at {Gigabytes(MemoryLimits.For(memory.TotalBytes).ReleaseAt)} GB.";
    }

    private async Task ReleaseAsync(TextWriter output, CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                await Task.Delay(Every, cancellationToken).ConfigureAwait(false);

                if (await _queue.ReleaseAsync().ConfigureAwait(false) is { } went)
                {
                    await output.WriteLineAsync($"  {Inert.Line(went.Key[(went.Key.IndexOf('/', StringComparison.Ordinal) + 1)..])}: there is memory again, so it goes on.")
                        .ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The node is stopping: the broker asks again for what waited when it next starts.
                lock (_releasing)
                {
                    _runs = false;
                }

                return;
            }
#pragma warning disable CA1031 // One piece of work that fails must not leave the rest waiting for ever.
            catch (Exception failed)
            {
                try
                {
                    await output.WriteLineAsync($"  work that waited for memory failed: {Inert.Line(failed.Message)}").ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Nowhere to say it.
                }
            }
#pragma warning restore CA1031

            lock (_releasing)
            {
                if (_queue.Waiting.Count == 0)
                {
                    _runs = false;

                    return;
                }
            }
        }
    }
}
