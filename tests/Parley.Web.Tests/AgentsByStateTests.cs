using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>The agents are one flat list of rows, by state or A to Z, and a folded legend says what each badge means.</summary>
/// <remarks>
/// Feature 042 grouped them into sections by state; the owner asked in exchange #91 for every agent to be a row with a box,
/// so by state is now an order and nothing more. The choice is in the address, so it works with no script and the page's
/// own refresh, which asks for the lines with the same address, keeps it.
/// </remarks>
[Integration]
public sealed class AgentsByStateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/?tab=agents&handler=AgentTable")]
    [InlineData("/?tab=agents&by=name&handler=AgentTable")]
    public async Task Either_order_is_one_flat_list_with_a_box_on_each_row(string path)
    {
        var lines = await LinesAsync(path);

        Assert.DoesNotContain("data-state-group", lines, StringComparison.Ordinal);
        Assert.DoesNotContain("state-group", lines, StringComparison.Ordinal);
        Assert.Contains("data-agent=\"orders@beta\"", lines, StringComparison.Ordinal);
        Assert.Contains("name=\"agent\" value=\"orders@beta\" form=\"agent-pick\"", lines, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_page_offers_both_orders_and_a_folded_legend_of_every_badge()
    {
        var page = await LinesAsync("/?tab=agents");

        Assert.Contains(">By state</a>", page, StringComparison.Ordinal);
        Assert.Contains("by=name\">A–Z</a>", page.Replace("&amp;", "&", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("<details class=\"view-card state-legend\">", page, StringComparison.Ordinal);
        Assert.Contains("<summary>What the badges mean</summary>", page, StringComparison.Ordinal);

        foreach (var (_, means) in Parley.Web.Pages.Shared.AgentStateMark.Legend)
        {
            Assert.Contains(means, page, StringComparison.Ordinal);
        }
    }

    private static async Task<string> LinesAsync(string path)
    {
        using var console = new TranscriptConsole();
        console.Broker.Registry.Add(
            new Wire.RegistryRow { Name = "orders@beta", Adapter = "claude-code", Tier = Wire.AgentTier.Full, Status = Wire.AgentStatus.Active });
        using var client = console.CreateClient();

        return await client.GetStringAsync(new Uri(path, UriKind.Relative), Ct);
    }
}
