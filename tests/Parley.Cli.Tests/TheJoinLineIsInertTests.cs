using System.Text.Json;
using Parley.Configuration;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>That the node's join report prints what the registry holds with nothing a terminal or a log reader acts on.</summary>
/// <remarks>
/// <para>
/// A name once came from a repository's launch configuration (<c>PARLEY_AGENT</c>), which its agent can edit, and was not
/// held to the name grammar there. Printed raw, an escape sequence cleared the screen or wrote the clipboard, and a line
/// separator forged a line of the node's log, on every broker start and every rejoin (review, lens 2 run C on fc26cb8a).
/// </para>
/// <para>
/// Since 034 the name is the Agents registry's, and one that is not a role leaves its entry unusable, so it is never
/// announced. What is still printed from the file (a contested name, a key that is not an identity) stays inert.
/// </para>
/// </remarks>
[Integration]
public sealed class TheJoinLineIsInertTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("parley-join-inert-");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task A_hostile_name_or_key_in_the_registry_is_never_announced_and_every_line_is_inert()
    {
        var hostile = "inv" + (char)0x1B + "[2J" + (char)0x1B + "]52;c;SGVsbG8=" + (char)0x07;
        var hostileKey = "key" + (char)0x2029 + "FORGED key";

        var path = Catalogue(
            [(hostileKey, "orders", Workspace("four"))],
            (AgentIdentity.Mint(), "orders", Workspace("one")),
            (AgentIdentity.Mint(), hostile, Workspace("two")),
            (AgentIdentity.Mint(), "dup", Workspace("three")),
            (AgentIdentity.Mint(), "dup", Workspace("five")));
        var catalogue = NodeCatalogue.ReadFrom(path);

        var output = new StringWriter();

        await NodeCommand.ReportJoinedAsync(
            new Wire.Joined { Machine = "test" }, catalogue, project: null, "node.json", "http://127.0.0.1:1", output);

        var said = output.ToString();
        var joined = said.Split(Environment.NewLine).Single(line => line.Contains("Can start:", StringComparison.Ordinal));

        Assert.Contains("orders", joined, StringComparison.Ordinal);
        Assert.DoesNotContain("inv", joined, StringComparison.Ordinal);
        Assert.Contains("claimed by more than one catalogued workspace", said, StringComparison.Ordinal);
        Assert.Contains("FORGED key", said, StringComparison.Ordinal);

        foreach (var line in said.Split(Environment.NewLine))
        {
            Assert.DoesNotContain(line.EnumerateRunes(), PrintableLine.Breaks);
        }
    }

    [Fact]
    public async Task A_hostile_name_added_to_a_running_nodes_registry_is_not_offered_on_the_rejoin_line()
    {
        // The rejoin line names what the node now offers on every registry change: printed raw, a name added while the
        // node runs forged a line of its log (review, lens 3 sweep A on 44c8e1e6). A name that is not a role is not offered.
        var ct = TestContext.Current.CancellationToken;
        var hostile = "inv" + (char)0x1B + "[2J" + (char)0x2029 + "FORGED rejoin";
        var first = (AgentIdentity.Mint(), "orders", Workspace("one"));
        var path = Catalogue([], first);

        using var store = Parley.Store.ParleyDatabase.OpenInMemory();
        await using var broker = LoopbackOperator.Start(store);
        using var channel = Grpc.Net.Client.GrpcChannel.ForAddress(broker.Address);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var inner = new StringWriter();
        var output = TextWriter.Synchronized(inner);
        string Said() { lock (output) { return inner.ToString(); } }

        var node = NodeCommand.RunAsync(channel, broker.Address, path, output, cancellationToken: stopping.Token);

        try
        {
            await UntilAsync(() => Said().Contains("Can start:", StringComparison.Ordinal), "the node never joined: " + Said());

            // With an agent beside it that is offered, so the node has a change to rejoin for.
            _ = Catalogue(
                [],
                first,
                (AgentIdentity.Mint(), hostile, Workspace("two")),
                (AgentIdentity.Mint(), "billing", Workspace("three")));

            await UntilAsync(() => Said().Contains("Rejoining with:", StringComparison.Ordinal), "the node never rejoined: " + Said());
        }
        finally
        {
            await stopping.CancelAsync();

            try
            {
                _ = await node;
            }
            catch (Grpc.Core.RpcException ended) when (ended.StatusCode == Grpc.Core.StatusCode.Cancelled)
            {
                // Stopped by the test, which is how a node's loop ends.
            }
        }

        var rejoin = Said().Split(Environment.NewLine).Single(line => line.Contains("Rejoining with:", StringComparison.Ordinal));

        Assert.Contains("billing, orders", rejoin, StringComparison.Ordinal);
        Assert.DoesNotContain("FORGED rejoin", rejoin, StringComparison.Ordinal);
        Assert.DoesNotContain(rejoin.EnumerateRunes(), PrintableLine.Breaks);
    }

    private static async Task UntilAsync(Func<bool> condition, string because)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);

        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, because);
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }

    private string Workspace(string folder) => _root.CreateSubdirectory(folder).FullName;

    /// <summary>Writes the registry: each agent in project alpha, under a name, and any keys that are not identities.</summary>
    private string Catalogue(
        (string Key, string Name, string Workspace)[] strange,
        params (AgentIdentity Identity, string Name, string Workspace)[] agents)
    {
        var path = Path.Combine(_root.FullName, "node.json");
        var entries = agents
            .Select(agent => (Key: agent.Identity.ToString(), agent.Name, agent.Workspace))
            .Concat(strange)
            .Select(agent =>
                $"{JsonSerializer.Serialize(agent.Key)}: {{ \"name\": {JsonSerializer.Serialize(agent.Name)}, \"command\": \"claude\", "
                + $"\"workspace\": {JsonSerializer.Serialize(agent.Workspace)}, \"projects\": {{ \"alpha\": {{}} }} }}");

        File.WriteAllText(path, "{ \"agents\": { " + string.Join(", ", entries) + " } }");

        return path;
    }
}
