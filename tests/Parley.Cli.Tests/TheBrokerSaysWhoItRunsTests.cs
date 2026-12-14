using Grpc.Net.Client;
using Parley.Client;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>That every broker a process serves says which agents end with that process, as the process knows it (SPEC.md §14).</summary>
/// <remarks>
/// A safe stop rests on this answer alone for an agent here that works for a project another broker serves, or that was retired,
/// purged or withdrawn while it worked: no registry says that such an agent is in a turn.
/// </remarks>
[Integration]
public sealed class TheBrokerSaysWhoItRunsTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("parley-hosted-").FullName;

    /// <inheritdoc/>
    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task A_broker_answers_with_the_agents_its_process_runs_now()
    {
        var ct = TestContext.Current.CancellationToken;
        var project = new ProjectSettings(
            ProjectName.Create("orders"), Path.Combine(_directory, "parley.db"), $"http://127.0.0.1:{Loopback.FreePort()}", null);
        IReadOnlyList<HostedAgent> running = [new(AgentName.Create("billing@pc"), Working: true, BackgroundTasks: 2)];

        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var serving = ServeCommand.RunAsync(
            [project], null, TextWriter.Null, TextWriter.Null, running: () => running, cancellationToken: stopping.Token);

        try
        {
            Assert.True(await Loopback.AnswersAsync(project.Endpoint, ct), "the broker never came up");

            using var channel = GrpcChannel.ForAddress(project.Endpoint);
            var client = new BrokerClient(new Wire.Operators.OperatorsClient(channel));

            Assert.Equal(running, (await client.ImplementsAsync(ct)).Hosted);

            running = [];

            Assert.Empty((await client.ImplementsAsync(ct)).Hosted);
        }
        finally
        {
            await stopping.CancelAsync();
        }

        Assert.Equal(0, await serving.WaitAsync(TimeSpan.FromSeconds(30), ct));
    }

    [Fact]
    public void Parley_serve_hands_its_brokers_the_one_table_of_agents_it_runs()
    {
        // Left out, every broker would answer that it runs nobody, and a safe stop would cut off whom it was to wait for.
        Assert.Contains(
            "running: () => NodeCommand.Hosted(residents)",
            RepositoryFile.Read("src/Parley.Cli/Program.cs"),
            StringComparison.Ordinal);
    }
}
