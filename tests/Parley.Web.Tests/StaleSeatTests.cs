using System.Text.RegularExpressions;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>
/// That the frame says <i>Not connected</i> when nothing holds the person's seat, and says nothing while something does.
/// </summary>
/// <remarks>
/// Being connected is the normal case and has no sign (feature 080). Not being connected is said in words with an icon, as
/// what is true now: a stream is open, or none is.
/// </remarks>
[Integration]
public sealed class StaleSeatTests
{
    private const string Shown = "<span class=\"not-connected\" role=\"status\" data-not-connected><span><svg";
    private const string Hidden = "<span class=\"not-connected\" role=\"status\" data-not-connected><span hidden=\"hidden\"><svg";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/Inbox")]
    [InlineData("/Notifications")]
    [InlineData("/Projects/Agents?project=" + DeadBrokerConsole.Project)]
    [InlineData("/Conversations/Detail?project=" + DeadBrokerConsole.Project + "&id=shared")]
    public async Task With_nothing_held_every_page_says_it_is_not_connected(string path)
    {
        // DeadBrokerConsole points at a port nothing listens on, so no seat can be taken — the state a restarted or
        // unreachable broker leaves a console in.
        using var console = new DeadBrokerConsole();
        using var client = console.CreateStubbornClient();

        var body = await client.GetStringAsync(new Uri(path, UriKind.Relative), Ct);

        Assert.Single(Regex.Matches(body, Regex.Escape(Shown), RegexOptions.None, TimeSpan.FromSeconds(2)));
        Assert.DoesNotContain("human-user</a>", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_home_page_asks_first_and_shows_it_by_the_answer()
    {
        // It is drawn before any broker is asked, so it says nothing it does not know yet.
        using var console = new DeadBrokerConsole();
        using var client = console.CreateStubbornClient();

        var body = await client.GetStringAsync(new Uri("/", UriKind.Relative), Ct);
        var said = await client.GetStringAsync(new Uri("/?handler=Presence", UriKind.Relative), Ct);

        Assert.Contains(Hidden, body, StringComparison.Ordinal);
        Assert.Contains("\"connected\":false", said, StringComparison.Ordinal);
        Assert.Contains("if (off) { off.hidden = said.connected; }", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Connected_has_no_sign_at_all()
    {
        using var console = new RoadmapConsole();
        console.Broker.Seats = true;
        console.Broker.Registry.Add(new Parley.Transport.RegistryRow
        {
            Name = "human-user@" + RoadmapConsole.Project,
            Adapter = "parley-console",
            Tier = Parley.Transport.AgentTier.Full,
            Status = Parley.Transport.AgentStatus.Active,
        });

        using var client = console.CreateClient();

        var body = await client.GetStringAsync(new Uri($"/Conversations/Detail?project={RoadmapConsole.Project}&id=shared", UriKind.Relative), Ct);
        var said = await client.GetStringAsync(new Uri("/?handler=Presence", UriKind.Relative), Ct);

        Assert.Contains("<header class=\"in-conversation\">", body, StringComparison.Ordinal);
        Assert.DoesNotContain("data-not-connected", body, StringComparison.Ordinal);
        Assert.Contains("\"connected\":true", said, StringComparison.Ordinal);
    }
}
