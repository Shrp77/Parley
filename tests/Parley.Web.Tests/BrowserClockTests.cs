using System.Net;
using Microsoft.AspNetCore.Http;
using Parley.Client.Rendering;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>That a page is written in the time its browser says it reads, and only by a browser that says it plainly.</summary>
/// <remarks>
/// The cookie is written by <c>Shared/_BrowserClock.cshtml</c>. Any program on another loopback port can write it too, so
/// everything it may hold is tried here (specs/060-local-time).
/// </remarks>
[Integration]
public sealed class BrowserClockTests
{
    private const string Names = """[["Pacific Standard Time","PST"],["Pacific Daylight Time","PDT"]]""";

    private const string Patterns =
        """["h:mm:ss tt","h:mm tt","dddd, MMMM d, yyyy","MMM d","MMM d, yyyy","MMM d, h:mm tt","MMM d, yyyy, h:mm tt","M/d/yyyy"]""";

    // 2020, then the changes of 8 March and 1 November 2026, in minutes since 1970.
    private const string Spans = "[[26297280,-480,0],[29549400,-420,1],[29892060,-480,0]]";

    internal static readonly string LosAngeles = Cookie();

    private static readonly string Detail = $"/Conversations/Detail?project={TranscriptConsole.Project}&id=shared";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void The_cookie_is_the_browsers_zone_and_format()
    {
        var clock = BrowserClock.Read(LosAngeles);

        Assert.NotNull(clock);
        Assert.Equal("12/14/2026 4:20:27 PM", LocalTime.Write(new DateTimeOffset(2026, 12, 15, 0, 20, 27, TimeSpan.Zero), clock));
        Assert.Equal("7/1/2026 5:00:00 AM", LocalTime.Write(new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero), clock));
        Assert.Equal("Pacific Daylight Time (PDT, UTC-07:00)", clock.Zone(new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero)));
    }

    public static TheoryData<string> Wrong => new(
        "", "null", "[]", "{", "{}",
        Cookie(version: "2"),
        Cookie(spans: "[]"),
        Cookie(spans: "[[26297280,-480]]"),
        Cookie(spans: "[null]"),
        Cookie(spans: "[[26297280,-900,0]]"),
        Cookie(spans: "[[26297280,-9223372036854775808,0]]".Replace("-9223372036854775808", "9223372036854775807", StringComparison.Ordinal)),
        Cookie(spans: "[[9223372036854775807,-480,0]]"),
        Cookie(spans: "[[26297280,-480,2]]"),
        Cookie(spans: "[[26297280,-480,-1]]"),
        Cookie(spans: "[[29549400,-420,1],[26297280,-480,0]]"),
        Cookie(names: "[]"),
        Cookie(names: """[["Pacific Standard Time"],["a","b"]]"""),
        Cookie(names: """[["Times are\nwrong","PST"],["a","b"]]"""),
        Cookie(names: """[["<script>","PST"],["a","b"]]"""),
        Cookie(patterns: """["h:mm"]"""),
        Cookie(patterns: Patterns.Replace("M/d/yyyy", "'open", StringComparison.Ordinal)),
        Cookie(more: ""","M":["January"]"""),
        Cookie(more: ""","x":1"""),
        Cookie(more: ""","v":1"""));

    [Theory]
    [MemberData(nameof(Wrong))]
    public void A_cookie_with_anything_wrong_in_it_says_nothing(string cookie) => Assert.Null(BrowserClock.Read(cookie));

    [Fact]
    public void The_widest_offsets_are_read_and_the_least_there_is_does_not_throw()
    {
        Assert.NotNull(BrowserClock.Read(Cookie(spans: "[[26297280,840,0]]")));
        Assert.Null(Record.Exception(() => BrowserClock.Read(Cookie(spans: "[[-9223372036854775808,0,0]]"))));
        Assert.Null(Record.Exception(() => BrowserClock.Read(Cookie(spans: "[[0,-9223372036854775808,0]]"))));
    }

    [Fact]
    public void A_name_joined_the_way_its_language_writes_it_is_read()
    {
        // A Persian Tuesday holds a zero-width non-joiner, and refusing it lost the browser's zone with it.
        var tuesday = "ab" + (char)0x200C + "cd";
        var clock = BrowserClock.Read(Cookie(more: DaysWith(tuesday)));

        Assert.NotNull(clock);
        Assert.StartsWith(tuesday, LocalTime.Day(new DateTimeOffset(2026, 9, 15, 20, 0, 0, TimeSpan.Zero), clock), StringComparison.Ordinal);
        Assert.Null(BrowserClock.Read(Cookie(more: DaysWith("ab" + (char)0x202E))));

        static string DaysWith(string third) => ",\"D\":[\"a\",\"b\",\"" + third + "\",\"d\",\"e\",\"f\",\"g\"]";
    }

    [Fact]
    public async Task Two_browsers_asking_at_once_are_never_given_each_others_time()
    {
        var east = Cookie(spans: "[[26297280,600,0]]");
        var at = new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero);

        var wrong = await Task.WhenAll(Enumerable.Range(0, 4).Select(one => Task.Run(
            () =>
            {
                var context = new DefaultHttpContext();
                context.Request.Headers.Cookie = $"{BrowserClock.Cookie}={Uri.EscapeDataString(one % 2 == 0 ? LosAngeles : east)}";
                var mine = TimeSpan.FromHours(one % 2 == 0 ? -8 : 10);

                return Enumerable.Range(0, 100_000).Count(_ => BrowserClock.Of(context)?.At(at).Offset != mine);
            },
            Ct)));

        Assert.All(wrong, count => Assert.Equal(0, count));
    }

    [Fact]
    public async Task A_page_is_written_in_the_browsers_time_and_carries_no_note()
    {
        using var console = Said();
        using var client = console.CreateClient();

        var mine = await PageAsync(client, Detail, LosAngeles);

        // Sent at 10:00 UTC on 16 September, which is 3 in the morning there.
        // The header says the minute; its details say the second (specs/071-exchange-chip).
        Assert.Contains("<span class=\"stamp\">3:00 AM</span>", mine, StringComparison.Ordinal);
        Assert.Contains("<dd>Wednesday, September 16, 2026, 3:00:00 AM</dd>", mine, StringComparison.Ordinal);
        Assert.Contains("<li class=\"day\">Wednesday, September 16, 2026</li>", mine, StringComparison.Ordinal);
        Assert.DoesNotContain("Times are ", mine, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_browser_that_says_nothing_is_told_which_zone_it_reads()
    {
        using var console = Said();
        using var client = console.CreateClient();

        var page = await PageAsync(client, Detail, null);

        Assert.Contains(PersonClock.Machine.Note(), page, StringComparison.Ordinal);
        Assert.DoesNotContain(Environment.MachineName + "'s time", page, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_export_menu_asks_and_the_file_is_in_the_time_chosen()
    {
        using var console = Said();
        using var client = console.CreateClient();

        var page = await PageAsync(client, Detail, LosAngeles);

        Assert.Contains("Pacific ", page, StringComparison.Ordinal);
        Assert.Contains("name=\"times\" value=\"mine\" checked", page, StringComparison.Ordinal);

        var export = Detail + "&handler=Transcript";
        var mine = await PageAsync(client, export + "&times=mine", LosAngeles);
        var utc = await PageAsync(client, export + "&times=utc", LosAngeles);

        Assert.Contains("Times are Pacific ", mine, StringComparison.Ordinal);
        Assert.Contains("Times are UTC.", utc, StringComparison.Ordinal);
        Assert.Matches(@"\[\d{1,2}/\d{1,2}/\d{4} \d{1,2}:\d\d:\d\d [AP]M\]", mine);
        Assert.Matches(@"\[\d{1,2}/\d{1,2}/\d{4} \d{1,2}:\d\d:\d\d [AP]M\]", utc);
    }

    [Fact]
    public async Task Only_a_page_that_was_asked_for_may_load_itself_again()
    {
        using var console = Said();
        using var client = console.CreateClient();

        var page = await PageAsync(client, Detail, null);

        Assert.Contains("var asked = \"get\";", page, StringComparison.Ordinal);
        Assert.Contains("if (tell() && asked === \"get\")", page, StringComparison.Ordinal);
    }

    private static TranscriptConsole Said()
    {
        var console = new TranscriptConsole();
        console.Broker.Request(1, "orders@test", "billing@test", "What does it look like?");

        return console;
    }

    private static async Task<string> PageAsync(HttpClient client, string address, string? cookie)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(address, UriKind.Relative));

        if (cookie is not null)
        {
            request.Headers.Add("Cookie", $"{BrowserClock.Cookie}={Uri.EscapeDataString(cookie)}");
        }

        using var answer = await client.SendAsync(request, Ct);
        answer.EnsureSuccessStatusCode();

        return WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync(Ct));
    }

    private static string Cookie(
        string version = "1", string spans = Spans, string names = Names, string patterns = Patterns, string more = "") =>
        $$"""{"v":{{version}},"t":{{spans}},"n":{{names}},"f":{{patterns}}{{more}}}""";
}
