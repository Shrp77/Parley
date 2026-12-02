using Parley.Configuration;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// A registry somebody edited by hand into a shape no writer expects is refused in words by every writer, never a crash,
/// and never written over (review, round 9, PR #122).
/// </summary>
/// <remarks>
/// <para>
/// An agent's entry that is a number or a string, or whose <c>workspace</c> is not text, threw from the indexer or from
/// <c>GetValue</c> in the copied-checkout check, so <c>enroll</c> and the terminal's Add crashed.
/// </para>
/// <para>
/// An empty file, whitespace, a byte-order mark alone and <c>"agents": null</c> are unreadable to the reader, and the
/// writers read them as empty and wrote over them. A folder at the path read to <c>--leave</c>, <c>--rename</c>,
/// <c>--forget</c> and the move as no registry at all.
/// </para>
/// </remarks>
[Integration]
public sealed class AHandEditedRegistryCrashesNoWriterTests : IDisposable
{
    private const string OrdersId = "c41e8b07-52da-4f19-83b6-9e2740ac1d5f";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-hand-edited-" + Path.GetRandomFileName());

    public AHandEditedRegistryCrashesNoWriterTests()
    {
        Directory.CreateDirectory(Path.Combine(Checkout, ".git"));
        File.WriteAllText(
            Path.Combine(Checkout, LaunchConfiguration.FileName),
            $$"""{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "parleyAgentId": "{{OrdersId}}" }""");
    }

    private string Checkouts => Path.Combine(_root, "checkouts");

    private string Checkout => Path.Combine(Checkouts, "orders");

    private string Registry => Path.Combine(_root, NodeCatalogue.DefaultFileName);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private async Task<(int Code, string Said)> EnrolAsync(bool? selectAll = null, bool describe = false, params string[] arguments)
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var code = await EnrollCommand.RunAsync(
            arguments, selectAll, new Resolved(Registry, ValueSource.Argument), output, error, Ct, describe: describe);

        return (code, output.ToString() + error);
    }

    public static TheoryData<string> HandEditedEntries => ["5", "\"x\"", """{ "workspace": 5 }"""];

    [Theory]
    [MemberData(nameof(HandEditedEntries))]
    public async Task An_entry_of_the_wrong_shape_crashes_no_enrolment(string entry)
    {
        File.WriteAllText(Registry, $$"""{ "agents": { "{{OrdersId}}": {{entry}} } }""");

        // Each returns; none throws. What each says is the refusal's, or the enrolment it could make.
        _ = await EnrolAsync(null, false, Checkout, "--name", "orders");
        File.WriteAllText(Registry, $$"""{ "agents": { "{{OrdersId}}": {{entry}} } }""");
        _ = await EnrolAsync(null, true, Checkout);
        _ = await EnrolAsync(true, false, Checkouts);

        File.WriteAllText(Registry, $$"""{ "agents": { "{{OrdersId}}": {{entry}} } }""");

        try
        {
            _ = await Enrolment.AddAsync(
                new EnrollmentEntry(Checkout, "orders", null, Unattended: true) { Enroll = true },
                "acme",
                Registry,
                Path.Combine(Checkout, "CLAUDE.md"),
                Ct);
        }
        catch (Exception refused) when (refused is InvalidDataException or IOException)
        {
            // A refusal in words is the right answer; an InvalidOperationException was the crash.
        }
    }

    /// <summary>Shapes the reader refuses that the writers read as empty (round 9).</summary>
    public static TheoryData<string> UnreadableBytes => ["", "   \n", "BOM", """{ "agents": null }"""];

    private void Write(string shape)
    {
        if (shape == "BOM")
        {
            File.WriteAllBytes(Registry, [0xEF, 0xBB, 0xBF]);
        }
        else
        {
            File.WriteAllText(Registry, shape);
        }
    }

    [Theory]
    [MemberData(nameof(UnreadableBytes))]
    public async Task A_registry_the_reader_refuses_is_refused_by_every_writer_and_left_as_it_was(string shape)
    {
        Write(shape);
        var before = File.ReadAllBytes(Registry);

        Assert.False(NodeCatalogue.TryReadFrom(Registry, out _, out var reader), "the reader read it");

        // The bulk enrol, the single enrol, and accepting a line: each refuses in the reader's own words, and the file is
        // as it was.
        var (bulk, bulkSaid) = await EnrolAsync(true, false, Checkouts);

        Assert.True(bulk == 78, bulkSaid);
        Assert.Contains(reader!, bulkSaid, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(Registry));

        var (single, singleSaid) = await EnrolAsync(null, false, Checkout, "--name", "orders");

        Assert.True(single == 78, singleSaid);
        Assert.Contains(reader!, singleSaid, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(Registry));

        Assert.NotNull(await OwnershipLine.WriteAsync(
            Registry, "acme", Parley.Core.AgentName.Create($"orders@{Parley.Core.MachineName.Current}"), default, null, "Takes orders.", Ct));
        Assert.Equal(before, File.ReadAllBytes(Registry));
    }

    [Theory]
    [InlineData("--leave")]
    [InlineData("--rename")]
    [InlineData("--forget")]
    public async Task A_folder_where_the_registry_should_be_is_said_to_be_unreadable_not_unenrolled(string act)
    {
        Directory.CreateDirectory(Registry);

        var (code, said) = act switch
        {
            "--leave" => await EnrolAsync(null, false, Checkout, "--leave", "acme"),
            "--rename" => await EnrolAsync(null, false, "--rename", Checkout, "--name", "shipping"),
            _ => await EnrolAsync(null, false, "--forget", Checkout),
        };

        Assert.True(code != 0, said);
        Assert.Contains($"{Registry} is a folder", said, StringComparison.Ordinal);
        Assert.DoesNotContain("is not enrolled on this machine", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_folder_where_the_registry_should_be_stops_the_move_and_says_so()
    {
        Directory.CreateDirectory(Registry);

        var output = new StringWriter();
        var error = new StringWriter();

        var code = await EnrollCommand.RunAsync(
            [Checkout], null, new Resolved(Registry, ValueSource.Argument), output, error, Ct, move: true);
        var said = output.ToString() + error;

        Assert.Equal(78, code);
        Assert.Contains("cannot be read as this machine's Agents registry", said, StringComparison.Ordinal);
        Assert.DoesNotContain("already moved", said, StringComparison.Ordinal);
    }
}
