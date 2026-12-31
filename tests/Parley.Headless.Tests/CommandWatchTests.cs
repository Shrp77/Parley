using Xunit;

namespace Parley.Headless.Tests;

/// <summary>A command is found among what an agent's process starts, and what it and all it started took is told (feature 081).</summary>
/// <remarks>The processes and the looks are the test's own.</remarks>
[Unit]
public sealed class CommandWatchTests
{
    private const int Agent = 10;
    private const long Megabyte = 1L << 20;

    private readonly List<ListedProcess> _runs = [new(1, 0, "init"), new(Agent, 1, "agent"), new(11, Agent, "server")];
    private readonly Dictionary<int, long> _reserved = [];

    private CommandWatch Begin()
    {
        var watch = new CommandWatch(() => [.. _runs], id => _runs.Any(one => one.Id == id) ? _reserved.GetValueOrDefault(id) : 0);
        Assert.True(watch.Begin(Agent));

        return watch;
    }

    private void Start(int id, int parent, long megabytes = 1)
    {
        _runs.Add(new ListedProcess(id, parent, "program"));
        _reserved[id] = megabytes * Megabyte;
    }

    private void End(int id) => _ = _runs.RemoveAll(one => one.Id == id);

    private static bool Look(CommandWatch watch) => watch.Look([]);

    [Fact]
    public void The_most_it_and_all_it_started_took_together_is_told_once_it_ended()
    {
        _reserved[11] = 900 * Megabyte;
        var watch = Begin();
        Assert.True(Look(watch));
        Assert.Equal(0, watch.Taken);

        Start(20, Agent, 5);
        Start(21, 20, 300);
        Assert.True(Look(watch));
        Assert.Equal(305 * Megabyte, watch.Taken);

        Start(22, 21, 400);
        Assert.True(Look(watch));
        End(22);
        Assert.True(Look(watch));
        Assert.Equal(305 * Megabyte, watch.Taken);

        End(21);
        End(20);
        Assert.False(Look(watch));
        Assert.Equal(705 * Megabyte, watch.Most);

        // Nothing of it is still to come.
        Assert.Equal(long.MaxValue, watch.Taken);
    }

    [Fact]
    public void What_a_shell_started_still_counts_when_the_program_between_them_has_ended()
    {
        var watch = Begin();
        Start(20, Agent);
        Start(21, 20);
        Start(22, 21, 500);
        Assert.True(Look(watch));

        End(21);
        Assert.True(Look(watch));
        Assert.Equal(501 * Megabyte, watch.Taken);
    }

    [Fact]
    public void A_hook_that_comes_and_goes_first_is_not_the_command()
    {
        var watch = Begin();
        Start(15, Agent, 50);
        Assert.True(Look(watch));
        End(15);

        Start(20, Agent, 700);
        Assert.True(Look(watch));
        Assert.True(Look(watch));
        End(20);
        Assert.False(Look(watch));
        Assert.Equal(700 * Megabyte, watch.Most);
    }

    [Fact]
    public void Of_two_that_stay_nothing_is_learnt_and_the_guess_still_stands()
    {
        var watch = Begin();
        Start(20, Agent, 700);
        Start(30, Agent, 100);

        for (var i = 1; i < CommandWatch.LooksToAppear; i++)
        {
            Assert.True(Look(watch));
        }

        Assert.False(Look(watch));
        Assert.Equal((0, 0), (watch.Most, watch.Taken));
    }

    [Fact]
    public void What_another_running_command_starts_is_not_taken_for_this_one()
    {
        Start(12, Agent);
        var watch = Begin();

        Start(13, 12, 3000);
        Assert.True(Look(watch));
        Assert.Equal(0, watch.Command);

        Start(20, Agent, 500);
        Assert.True(Look(watch));
        Assert.Equal(20, watch.Command);
    }

    [Fact]
    public void An_agent_that_a_shell_started_is_the_one_whose_commands_are_measured()
    {
        _runs.Clear();

        // Windows puts a console's own process under a shell that was started with no window, as a node starts one.
        _runs.AddRange([new(Agent, 1, "cmd.exe"), new(9, Agent, "conhost.exe"), new(11, Agent, "node.exe"), new(12, 11, "server.exe")]);
        var watch = Begin();

        Start(20, 11, 500);
        Assert.True(Look(watch));
        Assert.Equal(20, watch.Command);
    }

    [Fact]
    public void What_ran_long_before_is_never_counted_though_its_parents_id_is_the_commands_now()
    {
        // Started by a process 20 that ended long ago.
        Start(50, 20, 9000);
        Start(51, 50, 500);
        var watch = Begin();

        Start(20, Agent, 700);
        Start(21, 20, 100);
        Assert.True(Look(watch));
        Assert.True(Look(watch));

        Assert.Equal(800 * Megabyte, watch.Taken);
    }

    [Fact]
    public void While_two_wait_for_their_commands_neither_takes_one_that_may_be_the_others()
    {
        var watch = Begin();
        Start(20, Agent, 700);
        Assert.True(watch.Look([0]));
        Assert.Equal(0, watch.Command);

        // Nor once the other has given up, nor what it started since.
        Start(21, 20, 100);
        Assert.True(watch.Look([]));
        Assert.Equal(0, watch.Command);

        Start(30, Agent, 200);
        Assert.True(watch.Look([]));
        Assert.Equal(30, watch.Command);
    }

    [Fact]
    public void One_that_another_watch_has_is_left_to_it()
    {
        var watch = Begin();
        Start(20, Agent, 700);
        Start(30, Agent, 100);

        Assert.True(watch.Look([20]));
        Assert.Equal(30, watch.Command);
    }

    [Fact]
    public void A_command_that_never_came_or_ended_at_once_teaches_nothing()
    {
        var watch = Begin();
        Start(20, Agent, 700);
        Assert.True(Look(watch));
        End(20);

        for (var i = 1; i < CommandWatch.LooksToAppear; i++)
        {
            Assert.True(Look(watch));
        }

        Assert.False(Look(watch));
        Assert.Equal((0, 0), (watch.Most, watch.Taken));
        Assert.False(new CommandWatch(() => null, _ => 0).Begin(Agent));
        Assert.False(new CommandWatch(() => _runs, _ => 0).Begin(0));
    }
}
