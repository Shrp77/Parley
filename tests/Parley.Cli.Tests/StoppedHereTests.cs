using Parley.Core;
using Xunit;

namespace Parley.Cli.Tests;

/// <summary>That a node keeps an agent stopped while any broker it has reached says so, whatever became of that broker (SPEC.md §11.1).</summary>
[Unit]
public sealed class StoppedHereTests
{
    private static readonly AgentIdentity Orders = AgentIdentity.Mint();
    private static readonly AgentIdentity Billing = AgentIdentity.Mint();

    private readonly StoppedHere _here = new();

    [Fact]
    public void An_agent_is_stopped_in_each_project_whose_broker_last_said_so()
    {
        Assert.Empty(_here.In(Orders));

        _ = _here.Say("beta", [Orders]);
        _ = _here.Say("alpha", [Orders, Billing]);
        Assert.Equal(["alpha", "beta"], _here.In(Orders));
        Assert.Equal(["alpha"], _here.In(Billing));

        // The whole list each time: what it leaves out is not stopped there any more.
        _ = _here.Say("alpha", [Billing]);
        Assert.Equal(["beta"], _here.In(Orders));
    }

    [Fact]
    public void What_was_declined_is_wanted_again_only_when_the_last_project_lets_go()
    {
        _ = _here.Say("alpha", [Orders, Billing]);
        _ = _here.Say("beta", [Orders]);
        _ = _here.Declined(Orders, "alpha", () => Task.CompletedTask, TestContext.Current.CancellationToken, "alpha");

        Assert.Empty(_here.Say("alpha", []));
        Assert.Null(_here.TakeDeclined(Orders));

        Assert.Equal([Orders], _here.Say("beta", []));
        Assert.NotNull(_here.TakeDeclined(Orders));
        Assert.Null(_here.TakeDeclined(Orders));
    }

    [Fact]
    public async Task What_a_project_still_here_asked_is_made_though_the_last_to_ask_has_gone()
    {
        // Only the last was asked for again, by a loop that had ended, and every other project's went with it (review, round 3).
        using var gone = new CancellationTokenSource();
        var asked = new List<string>();

        _ = _here.Say("beta", [Orders]);
        _ = _here.Declined(Orders, "alpha", () => { asked.Add("alpha"); return Task.CompletedTask; }, TestContext.Current.CancellationToken, "beta");
        _ = _here.Declined(Orders, "gamma", () => { asked.Add("gamma"); return Task.CompletedTask; }, gone.Token, "beta");
        await gone.CancelAsync();

        Assert.Equal([Orders], _here.Say("beta", []));
        await _here.TakeDeclined(Orders)!();
        Assert.Equal(["alpha"], asked);
    }

    [Fact]
    public async Task The_word_of_a_project_no_longer_on_this_machine_goes_and_never_while_a_loop_brings_it()
    {
        // Nothing could end a stop recorded there, so the agent started nowhere until Parley did (review, round 4 lens 1).
        using var loop = new CancellationTokenSource();
        _here.Speaks("alpha", loop.Token);
        _ = _here.Say("alpha", [Orders]);
        _ = _here.Declined(Orders, "beta", () => Task.CompletedTask, TestContext.Current.CancellationToken, "alpha");

        Assert.Empty(_here.Forget("alpha"));
        Assert.Equal(["alpha"], _here.In(Orders));

        await loop.CancelAsync();
        Assert.Equal([Orders], _here.Forget("alpha"));
        Assert.Empty(_here.In(Orders));
    }

    [Fact]
    public void An_agent_that_moved_answers_to_the_place_it_is_at_and_one_left_behind_is_still_stopped()
    {
        const string Devbox = "http://127.0.0.1:19999";
        _ = _here.Say("alpha", [Orders, Billing], Devbox, [Orders, Billing]);
        _ = _here.Declined(Orders, "beta", () => Task.CompletedTask, TestContext.Current.CancellationToken, "alpha");

        // This machine's own alpha, which orders moved to, has stopped nobody.
        Assert.Equal([Orders], _here.Say("alpha", [], there: [Orders]));

        Assert.Empty(_here.In(Orders));
        Assert.Equal(["alpha"], _here.In(Billing));
    }

    [Fact]
    public async Task Each_place_of_a_project_goes_with_its_own_loop()
    {
        const string Devbox = "http://127.0.0.1:19999";
        using var own = new CancellationTokenSource();
        _here.Speaks("alpha", own.Token);
        _here.Speaks("alpha", TestContext.Current.CancellationToken, Devbox);
        _ = _here.Say("alpha", [Orders], there: [Orders]);
        _ = _here.Say("alpha", [Billing], Devbox, [Billing]);
        await own.CancelAsync();

        _ = _here.Forget("alpha");

        Assert.Empty(_here.In(Orders));
        Assert.Equal(["alpha"], _here.In(Billing));
    }

    [Fact]
    public void A_word_of_an_agent_that_is_in_the_project_nowhere_is_kept_and_touches_no_other_projects_start()
    {
        // It undid what another project had asked, or left it waiting for a word that counts for nothing (review, lens 2 round 14).
        const string Devbox = "http://127.0.0.1:19999";
        _ = _here.Say("beta", [Orders]);
        _ = _here.Declined(Orders, "alpha", () => Task.CompletedTask, TestContext.Current.CancellationToken, "beta");

        _ = _here.Say("zeta", [], Devbox, there: [], aside: [Orders]);
        Assert.Equal(["beta", "zeta"], _here.In(Orders));
        Assert.Equal([Orders], _here.Say("beta", []));
        Assert.NotNull(_here.TakeDeclined(Orders));

        // Its own place's word takes its place, as it does of any other.
        _ = _here.Say("zeta", [], there: [Orders]);
        Assert.Empty(_here.In(Orders));
    }

    [Fact]
    public void A_start_declined_for_a_word_kept_aside_waits_until_that_word_ends()
    {
        // It was asked again every two seconds, and declined each time (review, lens 2 round 15).
        var ct = TestContext.Current.CancellationToken;
        _ = _here.Say("alpha", [], there: [], aside: [Orders]);
        Assert.False(_here.Declined(Orders, "beta", () => Task.CompletedTask, ct, "alpha"));

        Assert.Empty(_here.Say("alpha", [], there: [], aside: [Orders]));
        Assert.Equal([Orders], _here.Say("alpha", [], there: [Orders]));
        Assert.NotNull(_here.TakeDeclined(Orders));

        _ = _here.Say("alpha", [], there: [], aside: [Orders]);
        Assert.False(_here.Declined(Orders, "beta", () => Task.CompletedTask, ct, "alpha"));
        Assert.Equal([Orders], _here.Forget("alpha"));

        // Or until the agent is in the project at another place, which that word then says nothing of (review, lens 1 on efe4fde8).
        _ = _here.Say("alpha", [], there: [], aside: [Orders]);
        Assert.False(_here.Declined(Orders, "beta", () => Task.CompletedTask, ct, "alpha"));
        Assert.Equal([Orders], _here.Say("alpha", [], "http://127.0.0.1:19999", there: [Orders]));
    }

    [Fact]
    public void This_machines_own_project_goes_without_what_another_place_of_the_name_said()
    {
        // The loop for the address had ended while the own project was there, and its word went with it (review, lens 1 round 26).
        _ = _here.Say("alpha", [Orders], there: [Orders]);
        _ = _here.Say("alpha", [Billing], "http://127.0.0.1:19999", [Billing]);

        _ = _here.Forget("alpha", ownOnly: true);
        Assert.Empty(_here.In(Orders));
        Assert.Equal(["alpha"], _here.In(Billing));

        _ = _here.Forget("alpha");
        Assert.Empty(_here.In(Billing));
    }

    [Theory]
    [InlineData("alpha", false, true)]
    [InlineData("beta", false, false)] // retired in beta alone: what alpha asked for is still wanted
    [InlineData("beta", true, true)] // somebody opened it, which is open in every project
    public void What_was_declined_goes_when_it_is_not_wanted_any_more(string project, bool whoeverAsked, bool gone)
    {
        _ = _here.Say("alpha", [Orders]);
        _ = _here.Declined(Orders, "alpha", () => Task.CompletedTask, TestContext.Current.CancellationToken, "alpha");

        Assert.Equal(gone, _here.ForgetDeclined(Orders, project, whoeverAsked));

        _ = _here.Say("alpha", []);
        Assert.Equal(gone, _here.TakeDeclined(Orders) is null);
    }

    [Fact]
    public void One_declined_as_the_last_stop_ended_is_said_to_need_asking_again()
    {
        // The end of the stop found nothing kept, so nothing asked for it (review, round 2 lens 2 on 4ab24880).
        _ = _here.Say("alpha", [Orders]);
        Assert.False(_here.Declined(Orders, "beta", () => Task.CompletedTask, TestContext.Current.CancellationToken, "alpha"));

        _ = _here.Say("alpha", []);
        Assert.True(_here.Declined(Orders, "beta", () => Task.CompletedTask, TestContext.Current.CancellationToken, "alpha"));

        // Also while another broker keeps a word about it that counts for nothing: the start was lost (review, lens 2 on efe4fde8).
        _ = _here.Say("zeta", [], "http://127.0.0.1:19999", there: [], aside: [Orders]);
        Assert.True(_here.Declined(Orders, "beta", () => Task.CompletedTask, TestContext.Current.CancellationToken, "alpha"));
    }

    [Fact]
    public void What_one_project_asked_stays_when_another_no_longer_wants_its_own()
    {
        _ = _here.Say("alpha", [Orders]);
        _ = _here.Declined(Orders, "alpha", () => Task.CompletedTask, TestContext.Current.CancellationToken, "alpha");
        _ = _here.Declined(Orders, "gamma", () => Task.CompletedTask, TestContext.Current.CancellationToken, "alpha");

        Assert.True(_here.ForgetDeclined(Orders, "gamma", whoeverAsked: false));
        Assert.True(_here.Keeps(Orders, "alpha"));
        Assert.False(_here.Keeps(Orders, "gamma"));

        _ = _here.Say("alpha", []);
        Assert.NotNull(_here.TakeDeclined(Orders));
        Assert.False(_here.Keeps(Orders, "alpha"));
    }

    [Fact]
    public void One_declined_for_a_project_the_agent_is_then_taken_out_of_is_asked_again_once()
    {
        // The stop counts no more there, and nothing else would ask for the start (review, round 2 lens 1 on 023e8ca2).
        _ = _here.Say("beta", [Orders]);
        _ = _here.Declined(Orders, "alpha", () => Task.CompletedTask, TestContext.Current.CancellationToken, "beta");

        Assert.Equal([Orders], _here.Say("beta", [], there: [], aside: [Orders]));
        Assert.Empty(_here.Say("beta", [], there: [], aside: [Orders]));
    }

    [Fact]
    public void A_new_stop_undoes_what_was_declined_before_it()
    {
        _ = _here.Say("alpha", [Orders]);
        _ = _here.Declined(Orders, "alpha", () => Task.CompletedTask, TestContext.Current.CancellationToken, "alpha");

        // Told again of the same stop, as at every join: nothing is undone.
        _ = _here.Say("alpha", [Orders]);
        Assert.Equal([Orders], _here.Say("alpha", []));

        _ = _here.Say("beta", [Orders]);
        Assert.Empty(_here.Say("beta", []));
        Assert.Null(_here.TakeDeclined(Orders));
    }
}
