using System.Globalization;
using Grpc.Core;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Server.Tests;

/// <summary>Which conversations the broker says are being worked on, lists as such, and leaves when it archives (feature 080, SPEC.md §11.6).</summary>
[Integration]
public sealed class ConversationsBeingWorkedOnTests : IAsyncLifetime
{
    private const string Here = "m1";
    private const string Orders = "orders@m1";
    private const string Billing = "billing@m1";

    private static readonly string Person = PersonSeat.On(ProjectName.Create("test")).Value;

    // Today, to the second: the broker believes a node's time only within a day of its own clock.
    private static readonly DateTimeOffset T0 = new(
        DateTimeOffset.UtcNow.Ticks - (DateTimeOffset.UtcNow.Ticks % TimeSpan.TicksPerSecond), TimeSpan.Zero);

    private LoopbackBroker _broker = null!;
    private JoinedNodeClient _node = null!;
    private AttachedClient _orders = null!;
    private AttachedClient _person = null!;
    private Wire.Operators.OperatorsClient _operator = null!;
    private long _sequence;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _broker = await LoopbackBroker.StartAsync(Ct);
        _node = await JoinedNodeClient.JoinAsync(_broker, Here, ["orders", "billing"], Ct, reportsTurns: true);
        _orders = await AttachedClient.AttachAsync(_broker, Orders, cancellationToken: Ct, startedBy: _node);
        _person = await AttachedClient.AttachAsync(_broker, Person, cancellationToken: Ct, adapter: PersonSeat.Adapter);
        _operator = _broker.ConnectAsOperator();
    }

    public async ValueTask DisposeAsync()
    {
        await _person.DisposeAsync();
        await _orders.DisposeAsync();
        await _node.DisposeAsync();
        await _broker.DisposeAsync();
    }

    private static string Stamp(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private async Task<long> AskAsync(string conversation, string to = Orders, bool read = true)
    {
        var sent = Assert.Single(
            (await _person.Client.RequestAsync(Requests.Open(Person, to, "Update " + conversation, conversation), cancellationToken: Ct)).Outcomes);

        Assert.True(sent.Ok, sent.ToString());

        if (read)
        {
            _ = await _orders.Client.DrainInboxAsync(new Wire.DrainInboxRequest { Agent = Orders }, cancellationToken: Ct);
        }

        return sent.ExchangeId;
    }

    private async Task AnswerAsync(long exchange) =>
        Assert.True((await _orders.Client.ResultAsync(Requests.Result(Orders, exchange), cancellationToken: Ct)).Ok);

    /// <summary>Asks, reads and answers: a conversation with nothing open.</summary>
    private async Task<long> ClosedAsync(string conversation)
    {
        var exchange = await AskAsync(conversation);
        await AnswerAsync(exchange);

        return exchange;
    }

    private async Task TurnBeginsAsync(DateTimeOffset at, string agent = Orders) =>
        _ = await _node.Nodes.ReportTurnAsync(
            new Wire.TurnReport { Machine = Here, Agent = agent, Started = new Wire.TurnStarted { StartedUtc = Stamp(at) } }, cancellationToken: Ct);

    private async Task TurnEndsAsync(DateTimeOffset began) =>
        _ = await _node.Nodes.ReportTurnAsync(
            new Wire.TurnReport
            {
                Machine = Here,
                Agent = Orders,
                Ended = new Wire.TurnEnded { StartedUtc = Stamp(began), ElapsedMs = 90_000, Clean = true },
            },
            cancellationToken: Ct);

    private async Task RunsAsync(params string[] tasks) => await ReportedAsync(++_sequence, turnOver: false, tasks);

    private async Task ReportedAsync(long sequence, bool turnOver, params string[] tasks)
    {
        var background = new Wire.BackgroundWork { Tasks = tasks.Length, Sequence = sequence, TurnOver = turnOver };
        background.Running.AddRange(tasks.Select(id => new Wire.RunningTask { Id = id, Kind = Wire.TaskKind.Agent, Label = id }));

        _ = await _node.Nodes.ReportTurnAsync(
            new Wire.TurnReport { Machine = Here, Agent = Orders, Background = background }, cancellationToken: Ct);
    }

    private async Task LinksAsync(string task, string link) =>
        Assert.True((await _orders.Client.DescribeBackgroundTaskAsync(
            new Wire.DescribeBackgroundTaskRequest { Agent = Orders, TaskId = task, Name = "Update the shop", Link = link }, cancellationToken: Ct)).Kept);

    private async Task<Wire.ListConversationsReply> ListAsync(bool only = false, string elsewhere = "", string page = "", string participant = "")
    {
        var request = new Wire.ListConversationsRequest { OnlyWorkedOn = only, PageToken = page, Participant = participant };

        if (elsewhere.Length > 0)
        {
            request.WorkingElsewhere.Add(elsewhere);
        }

        return await _operator.ListConversationsAsync(request, cancellationToken: Ct);
    }

    private async Task<(string Working, bool Waits, bool Open)> StateAsync(string conversation)
    {
        var row = (await ListAsync()).Conversations.Single(c => c.ConversationId == conversation);

        return (string.Join(' ', row.Working), row.WaitsOnPerson, row.HasOpenExchange);
    }

    private async Task<Wire.ArchiveReply> ArchiveClosedAsync() =>
        await _operator.ArchiveAsync(new Wire.ArchiveRequest { AllClosed = true }, cancellationToken: Ct);

    [Fact]
    public async Task A_busy_agent_works_where_it_holds_an_open_request_and_nowhere_else()
    {
        await ClosedAsync("done");
        await AskAsync("prices");

        Assert.Equal((string.Empty, false, true), await StateAsync("prices"));

        await TurnBeginsAsync(T0);

        Assert.Equal((Orders, false, true), await StateAsync("prices"));
        Assert.Equal((string.Empty, false, false), await StateAsync("done"));

        // One it has not collected is none it can be at work on.
        await AskAsync("unread", read: false);
        Assert.Equal((string.Empty, false, true), await StateAsync("unread"));

        await TurnEndsAsync(T0);
        Assert.Equal((string.Empty, false, true), await StateAsync("prices"));
    }

    [Fact]
    public async Task The_person_is_waited_on_while_they_have_the_next_word_on_anything_open()
    {
        var exchange = await AskAsync("prices");
        await TurnBeginsAsync(T0);

        Assert.True((await _orders.Client.ClarifyAsync(
            new Wire.ClarifyRequest { From = Orders, ExchangeId = exchange, ResponderModel = "model-a", PayloadJson = """{"text":"Which shop?"}""" }, cancellationToken: Ct)).Ok);

        Assert.Equal((Orders, true, true), await StateAsync("prices"));

        await TurnEndsAsync(T0);
        Assert.Equal((string.Empty, true, true), await StateAsync("prices"));
    }

    [Fact]
    public async Task A_closed_conversation_is_worked_on_until_the_turn_that_reads_the_helpers_result_has_ended()
    {
        // The case the feature is for: the agent closed the Request and its helper went on.
        var exchange = await ClosedAsync("spring-prices");
        await ClosedAsync("done");
        await RunsAsync("a1");
        Assert.Equal(string.Empty, (await StateAsync("spring-prices")).Working);

        await LinksAsync("a1", $"exchange #{exchange}");
        Assert.Equal((Orders, false, false), await StateAsync("spring-prices"));

        await RunsAsync();
        Assert.Equal(Orders, (await StateAsync("spring-prices")).Working);

        await TurnBeginsAsync(T0);
        Assert.Equal(Orders, (await StateAsync("spring-prices")).Working);
        Assert.Equal(string.Empty, (await StateAsync("done")).Working);

        await TurnEndsAsync(T0);
        Assert.Equal((string.Empty, false, false), await StateAsync("spring-prices"));

        // The row says when, for the line on the Request.
        var row = (await _operator.DescribeRegistryAsync(new Wire.Empty(), cancellationToken: Ct)).Rows.Single(r => r.Name == Orders);
        var work = Assert.Single(row.LinkedWork);

        Assert.Equal(($"exchange #{exchange}", row.LastTurnEndedUtc), (work.Link, work.StoppedUtc));
        Assert.NotEmpty(work.BeganUtc);
    }

    [Fact]
    public async Task A_report_repeated_or_late_changes_nothing()
    {
        var exchange = await ClosedAsync("spring-prices");
        await ReportedAsync(5, turnOver: false, "a1");
        await LinksAsync("a1", $"exchange #{exchange}");
        await ReportedAsync(7, turnOver: false);

        // An older list, with the helper in it, and the idle word of a turn before the helper ended.
        await ReportedAsync(6, turnOver: false, "a1");
        await ReportedAsync(4, turnOver: true);
        Assert.Equal(Orders, (await StateAsync("spring-prices")).Working);

        await ReportedAsync(8, turnOver: true);
        Assert.Equal(string.Empty, (await StateAsync("spring-prices")).Working);
    }

    [Theory]
    [InlineData("conversation:spring-prices", true)]
    [InlineData("conversation:other-place", false)]
    [InlineData("exchange #4000", false)]
    public async Task A_link_counts_where_it_names_something_of_this_project(string link, bool counts)
    {
        await ClosedAsync("spring-prices");
        await RunsAsync("a1");
        await LinksAsync("a1", link);

        Assert.Equal(counts ? Orders : string.Empty, (await StateAsync("spring-prices")).Working);
    }

    [Fact]
    public async Task A_new_process_and_a_purge_carry_nothing_on()
    {
        var exchange = await ClosedAsync("spring-prices");
        await RunsAsync("a1");
        await LinksAsync("a1", $"exchange #{exchange}");
        await RunsAsync();

        await using var again = await AttachedClient.AttachAsync(_broker, Orders, cancellationToken: Ct, startedBy: _node);
        Assert.Equal(string.Empty, (await StateAsync("spring-prices")).Working);
    }

    [Fact]
    public async Task Only_those_being_worked_on_are_found_on_every_page_and_counted_so()
    {
        // FR-007: the one worked on is the oldest, so it is on the last page of the whole list.
        await AskAsync("oldest");
        await AskAsync("filed");
        await _operator.ArchiveAsync(new Wire.ArchiveRequest { ConversationIds = { "filed" } }, cancellationToken: Ct);

        for (var i = 0; i < 55; i++)
        {
            await AskAsync($"later-{i}", read: false);
        }

        await TurnBeginsAsync(T0);

        var all = await ListAsync();
        Assert.NotEmpty(all.NextPageToken);
        Assert.DoesNotContain(all.Conversations, c => c.ConversationId == "oldest");

        var only = await ListAsync(only: true);
        Assert.Equal(["oldest"], only.Conversations.Select(c => c.ConversationId));
        Assert.Empty(only.NextPageToken);
        Assert.Equal((1, 1), (only.ArchivedOmitted, only.OpenOmitted));
        Assert.Empty((await ListAsync(only: true, participant: Billing)).Conversations);

        await TurnEndsAsync(T0);
        Assert.Empty((await ListAsync(only: true)).Conversations);
    }

    [Fact]
    public async Task Archiving_every_closed_one_leaves_those_being_worked_on_and_says_who()
    {
        var exchange = await ClosedAsync("spring-prices");
        await ClosedAsync("done");
        await ClosedAsync("done-too");
        await AskAsync("open");
        await RunsAsync("a1");
        await LinksAsync("a1", $"exchange #{exchange}");

        var reply = await ArchiveClosedAsync();

        Assert.Equal(2, reply.Archived);
        var left = Assert.Single(reply.Left);
        Assert.Equal(("spring-prices", Orders, false), (left.ConversationId, Assert.Single(left.Agents), left.Unknown));
        Assert.Equal(["open", "spring-prices"], (await ListAsync()).Conversations.Select(c => c.ConversationId).Order(StringComparer.Ordinal));

        await RunsAsync();
        await ReportedAsync(++_sequence, turnOver: true);

        Assert.Equal(1, (await ArchiveClosedAsync()).Archived);
    }

    [Fact]
    public async Task A_named_one_is_left_only_while_an_agent_is_at_work_on_it()
    {
        await AskAsync("prices");
        await TurnBeginsAsync(T0);

        var request = new Wire.ArchiveRequest { ConversationIds = { "prices", "not-there" } };
        var left = await _operator.ArchiveAsync(request, cancellationToken: Ct);

        Assert.Equal((0, 1, "prices"), (left.Archived, left.Unchanged, Assert.Single(left.Left).ConversationId));

        // Open and waiting on nobody at work is the person's to file, as ever.
        await TurnEndsAsync(T0);

        // Unless another project's broker says it is in a turn, which this one cannot know.
        request.WorkingElsewhere.Add(Orders);
        Assert.Equal(Orders, Assert.Single((await ListAsync(elsewhere: Orders)).Conversations.Single(c => c.ConversationId == "prices").Working));
        Assert.Single((await _operator.ArchiveAsync(request, cancellationToken: Ct)).Left);

        request.WorkingElsewhere.Clear();
        Assert.Equal(1, (await _operator.ArchiveAsync(request, cancellationToken: Ct)).Archived);
    }

    [Fact]
    public async Task Where_nobody_can_say_if_an_agent_works_every_closed_one_it_is_in_is_left()
    {
        // Attached from outside Parley, so no node reports its turns.
        await using var billing = await AttachedClient.AttachAsync(_broker, Billing, cancellationToken: Ct);

        var exchange = await AskAsync("invoices", to: Billing, read: false);
        _ = await billing.Client.DrainInboxAsync(new Wire.DrainInboxRequest { Agent = Billing }, cancellationToken: Ct);
        Assert.True((await billing.Client.ResultAsync(Requests.Result(Billing, exchange), cancellationToken: Ct)).Ok);
        await ClosedAsync("done");

        var reply = await ArchiveClosedAsync();
        var left = Assert.Single(reply.Left);

        Assert.Equal((1, "invoices", Billing, true), (reply.Archived, left.ConversationId, Assert.Single(left.Agents), left.Unknown));

        // Named, the person has looked at it.
        Assert.Equal(1, (await _operator.ArchiveAsync(new Wire.ArchiveRequest { ConversationIds = { "invoices" } }, cancellationToken: Ct)).Archived);
    }

    [Fact]
    public async Task What_is_archived_between_agents_only_is_counted()
    {
        await using var billing = await AttachedClient.AttachAsync(_broker, Billing, cancellationToken: Ct, startedBy: _node);

        var sent = Assert.Single((await billing.Client.RequestAsync(Requests.Open(Billing, Orders, "Who owns totals?", "theirs"), cancellationToken: Ct)).Outcomes);
        _ = await _orders.Client.DrainInboxAsync(new Wire.DrainInboxRequest { Agent = Orders }, cancellationToken: Ct);
        await AnswerAsync(sent.ExchangeId);
        await ClosedAsync("mine");

        var reply = await ArchiveClosedAsync();

        Assert.Equal((2, 1), (reply.Archived, reply.AgentOnly));
    }

    [Fact]
    public async Task An_act_that_names_none_or_too_many_or_both_ways_is_refused()
    {
        Wire.ArchiveRequest[] refused =
        [
            new(),
            new() { AllClosed = true, ConversationIds = { "prices" } },
            new() { ConversationIds = { Enumerable.Range(0, ArchiveChoice.MostNamed + 1).Select(i => $"c{i}") } },
        ];

        foreach (var request in refused)
        {
            Assert.Equal(
                StatusCode.InvalidArgument,
                (await Assert.ThrowsAsync<RpcException>(async () => await _operator.ArchiveAsync(request, cancellationToken: Ct))).StatusCode);
        }
    }
}
