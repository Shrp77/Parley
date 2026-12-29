using System.Globalization;
using Parley.Core;
using Wire = Parley.Transport;

namespace Parley.Client;

/// <summary>Reads what a node said of its computer's memory (SPEC.md §11.6).</summary>
/// <remarks>
/// The names come from programs and files on another computer, and the amounts from whatever answered there. So a name is cut and made
/// plain, and an amount or a time that no computer has is not let through to be drawn.
/// </remarks>
internal static class MemoryAnswer
{
    // A PiB: far more than any computer has, and far from where sums of a few overflow.
    private const long Most = 1L << 50;

    private const int LongestName = 200, MostRuns = 1000;

    /// <summary>Reads a report.</summary>
    /// <param name="said">What was said, or null.</param>
    /// <returns>The report, or null when nothing was said or it has no time.</returns>
    public static MemoryReport? Read(Wire.MemoryReport? said) => said is null || Time(said.AtUtc) is not { } at
        ? null
        : new MemoryReport(
            at,
            said.Count switch
            {
                Wire.MemoryCount.Promised => MemoryCount.Promised,
                Wire.MemoryCount.AvailableAndSwap => MemoryCount.AvailableAndSwap,
                _ => MemoryCount.NotRead,
            },
            Amount(said.LimitBytes),
            Amount(said.LeftBytes),
            Amount(said.SetAsideBytes),
            Amount(said.RamBytes),
            Amount(said.AvailableBytes),
            Amount(said.HoldBelowBytes),
            Amount(said.ReleaseAtBytes),
            Amount(said.GuessBytes),
            Times(said.RunsNeeded))
        {
            Waiting =
            [
                .. said.Waiting.Where(one => Time(one.SinceUtc) is not null).Select(one => new MemoryWaiter(
                    one.Agent, Time(one.SinceUtc)!.Value, Amount(one.NeedsBytes), Name(one.Kind), Amount(one.ExpectsBytes), one.Learnt, one.Command)),
            ],
            Holders = [.. said.Holders.Select(one => new MemoryHolder(Name(one.Program), Times(one.Processes), Amount(one.Bytes), one.OfAnAgent))],
            Points =
            [
                .. said.Points.Where(one => Time(one.AtUtc) is not null)
                    .Select(one => new MemoryPoint(Time(one.AtUtc)!.Value, Amount(one.LeftBytes), Amount(one.AvailableBytes), one.Held)),
            ],
            Kinds = [.. said.Kinds.Select(one => new MemoryKind(Name(one.Kind), Name(one.Repository), Amount(one.SetsAsideBytes), Times(one.Runs), one.Known))],
        };

    private static long Amount(long bytes) => Math.Clamp(bytes, 0, Most);

    private static int Times(int count) => Math.Clamp(count, 0, MostRuns);

    private static string Name(string said) => HistoryText.Neutralised(HistoryText.Cut(said, LongestName));

    // Within a year or so of the ends of what a date can hold, taking a day off it or showing it in the person's zone would fail.
    private static DateTimeOffset? Time(string said) =>
        DateTimeOffset.TryParse(said, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) && at.Year is > 2000 and < 9000 ? at : null;
}
