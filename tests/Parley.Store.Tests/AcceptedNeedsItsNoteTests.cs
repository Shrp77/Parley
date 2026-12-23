using Dapper;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Parley.Store.Tests;

/// <summary>
/// Storage holds the rule for <c>accepted</c> again, below the broker (SPEC.md §5.6, §9.3): only an agent's own Request
/// to the person, on the agent's turn, beside the closing note it wrote at that instant, and never Parley's.
/// </summary>
[Integration]
public sealed class AcceptedNeedsItsNoteTests : IDisposable
{
    private const string Opened = "2026-12-01T09:00:00.0000000+00:00";
    private const string Closed = "2026-12-01T09:05:00.0000000+00:00";

    private readonly SqliteConnection _connection = ParleyDatabase.OpenInMemory();

    public AcceptedNeedsItsNoteTests() =>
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
    public void The_requesters_note_on_its_own_turn_closes_its_request_to_the_person()
    {
        Open("orders@test", "human-user@test", owedBy: "orders@test");
        Note("orders@test", "human-user@test", Closed);

        Accept();

        Assert.Equal("accepted", _connection.ExecuteScalar<string>("SELECT outcome FROM exchanges WHERE id = 1;"));
    }

    [Fact]
    public void With_no_note_at_that_instant_it_is_refused()
    {
        Open("orders@test", "human-user@test", owedBy: "orders@test");
        Note("orders@test", "human-user@test", Opened);

        Assert.Refused(Accept);
    }

    [Fact]
    public void A_note_from_the_person_does_not_count()
    {
        Open("orders@test", "human-user@test", owedBy: "orders@test");
        Note("human-user@test", "orders@test", Closed);

        Assert.Refused(Accept);
    }

    [Fact]
    public void Between_agents_it_is_refused()
    {
        Open("orders@test", "billing@test", owedBy: "orders@test");
        Note("orders@test", "billing@test", Closed);

        Assert.Refused(Accept);
    }

    [Fact]
    public void Parley_never_accepts()
    {
        Open("parley-facilitator@test", "human-user@test", owedBy: "parley-facilitator@test");
        Note("parley-facilitator@test", "human-user@test", Closed);

        Assert.Refused(Accept);
    }

    [Fact]
    public void While_the_person_owes_the_move_it_is_refused()
    {
        Open("orders@test", "human-user@test", owedBy: "human-user@test");
        Note("orders@test", "human-user@test", Closed);

        Assert.Refused(Accept);
    }

    private void Open(string requester, string receiver, string owedBy)
    {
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
    }

    private void Note(string from, string to, string at) =>
        _connection.Execute(
            """
            INSERT INTO messages (exchange_id, type, from_agent, to_agent, responder_model, payload_json, content_hash,
                                  conversation_id, created_utc)
            VALUES (1, 'clarify', @From, @To, 'claude-opus-5', '{"text":"thanks"}', printf('%064d', 2), 'work', @At);
            """,
            new { From = from, To = to, At = at });

    private void Accept() =>
        _connection.Execute(
            "UPDATE exchanges SET state = 'CLOSED', closed_utc = @Closed, outcome = 'accepted' WHERE id = 1;",
            new { Closed });

    private static class Assert
    {
        public static void Refused(Action act)
        {
            var refused = Xunit.Assert.Throws<SqliteException>(act);
            Xunit.Assert.Contains("accepted only by its requester", refused.Message, StringComparison.Ordinal);
        }

        public static void Equal<T>(T expected, T actual) => Xunit.Assert.Equal(expected, actual);
    }
}
