using System.Text;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// An instructions file that is not valid UTF-8 is left as it is, with a note, and the enrolment goes on (SPEC.md §4.1.2).
/// </summary>
/// <remarks>
/// The pointer is appended by writing the whole file again as UTF-8, so a file saved in another encoding came back with
/// every accented letter replaced, and nothing could bring them back.
/// </remarks>
[Integration]
public sealed class AnInstructionsFileInAnotherEncodingIsLeftAloneTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("parley-enrol-encoding-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Registry => Path.Combine(_root, "node.json");

    private string Checkout()
    {
        var path = Path.Combine(_root, "orders");

        Directory.CreateDirectory(Path.Combine(path, ".git"));

        return path;
    }

    private async Task<(int Code, string Out, string Error)> RunAsync(bool describe, params string[] arguments)
    {
        var (output, error) = (new StringWriter(), new StringWriter());

        var code = await EnrollCommand.RunAsync(
            arguments, selectAll: null, new Resolved(Registry, ValueSource.Argument), output, error, Ct, [], describe: describe);

        return (code, output.ToString(), error.ToString());
    }

    private static byte[] Encoded(string encoding, string text) => encoding switch
    {
        "latin1" => Encoding.Latin1.GetBytes(text),
        "utf-16 with a mark" => [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)],
        "utf-16 without a mark" => Encoding.Unicode.GetBytes("Plain letters only.\n"),
        _ => throw new ArgumentOutOfRangeException(nameof(encoding)),
    };

    [Theory]
    [InlineData("claude", "CLAUDE.md", "latin1", false)]
    [InlineData("claude", "CLAUDE.md", "latin1", true)]
    [InlineData("claude", "CLAUDE.md", "utf-16 with a mark", false)]
    [InlineData("claude", "CLAUDE.md", "utf-16 without a mark", false)]
    [InlineData("agy", "AGENTS.md", "latin1", false)]
    [InlineData("agy", "AGENTS.md", "latin1", true)]
    public async Task It_keeps_every_byte_and_the_enrolment_says_so_and_goes_on(
        string command, string file, string encoding, bool describe)
    {
        var orders = Checkout();
        var path = Path.Combine(orders, file);
        var before = Encoded(encoding, "Réponds en français.\n");

        await File.WriteAllBytesAsync(path, before, Ct);

        var (code, said, complained) = await RunAsync(describe, orders, "--command", command);

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        Assert.Equal(before, await File.ReadAllBytesAsync(path, Ct));
        Assert.Contains(
            $"{file}: left alone, it is not valid UTF-8", (said + complained).Replace('\\', '/'), StringComparison.Ordinal);
        Assert.Equal(!describe, File.Exists(Path.Combine(orders, ".mcp.json")));
    }

    [Fact]
    public async Task Adding_it_to_a_project_leaves_it_alone_too()
    {
        var orders = Checkout();
        var path = Path.Combine(orders, "CLAUDE.md");
        var before = Encoded("latin1", "Réponds en français.\n");

        await File.WriteAllBytesAsync(path, before, Ct);

        var outcome = await Enrolment.AddAsync(
            new EnrollmentEntry(orders, "orders", null, Unattended: true) { Enroll = true }, "acme", Registry, path, Ct);

        Assert.Equal(before, await File.ReadAllBytesAsync(path, Ct));
        Assert.DoesNotContain(path, outcome.Written);
        Assert.Contains(outcome.Notes, note => note.Contains("not valid UTF-8", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_that_is_UTF8_gains_the_pointer_and_keeps_its_own_words(bool mark)
    {
        var orders = Checkout();
        var path = Path.Combine(orders, "CLAUDE.md");
        var encoding = new UTF8Encoding(mark);
        byte[] before = [.. encoding.GetPreamble(), .. encoding.GetBytes("Réponds en français.\n")];

        await File.WriteAllBytesAsync(path, before, Ct);

        var (code, said, complained) = await RunAsync(describe: false, orders);

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");

        var after = await File.ReadAllBytesAsync(path, Ct);

        Assert.Equal(before, after[..before.Length]);
        Assert.Contains("## Peers", Encoding.UTF8.GetString(after), StringComparison.Ordinal);
        Assert.DoesNotContain("not valid UTF-8", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_that_already_holds_the_pointer_has_nothing_said_about_it()
    {
        var orders = Checkout();
        var path = Path.Combine(orders, "CLAUDE.md");

        await File.WriteAllBytesAsync(path, Encoded("utf-16 with a mark", "Réponds en français.\n\n" + EnrollmentPlan.Pointer), Ct);

        var (code, said, complained) = await RunAsync(describe: false, orders);

        Assert.True(code == 0, $"exit {code}\n{complained}\n{said}");
        Assert.DoesNotContain("not valid UTF-8", said + complained, StringComparison.Ordinal);
    }
}
