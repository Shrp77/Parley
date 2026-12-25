using Dapper;
using Microsoft.Data.Sqlite;
using Parley.Core;
using Parley.Store;
using Xunit;

namespace Parley.Broker.Tests;

/// <summary>
/// An agent closing its own Request to the person with a closing note once the person's reply finished it (SPEC.md
/// §5.6): what it closes, what it moves, and what it refuses.
/// </summary>
/// <remarks>
/// Every refusal asserts that nothing was stored, not only that a refusal came back: a note stored beside a refusal
/// would hand the person a turn while the agent was told it had not spoken.
/// </remarks>
[Integration]
public sealed class AcceptingTests : IDisposable
{
    private const string Conversation = "release-141";

    private static readonly DateTimeOffset T0 = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
    private static readonly AgentName Orders = AgentName.Create("orders@test");
    private static readonly AgentName Billing = AgentName.Create("billing@test");
    private static readonly AgentName Person = AgentName.Create("human-user@test");

    private readonly SqliteConnection _connection = ParleyDatabase.OpenInMemory();
    private readonly Broker _broker;

    public AcceptingTests()
    {
        _connection.Execute(
            """
            INSERT INTO nodes (machine, connected, first_seen_utc) VALUES ('test', 1, '2026-12-23T00:00:00.0000000Z');
            INSERT INTO agents (name, adapter, tier, status) VALUES
                ('orders@test', 'claude-code', 'full', 'active'),
                ('billing@test', 'claude-code', 'full', 'active'),
                ('human-user@test', 'parley-console', 'pull', 'active');
            """);

        _broker = new Broker(_connection, BrokerOptions.Default);
        _broker.ServeFrom(T0);
    }

    public void Dispose() => _connection.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<long> AskAsync(AgentName from, AgentName to, string ask, int minute)
    {
        var sent = await _broker.RequestAsync(
            from, to, Requests.Model, Requests.Request(ask), T0.AddMinutes(minute), Conversation, Ct);

        Assert.True(sent.Exchange is not null, $"refused: {sent.Admission.Rejection}");

        return sent.Exchange!.Id;
    }

    private Task<SayOutcome> SayAsync(long exchange, AgentName from, string text, int minute) =>
        _broker.ClarifyAsync(exchange, from, Requests.Model, Requests.Clarify(text), T0.AddMinutes(minute), Ct);

    private Task<SayOutcome> AcceptAsync(long exchange, AgentName from, int minute, IReadOnlyList<long>? settles = null) =>
        _broker.ClarifyAsync(
            exchange, from, Requests.Model, Requests.Clarify("Thanks, that's what I needed."), T0.AddMinutes(minute), Ct,
            settles, acceptReply: true);

    private string OutcomeOf(long exchange) =>
        _connection.ExecuteScalar<string?>("SELECT outcome FROM exchanges WHERE id = @X;", new { X = exchange }) ?? "open";

    private string OwedBy(long exchange) =>
        _connection.ExecuteScalar<string>("SELECT owed_by FROM exchanges WHERE id = @X;", new { X = exchange }) ?? string.Empty;

    private long Messages() => _connection.ExecuteScalar<long>("SELECT count(*) FROM messages;");

    private async Task<long> RepliedAsync()
    {
        var asked = await AskAsync(Orders, Person, "Merge https://example.com/orders/pull/141", 1);

        Assert.True((await SayAsync(asked, Person, "141 merged", 2)).Succeeded);
        Assert.Equal(Orders.Value, OwedBy(asked));

        return asked;
    }

    [Fact]
    public async Task The_note_closes_the_agents_own_request_and_hands_nothing_back()
    {
        var asked = await RepliedAsync();
        var depth = _connection.ExecuteScalar<long>("SELECT clarify_depth FROM exchanges WHERE id = @X;", new { X = asked });

        var said = await AcceptAsync(asked, Orders, 3);

        Assert.True(said.Succeeded, $"refused: {said.Error} {said.CannotAccept}");
        Assert.True(said.Accepted);
        Assert.Equal("accepted", OutcomeOf(asked));
        Assert.Equal(Orders.Value, OwedBy(asked));
        Assert.Equal(depth, _connection.ExecuteScalar<long>("SELECT clarify_depth FROM exchanges WHERE id = @X;", new { X = asked }));

        // The note is the requester's Clarify, at the instant the exchange closed, and no Result is written.
        Assert.Equal(1L, _connection.ExecuteScalar<long>(
            """
            SELECT count(*) FROM messages m JOIN exchanges e ON e.id = m.exchange_id
             WHERE e.id = @X AND m.type = 'clarify' AND m.from_agent = @Orders AND m.created_utc = e.closed_utc;
            """,
            new { X = asked, Orders = Orders.Value }));
        Assert.Equal(0L, _connection.ExecuteScalar<long>(
            "SELECT count(*) FROM messages WHERE exchange_id = @X AND type = 'result';", new { X = asked }));
    }

    [Fact]
    public async Task Nothing_is_left_waiting_on_the_person()
    {
        var asked = await RepliedAsync();

        Assert.True((await AcceptAsync(asked, Orders, 3)).Succeeded);

        Assert.Equal(0L, _connection.ExecuteScalar<long>(
            "SELECT count(*) FROM exchanges WHERE state = 'OPEN' AND owed_by = @P;", new { P = Person.Value }));
    }

    [Fact]
    public async Task A_request_the_person_has_not_replied_to_is_refused_and_nothing_is_stored()
    {
        var asked = await AskAsync(Orders, Person, "Merge https://example.com/orders/pull/141", 1);
        var before = Messages();

        var said = await AcceptAsync(asked, Orders, 2);

        Assert.Equal(TransitionError.NotYourTurn, said.Error);
        Assert.Equal(before, Messages());
        Assert.Equal("open", OutcomeOf(asked));
    }

    [Fact]
    public async Task A_request_the_agent_received_is_refused_and_nothing_is_stored()
    {
        var asked = await AskAsync(Person, Orders, "export last month's invoices", 1);
        var before = Messages();

        var said = await AcceptAsync(asked, Orders, 2);

        Assert.Equal(TransitionError.CannotAccept, said.Error);
        Assert.Equal(AcceptProblem.NotYourRequest, said.CannotAccept);
        Assert.Equal(before, Messages());
        Assert.Equal("open", OutcomeOf(asked));
    }

    [Fact]
    public async Task Between_agents_it_is_refused_and_nothing_is_stored()
    {
        var asked = await AskAsync(Orders, Billing, "is the total gross or net?", 1);
        Assert.True((await SayAsync(asked, Billing, "which invoice?", 2)).Succeeded);
        var before = Messages();

        var said = await AcceptAsync(asked, Orders, 3);

        Assert.Equal(TransitionError.CannotAccept, said.Error);
        Assert.Equal(AcceptProblem.NotToThePerson, said.CannotAccept);
        Assert.Equal(before, Messages());
        Assert.Equal(Orders.Value, OwedBy(asked));
    }

    [Fact]
    public async Task With_settles_it_is_refused_and_nothing_is_stored()
    {
        var other = await AskAsync(Orders, Person, "which schema?", 1);
        var asked = await RepliedAsync();
        var before = Messages();

        var said = await AcceptAsync(asked, Orders, 3, settles: [other]);

        Assert.Equal(TransitionError.CannotAccept, said.Error);
        Assert.Equal(AcceptProblem.WithSettles, said.CannotAccept);
        Assert.Equal(before, Messages());
        Assert.Equal("open", OutcomeOf(asked));
        Assert.Equal("open", OutcomeOf(other));
    }

    [Fact]
    public async Task With_settles_on_the_persons_own_request_it_is_told_the_request_is_not_its_own()
    {
        // Gate round 3: settles belongs to a reply on the person's Request, so the note's own rule is said first; told
        // "with settles", the agent would drop them and be refused again, then send a plain reply: the empty turn.
        var other = await AskAsync(Orders, Person, "which schema?", 1);
        var theirs = await AskAsync(Person, Orders, "move the prices", 2);
        var before = Messages();

        var said = await AcceptAsync(theirs, Orders, 3, settles: [other]);

        Assert.Equal(TransitionError.CannotAccept, said.Error);
        Assert.Equal(AcceptProblem.NotYourRequest, said.CannotAccept);
        Assert.Equal(before, Messages());
    }

    [Fact]
    public async Task The_persons_close_first_leaves_the_note_refused_as_not_open()
    {
        var asked = await RepliedAsync();

        Assert.NotNull(await new OperatorConsole(_connection).CloseRequestAsync(asked, null, T0.AddMinutes(3), Ct));
        var before = Messages();

        var said = await AcceptAsync(asked, Orders, 4);

        Assert.Equal(TransitionError.ExchangeNotOpen, said.Error);
        Assert.Equal(before, Messages());
        Assert.Equal("closed", OutcomeOf(asked));
    }

    [Fact]
    public async Task A_request_to_the_persons_role_counts_an_accepted_exchange_as_answered()
    {
        var sent = await _broker.RequestRoleAsync(
            Orders, PersonSeat.Role, Requests.Model, Requests.Request("Approve the deploy"), T0.AddMinutes(1), Conversation, Ct);
        var asked = Assert.Single(sent).Exchange!.Id;

        Assert.True((await SayAsync(asked, Person, "approved", 2)).Succeeded);
        Assert.True((await AcceptAsync(asked, Orders, 3)).Succeeded);

        var progress = await new ExchangeRepository(_connection).GetRoleProgressAsync(asked, Ct);

        Assert.NotNull(progress);
        Assert.Equal(1, progress!.Answered);
    }

    [Fact]
    public async Task Closing_the_persons_last_todo_with_a_note_is_their_yes_to_the_poll()
    {
        // Owner, exchange #383 (option 2): as Mark done on the last to-do is, so the conversation closes by consensus.
        var todo = await PolledTodoAsync("Merge billing PR #152");

        Assert.True((await AcceptAsync(todo, Billing, 5)).Succeeded);
        Assert.Equal("done", VoteOf(Person));
        Assert.Equal("CLOSED", StateOf(Conversation));
    }

    [Fact]
    public async Task Closing_a_todo_that_is_not_the_persons_last_votes_nothing()
    {
        var todo = await PolledTodoAsync("Merge billing PR #152", "Approve the 4.2 deploy");

        Assert.True((await AcceptAsync(todo, Billing, 5)).Succeeded);
        Assert.Null(VoteOf(Person));
        Assert.NotEqual("CLOSED", StateOf(Conversation));
    }

    [Fact]
    public async Task Closing_the_last_todo_while_a_request_of_the_persons_is_open_votes_nothing()
    {
        // Agreement would close the person's own Request unanswered (SPEC.md §5.0).
        var first = await AskAsync(Person, Billing, "fix the invoice rounding", 1);
        _ = await AskAsync(Person, Billing, "and check the tax lines", 2);
        var result = await _broker.ResultAsync(
            first, Billing, Requests.Model, Requests.Result(), T0.AddMinutes(3), Ct, todos: ["Merge billing PR #152"]);
        var todo = Assert.Single(result.Todos).ExchangeId;

        Assert.True((await _broker.ConcludeAsync(Conversation, Billing, finished: true, T0.AddMinutes(4), Ct)).Succeeded);
        Assert.True((await SayAsync(todo, Person, "merged it", 5)).Succeeded);
        Assert.True((await AcceptAsync(todo, Billing, 6)).Succeeded);
        Assert.Null(VoteOf(Person));
        Assert.NotEqual("CLOSED", StateOf(Conversation));
    }

    [Fact]
    public async Task Closing_an_ordinary_question_to_the_person_votes_nothing()
    {
        var asked = await AskAsync(Billing, Person, "gross or net?", 1);

        Assert.True((await _broker.ConcludeAsync(Conversation, Billing, finished: true, T0.AddMinutes(2), Ct)).Succeeded);
        Assert.True((await SayAsync(asked, Person, "net", 3)).Succeeded);
        Assert.True((await AcceptAsync(asked, Billing, 4)).Succeeded);
        Assert.Null(VoteOf(Person));
        Assert.NotEqual("CLOSED", StateOf(Conversation));
    }

    // The person's Request answered with to-dos, a poll begun, and the person's words on the first to-do.
    private async Task<long> PolledTodoAsync(params string[] todos)
    {
        var asked = await AskAsync(Person, Billing, "fix the invoice rounding", 1);
        var result = await _broker.ResultAsync(
            asked, Billing, Requests.Model, Requests.Result(), T0.AddMinutes(2), Ct, todos: todos);
        var todo = result.Todos[0].ExchangeId;

        Assert.True((await _broker.ConcludeAsync(Conversation, Billing, finished: true, T0.AddMinutes(3), Ct)).Succeeded);
        Assert.True((await SayAsync(todo, Person, "merged it, and tagged 4.2 too", 4)).Succeeded);

        return todo;
    }

    private string? VoteOf(AgentName agent) => _connection.ExecuteScalar<string?>(
        "SELECT vote FROM conversation_participants WHERE conversation_id = @C AND agent = @A;",
        new { C = Conversation, A = agent.Value });

    private string StateOf(string conversation) => _connection.ExecuteScalar<string>(
        "SELECT state FROM conversations WHERE id = @C;", new { C = conversation })!;
}
