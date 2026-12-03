using Dapper;
using Microsoft.Data.Sqlite;
using Parley.Core;
using Parley.Store;
using Xunit;

namespace Parley.Broker.Tests;

/// <summary>
/// A roadmap check merged by the project's coordinator once every agent asked has answered (SPEC.md §5.7, feature 046).
/// </summary>
/// <remarks>
/// Each merge is read back from the store as a message, never trusted from a return value: a merge reported and not written
/// is the failure that would leave the person waiting on a proposal nobody was asked for.
/// </remarks>
[Integration]
public sealed class CheckMergeTests : IDisposable
{
    private const string Conversation = "roadmap-1-check-20261203-101614";
    private const string Opening = "Roadmap merge: \"Release\" (roadmap #1).\n\nThe answers:\n\n";

    private static readonly DateTimeOffset T0 = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
    private static readonly AgentName Orders = AgentName.Create("orders@test");
    private static readonly AgentName Billing = AgentName.Create("billing@test");
    private static readonly AgentName Inventory = AgentName.Create("inventory@test");
    private static readonly AgentName Person = AgentName.Create("human-user@test");

    private readonly SqliteConnection _connection = ParleyDatabase.OpenInMemory();
    private readonly Broker _broker;
    private readonly OperatorConsole _console;

    public CheckMergeTests()
    {
        _connection.Execute(
            """
            INSERT INTO nodes (machine, connected, first_seen_utc) VALUES ('test', 1, '2026-12-01T00:00:00.0000000Z');
            INSERT INTO agents (name, adapter, tier, status) VALUES
                ('orders@test', 'claude-code', 'full', 'active'),
                ('billing@test', 'claude-code', 'full', 'active'),
                ('inventory@test', 'claude-code', 'full', 'active'),
                ('human-user@test', 'parley-console', 'pull', 'active'),
                ('parley-facilitator@test', 'parley-facilitator', 'pull', 'active');
            INSERT INTO roadmaps (id, number, title, origin, created_utc, updated_utc)
            VALUES (1, 1, 'Release', 'proposed', '2026-12-03T09:00:00Z', '2026-12-03T09:00:00Z');
            """);

        _broker = new Broker(_connection, BrokerOptions.Default);
        _broker.ServeFrom(T0);
        _console = new OperatorConsole(_connection);
    }

    public void Dispose() => _connection.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<long> AskAsync(AgentName to, int minute)
    {
        var sent = await _broker.RequestAsync(
            Person, to, Requests.Model, Requests.Request($"How does the roadmap stand for {to.Role}?"), T0.AddMinutes(minute),
            Conversation, Ct);

        Assert.True(sent.Exchange is not null, $"refused: {sent.Admission.Rejection}");

        return sent.Exchange!.Id;
    }

    private Task<SayOutcome> AnswerAsync(long exchange, AgentName from, int minute) =>
        _broker.ResultAsync(exchange, from, Requests.Model, Requests.Result(), T0.AddMinutes(minute), Ct);

    private async Task<(long Billing, long Orders)> CheckAsync(bool merge = true, string? opening = Opening)
    {
        var billing = await AskAsync(Billing, 1);
        var orders = await AskAsync(Orders, 2);

        var (refusal, merges) = await _console.BeginRoadmapCheckAsync(Conversation, 1, merge, merge ? opening : null, T0.AddMinutes(3), Ct);

        Assert.Equal(CheckRecordRefusal.None, refusal);
        Assert.Empty(merges);

        return (billing, orders);
    }

    // Settable rather than positional: an empty result reports an expression column as a blob, which no constructor matches.
    private sealed class Sent
    {
        public long ExchangeId { get; init; }

        public string From { get; init; } = "";

        public string To { get; init; } = "";

        public string Responder { get; init; } = "";

        public string Ask { get; init; } = "";

        public string ConversationId { get; init; } = "";
    }

    private IReadOnlyList<Sent> Merges() => [.. _connection.Query<Sent>(
        """
        SELECT exchange_id AS ExchangeId, from_agent AS "From", to_agent AS "To", responder_model AS Responder,
               CAST(json_extract(payload_json, '$.ask') AS TEXT) AS Ask, conversation_id AS ConversationId
          FROM messages WHERE responder_model = 'parley:merge' ORDER BY id;
        """)];

    private Task NameAsync(AgentName agent) => _console.SetCoordinatorAsync(agent, T0, Ct);

    [Fact]
    public async Task The_last_answer_sends_one_merge_from_the_person_to_the_coordinator_quoting_every_answer()
    {
        await NameAsync(Orders);
        var (billing, orders) = await CheckAsync();

        Assert.Empty((await AnswerAsync(billing, Billing, 4)).Merges);
        Assert.Empty(Merges());

        var last = await AnswerAsync(orders, Orders, 5);

        Assert.True(last.Succeeded);
        var merge = Assert.Single(Merges());
        Assert.Equal([new MergeSent(Conversation, merge.ExchangeId, Orders)], last.Merges);
        Assert.Equal((Person.Value, Orders.Value, Responder.Merge, Conversation), (merge.From, merge.To, merge.Responder, merge.ConversationId));
        Assert.StartsWith(Opening.TrimEnd(), merge.Ask, StringComparison.Ordinal);
        Assert.Contains($"billing@test said in {Conversation}:", merge.Ask, StringComparison.Ordinal);
        Assert.Contains($"orders@test said in {Conversation}:", merge.Ask, StringComparison.Ordinal);
        Assert.DoesNotContain("Not answered yet", merge.Ask, StringComparison.Ordinal);

        var check = await _console.RoadmapCheckAsync(Conversation, Ct);
        Assert.Equal(merge.ExchangeId, check!.MergedExchange);
        Assert.False(check.Due);
    }

    [Fact]
    public async Task A_check_is_merged_once_however_often_it_is_looked_at()
    {
        await NameAsync(Orders);
        var (billing, orders) = await CheckAsync();
        _ = await AnswerAsync(billing, Billing, 4);
        _ = await AnswerAsync(orders, Orders, 5);

        Assert.Empty((await _broker.TickAsync(T0.AddMinutes(6), Ct)).Merges);
        Assert.Empty((await _broker.TickAsync(T0.AddMinutes(7), Ct)).Merges);

        var again = await _console.MergeCheckNowAsync(Conversation, T0.AddMinutes(8), Ct);

        Assert.Null(again.Sent);
        Assert.Contains("merged already", again.Refusal, StringComparison.Ordinal);
        Assert.Single(Merges());
    }

    [Fact]
    public async Task With_the_merge_off_nothing_is_sent()
    {
        await NameAsync(Orders);
        var (billing, orders) = await CheckAsync(merge: false);

        _ = await AnswerAsync(billing, Billing, 4);
        Assert.Empty((await AnswerAsync(orders, Orders, 5)).Merges);
        Assert.Empty((await _broker.TickAsync(T0.AddMinutes(6), Ct)).Merges);

        var now = await _console.MergeCheckNowAsync(Conversation, T0.AddMinutes(7), Ct);

        Assert.Null(now.Sent);
        Assert.Contains("merge off", now.Refusal, StringComparison.Ordinal);
        Assert.Empty(Merges());
    }

    [Fact]
    public async Task The_persons_close_ends_the_wait_and_the_pass_sends_it_without_quoting_the_notice()
    {
        await NameAsync(Inventory);
        var (billing, orders) = await CheckAsync();
        _ = await AnswerAsync(billing, Billing, 4);

        Assert.NotNull(await _console.CloseRequestAsync(orders, "not needed", T0.AddMinutes(5), Ct));

        var tick = await _broker.TickAsync(T0.AddMinutes(6), Ct);

        var merge = Assert.Single(Merges());
        Assert.Equal([new MergeSent(Conversation, merge.ExchangeId, Inventory)], tick.Merges);
        Assert.Contains("billing@test said in", merge.Ask, StringComparison.Ordinal);
        Assert.DoesNotContain("Parley noted", merge.Ask, StringComparison.Ordinal);
        Assert.DoesNotContain("orders@test said in", merge.Ask, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Retiring_an_agent_asked_ends_the_wait_for_it()
    {
        await NameAsync(Inventory);
        var (billing, _) = await CheckAsync();
        _ = await AnswerAsync(billing, Billing, 4);

        Assert.True(await _console.RetireAsync(Orders, Ct));

        Assert.Single((await _broker.TickAsync(T0.AddMinutes(6), Ct)).Merges);
    }

    [Fact]
    public async Task Merge_now_sends_what_is_in_and_names_who_has_not_answered()
    {
        await NameAsync(Inventory);
        var (billing, _) = await CheckAsync();
        _ = await AnswerAsync(billing, Billing, 4);

        var now = await _console.MergeCheckNowAsync(Conversation, T0.AddMinutes(5), Ct);

        Assert.NotNull(now.Sent);
        var merge = Assert.Single(Merges());
        Assert.EndsWith("Not answered yet: orders@test.", merge.Ask, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_no_coordinator_nothing_is_sent_the_answer_stands_and_naming_one_then_merge_now_sends_it()
    {
        var (billing, orders) = await CheckAsync();
        _ = await AnswerAsync(billing, Billing, 4);

        var last = await AnswerAsync(orders, Orders, 5);

        Assert.True(last.Succeeded);
        Assert.Equal("complete", _connection.ExecuteScalar<string>("SELECT outcome FROM exchanges WHERE id = @X;", new { X = orders }));
        Assert.Empty(Merges());
        Assert.Equal(CheckMergeProblem.NoCoordinator, (await _console.RoadmapCheckAsync(Conversation, Ct))!.Problem);

        // Not tried again by the pass: the person is told and decides.
        Assert.Empty((await _broker.TickAsync(T0.AddMinutes(6), Ct)).Merges);

        await NameAsync(Inventory);
        var now = await _console.MergeCheckNowAsync(Conversation, T0.AddMinutes(7), Ct);

        Assert.NotNull(now.Sent);
        var check = await _console.RoadmapCheckAsync(Conversation, Ct);
        Assert.Equal(CheckMergeProblem.None, check!.Problem);
        Assert.Equal(now.Sent!.ExchangeId, check.MergedExchange);
    }

    [Fact]
    public async Task A_merge_longer_than_a_message_is_not_sent_and_the_answer_that_made_it_due_stands()
    {
        await NameAsync(Inventory);
        var (billing, orders) = await CheckAsync(opening: new string('x', MessageLimits.MaxPayloadCharacters - 10));
        _ = await AnswerAsync(billing, Billing, 4);

        var last = await AnswerAsync(orders, Orders, 5);

        Assert.True(last.Succeeded);
        Assert.Empty(last.Merges);
        Assert.Empty(Merges());
        Assert.Equal(CheckMergeProblem.TooLong, (await _console.RoadmapCheckAsync(Conversation, Ct))!.Problem);
    }

    [Fact]
    public async Task A_closed_conversation_is_said_and_nothing_is_sent()
    {
        await NameAsync(Inventory);
        _ = await CheckAsync();

        Assert.True(await _console.ForceConcludeAsync(Conversation, null, T0.AddMinutes(4), Ct));
        _ = await _broker.TickAsync(T0.AddMinutes(5), Ct);

        Assert.Empty(Merges());
        Assert.Equal(CheckMergeProblem.ConversationClosed, (await _console.RoadmapCheckAsync(Conversation, Ct))!.Problem);
    }

    [Fact]
    public async Task A_check_recorded_after_every_answer_is_merged_at_once()
    {
        await NameAsync(Inventory);
        var billing = await AskAsync(Billing, 1);
        _ = await AnswerAsync(billing, Billing, 2);

        var (refusal, merges) = await _console.BeginRoadmapCheckAsync(Conversation, 1, true, Opening, T0.AddMinutes(3), Ct);

        Assert.Equal(CheckRecordRefusal.None, refusal);
        Assert.Single(merges);
        Assert.Single(Merges());
    }

    [Fact]
    public async Task A_frozen_coordinator_is_still_sent_the_merge_which_waits_for_it()
    {
        await NameAsync(Inventory);
        Assert.True(await _console.FreezeAgentAsync(Inventory, T0, "11111111-1111-1111-1111-111111111111", false, Ct));
        var (billing, orders) = await CheckAsync();
        _ = await AnswerAsync(billing, Billing, 4);

        Assert.Single((await AnswerAsync(orders, Orders, 5)).Merges);
    }

    [Fact]
    public async Task Retiring_the_coordinator_leaves_the_project_with_none()
    {
        await NameAsync(Orders);
        Assert.Equal(Orders, await _console.CoordinatorAsync(Ct));

        Assert.True(await _console.RetireAsync(Orders, Ct));
        Assert.Null(await _console.CoordinatorAsync(Ct));

        Assert.True(await _console.ReinstateAsync(Orders, Ct));
        Assert.Null(await _console.CoordinatorAsync(Ct));
    }

    [Fact]
    public async Task Only_the_persons_Requests_in_the_conversation_are_asked()
    {
        var agents = await _broker.RequestAsync(
            Orders, Billing, Requests.Model, Requests.Request("an agent's own ask"), T0, Conversation, Ct);
        Assert.NotNull(agents.Exchange);

        var (refusal, _) = await _console.BeginRoadmapCheckAsync(Conversation, 1, true, Opening, T0.AddMinutes(1), Ct);

        Assert.Equal(CheckRecordRefusal.NothingAsked, refusal);
    }

    [Fact]
    public async Task A_roadmaps_checks_are_its_recorded_ones_newest_first_and_never_a_conversation_named_like_one()
    {
        _ = await CheckAsync();

        // A conversation shaped like a check's name, which nothing recorded.
        _connection.Execute("INSERT INTO conversations (id, state, opened_utc) VALUES ('roadmap-1-check-20261203-235959', 'OPEN', '2026-12-03T23:59:59Z');");

        var later = await _broker.RequestAsync(
            Person, Billing, Requests.Model, Requests.Request("And now?"), T0.AddMinutes(5), "roadmap-1-check-20261203-110000", Ct);
        Assert.NotNull(later.Exchange);
        Assert.Equal(CheckRecordRefusal.None,
            (await _console.BeginRoadmapCheckAsync("roadmap-1-check-20261203-110000", 1, false, null, T0.AddMinutes(6), Ct)).Refusal);

        var checks = await _console.RoadmapChecksAsync(1, Ct);

        Assert.Equal(["roadmap-1-check-20261203-110000", Conversation], checks.Select(check => check.ConversationId));
        Assert.Empty(await _console.RoadmapChecksAsync(2, Ct));
    }

    [Fact]
    public void No_agent_operation_reads_or_names_the_coordinator_or_a_check()
    {
        // SC-004: the coordinator is given nothing an agent lacks, so nothing an agent can call mentions it.
        var agentOperations = typeof(Broker)
            .GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Select(method => method.Name)
            .ToList();

        Assert.NotEmpty(agentOperations);
        Assert.DoesNotContain(agentOperations, name =>
            name.Contains("Coordinator", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Check", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Merge", StringComparison.OrdinalIgnoreCase));
    }
}
