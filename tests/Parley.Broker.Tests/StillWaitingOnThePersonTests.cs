using System.Globalization;
using Dapper;
using Microsoft.Data.Sqlite;
using Parley.Core;
using Parley.Store;
using Xunit;

namespace Parley.Broker.Tests;

/// <summary>
/// An agent handed a message, or handing the person something, is shown its own Requests still waiting on the person in
/// that conversation (SPEC.md §5.6), so it can take back what events have overtaken. Nobody else is shown or sent anything.
/// </summary>
[Integration]
public sealed class StillWaitingOnThePersonTests : IDisposable
{
    private const string Here = "spring-price-update";
    private const string Elsewhere = "warehouse-move";

    private static readonly DateTimeOffset T0 = new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);
    private static readonly AgentName Orders = AgentName.Create("orders@test");
    private static readonly AgentName Billing = AgentName.Create("billing@test");
    private static readonly AgentName Person = AgentName.Create("human-user@test");

    private readonly SqliteConnection _connection = ParleyDatabase.OpenInMemory();
    private readonly Broker _broker;
    private int _minute;

    public StillWaitingOnThePersonTests()
    {
        _connection.Execute(
            """
            INSERT INTO nodes (machine, connected, first_seen_utc) VALUES ('test', 1, '2026-12-25T00:00:00.0000000Z');
            INSERT INTO agents (name, adapter, tier, status) VALUES
                ('orders@test', 'claude-code', 'full', 'active'),
                ('billing@test', 'claude-code', 'full', 'active'),
                ('human-user@test', 'parley-console', 'pull', 'active');
            INSERT INTO conversations (id, state, opened_utc) VALUES
                ('spring-price-update', 'OPEN', '2026-12-25T08:00:00.0000000+00:00'),
                ('warehouse-move', 'OPEN', '2026-12-25T08:00:00.0000000+00:00');
            INSERT INTO conversation_participants (conversation_id, agent, joined_utc)
            SELECT c.id, a.name, '2026-12-25T08:00:00.0000000+00:00' FROM conversations c CROSS JOIN agents a;
            """);

        _broker = new Broker(_connection, BrokerOptions.Default);
        _broker.ServeFrom(T0);
    }

    public void Dispose() => _connection.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DateTimeOffset Next() => T0.AddMinutes(++_minute);

    private async Task<RequestOutcome> RequestAsync(AgentName from, AgentName to, string ask, string conversation = Here)
    {
        var sent = await _broker.RequestAsync(from, to, Requests.Model, Requests.Request(ask), Next(), conversation, Ct);

        Assert.True(sent.Succeeded, $"refused: {sent.Admission.Rejection}");

        return sent;
    }

    private async Task<long> AskAsync(AgentName from, AgentName to, string ask, string conversation = Here) =>
        (await RequestAsync(from, to, ask, conversation)).Exchange!.Id;

    private async Task ClarifyAsync(long exchange, AgentName from, string text) =>
        Assert.True((await _broker.ClarifyAsync(exchange, from, Requests.Model, Requests.Clarify(text), Next(), Ct)).Succeeded);

    private async Task<IReadOnlyList<DeliveredMessage>> CollectAsync(AgentName agent) =>
        (await _broker.CollectInboxAsync(agent, new InboxHolds(), null, Ct)).Inbox.Messages;

    private static long[] Listed(DeliveredMessage message) => [.. message.Settleable?.Select(q => q.ExchangeId) ?? []];

    [Fact]
    public async Task A_message_from_another_agent_brings_the_agents_own_requests_in_that_conversation_and_no_other()
    {
        var first = await AskAsync(Orders, Person, "Merge pull request 152");
        var second = await AskAsync(Orders, Person, "Which schema?");
        _ = await AskAsync(Orders, Person, "Approve the move", Elsewhere);
        _ = await AskAsync(Billing, Person, "Merge billing's");
        _ = await AskAsync(Billing, Orders, "is the total gross or net?");

        var one = Assert.Single(await CollectAsync(Orders));

        Assert.Equal([first, second], Listed(one));
        Assert.Equal(0, one.SettleableLeftOut);
        Assert.Equal("Merge pull request 152", one.Settleable![0].Asked);
        Assert.Equal(T0.AddMinutes(1), one.Settleable[0].OpenedUtc);
    }

    [Fact]
    public async Task The_persons_reply_on_one_request_brings_the_others()
    {
        var replied = await AskAsync(Orders, Person, "Merge pull request 152");
        var other = await AskAsync(Orders, Person, "Which schema?");
        await ClarifyAsync(replied, Person, "merged");

        Assert.Equal([other], Listed(Assert.Single(await CollectAsync(Orders))));
    }

    [Fact]
    public async Task A_result_brings_them_too()
    {
        var waiting = await AskAsync(Orders, Person, "Merge pull request 152");
        var asked = await AskAsync(Orders, Billing, "is the total gross or net?");
        Assert.True((await _broker.ResultAsync(asked, Billing, Requests.Model, Requests.Result(), Next(), Ct)).Succeeded);

        Assert.Equal([waiting], Listed(Assert.Single(await CollectAsync(Orders))));
    }

    [Fact]
    public async Task With_none_there_is_no_list()
    {
        _ = await AskAsync(Orders, Person, "Approve the move", Elsewhere);
        _ = await AskAsync(Billing, Orders, "is the total gross or net?");

        Assert.Null(Assert.Single(await CollectAsync(Orders)).Settleable);
    }

    [Fact]
    public async Task Beside_another_message_the_persons_own_request_it_asked_back_about_is_not_listed()
    {
        // It is not the agent's to take back.
        var theirs = await AskAsync(Person, Orders, "export last month's invoices");
        _ = await CollectAndAcknowledgeAsync(Orders);
        await ClarifyAsync(theirs, Orders, "net or gross?");
        var own = await AskAsync(Orders, Person, "Merge pull request 152");
        _ = await AskAsync(Billing, Orders, "is the total gross or net?");

        var messages = await CollectAsync(Orders);

        Assert.Equal([own], Listed(messages.Single(m => m.Message.From == Billing)));
    }

    [Fact]
    public async Task Several_messages_from_one_conversation_bring_the_list_once()
    {
        var waiting = await AskAsync(Orders, Person, "Merge pull request 152");
        var away = await AskAsync(Orders, Person, "Approve the move", Elsewhere);
        _ = await AskAsync(Billing, Orders, "is the total gross or net?");
        _ = await AskAsync(Billing, Orders, "which quarter?");
        _ = await AskAsync(Billing, Orders, "which warehouse?", Elsewhere);

        var messages = await CollectAsync(Orders);

        Assert.Equal(3, messages.Count);
        Assert.Equal(
            [waiting],
            Assert.Single(messages, m => m.Message.ConversationId == Here && m.Settleable is not null).Settleable!.Select(q => q.ExchangeId));
        Assert.Equal([away], Listed(messages.Single(m => m.Message.ConversationId == Elsewhere)));
    }

    [Fact]
    public async Task Beside_the_persons_request_one_list_serves_settling_and_withdrawing()
    {
        // The message collected first is another agent's, so the list moves to the person's Request, where a reply could
        // also settle what it names, the person's own Request the agent asked back about among them.
        var theirs = await AskAsync(Person, Orders, "export last month's invoices");
        _ = await CollectAndAcknowledgeAsync(Orders);
        await ClarifyAsync(theirs, Orders, "net or gross?");
        var own = await AskAsync(Orders, Person, "Merge pull request 152");
        _ = await AskAsync(Billing, Orders, "is the total gross or net?");
        _ = await AskAsync(Person, Orders, "net, please");
        _ = await AskAsync(Person, Orders, "and the prices for spring");

        var messages = await CollectAsync(Orders);

        Assert.Equal(3, messages.Count);
        Assert.Equal(Billing, messages[0].Message.From);
        Assert.Null(messages[0].Settleable);

        var listed = Assert.Single(messages, m => m.Settleable is not null);
        Assert.Equal(Person, listed.Message.From);
        Assert.Contains("net, please", listed.Message.PayloadJson, StringComparison.Ordinal);
        Assert.Equal([theirs, own], Listed(listed));
    }

    [Fact]
    public async Task At_most_twenty_are_listed_each_cut_and_the_rest_are_counted()
    {
        var asked = new List<long>();

        for (var i = 0; i < Settling.MostListed + 3; i++)
        {
            asked.Add(await AskAsync(Orders, Person, $"question {i.ToString(CultureInfo.InvariantCulture)} " + new string('x', 400)));
        }

        _ = await AskAsync(Billing, Orders, "is the total gross or net?");

        var one = Assert.Single(await CollectAsync(Orders));

        Assert.Equal(asked.Take(Settling.MostListed), Listed(one));
        Assert.Equal(3, one.SettleableLeftOut);
        Assert.All(one.Settleable!, q => Assert.Equal(Settling.LongestAsked, q.Asked.Length));
    }

    [Fact]
    public async Task The_list_counts_toward_what_one_collection_carries()
    {
        // Twenty questions of 160 characters are 3,200; the messages leave less room than that, so one of them waits.
        for (var i = 0; i < Settling.MostListed; i++)
        {
            _ = await AskAsync(Orders, Person, $"question {i.ToString(CultureInfo.InvariantCulture)} " + new string('x', 400));
        }

        for (var i = 0; i < 12; i++)
        {
            _ = await AskAsync(Billing, Orders, $"part {i.ToString(CultureInfo.InvariantCulture)} " + new string('y', 5_000));
        }

        var withList = await CollectAsync(Orders);
        var carried = withList.Sum(m => m.Envelope.Length + (m.Settleable?.Sum(q => q.Asked.Length) ?? 0));

        Assert.True(carried <= 64_000, $"the collection carries {carried} characters");
        Assert.NotNull(withList[0].Settleable);
        Assert.True(withList.Count < 12);
    }

    [Fact]
    public async Task The_person_is_never_shown_one()
    {
        _ = await AskAsync(Orders, Person, "Merge pull request 152");

        Assert.Null(Assert.Single(await CollectAsync(Person)).Settleable);
    }

    [Fact]
    public async Task A_result_that_hands_over_a_todo_is_told_what_else_waits_and_never_the_new_ones()
    {
        var earlier = await AskAsync(Orders, Person, "Merge pull request 152");
        _ = await AskAsync(Orders, Person, "Approve the move", Elsewhere);
        var asked = await AskAsync(Person, Orders, "fix the rounding");

        var said = await _broker.ResultAsync(
            asked, Orders, Requests.Model, Requests.Result(), Next(), Ct,
            todos: ["Merge pull request 153", "Approve the 4.2 deploy"]);

        Assert.Equal(2, said.Todos.Count);
        Assert.Equal([earlier], said.Waiting.Requests.Select(q => q.ExchangeId));
        Assert.Equal(0, said.Waiting.LeftOut);
    }

    [Fact]
    public async Task A_todo_already_open_is_named_once_and_with_nothing_new_there_is_no_list()
    {
        var earlier = await AskAsync(Orders, Person, "Merge pull request 152");
        _ = await AskAsync(Orders, Person, "Which schema?");
        var asked = await AskAsync(Person, Orders, "fix the rounding");

        var said = await _broker.ResultAsync(
            asked, Orders, Requests.Model, Requests.Result(), Next(), Ct, todos: ["Merge pull request 152"]);

        Assert.Equal(earlier, Assert.Single(said.Todos).ExchangeId);
        Assert.Empty(said.Waiting.Requests);
    }

    [Fact]
    public async Task A_result_that_hands_over_nothing_is_told_nothing()
    {
        _ = await AskAsync(Orders, Person, "Merge pull request 152");
        var asked = await AskAsync(Person, Orders, "fix the rounding");

        var said = await _broker.ResultAsync(asked, Orders, Requests.Model, Requests.Result(), Next(), Ct);

        Assert.Empty(said.Waiting.Requests);
    }

    [Fact]
    public async Task A_result_that_settles_one_and_opens_another_does_not_list_the_settled_one()
    {
        var settled = await AskAsync(Orders, Person, "Which schema?");
        var asked = await AskAsync(Person, Orders, "use the new schema");

        var said = await _broker.ResultAsync(
            asked, Orders, Requests.Model, Requests.Result(), Next(), Ct, settles: [settled], todos: ["Merge pull request 153"]);

        Assert.Equal([settled], said.Settled);
        Assert.Empty(said.Waiting.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_request_to_the_person_is_told_what_else_waits_by_name_or_by_role(bool byRole)
    {
        var earlier = await AskAsync(Orders, Person, "Merge pull request 152");

        var sent = byRole
            ? Assert.Single(await _broker.RequestRoleAsync(
                Orders, PersonSeat.Role, Requests.Model, Requests.Request("Which schema?"), Next(), Here, Ct))
            : await RequestAsync(Orders, Person, "Which schema?");

        Assert.True(sent.Succeeded);
        Assert.Equal([earlier], sent.Waiting.Requests.Select(q => q.ExchangeId));
    }

    [Fact]
    public async Task A_request_to_an_agent_or_from_the_person_is_told_nothing()
    {
        _ = await AskAsync(Orders, Person, "Merge pull request 152");

        Assert.Empty((await RequestAsync(Orders, Billing, "is the total gross or net?")).Waiting.Requests);
        Assert.Empty((await RequestAsync(Person, Orders, "fix the rounding")).Waiting.Requests);
    }

    private async Task<Inbox> CollectAndAcknowledgeAsync(AgentName agent)
    {
        var (inbox, hold) = await _broker.CollectInboxAsync(agent, new InboxHolds(), null, Ct);
        await _broker.AcknowledgeInboxAsync(hold, Next(), Ct);

        return inbox;
    }
}
