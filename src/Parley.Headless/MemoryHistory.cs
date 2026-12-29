using Parley.Core;

namespace Parley.Headless;

/// <summary>This machine's memory over the last day, kept only while the node runs (feature 081).</summary>
/// <remarks>Never stored: it is there to explain a wait, and says nothing worth keeping once the node has gone.</remarks>
public sealed class MemoryHistory
{
    /// <summary>How long a reading is kept.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromDays(1);

    /// <summary>How often one is taken.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(30);

    private readonly Lock _gate = new();
    private readonly Queue<MemoryPoint> _points = new();

    /// <summary>Takes in a reading.</summary>
    /// <param name="point">The reading.</param>
    public void Add(MemoryPoint point)
    {
        ArgumentNullException.ThrowIfNull(point);

        lock (_gate)
        {
            _points.Enqueue(point);

            // By count as well: a clock that is set back must not let it grow.
            while (_points.Count > Kept / Every || _points.Peek().At <= point.At - Kept)
            {
                _ = _points.Dequeue();
            }
        }
    }

    /// <summary>The readings of a time that ends now.</summary>
    /// <param name="now">Now.</param>
    /// <param name="span">How far back.</param>
    /// <param name="most">The most to give. Where there are more, each stands for several.</param>
    /// <returns>The readings, the oldest first.</returns>
    /// <remarks>One that stands for several is the one with the least left, and says work was held when it was in any of them: a short
    /// wait is what the person looks for, and must not fall between two points.</remarks>
    public IReadOnlyList<MemoryPoint> Over(DateTimeOffset now, TimeSpan span, int most)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(most, 1);

        List<MemoryPoint> within;

        lock (_gate)
        {
            // By when they were read, which is not the order they came in once a clock was set back.
            within = [.. _points.Where(point => point.At > now - span && point.At <= now).OrderBy(point => point.At)];
        }

        if (within.Count <= most)
        {
            return within;
        }

        var each = span / most;

        return
        [
            .. within
                .GroupBy(point => (int)Math.Min(most - 1, (point.At - (now - span)) / each))
                .OrderBy(group => group.Key)
                .Select(group => group.MinBy(point => point.LeftBytes)! with { Held = group.Any(point => point.Held) }),
        ];
    }
}
