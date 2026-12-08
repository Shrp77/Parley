using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Parley.Web.Notifications;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>Sending a Result from the Inbox: it goes, it is said to have gone, and the question leaves the list.</summary>
/// <remarks>
/// <para>
/// <b>The owner, 2026-11-06:</b> answered an item with "Send result and close" and asked why it stayed and what the
/// unlabelled "Done" meant. No test had ever sent a Result from this page, and the page read a send's success off its first
/// word: a Result that went says "Sent, and the exchange is closed.", which a match on "Sent." took as refused. The bell
/// said it failed, and the form kept the words as for a refusal.
/// </para>
/// </remarks>
[Integration]
public sealed partial class SendingAResultFromTheInboxTests
{
    private const string Orders = "orders@test";
    private const string Person = "human-user@" + RoadmapConsole.Project;
    private const long Exchange = 41;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("""name="__RequestVerificationToken"[^>]*value="([^"]+)""")]
    private static partial Regex Token();

    private static RoadmapConsole Asked()
    {
        var console = new RoadmapConsole();

        console.Broker.Seats = true;
        console.Broker.Registry.Add(new Wire.RegistryRow
        {
            Name = Person,
            Adapter = "parley-console",
            Tier = Wire.AgentTier.Full,
            Status = Wire.AgentStatus.Active,
        });
        console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = "shared", HasOpenExchange = true });
        console.Broker.ExportMessages.Add(new Wire.Message
        {
            Id = 410,
            ExchangeId = Exchange,
            Type = Wire.MessageType.Request,
            From = Orders,
            To = Person,
            ResponderModel = "test",
            PayloadJson = "{\"ask\":" + JsonSerializer.Serialize("Turn on the nightly export.") + "}",
            ConversationId = "shared",
            CreatedUtc = "2026-11-06T10:00:00Z",
        });
        console.Broker.ExportExchanges.Add(new Wire.ExchangeSnapshot
        {
            ExchangeId = Exchange,
            State = Wire.ExchangeState.Open,
            OpenedUtc = "2026-11-06T10:00:00Z",
        });
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = Orders, WaitedOn = Person, ExchangeId = Exchange });

        return console;
    }

    [Fact]
    public async Task A_result_that_went_is_said_to_have_gone_and_its_question_leaves_the_list()
    {
        using var console = Asked();
        using var client = console.CreateClient();

        var before = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

        Assert.Contains("Turn on the nightly export.", before, StringComparison.Ordinal);

        using var form = new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", Token().Match(before).Groups[1].Value),
            new("For", RoadmapConsole.Project),
            new("Exchange", Exchange.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("Ids", "request"),
            new("Texts", "Switched it on; it runs at two."),
            new("Verdicts", "done"),
        ]);

        using var response = await client.PostAsync(new Uri("/Inbox?handler=Result", UriKind.Relative), form, Ct);
        var after = await response.Content.ReadAsStringAsync(Ct);

        Assert.Single(console.Broker.Resulted, sent => sent.ExchangeId == Exchange);
        Assert.Contains("Sent, and the exchange is closed.", after, StringComparison.Ordinal);
        Assert.DoesNotContain("Turn on the nightly export.", after, StringComparison.Ordinal);
        Assert.DoesNotContain("Switched it on; it runs at two.", after, StringComparison.Ordinal);

        var told = console.Services.GetRequiredService<NotificationLog>().All();

        Assert.Contains(told, one => one.Text.StartsWith("Sent, and", StringComparison.Ordinal) && one.Good);
    }

    [Fact]
    public async Task A_result_sent_after_the_seats_went_idle_goes_on_the_first_press()
    {
        // The owner, 2026-11-09: a response sent from the Inbox brought the same request back, and only a second send
        // went. The book had let the seat go after twenty idle minutes; the post found no seat and reloaded the page,
        // whose render took the seat back for the second press.
        using var console = Asked();
        using var client = console.CreateClient();

        var before = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);
        var book = console.Services.GetRequiredService<Parley.Client.Seating.SeatBook>();

        Assert.True(book.Sweep(DateTimeOffset.UtcNow + Parley.Client.Seating.SeatBook.IdleAfter + TimeSpan.FromMinutes(1)) > 0);

        using var form = new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", Token().Match(before).Groups[1].Value),
            new("For", RoadmapConsole.Project),
            new("Exchange", Exchange.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("Ids", "request"),
            new("Texts", "Switched it on; it runs at two."),
            new("Verdicts", "done"),
        ]);

        using var response = await client.PostAsync(new Uri("/Inbox?handler=Result", UriKind.Relative), form, Ct);

        Assert.Single(console.Broker.Resulted, sent => sent.ExchangeId == Exchange);
        Assert.Contains("Sent, and the exchange is closed.", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_result_with_no_seat_to_be_had_keeps_its_words_and_says_nothing_was_sent()
    {
        using var console = Asked();
        using var client = console.CreateClient();

        var before = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

        console.Services.GetRequiredService<Parley.Client.Seating.SeatBook>()
            .Sweep(DateTimeOffset.UtcNow + Parley.Client.Seating.SeatBook.IdleAfter + TimeSpan.FromMinutes(1));
        console.Broker.FailsOn = "/Attach";

        using var form = new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", Token().Match(before).Groups[1].Value),
            new("For", RoadmapConsole.Project),
            new("Exchange", Exchange.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("Ids", "request"),
            new("Texts", "Switched it on; it runs at two."),
            new("Verdicts", "done"),
        ]);

        using var response = await client.PostAsync(new Uri("/Inbox?handler=Result", UriKind.Relative), form, Ct);
        var after = await response.Content.ReadAsStringAsync(Ct);

        Assert.Empty(console.Broker.Resulted);
        Assert.Contains("Nothing was sent.", after, StringComparison.Ordinal);
        Assert.Contains("Switched it on; it runs at two.", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_result_replied_from_the_conversation_reaches_the_bell_as_sent()
    {
        // The conversation's reply had the Inbox's flaw: it told the bell through a match on "Sent.", and a Result that
        // went says "Sent, and the exchange is closed.", so the bell listed a send that went as refused.
        using var console = Asked();
        using var client = console.CreateClient();

        var page = $"/Conversations/Detail?project={RoadmapConsole.Project}&id=shared";
        var before = await client.GetStringAsync(new Uri(page, UriKind.Relative), Ct);

        using var form = new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", Token().Match(before).Groups[1].Value),
            new("Says", "Switched it on; it runs at two."),
            new("ReplyTo", Exchange.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("Outcome", "done"),
        ]);

        using var response = await client.PostAsync(new Uri(page, UriKind.Relative), form, Ct);
        _ = await response.Content.ReadAsStringAsync(Ct);

        Assert.Single(console.Broker.Resulted, sent => sent.ExchangeId == Exchange);

        var told = Assert.Single(
            console.Services.GetRequiredService<NotificationLog>().All(),
            one => string.Equals(one.Source, "Reply", StringComparison.Ordinal));

        Assert.StartsWith("Sent, and", told.Text, StringComparison.Ordinal);
        Assert.True(told.Good, "a Result that went was listed in the bell as refused");
    }

    [Fact]
    public async Task The_outcome_is_labelled_on_screen_without_script()
    {
        // Without script Answer and close sends the outcome a plain select beside it says, labelled for what it is.
        using var console = Asked();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

        Assert.Matches(
            $"""<label class="ob-outcome-label" for="v-{Exchange}">Ended as</label>\s*<select class="ob-outcome" name="Verdicts" id="v-{Exchange}">""",
            page);
    }

    [Fact]
    public async Task An_agents_request_asked_back_and_forth_can_still_be_answered_and_closed()
    {
        // Owner, exchange #178: after a reply each way, an agent's Request offered only Reply, because the row read the
        // agent's latest message, a Clarify, rather than who opened the exchange. The summary the Inbox reads holds only
        // each sender's newest message, so the opening Request is not in it: the broker's record of the requester decides.
        using var console = AskedBackAndForth(opener: Orders);
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

        Assert.Contains("Thanks: is the export on now?", page, StringComparison.Ordinal);
        Assert.Contains($"id=\"v-{Exchange}\"", page, StringComparison.Ordinal);
        Assert.Contains("Answer and close", page, StringComparison.Ordinal);
        Assert.Contains("Ask back", page, StringComparison.Ordinal);
        Assert.Contains(Parley.Web.Pages.InboxModel.OwesAResult, page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_persons_own_request_asked_back_and_forth_offers_only_a_reply()
    {
        // The other side of the same rule: on the person's own Request only the agent sends the Result, however the turns went.
        using var console = AskedBackAndForth(opener: Person);
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

        Assert.Contains("Thanks: is the export on now?", page, StringComparison.Ordinal);
        Assert.DoesNotContain($"id=\"v-{Exchange}\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Answer and close", page, StringComparison.Ordinal);
        Assert.Contains("<strong>Reply</strong> sends your words", page, StringComparison.Ordinal);
    }

    /// <summary>An exchange each side has asked back on once, as the Inbox's summary holds it: each sender's newest message.</summary>
    /// <param name="opener">Who opened it with the Request, as the broker recorded it.</param>
    /// <returns>The console.</returns>
    private static RoadmapConsole AskedBackAndForth(string opener)
    {
        var console = new RoadmapConsole();

        console.Broker.Seats = true;
        console.Broker.Registry.Add(new Wire.RegistryRow
        {
            Name = Person,
            Adapter = "parley-console",
            Tier = Wire.AgentTier.Full,
            Status = Wire.AgentStatus.Active,
        });
        console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = "shared", HasOpenExchange = true });

        foreach (var (id, from, to, text) in new[] { (411L, Person, Orders, "Turned on."), (412L, Orders, Person, "Thanks: is the export on now?") })
        {
            console.Broker.ExportMessages.Add(new Wire.Message
            {
                Id = id,
                ExchangeId = Exchange,
                Type = Wire.MessageType.Clarify,
                From = from,
                To = to,
                ResponderModel = "test",
                PayloadJson = "{\"text\":" + JsonSerializer.Serialize(text) + "}",
                ConversationId = "shared",
                CreatedUtc = $"2026-11-06T10:{id - 400:00}:00Z",
            });
        }

        console.Broker.ExportExchanges.Add(new Wire.ExchangeSnapshot
        {
            ExchangeId = Exchange,
            State = Wire.ExchangeState.Open,
            OpenedUtc = "2026-11-06T10:00:00Z",
            Requester = opener,
        });
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = Orders, WaitedOn = Person, ExchangeId = Exchange });

        return console;
    }
}
