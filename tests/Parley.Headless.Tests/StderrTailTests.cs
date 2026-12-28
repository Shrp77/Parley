using Xunit;

namespace Parley.Headless.Tests;

/// <summary>
/// What is kept of an agent's standard error: its end, bounded, and never what may be a credential (SPEC.md §11.6, §13).
/// </summary>
[Unit]
public sealed class StderrTailTests
{
    private static IReadOnlyList<string> Kept(string written)
    {
        var tail = new StderrTail();

        tail.Take(written);
        tail.End();

        return tail.Lines();
    }

    private static string One(string line) => Assert.Single(Kept(line));

    [Theory]
    [InlineData("error: unknown option '--output-format'")]
    [InlineData("Error: ENOENT: no such file or directory, open '/home/build/orders/settings.json'")]
    [InlineData(@"C:\src\orders\run.js:12:3 cannot be read")]
    [InlineData("'agy' is not recognized as an internal or external command,")]
    [InlineData("listen on http://127.0.0.1:19240/ refused (exit 137)")]
    [InlineData("System.InvalidOperationException: it was closed.")]
    [InlineData("You are not signed in. Run agy login first!")]
    public void Ordinary_words_paths_flags_and_short_numbers_are_kept(string line) => Assert.Equal(line, One(line));

    [Theory]
    [InlineData("Invalid API key: hunter")]
    [InlineData("password=hunter")]
    [InlineData("the PassWord hunter is wrong")]
    [InlineData("hunter is not a valid token")]
    [InlineData("Authorization: Bearer hunter")]
    [InlineData("auth hunter failed")]
    [InlineData("GITHUB_TOKEN hunter")]
    [InlineData("Set-Cookie: hunter")]
    [InlineData("pass\u001b[31mword: hunter")]
    public void A_line_that_names_a_credential_is_left_out_whole_and_the_one_after_it(string line)
    {
        Assert.Equal([StderrTail.WithheldLine, StderrTail.WithheldLine, "then it stopped"], Kept($"{line}\n\nhunter\nthen it stopped"));
    }

    [Theory]
    [InlineData("sk-ant-api03-AbCdEf0123456789")]
    [InlineData("ghp_16C7e42F292c6912E7710c838347Ae178B4a")]
    [InlineData("AKIAIOSFODNN7EXAMPLE")]
    [InlineData("0123456789")]
    [InlineData("AbCdEfGhIjKlMnOp")]
    [InlineData("abcdefghijklmnopqrstuvwxyzabcdefghij")]
    [InlineData("https://someone:hunter@example.com/")]
    [InlineData("someone:hunter")]
    [InlineData("https://example.com/callback?code=hunter")]
    [InlineData("someone@example.com")]
    [InlineData("ACCESS=hunter")]
    [InlineData("aGVsbG8+d29ybGQ")]
    [InlineData("hun%74er")]
    [InlineData("7f3a1c92-0b4d-4e88-9a15-2c6e0d3b5471")]
    public void A_word_that_is_not_plainly_ordinary_is_left_out_of_its_line(string word)
    {
        var kept = One($"rejected {word} by the server");

        Assert.Equal($"rejected {StderrTail.Withheld} by the server", kept);
    }

    [Fact]
    public void Words_left_out_side_by_side_are_said_once() =>
        Assert.Equal($"sent {StderrTail.Withheld} and stopped", One("sent a1b2 c3d4 e5f6 and stopped"));

    [Fact]
    public void The_end_is_kept_and_not_the_start()
    {
        var lines = Kept(string.Concat(Enumerable.Range(1, 5000).Select(at => $"line {at}\r\n")));

        Assert.Equal(StderrTail.MostLines, lines.Count);
        Assert.Equal("line 5000", lines[^1]);
        Assert.Equal($"line {5001 - StderrTail.MostLines}", lines[0]);
    }

    [Fact]
    public void A_line_that_never_ends_is_bounded_and_its_cut_word_is_not_shown()
    {
        var tail = new StderrTail();

        tail.Take("it said ");

        for (var at = 0; at < 1000; at++)
        {
            tail.Take(new string('x', 1024));
        }

        Assert.Empty(tail.Lines());

        tail.Take("\nhunter\nthen it stopped");
        tail.End();

        // The line after a cut one is left out too: what was cut may have named what follows.
        Assert.Equal([$"it said {StderrTail.Withheld} …", StderrTail.WithheldLine, "then it stopped"], tail.Lines());
    }

    [Fact]
    public void A_long_line_of_ordinary_words_is_shortened()
    {
        var kept = One(string.Join(' ', Enumerable.Repeat("word", 150)));

        Assert.Equal(StderrTail.MostOfALine + 1, kept.Length);
        Assert.EndsWith("…", kept, StringComparison.Ordinal);
    }

    [Fact]
    public void A_name_is_seen_wherever_the_reads_fall()
    {
        var tail = new StderrTail();

        foreach (var letter in "pass" + "word: hunter\n")
        {
            tail.Take([letter]);
        }

        Assert.Equal([StderrTail.WithheldLine], tail.Lines());
    }

    /// <summary>A line blank as far as it was looked at may have named a credential after that.</summary>
    [Fact]
    public void The_line_after_a_cut_blank_one_is_left_out() =>
        Assert.Equal([StderrTail.WithheldLine, "then it stopped"], Kept(new string(' ', 1000) + "password:\nhunter\nthen it stopped"));

    [Fact]
    public void Colours_are_taken_off() => Assert.Equal("Error: it stopped", One("\u001b[1;31mError:\u001b[0m it stopped"));
}
