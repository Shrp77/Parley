using System.Reflection;
using Parley.Client.Seating;
using Parley.Core;
using Xunit;

namespace Parley.Client.Tests;

/// <summary>
/// That a close which must not vote learns whether an exchange is a to-do from the exchange itself (SPEC.md §5.0, §5.3).
/// </summary>
/// <remarks>
/// The answer is three-way: a to-do, not one (or no such exchange), or unknown, for one that moved to another conversation
/// between the two reads. Unknown is never read as "not a to-do", since that close would then go ahead and could vote.
/// </remarks>
[Unit]
public sealed class TodoLookupTests
{
    private static readonly DateTimeOffset Ten = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("todo-7", true)]
    [InlineData(null, false)]
    [InlineData("0123456789abcdef", false)]
    public async Task An_exchange_is_a_todo_by_its_own_group(string? group, bool todo)
    {
        var broker = Located.Over("room", new ConversationExport([], [new ExchangeSnapshot(42, ExchangeState.Open, Ten, null, RequestGroup: group)]));

        Assert.Equal(todo, await TodoLookup.IsTodoAsync(broker, 42, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_exchange_the_store_does_not_have_is_no_todo()
    {
        var broker = Located.Over(null, new ConversationExport([], []));

        Assert.False(await TodoLookup.IsTodoAsync(broker, 42, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_exchange_that_moved_between_the_reads_is_unknown_not_no_todo()
    {
        var broker = Located.Over("room", new ConversationExport([], [new ExchangeSnapshot(41, ExchangeState.Open, Ten, null, RequestGroup: "todo-7")]));

        Assert.Null(await TodoLookup.IsTodoAsync(broker, 42, TestContext.Current.CancellationToken));
    }

    /// <summary>A broker that locates every exchange in one conversation and exports one answer, and nothing else.</summary>
    public class Located : DispatchProxy
    {
        private string? _conversation;
        private ConversationExport _export = new([], []);

        /// <summary>A stand-in broker.</summary>
        /// <param name="conversation">Where every exchange is, or null for none.</param>
        /// <param name="export">What any export answers.</param>
        /// <returns>The broker.</returns>
        public static IParleyBrokerClient Over(string? conversation, ConversationExport export)
        {
            var broker = Create<IParleyBrokerClient, Located>();

            ((Located)(object)broker)._conversation = conversation;
            ((Located)(object)broker)._export = export;

            return broker;
        }

        /// <inheritdoc/>
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            nameof(IParleyBrokerClient.LocateExchangeAsync) => Task.FromResult(_conversation),
            nameof(IParleyBrokerClient.ExportAsync) => Task.FromResult(_export),
            _ => throw new NotSupportedException(targetMethod?.Name),
        };
    }
}
