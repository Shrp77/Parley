using Xunit;

namespace Parley.Headless.Tests;

/// <summary>What is set aside for a command goes by what its kind was measured to take (feature 081).</summary>
[Unit]
public sealed class LearntMemoryTests
{
    private const long Gibibyte = 1L << 30;
    private const long Machine = 64 * Gibibyte;

    private readonly LearntMemory _learnt = new();

    private long SetAside(string? kind, string repository = "orders", long machine = Machine) => _learnt.Expected(kind, repository, machine).Bytes;

    private void Ran(string kind, params long[] runs) => Array.ForEach(runs, run => _learnt.Ran(kind, "orders", run));

    [Fact]
    public void A_kind_is_given_the_first_guess_until_it_was_measured_three_times()
    {
        Ran("go test", Gibibyte / 2, Gibibyte / 2);
        Assert.Equal(ExpectedMemory.Command, _learnt.Expected("go test", "orders", Machine));

        Ran("go test", Gibibyte / 2);
        Assert.InRange(SetAside("go test"), Gibibyte / 2, Gibibyte * 6 / 10);
        Assert.Equal(ExpectedMemory.Command.Bytes, SetAside(null));
    }

    [Fact]
    public void One_technology_act_or_repository_says_nothing_of_another()
    {
        Ran("go test", Gibibyte, Gibibyte, Gibibyte);

        Assert.Equal(ExpectedMemory.Command.Bytes, SetAside("dotnet test"));
        Assert.Equal(ExpectedMemory.Command.Bytes, SetAside("go build"));
        Assert.Equal(ExpectedMemory.Command.Bytes, SetAside("go test", "billing"));
    }

    [Fact]
    public void A_larger_run_counts_at_once_and_a_smaller_one_only_when_the_larger_has_passed()
    {
        Ran("dotnet test", Gibibyte, Gibibyte, Gibibyte, 5 * Gibibyte);
        Assert.InRange(SetAside("dotnet test"), 5 * Gibibyte, 6 * Gibibyte);

        Ran("dotnet test", [.. Enumerable.Repeat(Gibibyte, LearntMemory.RunsKept - 1)]);
        Assert.InRange(SetAside("dotnet test"), 5 * Gibibyte, 6 * Gibibyte);

        Ran("dotnet test", Gibibyte);
        Assert.InRange(SetAside("dotnet test"), Gibibyte, 2 * Gibibyte);
    }

    [Fact]
    public void It_is_never_under_the_floor_nor_over_a_quarter_of_the_machine()
    {
        Ran("go build", 1, 1, 1);
        Assert.Equal(LearntMemory.Floor, SetAside("go build"));

        Ran("dotnet build", 9 * Gibibyte, 9 * Gibibyte, 9 * Gibibyte);
        Assert.Equal(4 * Gibibyte, SetAside("dotnet build", machine: 16 * Gibibyte));
    }

    [Fact]
    public void A_run_that_took_nothing_teaches_nothing_and_a_forgotten_kind_is_guessed_again()
    {
        Ran("npm test", 0, -1);
        Assert.Empty(_learnt.Kinds);

        Ran("npm test", Gibibyte, Gibibyte, Gibibyte);
        Assert.True(_learnt.Forget("npm test", "orders"));
        Assert.False(_learnt.Forget("npm test", "orders"));
        Assert.Equal(ExpectedMemory.Command.Bytes, SetAside("npm test"));
    }

    [Fact]
    public void It_is_bounded_and_the_one_measured_longest_ago_goes_first()
    {
        for (var i = 0; i < LearntMemory.KindsKept; i++)
        {
            _learnt.Ran("go test", $"repository-{i}", Gibibyte);
        }

        _learnt.Ran("go test", "repository-0", Gibibyte);
        _learnt.Ran("go test", "one-more", Gibibyte);

        Assert.Equal(LearntMemory.KindsKept, _learnt.Kinds.Count);
        Assert.Contains(_learnt.Kinds, one => one.Repository == "repository-0");
        Assert.DoesNotContain(_learnt.Kinds, one => one.Repository == "repository-1");
    }
}
