using Xunit;

namespace Parley.Core.Tests;

/// <summary>How a to-do's group is written and read, and what a Result's lines are held to (SPEC.md §5.3).</summary>
[Unit]
public sealed class ResultTodosTests
{
    [Fact]
    public void A_group_names_the_exchange_whose_result_handed_it_over()
    {
        Assert.Equal("todo-47", ResultTodos.GroupFor(47));
        Assert.Equal(47L, ResultTodos.RaisedBy("todo-47"));
        Assert.True(ResultTodos.IsTodo(ResultTodos.GroupFor(9_000_000_001)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("todo-")]
    [InlineData("todo-0")]
    [InlineData("todo--3")]
    [InlineData("todo-4x")]
    [InlineData("Todo-4")]
    [InlineData("3f9a0c1d2e4b5a6c")]
    public void Nothing_else_reads_as_a_todo(string? group) => Assert.Null(ResultTodos.RaisedBy(group));

    [Fact]
    public void A_huge_list_is_read_in_one_pass()
    {
        // Any number of lines can arrive on the wire; reading them must not cost the square of how many there are.
        var huge = Enumerable.Range(0, 60_000).Select(n => $"Merge PR #{n}").Append(string.Empty).ToList();
        var clock = System.Diagnostics.Stopwatch.StartNew();

        Assert.False(ResultTodos.TryRead(huge, out _, out var problem));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed}");

        // It stops once the cap is passed, so a bad line far past it is never read and the count is the refusal given.
        Assert.Contains($"at most {ResultTodos.Most}", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Lines_are_trimmed_and_a_repeat_counts_once_in_order()
    {
        Assert.True(ResultTodos.TryRead(["  Merge PR #2 ", "Merge PR #1", "Merge PR #2"], out var lines, out var problem));

        Assert.Null(problem);
        Assert.Equal(["Merge PR #2", "Merge PR #1"], lines);
    }

    [Fact]
    public void None_is_nothing_to_open()
    {
        Assert.True(ResultTodos.TryRead(null, out var none, out _));
        Assert.Empty(none);
        Assert.True(ResultTodos.TryRead([], out none, out _));
        Assert.Empty(none);
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("Merge\tPR", "not printable")]
    [InlineData("Merge\r\nPR", "not printable")]
    public void A_bad_line_is_refused_naming_it(string line, string says)
    {
        Assert.False(ResultTodos.TryRead(["Merge PR #1", line], out var lines, out var problem));

        Assert.Empty(lines);
        Assert.Contains("To-do 2", problem, StringComparison.Ordinal);
        Assert.Contains(says, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void The_bounds_are_held_at_their_edges()
    {
        Assert.True(ResultTodos.TryRead([new string('x', ResultTodos.LongestLine)], out _, out _));
        Assert.False(ResultTodos.TryRead([new string('x', ResultTodos.LongestLine + 1)], out _, out _));

        Assert.True(ResultTodos.TryRead([.. Enumerable.Range(1, ResultTodos.Most).Select(n => $"Merge PR #{n}")], out _, out _));
        Assert.False(ResultTodos.TryRead([.. Enumerable.Range(1, ResultTodos.Most + 1).Select(n => $"Merge PR #{n}")], out _, out var many));
        Assert.Equal("A Result hands the person at most 10 to-dos; this one has more. Send the rest as a parley_request to the person.", many);

        // In order, the rest wait: sent at once they would be open beside the first.
        Assert.False(ResultTodos.TryRead(
            [.. Enumerable.Range(1, ResultTodos.Most + 1).Select(n => $"Merge PR #{n}")], out _, out many, inOrder: true));
        Assert.Contains("Send the first 10 in order", many, StringComparison.Ordinal);
        Assert.Contains("Hand over the rest only when the last of those is done: " + ResultTodos.RestInOrder, many, StringComparison.Ordinal);
        Assert.DoesNotContain("Send the rest as a parley_request", many, StringComparison.Ordinal);

        // Repeats do not count against the bound: eleven lines with one said twice are ten to-dos.
        Assert.True(ResultTodos.TryRead(
            [.. Enumerable.Range(1, ResultTodos.Most).Select(n => $"Merge PR #{n}"), "Merge PR #1"], out var ten, out _));
        Assert.Equal(ResultTodos.Most, ten.Count);
    }
}
