using Parley.Store;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>
/// A test cannot start two loopback brokers over one connection at once, because each would use it from its own thread.
/// </summary>
[Integration]
public sealed class OneLoopbackBrokerPerConnectionTests
{
    [Fact]
    public async Task A_second_live_broker_over_one_connection_is_refused()
    {
        using var connection = ParleyDatabase.OpenInMemory();

        await using var first = LoopbackOperator.Start(connection);

        var refused = Assert.Throws<InvalidOperationException>(() => LoopbackOperator.Start(connection));

        Assert.Contains("its own connection", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_broker_started_after_the_last_one_ended_is_allowed()
    {
        using var connection = ParleyDatabase.OpenInMemory();

        await (await Started(connection)).DisposeAsync();

        await using var again = LoopbackOperator.Start(connection);

        Assert.NotNull(again.Address);
    }

    [Fact]
    public async Task Two_brokers_over_two_connections_run_side_by_side()
    {
        using var one = ParleyDatabase.OpenInMemory();
        using var two = ParleyDatabase.OpenInMemory();

        await using var first = LoopbackOperator.Start(one);
        await using var second = LoopbackOperator.Start(two);

        Assert.NotEqual(first.Address, second.Address);
    }

    private static Task<LoopbackOperator> Started(Microsoft.Data.Sqlite.SqliteConnection connection) =>
        Task.FromResult(LoopbackOperator.Start(connection));
}
