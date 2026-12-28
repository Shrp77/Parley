using Microsoft.Extensions.DependencyInjection;
using Parley.Web.Notifications;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>
/// The bell in the top bar: what the console told them, kept so it can be read again.
/// </summary>
[Integration]
public sealed class NotificationBellTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Said =
        "Sent. Exchange 55 is open in conversation rm1-5, and orderbook@workstation owes a Result.";

    [Fact]
    public async Task A_message_the_console_reported_is_in_the_bell_with_a_count_and_a_way_to_its_conversation()
    {
        using var console = new TranscriptConsole();
        using var client = console.CreateClient();

        console.Services.GetRequiredService<NotificationLog>()
            .Add(TranscriptConsole.Project, "rm1-5", "orderbook@workstation", Said, good: true);

        var page = await client.GetStringAsync(new Uri($"/Projects/Agents?project={TranscriptConsole.Project}", UriKind.Relative), Ct);

        Assert.Contains("class=\"bell\"", page, StringComparison.Ordinal);
        Assert.Contains("Notifications, 1 new", page, StringComparison.Ordinal);
        Assert.Contains("Exchange 55 is open in conversation rm1-5", page, StringComparison.Ordinal);
        Assert.Contains($"/Conversations/Detail?project={TranscriptConsole.Project}&amp;id=rm1-5", page, StringComparison.Ordinal);
        Assert.Contains("href=\"/Notifications\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task In_a_conversation_More_has_the_way_to_them_and_their_count_and_on_another_page_it_has_neither()
    {
        // A conversation's top bar on a phone has the conversation's own buttons, so the bell is not drawn there.
        using var console = new TranscriptConsole();
        using var client = console.CreateClient();

        console.Broker.Request(1, "orders@test", "billing@test", "Which rate applies?");
        console.Services.GetRequiredService<NotificationLog>()
            .Add(TranscriptConsole.Project, "rm1-5", "orderbook@workstation", Said, good: true);

        var inConversation = await client.GetStringAsync(new Uri($"/Conversations/Detail?project={TranscriptConsole.Project}&id=shared", UriKind.Relative), Ct);
        var elsewhere = await client.GetStringAsync(new Uri($"/Projects/Agents?project={TranscriptConsole.Project}", UriKind.Relative), Ct);
        var more = More(inConversation);

        Assert.Contains("<span class=\"seat-waiting\">1<span class=\"visually-hidden\"> new notifications</span></span>", more[..more.IndexOf("</summary>", StringComparison.Ordinal)], StringComparison.Ordinal);
        Assert.Matches("""<a href="/Notifications" data-more-bell>[\s\S]*?<span class="seat-waiting">1<""", more);
        Assert.DoesNotContain("seat-waiting", More(elsewhere), StringComparison.Ordinal);
        Assert.DoesNotContain("data-more-bell", elsewhere, StringComparison.Ordinal);

        // The bell itself stays on every page, for the wider windows, and only a conversation's top bar on a phone leaves it out.
        Assert.Contains("class=\"bell\"", inConversation, StringComparison.Ordinal);
        Assert.Contains("class=\"bell\"", elsewhere, StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(
            ScriptSource.Styles(), @"[^\n]*\.bell\)? *\{ display: none; \}", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(2)));
        Assert.Contains("header.in-conversation :is(.where-sub .as-of, .where-sub a.crumb, .bell) { display: none; }", ScriptSource.Styles(), StringComparison.Ordinal);
    }

    private static string More(string page)
    {
        var at = page.IndexOf("class=\"rail-more\"", StringComparison.Ordinal);

        Assert.True(at > 0, "the page has no More");
        return page[at..page.IndexOf("</details>", at, StringComparison.Ordinal)];
    }

    [Fact]
    public async Task Opening_the_list_shows_everything_and_clears_the_count()
    {
        using var console = new TranscriptConsole();
        using var client = console.CreateClient();
        var log = console.Services.GetRequiredService<NotificationLog>();

        log.Add(TranscriptConsole.Project, "rm1-5", "orderbook@workstation", Said, good: true);
        log.Add(TranscriptConsole.Project, "rm1-5", "billing@alpha", "The broker refused it: no such agent.", good: false);

        var list = await client.GetStringAsync(new Uri("/Notifications", UriKind.Relative), Ct);

        Assert.Contains("Exchange 55 is open", list, StringComparison.Ordinal);
        Assert.Contains("The broker refused it", list, StringComparison.Ordinal);
        Assert.Contains("not sent", list, StringComparison.Ordinal);
        Assert.Equal(0, log.Unread());

        var after = await client.GetStringAsync(new Uri($"/Projects/Agents?project={TranscriptConsole.Project}", UriKind.Relative), Ct);

        Assert.DoesNotContain("Notifications, ", after, StringComparison.Ordinal);
    }

    [Fact]
    public void The_log_keeps_the_newest_and_drops_the_oldest_past_its_bound()
    {
        var log = new NotificationLog();

        for (var i = 1; i <= NotificationLog.Capacity + 5; i++)
        {
            log.Add("alpha", null, "orders@alpha", $"n{i}", good: true);
        }

        var all = log.All();

        Assert.Equal(NotificationLog.Capacity, all.Count);
        Assert.Equal($"n{NotificationLog.Capacity + 5}", all[0].Text);
        Assert.Equal("n6", all[^1].Text);
    }
}
