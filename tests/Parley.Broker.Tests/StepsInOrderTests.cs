using Dapper;
using Microsoft.Data.Sqlite;
using Parley.Core;
using Parley.Store;
using Xunit;

namespace Parley.Broker.Tests;

/// <summary>To-dos a Result hands over in order: what is held, what opens the next, and what ends them (SPEC.md §5.3).</summary>
[Integration]
public sealed class StepsInOrderTests : IDisposable
{
    private const string Conversation = "spring-prices";
    private const string First = "Merge orders PR #152";
    private const string Second = "Merge orders PR #155";
    private const string Third = "Turn on the spring prices";

    private static readonly DateTimeOffset T0 = new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);
    private static readonly AgentName Orders = AgentName.Create("orders@test");
    private static readonly AgentName Billing = AgentName.Create("billing@test");
    private static readonly AgentName Person = AgentName.Create("human-user@test");

    private readonly SqliteConnection _connection = ParleyDatabase.OpenInMemory();
    private readonly Broker _broker;
    private readonly OperatorConsole _console;
    private int _minute;

    public StepsInOrderTests()
    {
        Seed(_connection);

        _broker = new Broker(_connection, BrokerOptions.Default);
        _broker.ServeFrom(T0);
        _console = new OperatorConsole(_connection);
    }

    public void Dispose() => _connection.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Seed(SqliteConnection connection) => connection.Execute(
        """
        INSERT INTO nodes (machine, connected, first_seen_utc) VALUES ('test', 1, '2026-12-01T00:00:00.0000000Z');
        INSERT INTO agents (name, adapter, tier, status) VALUES
            ('orders@test', 'claude-code', 'full', 'active'),
            ('billing@test', 'claude-code', 'full', 'active'),
            ('human-user@test', 'parley-console', 'pull', 'active'),
            ('parley-facilitator@test', 'parley-facilitator', 'pull', 'active');
        """);

    private DateTimeOffset Next() => T0.AddMinutes(++_minute);

    private async Task<long> AskAsync(AgentName from, AgentName to, string ask, string conversation = Conversation)
    {
        var sent = await _broker.RequestAsync(from, to, Requests.Model, Requests.Request(ask), Next(), conversation, Ct);

        Assert.True(sent.Exchange is not null, $"refused: {sent.Admission.Rejection}");

        return sent.Exchange!.Id;
    }

    /// <summary>The person's Request to an agent, answered with steps in order.</summary>
    private async Task<(long Result, IReadOnlyList<TodoOpened> Todos)> HandOverAsync(params string[] lines)
    {
        var asked = await AskAsync(Person, Orders, $"put the prices live, take {_minute}");
        var said = await _broker.ResultAsync(
            asked, Orders, Requests.Model, Requests.Result(), Next(), Ct, todos: lines, todosInOrder: true);

        Assert.True(said.Succeeded, $"refused: {said.Error}");

        return (asked, said.Todos);
    }

    private Task<SayOutcome> AnswerAsync(long exchange, string outcome = "done") => _broker.ResultAsync(
        exchange, Person, Requests.Model,Requests.Result((PayloadShape.WholeRequest, outcome)), Next(), Ct);

    private Task<SayOutcome> SayAsync(long exchange, AgentName from, bool accept = false, bool withdraw = false) =>
        _broker.ClarifyAsync(
            exchange, from, Requests.Model, Requests.Clarify("one line"), Next(), Ct,
            acceptReply: accept, withdraw: withdraw);

    /// <summary>Every to-do the person is asked for now, in the order they were opened.</summary>
    private IReadOnlyList<(long Id, string Ask, string Group, string Conversation)> Open() =>
        [.. _connection.Query<(long, string, string, string)>(
            """
            SELECT e.id, json_extract(m.payload_json, '$.ask'), coalesce(e.request_group, ''), e.conversation_id
              FROM exchanges AS e JOIN messages AS m ON m.exchange_id = e.id AND m.type = 'request'
             WHERE e.state = 'OPEN' AND e.receiver = 'human-user@test' ORDER BY e.id;
            """)];

    private IReadOnlyList<string> HeldUnder(long exchange) => [.. _connection.Query<string>(
        "SELECT line FROM held_steps WHERE exchange_id = @X ORDER BY position;", new { X = exchange })];

    private long Held() => _connection.ExecuteScalar<long>("SELECT count(*) FROM held_steps;");

    private async Task<IReadOnlyList<DeliveredMessage>> CollectAsync(AgentName agent) =>
        (await _broker.CollectInboxAsync(agent, new InboxHolds(), cancellationToken: Ct)).Inbox.Messages;

    private async Task<StepsAfter> ToldAsync(AgentName agent, long ended) =>
        Assert.Single(await CollectAsync(agent), m => m.Message.ExchangeId == ended && m.Message.Type == MessageType.Result).Steps
            ?? throw new Xunit.Sdk.XunitException("The message said nothing of the steps.");

    [Fact]
    public async Task Only_the_first_is_opened_and_the_rest_are_held_under_it()
    {
        var (result, todos) = await HandOverAsync(First, Second, Third);

        var open = Assert.Single(Open());

        Assert.Equal((First, ResultTodos.GroupFor(result), Conversation), (open.Ask, open.Group, open.Conversation));
        Assert.Equal([Second, Third], HeldUnder(open.Id));
        Assert.Equal(
            [new TodoOpened(open.Id, First, false), new TodoOpened(open.Id, Second, false, Held: true), new TodoOpened(open.Id, Third, false, Held: true)],
            todos);
    }

    [Fact]
    public async Task Three_steps_take_three_presses_and_never_more_than_one_is_open()
    {
        var (result, _) = await HandOverAsync(First, Second, Third);

        foreach (var (line, held) in new[] { (First, 2), (Second, 1), (Third, 0) })
        {
            var open = Assert.Single(Open());

            Assert.Equal((line, ResultTodos.GroupFor(result)), (open.Ask, open.Group));
            Assert.Equal(held, HeldUnder(open.Id).Count);

            Assert.True((await AnswerAsync(open.Id)).Succeeded);
        }

        Assert.Empty(Open());
        Assert.Equal(0, Held());
    }

    [Fact]
    public async Task The_agent_is_told_which_step_was_opened_beside_the_persons_result()
    {
        var (_, todos) = await HandOverAsync(First, Second, Third);

        await AnswerAsync(todos[0].ExchangeId);

        var next = Assert.Single(Open());
        var told = await ToldAsync(Orders, todos[0].ExchangeId);

        Assert.Equal((todos[0].ExchangeId, next.Id, Second), (told.ExchangeId, told.NextExchange, told.NextLine));
        Assert.Empty(told.NotHandedOver);
    }

    [Fact]
    public async Task The_agents_closing_note_after_the_persons_reply_opens_the_next()
    {
        var (_, todos) = await HandOverAsync(First, Second, Third);
        var first = todos[0].ExchangeId;

        Assert.True((await SayAsync(first, Person)).Succeeded);

        // Writing back on it ends nothing.
        Assert.Equal([Second, Third], HeldUnder(first));

        var said = await SayAsync(first, Orders, accept: true);
        var next = Assert.Single(Open());
        var after = Assert.Single(said.Steps);

        Assert.True(said.Accepted);
        Assert.Equal((Second, first, next.Id, Second), (next.Ask, after.ExchangeId, after.NextExchange, after.NextLine));
        Assert.Equal([Third], HeldUnder(next.Id));
    }

    [Fact]
    public async Task A_blocked_result_opens_nothing_and_tells_the_agent_what_was_not_handed_over()
    {
        var (_, todos) = await HandOverAsync(First, Second, Third);

        Assert.True((await AnswerAsync(todos[0].ExchangeId, "blocked:permission")).Succeeded);

        await AssertDroppedAsync(todos[0].ExchangeId);
    }

    [Fact]
    public async Task The_persons_close_opens_nothing_and_tells_the_agent_what_was_not_handed_over()
    {
        var (_, todos) = await HandOverAsync(First, Second, Third);

        Assert.NotNull(await _console.CloseRequestAsync(todos[0].ExchangeId, null, Next(), Ct));

        await AssertDroppedAsync(todos[0].ExchangeId);
    }

    [Fact]
    public async Task Closing_the_conversation_opens_nothing_and_tells_the_agent_what_was_not_handed_over()
    {
        var (_, todos) = await HandOverAsync(First, Second, Third);

        Assert.True(await _console.ForceConcludeAsync(Conversation, null, Next(), Ct));

        await AssertDroppedAsync(todos[0].ExchangeId);
    }

    private async Task AssertDroppedAsync(long ended)
    {
        Assert.Empty(Open());
        Assert.Equal(0, Held());

        var told = await ToldAsync(Orders, ended);

        Assert.Null(told.NextExchange);
        Assert.Equal([Second, Third], told.NotHandedOver);

        // The person's own copy of a close says nothing of steps: they are the agent's words, for the agent.
        Assert.All(await CollectAsync(Person), m => Assert.Null(m.Steps));
    }

    [Fact]
    public async Task Withdrawing_the_first_ends_the_rest_and_the_reply_names_them()
    {
        var (_, todos) = await HandOverAsync(First, Second, Third);

        var said = await SayAsync(todos[0].ExchangeId, Orders, withdraw: true);

        Assert.True(said.Withdrawn);
        AssertNamesBoth(said, todos[0].ExchangeId);

        // The reply may never have arrived, and the act cannot be repeated: the record says it again, in the agent's name.
        Assert.False((await SayAsync(todos[0].ExchangeId, Orders, withdraw: true)).Succeeded);
        await AssertTheRecordNamesBothAsync(todos[0].ExchangeId);
    }

    private async Task AssertTheRecordNamesBothAsync(long exchange)
    {
        var read = await _broker.ReadExchangeAsync(Billing, exchange, 0, Next(), Ct);

        // Said without claiming more: what they waited for may have been done, and may have been another exchange.
        Assert.Contains(
            $"steps `orders@test` had put in order when a message in exchange {exchange} ended what they waited for. "
            + "None under not_handed_over was put to the person from here; another exchange may ask for one.",
            read.HeldStepsEnvelope,
            StringComparison.Ordinal);
        Assert.Contains($"{{\"not_handed_over\":[\"{Second}\",\"{Third}\"]}}", read.HeldStepsEnvelope, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_agents_closing_note_records_a_next_step_that_could_not_be_opened()
    {
        var (_, todos) = await HandOverAsync(First, Second, Third);
        await SayAsync(todos[0].ExchangeId, Person);
        await _connection.ExecuteAsync("UPDATE agents SET status = 'retired' WHERE name = 'orders@test';");

        var said = await SayAsync(todos[0].ExchangeId, Orders, accept: true);

        AssertNamesBoth(said, todos[0].ExchangeId);
        await AssertTheRecordNamesBothAsync(todos[0].ExchangeId);
    }

    [Fact]
    public async Task The_agents_closing_note_records_the_next_step_that_opened()
    {
        var (_, todos) = await HandOverAsync(First, Second, Third);
        await SayAsync(todos[0].ExchangeId, Person);

        Assert.True((await SayAsync(todos[0].ExchangeId, Orders, accept: true)).Succeeded);

        // Its reply may be lost, and then only the record names the exchange that opened.
        var next = Assert.Single(Open()).Id;
        var read = await _broker.ReadExchangeAsync(Orders, todos[0].ExchangeId, 0, Next(), Ct);

        Assert.Contains($"next_opened is the one the person was then asked for, or had been already, as exchange {next}.", read.HeldStepsEnvelope, StringComparison.Ordinal);
        Assert.Contains(
            $"{{\"next_opened\":{{\"exchange_id\":{next},\"todo\":\"{Second}\"}},\"not_handed_over\":[]}}",
            read.HeldStepsEnvelope,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Settling_the_first_ends_the_rest_and_the_reply_names_them()
    {
        var (_, todos) = await HandOverAsync(First, Second, Third);
        var later = await AskAsync(Person, Orders, "I merged both already");

        var said = await _broker.ResultAsync(
            later, Orders, Requests.Model, Requests.Result(), Next(), Ct, settles: [todos[0].ExchangeId]);

        Assert.Equal([todos[0].ExchangeId], said.Settled);
        AssertNamesBoth(said, todos[0].ExchangeId);
        await AssertTheRecordNamesBothAsync(later);

        // The reply is the person's to read, and the steps are the agent's own: they are told nothing of them.
        Assert.Null(Assert.Single(await CollectAsync(Person), m => m.Message.ExchangeId == later).Steps);
    }

    private void AssertNamesBoth(SayOutcome said, long ended)
    {
        var after = Assert.Single(said.Steps);

        Assert.Equal((ended, (long?)null), (after.ExchangeId, after.NextExchange));
        Assert.Equal([Second, Third], after.NotHandedOver);
        Assert.Empty(Open());
        Assert.Equal(0, Held());
    }

    [Fact]
    public async Task A_reply_that_may_not_settle_leaves_the_steps_held()
    {
        var (_, todos) = await HandOverAsync(First, Second, Third);
        var later = await AskAsync(Person, Orders, "I merged both already");

        var said = await _broker.ResultAsync(
            later, Orders, Requests.Model, Requests.Result(), Next(), Ct, settles: [todos[0].ExchangeId, 999]);

        Assert.False(said.Succeeded);
        Assert.Equal([Second, Third], HeldUnder(todos[0].ExchangeId));
    }

    [Fact]
    public async Task A_step_done_is_no_yes_to_a_poll_while_another_follows_and_the_last_one_is()
    {
        var (_, todos) = await HandOverAsync(First, Second);

        _ = await _broker.ConcludeAsync(Conversation, Orders, finished: true, Next(), Ct);
        await AnswerAsync(todos[0].ExchangeId);

        // The poll goes on, unanswered by the person, and the next step waits on them.
        Assert.Equal("CLOSING", State());
        Assert.Null(VoteOf(Person));
        Assert.Equal("done", VoteOf(Orders));

        await AnswerAsync(Assert.Single(Open()).Id);

        Assert.Equal("CLOSED", State());
    }

    [Fact]
    public async Task Closing_a_step_with_others_behind_it_is_the_persons_yes_as_closing_the_last_todo_is()
    {
        var (_, todos) = await HandOverAsync(First, Second);

        _ = await _broker.ConcludeAsync(Conversation, Orders, finished: true, Next(), Ct);
        await _console.CloseRequestAsync(todos[0].ExchangeId, null, Next(), Ct);

        // The steps ended with it, so it was the last thing they owed there.
        Assert.Equal("CLOSED", State());
    }

    private string State() =>
        _connection.ExecuteScalar<string>("SELECT state FROM conversations WHERE id = @C;", new { C = Conversation })!;

    private string? VoteOf(AgentName agent) => _connection.ExecuteScalar<string?>(
        "SELECT vote FROM conversation_participants WHERE conversation_id = @C AND agent = @A;",
        new { C = Conversation, A = agent.Value });

    [Fact]
    public async Task A_next_step_already_asked_for_is_not_opened_twice_and_the_rest_wait_behind_it()
    {
        // The agent asked for the second step itself, as an ordinary Request with steps of its own behind it.
        var (_, todos) = await HandOverAsync(First, Second, Third);
        var existing = await AskAsync(Orders, Person, Second);
        var (_, again) = await HandOverAsync(Second, "Tell the shops");

        Assert.Equal((existing, true), (again[0].ExchangeId, again[0].AlreadyOpen));
        Assert.Equal((existing, true), (again[1].ExchangeId, again[1].Held));

        await AnswerAsync(todos[0].ExchangeId);

        Assert.Equal(existing, Assert.Single(Open()).Id);
        Assert.Equal(["Tell the shops", Third], HeldUnder(existing));
        Assert.Equal(existing, (await ToldAsync(Orders, todos[0].ExchangeId)).NextExchange);
    }

    [Fact]
    public async Task Each_step_keeps_the_result_it_came_from_behind_a_request_that_was_open_already()
    {
        var existing = await AskAsync(Orders, Person, First);
        var (result, _) = await HandOverAsync(First, Second);

        await AnswerAsync(existing);

        Assert.Equal((Second, ResultTodos.GroupFor(result)), (Open()[0].Ask, Open()[0].Group));
    }

    [Fact]
    public async Task The_same_steps_handed_over_again_are_not_held_twice()
    {
        var (_, todos) = await HandOverAsync(First, Second, Third);
        var (_, again) = await HandOverAsync(First, Second, Third);

        Assert.Equal([Second, Third], HeldUnder(todos[0].ExchangeId));
        Assert.All(again, todo => Assert.Equal(todos[0].ExchangeId, todo.ExchangeId));
        Assert.All(again.Skip(1), todo => Assert.True(todo.Held));
    }

    [Fact]
    public async Task Past_the_most_an_exchange_holds_a_step_is_named_as_not_handed_over()
    {
        for (var batch = 0; batch < 2; batch++)
        {
            await HandOverAsync([First, .. Enumerable.Range(1, 9).Select(n => $"step {batch}-{n}")]);
        }

        var (_, last) = await HandOverAsync([First, "step 3-1", "step 3-2", "step 3-3"]);

        Assert.Equal(ResultTodos.MostHeld, HeldUnder(last[0].ExchangeId).Count);
        Assert.Equal([null, null, null, "too_many_held"], last.Select(todo => todo.NotOpened));
        Assert.Equal(0, last[3].ExchangeId);
    }

    [Fact]
    public async Task A_retired_agent_is_still_told_done_and_its_next_step_is_not_opened()
    {
        var (_, todos) = await HandOverAsync(First, Second, Third);

        Assert.True(await _console.RetireAsync(Orders, Ct));

        // Retiring ends no exchange, so the steps stay where they are.
        Assert.Equal([Second, Third], HeldUnder(todos[0].ExchangeId));

        var said = await AnswerAsync(todos[0].ExchangeId);

        Assert.True(said.Succeeded, $"refused: {said.Error}");
        Assert.Equal([Second, Third], Assert.Single(said.Steps).NotHandedOver);
        Assert.Empty(Open());
        Assert.Equal(0, Held());
    }

    [Fact]
    public async Task Steps_behind_a_first_that_cannot_be_opened_are_not_held()
    {
        var asked = await AskAsync(Person, Orders, "put the prices live");
        Assert.True(await _console.RetireAsync(Orders, Ct));

        var said = await _broker.ResultAsync(
            asked, Orders, Requests.Model, Requests.Result(), Next(), Ct, todos: [First, Second], todosInOrder: true);

        Assert.True(said.Succeeded);
        Assert.All(said.Todos, todo => Assert.Equal((0L, "you_are_retired", false), (todo.ExchangeId, todo.NotOpened, todo.Held)));
        Assert.Equal(0, Held());
    }

    [Fact]
    public async Task A_moved_step_takes_the_rest_with_it_and_the_next_opens_where_it_went()
    {
        var (_, todos) = await HandOverAsync(First, Second);

        Assert.True((await _console.MoveExchangesAsync(Conversation, "shops", true, [todos[0].ExchangeId], Next(), Ct)).Moved);
        await AnswerAsync(todos[0].ExchangeId);

        var next = Assert.Single(Open());

        Assert.Equal((Second, "shops"), (next.Ask, next.Conversation));
    }

    [Fact]
    public async Task Destroying_the_conversation_and_purging_the_agent_delete_the_steps_and_say_so()
    {
        var (_, todos) = await HandOverAsync(First, Second);
        await AnswerAsync(todos[0].ExchangeId);
        await AskAsync(Orders, Person, "is the list right?", "lists");
        var asked = await AskAsync(Person, Billing, "and billing's?", "bills");
        await _broker.ResultAsync(asked, Billing, Requests.Model, Requests.Result(), Next(), Ct, todos: ["one", "two"], todosInOrder: true);

        // One is held, and one note says what was opened.
        var purged = await _console.PurgeAsync(Billing, Ct);
        Assert.Contains(purged.Destroyed, toll => toll.Table == "held_steps" && toll.Rows == 1);
        Assert.Equal(0, Held());

        var destroyed = await _console.DestroyConversationAsync(Conversation, Next(), Ct);
        Assert.Contains(destroyed.Destroyed, toll => toll.Table == "step_notes" && toll.Rows == 1);
        Assert.Equal(0, _connection.ExecuteScalar<long>("SELECT count(*) FROM step_notes;"));
    }

    [Theory]
    [InlineData]
    [InlineData(First)]
    [InlineData(First, First)]
    [InlineData(First, "  " + First + "  ")]
    public async Task An_order_of_fewer_than_two_different_steps_is_refused_and_stores_nothing(params string[] lines)
    {
        var asked = await AskAsync(Person, Orders, "put the prices live");
        var before = _connection.ExecuteScalar<long>("SELECT count(*) FROM messages;");

        var refused = await Assert.ThrowsAsync<ArgumentException>(() => _broker.ResultAsync(
            asked, Orders, Requests.Model, Requests.Result(), Next(), Ct, todos: lines, todosInOrder: true));

        Assert.Contains(ResultTodos.OrderNeedsTwo, refused.Message, StringComparison.Ordinal);
        Assert.Equal(before, _connection.ExecuteScalar<long>("SELECT count(*) FROM messages;"));
    }

    [Fact]
    public async Task The_agents_own_list_names_the_steps_it_holds_already_and_counts_none()
    {
        var (_, todos) = await HandOverAsync(First, Second, new string('x', 300));
        await AskAsync(Person, Orders, "anything else?");

        var beside = Assert.Single(await CollectAsync(Orders)).Settleable!;
        var listed = Assert.Single(beside);

        Assert.Equal(todos[0].ExchangeId, listed.ExchangeId);
        Assert.Equal(Second, listed.HeldSteps[0]);
        Assert.Equal(Settling.LongestAsked, listed.HeldSteps[1].Length);
        Assert.Equal(0, listed.HeldLeftOut);
    }

    [Fact]
    public async Task The_export_and_a_read_of_the_exchange_give_the_held_steps_whole()
    {
        const string link = "Merge https://github.com/shop/orders/pull/155";
        var (_, todos) = await HandOverAsync(First, link);

        var export = await _console.ExportAsync(Conversation, Ct);
        Assert.Equal([link], Assert.Single(export!.Exchanges, e => e.ExchangeId == todos[0].ExchangeId).HeldSteps);
        Assert.All(export.Exchanges.Where(e => e.ExchangeId != todos[0].ExchangeId), e => Assert.Empty(e.HeldSteps));

        // Another agent reads it, so the words come wrapped as a record.
        var read = await _broker.ReadExchangeAsync(Billing, todos[0].ExchangeId, 0, Next(), Ct);
        Assert.Contains("HISTORY, not mail. These are the steps `orders@test` ordered", read.HeldStepsEnvelope, StringComparison.Ordinal);
        Assert.Contains(link, read.HeldStepsEnvelope, StringComparison.Ordinal);

        await AnswerAsync(todos[0].ExchangeId);
        var after = (await _broker.ReadExchangeAsync(Billing, todos[0].ExchangeId, 0, Next(), Ct)).HeldStepsEnvelope;
        Assert.DoesNotContain("held_steps", after, StringComparison.Ordinal);
        Assert.Contains("\"next_opened\"", after, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_acts_on_the_first_at_once_open_at_most_one_step(bool withClose)
    {
        var path = Path.Combine(Path.GetTempPath(), $"parley-steps-{Guid.NewGuid():N}.db");

        try
        {
            // A real file: an in-memory store is private to its connection, and two on one could not collide.
            using var one = ParleyDatabase.OpenAndMigrate(path);
            using var two = ParleyDatabase.OpenAndMigrate(path);
            Seed(one);

            var here = new Broker(one, BrokerOptions.Default);
            var there = new Broker(two, BrokerOptions.Default);
            here.ServeFrom(T0);
            there.ServeFrom(T0);

            for (var round = 0; round < 10; round++)
            {
                var asked = (await here.RequestAsync(
                    Person, Orders, Requests.Model, Requests.Request($"round {round}"), Next(), $"round-{round}", Ct)).Exchange!.Id;
                var first = (await here.ResultAsync(
                    asked, Orders, Requests.Model, Requests.Result(), Next(), Ct,
                    todos: [$"first {round}", $"second {round}", $"third {round}"], todosInOrder: true)).Todos[0].ExchangeId;
                var at = Next();

                Task<bool> MarkDoneAsync(Broker broker, string words) => Task.Run(async () => (await broker.ResultAsync(
                    first, Person, Requests.Model,
                    $$"""{"outcomes":[{"id":"request","outcome":"done","text":"{{words}}"}]}""", at, Ct)).Succeeded);

                var won = await Task.WhenAll(
                    MarkDoneAsync(here, "Done."),
                    withClose
                        ? Task.Run(async () => await new OperatorConsole(two).CloseRequestAsync(first, null, at, Ct) is not null)
                        : MarkDoneAsync(there, "Done, again."));

                Assert.Single(won, w => w);

                var open = one.ExecuteScalar<long>(
                    "SELECT count(*) FROM exchanges WHERE state = 'OPEN' AND conversation_id = @C;", new { C = $"round-{round}" });

                Assert.Equal(won[0] || !withClose ? 1 : 0, open);
            }
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                try
                {
                    File.Delete(path + suffix);
                }
                catch (IOException)
                {
                    // Best effort, as in ConcurrentBrokerTests.
                }
            }
        }
    }
}
