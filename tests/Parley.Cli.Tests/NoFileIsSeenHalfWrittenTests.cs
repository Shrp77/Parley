using Parley.Configuration;
using Parley.Setup;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// That a file Parley writes, which another program may be opening, is there whole or not at all, and that nothing it
/// writes on the way is left behind (review, round 17, PR #122).
/// </summary>
/// <remarks>
/// <para>
/// Off Windows a create with <c>FileShare.None</c> is two steps, the create and then a lock. An enrolment's hold, or a reader
/// such as the adapter, opening the file in that moment made the create throw and left an empty file, which every reader and
/// writer then refused, for good: six enrolments at once left <c>node.json</c> empty. Each round here races a create against
/// another opener, as those did.
/// </para>
/// <para>
/// On Windows the create is one step and these pass either way; they are here so that a change to how Parley creates a file
/// is raced on every platform the suite runs on.
/// </para>
/// </remarks>
[Integration]
public sealed class NoFileIsSeenHalfWrittenTests : IDisposable
{
    private const int Rounds = 300;

    private const string Contents = """{ "agents": {} }""";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-whole-" + Path.GetRandomFileName());

    public NoFileIsSeenHalfWrittenTests() => Directory.CreateDirectory(_root);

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

    [Fact]
    public Task A_file_created_while_another_writer_tries_to_hold_it_is_whole() =>
        RaceAsync(path =>
        {
            // As an enrolment's hold, or the move's: opened exclusively, and let go at once.
            var (status, held) = LocalOpen.File(path, FileAccess.ReadWrite, FileShare.None);

            if (status == LocalOpenStatus.Opened)
            {
                held!.Dispose();
            }
        });

    [Fact]
    public Task A_file_created_while_a_reader_reads_it_is_whole() =>
        RaceAsync(path =>
        {
            // As the adapter or the node reading the registry.
            try
            {
                _ = LocalOpen.ReadText(path, json: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
            }
        });

    [Fact]
    public void A_held_file_replaced_at_its_path_or_taken_away_says_so_on_every_unix()
    {
        // Round 18: by device and inode, on Linux and macOS alike. On Windows nobody can hold a file another has replaced.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "On Windows a file is opened with its sharing checked in the same step.");

        var path = Path.Combine(_root, "held.json");

        File.WriteAllText(path, Contents);

        var (status, held) = LocalOpen.File(path, FileAccess.ReadWrite, FileShare.None);

        Assert.Equal(LocalOpenStatus.Opened, status);

        using (held)
        {
            Assert.False(LocalOpen.Replaced(held!, path));

            LocalOpen.Publish(path, System.Text.Encoding.UTF8.GetBytes(Contents), held);

            Assert.True(LocalOpen.Replaced(held!, path));
        }

        var (again, reopened) = LocalOpen.File(path, FileAccess.ReadWrite, FileShare.None);

        Assert.Equal(LocalOpenStatus.Opened, again);

        using (reopened)
        {
            Assert.False(LocalOpen.Replaced(reopened!, path));

            File.Delete(path);

            Assert.True(LocalOpen.Replaced(reopened!, path));
        }
    }

    [Fact]
    public async Task Of_several_writers_creating_one_file_at_once_only_one_succeeds()
    {
        // The second creator must be refused, never let overwrite the first: an enrolment told it succeeded whose entry
        // another creator then replaced is a lost update (review, round 17).
        for (var round = 0; round < Rounds; round++)
        {
            var path = Path.Combine(_root, $"created-{round.ToString(System.Globalization.CultureInfo.InvariantCulture)}.json");
            using var start = new ManualResetEventSlim();

            var creating = Enumerable.Range(0, 6).Select(writer => Task.Run(
                () =>
                {
                    start.Wait(Ct);

                    try
                    {
                        LocalOpen.Publish(path, System.Text.Encoding.UTF8.GetBytes(writer.ToString(System.Globalization.CultureInfo.InvariantCulture)), null);

                        return writer;
                    }
                    catch (IOException)
                    {
                        return -1;
                    }
                },
                Ct)).ToArray();

            start.Set();

            var won = (await Task.WhenAll(creating)).Where(writer => writer >= 0).ToArray();

            var winner = Assert.Single(won);

            Assert.Equal(winner.ToString(System.Globalization.CultureInfo.InvariantCulture), File.ReadAllText(path));
        }
    }

    /// <summary>Creates a file each round while another opener opens it as fast as it can, and checks what is left.</summary>
    private async Task RaceAsync(Action<string> opener)
    {
        for (var round = 0; round < Rounds; round++)
        {
            var folder = Directory.CreateDirectory(Path.Combine(_root, round.ToString(System.Globalization.CultureInfo.InvariantCulture))).FullName;
            var path = Path.Combine(folder, "node.json");

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);

            var opening = Task.Run(
                () =>
                {
                    while (!stop.IsCancellationRequested)
                    {
                        opener(path);
                    }
                },
                Ct);

            try
            {
                await Enrolment.OverwriteHeldAsync(null, path, Contents, Ct);
            }
            catch (IOException)
            {
                // Refused in words is allowed; what is left must still be whole or absent.
            }

            await stop.CancelAsync();
            await opening;

            Assert.True(
                !File.Exists(path) || File.ReadAllText(path) == Contents,
                $"round {round}: {path} was left holding {(File.Exists(path) ? new FileInfo(path).Length : 0)} bytes, not the whole file");
            Assert.DoesNotContain(Directory.GetFiles(folder), file => !string.Equals(file, path, StringComparison.Ordinal));
        }
    }
}
