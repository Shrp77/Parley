using Parley.Client.Views;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>One press is one start, and a start that began no turn is said not to have worked (feature 059).</summary>
[Unit]
public sealed class StartsAskedTests
{
    private const string Billing = "billing@server-b";
    private static readonly DateTimeOffset Noon = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private readonly Clock _clock = new(Noon);

    [Fact]
    public void A_start_is_under_way_for_a_minute_then_did_not_work_then_is_forgotten()
    {
        var starts = new StartsAsked(_clock);

        Assert.NotNull(starts.TryBegin(Billing));
        Assert.Null(starts.TryBegin(Billing));
        Assert.Equal((Noon, null, null), starts.Of(Billing, Noon.AddHours(-1)));
        Assert.Equal((null, null, null), starts.Of("inventory@server-b", null));

        _clock.Now = Noon.AddMinutes(1);
        Assert.Equal((null, Noon, null), starts.Of(Billing, Noon.AddHours(-1)));
        Assert.NotNull(starts.TryBegin(Billing));
        Assert.Equal((Noon.AddMinutes(1), null, null), starts.Of(Billing, null));

        _clock.Now = Noon.AddHours(2);
        Assert.Equal((null, null, null), starts.Of(Billing, null));
    }

    [Fact]
    public void A_start_that_waited_for_memory_has_its_minute_from_when_it_last_waited()
    {
        var starts = new StartsAsked(_clock);

        Assert.NotNull(starts.TryBegin(Billing));
        _clock.Now = Noon.AddMinutes(30);
        starts.Waits(Billing);
        _clock.Now = Noon.AddMinutes(30).AddSeconds(40);

        Assert.Equal((Noon, null, null), starts.Of(Billing, null));
        Assert.Null(starts.TryBegin(Billing));

        // It began when the wait ended, not half an hour before.
        Assert.Equal(new StartEnded(Noon.AddMinutes(30), _clock.Now), starts.Of(Billing, _clock.Now).Ended);

        // Let through at once after it was asked: a press of its own.
        Assert.Equal(_clock.Now, starts.LetThrough(Billing));
        Assert.Equal((_clock.Now, null, null), starts.Of(Billing, null));
    }

    [Fact]
    public void A_turn_that_ended_since_is_said_with_both_times_and_may_be_asked_again()
    {
        var starts = new StartsAsked(_clock);

        Assert.NotNull(starts.TryBegin(Billing));
        _clock.Now = Noon.AddMinutes(5);

        Assert.Equal((null, null, new StartEnded(Noon, Noon.AddMinutes(2))), starts.Of(Billing, Noon.AddMinutes(2)));

        // At once, though less than a minute has passed since a start that ended quickly.
        Assert.NotNull(starts.TryBegin(Billing));
        _clock.Now = Noon.AddMinutes(5).AddSeconds(20);
        Assert.Equal((null, null, new StartEnded(Noon.AddMinutes(5), Noon.AddMinutes(5).AddSeconds(5))), starts.Of(Billing, Noon.AddMinutes(5).AddSeconds(5)));
        Assert.NotNull(starts.TryBegin(Billing));
    }

    [Fact]
    public void One_refused_did_not_work_at_once_and_may_be_asked_again()
    {
        var starts = new StartsAsked(_clock);

        Assert.NotNull(starts.TryBegin(Billing));
        starts.Refuse(Billing, Noon.AddMinutes(-2));
        Assert.Equal((Noon, null, null), starts.Of(Billing, null));
        starts.Refuse(Billing, Noon);

        Assert.Equal((null, Noon, null), starts.Of(Billing, null));
        Assert.NotNull(starts.TryBegin(Billing));
        Assert.Equal((Noon, null, null), starts.Of(Billing, null));
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
