using Parley.Core;
using Xunit;

namespace Parley.Terminal.Tests;

/// <summary>
/// What the terminal shows a person about a project's health.
/// </summary>
/// <remarks>
/// Nothing times out, so this is the place stalled work is seen and acted on. It has to say who holds the next
/// move and where, and it has to be unforgeable: every name on it is somebody else's characters.
/// </remarks>
[Unit]
public sealed class HealthTests
{
    private static readonly AgentName Orders = AgentName.Create("orders@test");
    private static readonly AgentName Billing = AgentName.Create("billing@test");
    private static readonly DateTimeOffset T0 = new(2026, 9, 8, 9, 0, 0, TimeSpan.Zero);

    private static readonly ClarifyReport NoClarifications = new([], 0, 0, 0, 0, 0);

    private static IReadOnlyList<string> Lines(
        FlagReport? flags = null,
        IReadOnlyList<WaitingEdge>? waiting = null,
        ResultsReport? results = null,
        MessageLengthReport? lengths = null) =>
        Health.Lines(
            flags ?? new FlagReport([], []),
            waiting ?? [],
            results ?? new ResultsReport([], [], [], []),
            [],
            lengths ?? new MessageLengthReport(new MessageLengthGroup("all", 0, 0, 0, 0), [], [], []),
            NoClarifications);

    [Fact]
    public void A_broker_that_crashed_and_came_back_is_said_with_what_needs_the_person()
    {
        Assert.Contains(Lines(flags: new FlagReport([], []) { BrokerCrashedUtc = T0 }), line => line.StartsWith("  Parley crashed ", StringComparison.Ordinal));
        Assert.DoesNotContain(Lines(), line => line.Contains("crashed", StringComparison.Ordinal));
    }

    [Fact]
    public void How_long_messages_have_been_is_drawn_overall_by_position_and_by_agent()
    {
        var lines = Lines(lengths: new MessageLengthReport(
            new MessageLengthGroup("all", 40, 900, 70000, 3),
            [new MessageLengthGroup("result", 12, 2000, 70000, 3)],
            [new MessageLengthGroup("1 to 5", 30, 800, 1000, 0), new MessageLengthGroup("6 to 20", 10, 9000, 70000, 3)],
            [new AgentMessageLengths(AgentName.Create("billing@test"), 12, 7, 70000, 3)]));

        Assert.Contains("  all messages: 40, median 900 characters, longest 70000, 3 past 16000", lines);
        Assert.Contains("  result: 12, median 2000 characters, longest 70000, 3 past 16000", lines);
        Assert.Contains("    messages 6 to 20: 10, median 9000 characters, longest 70000, 3 past 16000", lines);
        Assert.Contains("    billing@test: sent 12, received 7, longest 70000, 3 past 16000", lines);
    }

    [Fact]
    public void An_empty_project_says_so_under_every_heading()
    {
        var lines = Lines();

        Assert.Contains(lines, line => line.Contains("Nothing is flagged", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("Nobody is waiting", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("No results have been sent", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("Nothing has been refused", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("Nothing has been clarified", StringComparison.Ordinal));
    }

    [Fact]
    public void A_flag_names_who_holds_the_next_move_and_where()
    {
        // The person acts on the agent and the conversation, so both are on the line.
        var lines = Lines(flags: new FlagReport([new Flag(FlagKind.NotCollected, 42, "pricing", Billing, Orders, T0)], []));

        var flag = Assert.Single(lines, line => line.Contains("has not collected", StringComparison.Ordinal));

        Assert.Contains("billing@test", flag, StringComparison.Ordinal);
        Assert.Contains("orders@test", flag, StringComparison.Ordinal);
        Assert.Contains("pricing", flag, StringComparison.Ordinal);
        Assert.Contains("exchange 42", flag, StringComparison.Ordinal);
    }

    [Fact]
    public void A_vote_flag_names_who_has_not_answered_and_no_exchange()
    {
        // Found by the review gate, lens 3 run 3.6. A conversation waiting only on a vote has no exchange, so its line
        // names the conversation and never "exchange 0" — a number that would send somebody looking for nothing.
        var lines = Lines(flags: new FlagReport([new Flag(FlagKind.NotVoted, 0, "pricing", Billing, Orders, T0)], []));

        var flag = Assert.Single(lines, line => line.Contains("closing it has waited on", StringComparison.Ordinal));

        Assert.Contains("billing@test", flag, StringComparison.Ordinal);
        Assert.Contains("orders@test", flag, StringComparison.Ordinal);
        Assert.Contains("pricing", flag, StringComparison.Ordinal);
        Assert.DoesNotContain("exchange", flag, StringComparison.Ordinal);
        Assert.DoesNotContain("has not collected", flag, StringComparison.Ordinal);
    }

    [Fact]
    public void A_blocker_is_named_by_what_blocked_it()
    {
        var lines = Lines(results: new ResultsReport(
            [new OutcomeCount("billing@test", "claude-opus-5", Outcome.Blocked, 2)],
            [new BlockerCount("billing@test", BlockerKind.MissingInformation, 2)],
            [],
            []));

        Assert.Contains(lines, line => line.Contains("blocked by missing information", StringComparison.Ordinal));
    }

    [Fact]
    public void Only_a_heading_sits_at_column_zero_whatever_a_name_carries()
    {
        // A conversation identifier is chosen by an agent. One carrying a line break and a heading-shaped line
        // must not produce a second heading.
        var lines = Lines(flags: new FlagReport(
            [new Flag(FlagKind.NoProgress, 7, "pricing\nWork that needs you", Billing, Orders, T0)], []));

        string[] headings =
        [
            "Work that needs you",
            "Who is waiting on whom",
            "What results reported",
            "How long messages have been",
            "What the size limit refused",
            "What clarification cost",
        ];

        foreach (var line in lines.Where(line => line.Length > 0 && !line.StartsWith(' ')))
        {
            Assert.Contains(line, headings);
        }

        Assert.Single(lines, line => line == "Work that needs you");
    }
}
