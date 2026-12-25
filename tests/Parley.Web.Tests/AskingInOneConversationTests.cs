using System.Text.Json;
using System.Text.RegularExpressions;
using Parley.Client.Seating;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>
/// <i>Ask which are still open</i> on a conversation's page (feature 075, exchange #394): only the agents with something
/// waiting on the person there, about those things alone, to-dos included; and what the list then says.
/// </summary>
[Integration]
public sealed partial class AskingInOneConversationTests
{
    private const string Orders = "orders@test";
    private const string Billing = "billing@test";
    private const string Person = "human-user@" + RoadmapConsole.Project;

    private static readonly Uri PageUri = new($"/Conversations/Detail?project={RoadmapConsole.Project}&id=shared", UriKind.Relative);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("""name="__RequestVerificationToken"[^>]*value="([^"]+)""")]
    private static partial Regex Token();

    [GeneratedRegex("""<section class="waiting-on-you"[\s\S]*?</section>""")]
    private static partial Regex List();

    /// <summary>A question and a to-do from orders and a to-do from billing in "shared", and a question from orders in "other".</summary>
    private static RoadmapConsole Waiting()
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

        foreach (var name in new[] { "shared", "other" })
        {
            console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = name, HasOpenExchange = true });
        }

        Asks(console, 1, Orders, "shared", "Which invoice schema?");
        Asks(console, 2, Orders, "shared", "Merge the spring price change.", ResultTodos.GroupFor(90), "Merge https://example.com/shop/pull/155", "Turn on the spring prices");
        Asks(console, 3, Orders, "other", "Which currency?");
        Asks(console, 4, Billing, "shared", "Merge the invoice layout.", ResultTodos.GroupFor(91));

        return console;
    }

    private static void Asks(RoadmapConsole console, long id, string from, string conversation, string ask, string? group = null, params string[] held)
    {
        console.Broker.ExportMessages.Add(Said(id, id, from, Person, conversation, ask, Wire.MessageType.Request));

        var exchange = new Wire.ExchangeSnapshot { ExchangeId = id, State = Wire.ExchangeState.Open, OpenedUtc = "2026-12-25T10:00:00Z", Requester = from };

        if (group is not null) { exchange.RequestGroup = group; }

        exchange.HeldSteps.AddRange(held);
        console.Broker.ExportExchanges.Add(exchange);
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = from, WaitedOn = Person, ExchangeId = id });
    }

    private static Wire.Message Said(long id, long exchange, string from, string to, string conversation, string ask, Wire.MessageType type) => new()
    {
        Id = id,
        ExchangeId = exchange,
        Type = type,
        From = from,
        To = to,
        ResponderModel = "test",
        PayloadJson = "{\"ask\":" + JsonSerializer.Serialize(ask) + "}",
        ConversationId = conversation,
        CreatedUtc = "2026-12-25T10:00:00Z",
    };

    private static async Task<string> PressAsync(HttpClient client, string pressed = "StillOpen")
    {
        var page = await client.GetStringAsync(PageUri, Ct);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token().Match(page).Groups[1].Value,
            ["Pressed"] = pressed,
        });

        using var response = await client.PostAsync(new Uri(PageUri + "&handler=StillOpen", UriKind.Relative), form, Ct);

        return await response.Content.ReadAsStringAsync(Ct);
    }

    private static string AskOf(Wire.OpenRequest sent) => JsonDocument.Parse(sent.PayloadJson).RootElement.GetProperty("ask").GetString()!;

    [Fact]
    public async Task Each_agent_waiting_here_is_asked_once_about_its_things_here_and_nothing_else()
    {
        using var console = Waiting();
        using var client = console.CreateClient();

        _ = await PressAsync(client);

        var sent = console.Broker.Requested.OrderBy(open => open.To, StringComparer.Ordinal).ToList();

        Assert.Equal([(Billing, "shared"), (Orders, "shared")], sent.Select(open => (open.To, open.ConversationId)));

        var orders = AskOf(sent[1]);

        Assert.StartsWith(StillOpen.OpeningHere, orders, StringComparison.Ordinal);
        Assert.Contains("- exchange #1: Which invoice schema?", orders, StringComparison.Ordinal);
        Assert.Contains("- exchange #2: Merge the spring price change.", orders, StringComparison.Ordinal);
        Assert.DoesNotContain("exchange #3", orders, StringComparison.Ordinal);
        Assert.Contains("- exchange #4: Merge the invoice layout.", AskOf(sent[0]), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_form_that_is_not_the_buttons_own_asks_nobody()
    {
        using var console = Waiting();
        using var client = console.CreateClient();

        var page = await PressAsync(client, "MarkDone");

        Assert.Empty(console.Broker.Requested);
        Assert.Contains("Nobody was asked", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_words_are_shown_first_and_the_foot_says_who_a_press_asks()
    {
        using var console = Waiting();
        using var client = console.CreateClient();

        var list = List().Match(await client.GetStringAsync(PageUri, Ct)).Value;

        Assert.Contains($"<blockquote>{System.Text.Encodings.Web.HtmlEncoder.Default.Encode(StillOpen.OpeningHere)}</blockquote>", list, StringComparison.Ordinal);
        Assert.Contains("Asks billing and orders, only in this conversation.", list, StringComparison.Ordinal);
        Assert.DoesNotMatch("<button [^>]*id=\"waiting-ask\"[^>]*disabled", list);
        Assert.Matches("<button [^>]*form=\"still-open\"[^>]*id=\"waiting-ask\"", list);
    }

    [Fact]
    public async Task Once_all_are_asked_the_list_says_so_and_the_button_is_off_until_one_answers()
    {
        using var console = Waiting();

        // As the broker's record holds the two asks a press sends.
        foreach (var (id, to, about) in new[] { (20L, Orders, new[] { 1L, 2L }), (21L, Billing, [4L]) })
        {
            console.Broker.ExportMessages.Add(Said(
                id, id, Person, to, "shared", StillOpen.Ask(about.Select(one => (one, "Something")), here: true), Wire.MessageType.Request));
            console.Broker.ExportExchanges.Add(new Wire.ExchangeSnapshot { ExchangeId = id, State = Wire.ExchangeState.Open, OpenedUtc = "2026-12-25T10:00:00Z", Requester = Person });
        }

        using var client = console.CreateClient();

        var list = List().Match(await client.GetStringAsync(PageUri, Ct)).Value;

        Assert.Equal(3, Regex.Count(list, "Asked at [^<]+ if it is still open", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.Contains("Asked billing and orders at ", list, StringComparison.Ordinal);
        Assert.Contains("They have not answered yet.", list, StringComparison.Ordinal);
        Assert.Matches("<button [^>]*id=\"waiting-ask\"[^>]*disabled", list);

        // Orders says both are still open: its entries lead to that answer, and it can be asked again.
        console.Broker.ExportMessages.Add(Said(22, 20, Orders, Person, "shared", "Both still need you.", Wire.MessageType.Result));
        console.Broker.ExportExchanges.Single(exchange => exchange.ExchangeId == 20).State = Wire.ExchangeState.Closed;

        list = List().Match(await client.GetStringAsync(PageUri, Ct)).Value;

        Assert.Equal(2, Regex.Count(list, "href=\"#m22\" target=\"_self\" data-waiting-answer>orders says it is still open</a>", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.DoesNotMatch("<button [^>]*id=\"waiting-ask\"[^>]*disabled", list);
        Assert.Contains("Asks orders, only in this conversation.", list, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Held_steps_are_words_under_their_first_in_the_list_and_on_the_message_and_are_not_counted()
    {
        using var console = Waiting();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, Ct);
        var list = List().Match(page).Value;

        Assert.Contains("<li><b>Next</b><bdi>Merge pull/155</bdi></li>", list, StringComparison.Ordinal);
        Assert.Contains("<li><b>Then</b><bdi>Turn on the spring prices</bdi></li>", list, StringComparison.Ordinal);
        Assert.Contains("id=\"waiting-where\">3</span>", list, StringComparison.Ordinal);
        Assert.DoesNotContain("example.com/shop/pull/155", page, StringComparison.Ordinal);

        // On the message itself: its place by age, with the way up and down, and what comes after it.
        var message = page[page.IndexOf("id=\"m2\"", StringComparison.Ordinal)..page.IndexOf("id=\"m4\"", StringComparison.Ordinal)];

        Assert.Contains("<span>2 of 3</span>", message, StringComparison.Ordinal);
        Assert.Contains("class=\"icon-btn up\" href=\"#m1\"", message, StringComparison.Ordinal);
        Assert.Contains("class=\"icon-btn\" href=\"#m4\"", message, StringComparison.Ordinal);
        Assert.Contains("After this one", message, StringComparison.Ordinal);
        Assert.Contains("<b>Next</b><bdi>Merge pull/155</bdi>", message, StringComparison.Ordinal);
    }
}
