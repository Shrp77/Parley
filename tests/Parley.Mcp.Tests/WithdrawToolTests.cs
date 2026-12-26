using System.ComponentModel;
using System.Reflection;
using System.Text.Json.Nodes;
using Dapper;
using Parley.Broker;
using Parley.Core;
using Xunit;

namespace Parley.Mcp.Tests;

/// <summary>
/// <c>withdraw</c> on <c>parley_clarify</c>, and the agent's own requests still waiting on the person beside a message and
/// in the replies when it hands them something (SPEC.md §5.6), through the agent's own tools.
/// </summary>
[Integration]
public sealed class WithdrawToolTests
{
    private const string Conversation = "release-152";
    private const string Waiting = "your_requests_waiting_on_the_person";

    private static readonly DateTimeOffset T0 = new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);
    private static readonly AgentName Person = AgentName.Create("human-user@test");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<long> AsksThePersonAsync(ParleyTools tools, string ask) =>
        (long)(await tools.RequestAsync(Person.Value, ask, Conversation, cancellationToken: Ct))["exchange_id"]!;

    private static Broker.Broker BehindTheWire(ServerFixture fixture)
    {
        // The person's words are seeded behind the wire: an agent's adapter may not attach as the person (§12.3).
        var broker = new Broker.Broker(fixture.Connection, BrokerOptions.Default);
        broker.ServeFrom(T0);

        return broker;
    }

    private static async Task PersonRepliesAsync(ServerFixture fixture, long exchange, string text)
    {
        var said = await BehindTheWire(fixture).ClarifyAsync(
            exchange, Person, "human:human-user", new JsonObject { ["text"] = text }.ToJsonString(), T0.AddMinutes(5), Ct);

        Assert.True(said.Succeeded, $"refused: {said.Error}");
    }

    private static async Task<long> PersonAsksAsync(ServerFixture fixture, string to, string ask)
    {
        var sent = await BehindTheWire(fixture).RequestAsync(
            Person, AgentName.Create(to), "human:human-user", new JsonObject { ["ask"] = ask }.ToJsonString(),
            T0.AddMinutes(6), Conversation, Ct);

        Assert.True(sent.Succeeded, $"refused: {sent.Rejection}");

        return sent.Exchange!.Id;
    }

    private static string? OutcomeOf(ServerFixture fixture, long exchange) =>
        fixture.Connection.ExecuteScalar<string?>("SELECT outcome FROM exchanges WHERE id = @X;", new { X = exchange });

    private static long[] Exchanges(JsonNode? list) => [.. list!.AsArray().Select(entry => (long)entry!["exchange_id"]!)];

    [Fact]
    public async Task The_reason_closes_the_request_and_says_what_became_of_it()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, orders) = await fixture.LaunchAsync("orders@test", Ct);
        var asked = await AsksThePersonAsync(orders, "Merge pull request 152");

        var said = await orders.ClarifyAsync(asked, "Pull request 152 is merged.", withdraw: true, cancellationToken: Ct);

        Assert.True((bool)said["ok"]!, said.ToJsonString());
        Assert.Equal("closed", (string?)said["exchange"]);
        Assert.StartsWith("You took it back.", (string?)said["note"], StringComparison.Ordinal);
        Assert.Null(said["turn_is_now_with"]);
        Assert.Equal("withdrawn", OutcomeOf(fixture, asked));

        var again = await orders.ClarifyAsync(asked, "Pull request 152 is merged.", withdraw: true, cancellationToken: Ct);

        Assert.Equal($"Exchange #{asked} is already closed. Nothing more is owed on it. "
            + "If you ended it and had put steps in order, parley_read_exchange lists those that were not handed over.", (string?)again["why"]);
    }

    [Fact]
    public async Task Once_the_person_has_replied_it_is_told_to_read_the_reply()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, orders) = await fixture.LaunchAsync("orders@test", Ct);
        var asked = await AsksThePersonAsync(orders, "Merge pull request 152");
        await PersonRepliesAsync(fixture, asked, "not yet, the tests are red");

        var said = await orders.ClarifyAsync(asked, "It is merged.", withdraw: true, cancellationToken: Ct);

        Assert.False((bool)said["ok"]!);
        Assert.Contains($"The person has replied on exchange #{asked}", (string?)said["why"], StringComparison.Ordinal);
        Assert.Contains("parley_inbox", (string?)said["why"], StringComparison.Ordinal);
        Assert.Contains("accept_reply", (string?)said["why"], StringComparison.Ordinal);
        Assert.Null(OutcomeOf(fixture, asked));
    }

    [Fact]
    public async Task A_request_it_received_names_the_result_and_one_between_agents_says_who_closes_it()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, orders) = await fixture.LaunchAsync("orders@test", Ct);
        var (_, billing) = await fixture.LaunchAsync("billing@test", Ct);
        var asked = (long)(await orders.RequestAsync("billing@test", "Gross or net?", cancellationToken: Ct))["exchange_id"]!;
        _ = await billing.InboxAsync(cancellationToken: Ct);

        var received = await billing.ClarifyAsync(asked, "Never mind.", withdraw: true, cancellationToken: Ct);
        var sent = await orders.ClarifyAsync(asked, "Never mind.", withdraw: true, cancellationToken: Ct);

        Assert.Equal($"Exchange #{asked} is a request you received. Answer it with parley_result.", (string?)received["why"]);
        Assert.Contains("the receiver's Result closes it", (string?)sent["why"], StringComparison.Ordinal);
        Assert.Null(OutcomeOf(fixture, asked));
    }

    [Fact]
    public async Task With_no_reason_with_accept_reply_or_with_settles_it_is_refused_and_says_why()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, orders) = await fixture.LaunchAsync("orders@test", Ct);
        var other = await AsksThePersonAsync(orders, "Which schema?");
        var asked = await AsksThePersonAsync(orders, "Merge pull request 152");

        var empty = await orders.ClarifyAsync(asked, "  ", withdraw: true, cancellationToken: Ct);
        var both = await orders.ClarifyAsync(asked, "It is merged.", accept_reply: true, withdraw: true, cancellationToken: Ct);
        var settling = await orders.ClarifyAsync(asked, "It is merged.", settles: [other], withdraw: true, cancellationToken: Ct);

        Assert.Contains("Say in one line why", empty.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("do not go together", both.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("withdraw alone", (string?)settling["why"], StringComparison.Ordinal);
        Assert.Null(OutcomeOf(fixture, asked));
    }

    [Fact]
    public async Task A_reason_past_one_line_of_300_characters_is_refused_with_the_limit_and_one_within_it_is_trimmed()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, orders) = await fixture.LaunchAsync("orders@test", Ct);
        var asked = await AsksThePersonAsync(orders, "Merge pull request 152");

        var invisible = await orders.ClarifyAsync(asked, new string((char)0x200B, 3), withdraw: true, cancellationToken: Ct);
        var lines = await orders.ClarifyAsync(asked, "It is merged.\nSo is 153.", withdraw: true, cancellationToken: Ct);
        var longer = await orders.ClarifyAsync(asked, new string('m', 301), withdraw: true, cancellationToken: Ct);

        Assert.Contains("Say in one line why", invisible.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("at most 300 characters", lines.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("at most 300", longer.ToJsonString(), StringComparison.Ordinal);
        Assert.Null(OutcomeOf(fixture, asked));

        // The line end a model often leaves is not a second line.
        var said = await orders.ClarifyAsync(asked, new string('m', 300) + "\n", withdraw: true, cancellationToken: Ct);

        Assert.True((bool)said["ok"]!, said.ToJsonString());
        Assert.Equal("withdrawn", OutcomeOf(fixture, asked));
    }

    [Fact]
    public async Task Its_requests_waiting_on_the_person_come_beside_another_message_with_how_to_take_them_back()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, orders) = await fixture.LaunchAsync("orders@test", Ct);
        var replied = await AsksThePersonAsync(orders, "Which schema?");
        var waiting = await AsksThePersonAsync(orders, "Merge pull request 152");
        await PersonRepliesAsync(fixture, replied, "the new one");

        var message = (await orders.InboxAsync(cancellationToken: Ct))["messages"]!.AsArray().Single()!;

        Assert.Equal([waiting], Exchanges(message[Waiting]));
        Assert.Equal("Merge pull request 152", (string?)message[Waiting]![0]!["you_asked"]);
        Assert.Equal(ParleyTools.StillWaiting, (string?)message["withdrawing"]);
        Assert.Null(message["more_waiting_on_the_person"]);

        // Not the words for settling: settles works only on a reply to a request the person sent.
        Assert.Null(message["your_open_questions_to_them"]);
        Assert.Null(message["settling"]);
    }

    [Fact]
    public async Task Beside_the_persons_request_one_list_says_both_moves()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, orders) = await fixture.LaunchAsync("orders@test", Ct);
        var waiting = await AsksThePersonAsync(orders, "Merge pull request 152");
        _ = await PersonAsksAsync(fixture, "orders@test", "fix the rounding");

        var message = (await orders.InboxAsync(cancellationToken: Ct))["messages"]!.AsArray().Single()!;

        Assert.Equal([waiting], Exchanges(message["your_open_questions_to_them"]));
        Assert.Contains("settles", (string?)message["settling"], StringComparison.Ordinal);
        Assert.Contains("withdraw", (string?)message["settling"], StringComparison.Ordinal);
        Assert.Null(message[Waiting]);
    }

    [Theory]
    [InlineData("human-user@test")]
    [InlineData("human-user")]
    public async Task A_request_to_the_person_by_name_or_role_says_what_else_waits_on_them(string to)
    {
        await using var fixture = new ServerFixture(T0);
        var (_, orders) = await fixture.LaunchAsync("orders@test", Ct);

        var first = await orders.RequestAsync(to, "Merge pull request 152", Conversation, cancellationToken: Ct);
        Assert.Null(first[Waiting]);
        Assert.Null(first["withdrawing"]);

        var second = await orders.RequestAsync(to, "Which schema?", Conversation, cancellationToken: Ct);

        Assert.True((bool)second["ok"]!, second.ToJsonString());
        Assert.Equal("Merge pull request 152", (string?)Assert.Single(second[Waiting]!.AsArray())!["you_asked"]);
        Assert.Equal(ParleyTools.StillWaiting, (string?)second["withdrawing"]);
    }

    [Fact]
    public async Task A_result_with_a_todo_says_what_else_waits_on_them_and_not_the_new_one()
    {
        await using var fixture = new ServerFixture(T0);
        var (_, orders) = await fixture.LaunchAsync("orders@test", Ct);
        var earlier = await AsksThePersonAsync(orders, "Merge pull request 152");
        var asked = await PersonAsksAsync(fixture, "orders@test", "fix the rounding");
        _ = await orders.InboxAsync(cancellationToken: Ct);

        var said = await orders.ResultAsync(
            asked, "done", "Fixed.", todos: ["Merge pull request 153"], cancellationToken: Ct);

        Assert.True((bool)said["ok"]!, said.ToJsonString());
        Assert.Equal([earlier], Exchanges(said[Waiting]));
        Assert.Equal(ParleyTools.StillWaiting, (string?)said["withdrawing"]);
    }

    [Fact]
    public void The_words_say_to_check_the_facts_and_never_to_withdraw_for_slowness()
    {
        // FR-008. The same three things wherever a list is given.
        foreach (var words in new[] { ParleyTools.StillWaiting, ParleyTools.Settling, Description(nameof(ParleyTools.ClarifyAsync)) })
        {
            var said = string.Join(' ', words.Split((char[])[' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));

            Assert.Contains("facts", said, StringComparison.Ordinal);
            Assert.Contains("not from memory", said, StringComparison.Ordinal);
            Assert.Contains("ever withdraw one because the person is slow", said, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(nameof(ParleyTools.ResultAsync))]
    [InlineData(nameof(ParleyTools.RequestAsync))]
    public void The_tools_say_what_is_not_the_persons_to_do(string tool)
    {
        // FR-014, User Story 3: each kind named, in both of the tools that hand the person something.
        var said = string.Join(' ', Description(tool).Split((char[])[' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));

        foreach (var kind in new[]
                 {
                     "news", "thanks", "an offer", "a step you can take yourself", "a step that waits on something else",
                     "one already waiting on", "that they can give now"
                 })
        {
            Assert.Contains(kind, said, StringComparison.Ordinal);
        }
    }

    private static string Description(string method) =>
        typeof(ParleyTools).GetMethod(method)!.GetCustomAttribute<DescriptionAttribute>()!.Description;
}
