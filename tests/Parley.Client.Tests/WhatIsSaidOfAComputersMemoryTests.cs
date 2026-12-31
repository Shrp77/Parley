using Parley.Client.Rendering;
using Parley.Client.Views;
using Parley.Core;
using Xunit;

namespace Parley.Client.Tests;

/// <summary>What every surface says of a computer's memory adds up, and claims nothing that was not read (feature 081).</summary>
[Unit]
public sealed class WhatIsSaidOfAComputersMemoryTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_parts_of_windows_memory_add_up_to_the_whole_and_to_what_task_manager_says()
    {
        var parts = MemoryWords.Parts(Windows());

        Assert.Equal(["In use 36.1 GB", "Reserved, not in use 17.9 GB", "Left to reserve 7.6 GB"], parts.Select(part => $"{part.Name} {part.Amount}"));
        Assert.True(MemoryWords.AddsUpToAvailable(Windows()));
        Assert.Contains("Committed: 54.0/61.6 GB", MemoryWords.Differs(Windows())!.Value.Says, StringComparison.Ordinal);
    }

    [Fact]
    public void With_a_page_file_the_parts_add_up_to_the_limit_and_nothing_claims_to_add_up_to_available()
    {
        var report = Windows() with { LimitBytes = Tenths(900), LeftBytes = Tenths(360) };

        Assert.Equal(900, MemoryWords.Parts(report).Sum(part => part.Tenths));
        Assert.False(MemoryWords.AddsUpToAvailable(report));
    }

    [Fact]
    public void What_is_set_aside_is_a_part_of_its_own_and_is_not_said_to_be_reserved()
    {
        var report = Windows() with { LeftBytes = Tenths(46), SetAsideBytes = Tenths(30) };
        var parts = MemoryWords.Parts(report);

        Assert.Equal(30, parts.Single(part => part.Kind == MemoryPartKind.SetAside).Tenths);
        Assert.Equal(616, parts.Sum(part => part.Tenths));
        Assert.Contains("Committed: 54.0/61.6 GB", MemoryWords.Differs(report)!.Value.Says, StringComparison.Ordinal);
        Assert.StartsWith("3.0 GB is set aside", MemoryWords.SetAside(report), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(112, 0)]
    [InlineData(82, 30)]
    [InlineData(12, 100)]
    public void The_parts_of_linux_memory_add_up_to_what_there_is_and_what_is_left(int left, int aside)
    {
        var report = Linux() with { LeftBytes = Tenths(left), SetAsideBytes = Tenths(aside) };
        var parts = MemoryWords.Parts(report);

        // 23.0 in use, and what is left with what is set aside: used swap is not a part.
        Assert.Equal(230 + 112, parts.Sum(part => part.Tenths));
        Assert.Equal(aside, parts.Where(part => part.Kind == MemoryPartKind.SetAside).Sum(part => part.Tenths));
        Assert.All(parts, part => Assert.True(part.Tenths > 0));
        Assert.Contains("8.2 + 3.0 GB", MemoryWords.Differs(report)!.Value.Says, StringComparison.Ordinal);
    }

    [Fact]
    public void The_lead_says_when_the_first_goes_on_and_whether_new_work_would_wait()
    {
        Assert.Equal("Nothing waits. New work starts at once.", MemoryWords.Lead(On(Windows())));
        Assert.Equal(
            "Nothing waits, but new work would: less than 6.2 GB is left.",
            MemoryWords.Lead(On(Windows() with { LeftBytes = Tenths(50) })));
        Assert.Equal("1 piece of work waits. It goes on by itself when 7.7 GB is left.", MemoryWords.Lead(On(Windows(), Waiter(77))));
        Assert.Equal(
            "2 pieces of work wait. The first goes on by itself when 7.7 GB is left.",
            MemoryWords.Lead(On(Windows(), Waiter(77), Waiter(90))));
        Assert.Equal("1 piece of work waits. It goes on in a moment.", MemoryWords.Lead(On(Windows(), Waiter(70))));
    }

    [Fact]
    public void Where_nothing_is_held_or_read_it_says_so()
    {
        Assert.Equal("Work is never held here", MemoryWords.State(On(Windows() with { HoldBelowBytes = 0, LeftBytes = 0 })));
        Assert.Equal("Work is never held here", MemoryWords.State(On(Windows() with { Count = MemoryCount.NotRead })));
        Assert.Empty(MemoryWords.Parts(Windows() with { Count = MemoryCount.NotRead }));
        Assert.Equal("not connected", new Computer("laptop", ["storefront"], null, []).Standing);
    }

    [Fact]
    public void Programs_that_are_one_thing_to_a_person_are_one_and_the_rest_is_what_was_not_shown()
    {
        MemoryHolder[] holders =
        [
            new("dotnet", 6, Tenths(15), OfAnAgent: true), new("VBCSCompiler", 1, Tenths(10), OfAnAgent: false), new("orders-tool", 1, Tenths(40), OfAnAgent: false),
        ];
        var programs = MemoryWords.Programs(holders);

        Assert.Equal([("orders-tool", Tenths(40)), (".NET build tools", Tenths(25))], programs.Select(program => (program.Name, program.Bytes)));
        Assert.Equal("Some started by Parley’s agents", programs[1].Says);
        Assert.StartsWith("The other 47.5 GB is", MemoryWords.Others(Windows(), programs), StringComparison.Ordinal);
        Assert.Null(MemoryWords.Others(Linux(), programs));
    }

    [Fact]
    public void The_one_shown_is_the_one_asked_for_else_where_work_has_waited_longest_else_this_one()
    {
        var idle = On(Windows()) with { Name = "alpha" };
        var early = On(Windows(), Waiter(77, minutes: 9)) with { Name = "early" };
        var late = On(Windows(), Waiter(77, minutes: 2)) with { Name = "late" };
        var here = On(Windows()) with { Name = "here" };

        Assert.Equal("alpha", Computers.Shown([idle, late, early, here], "ALPHA", "here")!.Name);
        Assert.Equal("early", Computers.Shown([idle, late, early, here], "gone", "here")!.Name);
        Assert.Equal("here", Computers.Shown([idle, here], null, "here")!.Name);
        Assert.Equal("alpha", Computers.Shown([idle], null, "here")!.Name);
        Assert.Null(Computers.Shown([], null, "here"));
    }

    [Fact]
    public void In_words_alone_it_says_the_same_amounts_and_what_waits()
    {
        var waits = Waiter(77, minutes: 9);
        var computer = On(Windows()) with { Waiting = [new WorkWaiting(waits, "storefront", AgentName.Create("orders@devbox")), new WorkWaiting(waits with { Agent = "" }, null, null)] };
        var lines = MemoryWords.Lines(computer, At, PersonClock.Utc);

        Assert.Equal("7.6 GB is left for new work, of 61.6 GB.", lines[0]);
        Assert.Contains("New work waits when less than 6.2 GB is left. Work that Parley has measured can wait at another amount.", lines);
        Assert.Contains("In use 36.1 GB; reserved, not in use 17.9 GB; left to reserve 7.6 GB.", lines);
        Assert.StartsWith("1. orders in storefront: dotnet test, since ", lines[^2], StringComparison.Ordinal);
        Assert.EndsWith("Usually takes 3.1 GB.", lines[^2], StringComparison.Ordinal);
        Assert.StartsWith("2. Work of a project not known here: ", lines[^1], StringComparison.Ordinal);
        Assert.Equal(["laptop is not connected, so its memory can’t be read. Start Parley there."], MemoryWords.Lines(new Computer("laptop", [], null, [])));
    }

    private static long Tenths(int tenths) => tenths * (1L << 30) / 10;

    private static Computer On(MemoryReport report, params MemoryWaiter[] waiting) =>
        new("devbox", ["storefront"], report with { Waiting = waiting }, [.. waiting.Select(waiter => new WorkWaiting(waiter, null, null))]);

    private static MemoryWaiter Waiter(int needs, int minutes = 1) =>
        new("orders@devbox", At.AddMinutes(-minutes), Tenths(needs), "dotnet test", Tenths(31), Learnt: true, Command: true);

    private static MemoryReport Windows() => new(
        At, MemoryCount.Promised, Tenths(616), Tenths(76), 0, Tenths(616), Tenths(255), Tenths(62), Tenths(77), Tenths(30), 3);

    private static MemoryReport Linux() => new(
        At, MemoryCount.AvailableAndSwap, Tenths(362), Tenths(112), 0, Tenths(312), Tenths(82), Tenths(40), Tenths(55), Tenths(30), 3);
}
