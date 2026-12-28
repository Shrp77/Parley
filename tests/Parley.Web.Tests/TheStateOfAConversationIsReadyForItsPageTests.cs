using System.Globalization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Parley.Client.Views;
using Parley.Web.Pages.Conversations;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>What a conversation's page reads of its state, for the top bar, each Request and the end of it (feature 080).</summary>
[Integration]
public sealed class TheStateOfAConversationIsReadyForItsPageTests
{
    private const string Orders = "orders@test";
    private const string Person = "human-user@" + TranscriptConsole.Project;

    private static readonly DateTimeOffset Began = DateTimeOffset.UtcNow.AddMinutes(-20);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Stamp(DateTimeOffset at) => at.ToString("O", CultureInfo.InvariantCulture);

    /// <summary>A console with one Request to orders, read and not answered unless it is closed.</summary>
    private static TranscriptConsole Asked(bool closed, Wire.RegistryRow row)
    {
        var console = new TranscriptConsole();

        console.Broker.Request(1, Person, Orders, "Update the prices");
        console.Broker.Messages[^1].DeliveredUtc = "2026-09-16T10:01:00Z";
        console.Broker.Registry.Add(row);

        if (closed)
        {
            console.Broker.Exchanges[^1].State = Wire.ExchangeState.Closed;
        }

        return console;
    }

    private static Wire.RegistryRow Row(bool turn = false, bool reported = true, params Wire.LinkedWork[] work)
    {
        var row = new Wire.RegistryRow
        {
            Name = Orders,
            Adapter = "claude-code",
            Status = Wire.AgentStatus.Active,
            Presence = Wire.AgentPresence.Running,
            TurnsReported = reported,
            TurnRunningSinceUtc = turn ? Stamp(Began) : string.Empty,
            LastTurnEndedUtc = reported ? Stamp(Began.AddMinutes(-1)) : string.Empty,
        };

        row.LinkedWork.AddRange(work);

        return row;
    }

    private static Wire.LinkedWork Work(string link, bool stopped) =>
        new() { Link = link, BeganUtc = Stamp(Began), StoppedUtc = stopped ? Stamp(Began.AddMinutes(5)) : string.Empty };

    private static async Task<DetailModel> ReadAsync(TranscriptConsole console)
    {
        var kept = new Keeps();

        await using var host = console.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.Configure<MvcOptions>(options => options.Filters.Add(kept))));
        using var client = host.CreateClient();
        using var response = await client.GetAsync(
            new Uri("/Conversations/Detail?project=" + TranscriptConsole.Project + "&id=shared", UriKind.Relative), Ct);

        _ = response.EnsureSuccessStatusCode();

        return Assert.IsType<DetailModel>(kept.Model);
    }

    private static IEnumerable<string> Tags(DetailModel page) => page.Tags.Select(tag => tag.Words);

    [Fact]
    public async Task An_open_request_somebody_works_on()
    {
        using var console = Asked(closed: false, Row(turn: true));
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = Orders, WaitedOn = Person, ExchangeId = 1 });

        var page = await ReadAsync(console);

        Assert.Equal(["Working: orders", "Waiting on you"], Tags(page));
        Assert.True(page.HasStrips);
        Assert.Null(page.Finished);
        Assert.Empty(page.Stopped);
    }

    [Fact]
    public async Task A_closed_request_whose_helper_has_a_result_still_to_be_read()
    {
        using var console = Asked(closed: true, Row(work: Work("exchange #1", stopped: false)));

        var page = await ReadAsync(console);

        Assert.Equal(["Working: orders"], Tags(page));
        Assert.True(page.HasStrips);
        Assert.Null(page.Finished);
    }

    [Fact]
    public async Task Work_for_the_conversation_alone_has_no_request_to_be_said_on()
    {
        using var console = Asked(closed: true, Row(work: Work("conversation:shared", stopped: false)));

        var page = await ReadAsync(console);

        Assert.Equal(["Working: orders"], Tags(page));
        Assert.False(page.HasStrips);
    }

    [Fact]
    public async Task An_agent_that_stopped_and_sent_nothing_and_the_conversation_is_finished()
    {
        using var console = Asked(closed: true, Row(work: Work("exchange #1", stopped: true)));

        var page = await ReadAsync(console);
        var said = Assert.Single(page.StoppedOn(page.Messages));

        Assert.StartsWith("orders stopped working ", said, StringComparison.Ordinal);
        Assert.EndsWith("and sent nothing after that. Nothing is open here now.", said, StringComparison.Ordinal);
        Assert.Empty(page.Tags);
        Assert.Equal(StoppedWork.Finished, page.Finished);
    }

    [Fact]
    public async Task Nothing_is_finished_while_nobody_can_say_what_an_agent_does()
    {
        using var unknown = Asked(closed: true, Row(reported: false));

        Assert.Null((await ReadAsync(unknown)).Finished);

        using var open = Asked(closed: false, Row());

        Assert.Equal(["Open"], Tags(await ReadAsync(open)));
    }

    /// <summary>Keeps the model a page was drawn from.</summary>
    private sealed class Keeps : IPageFilter
    {
        /// <summary>The last one.</summary>
        public object? Model { get; private set; }

        public void OnPageHandlerSelected(PageHandlerSelectedContext context)
        {
        }

        public void OnPageHandlerExecuting(PageHandlerExecutingContext context)
        {
        }

        public void OnPageHandlerExecuted(PageHandlerExecutedContext context) => Model = context.HandlerInstance;
    }
}
