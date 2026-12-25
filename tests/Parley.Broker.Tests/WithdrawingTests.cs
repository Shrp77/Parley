using Dapper;
using Microsoft.Data.Sqlite;
using Parley.Core;
using Parley.Store;
using Xunit;

namespace Parley.Broker.Tests;

/// <summary>
/// An agent taking back its own Request to the person while they have not replied (SPEC.md §5.6): what it closes, what it
/// does not vote, what it refuses, and which of two moves at once wins.
/// </summary>
/// <remarks>
/// Every refusal asserts that nothing was stored, not only that a refusal came back: a reason stored beside a refusal
/// would hand the person a message while the agent was told it had not spoken.
/// </remarks>
[Integration]
public sealed class WithdrawingTests : IDisposable
{
    private const string Conversation = "release-152";

    private static readonly DateTimeOffset T0 = new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);
    private static readonly AgentName Orders = AgentName.Create("orders@test");
    private static readonly AgentName Billing = AgentName.Create("billing@test");
    private static readonly AgentName Person = AgentName.Create("human-user@test");

    private readonly SqliteConnection _connection = ParleyDatabase.OpenInMemory();
    private readonly Broker _broker;

    public WithdrawingTests()
    {
        _connection.Execute(
            """
            INSERT INTO nodes (machine, connected, first_seen_utc) VALUES ('test', 1, '2026-12-25T00:00:00.0000000Z');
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

    private Task<SayOutcome> WithdrawAsync(
        long exchange, AgentName from, int minute, IReadOnlyList<long>? settles = null, bool acceptReply = false) =>
        _broker.ClarifyAsync(
            exchange, from, Requests.Model, Requests.Clarify("Pull request 152 is merged."), T0.AddMinutes(minute), Ct,
            settles, acceptReply, withdraw: true);

    private string OutcomeOf(long exchange) =>
        _connection.ExecuteScalar<string?>("SELECT outcome FROM exchanges WHERE id = @X;", new { X = exchange }) ?? "open";

    private long Messages() => _connection.ExecuteScalar<long>("SELECT count(*) FROM messages;");

    private long WaitingOnThePerson() => _connection.ExecuteScalar<long>(
        "SELECT count(*) FROM exchanges WHERE state = 'OPEN' AND owed_by = @P;", new { P = Person.Value });

    private string? VoteOf(AgentName agent) => _connection.ExecuteScalar<string?>(
        "SELECT vote FROM conversation_participants WHERE conversation_id = @C AND agent = @A;",
        new { C = Conversation, A = agent.Value });

    private string StateOf(string conversation) => _connection.ExecuteScalar<string>(
        "SELECT state FROM conversations WHERE id = @C;", new { C = conversation })!;

    // Refused for this reason, with nothing stored and the exchange as it was.
    private async Task RefusedAsync(Func<Task<SayOutcome>> withdraw, long exchange, AcceptProblem problem)
    {
        var before = Messages();
        var outcome = OutcomeOf(exchange);

        var said = await withdraw();

        Assert.Equal(TransitionError.CannotAccept, said.Error);
        Assert.Equal(problem, said.CannotAccept);
        Assert.False(said.Withdrawn);
        Assert.Equal(before, Messages());
        Assert.Equal(outcome, OutcomeOf(exchange));
    }

    [Fact]
    public async Task The_reason_closes_the_agents_own_request_and_nothing_waits_on_the_person()
    {
        var asked = await AskAsync(Orders, Person, "Merge pull request 152", 1);
        var other = await AskAsync(Orders, Person, "Which schema?", 2);

        Assert.Equal(2, WaitingOnThePerson());

        var said = await WithdrawAsync(asked, Orders, 3);

        Assert.True(said.Succeeded, $"refused: {said.Error} {said.CannotAccept}");
        Assert.True(said.Withdrawn);
        Assert.False(said.Accepted);
        Assert.Equal("withdrawn", OutcomeOf(asked));
        Assert.Equal("open", OutcomeOf(other));
        Assert.Equal(1, WaitingOnThePerson());

        // The reason is the requester's Clarify, at the instant the exchange closed, and no Result is written.
        Assert.Equal("clarify", _connection.ExecuteScalar<string>(
            """
            SELECT m.type FROM messages m JOIN exchanges e ON e.id = m.exchange_id
             WHERE e.id = @X AND m.id = @M AND m.from_agent = @Orders AND m.created_utc = e.closed_utc;
            """,
            new { X = asked, M = said.Message!.Id, Orders = Orders.Value }));
        Assert.Equal(0L, _connection.ExecuteScalar<long>(
            "SELECT count(*) FROM messages WHERE exchange_id = @X AND type = 'result';", new { X = asked }));
    }

    [Fact]
    public async Task A_todo_from_a_result_is_taken_back_the_same_way()
    {
        var asked = await AskAsync(Person, Orders, "fix the rounding", 1);
        var result = await _broker.ResultAsync(
            asked, Orders, Requests.Model, Requests.Result(), T0.AddMinutes(2), Ct, todos: ["Merge pull request 152"]);
        var todo = Assert.Single(result.Todos).ExchangeId;

        Assert.True((await WithdrawAsync(todo, Orders, 3)).Withdrawn);
        Assert.Equal("withdrawn", OutcomeOf(todo));
        Assert.Equal(0, WaitingOnThePerson());
    }

    [Fact]
    public async Task Once_the_person_has_replied_their_words_are_read_first()
    {
        var asked = await AskAsync(Orders, Person, "Merge pull request 152", 1);
        Assert.True((await SayAsync(asked, Person, "not yet, the tests are red", 2)).Succeeded);

        await RefusedAsync(() => WithdrawAsync(asked, Orders, 3), asked, AcceptProblem.Replied);
    }

    [Fact]
    public async Task The_persons_own_request_is_not_the_agents_to_take_back()
    {
        var asked = await AskAsync(Person, Orders, "export last month's invoices", 1);

        await RefusedAsync(() => WithdrawAsync(asked, Orders, 2), asked, AcceptProblem.NotYourRequest);
    }

    [Fact]
    public async Task The_persons_own_request_the_agent_asked_back_about_is_not_either()
    {
        var asked = await AskAsync(Person, Orders, "export last month's invoices", 1);
        Assert.True((await SayAsync(asked, Orders, "net or gross?", 2)).Succeeded);

        await RefusedAsync(() => WithdrawAsync(asked, Orders, 3), asked, AcceptProblem.NotYourRequest);
    }

    [Fact]
    public async Task Between_agents_neither_side_takes_it_back()
    {
        var asked = await AskAsync(Orders, Billing, "is the total gross or net?", 1);

        await RefusedAsync(() => WithdrawAsync(asked, Orders, 2), asked, AcceptProblem.NotToThePerson);
        await RefusedAsync(() => WithdrawAsync(asked, Billing, 2), asked, AcceptProblem.NotYourRequest);
    }

    [Fact]
    public async Task Another_agents_request_to_the_person_is_not_its_own()
    {
        var asked = await AskAsync(Billing, Person, "Merge pull request 152", 1);
        var before = Messages();

        var said = await WithdrawAsync(asked, Orders, 2);

        Assert.Equal(TransitionError.NotAParticipant, said.Error);
        Assert.Equal(before, Messages());
        Assert.Equal("open", OutcomeOf(asked));
    }

    public static TheoryData<string> BadReasons =>
    [
        """{"text":""}""",
        """{"text":"  \t "}""",
        """{"text":"\u200b\ufeff"}""",
        """{"text":"\u3164 \ufe0f"}""",
        """{"text":"\ud800"}""",
        """{"text":"It is merged.\nSo is 153."}""",
        """{"text":"It is merged.\u202e"}""",
        $$"""{"text":"{{new string('m', 301)}}"}""",
        $$"""{"text":"It is merged.{{new string(' ', 300)}}"}""",
        """{"text":"It is merged.","note":"and words nobody is shown"}""",
        """{"ask":"It is merged."}""",
        """{"outcomes":[{"id":"request","outcome":"done","text":"It is merged."}]}""",
        "{}",
        "[]",
    ];

    [Theory]
    [MemberData(nameof(BadReasons))]
    public async Task A_reason_that_is_missing_or_is_not_one_short_line_is_refused_whoever_sends_it(string payload)
    {
        // The broker holds it, not only the agent's tool: a reason nobody can read, or a report in its place, reaches no store.
        var asked = await AskAsync(Orders, Person, "Merge pull request 152", 1);
        var before = Messages();

        _ = await Assert.ThrowsAsync<ArgumentException>(() => _broker.ClarifyAsync(
            asked, Orders, Requests.Model, payload, T0.AddMinutes(2), Ct, withdraw: true));

        Assert.Equal(before, Messages());
        Assert.Equal("open", OutcomeOf(asked));
    }

    [Fact]
    public async Task A_reason_of_300_characters_is_kept_whole_and_one_more_is_told_the_limit()
    {
        var asked = await AskAsync(Orders, Person, "Merge pull request 152", 1);

        Task<SayOutcome> With(string reason) => _broker.ClarifyAsync(
            asked, Orders, Requests.Model, Requests.Clarify(reason), T0.AddMinutes(2), Ct, withdraw: true);

        var refused = await Assert.ThrowsAsync<ArgumentException>(() => With(new string('m', 301)));
        Assert.Contains("301 characters; it is one line of at most 300", refused.Message, StringComparison.Ordinal);

        var said = await With(new string('m', 300));

        Assert.True(said.Withdrawn);
        Assert.Equal(new string('m', 300), PayloadShape.Spoken(said.Message!.PayloadJson));
    }

    [Fact]
    public async Task It_is_not_given_with_settles()
    {
        var asked = await AskAsync(Orders, Person, "Merge pull request 152", 1);
        var other = await AskAsync(Orders, Person, "Which schema?", 2);

        await RefusedAsync(() => WithdrawAsync(asked, Orders, 3, settles: [other]), asked, AcceptProblem.WithSettles);
        Assert.Equal("open", OutcomeOf(other));
    }

    [Fact]
    public async Task It_is_not_given_with_accept_reply()
    {
        var asked = await AskAsync(Orders, Person, "Merge pull request 152", 1);

        await RefusedAsync(() => WithdrawAsync(asked, Orders, 2, acceptReply: true), asked, AcceptProblem.Both);
    }

    [Theory]
    [InlineData("reply")]
    [InlineData("close")]
    [InlineData("mark done")]
    public async Task What_the_person_did_first_stands_and_the_withdrawal_is_refused(string first)
    {
        var asked = await AskAsync(Orders, Person, "Merge pull request 152", 1);

        switch (first)
        {
            case "reply":
                Assert.True((await SayAsync(asked, Person, "merged", 2)).Succeeded);
                break;
            case "close":
                Assert.NotNull(await new OperatorConsole(_connection).CloseRequestAsync(asked, null, T0.AddMinutes(2), Ct));
                break;
            default:
                Assert.True((await _broker.ResultAsync(
                    asked, Person, Requests.Model, Requests.Result((PayloadShape.WholeRequest, "done")), T0.AddMinutes(2), Ct))
                    .Succeeded);
                break;
        }

        var before = Messages();
        var stands = OutcomeOf(asked);

        var said = await WithdrawAsync(asked, Orders, 3);

        Assert.Equal(first == "reply" ? TransitionError.CannotAccept : TransitionError.ExchangeNotOpen, said.Error);
        Assert.Equal(before, Messages());
        Assert.Equal(stands, OutcomeOf(asked));
    }

    [Fact]
    public async Task After_a_withdrawal_everything_the_person_or_the_agent_sends_there_is_refused()
    {
        var asked = await AskAsync(Orders, Person, "Merge pull request 152", 1);
        Assert.True((await WithdrawAsync(asked, Orders, 2)).Withdrawn);
        var before = Messages();

        Assert.Equal(TransitionError.ExchangeNotOpen, (await SayAsync(asked, Person, "merged", 3)).Error);
        Assert.Equal(TransitionError.ExchangeNotOpen, (await _broker.ResultAsync(
            asked, Person, Requests.Model, Requests.Result(), T0.AddMinutes(3), Ct)).Error);
        Assert.Null(await new OperatorConsole(_connection).CloseRequestAsync(asked, null, T0.AddMinutes(3), Ct));
        Assert.Equal(TransitionError.ExchangeNotOpen, (await WithdrawAsync(asked, Orders, 3)).Error);

        Assert.Equal(before, Messages());
        Assert.Equal("withdrawn", OutcomeOf(asked));
    }

    [Fact]
    public async Task Taking_back_the_persons_last_todo_is_no_yes_of_theirs_to_the_poll()
    {
        // Accepting their reply on it is (exchange #383). Here they said nothing, so the poll goes on waiting for them.
        var asked = await AskAsync(Person, Billing, "fix the invoice rounding", 1);
        var result = await _broker.ResultAsync(
            asked, Billing, Requests.Model, Requests.Result(), T0.AddMinutes(2), Ct, todos: ["Merge pull request 152"]);
        var todo = Assert.Single(result.Todos).ExchangeId;

        Assert.True((await _broker.ConcludeAsync(Conversation, Billing, finished: true, T0.AddMinutes(3), Ct)).Succeeded);
        var polls = new ConversationRepository(_connection);
        Assert.Equal(1, await polls.CountOutstandingPollsAsync(Person, Ct));

        Assert.True((await WithdrawAsync(todo, Billing, 4)).Withdrawn);

        Assert.Null(VoteOf(Person));
        Assert.Equal("CLOSING", StateOf(Conversation));
        Assert.Equal(1, await polls.CountOutstandingPollsAsync(Person, Ct));
        Assert.Equal("done", VoteOf(Billing));

        // Nor does the broker's own pass close it on their behalf.
        _ = await _broker.TickAsync(T0.AddMinutes(5), Ct);
        Assert.Null(VoteOf(Person));
        Assert.Equal("CLOSING", StateOf(Conversation));
    }

    [Fact]
    public async Task A_request_to_the_persons_role_does_not_count_a_withdrawn_exchange_as_answered()
    {
        // Nobody answered it: the asker took it back (SPEC.md §5.5).
        var sent = await _broker.RequestRoleAsync(
            Orders, PersonSeat.Role, Requests.Model, Requests.Request("Approve the deploy"), T0.AddMinutes(1), Conversation, Ct);
        var asked = Assert.Single(sent).Exchange!.Id;

        Assert.True((await WithdrawAsync(asked, Orders, 2)).Withdrawn);

        var progress = await new ExchangeRepository(_connection).GetRoleProgressAsync(asked, Ct);

        Assert.NotNull(progress);
        Assert.Equal(1, progress!.Asked);
        Assert.Equal(0, progress.Answered);
    }
}
