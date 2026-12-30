using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Google.Protobuf;
using Grpc.Net.Client;
using Parley.Client;
using Parley.Core;
using Wire = Parley.Transport;

namespace Parley.Tests;

/// <summary>Several pretend projects that answer a search (feature 084), each in its own way.</summary>
/// <remarks>Linked into the tests of the client, the console and the terminal, so the three draw the same answers.</remarks>
internal sealed class FindBrokers : HttpMessageHandler
{
    private readonly Dictionary<string, Project> _projects = new(StringComparer.Ordinal);

    /// <summary>What one project does.</summary>
    internal sealed class Project
    {
        public List<Wire.FoundLine> Lines { get; } = [];

        public List<Wire.FoundConversation> Conversations { get; } = [];

        public List<string> Agents { get; } = [];

        /// <summary>The oldest message a first read came to, when it did not read them all; <see cref="Older"/> has the rest.</summary>
        public long NextBefore { get; set; }

        public string ReadBackTo { get; set; } = "";

        public List<Wire.FoundLine> Older { get; } = [];

        /// <summary>Holds its answer until this ends.</summary>
        public Task Until { get; set; } = Task.CompletedTask;

        /// <summary>Holds every other answer too, as a computer that takes a call and says nothing.</summary>
        public Task Silent { get; set; } = Task.CompletedTask;

        public bool Down { get; set; }

        public bool TooOld { get; set; }

        public List<Wire.FindRequest> Asked { get; } = [];
    }

    /// <summary>Every operation that was called, so a test can say that only reads were.</summary>
    public List<string> Called { get; } = [];

    public Project this[string name] => _projects.TryGetValue(name, out var project) ? project : _projects[name] = new Project();

    /// <summary>A directory of these projects.</summary>
    public BrokerDirectory Directory() => new(
        [.. _projects.Keys.Select(name => new ProjectSettings(ProjectName.Create(name), $"{name}.db", $"http://{name}.test:1", null))],
        endpoint => GrpcChannel.ForAddress(endpoint, new GrpcChannelOptions { HttpHandler = this }));

    /// <summary>A line of an exchange.</summary>
    public static Wire.FoundLine Line(
        long exchange,
        string conversation,
        string at,
        string words = "a few words",
        string from = "orders@devbox",
        string to = "billing@devbox",
        bool open = false,
        bool you = false,
        Wire.ExchangeOutcome outcome = Wire.ExchangeOutcome.Complete,
        long message = 0) => new()
        {
            ExchangeId = exchange,
            MessageId = message == 0 ? exchange * 10 : message,
            ConversationId = conversation,
            From = from,
            To = to,
            AtUtc = at,
            Snippet = words,
            State = open || you ? Wire.ExchangeState.Open : Wire.ExchangeState.Closed,
            Outcome = open || you ? Wire.ExchangeOutcome.Unspecified : outcome,
            WaitsOnPerson = you,
        };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var path = request.RequestUri!.AbsolutePath;
        var project = _projects[request.RequestUri.Host.Split('.')[0]];
        var sent = await request.Content!.ReadAsByteArrayAsync(cancellationToken);

        lock (Called)
        {
            Called.Add(path[(path.LastIndexOf('/') + 1)..]);
        }

        if (project.Down)
        {
            throw new HttpRequestException("Nothing listens there.", new System.Net.Sockets.SocketException(10061));
        }

        await project.Silent.WaitAsync(cancellationToken);

        IMessage? reply = path switch
        {
            "/parley.v1.Operators/Find" when !project.TooOld => await FindAsync(project, Wire.FindRequest.Parser.ParseFrom(sent.AsSpan(5)), cancellationToken),
            "/parley.v1.Operators/DescribeRegistry" => new Wire.RegistryReply { Rows = { project.Agents.Select(name => new Wire.RegistryRow { Name = name }) } },
            _ => null,
        };

        var bytes = reply?.ToByteArray() ?? [];
        var framed = new byte[reply is null ? 0 : 5 + bytes.Length];

        if (reply is not null)
        {
            BinaryPrimitives.WriteUInt32BigEndian(framed.AsSpan(1, 4), (uint)bytes.Length);
            bytes.CopyTo(framed, 5);
        }

        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Version = HttpVersion.Version20,
            RequestMessage = request,
            Content = new ByteArrayContent(framed),
        };

        response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");

        // 12 is UNIMPLEMENTED.
        response.TrailingHeaders.Add("grpc-status", (reply is null ? 12 : 0).ToString(CultureInfo.InvariantCulture));

        return response;
    }

    private static async Task<Wire.FindReply> FindAsync(Project project, Wire.FindRequest asked, CancellationToken cancellationToken)
    {
        lock (project.Asked)
        {
            project.Asked.Add(asked);
        }

        await project.Until.WaitAsync(cancellationToken);

        return asked.ExchangeId != 0
            ? new Wire.FindReply { Lines = { project.Lines.Where(line => line.ExchangeId == asked.ExchangeId) } }
            : asked.Before > 0
                ? new Wire.FindReply { Lines = { project.Older } }
                : new Wire.FindReply
                {
                    Lines = { project.Lines },
                    Conversations = { project.Conversations },
                    NextBefore = project.NextBefore,
                    ReadBackToUtc = project.ReadBackTo,
                };
    }
}
