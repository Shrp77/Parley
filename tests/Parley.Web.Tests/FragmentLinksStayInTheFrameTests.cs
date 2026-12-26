using System.Text.RegularExpressions;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>The embedded layout's click script sends a link without a target to the whole window, so the conversation
/// page's own in-page links must name one, or a tick clicked in the roadmap's frame takes the person off the roadmap.</summary>
[Integration]
public sealed class FragmentLinksStayInTheFrameTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_in_page_link_of_the_framed_conversation_names_its_target_so_it_stays_in_the_frame(bool askingThePerson)
    {
        using var console = new TranscriptConsole();
        console.Broker.Request(5, "orders@test", "billing@test", "Add CSV export");

        // A question waiting on the person draws the "Waiting on you" list, whose links are in-page too (lens 3 run 124).
        if (askingThePerson)
        {
            console.Broker.Request(6, "orders@test", "human-user@" + TranscriptConsole.Project, "Gross or net?");
            console.Broker.Edges.Add(new Wire.WaitingEdge
            {
                Waiter = "orders@test", WaitedOn = "human-user@" + TranscriptConsole.Project, ExchangeId = 6,
            });
        }
        using var client = console.CreateClient();
        var token = TestContext.Current.CancellationToken;

        using var get = new HttpRequestMessage(HttpMethod.Get, new Uri($"/Conversations/Detail?project={TranscriptConsole.Project}&id=shared&embed=1", UriKind.Relative));
        get.Headers.Add("Sec-Fetch-Dest", "iframe");
        get.Headers.Add("Sec-Fetch-Mode", "navigate");
        get.Headers.Add("Sec-Fetch-Site", "same-origin");
        using var page = await client.SendAsync(get, token);
        var html = await page.Content.ReadAsStringAsync(token);

        Assert.Contains("data-embed-links", html, StringComparison.Ordinal);
        Assert.Equal(askingThePerson, Regex.IsMatch(html, "<a [^>]*data-waiting", RegexOptions.None, TimeSpan.FromSeconds(2)));

        // The script's own predicate: an <a href> with no target, no download, whose origin is the page's. A fragment-only
        // href resolves against the frame's address, so its origin is the page's and the click navigates the top window to
        // the conversation page with `embed` and the fragment, out of the roadmap.
        var sentToTop = Regex.Matches(html, "<a\\b[^>]*>", RegexOptions.None, TimeSpan.FromSeconds(2))
            .Select(m => m.Value)
            .Where(a => Regex.IsMatch(a, "\\bhref=\"#", RegexOptions.None, TimeSpan.FromSeconds(2))
                && !Regex.IsMatch(a, "\\btarget=", RegexOptions.None, TimeSpan.FromSeconds(2))
                && !Regex.IsMatch(a, "\\bdownload\\b", RegexOptions.None, TimeSpan.FromSeconds(2)))
            .ToList();

        Assert.Empty(sentToTop);
    }

    [Fact]
    public void The_embedded_click_script_leaves_a_link_that_names_its_target_alone()
    {
        // The theory above holds the page's links to the script's rule; this holds the script to it. Without `!a.target`
        // every in-page link, `_self` included, was sent to the whole window and the person left the roadmap (review,
        // lens 3 round 41). Read as code, comments out, so the rule commented out behind a weaker one fails here.
        var layout = ScriptSource.Page("src/Parley.Web/Pages/Shared/_Layout.cshtml");
        var script = Assert.Single(
            Regex.Matches(layout, @"<script data-embed-links>(?<body>.*?)</script>", RegexOptions.Singleline, TimeSpan.FromSeconds(5)));

        Assert.Equal(
            "document.addEventListener(\"click\", function (e) { " +
            "var a = e.target && e.target.closest ? e.target.closest(\"a[href]\") : null; " +
            "if (a && !a.target && !a.hasAttribute(\"download\") && a.origin === window.location.origin) { a.target = \"_top\"; } " +
            "}, true);",
            ScriptSource.Fold(script.Groups["body"].Value).Trim());
    }
}
