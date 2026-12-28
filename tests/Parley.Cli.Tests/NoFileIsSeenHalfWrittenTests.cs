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
    public async Task Two_writers_take_the_registry_one_at_a_time_by_its_lock_file_across_a_publish()
    {
        // Round 19: the lock is on a file never replaced, so a publish of the registry under it leaves the second writer
        // still waiting, and it gets in only when the first lets go.
        var registry = Path.Combine(_root, "node.json");

        File.WriteAllText(registry, Contents);

        var first = await Enrolment.LockAsync(registry, Ct);
        Task<IDisposable> second;

        try
        {
            using (var held = await Enrolment.HoldAsync(registry, Ct))
            {
                await Enrolment.OverwriteHeldAsync(held, registry, """{ "agents": { } }""", Ct);
            }

            second = Task.Run(() => Enrolment.LockAsync(registry, Ct), Ct);

            await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);

            Assert.False(second.IsCompleted, "a second writer took the registry while the first held its lock");
        }
        finally
        {
            first.Dispose();
        }

        using (await second.WaitAsync(TimeSpan.FromSeconds(10), Ct))
        {
            Assert.True(File.Exists(registry + ".lock"));
        }
    }

    [Fact]
    public async Task Writers_reading_and_publishing_the_registry_at_once_lose_no_update()
    {
        // Round 19: each writer reads a count, adds one and publishes it, as an enrolment adds its entry. Under the lock file
        // every one of them is counted, on every platform, whatever a publish does to the registry's own file.
        const int Writers = 8;
        const int Each = 25;

        var registry = Path.Combine(_root, "counted.json");

        File.WriteAllText(registry, "0");

        await Task.WhenAll(Enumerable.Range(0, Writers).Select(_ => Task.Run(
            async () =>
            {
                for (var step = 0; step < Each; step++)
                {
                    using var locked = await PatientlyAsync(registry);
                    using var held = await Enrolment.HoldAsync(registry, Ct);

                    var count = int.Parse(await Enrolment.ReadHeldAsync(held!, Ct), System.Globalization.CultureInfo.InvariantCulture);

                    await Enrolment.OverwriteHeldAsync(
                        held, registry, (count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), Ct);
                }
            },
            Ct)));

        Assert.Equal(Writers * Each, int.Parse(File.ReadAllText(registry), System.Globalization.CultureInfo.InvariantCulture));
        Assert.DoesNotContain(Directory.GetFiles(_root), file => file.EndsWith(".writing", StringComparison.Ordinal));
    }

    // A writer gives up after ten seconds, and nothing makes the lock's queue fair, so on a slow machine one of many can wait
    // that long. Told so, it has written nothing and asks again: what is counted here is updates, not patience.
    private static async Task<IDisposable> PatientlyAsync(string registry)
    {
        for (var asked = 1; ; asked++)
        {
            try
            {
                return await Enrolment.LockAsync(registry, Ct);
            }
            catch (IOException busy) when (asked < 6 && busy.Message.Contains("is held by another run", StringComparison.Ordinal))
            {
            }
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
