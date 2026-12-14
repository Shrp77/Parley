using Parley.Core;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>One press is one start, and a start that began no turn is said not to have worked (feature 059).</summary>
[Unit]
public sealed class StartsAskedTests
{
    private static readonly AgentName Billing = AgentName.Create("billing@server-b");
    private static readonly DateTimeOffset Noon = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private readonly Clock _clock = new(Noon);

    [Fact]
    public void A_start_is_under_way_for_a_minute_then_did_not_work_then_is_forgotten()
    {
        var starts = new StartsAsked(_clock);

        Assert.True(starts.TryBegin("alpha", Billing));
        Assert.False(starts.TryBegin("alpha", Billing));
        Assert.Equal((Noon, null), starts.Of("alpha", Billing, Noon.AddHours(-1)));
        Assert.Equal((null, null), starts.Of("beta", Billing, null));

        _clock.Now = Noon.AddMinutes(1);
        Assert.Equal((null, Noon), starts.Of("alpha", Billing, Noon.AddHours(-1)));
        Assert.True(starts.TryBegin("alpha", Billing));
        Assert.Equal((Noon.AddMinutes(1), null), starts.Of("alpha", Billing, null));

        _clock.Now = Noon.AddHours(2);
        Assert.Equal((null, null), starts.Of("alpha", Billing, null));
    }

    [Fact]
    public void A_turn_that_ended_since_means_the_start_worked()
    {
        var starts = new StartsAsked(_clock);

        Assert.True(starts.TryBegin("alpha", Billing));
        _clock.Now = Noon.AddMinutes(5);

        Assert.Equal((null, null), starts.Of("alpha", Billing, Noon.AddMinutes(2)));
    }

    [Fact]
    public void One_refused_did_not_work_at_once_and_may_be_asked_again()
    {
        var starts = new StartsAsked(_clock);

        Assert.True(starts.TryBegin("alpha", Billing));
        starts.Refuse("alpha", Billing);

        Assert.Equal((null, Noon), starts.Of("alpha", Billing, null));
        Assert.True(starts.TryBegin("alpha", Billing));
        Assert.Equal((Noon, null), starts.Of("alpha", Billing, null));
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
