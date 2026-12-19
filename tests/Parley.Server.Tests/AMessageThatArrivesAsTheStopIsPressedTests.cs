using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Server.Tests;

/// <summary>
/// That a message whose wake crosses a person's Stop is not left unread with nothing coming (SPEC.md §10.2 <c>stop</c>:
/// "the next work for it starts it again").
/// </summary>
/// <remarks>
/// <para>
/// A stop forgets the turns asked before it. It once did so after its node had been asked, so the note of a turn that
/// reached the node behind the stop could be forgotten with the rest: the turn went to a process the stop ended, nothing
/// held it as lost, and the sender had been told the agent was running (review, lens 1 on 0.64.9: 11 lost in 30,000 over
/// the wire, and most of the crossings when the two are released together). The forgetting now comes before the asking.
/// </para>
/// <para>
/// <b>Many agents released on one barrier, because it is a race.</b> About a third of the pairs land as a stop and then a
/// turn. Every one of those must be followed by a start once the process has gone, and a test that saw none of them has
/// tested nothing, so it says so. It is a race, so a pass narrows the odds of the fault returning unseen and does not
/// close them.
/// </para>
/// </remarks>
[Integration]
public sealed class AMessageThatArrivesAsTheStopIsPressedTests
{
    private const string Here = "m1";
    private const int Agents = 40;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_turn_that_reached_the_node_behind_the_stop_is_followed_by_a_start()
    {
        var roles = Enumerable.Range(0, Agents).Select(i => $"worker{i}").ToArray();
        var names = roles.Select(role => $"{role}@{Here}").ToArray();

        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, roles, Ct, reportsTurns: true);
        await using var docs = await AttachedClient.AttachAsync(broker, $"docs@{Here}", cancellationToken: Ct);

        var sessions = new List<AttachedClient>();
        var read = new Read { Upto = node.Commands.Count };

        try
        {
            foreach (var (name, at) in names.Select((name, at) => (name, at)))
            {
                _ = await node.Nodes.ReportLaunchAsync(
                    new Wire.LaunchReport { Machine = Here, Agent = name, Token = "t-" + name }, cancellationToken: Ct);

                sessions.Add(await AttachedClient.AttachAsync(broker, name, cancellationToken: Ct, launchToken: "t-" + name));

                // Mail that stays uncollected, and its wake's claim let go, so the wake in the race below is asked afresh.
                var sent = await docs.Client.RequestAsync(
                    Requests.Open($"docs@{Here}", name, "waiting", "c" + at.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    cancellationToken: Ct);

                Assert.True(Assert.Single(sent.Outcomes).Ok);
                broker.Runtime.Collected(AgentName.Create(name));
            }

            // The turn each of those messages asked for.
            var before = await DrainAsync(node, expected: Agents, read);

            Assert.All(names, name => Assert.Equal(["Turn"], before.GetValueOrDefault(name, [])));

            // The stop and the wake, released together for each agent. On threads of their own: this many blocked on a barrier
            // would wait for the pool to grow, a thread a second, and the pairs would no longer leave together.
            using var barrier = new Barrier(2 * Agents);

            // Each wake leaves a little later than the one before, from none to a few milliseconds, so that whatever the
            // machine's speed some cross their stop part-way through it and some arrive behind it.
            var racing = names.SelectMany((name, at) => new[]
            {
                new Thread(() =>
                {
                    barrier.SignalAndWait(Patience);
                    _ = broker.Runtime.RequestStop(AgentName.Create(name), restart: false, "raced");
                }),
                new Thread(() =>
                {
                    barrier.SignalAndWait(Patience);

                    var held = System.Diagnostics.Stopwatch.StartNew();

                    while (held.Elapsed < TimeSpan.FromMicroseconds(at * 100))
                    {
                        Thread.SpinWait(20);
                    }

                    _ = broker.Runtime.RequestAttentionForMail(AgentName.Create(name), "raced");
                }),
            }).ToList();

            racing.ForEach(thread => thread.Start());
            racing.ForEach(thread => Assert.True(thread.Join(Patience), "a racing thread did not finish"));

            var raced = await DrainAsync(node, expected: 2 * Agents, read);

            // The processes go, together: forty closed one after another is most of a minute.
            await Task.WhenAll(sessions.Select(session => session.DisposeAsync().AsTask()));

            sessions.Clear();

            foreach (var name in names)
            {
                await broker.WaitUntilDetachedAsync(name, Patience);
            }

            var behind = names.Where(name => raced.GetValueOrDefault(name, []) is ["Stop", "Turn"]).ToList();

            var after = await DrainAsync(node, expected: behind.Count, read);

            Assert.True(behind.Count > 0, $"no wake reached the node behind its stop in {Agents} pairs, so nothing was tested");

            Assert.All(behind, name => Assert.Equal(["Start"], after.GetValueOrDefault(name, [])));

            // And nobody is started twice. A turn that reached the node ahead of the stop may be followed by a start too: its
            // note may have been written after the stop's clearing, and its mail is still uncollected, so the broker cannot
            // know the turn was taken.
            Assert.All(names, name => Assert.True(after.GetValueOrDefault(name, []).Count <= 1, $"{name} was started more than once"));
        }
        finally
        {
            foreach (var session in sessions)
            {
                await session.DisposeAsync();
            }
        }
    }

    // An agent launched and not attached, as one whose repository was moved while it works: the node undoes a start the stop came
    // after, and says nothing of it to the project that asked for the stop.
    [Fact]
    public async Task A_start_that_reached_the_node_ahead_of_the_stop_is_not_still_taken_as_coming()
    {
        const int Rounds = 2000;
        var agent = AgentName.Create($"worker@{Here}");

        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["worker"], Ct, reportsTurns: true);
        _ = await node.Nodes.ReportLaunchAsync(
            new Wire.LaunchReport { Machine = Here, Agent = agent.Value, Token = "t-1" }, cancellationToken: Ct);

        var read = new Read { Upto = node.Commands.Count };
        var coming = new List<bool>();

        // Every second phase ends a round, once both have asked.
        using var barrier = new Barrier(2, phase =>
        {
            if (phase.CurrentPhaseNumber % 2 == 1)
            {
                coming.Add(broker.Runtime.AttentionPending(agent));
                broker.Runtime.Collected(agent);
            }
        });

        // One side holds back in a few rounds, so that both orders are seen even where one processor runs the two in turn.
        void Race(int holdsBackAt, Action ask)
        {
            for (var round = 0; round < Rounds; round++)
            {
                if (!barrier.SignalAndWait(Patience))
                {
                    return;
                }

                if (round % 100 == holdsBackAt)
                {
                    Thread.Sleep(1);
                }

                ask();

                if (!barrier.SignalAndWait(Patience))
                {
                    return;
                }
            }
        }

        var racing = new List<Thread>
        {
            new(() => Race(25, () => _ = broker.Runtime.RequestStop(agent, restart: false, "raced"))),
            new(() => Race(75, () => _ = broker.Runtime.RequestAttentionForMail(agent, "raced"))),
        };

        racing.ForEach(thread => thread.Start());
        racing.ForEach(thread => Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "a racing thread did not finish"));

        var asked = (await DrainAsync(node, expected: 2 * Rounds, read)).GetValueOrDefault(agent.Value, []);

        Assert.Equal((Rounds, 2 * Rounds), (coming.Count, asked.Count));

        var last = Enumerable.Range(0, Rounds).Select(round => asked[(2 * round) + 1]).ToList();

        Assert.True(last.Distinct().Count() == 2, "the two never crossed, so nothing was tested");
        Assert.Equal(0, Enumerable.Range(0, Rounds).Count(round => coming[round] != (last[round] == "Start")));
    }

    // The node makes a start asked after a stop, so one that reached it behind a freeze's stop would give a frozen agent a turn.
    [Fact]
    public async Task No_start_reaches_the_node_behind_the_stop_of_a_freeze()
    {
        const int Rounds = 10000;
        var agent = AgentName.Create($"worker@{Here}");

        await using var broker = await LoopbackBroker.StartAsync(Ct);
        await using var node = await JoinedNodeClient.JoinAsync(broker, Here, ["worker"], Ct, reportsTurns: true);
        _ = await node.Nodes.ReportLaunchAsync(
            new Wire.LaunchReport { Machine = Here, Agent = agent.Value, Token = "t-1" }, cancellationToken: Ct);

        var before = node.Commands.Count;

        using var barrier = new Barrier(2, phase =>
        {
            if (phase.CurrentPhaseNumber % 2 == 1)
            {
                broker.Runtime.MarkFrozen(agent, frozen: false);
                broker.Runtime.Collected(agent);
            }
        });

        void Race(Action<string> ask)
        {
            for (var round = 0; round < Rounds; round++)
            {
                if (!barrier.SignalAndWait(Patience))
                {
                    return;
                }

                ask(round.ToString(System.Globalization.CultureInfo.InvariantCulture));

                if (!barrier.SignalAndWait(Patience))
                {
                    return;
                }
            }
        }

        var racing = new List<Thread>
        {
            new(() => Race(round =>
            {
                broker.Runtime.MarkFrozen(agent, frozen: true);
                _ = broker.Runtime.RequestStop(agent, restart: false, round, freeze: true);
            })),
            new(() => Race(round => _ = broker.Runtime.RequestAttentionForMail(agent, round))),
        };

        racing.ForEach(thread => thread.Start());
        racing.ForEach(thread => Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "a racing thread did not finish"));

        _ = await DrainAsync(node, expected: Rounds, new Read { Upto = before });

        var stopped = new HashSet<string>(StringComparer.Ordinal);
        var behind = 0;

        foreach (var command in node.Commands.Skip(before))
        {
            if (command.Stop is { } stop)
            {
                _ = stopped.Add(stop.Because);
            }
            else if (command.Start is { } start && stopped.Contains(start.Because))
            {
                behind++;
            }
        }

        Assert.Equal(Rounds, stopped.Count);
        Assert.Equal(0, behind);
    }

    /// <summary>Reads what has reached the node since the last reading, once as many as expected have come and none follows.</summary>
    private static async Task<Dictionary<string, List<string>>> DrainAsync(JoinedNodeClient node, int expected, Read read)
    {
        var deadline = DateTime.UtcNow + Patience;

        // Until they are all in, then once more after a pause that finds nothing new.
        while (node.Commands.Count - read.Upto < expected && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20, Ct);
        }

        int count;

        do
        {
            count = node.Commands.Count;
            await Task.Delay(500, Ct);
        }
        while (node.Commands.Count != count);

        var commands = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var command in node.Commands.Skip(read.Upto))
        {
            var (agent, kind) = command.CommandCase switch
            {
                Wire.NodeCommand.CommandOneofCase.Start => (command.Start.Agent, "Start"),
                Wire.NodeCommand.CommandOneofCase.Turn => (command.Turn.Agent, "Turn"),
                Wire.NodeCommand.CommandOneofCase.Stop => (command.Stop.Agent, "Stop"),
                _ => (string.Empty, command.CommandCase.ToString()),
            };

            if (!commands.TryGetValue(agent, out var list))
            {
                commands[agent] = list = [];
            }

            list.Add(kind);
        }

        read.Upto = count;

        return commands;
    }

    /// <summary>How far into the node's commands a test has read.</summary>
    private sealed class Read
    {
        /// <summary>Gets or sets how many commands have been read.</summary>
        public int Upto { get; set; }
    }
}
