using System.Diagnostics;
using Xunit;

namespace Parley.Headless.Tests;

/// <summary>What a process and all it started have reserved, and what was learnt of it, kept on disk (feature 081).</summary>
[Integration]
public sealed class ProcessTreeTests
{
    [Fact]
    public void A_process_is_found_with_all_it_started_and_each_is_taken_once()
    {
        // An id is given again once its process has ended, so a parent may stand below its own child.
        ListedProcess[] listed = [new(1, 0, "init"), new(5, 1, "agent"), new(6, 5, "sh"), new(7, 6, "dotnet"), new(8, 1, "other"), new(5, 7, "again")];

        Assert.Equal([5, 6, 7], ProcessTree.Under(listed, 5));
        Assert.Equal([42], ProcessTree.Under(listed, 42));
    }

    [Theory]
    [InlineData("812 (dotnet) S 700 812 700 0", 812, 700, "dotnet")]
    [InlineData("813 (a (b) c) R 812 1", 813, 812, "a (b) c")]
    public void Linux_names_a_process_that_may_hold_spaces_and_brackets(string stat, int id, int parent, string name) =>
        Assert.Equal(new ListedProcess(id, parent, name), ProcessTree.ParseStat(stat));

    [Theory]
    [InlineData("")]
    [InlineData("812 dotnet S 700")]
    [InlineData("812 (dotnet)")]
    [InlineData("x (dotnet) S 700")]
    public void What_is_no_process_is_none(string stat) => Assert.Null(ProcessTree.ParseStat(stat));

    [Fact]
    public void Linux_counts_what_no_file_is_behind_and_what_is_swapped_out() =>
        Assert.Equal(3072 * 1024L, ProcessTree.ParseStatus(["Name:\tx", "VmRSS:\t9000 kB", "RssAnon:\t    2048 kB", "RssFile:\t7000 kB", "VmSwap:\t1024 kB"]));

    [Fact]
    public void This_process_is_listed_and_what_it_reserves_is_seen()
    {
        if (ProcessTree.List() is not { } listed)
        {
            Assert.Skip("processes cannot be listed on this system.");

            return;
        }

        Assert.Contains(listed, process => process.Id == Environment.ProcessId);

        var before = ProcessTree.Reserved(Environment.ProcessId);
        var held = new byte[200 << 20];
        Array.Fill(held, (byte)1);

        // Other tests run beside this one and may give some back, so not the whole of it.
        Assert.InRange(ProcessTree.Reserved(Environment.ProcessId) - before, 120L << 20, 2L << 30);
        GC.KeepAlive(held);

        Assert.Equal(0, ProcessTree.Reserved(int.MaxValue - 7));
    }

    [Fact]
    public void Looking_costs_little_enough_to_do_every_second()
    {
        _ = ProcessTree.List();
        var clock = Stopwatch.StartNew();

        for (var i = 0; i < 10; i++)
        {
            foreach (var id in ProcessTree.Under(ProcessTree.List() ?? [], Environment.ProcessId))
            {
                _ = ProcessTree.Reserved(id);
            }
        }

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"ten looks took {clock.Elapsed}");
    }

    [Fact]
    public void What_was_learnt_is_there_after_a_restart_and_a_broken_file_starts_it_again()
    {
        var folder = Directory.CreateTempSubdirectory("parley-learnt-");

        try
        {
            var path = Path.Combine(folder.FullName, "memory-use.json");
            var first = new LearntMemory(path);
            first.Ran("dotnet test", "orders", 1L << 30);
            first.Ran("dotnet test", "orders", 2L << 30);

            var again = new LearntMemory(path);
            Assert.Null(again.Problem);
            Assert.Equal([1L << 30, 2L << 30], Assert.Single(again.Kinds).Runs);

            File.WriteAllText(path, "[{ \"Kind\": ");
            var broken = new LearntMemory(path);
            Assert.NotNull(broken.Problem);
            Assert.Empty(broken.Kinds);

            broken.Ran("go test", "orders", 1L << 30);
            Assert.Null(broken.Problem);
            Assert.Equal("go test", Assert.Single(new LearntMemory(path).Kinds).Kind);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
