using Dapper;
using Microsoft.Data.Sqlite;
using Parley.Core;
using Parley.Store;
using Xunit;

namespace Parley.Broker.Tests;

/// <summary>What a Result hands the person to do, and what it refuses (SPEC.md §5.3, spec 045).</summary>
/// <remarks>
/// <b>Every refusal asserts nothing was stored</b>: the Result and its to-dos go together or not at all, and a refusal that
/// left the Result written would close the request while the person's step was lost.
/// </remarks>
[Integration]
public sealed class ResultTodoTests : IDisposable
{
    private const string Conversation = "invoice-rounding";

    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly AgentName Orders = AgentName.Create("orders@test");
    private static readonly AgentName Billing = AgentName.Create("billing@test");
    private static readonly AgentName Person = AgentName.Create("human-user@test");
    private static readonly AgentName Parley = AgentName.Create("parley-facilitator@test");

    private readonly SqliteConnection _connection = ParleyDatabase.OpenInMemory();
    private readonly Broker _broker;

    public ResultTodoTests()
    {
        _connection.Execute(
            """
            INSERT INTO nodes (machine, connected, first_seen_utc) VALUES ('test', 1, '2026-12-01T00:00:00.0000000Z');
            INSERT INTO agents (name, adapter, tier, status) VALUES
                ('orders@test', 'claude-code', 'full', 'active'),
                ('billing@test', 'claude-code', 'full', 'active'),
                ('human-user@test', 'parley-console', 'pull', 'active'),
                ('parley-facilitator@test', 'parley-facilitator', 'pull', 'active');
            """);

        _broker = new Broker(_connection, BrokerOptions.Default);
        _broker.ServeFrom(T0);
    }

    public void Dispose() => _connection.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<long> AskAsync(AgentName from, AgentName to, string ask, int minute)
    {
        var sent = await _broker.RequestAsync(from, to, Requests.Model, Requests.Request(ask), T0.AddMinutes(minute), Conversation, Ct);

        Assert.True(sent.Exchange is not null, $"refused: {sent.Admission.Rejection}");

        return sent.Exchange!.Id;
    }

    private Task<SayOutcome> ResultAsync(long exchange, AgentName from, int minute, params string[] todos) =>
        _broker.ResultAsync(exchange, from, Requests.Model, Requests.Result(), T0.AddMinutes(minute), Ct, todos: todos);

    private sealed record Row(long Id, string Requester, string Receiver, string OwedBy, string State, string? RequestGroup, string ConversationId);

    private IReadOnlyList<Row> Todos() => [.. _connection.Query<Row>(
        """
        SELECT id AS Id, requester AS Requester, receiver AS Receiver, owed_by AS OwedBy, state AS State,
               request_group AS RequestGroup, conversation_id AS ConversationId
          FROM exchanges WHERE request_group LIKE 'todo-%' ORDER BY id;
        """)];

    private string? OutcomeOf(long exchange) =>
        _connection.ExecuteScalar<string?>("SELECT outcome FROM exchanges WHERE id = @X;", new { X = exchange });

    private long Messages() => _connection.ExecuteScalar<long>("SELECT count(*) FROM messages;");

    private string AskOf(long exchange) => _connection.ExecuteScalar<string>(
        "SELECT json_extract(payload_json, '$.ask') FROM messages WHERE exchange_id = @X AND type = 'request';", new { X = exchange })!;

    [Fact]
    public async Task Each_line_opens_its_own_exchange_from_the_agent_to_the_person_in_the_results_conversation()
    {
        var asked = await AskAsync(Person, Billing, "fix the invoice rounding", 1);

        var said = await ResultAsync(asked, Billing, 2, "Merge billing PR #152", "Approve the deploy of billing 4.2");

        Assert.True(said.Succeeded, $"refused: {said.Error}");
        Assert.Equal("complete", OutcomeOf(asked));

        var todos = Todos();

        Assert.Equal(2, todos.Count);
        Assert.All(todos, todo =>
        {
            Assert.Equal(Billing.Value, todo.Requester);
            Assert.Equal(Person.Value, todo.Receiver);
            Assert.Equal(Person.Value, todo.OwedBy);
            Assert.Equal("OPEN", todo.State);
            Assert.Equal(ResultTodos.GroupFor(asked), todo.RequestGroup);
            Assert.Equal(Conversation, todo.ConversationId);
        });
        Assert.Equal(["Merge billing PR #152", "Approve the deploy of billing 4.2"], todos.Select(t => AskOf(t.Id)));
        Assert.Equal(todos.Select(t => (t.Id, false)), said.Todos.Select(t => (t.ExchangeId, t.AlreadyOpen)));
    }

    [Fact]
    public async Task A_result_with_no_todos_opens_nothing()
    {
        var asked = await AskAsync(Person, Billing, "fix the invoice rounding", 1);

        var said = await ResultAsync(asked, Billing, 2);

        Assert.True(said.Succeeded);
        Assert.Empty(said.Todos);
        Assert.Empty(Todos());
    }

    [Fact]
    public async Task A_line_given_twice_opens_once_and_one_already_open_is_named_not_reopened()
    {
        var first = await AskAsync(Person, Billing, "fix the invoice rounding", 1);
        var earlier = await ResultAsync(first, Billing, 2, "Merge billing PR #152");
        var open = Assert.Single(earlier.Todos).ExchangeId;

        var second = await AskAsync(Person, Billing, "and the credit notes", 3);
        var said = await ResultAsync(second, Billing, 4, "Merge billing PR #152", "Merge billing PR #153", "Merge billing PR #153");

        Assert.True(said.Succeeded, $"refused: {said.Error}");
        Assert.Equal(2, said.Todos.Count);
        Assert.Equal((open, true), (said.Todos[0].ExchangeId, said.Todos[0].AlreadyOpen));
        Assert.False(said.Todos[1].AlreadyOpen);
        Assert.Equal(2, Todos().Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Merge it\nthen deploy")]
    [InlineData("Merge it{LS}then deploy")]
    public async Task A_bad_line_refuses_the_whole_result_and_stores_nothing(string line)
    {
        // A line separator is written as a marker: a raw one in a C# literal breaks the build.
        line = line.Replace("{LS}", ((char)0x2028).ToString(), StringComparison.Ordinal);

        var asked = await AskAsync(Person, Billing, "fix the invoice rounding", 1);
        var before = Messages();

        await Assert.ThrowsAsync<ArgumentException>(() => ResultAsync(asked, Billing, 2, "Merge billing PR #152", line));

        Assert.Null(OutcomeOf(asked));
        Assert.Equal(before, Messages());
        Assert.Empty(Todos());
    }

    [Fact]
    public async Task A_line_past_the_bound_and_a_list_past_the_bound_are_refused()
    {
        var asked = await AskAsync(Person, Billing, "fix the invoice rounding", 1);

        await Assert.ThrowsAsync<ArgumentException>(() => ResultAsync(asked, Billing, 2, new string('x', ResultTodos.LongestLine + 1)));
        await Assert.ThrowsAsync<ArgumentException>(() => ResultAsync(
            asked, Billing, 2, [.. Enumerable.Range(1, ResultTodos.Most + 1).Select(n => $"Merge PR #{n}")]));

        Assert.Null(OutcomeOf(asked));
        Assert.Empty(Todos());

        // At the bounds themselves, it goes.
        var said = await ResultAsync(
            asked, Billing, 3,
            [new string('x', ResultTodos.LongestLine), .. Enumerable.Range(1, ResultTodos.Most - 1).Select(n => $"Merge PR #{n}")]);

        Assert.True(said.Succeeded, $"refused: {said.Error}");
        Assert.Equal(ResultTodos.Most, Todos().Count);
    }

    [Fact]
    public async Task The_persons_own_result_hands_nobody_anything()
    {
        var asked = await AskAsync(Billing, Person, "which rounding mode?", 1);

        var refused = await Assert.ThrowsAsync<ArgumentException>(() => ResultAsync(asked, Person, 2, "Merge billing PR #152"));

        // Said in so many words, not left to the store finding the person asking the person.
        Assert.Contains("Only an agent's Result", refused.Message, StringComparison.Ordinal);

        Assert.Null(OutcomeOf(asked));
        Assert.Empty(Todos());
    }

    [Fact]
    public async Task A_result_to_another_agent_still_hands_its_todos_to_the_person()
    {
        var asked = await AskAsync(Orders, Billing, "stop recomputing the price", 1);

        var said = await ResultAsync(asked, Billing, 2, "Merge billing PR #152");

        Assert.True(said.Succeeded, $"refused: {said.Error}");
        Assert.Equal(Person.Value, Assert.Single(Todos()).Receiver);
    }

    [Fact]
    public async Task A_todo_is_no_request_to_a_role_when_the_person_marks_it_done()
    {
        var asked = await AskAsync(Person, Billing, "fix the invoice rounding", 1);
        var todo = Assert.Single((await ResultAsync(asked, Billing, 2, "Merge billing PR #152")).Todos).ExchangeId;

        Assert.Null(await new ExchangeRepository(_connection).GetRoleProgressAsync(todo, Ct));

        var done = await _broker.ResultAsync(
            todo, Person, Requests.Model, Requests.Result((PayloadShape.WholeRequest, "done")), T0.AddMinutes(3), Ct);

        Assert.True(done.Succeeded, $"refused: {done.Error}");
        Assert.Equal("complete", OutcomeOf(todo));
    }

    [Fact]
    public async Task A_conversation_with_an_open_todo_does_not_close_by_agreement()
    {
        var asked = await AskAsync(Person, Billing, "fix the invoice rounding", 1);
        _ = await ResultAsync(asked, Billing, 2, "Merge billing PR #152");

        var concluded = await _broker.ConcludeAsync(Conversation, Billing, finished: true, T0.AddMinutes(3), Ct);

        Assert.True(concluded.Succeeded);
        Assert.False(concluded.Concluded);
        Assert.NotEqual(
            "CLOSED",
            _connection.ExecuteScalar<string>("SELECT state FROM conversations WHERE id = @C;", new { C = Conversation }));
    }

    [Fact]
    public async Task A_result_sent_again_opens_no_todo_twice()
    {
        var asked = await AskAsync(Person, Billing, "fix the invoice rounding", 1);
        _ = await ResultAsync(asked, Billing, 2, "Merge billing PR #152");

        var again = await ResultAsync(asked, Billing, 2, "Merge billing PR #152", "Something else");

        // The exchange closed with the first, so the second is refused as any Result on a closed exchange is (SPEC.md §13.1).
        Assert.False(again.Succeeded);
        Assert.Equal(TransitionError.ExchangeNotOpen, again.Error);
        Assert.Single(Todos());
    }

    private Task<SayOutcome> MarkDoneAsync(long todo, int minute, string outcome = "done") =>
        _broker.ResultAsync(todo, Person, Requests.Model, Requests.Result((PayloadShape.WholeRequest, outcome)), T0.AddMinutes(minute), Ct);

    private string StateOf(string conversation) =>
        _connection.ExecuteScalar<string>("SELECT state FROM conversations WHERE id = @C;", new { C = conversation })!;

    private string? ClosedBy(string conversation) =>
        _connection.ExecuteScalar<string?>("SELECT closed_by FROM conversations WHERE id = @C;", new { C = conversation });

    private string? VoteOf(AgentName agent, string conversation) => _connection.ExecuteScalar<string?>(
        "SELECT vote FROM conversation_participants WHERE conversation_id = @C AND agent = @A;",
        new { C = conversation, A = agent.Value });

    private bool Polled(AgentName agent, string conversation) => _connection.ExecuteScalar<long>(
        "SELECT count(*) FROM conversation_participants WHERE conversation_id = @C AND agent = @A AND polled_utc IS NOT NULL;",
        new { C = conversation, A = agent.Value }) > 0;

    /// <summary>The person's Request, its Result handing over the lines, and the agent saying it is finished, which polls the person.</summary>
    private async Task<IReadOnlyList<long>> PolledWhileTodosWaitAsync(params string[] lines)
    {
        var asked = await AskAsync(Person, Billing, "fix the invoice rounding", 1);
        var todos = (await ResultAsync(asked, Billing, 2, lines)).Todos.Select(t => t.ExchangeId).ToList();

        var concluded = await _broker.ConcludeAsync(Conversation, Billing, finished: true, T0.AddMinutes(3), Ct);

        Assert.True(concluded.Succeeded);
        Assert.False(concluded.Concluded);
        Assert.Equal("CLOSING", StateOf(Conversation));
        Assert.True(Polled(Person, Conversation));
        Assert.Null(VoteOf(Person, Conversation));

        return todos;
    }

    [Fact]
    public async Task Marking_the_last_todo_done_is_the_persons_yes_and_closes_a_poll_waiting_on_them()
    {
        var todo = Assert.Single(await PolledWhileTodosWaitAsync("Merge billing PR #152"));

        var done = await MarkDoneAsync(todo, 4);

        Assert.True(done.Succeeded, $"refused: {done.Error}");
        Assert.Equal("CLOSED", StateOf(Conversation));
        Assert.Equal("consensus", ClosedBy(Conversation));
    }

    [Fact]
    public async Task Marking_the_last_todo_done_records_the_persons_yes_when_another_has_still_to_answer()
    {
        var asked = await AskAsync(Person, Billing, "fix the invoice rounding", 1);
        var todo = Assert.Single((await ResultAsync(asked, Billing, 2, "Merge billing PR #152")).Todos).ExchangeId;
        _ = await AskAsync(Billing, Orders, "does the rounding reach orders?", 3);

        _ = await _broker.ConcludeAsync(Conversation, Billing, finished: true, T0.AddMinutes(4), Ct);
        Assert.True(Polled(Orders, Conversation));

        Assert.True((await MarkDoneAsync(todo, 5)).Succeeded);

        Assert.Equal("done", VoteOf(Person, Conversation));
        Assert.Null(VoteOf(Orders, Conversation));
        Assert.Equal("CLOSING", StateOf(Conversation));
    }

    [Fact]
    public async Task Marking_a_todo_done_while_another_waits_votes_nothing_and_the_last_one_does()
    {
        var todos = await PolledWhileTodosWaitAsync("Merge billing PR #152", "Approve the deploy of billing 4.2");

        Assert.True((await MarkDoneAsync(todos[0], 4)).Succeeded);

        Assert.Null(VoteOf(Person, Conversation));
        Assert.Equal("CLOSING", StateOf(Conversation));

        Assert.True((await MarkDoneAsync(todos[1], 5)).Succeeded);

        Assert.Equal("CLOSED", StateOf(Conversation));
    }

    private Task<Exchange?> CloseAsync(long exchange, int minute) =>
        new OperatorConsole(_connection).CloseRequestAsync(exchange, null, T0.AddMinutes(minute), Ct);

    [Fact]
    public async Task Closing_the_last_todo_is_the_persons_yes_and_closes_a_poll_waiting_on_them()
    {
        // Close beside Mark done (exchange #251): ending the last to-do either way is the person's yes (SPEC.md §5.0).
        var todo = Assert.Single(await PolledWhileTodosWaitAsync("Merge billing PR #152"));

        Assert.NotNull(await CloseAsync(todo, 4));

        Assert.Equal("closed", OutcomeOf(todo));
        Assert.Equal("CLOSED", StateOf(Conversation));
        Assert.Equal("consensus", ClosedBy(Conversation));
    }

    [Fact]
    public async Task Closing_a_todo_while_another_waits_votes_nothing_and_marking_the_last_one_done_does()
    {
        var todos = await PolledWhileTodosWaitAsync("Merge billing PR #152", "Approve the deploy of billing 4.2");

        Assert.NotNull(await CloseAsync(todos[0], 4));

        Assert.Null(VoteOf(Person, Conversation));
        Assert.Equal("CLOSING", StateOf(Conversation));

        Assert.True((await MarkDoneAsync(todos[1], 5)).Succeeded);

        Assert.Equal("CLOSED", StateOf(Conversation));
    }

    [Fact]
    public async Task Closing_the_last_todo_with_no_poll_votes_nothing_and_closes_nothing()
    {
        var asked = await AskAsync(Person, Billing, "fix the invoice rounding", 1);
        var todo = Assert.Single((await ResultAsync(asked, Billing, 2, "Merge billing PR #152")).Todos).ExchangeId;

        Assert.NotNull(await CloseAsync(todo, 3));

        Assert.Equal("OPEN", StateOf(Conversation));
        Assert.Null(VoteOf(Person, Conversation));
    }

    [Fact]
    public async Task Closing_a_question_to_the_person_that_is_no_todo_votes_nothing()
    {
        // Only a to-do's Close is a yes: closing any other Request without an answer votes nothing (SPEC.md §5.0).
        var asked = await AskAsync(Person, Billing, "fix the invoice rounding", 1);
        _ = await ResultAsync(asked, Billing, 2);
        var question = await AskAsync(Billing, Person, "old invoices too?", 3);

        _ = await _broker.ConcludeAsync(Conversation, Billing, finished: true, T0.AddMinutes(4), Ct);
        Assert.True(Polled(Person, Conversation));

        Assert.NotNull(await CloseAsync(question, 5));

        Assert.Null(VoteOf(Person, Conversation));
        Assert.Equal("CLOSING", StateOf(Conversation));
    }

    [Fact]
    public async Task Marking_the_last_todo_done_with_no_poll_votes_nothing_and_closes_nothing()
    {
        var asked = await AskAsync(Person, Billing, "fix the invoice rounding", 1);
        var todo = Assert.Single((await ResultAsync(asked, Billing, 2, "Merge billing PR #152")).Todos).ExchangeId;

        Assert.True((await MarkDoneAsync(todo, 3)).Succeeded);

        Assert.Equal("OPEN", StateOf(Conversation));
        Assert.Null(VoteOf(Person, Conversation));
        Assert.False(Polled(Person, Conversation));
    }

    [Fact]
    public async Task A_last_todo_answered_with_anything_but_done_votes_nothing()
    {
        var todo = Assert.Single(await PolledWhileTodosWaitAsync("Merge billing PR #152"));

        Assert.True((await MarkDoneAsync(todo, 4, outcome: "blocked:missing_information")).Succeeded);

        Assert.Null(VoteOf(Person, Conversation));
        Assert.Equal("CLOSING", StateOf(Conversation));
    }

    [Fact]
    public async Task A_question_to_the_person_answered_done_is_no_todo_and_votes_nothing()
    {
        var question = await AskAsync(Billing, Person, "which rounding mode?", 1);
        _ = await _broker.ConcludeAsync(Conversation, Billing, finished: true, T0.AddMinutes(2), Ct);
        Assert.True(Polled(Person, Conversation));

        Assert.True((await MarkDoneAsync(question, 3)).Succeeded);

        Assert.Null(VoteOf(Person, Conversation));
        Assert.Equal("CLOSING", StateOf(Conversation));
    }

    [Fact]
    public async Task A_poll_the_person_already_answered_is_not_touched()
    {
        var todo = Assert.Single(await PolledWhileTodosWaitAsync("Merge billing PR #152"));
        Assert.True((await _broker.ConcludeAsync(Conversation, Person, finished: false, T0.AddMinutes(4), Ct)).Succeeded);
        Assert.Equal("not_done", VoteOf(Person, Conversation));

        Assert.True((await MarkDoneAsync(todo, 5)).Succeeded);

        Assert.Equal("not_done", VoteOf(Person, Conversation));
        Assert.Equal("CLOSING", StateOf(Conversation));
    }

    [Fact]
    public async Task A_poll_waiting_on_the_person_in_another_conversation_is_not_touched()
    {
        const string elsewhere = "credit-notes";

        var asked = await AskAsync(Person, Billing, "fix the invoice rounding", 1);
        var todo = Assert.Single((await ResultAsync(asked, Billing, 2, "Merge billing PR #152")).Todos).ExchangeId;

        var question = await _broker.RequestAsync(
            Billing, Person, Requests.Model, Requests.Request("which credit note format?"), T0.AddMinutes(3), elsewhere, Ct);
        Assert.NotNull(question.Exchange);
        _ = await _broker.ConcludeAsync(elsewhere, Billing, finished: true, T0.AddMinutes(4), Ct);
        Assert.True(Polled(Person, elsewhere));

        Assert.True((await MarkDoneAsync(todo, 5)).Succeeded);

        Assert.Null(VoteOf(Person, elsewhere));
        Assert.Equal("CLOSING", StateOf(elsewhere));
        Assert.Equal("OPEN", StateOf(Conversation));
    }

    [Fact]
    public async Task A_request_of_the_persons_still_open_there_keeps_the_last_todo_from_voting()
    {
        // Lens 2, scenario A: closing by agreement would end the second Request with no answer.
        var first = await AskAsync(Person, Billing, "fix the invoice rounding", 1);
        var second = await AskAsync(Person, Billing, "and the credit notes", 2);
        var todo = Assert.Single((await ResultAsync(first, Billing, 3, "Merge billing PR #152")).Todos).ExchangeId;

        _ = await _broker.ConcludeAsync(Conversation, Billing, finished: true, T0.AddMinutes(4), Ct);
        Assert.True(Polled(Person, Conversation));

        Assert.True((await MarkDoneAsync(todo, 5)).Succeeded);

        Assert.Null(VoteOf(Person, Conversation));
        Assert.Equal("CLOSING", StateOf(Conversation));
        Assert.Null(OutcomeOf(second));
    }

    [Fact]
    public async Task A_question_to_the_person_still_open_there_keeps_the_last_todo_from_voting()
    {
        // Lens 2, scenario B: closing by agreement would end the agent's question to the person with no answer.
        var asked = await AskAsync(Person, Billing, "fix the invoice rounding", 1);
        var question = await AskAsync(Billing, Person, "which rounding mode?", 2);
        var todo = Assert.Single((await ResultAsync(asked, Billing, 3, "Merge billing PR #152")).Todos).ExchangeId;

        _ = await _broker.ConcludeAsync(Conversation, Billing, finished: true, T0.AddMinutes(4), Ct);

        Assert.True((await MarkDoneAsync(todo, 5)).Succeeded);

        Assert.Null(VoteOf(Person, Conversation));
        Assert.Equal("CLOSING", StateOf(Conversation));
        Assert.Null(OutcomeOf(question));
    }

    [Fact]
    public async Task Todos_past_the_open_pair_cap_are_named_as_not_opened_and_the_result_is_kept()
    {
        var broker = new Broker(
            _connection, BrokerOptions.Default with { ExchangePolicy = ExchangePolicy.Default with { OpenPairCap = 2 } });
        broker.ServeFrom(T0);

        var asked = (await broker.RequestAsync(
            Person, Billing, Requests.Model, Requests.Request("fix the invoice rounding"), T0.AddMinutes(1), Conversation, Ct)).Exchange!.Id;

        var said = await broker.ResultAsync(
            asked, Billing, Requests.Model, Requests.Result(), T0.AddMinutes(2), Ct,
            todos: ["Merge billing PR #152", "Merge billing PR #153", "Merge billing PR #154"]);

        // Losing the agent's answer is worse than losing a to-do (owner, 2026-12-01): the Result is kept, and the agent is
        // told which line was not opened and why, in a plain word.
        Assert.True(said.Succeeded, $"refused: {said.Error}");
        Assert.Equal("complete", OutcomeOf(asked));
        Assert.Equal(2, Todos().Count);
        Assert.Equal(
            [(null, true), (null, true), ("too_many_open", false)],
            said.Todos.Select(t => (t.NotOpened, t.ExchangeId > 0)));
        Assert.Equal("Merge billing PR #154", said.Todos[2].Line);
    }

    [Fact]
    public async Task A_retired_agents_result_is_kept_and_its_todos_are_named_as_not_opened()
    {
        // Retiring does not end a running session, so a retired agent can still answer what it holds (lens 1).
        var asked = await AskAsync(Person, Billing, "fix the invoice rounding", 1);
        _connection.Execute("UPDATE agents SET status = 'retired' WHERE name = @N;", new { N = Billing.Value });

        var said = await ResultAsync(asked, Billing, 2, "Merge billing PR #152");

        Assert.True(said.Succeeded, $"refused: {said.Error}");
        Assert.Equal("complete", OutcomeOf(asked));
        Assert.Empty(Todos());
        var todo = Assert.Single(said.Todos);
        Assert.Equal(("you_are_retired", 0L, false), (todo.NotOpened, todo.ExchangeId, todo.AlreadyOpen));
    }

    [Fact]
    public async Task A_result_to_the_facilitators_question_hands_the_person_nothing()
    {
        var asked = await _broker.RequestAsync(
            Parley, Billing, Requests.Model, Requests.Request("what are you responsible for?"), T0.AddMinutes(1), "owns-billing", Ct);
        Assert.True(asked.Exchange is not null, $"refused: {asked.Admission.Rejection}");

        var refused = await Assert.ThrowsAsync<ArgumentException>(
            () => ResultAsync(asked.Exchange!.Id, Billing, 2, "Merge billing PR #152"));

        Assert.Contains("Parley's own question", refused.Message, StringComparison.Ordinal);
        Assert.Null(OutcomeOf(asked.Exchange!.Id));
        Assert.Empty(Todos());
    }

    [Fact]
    public async Task One_todo_moves_alone_because_a_results_todos_are_no_request_to_a_role()
    {
        // SPEC.md §5.0 moves only a Request to a role whole, and §5.3 says a to-do's group is never one (lens 1, round 2).
        var asked = await AskAsync(Person, Billing, "fix the invoice rounding", 1);
        var todos = (await ResultAsync(asked, Billing, 2, "Merge billing PR #152", "Approve the deploy of billing 4.2")).Todos;
        var (going, staying) = (todos[0].ExchangeId, todos[1].ExchangeId);
        var console = new OperatorConsole(_connection);

        var preview = await console.PreviewMoveAsync(Conversation, [going], Ct);

        Assert.Null(preview.Refused);
        var only = Assert.Single(preview.Exchanges);
        Assert.Equal(going, only.Id);
        Assert.Null(only.AddedBecause);

        var moved = await console.MoveExchangesAsync(Conversation, "merge-steps", true, [going], T0.AddMinutes(3), Ct);

        Assert.Null(moved.Refused);
        Assert.Equal(
            "merge-steps",
            _connection.ExecuteScalar<string>("SELECT conversation_id FROM exchanges WHERE id = @X;", new { X = going }));
        Assert.Equal(
            Conversation,
            _connection.ExecuteScalar<string>("SELECT conversation_id FROM exchanges WHERE id = @X;", new { X = staying }));
    }

    [Fact]
    public async Task An_agent_not_party_to_parleys_question_is_told_only_that()
    {
        // Lens 2, round 2: the facilitator check must not tell a stranger which exchange was Parley's question.
        var asked = await _broker.RequestAsync(
            Parley, Billing, Requests.Model, Requests.Request("what are you responsible for?"), T0.AddMinutes(1), "owns-billing", Ct);

        var said = await ResultAsync(asked.Exchange!.Id, Orders, 2, "Merge billing PR #152");

        Assert.False(said.Succeeded);
        Assert.Equal(TransitionError.NotAParticipant, said.Error);
    }
}
