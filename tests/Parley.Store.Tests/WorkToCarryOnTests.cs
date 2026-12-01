using Microsoft.Data.Sqlite;
using Parley.Core;
using Xunit;

namespace Parley.Store.Tests;

/// <summary>
/// Which exchanges a session about to stop is told it could still carry on (SPEC.md §10.1, the waiting call).
/// </summary>
/// <remarks>
/// Each rule is a fixture of its own, because each is a way the count could pull an agent back on every stop for work it
/// cannot do, or let one stop with work it could.
/// </remarks>
[Integration]
public sealed class WorkToCarryOnTests : IDisposable
{
    private static readonly AgentName Orders = AgentName.Create("orders@test");
    private static readonly AgentName Billing = AgentName.Create("billing@test");
    private static readonly AgentName Inventory = AgentName.Create("inventory@test");
    private static readonly AgentName Facilitator = AgentName.Create("parley-facilitator@test");
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly ExchangeRepository _exchanges;
    private readonly MessageRepository _messages;

    public WorkToCarryOnTests()
    {
        _connection = ParleyDatabase.OpenInMemory();
        Work.Register(_connection, Orders, Billing, Inventory);

        new AgentRepository(_connection).UpsertAsync(
            new AgentRecord(Facilitator, Facilitation.Adapter, AgentTier.Pull, null, null, null, false, AgentStatus.Active),
            TestContext.Current.CancellationToken).GetAwaiter().GetResult();

        _exchanges = new ExchangeRepository(_connection);
        _messages = new MessageRepository(_connection);
    }

    /// <inheritdoc />
    public void Dispose() => _connection.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Task<int> CountAsync(AgentName agent) => _exchanges.CountWorkToCarryOnAsync(agent, Token);

    private async Task<Exchange> CollectedAsync(AgentName from, AgentName to, string conversation, string text)
    {
        var (exchange, request) = await Work.OpenAsync(
            _connection, from, to, T0, Work.Request(text), conversation, cancellationToken: Token);

        Assert.True(await _messages.MarkDeliveredAsync(request.Id, T0, Token));

        return exchange;
    }

    private async Task AskBackAsync(Exchange exchange, bool collected)
    {
        Assert.True(exchange.Clarify(exchange.Receiver, T0.AddMinutes(1)).Succeeded);
        Assert.True(await _exchanges.SaveAsync(exchange, cancellationToken: Token));

        var sent = await _messages.AppendAsync(
            exchange.Id, MessageType.Clarify, exchange.Receiver, exchange.Requester, Work.Model,
            """{"text":"which year?"}""", T0.AddMinutes(1), cancellationToken: Token);

        if (collected)
        {
            Assert.True(await _messages.MarkDeliveredAsync(sent.Message.Id, T0.AddMinutes(2), Token));
        }
    }

    [Fact]
    public async Task A_request_collected_and_unanswered_is_work_to_carry_on()
    {
        _ = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");

        Assert.Equal(1, await CountAsync(Billing));
        Assert.Equal(0, await CountAsync(Orders));
    }

    [Fact]
    public async Task A_request_not_yet_collected_is_mail_and_not_counted_here()
    {
        _ = await Work.OpenAsync(_connection, Orders, Billing, T0, Work.Request(), "rounding", cancellationToken: Token);

        Assert.Equal(0, await CountAsync(Billing));
    }

    [Fact]
    public async Task A_closed_exchange_owes_nothing()
    {
        var exchange = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");

        _ = await Work.CloseAsync(_connection, exchange, T0.AddMinutes(5), cancellationToken: Token);

        Assert.Equal(0, await CountAsync(Billing));
    }

    [Fact]
    public async Task A_question_asked_back_on_a_request_it_sent_is_the_requester_s_to_answer()
    {
        var exchange = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");

        await AskBackAsync(exchange, collected: true);

        Assert.Equal(1, await CountAsync(Orders));
        Assert.Equal(0, await CountAsync(Billing));
    }

    [Fact]
    public async Task Waiting_on_its_own_request_in_the_same_conversation_is_not_counted()
    {
        // Billing received a request and asked inventory for what it needs: waiting for that answer is correct.
        _ = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");
        _ = await CollectedAsync(Billing, Inventory, "rounding", "what does the price table say?");

        Assert.Equal(0, await CountAsync(Billing));
        Assert.Equal(1, await CountAsync(Inventory));
    }

    [Fact]
    public async Task One_request_of_its_own_excuses_one_owed_exchange_and_not_every_one_in_the_conversation()
    {
        // Two peers ask billing in one conversation; billing asks inventory something for one of them. The other is still
        // work billing could carry on, and stopping without it would strand it.
        _ = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");
        _ = await CollectedAsync(Inventory, Billing, "rounding", "which rounding rule applies?");
        _ = await CollectedAsync(Billing, Orders, "rounding", "which invoice do you mean?");

        Assert.Equal(1, await CountAsync(Billing));
    }

    [Fact]
    public async Task Two_agents_asking_each_other_leave_the_one_who_asked_first_told()
    {
        // Orders asks billing to do something; billing asks orders what it needs for it. Billing is rightly waiting;
        // orders can answer, and must be told, or both stop for good with nothing to wake either.
        _ = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");
        _ = await CollectedAsync(Billing, Orders, "rounding", "which invoice do you mean?");

        Assert.Equal(0, await CountAsync(Billing));
        Assert.Equal(1, await CountAsync(Orders));
    }

    [Fact]
    public async Task Three_agents_asking_round_a_cycle_leave_the_first_asker_told()
    {
        _ = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");
        _ = await CollectedAsync(Billing, Inventory, "rounding", "what does the price table say?");
        _ = await CollectedAsync(Inventory, Orders, "rounding", "which invoice is this for?");

        Assert.Equal(0, await CountAsync(Billing));
        Assert.Equal(0, await CountAsync(Inventory));
        Assert.Equal(1, await CountAsync(Orders));
    }

    [Fact]
    public async Task A_request_asked_before_the_work_arrived_excuses_none_of_it()
    {
        // Billing asked inventory something, then orders asked billing: the earlier question cannot be for the later work.
        _ = await CollectedAsync(Billing, Inventory, "rounding", "what does the price table say?");
        _ = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");

        Assert.Equal(1, await CountAsync(Billing));
    }

    [Fact]
    public async Task A_question_asked_back_after_a_later_request_is_not_excused_by_it()
    {
        // Orders asks billing, then inventory; billing then asks back. The question is work given after the request to
        // inventory, so that request cannot be for it, and orders must be told while billing waits on its answer.
        var first = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");
        _ = await CollectedAsync(Orders, Inventory, "rounding", "what does the price table say?");

        await AskBackAsync(first, collected: true);

        Assert.Equal(1, await CountAsync(Orders));
    }

    [Fact]
    public async Task A_question_asked_back_on_one_member_of_a_role_request_is_not_excused_by_the_others()
    {
        Exchange? asked = null;

        foreach (var member in new[] { Billing, Inventory })
        {
            var opened = await _exchanges.TryOpenAsync(
                Orders, member, T0, MessageIdentity.ComputeRequest(Orders, member, Work.Request("which year?")),
                "rounding", requestGroup: "g1", cancellationToken: Token);

            Assert.True(opened.Succeeded, $"the fixture's role request to {member} was refused");

            var sent = await _messages.AppendAsync(
                opened.Exchange!.Id, MessageType.Request, Orders, member, Work.Model, Work.Request("which year?"), T0,
                cancellationToken: Token);

            Assert.True(await _messages.MarkDeliveredAsync(sent.Message.Id, T0, Token));
            asked ??= opened.Exchange;
        }

        await AskBackAsync(asked!, collected: true);

        Assert.Equal(1, await CountAsync(Orders));
    }

    [Fact]
    public async Task A_request_to_a_role_is_one_request_however_many_it_reached()
    {
        // A Request to a role opens an exchange per member under one request_group (SPEC.md §5.5): it is still one request,
        // so it excuses one owed exchange, not one per member.
        _ = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");
        _ = await CollectedAsync(Inventory, Billing, "rounding", "which rounding rule applies?");

        foreach (var member in new[] { Orders, Inventory })
        {
            var opened = await _exchanges.TryOpenAsync(
                Billing, member, T0, MessageIdentity.ComputeRequest(Billing, member, Work.Request("which year?")),
                "rounding", requestGroup: "g1", cancellationToken: Token);

            Assert.True(opened.Succeeded, $"the fixture's role request to {member} was refused");

            var sent = await _messages.AppendAsync(
                opened.Exchange!.Id, MessageType.Request, Billing, member, Work.Model, Work.Request("which year?"), T0,
                cancellationToken: Token);

            Assert.True(await _messages.MarkDeliveredAsync(sent.Message.Id, T0, Token));
        }

        Assert.Equal(1, await CountAsync(Billing));
    }

    [Fact]
    public async Task More_requests_of_its_own_than_owed_in_one_conversation_take_nothing_from_another()
    {
        // In "rounding" billing owes one and has asked twice: nothing to tell there, and the spare excuse must not reach
        // "stock-levels", where it owes one and has asked nothing.
        _ = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");
        _ = await CollectedAsync(Billing, Orders, "rounding", "which invoice do you mean?");
        _ = await CollectedAsync(Billing, Inventory, "rounding", "what does the price table say?");
        _ = await CollectedAsync(Inventory, Billing, "stock-levels", "how many are left?");

        Assert.Equal(1, await CountAsync(Billing));
    }

    [Fact]
    public async Task Its_own_request_in_another_conversation_does_not_excuse_this_one()
    {
        _ = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");
        _ = await CollectedAsync(Billing, Inventory, "stock-levels", "how many are left?");

        Assert.Equal(1, await CountAsync(Billing));
    }

    [Fact]
    public async Task An_answer_back_to_its_own_request_makes_the_work_its_own_again()
    {
        _ = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");
        var asked = await CollectedAsync(Billing, Inventory, "rounding", "what does the price table say?");

        _ = await Work.CloseAsync(_connection, asked, T0.AddMinutes(5), cancellationToken: Token);

        Assert.Equal(1, await CountAsync(Billing));
    }

    [Fact]
    public async Task The_facilitator_s_question_is_not_work()
    {
        _ = await CollectedAsync(Facilitator, Billing, "owns-billing", "what are you responsible for?");

        Assert.Equal(0, await CountAsync(Billing));
    }
}
