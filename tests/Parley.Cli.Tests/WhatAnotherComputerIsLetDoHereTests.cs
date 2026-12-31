using System.Text;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>The line that lets another computer reach Parley here, and what of a person's own file it leaves alone (feature 082).</summary>
[Unit]
public sealed class WhatAnotherComputerIsLetDoHereTests
{
    private static readonly DateOnly Day = new(2026, 12, 29);

    private static string Key(byte seed) =>
        "ecdsa-sha2-nistp384 " + Convert.ToBase64String([0, 0, 0, 19, .. "ecdsa-sha2-nistp384"u8, 0, 0, 0, 8, .. "nistp384"u8, 0, 0, 0, 97, 4, .. Enumerable.Repeat(seed, 96)]);

    /// <summary>A key of a type Parley does not make.</summary>
    private static readonly string Older =
        "ssh-ed25519 " + Convert.ToBase64String([0, 0, 0, 11, .. "ssh-ed25519"u8, 0, 0, 0, 32, .. new byte[32]]);

    private static string Text(byte[] file) => Encoding.Latin1.GetString(file);

    [Fact]
    public void The_key_reaches_parleys_ports_and_nothing_else()
    {
        var file = GivenAccess.Give([], Key(1), "laptop", [19101, 19100, 19100], Day);

        // Each word was tried against a real server: without the last two, a command runs and a port opens that leads back.
        Assert.Equal(
            "restrict,port-forwarding,permitopen=\"127.0.0.1:19100\",permitopen=\"127.0.0.1:19101\",permitlisten=\"127.0.0.1:1\",command=\"exit\" "
            + $"{Key(1)} parley:laptop 2026-12-29\n",
            Text(file));
        Assert.Equal(("laptop", Day), GivenAccess.List(file).Select(one => (one.Computer, one.Since!.Value)).Single());
        Assert.Equal([19100, 19101], GivenAccess.List(file)[0].Ports);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void A_persons_own_lines_come_back_byte_for_byte(string end)
    {
        byte[] own = [0xEF, 0xBB, 0xBF, .. Encoding.Latin1.GetBytes($"# caf\u00e9 \u00ff{end}{end}ssh-rsa AAAA you@parley:laptop 2026-12-29{end}no newline at the end")];

        var given = GivenAccess.Give(own, Key(1), "laptop", [19100], Day);
        given = GivenAccess.Give(given, Key(2), "buildbox", [19100], Day);

        Assert.StartsWith(Text(own) + end, Text(given), StringComparison.Ordinal);
        Assert.EndsWith(end, Text(given), StringComparison.Ordinal);

        given = GivenAccess.Take(given, "LAPTOP", out var taken);
        Assert.Equal(1, taken);
        Assert.Equal("buildbox", Assert.Single(GivenAccess.List(given)).Computer);

        // All but the line's end that the last line had to be given.
        Assert.Equal(Text(own) + end, Text(GivenAccess.Take(given, "buildbox", out _)));
    }

    [Fact]
    public void The_same_key_again_changes_its_ports_and_keeps_its_place_and_its_day()
    {
        var file = GivenAccess.Give([], Key(1), "laptop", [19100], Day);
        file = GivenAccess.Give(file, Key(2), "buildbox", [19100], Day);
        file = GivenAccess.Give(file, Key(1), "laptop", [19100, 19105], Day.AddDays(9));

        Assert.Equal(["laptop", "buildbox"], GivenAccess.List(file).Select(one => one.Computer));
        Assert.Equal([19100, 19105], GivenAccess.List(file)[0].Ports);
        Assert.Equal(Day, GivenAccess.List(file)[0].Since);
    }

    [Fact]
    public void Two_keys_of_one_name_both_stand_and_go_together()
    {
        var file = GivenAccess.Give(GivenAccess.Give([], Key(1), "laptop", [19100], Day), Key(2), "laptop", [19100], Day);

        Assert.Equal(2, GivenAccess.List(file).Count);
        Assert.Empty(GivenAccess.Take(file, "laptop", out var taken));
        Assert.Equal(2, taken);
    }

    [Fact]
    public void Access_given_with_another_type_of_key_is_still_listed_and_taken_back()
    {
        var file = Encoding.Latin1.GetBytes(Text(GivenAccess.Give([], Key(1), "laptop", [19100], Day)).Replace(Key(1), Older, StringComparison.Ordinal));

        Assert.Equal("laptop", Assert.Single(GivenAccess.List(file)).Computer);
        Assert.Empty(GivenAccess.Take(file, "laptop", out var taken));
        Assert.Equal(1, taken);
    }

    [Fact]
    public void A_key_is_read_whole_or_not_at_all()
    {
        Assert.True(GivenAccess.TryReadKey(Key(1) + " you@laptop\r\n", out var key));
        Assert.Equal(Key(1), key);

        string?[] refused =
        [
            null, "", "ecdsa-sha2-nistp384", "ecdsa-sha2-nistp384 ", Key(1) + "\n" + Key(2), "command=\"x\" " + Key(1), " " + Key(1), "ssh-rsa " + Key(1)[20..], Older,
            Key(1)[..^4], Key(1) + "AAAA", Key(1).Replace("AAAAE2", "AAAAF2", StringComparison.Ordinal), Key(1) + "\0", Key(1) + " \u00e9",
            Key(1) + new string(' ', 2000), "ecdsa-sha2-nistp384  " + Key(1)[20..],
        ];

        Assert.All(refused, text => Assert.False(GivenAccess.TryReadKey(text, out _), text));
    }

    [Theory]
    [InlineData("laptop", true)]
    [InlineData("LAPTOP-7.home_2", true)]
    [InlineData("-oProxyCommand", false)]
    [InlineData(".", false)]
    [InlineData("", false)]
    [InlineData("a b", false)]
    [InlineData("a\n", false)]
    [InlineData("a\"", false)]
    [InlineData("caf\u00e9", false)]
    public void A_computers_name_is_plain(string name, bool plain)
    {
        Assert.Equal(plain, GivenAccess.IsComputer(name));

        if (!plain)
        {
            Assert.Throws<ArgumentException>(() => GivenAccess.Give([], Key(1), name, [19100], Day));
        }
    }

    [Fact]
    public void No_port_or_one_that_is_none_is_refused()
    {
        Assert.Throws<ArgumentException>(() => GivenAccess.Give([], Key(1), "laptop", [], Day));
        Assert.Throws<ArgumentException>(() => GivenAccess.Give([], Key(1), "laptop", [0], Day));
        Assert.Throws<ArgumentException>(() => GivenAccess.Give([], Key(1), "laptop", [65536], Day));
        Assert.Throws<ArgumentException>(() => GivenAccess.Give([], Key(1), "laptop", [.. Enumerable.Range(2000, 101)], Day));
    }
}
