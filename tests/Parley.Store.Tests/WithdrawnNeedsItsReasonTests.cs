using Dapper;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Parley.Store.Tests;

/// <summary>
/// Storage holds the rule for <c>withdrawn</c> again, below the broker (SPEC.md §5.6, §9.3): only an agent's own Request
/// to the person, while the person owes the next move, beside the reason it wrote at that instant, and never Parley's.
/// </summary>
[Integration]
public sealed class WithdrawnNeedsItsReasonTests : IDisposable
{
    private const string Opened = "2026-12-01T09:00:00.0000000+00:00";
    private const string Closed = "2026-12-01T09:05:00.0000000+00:00";

    private readonly SqliteConnection _connection = ParleyDatabase.OpenInMemory();

    public WithdrawnNeedsItsReasonTests() =>
        _connection.Execute(
            """
            INSERT INTO agents (name, adapter, tier, status) VALUES
              ('human-user@test', 'parley-console', 'pull', 'active'),
              ('parley-facilitator@test', 'parley-facilitator', 'pull', 'active'),
              ('orders@test', 'claude-code', 'full', 'active'),
              ('billing@test', 'claude-code', 'full', 'active');
            INSERT INTO conversations (id, state, opened_utc) VALUES ('work', 'OPEN', @Opened);
            """,
            new { Opened });

    public void Dispose() => _connection.Dispose();

    [Fact]
    public void The_requesters_reason_while_the_person_owes_the_move_takes_its_request_back()
    {
        Open("orders@test", "human-user@test", owedBy: "human-user@test");
        Reason("orders@test", "human-user@test", Closed);

        Withdraw();

        Assert.Equal("withdrawn", _connection.ExecuteScalar<string>("SELECT outcome FROM exchanges WHERE id = 1;"));
    }

    [Fact]
    public void With_no_reason_at_that_instant_it_is_refused()
    {
        Open("orders@test", "human-user@test", owedBy: "human-user@test");
        Reason("orders@test", "human-user@test", Opened);

        AssertRefused();
    }

    [Fact]
    public void Words_from_the_person_do_not_count()
    {
        Open("orders@test", "human-user@test", owedBy: "human-user@test");
        Reason("human-user@test", "orders@test", Closed);

        AssertRefused();
    }

    [Fact]
    public void Between_agents_it_is_refused()
    {
        Open("orders@test", "billing@test", owedBy: "billing@test");
        Reason("orders@test", "billing@test", Closed);

        AssertRefused();
    }

    [Fact]
    public void Parley_never_withdraws()
    {
        Open("parley-facilitator@test", "human-user@test", owedBy: "human-user@test");
        Reason("parley-facilitator@test", "human-user@test", Closed);

        AssertRefused();
    }

    [Fact]
    public void Once_the_person_has_replied_it_is_refused()
    {
        Open("orders@test", "human-user@test", owedBy: "orders@test");
        Reason("orders@test", "human-user@test", Closed);

        AssertRefused();
    }

    [Fact]
    public void The_persons_own_request_is_not_the_agents_to_take_back()
    {
        Open("human-user@test", "orders@test", owedBy: "orders@test");
        Reason("orders@test", "human-user@test", Closed);

        AssertRefused();
    }

    private void Open(string requester, string receiver, string owedBy) =>
        _connection.Execute(
            """
            INSERT INTO exchanges (id, pair_key, requester, receiver, owed_by, state, uncollected_flag_ms,
                                   stalled_flag_ms, opened_utc, request_hash, conversation_id)
            VALUES (1, min(@Requester, @Receiver) || char(31) || max(@Requester, @Receiver), @Requester, @Receiver,
                    @OwedBy, 'OPEN', 1000, 2000, @Opened, 'h1', 'work');
            INSERT INTO messages (exchange_id, type, from_agent, to_agent, responder_model, payload_json, content_hash,
                                  conversation_id, created_utc)
            VALUES (1, 'request', @Requester, @Receiver, 'claude-opus-5', '{"ask":"merge it"}', printf('%064d', 1),
                    'work', @Opened);
            """,
            new { Requester = requester, Receiver = receiver, OwedBy = owedBy, Opened });

    private void Reason(string from, string to, string at) =>
        _connection.Execute(
            """
            INSERT INTO messages (exchange_id, type, from_agent, to_agent, responder_model, payload_json, content_hash,
                                  conversation_id, created_utc)
            VALUES (1, 'clarify', @From, @To, 'claude-opus-5', '{"text":"it is merged"}', printf('%064d', 2), 'work', @At);
            """,
            new { From = from, To = to, At = at });

    private void Withdraw() =>
        _connection.Execute(
            "UPDATE exchanges SET state = 'CLOSED', closed_utc = @Closed, outcome = 'withdrawn' WHERE id = 1;",
            new { Closed });

    private void AssertRefused()
    {
        var refused = Assert.Throws<SqliteException>(Withdraw);

        Assert.Contains("withdrawn only by its requester", refused.Message, StringComparison.Ordinal);
        Assert.Equal("OPEN", _connection.ExecuteScalar<string>("SELECT state FROM exchanges WHERE id = 1;"));
    }
}
