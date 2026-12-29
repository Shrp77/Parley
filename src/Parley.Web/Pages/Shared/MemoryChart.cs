using System.Globalization;
using Parley.Client.Rendering;
using Parley.Client.Views;
using Parley.Core;

namespace Parley.Web.Pages.Shared;

/// <summary>A computer's memory over time, laid out in percentages of the plot, so one drawing fits every width.</summary>
/// <remarks>A time that nobody read is a gap. A line across it would say something that is not known.</remarks>
public sealed class MemoryChart
{
    /// <summary>How high the plot is drawn, in pixels, which is what keeps the names at its side apart.</summary>
    public const int Height = 190;

    private const int NameLine = 18;

    private static readonly long[] Steps = [1, 2, 5, 10, 20, 50, 100, 200, 500, 1000];

    private readonly DateTimeOffset _from;
    private readonly TimeSpan _over;

    /// <summary>Lays it out.</summary>
    /// <param name="report">The reading.</param>
    /// <param name="over">How far back it goes.</param>
    /// <param name="waitsNow">Whether work waits as it is read, so that the last hold has not ended.</param>
    public MemoryChart(MemoryReport report, TimeSpan over, bool waitsNow)
    {
        ArgumentNullException.ThrowIfNull(report);

        _over = over;
        _from = report.At - over;

        var points = report.Points.Where(point => point.At >= _from && point.At <= report.At).ToList();
        var most = Math.Max(1L << 30, points.Select(point => Math.Max(point.LeftBytes, point.AvailableBytes)).Append(report.HoldBelowBytes).Max());
        var step = Steps.FirstOrDefault(each => most <= each * 4L << 30, (most >> 32) + 1);

        Top = (long)Math.Ceiling(most / (double)(step << 30)) * step;
        Lines = [.. Enumerable.Range(0, (int)(Top / step) + 1).Select(at => (Label: (at * step).ToString(CultureInfo.InvariantCulture), Y: Y((at * step) << 30)))];
        Rows = [.. points.Select(point => (point, X(point.At)))];

        // One point may stand for a part of the time, and two that follow each other lie under two such parts apart. Never less than a
        // little over three readings of a node.
        var gap = TimeSpan.FromTicks(Math.Max(TimeSpan.FromSeconds(100).Ticks, over.Ticks / 180 * 2));
        List<List<MemoryPoint>> runs = [];

        foreach (var point in points)
        {
            if (runs.Count == 0 || point.At - runs[^1][^1].At > gap)
            {
                runs.Add([]);
            }

            runs[^1].Add(point);
        }

        Left = [.. runs.Select(run => Line(run, point => point.LeftBytes))];
        Available = [.. runs.Select(run => Line(run, point => point.AvailableBytes))];

        // Only where there is as much to promise as there is RAM is what lies between the two reserved and not used.
        Between = MemoryWords.LimitIsRam(report)
            ? [.. runs.Where(run => run.Count > 1).Select(run => $"{Line(run, point => Math.Max(point.LeftBytes, point.AvailableBytes))} {Line([.. Enumerable.Reverse(run)], point => point.LeftBytes)}")]
            : [];
        Holds = [.. runs.SelectMany((run, at) => Held(run, waitsNow && at == runs.Count - 1))];
        HoldY = report.HoldBelowBytes > 0 ? Y(report.HoldBelowBytes) : null;
        Times = [.. Enumerable.Range(0, 5).Select(quarter => (
            quarter == 4 ? "Now" : LocalTime.ShortClock(_from + (over * quarter / 4)), quarter * 25))];
        Names = Side(report);
    }

    /// <summary>The GB at the top.</summary>
    public long Top { get; }

    /// <summary>The lines across, with what stands beside each.</summary>
    public IReadOnlyList<(string Label, double Y)> Lines { get; }

    /// <summary>What is left, a line for each unbroken time, as the points of an SVG in 0 to 100.</summary>
    public IReadOnlyList<string> Left { get; }

    /// <summary>What the system's own tools show as available, likewise.</summary>
    public IReadOnlyList<string> Available { get; }

    /// <summary>The areas between the two where that is what is reserved and not used.</summary>
    public IReadOnlyList<string> Between { get; }

    /// <summary>When work was held: where, how wide and what is said over it, empty where that has no room.</summary>
    public IReadOnlyList<(double X, double Width, string Says)> Holds { get; }

    /// <summary>The line under which new work waits, or null where nothing is held.</summary>
    public double? HoldY { get; }

    /// <summary>The times under it.</summary>
    public IReadOnlyList<(string Says, int X)> Times { get; }

    /// <summary>The names at the right end of the lines, in pixels from the top.</summary>
    public IReadOnlyList<(string Name, string Under, int Y)> Names { get; }

    /// <summary>Every reading, the oldest first, and where it stands.</summary>
    public IReadOnlyList<(MemoryPoint Point, double X)> Rows { get; }

    /// <summary>A number as a style or a drawing takes it, whatever the person's own way of writing one.</summary>
    /// <param name="value">The number.</param>
    /// <returns>With a full stop.</returns>
    public static string N(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>The whole of it in words, for whoever does not see it.</summary>
    /// <param name="report">The reading.</param>
    /// <returns>A few sentences.</returns>
    public string Says(MemoryReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (Rows.Count == 0)
        {
            return "Nothing was read in this time.";
        }

        var lowest = Rows.MinBy(row => row.Point.LeftBytes).Point;
        var held = Holds.Count switch { 0 => "No work was held.", 1 => "Work was held once.", var times => $"Work was held {times} times." };

        return $"Left for new work: now {MemoryWords.Amount(report.LeftBytes)}, and the least was {MemoryWords.Amount(lowest.LeftBytes)} at {LocalTime.ShortMoment(lowest.At)}. {held}";
    }

    private double X(DateTimeOffset at) => Math.Clamp((at - _from) / _over * 100, 0, 100);

    private double Y(long bytes) => 100 - Math.Clamp(bytes / (double)(Top << 30) * 100, 0, 100);

    private string Line(IReadOnlyList<MemoryPoint> run, Func<MemoryPoint, long> of)
    {
        // A lone reading is drawn as a short dash, or it would not be seen.
        var points = run.Select(point => (X: X(point.At), Y: Y(of(point)))).ToList();

        return string.Join(' ', (points.Count == 1 ? [(points[0].X - 0.3, points[0].Y), points[0]] : points).Select(point => $"{N(point.Item1)},{N(point.Item2)}"));
    }

    private IEnumerable<(double X, double Width, string Says)> Held(List<MemoryPoint> run, bool last)
    {
        for (var at = 0; at < run.Count; at++)
        {
            if (!run[at].Held)
            {
                continue;
            }

            var from = at;

            while (at + 1 < run.Count && run[at + 1].Held)
            {
                at++;
            }

            var still = last && at == run.Count - 1;
            var until = still ? _from + _over : run[Math.Min(at + 1, run.Count - 1)].At;
            var (x, width) = (X(run[from].At), Math.Max(0.4, X(until) - X(run[from].At)));
            var minutes = Math.Max(1, (int)Math.Round((until - run[from].At).TotalMinutes));

            yield return (x, width, width < 12 ? string.Empty
                : still ? $"Held since {LocalTime.ShortClock(run[from].At)}"
                : minutes < 60 ? $"Held {minutes} min"
                : $"Held {minutes / 60} h {minutes % 60} min");
        }
    }

    private List<(string Name, string Under, int Y)> Side(MemoryReport report)
    {
        List<(string Name, string Under, double Y)> names =
        [
            ($"Available, {MemoryWords.Amount(report.AvailableBytes)}", report.Count == MemoryCount.Promised ? "as in Task Manager" : string.Empty, Y(report.AvailableBytes)),
            ($"Left for new work, {MemoryWords.Amount(report.LeftBytes)}", string.Empty, Y(report.LeftBytes)),
        ];

        if (HoldY is { } hold)
        {
            names.Add((string.Empty, $"New work waits, {MemoryWords.Amount(report.HoldBelowBytes)}", hold));
        }

        // Each beside its own line where there is room, and under the one above it where there is not.
        List<(string Name, string Under, int Y)> placed = [];
        var free = -NameLine / 2;

        foreach (var name in names.OrderBy(name => name.Y))
        {
            var at = Math.Max(free, (int)(name.Y / 100 * Height) - (NameLine / 2));

            placed.Add((name.Name, name.Under, at));
            free = at + (NameLine * ((name.Name.Length > 0 ? 1 : 0) + (name.Under.Length > 0 ? 1 : 0))) + 2;
        }

        // Whatever that pushed past the foot goes up again.
        var foot = Height + (NameLine / 2);

        for (var at = placed.Count - 1; at >= 0; at--)
        {
            var (name, under, y) = placed[at];
            var high = NameLine * ((name.Length > 0 ? 1 : 0) + (under.Length > 0 ? 1 : 0));

            y = Math.Min(y, foot - high);
            placed[at] = (name, under, y);
            foot = y - 2;
        }

        return placed;
    }
}
