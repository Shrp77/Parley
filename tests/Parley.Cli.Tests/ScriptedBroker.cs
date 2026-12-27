using System.Net;
using System.Net.Http.Headers;
using Google.Protobuf;
using Wire = Parley.Transport;

namespace Parley.Cli.Tests;

/// <summary>One project's broker, scripted over gRPC, for the commands that read and act across projects.</summary>
internal sealed class ScriptedBroker : HttpMessageHandler
{
    public Func<bool> Answering { get; init; } = () => true;

    public List<string> Asked { get; } = [];

    /// <summary>How many open exchanges wait on the first agent here.</summary>
    public int Owed { get; set; }

    public List<Wire.RegistryRow> Rows { get; } = [];

    public List<Wire.HostedAgent> Hosted { get; } = [];

    public List<string> Frozen { get; } = [];

    public List<string> Unfrozen { get; } = [];

    /// <summary>Every unfreeze asked for, whether or not there was a freeze to lift.</summary>
    public List<string> UnfreezesAsked { get; } = [];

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

    public bool KeptFrozen { get; private set; }

    public bool Down { get; set; }

    /// <summary>Whether it goes down on a freeze, having made it and said nothing.</summary>
    public bool LosesTheFreeze { get; set; }

    public bool ByHand { get; set; }

    public string Process { get; set; } = "stopping";

    public Wire.RegistryRow Add(string agent, bool running, bool frozen = false, string identity = "")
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
            FrozenUtc = frozen ? "2026-12-13T09:00:00.0000000Z" : string.Empty,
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
            "Freeze" => Freeze(Wire.FreezeRequest.Parser.ParseFrom(payload)),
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
            "Start" => Start(Wire.StartRequest.Parser.ParseFrom(payload)),
            "Stop" => Ask("stop", Wire.StopRequest.Parser.ParseFrom(payload).Agent),
            "Restart" => Ask("restart", Wire.StopRequest.Parser.ParseFrom(payload).Agent),
            "Unfreeze" => Unfreeze(Wire.AgentRequest.Parser.ParseFrom(payload)),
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

        return new Wire.StartReply { Changed = changed && NotSetUp is null, SetupProblem = NotSetUp };
    }

    private Wire.DidItReply Ask(string act, string agent)
    {
        Asked.Add($"{act} {agent}");

        return new Wire.DidItReply { Changed = !HoldsNoNode };
    }

    private Wire.FreezeReply Freeze(Wire.FreezeRequest asked)
    {
        var row = Rows.Single(r => r.Name == asked.Agent);
        var changed = row.FrozenUtc.Length == 0;
        row.FrozenUtc = "2026-12-13T09:00:00.0000000Z";
        Frozen.Add(asked.Agent);
        KeptFrozen |= asked.KeepFrozen;

        if (LosesTheFreeze)
        {
            Down = true;

            throw new HttpRequestException("The answer was lost.");
        }

        return new Wire.FreezeReply { Changed = changed, Process = Process };
    }

    private Wire.DidItReply Unfreeze(Wire.AgentRequest asked)
    {
        UnfreezesAsked.Add(asked.Agent);

        var row = Rows.SingleOrDefault(r => r.Name == asked.Agent && r.FrozenUtc.Length > 0);

        if (row is not null)
        {
            row.FrozenUtc = string.Empty;
            Unfrozen.Add(asked.Agent);
        }

        return new Wire.DidItReply { Changed = row is not null };
    }
}
