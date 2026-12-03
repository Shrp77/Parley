using Parley.Core;
using Parley.Setup;
using Parley.Store;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// That <c>parley waiting</c> with no agent says, where the hook reads it, which project it could not ask (review, round 16,
/// PR #122).
/// </summary>
/// <remarks>
/// The hook reads only standard output, and a project whose broker failed was named only on standard error, so counts
/// missing that project read as complete.
/// </remarks>
[Integration]
public sealed class WaitingHereTests
{
    private static readonly AgentName Orders = AgentName.Create("orders@" + TestMachine.Name);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_project_whose_broker_did_not_answer_is_named_after_the_counts_on_standard_output_too()
    {
        using var store = ParleyDatabase.OpenInMemory();

        await new AgentRepository(store).UpsertAsync(
            new AgentRecord(Orders, "mcp", AgentTier.Full, null, null, null, false, AgentStatus.Active), Ct);

        await using var acme = LoopbackOperator.Start(store);

        var here = new RepositoryAgent(Orders, [new RepositoryInclusion("acme", acme.Address), new RepositoryInclusion("beta", "http://127.0.0.1:1")]);
        var output = new StringWriter();
        var error = new StringWriter();

        var code = await WaitingHere.RunAsync(here, string.Empty, null, withFiles: true, withOwed: true, output, error, withReach: true);

        Assert.Equal(0, code);

        var lines = output.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(2, lines.Length);
        Assert.Equal("0 0 0 0", lines[0]);
        Assert.StartsWith("not reached: beta (", lines[1], StringComparison.Ordinal);
        Assert.Contains("beta: ", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_the_flag_a_project_not_reached_adds_nothing_to_standard_output()
    {
        // Round 17: an older hook reads every word on standard output as a count, so the line is printed only when asked.
        using var store = ParleyDatabase.OpenInMemory();

        await new AgentRepository(store).UpsertAsync(
            new AgentRecord(Orders, "mcp", AgentTier.Full, null, null, null, false, AgentStatus.Active), Ct);

        await using var acme = LoopbackOperator.Start(store);

        var here = new RepositoryAgent(Orders, [new RepositoryInclusion("acme", acme.Address), new RepositoryInclusion("beta", "http://127.0.0.1:1")]);
        var output = new StringWriter();
        var error = new StringWriter();

        Assert.Equal(0, await WaitingHere.RunAsync(here, string.Empty, null, true, true, output, error));
        Assert.Equal("0 0 0 0", output.ToString().Trim());
        Assert.Contains("beta: ", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_project_answering_prints_the_counts_alone()
    {
        using var store = ParleyDatabase.OpenInMemory();

        await new AgentRepository(store).UpsertAsync(
            new AgentRecord(Orders, "mcp", AgentTier.Full, null, null, null, false, AgentStatus.Active), Ct);

        await using var acme = LoopbackOperator.Start(store);

        var output = new StringWriter();

        var code = await WaitingHere.RunAsync(
            new RepositoryAgent(Orders, [new RepositoryInclusion("acme", acme.Address)]), string.Empty, null, false, false,
            output, new StringWriter());

        Assert.Equal(0, code);
        Assert.Equal("0 0", output.ToString().Trim());
    }
}
