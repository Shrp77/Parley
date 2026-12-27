using Parley.Client.Seating;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Client.Tests;

/// <summary>That the person is told what became of every receiver the broker reports on (SPEC.md §5).</summary>
/// <remarks>
/// A stopped receiver fell to "was not reported", put out of the way as if it would answer unaided: the broker had said
/// stopped, and nothing answers until the person starts it (review, lens 3 run B on 5de89187).
/// </remarks>
[Unit]
public sealed class EveryWakeOutcomeIsSaidTests
{
    private static AgentName Orders => AgentName.Create("orders@test");

    public static TheoryData<Wire.WakeOutcome> EveryOutcome =>
        new(Enum.GetValues<Wire.WakeOutcome>().Where(outcome => outcome != Wire.WakeOutcome.Unspecified));

    [Theory]
    [MemberData(nameof(EveryOutcome))]
    public void Every_outcome_the_broker_gives_is_said_and_not_called_unreported(Wire.WakeOutcome outcome)
    {
        Assert.NotEqual(SeatVoice.Waking(Wire.WakeOutcome.Unspecified, Orders), SeatVoice.Waking(outcome, Orders));
    }

    [Fact]
    public void A_stopped_receiver_is_said_to_be_stopped_and_kept_in_front_of_the_person()
    {
        var said = SeatVoice.Waking(Wire.WakeOutcome.Stopped, Orders);

        Assert.Contains("is stopped", said, StringComparison.Ordinal);
        Assert.Contains("once you start it", said, StringComparison.Ordinal);
        Assert.False(SeatVoice.GoesOnUnaided("Sent. " + said));
    }

    [Fact]
    public void One_left_running_is_said_to_be_ended_with_kill_since_every_surface_refuses_to_stop_it()
    {
        // It said "unless you stop it first" (review, round 2 lens 3 on 4ab24880).
        var said = SeatVoice.Waking(Wire.WakeOutcome.LeftRunning, Orders);

        Assert.Contains("Kill process", said, StringComparison.Ordinal);
        Assert.DoesNotContain("stop it", said, StringComparison.Ordinal);
    }

    [Fact]
    public void A_receiver_being_moved_is_said_to_be_and_not_to_wait_for_a_start_that_would_end_the_move()
    {
        var said = SeatVoice.Waking(Wire.WakeOutcome.BeingMoved, Orders);

        Assert.Contains("its repository is moved", said, StringComparison.Ordinal);
        Assert.DoesNotContain("freeze", said, StringComparison.Ordinal);
        Assert.False(SeatVoice.GoesOnUnaided("Sent. " + said));
    }

    [Fact]
    public void A_receiver_held_while_Parley_restarts_is_not_said_to_be_stopped()
    {
        foreach (var said in (string[])[SeatVoice.Waking(Wire.WakeOutcome.Restarting, Orders), SeatVoice.Reached(Wire.WakeOutcome.Restarting)])
        {
            Assert.Contains("once Parley is back", said, StringComparison.Ordinal);
            Assert.DoesNotContain("stopped", said, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void A_request_to_everybody_counts_the_receivers_stopped()
    {
        // The count was added with the words for a stop (0.64.39) and no test read it: with it removed, a broadcast to two stopped
        // agents said nothing of them (review, lens 3 run C on 81b6a1a7).
        var said = SeatVoice.Reported(
            3,
            3,
            stopped: false,
            new Dictionary<Wire.WakeOutcome, int> { [Wire.WakeOutcome.Started] = 1, [Wire.WakeOutcome.Stopped] = 2 },
            [],
            []);

        Assert.Contains("2 stopped by you, reading it once you start them", said, StringComparison.Ordinal);
    }
}
