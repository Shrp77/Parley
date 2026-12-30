using System.Net;
using System.Net.Sockets;
using Grpc.Net.Client;
using Parley.Configuration;
using Parley.Core;
using Parley.Store;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// A node whose broker is on another computer, stopped by a Ctrl+C that ended the SSH in between as well (review, lens 1, round 20, PR #185): it said that no
/// broker is listening, told the person to start one here, and exited as failed.
/// </summary>
[Integration]
public sealed class AStoppedNodeBlamesNoBrokerTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("parley-stopped-node-");

    public void Dispose() => _root.Delete(recursive: true);

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 100)]
    [InlineData(true, 0)]
    [InlineData(true, 100)]
    public async Task It_ends_well_and_in_silence(bool keepTrying, int laterMilliseconds)
    {
        var ct = TestContext.Current.CancellationToken;
        var workspace = _root.CreateSubdirectory("orders").FullName.Replace('\\', '/');
        var registry = Path.Combine(_root.FullName, NodeCatalogue.DefaultFileName);
        await File.WriteAllTextAsync(
            registry,
            """{"agents": {"ID": {"name": "orders", "command": "claude", "workspace": "FOLDER", "projects": {"test": {}}}}}"""
                .Replace("ID", AgentIdentity.Mint().ToString(), StringComparison.Ordinal)
                .Replace("FOLDER", workspace, StringComparison.Ordinal),
            ct);

        using var store = ParleyDatabase.OpenInMemory();
        await using var broker = LoopbackOperator.Start(store);
        using var between = new Between(new Uri(broker.Address).Port);
        using var channel = GrpcChannel.ForAddress(between.Address);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var inner = new StringWriter();
        var output = TextWriter.Synchronized(inner);
        string Said()
        {
            lock (output)
            {
                return inner.ToString();
            }
        }

        var node = NodeCommand.RunAsync(channel, between.Address, registry, output, cancellationToken: stopping.Token, keepTrying: keepTrying);

        for (var waited = 0; !Said().Contains("Can start:", StringComparison.Ordinal); waited++)
        {
            Assert.True(waited < 400, "the node never joined: " + Said());
            await Task.Delay(25, ct);
        }

        between.Dispose();
        await Task.Delay(laterMilliseconds, ct);
        await stopping.CancelAsync();

        Assert.Equal(0, await node.WaitAsync(TimeSpan.FromSeconds(20), ct));
        Assert.DoesNotContain("No broker is listening", Said(), StringComparison.Ordinal);
    }

    /// <summary>Passes on what comes to a port, as an SSH does, until it is ended.</summary>
    private sealed class Between : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<TcpClient> _held = [];
        private readonly int _to;

        public Between(int to)
        {
            _to = to;
            _listener.Start();
            _ = PassAsync();
        }

        public string Address => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

        public void Dispose()
        {
            _listener.Stop();

            lock (_held)
            {
                _held.ForEach(one => one.Dispose());
            }
        }

        private async Task PassAsync()
        {
            try
            {
                while (true)
                {
                    var from = await _listener.AcceptTcpClientAsync();
                    var to = new TcpClient();

                    lock (_held)
                    {
                        _held.AddRange([from, to]);
                    }

                    await to.ConnectAsync(IPAddress.Loopback, _to);
                    _ = CopyAsync(from, to);
                    _ = CopyAsync(to, from);
                }
            }
            catch (Exception ended) when (ended is SocketException or ObjectDisposedException or InvalidOperationException)
            {
                // It was ended.
            }
        }

        private static async Task CopyAsync(TcpClient from, TcpClient to)
        {
            try
            {
                await from.GetStream().CopyToAsync(to.GetStream());
            }
            catch (Exception ended) when (ended is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // It was ended.
            }
        }
    }
}
