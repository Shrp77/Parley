using Parley.Configuration;
using Xunit;

namespace Parley.Headless.Tests;

/// <summary>What was learnt outlasts a restart, and a file that was damaged is learnt again and stops nothing (feature 081).</summary>
[Integration]
public sealed class LearntMemoryIsKeptOnDiskTests : IDisposable
{
    private const long Gibibyte = 1L << 30;

    private readonly string _root = Directory.CreateTempSubdirectory("parley-learnt").FullName;

    private string Kept => Path.Combine(_root, "memory.json");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void What_was_measured_is_there_after_a_restart()
    {
        var learnt = new LearntMemory(Kept);

        for (var run = 0; run < LearntMemory.RunsNeeded; run++)
        {
            learnt.Ran("go test", "orders", Gibibyte);
        }

        var again = new LearntMemory(Kept);

        Assert.Null(again.Problem);
        Assert.True(Assert.Single(again.Kinds).Known);
    }

    [Fact]
    public void An_amount_no_command_takes_is_passed_over()
    {
        File.WriteAllText(Kept, $$"""[{ "Kind": "go test", "Repository": "orders", "Runs": [{{long.MaxValue}}, {{Gibibyte}}] }]""");

        Assert.Equal([Gibibyte], Assert.Single(new LearntMemory(Kept).Kinds).Runs);
    }

    [Fact]
    public void What_another_program_left_by_the_name_it_writes_to_is_not_written_through()
    {
        var elsewhere = Path.Combine(_root, "elsewhere.txt");
        File.WriteAllText(elsewhere, "kept");

        try
        {
            _ = File.CreateSymbolicLink(Kept + ".writing", elsewhere);
        }
        catch (IOException)
        {
            Assert.Skip("This account may not make links here.");
        }

        new LearntMemory(Kept).Ran("go test", "orders", Gibibyte);

        Assert.Equal("kept", File.ReadAllText(elsewhere));
        Assert.Single(new LearntMemory(Kept).Kinds);
    }

    public static TheoryData<string> Damaged => new()
    {
        "", "{ not json", "{}", """[{ "Kind": 5, "Repository": "orders", "Runs": [1] }]""",
        """[{ "Kind": "go \uD800", "Repository": "orders", "Runs": [1] }]""",
        """[{ "Kind": "go test", "Kind": "npm test", "Repository": "orders", "Runs": [1] }]""",
        new string(' ', StrictJson.MostBytes) + "[]",
    };

    [Theory]
    [MemberData(nameof(Damaged), DisableDiscoveryEnumeration = true)]
    public void A_damaged_file_is_learnt_again_and_that_is_said(string held)
    {
        File.WriteAllText(Kept, held);

        var learnt = new LearntMemory(Kept);

        Assert.Empty(learnt.Kinds);
        Assert.NotNull(learnt.Problem);

        learnt.Ran("go test", "orders", Gibibyte);
        Assert.Single(new LearntMemory(Kept).Kinds);
    }
}
