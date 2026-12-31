using Parley.Core;
using Xunit;

namespace Parley.Headless.Tests;

/// <summary>What a person sees of the last hour, and of the programs that hold the memory (feature 081).</summary>
[Unit]
public sealed class MemoryHistoryTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);

    private readonly MemoryHistory _history = new();

    private void Read(int seconds, long left, bool held = false) => _history.Add(new MemoryPoint(T0.AddSeconds(seconds), left, left * 2, held));

    [Fact]
    public void Only_what_was_read_in_the_time_asked_for_is_given_oldest_first()
    {
        Read(0, 10);
        Read(1800, 20);
        Read(4000, 30);

        Assert.Equal([20L, 30L], _history.Over(T0.AddSeconds(4000), TimeSpan.FromHours(1), 100).Select(point => point.LeftBytes));
        Assert.Empty(_history.Over(T0.AddDays(3), TimeSpan.FromHours(1), 100));
    }

    [Fact]
    public void Readings_are_given_by_when_they_were_read_though_the_clock_was_set_back()
    {
        Read(600, 10);
        Read(300, 20);
        Read(630, 30);

        Assert.Equal([20L, 10L, 30L], _history.Over(T0.AddSeconds(700), TimeSpan.FromHours(1), 100).Select(point => point.LeftBytes));
    }

    [Fact]
    public void A_short_low_and_a_short_wait_are_never_lost_between_two_points()
    {
        for (var at = 0; at < 120; at++)
        {
            Read(at * 30, at == 61 ? 3 : 50, held: at == 62);
        }

        var given = _history.Over(T0.AddSeconds(119 * 30), TimeSpan.FromHours(1), 10);

        Assert.Equal(10, given.Count);
        Assert.Equal(3, given.Min(point => point.LeftBytes));
        Assert.Single(given, point => point.Held);
        Assert.Equal(given.OrderBy(point => point.At), given);
    }

    [Fact]
    public void A_day_is_kept_and_no_more_whatever_the_clock_does()
    {
        for (var at = 0; at < 4000; at++)
        {
            Read(at * 30, at + 1);
        }

        // The clock is set back a week and goes on.
        for (var at = 0; at < 4000; at++)
        {
            Read((at * 30) - (7 * 24 * 3600), 5);
        }

        var kept = _history.Over(T0.AddYears(1), TimeSpan.FromDays(3650), 100_000);

        Assert.InRange(kept.Count, 1, (int)(MemoryHistory.Kept / MemoryHistory.Every));
    }

    [Fact]
    public void The_programs_that_hold_the_most_are_given_by_name_with_an_agents_own_apart()
    {
        ListedProcess[] listed =
        [
            new(1, 0, "browser.exe"), new(2, 1, "Browser.exe"),
            new(10, 0, "claude.exe"), new(11, 10, "dotnet.exe"), new(12, 11, "dotnet.exe"),
            new(20, 0, "dotnet.exe"), new(30, 0, "idle"),
        ];
        var reserved = new Dictionary<int, long> { [1] = 100, [2] = 50, [10] = 30, [11] = 20, [12] = 25, [20] = 40 };

        var largest = MemoryHolders.Largest(listed, id => reserved.GetValueOrDefault(id), [10]);

        Assert.Equal(
            [
                new MemoryHolder("browser", 2, 150, false),
                new MemoryHolder("dotnet", 2, 45, true),
                new MemoryHolder("dotnet", 1, 40, false),
                new MemoryHolder("claude", 1, 30, true),
            ],
            largest);
    }

    [Fact]
    public void A_programs_name_is_one_plain_line_and_the_list_is_short()
    {
        var listed = Enumerable.Range(1, 50).Select(id => new ListedProcess(id, 0, $"p{id}{(char)0x1B}[2J{(char)0x202E}" + new string('x', 300))).ToList();

        var largest = MemoryHolders.Largest(listed, id => id, []);

        Assert.Equal(MemoryHolders.Most, largest.Count);
        Assert.All(largest, holder => Assert.False(PrintableLine.TryFindBreak(holder.Program, out _, out _)));
        Assert.All(largest, holder => Assert.True(holder.Program.Length <= MemoryHolders.LongestName));
        Assert.Empty(MemoryHolders.Largest(null, _ => 1, []));
    }
}
