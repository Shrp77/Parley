using Grpc.Net.Client;
using Parley.Client;
using Parley.Client.Views;
using Parley.Core;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>
/// The console's banners while Claude cannot take turns, and the short line once one goes (feature 049, FR-005, FR-008).
/// </summary>
[Unit]
public sealed class RunnerBannersTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    private static RunnerHold Hold(string machine, params string[] agents) =>
        new(machine, RunnerProblemKind.SignedOut, [.. agents.Select(agent => new HeldAgent(agent, 1, [new ActIn("shop", agent)]))], Start, null, "");

    private static readonly IReadOnlySet<string> None = new HashSet<string>(StringComparer.Ordinal);

    private static IReadOnlySet<string> Working(params string[] agents) => agents.Select(agent => RunnerBanners.Working("shop", agent)).ToHashSet(StringComparer.Ordinal);

    private static void Take(RunnerBanners banners, IReadOnlyList<WorkHold> holds, IReadOnlySet<string> working, string? unread = null) =>
        banners.Take(new RunnerRead(holds, working, Complete: unread is null) { Unread = unread is null ? [] : [unread], Listed = ["shop", "warehouse"] });

    private static (RunnerBanners Banners, Clock Clock) Made()
    {
        var clock = new Clock(Start);
        var directory = new BrokerDirectory(
            [new ProjectSettings(ProjectName.Create("shop"), string.Empty, "http://127.0.0.1:1", null)],
            _ => GrpcChannel.ForAddress("http://127.0.0.1:1"));

        return (new RunnerBanners(directory, clock), clock);
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    [Fact]
    public async Task A_banner_that_goes_is_said_to_have_gone_for_a_short_while_then_nothing_is_said()
    {
        var (banners, clock) = Made();

        Take(banners, [Hold("devbox", "billing@devbox", "orders@devbox")], None);

        var (holds, cleared) = await banners.NowAsync(wait: false, CancellationToken.None);
        Assert.Single(holds);
        Assert.Empty(cleared);

        clock.Advance(TimeSpan.FromSeconds(30));
        Take(banners, [], Working("billing@devbox", "orders@devbox"));

        (holds, cleared) = await banners.NowAsync(wait: false, CancellationToken.None);
        Assert.Empty(holds);
        Assert.Equal(
            "Signed in on devbox. billing and orders were restarted and are collecting their 2 messages.",
            Assert.Single(cleared).Was.Done());

        clock.Advance(RunnerBanners.SaidFor);

        (_, cleared) = await banners.NowAsync(wait: false, CancellationToken.None);
        Assert.Empty(cleared);
    }

    [Fact]
    public async Task A_read_that_left_a_project_out_keeps_the_banner_rather_than_saying_it_went()
    {
        var (banners, _) = Made();

        Take(banners, [Hold("devbox", "billing@devbox")], None);
        Take(banners, [], None, unread: "shop");

        var (holds, cleared) = await banners.NowAsync(wait: false, CancellationToken.None);

        Assert.Equal("SignedOut@devbox", Assert.Single(holds).Key);
        Assert.Empty(cleared);
    }

    [Fact]
    public async Task A_banner_goes_though_another_project_could_not_be_read()
    {
        // Review, lenses 1 and 3 run 5 on 026b427e: it stayed for as long as any project could not be read.
        var (banners, _) = Made();

        Take(banners, [Hold("devbox", "billing@devbox")], None);
        Take(banners, [], Working("billing@devbox"), unread: "warehouse");

        var (holds, cleared) = await banners.NowAsync(wait: false, CancellationToken.None);

        Assert.Empty(holds);
        Assert.Single(cleared);
    }

    [Fact]
    public async Task A_banner_that_comes_back_is_no_longer_said_to_have_gone()
    {
        var (banners, _) = Made();

        Take(banners, [Hold("devbox", "billing@devbox")], None);
        Take(banners, [], Working("billing@devbox"));
        Take(banners, [Hold("devbox", "billing@devbox")], None);

        var (holds, cleared) = await banners.NowAsync(wait: false, CancellationToken.None);

        Assert.Single(holds);
        Assert.Empty(cleared);
    }

    [Fact]
    public async Task A_banner_that_goes_while_its_agents_are_not_working_is_not_said_to_have_restarted_them()
    {
        var (banners, _) = Made();

        // billing was stopped by the person, so it is not working; orders signed in and works again.
        Take(banners, [Hold("devbox", "billing@devbox", "orders@devbox")], None);
        Take(banners, [], Working("orders@devbox"));

        var (_, cleared) = await banners.NowAsync(wait: false, CancellationToken.None);

        Assert.Equal(
            "Signed in on devbox. orders was restarted and is collecting the 1 message waiting.",
            Assert.Single(cleared).Was.Done());

        // And with nobody working again (a stop, a node that went, a reason that changed), nothing is said at all.
        Take(banners, [Hold("laptop", "inventory@laptop")], None);
        Take(banners, [], None);

        (_, cleared) = await banners.NowAsync(wait: false, CancellationToken.None);

        Assert.DoesNotContain(cleared, line => line.Was.Machine == "laptop");
    }
}
