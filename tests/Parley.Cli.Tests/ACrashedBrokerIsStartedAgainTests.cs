using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Parley.Configuration;
using Parley.Core;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// A broker that crashed comes back, and one that was stopped does not. On 2026-12-25 one crashed with nobody there and stayed
/// down for almost three hours.
/// </summary>
[Integration]
public sealed class ACrashedBrokerIsStartedAgainTests : IDisposable
{
    private const int OutOfMemory = unchecked((int)0xE0434352);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"parley-crashed-{Guid.NewGuid():N}");
    private readonly List<string> _said = [];
    private readonly List<double> _waited = [];
    private readonly List<DateTimeOffset?> _toldOf = [];
    private readonly Clock _clock = new();

    public ACrashedBrokerIsStartedAgainTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort; it is in a temporary directory.
        }
    }

    private int Watch(params Func<int>[] runs)
    {
        var next = 0;

        return BrokerWatcher.Run(crashed =>
        {
            _toldOf.Add(crashed);

            return runs[next++]();
        }, _said.Add, time => _waited.Add(time.TotalSeconds), _clock);
    }

    [Fact]
    public void A_crash_is_started_again_and_said()
    {
        Assert.Equal(0, Watch(() => OutOfMemory, () => 0));

        Assert.Contains("the broker crashed (0xE0434352)", Assert.Single(_said), StringComparison.Ordinal);
        Assert.Equal([5], _waited);

        // Only the one started after it is told, so that it can say so.
        Assert.Equal([null, _clock.GetUtcNow()], _toldOf);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(64)]
    [InlineData(69)]
    [InlineData(78)]
    public void A_broker_that_was_stopped_or_said_why_it_will_not_run_is_left(int exitCode)
    {
        Assert.Equal(exitCode, Watch(() => exitCode));
        Assert.Empty(_waited);
    }

    [Fact]
    public void Being_refused_a_process_is_one_more_try()
    {
        // What a machine with no memory left answers.
        Assert.Equal(0, Watch(() => throw new Win32Exception(1455), () => throw new OutOfMemoryException(), () => 0));
        Assert.Equal(2, _said.Count);
    }

    [Fact]
    public void Each_wait_is_longer_up_to_a_minute_until_a_broker_has_run_for_a_while()
    {
        int Crash() => OutOfMemory;

        _ = Watch(Crash, Crash, Crash, Crash, Crash, Crash, () =>
        {
            _clock.Now += BrokerWatcher.Settled;

            return OutOfMemory;
        }, () => 0);

        Assert.Equal([5, 10, 20, 40, 60, 60, 5], _waited);
    }

    [Fact]
    public void Only_the_broker_s_windows_entry_asks_for_a_watcher()
    {
        var broker = Setup.AutostartPlan.Describe(_root, executable: "/usr/local/bin/parley", hidden: true);
        var node = Setup.AutostartPlan.DescribeNode(_root, Path.Combine(_root, "node.json"), "/usr/local/bin/parley");

        Assert.Equal(OperatingSystem.IsWindows(), broker.Arguments.Contains(BrokerWatcher.Flag, StringComparison.Ordinal));
        Assert.DoesNotContain(BrokerWatcher.Flag, node.Arguments, StringComparison.Ordinal);
        Assert.True(Setup.InstalledEntry.Parse(broker.Arguments)!.Hidden);
    }

    [Fact]
    public async Task A_real_broker_that_is_killed_answers_again_and_goes_when_its_watcher_does()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only the Windows entry runs a watcher.");

        var ct = TestContext.Current.CancellationToken;
        var at = $"http://127.0.0.1:{Loopback.FreePort()}";
        var probe = ProjectName.Create("probe");
        var store = ProjectFolder.StoreFor(_root, probe);
        ProjectManifest.Write(_root, [new ProjectSettings(probe, store, at, null)]);

        using var watcher = ToolProcess.Launch(
            [], "serve", "--config", _root, "--log", Path.Combine(_root, "broker.log"), "--hidden", BrokerWatcher.Flag);

        var last = 0;

        try
        {
            Assert.True(await Loopback.AnswersAsync(at, ct), "the broker never answered.");

            last = await OwnerAsync(store, 0, ct);
            Assert.NotEqual(watcher.Id, last);

            using (var broker = Process.GetProcessById(last))
            {
                broker.Kill();
                await broker.WaitForExitAsync(ct);
            }

            last = await OwnerAsync(store, last, ct);
            Assert.True(await Loopback.AnswersAsync(at, ct), "the broker did not come back.");
            Assert.False(watcher.HasExited);

            // And the one that came back says that the one before it crashed.
            using (var channel = Grpc.Net.Client.GrpcChannel.ForAddress(at))
            {
                var flags = await new Parley.Transport.Operators.OperatorsClient(channel).DescribeFlagsAsync(new(), cancellationToken: ct);
                Assert.NotEmpty(flags.BrokerCrashedUtc);
            }

            using var second = Process.GetProcessById(last);

            // The watcher alone, as ending the scheduled task does.
            watcher.Kill(entireProcessTree: false);
            await second.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(30), ct);
        }
        finally
        {
            foreach (var id in new[] { watcher.HasExited ? 0 : watcher.Id, last })
            {
                try
                {
                    if (id != 0)
                    {
                        using var left = Process.GetProcessById(id);
                        left.Kill();
                    }
                }
                catch (Exception gone) when (gone is ArgumentException or InvalidOperationException or Win32Exception)
                {
                    // It had ended.
                }
            }
        }
    }

    // The process that holds the store, once it is another than the one given.
    private static async Task<int> OwnerAsync(string store, int not, CancellationToken cancellationToken)
    {
        for (var look = 0; look < 300; look++)
        {
            foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(store)!, Path.GetFileName(store) + ".*"))
            {
                try
                {
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream);

                    if (await reader.ReadLineAsync(cancellationToken) is { } line
                        && line.StartsWith("pid=", StringComparison.Ordinal)
                        && int.TryParse(line.AsSpan(4), CultureInfo.InvariantCulture, out var id)
                        && id != not)
                    {
                        return id;
                    }
                }
                catch (IOException)
                {
                    // Being written.
                }
            }

            await Task.Delay(100, cancellationToken);
        }

        throw new TimeoutException("no broker took the store");
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Now.Ticks;
    }
}
