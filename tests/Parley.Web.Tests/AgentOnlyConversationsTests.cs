using System.Net;
using System.Text.RegularExpressions;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>That the Conversations page leaves out what is between agents only, says so, and brings it back (feature 068).</summary>
/// <remarks>Driven through the real page, against a broker that narrows, omits and counts as the real one does.</remarks>
[Integration]
public sealed partial class AgentOnlyConversationsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("""<a[^>]*href="(/Projects/Agents[^"]*)"[^>]*>""")]
    private static partial Regex ListLinks();

    private static RoadmapConsole Console(bool mine = true)
    {
        var console = new RoadmapConsole();
        console.Broker.OmitsArchived = true;

        if (mine)
        {
            console.Broker.Conversations.Add(Talk("refund-rules", ["human-user@shop", "billing@devbox"]));
            console.Broker.Conversations.Add(Talk("brand-pictures", []));
        }

        console.Broker.Conversations.Add(Talk("c-ff339a783a70", ["orders@devbox", "billing@devbox"], open: true));
        console.Broker.Conversations.Add(Talk("c-1b90e27d5c44", ["orders@devbox", "inventory@devbox"]));
        console.Broker.Conversations.Add(Talk("filed-own", ["orders@devbox", "billing@devbox"], archived: true));

        return console;
    }

    private static Wire.ConversationSummary Talk(string id, string[] people, bool open = false, bool archived = false) =>
        new() { ConversationId = id, Participants = { people }, HasOpenExchange = open, Archived = archived };

    private static async Task<string> PageAsync(RoadmapConsole console, string query = "")
    {
        using var client = console.CreateClient();

        return WebUtility.HtmlDecode(
            await client.GetStringAsync(new Uri($"/Projects/Agents?project={RoadmapConsole.Project}{query}", UriKind.Relative), Ct));
    }

    [Fact]
    public async Task The_list_opens_on_the_persons_own_and_says_what_it_leaves_out()
    {
        using var console = Console();

        var page = await PageAsync(console);

        Assert.Contains("refund-rules", page, StringComparison.Ordinal);
        Assert.Contains("brand-pictures", page, StringComparison.Ordinal);
        Assert.DoesNotContain("c-ff339a783a70", page, StringComparison.Ordinal);
        Assert.Contains("3 conversations are not shown: 2 agent-to-agent, 1 archived. 1 has work still open.", page, StringComparison.Ordinal);
        Assert.Contains("Show agent-to-agent</a>", page, StringComparison.Ordinal);
        Assert.Contains("Show archived</a>", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Shown_each_says_who_is_in_it_and_the_persons_own_do_not()
    {
        using var console = Console();

        var page = await PageAsync(console, "&showAgentOnly=true");

        Assert.Contains("Between orders and billing", page, StringComparison.Ordinal);
        Assert.Contains("Between orders and inventory", page, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Count(page, "class=\"between-agents\""));
        Assert.Contains("1 archived conversation is not shown.", page, StringComparison.Ordinal);
        Assert.Contains("Agent-to-agent included", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Shown_with_an_agent_picked_the_list_is_still_only_that_agents()
    {
        using var console = Console();

        var page = await PageAsync(console, "&showAgentOnly=true&participant=inventory%40devbox");

        Assert.Contains("c-1b90e27d5c44", page, StringComparison.Ordinal);
        Assert.DoesNotContain("c-ff339a783a70", page, StringComparison.Ordinal);
        Assert.DoesNotContain("refund-rules", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_whose_conversations_are_all_left_out_never_reads_as_empty()
    {
        using var console = Console(mine: false);

        var page = await PageAsync(console);

        Assert.Contains("<h2>3 conversations are here, but not shown</h2>", page, StringComparison.Ordinal);
        Assert.Contains("2 are agent-to-agent: agents talking to each other, without you. 1 is archived.", page, StringComparison.Ordinal);
        Assert.DoesNotContain("No conversations match", page, StringComparison.Ordinal);
        Assert.DoesNotContain("are not shown:", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_an_agent_picked_the_card_names_it()
    {
        using var console = Console(mine: false);

        Assert.Contains(
            "<h2>1 conversation with inventory@devbox is here, but not shown</h2>",
            await PageAsync(console, "&participant=inventory%40devbox"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_empty_later_page_is_the_end_of_a_list_and_not_a_list_left_out()
    {
        using var console = Console(mine: false);

        console.Broker.ConversationPageSize = 1;

        Assert.DoesNotContain("but not shown", await PageAsync(console, "&pageToken=7"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_was_archived_is_said_even_when_nothing_is_left_to_list()
    {
        using var console = Console(mine: false);

        Assert.Contains("2 conversations archived.", await PageAsync(console, "&did=archived&filed=2"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_link_of_the_list_keeps_the_agent_picked_and_the_order()
    {
        using var console = Console();

        console.Broker.ConversationPageSize = 1;
        console.Broker.Conversations.Add(Talk("tax-pricing", ["human-user@shop", "billing@devbox"]));

        var page = await PageAsync(console, "&participant=billing%40devbox&sort=name&showArchived=true");
        var body = page[page.IndexOf("class=\"conversations\"", StringComparison.Ordinal)..page.IndexOf("</section>", page.IndexOf("class=\"conversations\"", StringComparison.Ordinal), StringComparison.Ordinal)];
        var links = ListLinks().Matches(body).Select(m => m.Groups[1].Value).ToList();

        var show = Assert.Single(links, l => l.Contains("showAgentOnly=true", StringComparison.Ordinal));
        var older = Assert.Single(links, l => l.Contains("pageToken=", StringComparison.Ordinal));
        var byName = Assert.Single(links, l => l.Contains("sort=name", StringComparison.Ordinal) && l != show && l != older && !IsChip(body, l));

        foreach (var link in new[] { show, older, byName })
        {
            Assert.Contains("participant=billing@devbox", Uri.UnescapeDataString(link), StringComparison.Ordinal);
            Assert.Contains("showArchived=true", link, StringComparison.Ordinal);
            Assert.Contains("sort=name", link, StringComparison.Ordinal);
        }

        static bool IsChip(string body, string link) => body.Contains($"class=\"chip\" href=\"{link}\"", StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_act_on_a_row_leaves_the_list_as_it_was()
    {
        using var console = Console();
        using var client = console.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var page = await client.GetStringAsync(
            new Uri($"/Projects/Agents?project={RoadmapConsole.Project}&participant=orders%40devbox&showAgentOnly=true&sort=name", UriKind.Relative), Ct);

        var form = Regex.Match(page, """<form method="post"[^>]*class="row-act"[^>]*>(.*?)</form>""", RegexOptions.Singleline);
        var action = WebUtility.HtmlDecode(Regex.Match(form.Value, "action=\"([^\"]+)\"").Groups[1].Value);
        var fields = Regex.Matches(form.Value, """<input[^>]*name="([^"]+)"[^>]*value="([^"]*)""")
            .Select(m => new KeyValuePair<string, string>(m.Groups[1].Value, WebUtility.HtmlDecode(m.Groups[2].Value)));

        using var posted = new FormUrlEncodedContent(fields);
        using var response = await client.PostAsync(new Uri(action, UriKind.Relative), posted, Ct);
        var back = Uri.UnescapeDataString(response.Headers.Location!.ToString());

        Assert.Single(console.Broker.ArchiveAsked);
        Assert.Contains("participant=orders@devbox", back, StringComparison.Ordinal);
        Assert.Contains("showAgentOnly=True", back, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sort=name", back, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ending_several_goes_back_to_the_list_it_was_asked_from()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var list = await client.GetStringAsync(new Uri($"/Projects/Agents?project={RoadmapConsole.Project}{Looked}", UriKind.Relative), Ct);
        var bulk = Regex.Match(list, """<form id="bulk".*?</form>""", RegexOptions.Singleline).Value;

        // The list's own form, then the form of the page it opens, as a browser posts each.
        var asked = await PostedAsync(client, bulk, [new("ids", "c-ff339a783a70"), new("op", "end")]);
        AssertGoesBack(asked, "Cancel");

        var ended = await PostedAsync(
            client, Regex.Match(asked, """<form method="post".*?</form>""", RegexOptions.Singleline).Value, [new("Typed", "end")]);
        Assert.Contains("1 ended.", ended, StringComparison.Ordinal);
        AssertGoesBack(ended, "Back to");
    }

    [Fact]
    public async Task Destroying_one_goes_back_to_the_list_it_was_asked_from()
    {
        using var console = Console();
        using var client = console.CreateClient();

        var list = await client.GetStringAsync(new Uri($"/Projects/Agents?project={RoadmapConsole.Project}{Looked}", UriKind.Relative), Ct);
        var door = WebUtility.HtmlDecode(Regex.Match(list, """href="(/Conversations/Destroy[^"]*id=c-ff339a783a70[^"]*)""").Groups[1].Value);

        AssertGoesBack(await client.GetStringAsync(new Uri(door, UriKind.Relative), Ct), "Keep it");
    }

    [Fact]
    public async Task Destroying_finds_the_conversation_however_many_of_the_agents_own_are_newer()
    {
        // Added last and listed one to a page, so it is on the broker's last page.
        using var console = Console();
        using var client = console.CreateClient();

        console.Broker.ConversationPageSize = 1;
        console.Broker.Conversations.Add(Talk("mine-old", ["human-user@shop", "billing@devbox"]));

        var page = await client.GetStringAsync(
            new Uri($"/Conversations/Destroy?project={RoadmapConsole.Project}&id=mine-old", UriKind.Relative), Ct);

        Assert.DoesNotContain("There is no conversation called", page, StringComparison.Ordinal);
        Assert.Contains("Destroy it</button>", page, StringComparison.Ordinal);

        var none = await client.GetStringAsync(
            new Uri($"/Conversations/Destroy?project={RoadmapConsole.Project}&id=never-was", UriKind.Relative), Ct);

        Assert.Contains("There is no conversation called never-was", none, StringComparison.Ordinal);
    }

    private const string Looked = "&participant=orders%40devbox&showAgentOnly=true&showArchived=true&sort=name";

    private static async Task<string> PostedAsync(HttpClient client, string form, KeyValuePair<string, string>[] also)
    {
        var fields = Regex.Matches(form, """<input[^>]*name="([^"]+)"[^>]*value="([^"]*)""")
            .Select(m => new KeyValuePair<string, string>(m.Groups[1].Value, WebUtility.HtmlDecode(m.Groups[2].Value)));

        using var content = new FormUrlEncodedContent([.. fields, .. also]);
        using var response = await client.PostAsync(new Uri("/Projects/EndMany", UriKind.Relative), content, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return await response.Content.ReadAsStringAsync(Ct);
    }

    private static void AssertGoesBack(string page, string words)
    {
        var link = Regex.Match(page, $"""<a[^>]*href="(/Projects/Agents[^"]*participant=[^"]*)"[^>]*>{words}""");

        Assert.True(link.Success, $"no '{words}' link keeps the agent picked");

        var back = Uri.UnescapeDataString(WebUtility.HtmlDecode(link.Groups[1].Value));

        Assert.Contains("participant=orders@devbox", back, StringComparison.Ordinal);
        Assert.Contains("showAgentOnly=true", back, StringComparison.Ordinal);
        Assert.Contains("showArchived=true", back, StringComparison.Ordinal);
        Assert.Contains("sort=name", back, StringComparison.Ordinal);
    }
}
