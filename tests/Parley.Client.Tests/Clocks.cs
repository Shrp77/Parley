using Parley.Client.Rendering;

namespace Parley.Client.Tests;

/// <summary>Two people's clocks, described as their browsers describe them.</summary>
internal static class Clocks
{
    /// <summary>How a browser set to US English writes a time.</summary>
    public static ClockWords American { get; } = new(
        "h:mm:ss tt", "h:mm tt", "dddd, MMMM d, yyyy", "MMM d", "MMM d, yyyy", "MMM d, h:mm tt", "MMM d, yyyy, h:mm tt", "M/d/yyyy");

    /// <summary>Los Angeles in 2026, in US English.</summary>
    public static PersonClock LosAngeles { get; } = PersonClock.In(
        [
            new ClockSpan(DateTimeOffset.UnixEpoch, TimeSpan.FromHours(-8), "Pacific Standard Time", "PST"),
            new ClockSpan(new DateTimeOffset(2026, 3, 8, 10, 0, 0, TimeSpan.Zero), TimeSpan.FromHours(-7), "Pacific Daylight Time", "PDT"),
            new ClockSpan(new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero), TimeSpan.FromHours(-8), "Pacific Standard Time", "PST")
        ],
        ClockForm.From(American)!);
}
