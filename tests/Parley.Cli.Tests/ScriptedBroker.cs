using System.Net;
using System.Net.Http.Headers;
using Google.Protobuf;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>One project's broker, scripted over gRPC, for the commands that read and act across projects.</summary>
internal sealed class ScriptedBroker : HttpMessageHandler
{
    private const string Since = "2026-12-13T09:00:00.0000000Z";

    public Func<bool> Answering { get; init; } = () => true;

    public List<string> Asked { get; } = [];

    /// <summary>How many open exchanges wait on the first agent here.</summary>
    public int Owed { get; set; }

    public List<Wire.RegistryRow> Rows { get; } = [];

    public List<Wire.HostedAgent> Hosted { get; } = [];

    /// <summary>Every agent a person stopped here.</summary>
    public List<string> Stopped { get; } = [];

    /// <summary>Every agent the safe restart held here, which is never a person's stop.</summary>
    public List<string> Holds { get; } = [];

    /// <summary>Every agent let go of by the safe restart that held it.</summary>
    public List<string> Released { get; } = [];

    /// <summary>Whether no node of the agent's machine is here to be asked anything.</summary>
    public bool HoldsNoNode { get; set; }

    /// <summary>Why it refuses to start anything, or null when it does not.</summary>
    public string? RefusesAStart { get; set; }

    /// <summary>What the agent's node says is wrong with its checkout when a start is asked, or null when it is set up.</summary>
    public Wire.SetupProblem? NotSetUp { get; set; }

    /// <summary>Which run of the broker the registry says answered.</summary>
    public string Run { get; set; } = "first";

    /// <summary>The run each start named.</summary>
    public List<string> StartedFrom { get; } = [];

    public bool Down { get; set; }

    /// <summary>Whether it goes down on a safe restart's hold, having made it and said nothing.</summary>
    public bool LosesTheHold { get; set; }

    public bool ByHand { get; set; }

    public string Process { get; set; } = "stopping";

    public Wire.RegistryRow Add(string agent, bool running, bool stopped = false, string identity = "")
    {
        var row = new Wire.RegistryRow
        {
            Name = agent,
            Adapter = "claude-code",
            Tier = Wire.AgentTier.Full,
            Status = Wire.AgentStatus.Active,
            Connected = running,
            Presence = running ? Wire.AgentPresence.Running : Wire.AgentPresence.Startable,
            Identity = identity,
            HeldUtc = stopped ? Since : string.Empty,
            HeldFor = stopped ? Wire.HoldReason.Person : Wire.HoldReason.Unspecified,
        };

        Rows.Add(row);

        return row;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Down || !(Answering() || ByHand))
        {
            throw new HttpRequestException("Nothing is listening.", new System.Net.Sockets.SocketException(10061));
        }

        var body = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
        var payload = body[5..];

        IMessage reply = request.RequestUri!.AbsolutePath.Split('/')[^1] switch
        {
            "Implements" => new Wire.ImplementsReply { ProtocolVersion = "0.26", BrokerVersion = "0.0.0", Hosted = { Hosted } },
            "DescribeRegistry" => new Wire.RegistryReply { Rows = { Rows }, BrokerRun = Run },
            "Hold" => Hold(Wire.AgentRequest.Parser.ParseFrom(payload).Agent),
            "Release" => Release(Wire.AgentRequest.Parser.ParseFrom(payload).Agent),
            "DescribeWaiting" => new Wire.WaitingReply
            {
                Edges =
                {
                    // One that waits on somebody else, which is nobody's here to count.
                    new Wire.WaitingEdge { Waiter = Rows[0].Name, WaitedOn = "person@pc", ExchangeId = 999 },
                    Enumerable.Range(1, Owed).Select(id => new Wire.WaitingEdge { Waiter = "person@pc", WaitedOn = Rows[0].Name, ExchangeId = id }),
                },
            },
            "Start" when Wire.StartRequest.Parser.ParseFrom(payload) is { Anyway: true } let => Ask("start-anyway", let.Agent),
            "Start" when Wire.StartRequest.Parser.ParseFrom(payload) is { EndStopOnly: true } ended => EndStop(ended.Agent),
            "Start" => Start(Wire.StartRequest.Parser.ParseFrom(payload)),
            "Stop" => Stop(Wire.StopRequest.Parser.ParseFrom(payload).Agent),
            "Restart" => Ask("restart", Wire.StopRequest.Parser.ParseFrom(payload).Agent),
            var other => throw new InvalidOperationException($"{other} is not something this command asks."),
        };

        var message = reply.ToByteArray();
        var content = new ByteArrayContent(
            [0, .. BitConverter.GetBytes(IPAddress.HostToNetworkOrder(message.Length)), .. message]);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");

        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Version = HttpVersion.Version20,
            RequestMessage = request,
            Content = content,
        };
        var refused = RefusesAStart is not null && request.RequestUri!.AbsolutePath.EndsWith("/Start", StringComparison.Ordinal);

        response.TrailingHeaders.Add("grpc-status", refused ? "9" : "0");

        if (refused)
        {
            response.TrailingHeaders.Add("grpc-message", RefusesAStart);
        }

        return response;
    }

    private Wire.StartReply Start(Wire.StartRequest asked)
    {
        StartedFrom.Add(asked.BrokerRun);

        var changed = Ask("start", asked.Agent).Changed;

        return new Wire.StartReply
        {
            Changed = changed && NotSetUp is null, SetupProblem = NotSetUp, NoLongerStopped = Lift(asked.Agent, Wire.HoldReason.Person),
        };
    }

    private Wire.StartReply EndStop(string agent)
    {
        Asked.Add($"end-stop {agent}");

        return new Wire.StartReply { NoLongerStopped = Lift(agent, Wire.HoldReason.Person) };
    }

    private Wire.StopReply Stop(string agent)
    {
        _ = Ask("stop", agent);
        Stopped.Add(agent);

        // With no node of its machine here it changes nothing, as for one that is not running.
        return HoldsNoNode
            ? new Wire.StopReply { Process = "no_node" }
            : new Wire.StopReply { Changed = Mark(agent, Wire.HoldReason.Person), Process = Process };
    }

    private Wire.DidItReply Ask(string act, string agent)
    {
        Asked.Add($"{act} {agent}");

        return new Wire.DidItReply { Changed = !HoldsNoNode };
    }

    private Wire.StopReply Hold(string agent)
    {
        var changed = Mark(agent, Wire.HoldReason.Restart);
        Holds.Add(agent);

        if (LosesTheHold)
        {
            Down = true;

            throw new HttpRequestException("The answer was lost.");
        }

        return new Wire.StopReply { Changed = changed, Process = Process };
    }

    private Wire.DidItReply Release(string agent)
    {
        var lifted = Lift(agent, Wire.HoldReason.Restart);

        if (lifted)
        {
            Released.Add(agent);
        }

        return new Wire.DidItReply { Changed = lifted };
    }

    // As the store does it: one already held keeps the reason it has.
    private bool Mark(string agent, Wire.HoldReason reason)
    {
        var row = Rows.Single(r => r.Name == agent);

        if (row.HeldUtc.Length > 0)
        {
            return false;
        }

        (row.HeldUtc, row.HeldFor) = (Since, reason);

        return true;
    }

    private bool Lift(string agent, Wire.HoldReason reason)
    {
        if (Rows.SingleOrDefault(r => r.Name == agent && r.HeldFor == reason) is not { } row)
        {
            return false;
        }

        (row.HeldUtc, row.HeldFor) = (string.Empty, Wire.HoldReason.Unspecified);

        return true;
    }
}
