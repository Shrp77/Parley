using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// That the command the move's plan ends with reads back, in the platform's shell, as the folder and name it was asked with
/// (review, round 15, PR #122).
/// </summary>
/// <remarks>
/// A folder is somebody's and may hold anything a path can. Only a space was quoted, in double quotes, so a quote, a
/// <c>$</c> or a semicolon in it made the pasted command do something else.
/// </remarks>
[Unit]
public sealed class TheMovesCommandQuotingTests
{
    [Theory]
    [InlineData("C:/src/orders", true, "C:/src/orders")]
    [InlineData(@"C:\src\orders", true, @"C:\src\orders")]
    [InlineData("/srv/orders", false, "/srv/orders")]
    [InlineData(@"C:\src\my repo", true, @"'C:\src\my repo'")]
    [InlineData("/srv/my repo", false, "'/srv/my repo'")]
    [InlineData("C:/o'brien", true, "'C:/o''brien'")]
    [InlineData("/srv/o'brien", false, @"'/srv/o'\''brien'")]
    [InlineData("C:/a\u2019b", true, "'C:/a\u2019\u2019b'")]
    [InlineData("/srv/a;rm -rf ~", false, "'/srv/a;rm -rf ~'")]
    [InlineData("C:/$(whoami)", true, "'C:/$(whoami)'")]
    [InlineData(@"C:\x", false, @"'C:\x'")]
    [InlineData("/srv/x\u0007y", false, "'/srv/x?y'")]
    public void A_folder_is_one_word_the_shell_reads_back_as_it_is(string folder, bool powerShell, string expected) =>
        Assert.Equal(expected, Move.ShellWord(folder, powerShell));

    [Fact]
    public void The_command_carries_the_folder_and_the_name_and_applies()
    {
        var command = Move.ApplyCommand("/srv/orders", "orders");

        Assert.Equal("parley enroll /srv/orders --move --name orders --apply", command);
        Assert.Equal("parley enroll --move --apply", Move.ApplyCommand(null, null));
    }
}
