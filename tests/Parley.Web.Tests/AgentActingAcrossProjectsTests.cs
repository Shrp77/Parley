using System.Globalization;
using Grpc.Net.Client;
using Parley.Client;
using Parley.Client.Views;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>That one act reaches the agents a person chose in every project that serves them, starts each once, and says what was not done.</summary>
/// <remarks>Several projects, each answered by a script of its own that records what it was asked.</remarks>
[Integration]
public sealed class AgentActingAcrossProjectsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Wire.RegistryRow Row(
        string role, bool stopped = false, bool works = false, int waiting = 0, Wire.AgentPresence presence = Wire.AgentPresence.Startable) => new()
        {
            Name = role + "@test",
            Adapter = "claude-code",
            Tier = Wire.AgentTier.Full,
            Status = Wire.AgentStatus.Active,
            Presence = works ? Wire.AgentPresence.Running : presence,
            TurnsReported = true,
            TurnRunningSinceUtc = works ? At(-12) : string.Empty,
            HeldUtc = stopped ? At(-1) : string.Empty,
            HeldFor = stopped ? Wire.HoldReason.Person : Wire.HoldReason.Unspecified,
            MessagesWaiting = waiting,
        };

    private static string At(int minutes) => DateTimeOffset.UtcNow.AddMinutes(minutes).ToString("O", CultureInfo.InvariantCulture);

    [Fact]
    public async Task A_stop_is_recorded_in_every_project_of_each_agent_and_in_no_other()
    {
        using var shop = new Deployment("alpha", "beta", "gamma");
        shop["alpha"].Registry.Add(Row("orders", works: true));
        shop["alpha"].Registry.Add(Row("billing"));
        shop["beta"].Registry.Add(Row("orders", works: true));
        shop["gamma"].Registry.Add(Row("shipping"));

        var done = await AgentActing.DoAsync(shop.Directory, AgentAct.Stop, ["orders@test", "billing@test"], "a test", cancellationToken: Ct);

        Assert.Equal(["billing@test", "orders@test"], shop["alpha"].Stopped.Select(asked => asked.Agent).Order(StringComparer.Ordinal));
        Assert.Equal("orders@test", Assert.Single(shop["beta"].Stopped).Agent);
        Assert.Empty(shop["gamma"].Stopped);
        Assert.All(shop["alpha"].Stopped, asked => Assert.False(asked.Now));
        Assert.True(done.Complete);
        Assert.Equal("Stopped billing. orders stops when its turn ends.", done.Says());
    }

    [Fact]
    public async Task Cutting_off_says_so_to_the_node_and_to_the_person()
    {
        using var shop = new Deployment("alpha");
        shop["alpha"].Registry.Add(Row("orders", works: true));

        var done = await AgentActing.DoAsync(shop.Directory, AgentAct.Stop, ["orders@test"], "a test", now: true, cancellationToken: Ct);

        Assert.True(Assert.Single(shop["alpha"].Stopped).Now);
        Assert.Equal("orders ends in about 10 seconds.", done.Says());
    }

    [Fact]
    public async Task A_start_ends_the_stop_everywhere_first_and_starts_the_agent_once_where_most_waits()
    {
        using var shop = new Deployment("alpha", "beta", "gamma");
        var order = new List<string>();
        shop["alpha"].Registry.Add(Row("orders", stopped: true));
        shop["beta"].Registry.Add(Row("orders", stopped: true, waiting: 2));
        shop["gamma"].Registry.Add(Row("orders"));

        foreach (var project in new[] { "alpha", "beta", "gamma" })
        {
            shop[project].Order = order;
        }

        var done = await AgentActing.DoAsync(shop.Directory, AgentAct.Start, ["orders@test"], "a test", cancellationToken: Ct);

        Assert.True(Assert.Single(shop["alpha"].Started).EndStopOnly);
        Assert.False(Assert.Single(shop["beta"].Started).EndStopOnly);
        Assert.Empty(shop["gamma"].Started);
        Assert.Equal(["end stop", "start"], order);
        Assert.Equal("Started orders.", done.Says());
    }

    [Fact]
    public async Task A_start_that_waits_for_memory_says_it_waits_its_turn()
    {
        using var shop = new Deployment("alpha");
        shop["alpha"].Registry.Add(Row("shipping", stopped: true));
        shop["alpha"].StartWaits = new Wire.MemoryWait { SinceUtc = At(0), FreeBytes = 1, NeedsBytes = 2 };

        var done = await AgentActing.DoAsync(shop.Directory, AgentAct.Start, ["shipping@test"], "a test", cancellationToken: Ct);

        Assert.Equal("shipping waits its turn, because memory is low.", done.Says());
        Assert.True(done.Any);
    }

    [Fact]
    public async Task A_project_that_does_not_let_go_keeps_the_agent_from_being_called_started()
    {
        using var shop = new Deployment("alpha", "beta");
        shop["alpha"].Registry.Add(Row("orders", stopped: true));
        shop["beta"].Registry.Add(Row("orders", stopped: true, waiting: 1));
        shop["alpha"].StartRefusal = "The broker started again meanwhile.";

        var done = await AgentActing.DoAsync(shop.Directory, AgentAct.Start, ["orders@test"], "a test", cancellationToken: Ct);

        Assert.False(done.Complete);
        Assert.Equal("orders was not started in alpha: The broker started again meanwhile.", done.Says());
    }

    [Fact]
    public async Task A_project_that_cannot_be_reached_is_said_since_a_stop_there_still_stands()
    {
        using var shop = new Deployment("alpha", "beta");
        shop["alpha"].Registry.Add(Row("orders", stopped: true));
        shop["beta"].FailsOn = "DescribeRegistry";

        var done = await AgentActing.DoAsync(shop.Directory, AgentAct.Start, ["orders@test"], "a test", cancellationToken: Ct);

        Assert.Equal(
            "Started orders. Beta could not be asked. An agent that is stopped there stays stopped until you press Start again.", done.Says());
        Assert.False(done.Complete);
    }

    [Fact]
    public async Task What_the_agents_do_when_the_act_arrives_decides_not_what_the_page_showed()
    {
        using var shop = new Deployment("alpha");
        shop["alpha"].Registry.Add(Row("orders", stopped: true));

        var done = await AgentActing.DoAsync(shop.Directory, AgentAct.Restart, ["orders@test", "gone@test"], "a test", cancellationToken: Ct);

        Assert.Empty(shop["alpha"].Restarted);
        Assert.False(done.Any);
        Assert.Equal("orders is stopped. Press Start for it. gone@test is in no project that could be read.", done.Says());
    }

    [Fact]
    public async Task Letting_them_carry_on_reaches_those_still_working_alone_and_ends_the_stop_elsewhere_first()
    {
        using var shop = new Deployment("alpha", "beta");
        var order = new List<string>();
        shop["alpha"].Registry.Add(Row("orders", stopped: true, works: true));
        shop["alpha"].Registry.Add(Row("billing", stopped: true));
        shop["beta"].Registry.Add(Row("orders", stopped: true, presence: Wire.AgentPresence.Running));
        shop["alpha"].Order = shop["beta"].Order = order;

        var done = await AgentActing.CarryOnAsync(shop.Directory, cancellationToken: Ct);

        Assert.Equal(["orders@test"], shop["alpha"].CarriedOn);
        Assert.Equal(["end stop", "carry on"], order);
        Assert.True(Assert.Single(shop["beta"].Started).EndStopOnly);
        Assert.Equal("orders carries on.", done.Says());
    }

    [Fact]
    public async Task Letting_one_carry_on_from_its_project_leaves_another_repositorys_agent_of_that_name_stopped()
    {
        using var shop = new Deployment("alpha", "beta");
        shop["alpha"].Registry.Add(Row("orders", stopped: true, works: true));
        shop["alpha"].Registry[0].Identity = "6f0c3a52-8f4e-4f7b-9d7a-0a1b2c3d4e52";
        shop["beta"].Registry.Add(Row("orders", stopped: true, works: true));
        shop["beta"].Registry[0].Identity = "6f0c3a52-8f4e-4f7b-9d7a-0a1b2c3d4e53";

        _ = await AgentActing.CarryOnAsync(shop.Directory, ["orders@test"], "alpha", Ct);

        Assert.Equal(["orders@test"], shop["alpha"].CarriedOn);
        Assert.Empty(shop["beta"].CarriedOn);
        Assert.Empty(shop["beta"].Started);
    }

    [Fact]
    public async Task One_that_ended_as_it_was_let_carry_on_stays_stopped_and_is_said_to()
    {
        using var shop = new Deployment("alpha");
        shop["alpha"].Registry.Add(Row("orders", stopped: true, works: true));
        shop["alpha"].EndedAlready = true;

        var done = await AgentActing.CarryOnAsync(shop.Directory, ["orders@test"], cancellationToken: Ct);

        Assert.Equal("orders had stopped already. Press Start for it.", done.Says());
    }

    [Fact]
    public async Task An_agent_is_its_repository_whatever_each_project_calls_it()
    {
        // Matched by name, a stop in one project once stopped an unrelated agent in another and missed the same one under another name
        // (SPEC.md §4.1.1; review, lens 2 run A on 5de89187).
        using var shop = new Deployment("alpha", "beta");
        shop["alpha"].Registry.Add(Known("inv", "6f0c3a52-8f4e-4f7b-9d7a-0a1b2c3d4e51"));
        shop["alpha"].Registry.Add(Known("orders", "6f0c3a52-8f4e-4f7b-9d7a-0a1b2c3d4e52"));
        shop["beta"].Registry.Add(Known("stock", "6f0c3a52-8f4e-4f7b-9d7a-0a1b2c3d4e51"));
        shop["beta"].Registry.Add(Known("orders", "6f0c3a52-8f4e-4f7b-9d7a-0a1b2c3d4e53"));

        _ = await AgentActing.DoAsync(shop.Directory, AgentAct.Stop, ["inv@test", "orders@test"], "a test", "alpha", cancellationToken: Ct);

        Assert.Equal(["inv@test", "orders@test"], shop["alpha"].Stopped.Select(asked => asked.Agent).Order(StringComparer.Ordinal));
        Assert.Equal(["stock@test"], shop["beta"].Stopped.Select(asked => asked.Agent));

        static Wire.RegistryRow Known(string role, string identity)
        {
            var row = Row(role);

            row.Identity = identity;

            return row;
        }
    }

    /// <summary>Several projects, each answered by a script of its own.</summary>
    internal sealed class Deployment : IDisposable
    {
        private readonly Dictionary<string, RoadmapBroker> _brokers = new(StringComparer.Ordinal);

        public Deployment(params string[] projects)
        {
            var settings = new List<ProjectSettings>();

            foreach (var (name, at) in projects.Select((name, at) => (name, at)))
            {
                var address = string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{5500 + at}");

                _brokers[address] = new RoadmapBroker();
                settings.Add(new ProjectSettings(ProjectName.Create(name), $"{name}.db", address, null));
            }

            // Nothing is dialled: every address is answered by its script, so the port is only a name.
            Directory = new BrokerDirectory(
                settings,
                address => GrpcChannel.ForAddress(
                    address, new GrpcChannelOptions { HttpHandler = _brokers[address], DisposeHttpClient = false }));
        }

        public BrokerDirectory Directory { get; }

        public RoadmapBroker this[string project] => _brokers[Directory.Find(project)!.Endpoint];

        public void Dispose()
        {
            Directory.Dispose();

            foreach (var broker in _brokers.Values)
            {
                broker.Dispose();
            }
        }
    }
}
