using Parley.Client.Rendering;
using Xunit;

namespace Parley.Client.Tests;

/// <summary>What a person is told a stop or a restart came to (SPEC.md §11.1), in the words both surfaces say.</summary>
/// <remarks>
/// A restart of an agent that is not running changes nothing, and the sentence is the only place the person learns that
/// starting it is what they wanted. Nothing held that half: with it dropped, every test passed (review, lens 3).
/// </remarks>
[Unit]
public sealed class StoppingWordsTests
{
    [Fact]
    public void A_restart_of_an_agent_that_is_not_running_says_to_start_it_and_a_stop_does_not()
    {
        Assert.Equal(
            "Nothing was asked: orders@acme is not running, so start it instead.",
            StoppingWords.Outcome("orders@acme", restart: true, asked: false));
        Assert.Equal(
            "Nothing was asked: orders@acme is not running.",
            StoppingWords.Outcome("orders@acme", restart: false, asked: false));
    }

    [Fact]
    public void A_stop_and_a_restart_say_first_that_they_end_the_agent_in_every_project()
    {
        // One process serves every project the agent is in on its machine, so a person acting in one project stops the
        // others too, and is told before confirming (feature 034, T047a).
        Assert.Contains("every project it is in", StoppingWords.Stopping("billing@m1"), StringComparison.Ordinal);

        // Nothing runs, so nothing is said of a turn or of what a session learned.
        Assert.DoesNotContain("turn", StoppingWords.Stopping("billing@m1", onlyTakesBack: true), StringComparison.Ordinal);
        Assert.Contains("taken back", StoppingWords.Outcome("billing@m1", restart: false, asked: true, onlyTakesBack: true), StringComparison.Ordinal);
        Assert.Contains("every project it is in", StoppingWords.Restarting("billing@m1"), StringComparison.Ordinal);
        Assert.Contains("Agents registry afresh", StoppingWords.Restarting("billing@m1"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_kill_of_a_frozen_agent_never_says_new_work_starts_it_again()
    {
        // A freeze gates starting, so after the kill nothing starts it until it is unfrozen; the words said the next work would
        // (review, lens 3 run 2 on 6fde4ef3).
        Assert.DoesNotContain("The next work for it starts it again", StoppingWords.Killing("billing@m1", frozen: true), StringComparison.Ordinal);
        Assert.Contains("stays frozen", StoppingWords.Killing("billing@m1", frozen: true), StringComparison.Ordinal);
        Assert.Contains("The next work for it starts it again", StoppingWords.Killing("billing@m1"), StringComparison.Ordinal);
    }
}
