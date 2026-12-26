using Dapper;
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

    // Who is frozen as the broker honours it now, which the broker passes in; the row's own freeze is not consulted.
    private readonly HashSet<string> _frozen = new(StringComparer.Ordinal);

    // Every rule here holds for the list a collection carries as for the count: they are one rule (SPEC.md §10.1).
    private async Task<int> CountAsync(AgentName agent)
    {
        var count = await _exchanges.CountWorkToCarryOnAsync(agent, _frozen, Token);

        Assert.Equal(count, (await _exchanges.ListWorkToCarryOnAsync(agent, _frozen, 50, Token)).Count);

        return count;
    }

    [Fact]
    public async Task The_list_names_each_exchange_who_waits_and_whose_request_it_is_oldest_first()
    {
        var theirs = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");
        var own = await CollectedAsync(Billing, Inventory, "prices", "what does the price table say?");
        await AskedBackAndCollectedAsync(own);

        Assert.Equal(
            [new OwedExchange(theirs.Id, "rounding", Orders, false), new OwedExchange(own.Id, "prices", Inventory, true)],
            await _exchanges.ListWorkToCarryOnAsync(Billing, _frozen, 50, Token));
        Assert.Equal(theirs.Id, Assert.Single(await _exchanges.ListWorkToCarryOnAsync(Billing, _frozen, 1, Token)).Id);
    }

    private async Task<Exchange> CollectedAsync(AgentName from, AgentName to, string conversation, string text)
    {
        var (exchange, request) = await Work.OpenAsync(
            _connection, from, to, T0, Work.Request(text), conversation, cancellationToken: Token);

        Assert.True(await _messages.MarkDeliveredAsync(request.Id, T0, Token));

        return exchange;
    }

    /// <summary>The receiver asks back, and the requester collects the question.</summary>
    private async Task AskedBackAndCollectedAsync(Exchange exchange)
    {
        Assert.True(exchange.Clarify(exchange.Receiver, T0.AddMinutes(1)).Succeeded);
        Assert.True(await _exchanges.SaveAsync(exchange, cancellationToken: Token));

        var sent = await _messages.AppendAsync(
            exchange.Id, MessageType.Clarify, exchange.Receiver, exchange.Requester, Work.Model,
            """{"text":"which year?"}""", T0.AddMinutes(1), cancellationToken: Token);

        Assert.True(await _messages.MarkDeliveredAsync(sent.Message.Id, T0.AddMinutes(2), Token));
    }

    // The broker's own set of who is frozen, as it passes it in.
    private void Freeze(AgentName agent) => _frozen.Add(agent.Value);

    private Task FreezeOnTheRowOnlyAsync(AgentName agent) =>
        _connection.ExecuteAsync(
            "UPDATE agents SET held_utc = '2026-01-01T00:00:00.000Z', held_for = 'owed' WHERE name = @Name;", new { Name = agent.Value });

    [Fact]
    public async Task A_freeze_still_on_the_row_but_lapsed_excuses_nothing()
    {
        // A freeze that lapsed at a broker's start stays on the row until the start it owes is asked, which may be days;
        // the broker no longer honours it and no surface shows it, so it must not hide work either.
        _ = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");
        _ = await CollectedAsync(Billing, Inventory, "rounding", "what does the price table say?");

        await FreezeOnTheRowOnlyAsync(Inventory);

        Assert.Equal(1, await CountAsync(Billing));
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

        await AskedBackAndCollectedAsync(exchange);

        Assert.Equal(1, await CountAsync(Orders));
        Assert.Equal(0, await CountAsync(Billing));
    }

    [Fact]
    public async Task Waiting_on_its_own_request_still_counts_what_it_owes()
    {
        // No excuse for waiting (the owner's choice, 2026-12-01): which owed exchange a request is for is recorded nowhere,
        // and every rule that tried to tell waiting from stranded went quiet on real work. The agent says it is waiting.
        _ = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");
        _ = await CollectedAsync(Billing, Inventory, "rounding", "what does the price table say?");

        Assert.Equal(1, await CountAsync(Billing));
        Assert.Equal(1, await CountAsync(Inventory));
    }

    [Fact]
    public async Task Two_agents_asking_each_other_are_both_told()
    {
        _ = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");
        _ = await CollectedAsync(Billing, Orders, "rounding", "which invoice do you mean?");

        Assert.Equal(1, await CountAsync(Billing));
        Assert.Equal(1, await CountAsync(Orders));
    }

    [Fact]
    public async Task Every_exchange_owed_counts_however_many_requests_of_its_own_are_open()
    {
        _ = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");
        _ = await CollectedAsync(Inventory, Billing, "stock-levels", "how many are left?");
        _ = await CollectedAsync(Billing, Orders, "rounding", "which invoice do you mean?");
        _ = await CollectedAsync(Billing, Inventory, "stock-levels", "which warehouse?");

        Assert.Equal(2, await CountAsync(Billing));
    }

    [Fact]
    public async Task The_facilitator_s_question_is_not_work()
    {
        _ = await CollectedAsync(Facilitator, Billing, "owns-billing", "what are you responsible for?");

        Assert.Equal(0, await CountAsync(Billing));
    }

    [Fact]
    public async Task Waiting_on_a_frozen_agent_leaves_the_conversation_s_work_out()
    {
        // Nothing can answer a frozen agent's part until a person unfreezes it, and that person knows; holding the stop
        // would cost a turn and change nothing.
        _ = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");
        _ = await CollectedAsync(Billing, Inventory, "rounding", "what does the price table say?");

        Freeze(Inventory);

        Assert.Equal(0, await CountAsync(Billing));
    }

    [Fact]
    public async Task A_frozen_agent_in_another_conversation_excuses_nothing_here()
    {
        _ = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");
        _ = await CollectedAsync(Billing, Inventory, "stock-levels", "how many are left?");

        Freeze(Inventory);

        Assert.Equal(1, await CountAsync(Billing));
    }

    [Fact]
    public async Task A_frozen_agent_it_is_not_waiting_on_excuses_nothing()
    {
        // Orders is frozen, but billing asked nothing of orders; what orders asked of billing is still billing's to do.
        _ = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");

        Freeze(Orders);

        Assert.Equal(1, await CountAsync(Billing));
    }

    [Fact]
    public async Task Somebody_else_s_request_to_a_frozen_agent_excuses_nothing()
    {
        // Orders asked billing, and asked inventory too; inventory is frozen. Billing asked nothing of inventory, so its
        // own work is not waiting on the freeze.
        _ = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");
        _ = await CollectedAsync(Orders, Inventory, "rounding", "what does the price table say?");

        Freeze(Inventory);

        Assert.Equal(1, await CountAsync(Billing));
    }

    [Fact]
    public async Task A_frozen_agent_that_has_answered_excuses_nothing()
    {
        _ = await CollectedAsync(Orders, Billing, "rounding", "is the total gross or net?");
        var asked = await CollectedAsync(Billing, Inventory, "rounding", "what does the price table say?");

        _ = await Work.CloseAsync(_connection, asked, T0.AddMinutes(5), cancellationToken: Token);
        Freeze(Inventory);

        Assert.Equal(1, await CountAsync(Billing));
    }
}
