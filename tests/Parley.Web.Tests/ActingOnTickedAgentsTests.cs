using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>Start, Stop and Restart for the ticked agents (feature 079, US1): the bar, the question, and what is said when it is done.</summary>
/// <remarks>
/// Every page here is read as a browser with no script reads it, so what these hold is what FR-009 asks: the bar works without one.
/// Whom an act reaches is <c>AgentActsTests</c>', and that it reaches every project <see cref="AgentActingAcrossProjectsTests"/>'.
/// </remarks>
[Integration]
public sealed partial class ActingOnTickedAgentsTests
{
    private const string Orders = "orders@test";
    private const string Billing = "billing@test";
    private const string Returns = "returns@test";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string At(int minutes) => DateTimeOffset.UtcNow.AddMinutes(minutes).ToString("O", CultureInfo.InvariantCulture);

    private static Wire.RegistryRow Row(string name, bool works = false, bool stopped = false) => new()
    {
        Name = name,
        Adapter = "claude-code",
        Tier = Wire.AgentTier.Full,
        Status = Wire.AgentStatus.Active,
        Presence = stopped && !works ? Wire.AgentPresence.Startable : Wire.AgentPresence.Running,
        TurnsReported = true,
        TurnRunningSinceUtc = works ? At(-12) : string.Empty,
        HeldUtc = stopped ? At(-1) : string.Empty,
        HeldFor = stopped ? Wire.HoldReason.Person : Wire.HoldReason.Unspecified,
    };

    /// <summary>orders works, billing is idle, returns is stopped.</summary>
    private static RoadmapConsole Shop()
    {
        var console = new RoadmapConsole();
        console.Broker.Registry.Add(Row(Orders, works: true));
        console.Broker.Registry.Add(Row(Billing));
        console.Broker.Registry.Add(Row(Returns, stopped: true));

        return console;
    }

    private static HttpClient Browser(RoadmapConsole console) =>
        console.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static async Task<string> GetAsync(HttpClient client, string path) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(new Uri(path, UriKind.Relative), Ct));

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, params (string Name, string Value)[] fields) =>
        await client.PostAsync(
            new Uri(path, UriKind.Relative), new FormUrlEncodedContent(fields.Select(field => KeyValuePair.Create(field.Name, field.Value))), Ct);

    private static string TokenOf(string page) => Token().Match(page) is { Success: true } found ? found.Groups[1].Value : throw new InvalidOperationException("no token");

    [Fact]
    public async Task Each_row_says_which_of_the_buttons_reach_it()
    {
        using var console = Shop();
        using var client = Browser(console);

        var lines = await GetAsync(client, "/?tab=agents&handler=AgentTable");
        var acts = Acts().Matches(lines).ToDictionary(found => found.Groups[1].Value, found => found.Groups[2].Value, StringComparer.Ordinal);

        Assert.Equal("stop restart", acts[Orders]);
        Assert.Equal("stop restart", acts[Billing]);
        Assert.Equal("start", acts[Returns]);
    }

    [Fact]
    public async Task Only_start_is_a_post_and_no_other_button_carries_its_token()
    {
        using var console = Shop();
        using var client = Browser(console);

        var page = await GetAsync(client, "/?tab=agents");
        var bar = page[page.IndexOf("id=\"agent-pick\"", StringComparison.Ordinal)..page.IndexOf("data-pick-clear", StringComparison.Ordinal)];

        // Enter on a tick box presses the form's first button. It must not be Start, which asks nothing.
        Assert.Contains("disabled", FirstButton().Match(bar).Value, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(bar, "formmethod=\"post\""));
        Assert.Single(Regex.Matches(bar, "__RequestVerificationToken"));
        Assert.Matches("formmethod=\"post\"[^>]*__RequestVerificationToken[^>]*data-act=\"start\"", bar);
        Assert.Matches("formaction=\"/Projects/ActMany\" name=\"act\" value=\"stop\"", bar);
        Assert.Matches("formaction=\"/Projects/ActMany\" name=\"act\" value=\"restart\"", bar);
    }

    [Fact]
    public async Task Stop_asks_first_naming_who_works_who_is_left_alone_and_what_waiting_means()
    {
        using var console = Shop();
        using var client = Browser(console);

        var page = await GetAsync(client, $"/Projects/ActMany?act=stop&agent={Orders}&agent={Billing}&agent={Returns}&within=&back=/?tab=agents");

        Assert.Contains("Stop 2 agents?", page, StringComparison.Ordinal);
        Assert.Contains("They stay stopped until you press <b>Start</b>, even after an update. Messages are kept for them.", page, StringComparison.Ordinal);
        Assert.Contains("Working for 12 minutes", page, StringComparison.Ordinal);
        Assert.Contains("returns is stopped already.", page, StringComparison.Ordinal);
        Assert.Matches("name=\"finish\" value=\"true\" checked", page);
        Assert.Contains("Parley waits for orders, however long it takes.", page, StringComparison.Ordinal);
        Assert.Contains("orders is cut off after about 10 seconds.", page, StringComparison.Ordinal);
        Assert.Contains("Stop 2 now", page, StringComparison.Ordinal);
        Assert.Empty(console.Broker.Stopped);
    }

    [Fact]
    public async Task With_nobody_at_work_there_is_nothing_to_wait_for_so_no_switch()
    {
        using var console = Shop();
        using var client = Browser(console);

        var page = await GetAsync(client, $"/Projects/ActMany?act=restart&agent={Billing}");

        Assert.Contains("Restart billing?", page, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"finish\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"offered\"", page, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    public async Task Only_a_switch_that_was_offered_and_turned_off_cuts_off(bool offered, bool finish, bool cutsOff)
    {
        using var console = Shop();
        using var client = Browser(console);
        var page = await GetAsync(client, $"/Projects/ActMany?act=stop&agent={Orders}");
        List<(string, string)> fields = [("act", "stop"), ("agent", Orders), ("back", "/?tab=agents"), ("__RequestVerificationToken", TokenOf(page))];

        if (offered)
        {
            fields.Add(("offered", "true"));
        }

        if (finish)
        {
            fields.Add(("finish", "true"));
        }

        using var answer = await PostAsync(client, "/Projects/ActMany", [.. fields]);

        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        Assert.Equal(cutsOff, Assert.Single(console.Broker.Stopped).Now);
    }

    [Fact]
    public async Task Start_starts_at_once_and_the_list_says_by_name_what_was_done_and_what_was_not()
    {
        using var console = Shop();
        using var client = Browser(console);
        var page = await GetAsync(client, "/?tab=agents&by=name");

        using var answer = await PostAsync(
            client, "/Projects/ActMany?handler=Start",
            ("agent", Returns), ("agent", Billing), ("within", ""), ("back", "/?tab=agents&by=name"), ("__RequestVerificationToken", TokenOf(page)));

        Assert.Equal("/?tab=agents&by=name", answer.Headers.Location?.OriginalString);
        Assert.Equal(Returns, Assert.Single(console.Broker.Started).Agent);

        Assert.Contains("Started returns. billing is running already.", await GetAsync(client, "/?tab=agents&by=name"), StringComparison.Ordinal);
        Assert.DoesNotContain("data-act-done", await GetAsync(client, "/?tab=agents&by=name"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_start_with_no_token_starts_nobody()
    {
        using var console = Shop();
        using var client = Browser(console);

        using var answer = await PostAsync(client, "/Projects/ActMany?handler=Start", ("agent", Returns));

        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        Assert.Empty(console.Broker.Started);
    }

    [Theory]
    [InlineData("https://elsewhere.example/", "/?tab=agents")]
    [InlineData("//elsewhere.example/", "/?tab=agents")]
    [InlineData("/Inbox", "/Inbox")]
    public async Task It_goes_back_to_this_console_and_nowhere_else(string back, string to)
    {
        using var console = Shop();
        using var client = Browser(console);
        var token = TokenOf(await GetAsync(client, "/?tab=agents"));

        using var answer = await PostAsync(
            client, "/Projects/ActMany?handler=Start", ("agent", Returns), ("back", back), ("__RequestVerificationToken", token));

        Assert.Equal(to, answer.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task One_that_stops_when_its_turn_ends_is_cut_off_only_by_the_question_that_is_about_that()
    {
        using var console = new RoadmapConsole();
        console.Broker.Registry.Add(Row(Orders, works: true, stopped: true));
        using var client = Browser(console);

        var ordinary = await GetAsync(client, $"/Projects/ActMany?act=stop&agent={Orders}");
        var cut = await GetAsync(client, $"/Projects/ActMany?act=stop&agent={Orders}&cut=true");

        Assert.Contains("orders is stopping already, when its turn ends.", ordinary, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"act-go\"", ordinary, StringComparison.Ordinal);
        Assert.Contains("orders is cut off after about 10 seconds.", cut, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"finish\"", cut, StringComparison.Ordinal);

        using var unasked = await PostAsync(
            client, "/Projects/ActMany", ("act", "stop"), ("agent", Orders), ("offered", "true"), ("__RequestVerificationToken", TokenOf(cut)));

        Assert.Empty(console.Broker.Stopped);

        using var asked = await PostAsync(
            client, "/Projects/ActMany", ("act", "stop"), ("agent", Orders), ("offered", "true"), ("cut", "true"), ("__RequestVerificationToken", TokenOf(cut)));

        Assert.True(Assert.Single(console.Broker.Stopped).Now);
    }

    [Fact]
    public async Task A_browser_with_no_script_can_have_the_list_drawn_with_the_stopped_agents_ticked()
    {
        using var console = Shop();
        using var client = Browser(console);

        Assert.Matches("<noscript>.*href=\"/\\?tab=agents&drawn=true\"", await GetAsync(client, "/?tab=agents"));

        var drawn = await GetAsync(client, "/?tab=agents&drawn=true&tick=stopped");

        Assert.Equal([Returns], Ticked().Matches(drawn).Select(found => found.Groups[1].Value));
        Assert.Equal(3, Acts().Count(drawn));
    }

    [Fact]
    public async Task The_script_is_told_where_to_go_and_the_answer_waits_for_that_page()
    {
        using var console = Shop();
        using var client = Browser(console);
        var token = TokenOf(await GetAsync(client, "/?tab=agents"));

        using var answer = await PostAsync(
            client, "/Projects/ActMany?handler=Start", ("agent", Returns), ("back", "/?tab=agents"), ("script", "true"), ("__RequestVerificationToken", token));

        Assert.Equal("{\"back\":\"/?tab=agents\"}", await answer.Content.ReadAsStringAsync(Ct));
        Assert.Contains("Started returns.", await GetAsync(client, "/?tab=agents"), StringComparison.Ordinal);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex Token();

    [GeneratedRegex("name=\"agent\" value=\"([^\"]+)\" form=\"agent-pick\" data-pick data-acts=\"([^\"]*)\"")]
    private static partial Regex Acts();

    [GeneratedRegex("name=\"agent\" value=\"([^\"]+)\" form=\"agent-pick\"[^>]* checked")]
    private static partial Regex Ticked();

    [GeneratedRegex("<button[^>]*>")]
    private static partial Regex FirstButton();
}
