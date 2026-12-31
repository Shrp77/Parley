using System.Net;
using System.Text.RegularExpressions;
using Xunit;
using Parley.Tests;
using Parley.Web.Finding;

namespace Parley.Web.Tests;

/// <summary><i>Find in all projects</i> in the console: the page, what the field's script fetches, and the field (feature 084).</summary>
[Integration]
public sealed partial class FindInAllProjectsTests
{
    [Fact]
    public async Task A_number_is_found_in_every_project_and_what_waits_on_the_person_is_first()
    {
        using var console = new FindConsole();

        var page = await console.ReadAsync("/Find?q=351");

        Assert.Contains("4 projects have an exchange #351", page, StringComparison.Ordinal);
        Assert.Equal(
            [
                "/Conversations/Detail?project=storefront&id=spring-prices#m3510",
                "/Conversations/Detail?project=alpha&id=nightly-stock-report#m3510",
                "/Conversations/Detail?project=catalogue&id=product-photos#m3510",
                "/Conversations/Detail?project=beta&id=first-import#m3510",
            ],
            Links(page));
        Assert.Contains("orders to you", page, StringComparison.Ordinal);
        Assert.Contains("/Find?q=351&amp;as=words", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Words_are_marked_and_the_three_kinds_stand_apart()
    {
        using var console = new FindConsole();

        var page = await console.ReadAsync("/Find?q=rounding");

        Assert.Contains("Conversations, by name", page, StringComparison.Ordinal);
        Assert.Contains("Agents, by name", page, StringComparison.Ordinal);
        Assert.Contains("Messages, newest first", page, StringComparison.Ordinal);
        Assert.Contains("Which <mark>rounding</mark> rule should", page, StringComparison.Ordinal);
        Assert.Contains("/Projects/Agent?project=alpha&amp;agent=rounding%40devbox", page, StringComparison.Ordinal);
        Assert.Contains("How far back this looked", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_somebody_else_wrote_stays_text()
    {
        using var console = new FindConsole();
        console.Brokers["alpha"].Lines.Clear();
        console.Brokers["alpha"].Lines.Add(FindBrokers.Line(5, "<b>name</b>", "2026-12-22T21:10:00Z", "a <script>bad()</script> script here"));

        foreach (var address in new[] { "/Find?q=script", "/Find/Live?q=script" })
        {
            var page = await console.ReadAsync(address);

            Assert.DoesNotContain("bad()</script>", page, StringComparison.Ordinal);
            Assert.DoesNotContain("<b>name</b>", page, StringComparison.Ordinal);
            Assert.Contains("&lt;<mark>script</mark>&gt;bad()", page, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("<img", (await console.ReadAsync("/Find?q=%3Cimg%20src%3Dx%3E&in=%3Cimg%3E")).Replace("<img src=\"/brand/", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_that_is_not_running_is_named_and_asked_again_by_a_link()
    {
        using var console = new FindConsole();
        console.Brokers["beta"].Down = true;

        var page = await console.ReadAsync("/Find?q=351");

        Assert.Contains("beta is not running", page, StringComparison.Ordinal);
        Assert.Contains("href=\"/Find?q=351\" data-gf-again>Ask beta again", page, StringComparison.Ordinal);
        Assert.Contains("3 projects have an exchange #351", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_named_project_without_the_number_offers_all_the_others()
    {
        using var console = new FindConsole();

        var page = await console.ReadAsync("/Find?q=" + Uri.EscapeDataString("alpha#97"));

        Assert.Contains("alpha has no exchange #97", page, StringComparison.Ordinal);
        Assert.Contains("href=\"/Find?q=%2397\">Look in all projects", page, StringComparison.Ordinal);
        Assert.Empty(console.Brokers["catalogue"].Asked);
    }

    [Fact]
    public async Task The_list_begins_a_long_message_just_before_the_match_and_the_page_shows_all_of_it()
    {
        using var console = new FindConsole();
        console.Brokers["alpha"].Lines.Add(FindBrokers.Line(12, "spring-prices", "2026-12-28T15:48:00Z", "I looked at three of the orders from last week, and in each it is the voucher that is wrong"));

        Assert.Contains("I looked at three", await console.ReadAsync("/Find?q=voucher"), StringComparison.Ordinal);
        var list = await console.ReadAsync("/Find/Live?q=voucher");
        Assert.DoesNotContain("I looked at three", list, StringComparison.Ordinal);
        Assert.Contains("<mark>voucher</mark>", list, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Looking_in_all_projects_keeps_every_number()
    {
        using var console = new FindConsole();

        var page = await console.ReadAsync("/Find?q=" + Uri.EscapeDataString("alpha#97, alpha#98"));

        Assert.Contains("href=\"/Find?q=%2397%20%2398\">Look in all projects", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Asking_a_missing_project_again_goes_on_from_the_same_place()
    {
        using var console = new FindConsole();
        console.Brokers["storefront"].Down = true;

        var page = WebUtility.HtmlDecode(await console.ReadAsync("/Find?q=rounding&older=storefront%3A77"));

        Assert.Contains("href=\"/Find?q=rounding&older=storefront%3A77\" data-gf-again", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task On_the_page_Enter_is_not_said_to_open_the_one_match()
    {
        using var console = new FindConsole();

        Assert.DoesNotContain("Enter opens it", await console.ReadAsync("/Find?q=351&in=catalogue"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Look_in_keeps_the_search_in_one_project_and_stays_chosen()
    {
        using var console = new FindConsole();

        var page = await console.ReadAsync("/Find?q=351&in=catalogue");

        Assert.Equal(["/Conversations/Detail?project=catalogue&id=product-photos#m3510"], Links(page));
        Assert.Matches("<option value=\"catalogue\" selected", page);
        Assert.Empty(console.Brokers["storefront"].Asked);
    }

    [Fact]
    public async Task Look_further_back_asks_only_the_projects_that_were_not_read_whole()
    {
        using var console = new FindConsole();
        console.Brokers["storefront"].NextBefore = 77;
        console.Brokers["storefront"].ReadBackTo = "2026-11-12T10:00:00Z";
        console.Brokers["storefront"].Older.Add(FindBrokers.Line(12, "autumn-prices", "2026-10-02T10:00:00Z", "the rounding of autumn"));

        var first = await console.ReadAsync("/Find?q=rounding");
        var link = WebUtility.HtmlDecode(Regex.Match(first, "href=\"([^\"]*older=[^\"]*)\">Look further back in storefront").Groups[1].Value);

        Assert.Equal("/Find?q=rounding&older=storefront%3A77", link);
        Assert.Contains("<dt>storefront</dt><dd>back to ", first, StringComparison.Ordinal);

        var older = await console.ReadAsync(link);

        Assert.Equal(["/Conversations/Detail?project=storefront&id=autumn-prices#m120"], Links(older));
        Assert.Single(console.Brokers["alpha"].Asked);
    }

    [Fact]
    public async Task The_page_waits_for_every_project_when_no_script_can_finish_it()
    {
        using var console = new FindConsole();
        var late = new TaskCompletionSource();
        console.Brokers["beta"].Until = late.Task;

        var reading = console.ReadAsync("/Find?q=351");
        await Task.Delay(1200, TestContext.Current.CancellationToken);
        Assert.False(reading.IsCompleted);
        late.SetResult();

        Assert.Contains("4 projects have an exchange #351", await reading, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_scripts_the_page_is_drawn_without_the_slow_project_and_says_where_the_rest_comes_from()
    {
        using var console = new FindConsole();
        var late = new TaskCompletionSource();
        console.Brokers["beta"].Until = late.Task;
        using var client = console.CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{BrowserClock.Cookie}={Uri.EscapeDataString(BrowserClockTests.LosAngeles)}");

        var page = await client.GetStringAsync(new Uri("/Find?q=351&in=", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Contains("Still asking beta", page, StringComparison.Ordinal);
        Assert.Contains("data-live=\"/Find/Live?q=351&amp;in=&amp;whole=true\"", page, StringComparison.Ordinal);
        late.SetResult();
    }

    [Theory]
    [InlineData("/Find?q=351")]
    [InlineData("/Find")]
    public async Task A_project_that_says_nothing_at_all_does_not_hold_the_page(string address)
    {
        using var console = new FindConsole();
        var never = new TaskCompletionSource();
        console.Brokers["beta"].Silent = never.Task;
        using var client = console.CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{BrowserClock.Cookie}={Uri.EscapeDataString(BrowserClockTests.LosAngeles)}");

        // The frame, too, would ask every broker, and wait half a minute for this one.
        var page = await client.GetStringAsync(new Uri(address, UriKind.Relative), TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(12), TestContext.Current.CancellationToken);

        Assert.Contains("data-not-connected", page, StringComparison.Ordinal);
        never.SetResult();
    }

    [Fact]
    public async Task The_list_is_drawn_again_after_each_answer_in_one_request()
    {
        using var console = new FindConsole();
        var late = new TaskCompletionSource();
        console.Brokers["beta"].Until = late.Task;
        using var client = console.CreateClient();
        using var answer = await client.GetAsync(new Uri("/Find/Live?q=351", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        using var reader = new StreamReader(await answer.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken));

        // Everything but beta is there before beta has answered.
        var drawn = await NextAsync(reader);
        while (!drawn.Contains("3 projects have an exchange #351", StringComparison.Ordinal))
        {
            drawn = await NextAsync(reader);
        }

        Assert.Contains("Still asking beta", drawn, StringComparison.Ordinal);
        Assert.Contains("role=\"option\"", drawn, StringComparison.Ordinal);
        Assert.Equal("no-store", answer.Headers.CacheControl?.ToString());

        late.SetResult();
        drawn = await NextAsync(reader);

        Assert.Contains("4 projects have an exchange #351", drawn, StringComparison.Ordinal);
        Assert.DoesNotContain("Still asking", drawn, StringComparison.Ordinal);
        Assert.Equal(-1, reader.Read());
    }

    [Fact]
    public async Task One_match_is_marked_only_when_no_other_can_come()
    {
        using var console = new FindConsole();

        Assert.Contains("gf-only", await console.ReadAsync("/Find/Live?q=97"), StringComparison.Ordinal);
        Assert.DoesNotContain("gf-only", await console.ReadAsync("/Find/Live?q=351"), StringComparison.Ordinal);

        console.Brokers["beta"].Down = true;
        Assert.DoesNotContain("gf-only", await console.ReadAsync("/Find/Live?q=97"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Looking_for_something_calls_only_reads_that_mark_nothing()
    {
        using var console = new FindConsole();
        await console.ReadAsync("/Find/Live?q=rounding");

        Assert.All(console.Brokers.Called, called => Assert.Contains(called, (string[])["Find", "DescribeRegistry"]));
    }

    [Fact]
    public async Task Every_page_with_a_top_bar_has_the_field_and_the_page_itself_has_only_its_own()
    {
        using var console = new FindConsole();

        var home = await console.ReadAsync("/Settings");
        var page = await console.ReadAsync("/Find");

        Assert.Single(Regex.Matches(home, "<input[^>]*data-gf-field"));
        Assert.Contains("class=\"gfi\" href=\"/Find\"", home, StringComparison.Ordinal);
        Assert.Contains("action=\"/Find\" method=\"get\"", home, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(page, "<input[^>]*data-gf-field"));
        Assert.DoesNotContain("data-find>", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_one_key_shortcut_can_be_turned_off()
    {
        using var console = new FindConsole();

        var settings = await console.ReadAsync("/Settings");

        Assert.Matches("<input type=\"checkbox\" name=\"slash\" checked", settings);
        Assert.Contains("write(\"parley.slash\", input.checked ? null : \"off\")", settings, StringComparison.Ordinal);
        Assert.Contains("localStorage.getItem(\"parley.slash\") === \"off\"", settings, StringComparison.Ordinal);
        Assert.Contains("root.getAttribute(\"data-slash\") !== \"off\"", settings, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_link_somebody_wrote_with_a_senseless_place_to_go_on_from_asks_nobody()
    {
        using var console = new FindConsole();

        var page = await console.ReadAsync("/Find?q=rounding&older=storefront:-4,alpha:x,nowhere:3,:::");

        Assert.Empty(Links(page));
        Assert.All(["alpha", "beta", "catalogue", "storefront"], name => Assert.Empty(console.Brokers[name].Asked));
    }

    private static async Task<string> NextAsync(StreamReader reader)
    {
        var drawn = new System.Text.StringBuilder();
        var one = new char[1];

        while (await reader.ReadAsync(one, TestContext.Current.CancellationToken) == 1 && one[0] != FindShown.Ends)
        {
            drawn.Append(one[0]);
        }

        Assert.True(drawn.Length > 0, "the answer ended");
        return drawn.ToString();
    }

    private static string[] Links(string page) => [.. HitLink().Matches(page).Select(match => WebUtility.HtmlDecode(match.Groups[1].Value))];

    [GeneratedRegex("<a class=\"gf-hit(?: gf-only)?\" href=\"([^\"]*)\"")]
    private static partial Regex HitLink();
}
