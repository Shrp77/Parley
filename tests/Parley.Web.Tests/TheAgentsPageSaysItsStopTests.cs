using System.Globalization;
using System.Net;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>One agent's page says that the person stopped it, and offers the Start that ends it (feature 079, T013).</summary>
[Integration]
public sealed class TheAgentsPageSaysItsStopTests
{
    private const string Orders = "orders@test";
    private const string Page = "/Projects/Agent?project=" + RoadmapConsole.Project + "&agent=" + Orders;
    private const string StartButton = "data-act=\"start\"";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string At(int minutes) => DateTimeOffset.UtcNow.AddMinutes(minutes).ToString("O", CultureInfo.InvariantCulture);

    private static Wire.RegistryRow Row(bool works, Wire.HoldReason held, int waits = 0) => new()
    {
        Name = Orders,
        Adapter = "claude-code",
        Tier = Wire.AgentTier.Full,
        Status = Wire.AgentStatus.Active,
        Presence = works ? Wire.AgentPresence.Running : Wire.AgentPresence.Startable,
        TurnsReported = true,
        TurnRunningSinceUtc = works ? At(-12) : string.Empty,
        LastTurnEndedUtc = works ? string.Empty : At(-10),
        HeldUtc = held == Wire.HoldReason.Unspecified ? string.Empty : At(-1),
        HeldFor = held,
        MessagesWaiting = waits,
    };

    private static RoadmapConsole With(Wire.RegistryRow row)
    {
        var console = new RoadmapConsole();
        console.Broker.Registry.Add(row);

        return console;
    }

    private static async Task<string> GetAsync(RoadmapConsole console, string page)
    {
        using var client = console.CreateClient();

        return WebUtility.HtmlDecode(await client.GetStringAsync(new Uri(page, UriKind.Relative), Ct));
    }

    [Fact]
    public async Task A_stopped_agents_page_says_since_when_and_what_waits_and_puts_Start_before_Owns()
    {
        using var console = With(Row(works: false, Wire.HoldReason.Person, waits: 2));

        var said = await GetAsync(console, Page);

        // With its day when that is not today's, as a minute ago is not just after midnight.
        Assert.Matches("stopped by you (on [^.<]+ )?at [^.<]+[.] 2 messages wait for it[.]", said);

        var start = said.IndexOf(StartButton, StringComparison.Ordinal);
        Assert.True(start >= 0 && start < said.IndexOf("/Projects/Ownership?", start, StringComparison.Ordinal), "Start comes before Owns.");
        Assert.DoesNotContain("act=stop", said, StringComparison.Ordinal);
        Assert.DoesNotContain("act=restart", said, StringComparison.Ordinal);
        Assert.DoesNotContain("reeze", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_that_stops_when_its_turn_ends_can_carry_on_or_be_stopped_now_and_is_not_offered_a_start()
    {
        using var console = With(Row(works: true, Wire.HoldReason.Person));

        var said = await GetAsync(console, Page);

        Assert.Contains("Let it carry on", said, StringComparison.Ordinal);
        Assert.Matches("act=stop&agent=orders@test&within=[^\"]*cut=true", said);
        Assert.DoesNotContain(StartButton, said, StringComparison.Ordinal);
        Assert.DoesNotContain("act=restart", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_that_a_restart_of_Parley_holds_is_not_said_to_be_stopped_by_the_person()
    {
        using var console = With(Row(works: false, Wire.HoldReason.Restart));

        Assert.DoesNotContain("■ stopped by you", await GetAsync(console, Page), StringComparison.Ordinal);
    }
}
