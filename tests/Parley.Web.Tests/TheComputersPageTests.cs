using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Parley.Client;
using Parley.Client.Views;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>
/// The Computers page says how the memory of each computer stands, what waits for it and whose it is, and never more than was read
/// (feature 081, SPEC.md §11.6).
/// </summary>
[Integration]
public sealed partial class TheComputersPageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task It_opens_on_the_computer_where_work_waits_and_offers_the_others()
    {
        using var console = new MemoryConsole();
        var page = await PageAsync(console, "/Computers");

        Assert.Contains("Memory on devbox", page, StringComparison.Ordinal);
        Assert.Contains("Shared by catalogue and storefront", page, StringComparison.Ordinal);
        Assert.Matches("aria-current=\"page\"><b>devbox</b><span>Windows, 2 waiting</span>", page);
        Assert.Contains("<b>buildbox</b><span>Linux, room for new work</span>", page, StringComparison.Ordinal);
        Assert.Contains("<b>laptop</b><span>not connected</span>", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Work_of_each_project_is_named_though_a_node_tells_a_project_only_of_its_own()
    {
        using var console = new MemoryConsole();
        var page = await PageAsync(console, "/Computers");

        Assert.Contains("<a href=\"/Projects/Agent?project=catalogue&amp;agent=billing%40devbox\">billing</a> in catalogue", page, StringComparison.Ordinal);
        Assert.Contains("<a href=\"/Projects/Agent?project=storefront&amp;agent=orders%40devbox\">orders</a> in storefront", page, StringComparison.Ordinal);
        Assert.Contains("/Projects/Act?project=storefront&amp;action=start-anyway&amp;subject=orders%40devbox", page, StringComparison.Ordinal);
        Assert.True(page.IndexOf(">billing</a> in", StringComparison.Ordinal) < page.IndexOf(">orders</a> in", StringComparison.Ordinal));
    }

    [Fact]
    public async Task With_one_projects_broker_down_its_work_is_still_counted_and_the_page_says_what_may_be_missing()
    {
        using var console = new MemoryConsole { Down = MemoryConsole.Catalogue };
        var page = await PageAsync(console, "/Computers");

        Assert.Contains("catalogue could not be read", page, StringComparison.Ordinal);
        Assert.Contains("2 pieces of work wait.", page, StringComparison.Ordinal);
        Assert.Contains("Work of a project this console does not know", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_computer_that_is_not_connected_has_no_amounts_and_no_graph()
    {
        using var console = new MemoryConsole();
        var page = await PageAsync(console, "/Computers?name=laptop");

        Assert.Contains("laptop is not connected, so its memory can’t be read.", page, StringComparison.Ordinal);
        Assert.DoesNotContain("left for new work", page, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"mem-chart\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_computer_has_no_boxes_to_choose_from()
    {
        using var console = new MemoryConsole();
        console.Agents[MemoryConsole.Catalogue] = ["billing@devbox"];

        Assert.DoesNotContain("class=\"mem-pick\"", await PageAsync(console, "/Computers"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(long.MaxValue, int.MaxValue, "9999-12-31T23:59:59.9999999Z")]
    [InlineData(long.MinValue, int.MinValue, "0001-01-01T00:00:00.0000000Z")]
    [InlineData(long.MaxValue, int.MaxValue, null)]
    [InlineData(long.MinValue, int.MinValue, null)]
    public async Task Whatever_a_node_says_the_page_is_drawn(long bytes, int count, string? when)
    {
        using var console = new MemoryConsole();
        var said = console.Reports[(MemoryConsole.Catalogue, "buildbox")];
        said.LimitBytes = said.LeftBytes = said.SetAsideBytes = said.RamBytes = said.AvailableBytes = bytes;
        said.HoldBelowBytes = said.ReleaseAtBytes = said.GuessBytes = bytes;
        said.RunsNeeded = count;
        said.Points.Add(new Wire.MemoryPoint { AtUtc = when ?? said.AtUtc, LeftBytes = bytes, AvailableBytes = bytes });
        said.Kinds.Add(new Wire.MemoryKind { Kind = "go\u202Etest", Repository = new string('o', 5000), SetsAsideBytes = bytes, Runs = count });
        said.Holders.Add(new Wire.MemoryHolder { Program = "one", Processes = count, Bytes = bytes });
        said.Holders.Add(new Wire.MemoryHolder { Program = "two", Processes = count, Bytes = bytes });
        said.AtUtc = when ?? said.AtUtc;

        var page = await PageAsync(console, "/Computers?name=buildbox");

        Assert.Contains("Memory on buildbox", page, StringComparison.Ordinal);
        Assert.DoesNotContain("\u202E", page, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('o', 201), page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Forget_asks_that_computer_to_forget_that_kind_in_that_repository_and_comes_back_to_it()
    {
        using var console = new MemoryConsole();
        using var client = console.CreateClient();
        var page = await client.GetStringAsync(new Uri("/Computers?name=devbox&range=day", UriKind.Relative), Ct);
        var action = WebUtility.HtmlDecode(Form().Match(page).Groups[1].Value);

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token().Match(page).Groups[1].Value,
            ["computer"] = "devbox",
            ["learnt"] = "orders|dotnet test",
        });
        using var response = await client.PostAsync(new Uri(action, UriKind.Relative), form, Ct);
        var after = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));

        var forgot = Assert.Single(console.Forgot);
        Assert.Equal(("devbox", "orders", "dotnet test"), (forgot.Machine, forgot.Repository, forgot.Kind));
        Assert.Equal("/Computers?name=devbox&range=day", response.RequestMessage!.RequestUri!.PathAndQuery);
        Assert.Contains("devbox forgot what dotnet test takes in orders.", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_each_project_was_told_of_its_own_repositories_is_put_together_and_forgotten_where_it_is_known()
    {
        using var console = new MemoryConsole();
        _ = console.Reports[(MemoryConsole.Storefront, "devbox")].Kinds.Remove(
            console.Reports[(MemoryConsole.Storefront, "devbox")].Kinds.Single(kind => kind.Repository == "billing"));
        _ = console.Reports[(MemoryConsole.Catalogue, "devbox")].Kinds.Remove(
            console.Reports[(MemoryConsole.Catalogue, "devbox")].Kinds.Single(kind => kind.Repository == "orders"));

        using var services = console.CreateClient();
        var directory = console.Services.GetRequiredService<BrokerDirectory>();
        var (all, _) = await Computers.ReadMemoryAsync(directory, TimeSpan.FromHours(1), Ct);
        var kinds = all.Single(one => one.Name == "devbox").Report!.Kinds;

        Assert.Equal(["orders", "billing"], kinds.Select(kind => kind.Repository));
        
        foreach (var kind in kinds)
        {
            Assert.Contains(" forgot what ", await Computers.ForgetKindAsync(directory, "devbox", kind, Ct), StringComparison.Ordinal);
        }

        Assert.Equal(2, console.Forgot.Count);

        // The project that has the repository is silent, and the other one's no says nothing of it.
        _ = console.Reports.Remove((MemoryConsole.Catalogue, "devbox"));
        Assert.StartsWith("devbox forgot nothing. It may", await Computers.ForgetKindAsync(directory, "devbox", kinds[1], Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_menu_has_it_on_a_phones_bar_outside_a_project_and_under_more_inside_one()
    {
        using var console = new MemoryConsole();

        Assert.Matches("<a href=\"/Computers\" title=\"Computers\" aria-current=\"page\" class=\"bar\">", await PageAsync(console, "/Computers"));

        var inside = await PageAsync(console, "/Projects/Health?project=storefront");
        var more = inside[inside.IndexOf("rail-more-list", StringComparison.Ordinal)..];

        Assert.Contains("<a href=\"/Computers\">", more, StringComparison.Ordinal);
    }

    [GeneratedRegex("<form id=\"mem-forget\"[^>]* action=\"([^\"]+)\"")]
    private static partial Regex Form();

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    private static async Task<string> PageAsync(MemoryConsole console, string path)
    {
        using var client = console.CreateClient();
        var page = await client.GetStringAsync(new Uri(path, UriKind.Relative), Ct);

        // Only what a letter outside ASCII was written as; the marks of the markup stay as they are.
        return page.Replace("&#x2019;", "’", StringComparison.Ordinal);
    }
}
