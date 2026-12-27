using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Google.Protobuf;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Parley.Client;
using Parley.Core;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>
/// A console with one project whose broker answers a conversation's export and the registry from a script that a
/// test can change between reads.
/// </summary>
/// <remarks>
/// Scripted for the reason <see cref="FilesConsole"/> gives: what is checked is what the page does with an answer,
/// and this project may not reference the broker that would give a real one. Changing the script between two reads
/// is the conversation moving on, which is the whole of what following is about.
/// </remarks>
public sealed class TranscriptConsole : WebApplicationFactory<Program>
{
    /// <summary>The project this console is configured for.</summary>
    public const string Project = "alpha";

    /// <summary>The broker's script.</summary>
    public ScriptedExport Broker { get; } = new();

    /// <inheritdoc/>
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<BrokerDirectory>();

            services.AddSingleton(_ => new BrokerDirectory(
                [new ProjectSettings(ProjectName.Create(Project), "alpha.db", "http://127.0.0.1:5405", null)],
                address => GrpcChannel.ForAddress(
                    address, new GrpcChannelOptions { HttpHandler = Broker, DisposeHttpClient = false })));
        });
    }
}

/// <summary>
/// The Operators service's export and registry, answered from a script at the HTTP layer the gRPC client sends
/// through. Anything else is <c>UNIMPLEMENTED</c>.
/// </summary>
public sealed class ScriptedExport : HttpMessageHandler
{
    private readonly Lock _lock = new();

    /// <summary>The messages every export returns.</summary>
    public List<Wire.Message> Messages { get; } = [];

    /// <summary>The exchanges every export returns.</summary>
    public List<Wire.ExchangeSnapshot> Exchanges { get; } = [];

    /// <summary>The wait-for graph every <c>DescribeWaiting</c> returns; empty unless a test needs one.</summary>
    public List<Wire.WaitingEdge> Edges { get; } = [];

    /// <summary>The registry rows every <c>DescribeRegistry</c> returns; empty unless a test needs the project's agents.</summary>
    public List<Wire.RegistryRow> Registry { get; } = [];

    /// <summary>The starts asked for.</summary>
    public List<Wire.StartRequest> Started { get; } = [];

    /// <summary>The stops and restarts asked for, by the operation's name. This broker does neither.</summary>
    public List<string> StopsAsked { get; } = [];

    /// <summary>What an agent's node says is wrong with its checkout when a start is asked, or null when it is set up.</summary>
    public Wire.SetupProblem? NotSetUp { get; set; }

    /// <summary>The moves of a repository asked for and cancelled, each <c>start</c> or <c>cancel</c> and the agent, and the stops and starts, which end one.</summary>
    public List<(string Act, string Agent)> RepositoryMoves { get; } = [];

    /// <summary>The folder a started move leaves.</summary>
    public string MovesFrom { get; set; } = "C:/src/billing";

    // As the broker does: the row says the move from its next reading on.
    private Wire.DidItReply RepositoryMove(string act, Wire.AgentRequest asked)
    {
        RepositoryMoves.Add((act, asked.Agent));

        var row = Registry.Single(one => one.Name == asked.Agent);
        row.Move = act == "start"
            ? new Wire.AgentMove { StartedUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture), From = MovesFrom, Step = Wire.MoveStep.Stopping }
            : null;

        return new Wire.DidItReply { Changed = true };
    }

    private Wire.StartReply Asked(Wire.StartRequest start)
    {
        Started.Add(start);

        return new Wire.StartReply { Changed = NotSetUp is null, SetupProblem = NotSetUp };
    }

    /// <summary>Spin-offs asked for.</summary>
    public List<Wire.SpinOffRequest> SpinOffs { get; } = [];

    /// <summary>Moves asked for.</summary>
    public List<Wire.MoveExchangesRequest> MovesAsked { get; } = [];

    /// <summary>What a move answers, when it should refuse.</summary>
    public string MoveRefusal { get; set; } = string.Empty;

    /// <summary>What a preview answers, when it should refuse.</summary>
    public string PreviewRefusal { get; set; } = string.Empty;

    /// <summary>Conversations every listing carries after <c>shared</c>.</summary>
    public List<Wire.ConversationSummary> AlsoListed { get; } = [];

    /// <summary>Split settled pairs every export carries.</summary>
    public List<Wire.SettledElsewhere> SettledElsewhere { get; } = [];

    /// <summary>What every export says an agent wrote in another conversation.</summary>
    public List<Wire.WroteElsewhere> WroteElsewhere { get; } = [];

    /// <summary>What agents read of the past, which the export carries for the person (SPEC.md §5.8).</summary>
    public List<Wire.HistoryReadRow> Reads { get; } = [];

    /// <summary>Every export asked for: the conversation, and whether only its summary was.</summary>
    public List<(string Conversation, bool LatestOnly)> ExportsAsked { get; } = [];

    /// <summary>Every listing of conversations asked for.</summary>
    public List<Wire.ListConversationsRequest> Listings { get; } = [];

    /// <summary>Whether a listing comes in two pages, the second holding another conversation.</summary>
    public bool TwoPages { get; set; }

    /// <summary>The files every listing of the conversation's files returns.</summary>
    public List<Wire.SharedFileView> Files { get; } = [];

    /// <summary>The move records every export carries.</summary>
    public List<Wire.MoveRecord> Moves { get; } = [];

    /// <summary>The parent every export and listed conversation names.</summary>
    public string Parent { get; set; } = string.Empty;

    /// <summary>The children every export names.</summary>
    public List<string> Children { get; } = [];

    /// <summary>Whether every export says the parent link came from a move.</summary>
    public bool ParentByMove { get; set; }

    /// <summary>What every export says was destroyed, when it should.</summary>
    public Wire.DestroyedConversation? Gone { get; set; }

    /// <summary>Why every previewed exchange was added, when the broker should say.</summary>
    public string PreviewAddedBecause { get; set; } = string.Empty;

    /// <summary>The end of the one operation's path that cannot reach the broker, when one should fail.</summary>
    public string FailsOn { get; set; } = string.Empty;

    /// <summary>What the broker says when it refuses <see cref="FailsOn"/>, or empty when that operation cannot reach it.</summary>
    public string RefusesWith { get; set; } = string.Empty;

    /// <summary>How many exports were asked for.</summary>
    public int Exports { get; private set; }

    /// <summary>Adds a Request from one agent to another, with its exchange open.</summary>
    /// <param name="id">The message and exchange identifier.</param>
    /// <param name="from">The sender.</param>
    /// <param name="to">The recipient.</param>
    /// <param name="ask">What the request asks, as the sender wrote it.</param>
    public void Request(long id, string from, string to, string ask)
    {
        lock (_lock)
        {
            Messages.Add(new Wire.Message
            {
                Id = id,
                ExchangeId = id,
                Type = Wire.MessageType.Request,
                From = from,
                To = to,
                ResponderModel = "test",
                PayloadJson = "{\"ask\":" + System.Text.Json.JsonSerializer.Serialize(ask) + "}",
                ConversationId = "shared",
                CreatedUtc = "2026-09-16T10:00:00Z"
            });

            Exchanges.Add(new Wire.ExchangeSnapshot
            {
                ExchangeId = id,
                State = Wire.ExchangeState.Open,
                OpenedUtc = "2026-09-16T10:00:00Z"
            });
        }
    }

    /// <summary>Adds a message carrying a payload exactly as given, for shapes a current build will not write.</summary>
    /// <param name="id">The message and exchange identifier.</param>
    /// <param name="from">The sender.</param>
    /// <param name="to">The recipient.</param>
    /// <param name="type">What kind of message it is.</param>
    /// <param name="payloadJson">The stored document, verbatim.</param>
    /// <remarks>
    /// <see cref="Request(long, string, string, string)"/> composes the payload, so it can only ever produce what
    /// this version writes — and the thing worth checking about a stored 0.5 or 0.6 message is precisely that this
    /// version did not write it.
    /// </remarks>
    public void Stored(long id, string from, string to, Wire.MessageType type, string payloadJson)
    {
        lock (_lock)
        {
            Messages.Add(new Wire.Message
            {
                Id = id,
                ExchangeId = id,
                Type = type,
                From = from,
                To = to,
                ResponderModel = "test",
                PayloadJson = payloadJson,
                ConversationId = "shared",
                CreatedUtc = "2026-09-16T10:00:00Z"
            });

            Exchanges.Add(new Wire.ExchangeSnapshot
            {
                ExchangeId = id,
                State = Wire.ExchangeState.Open,
                OpenedUtc = "2026-09-16T10:00:00Z"
            });
        }
    }

    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (FailsOn.Length > 0 && request.RequestUri!.AbsolutePath.EndsWith(FailsOn, StringComparison.Ordinal))
        {
            if (RefusesWith.Length > 0)
            {
                // A broker that answers and refuses, saying why: the client reads the status and its detail from trailers.
                var refused = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Version = HttpVersion.Version20,
                    RequestMessage = request,
                    Content = new ByteArrayContent([]),
                };
                refused.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");

                // 9 is FAILED_PRECONDITION; the message is percent-encoded, as the wire carries it.
                refused.TrailingHeaders.Add("grpc-status", "9");
                refused.TrailingHeaders.Add("grpc-message", Uri.EscapeDataString(RefusesWith));

                return refused;
            }

            throw new HttpRequestException("The scripted broker is down for this operation.");
        }

        var sent = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);

        IMessage? reply;

        if (request.RequestUri!.AbsolutePath is "/parley.v1.Operators/Stop" or "/parley.v1.Operators/Restart")
        {
            StopsAsked.Add(request.RequestUri.AbsolutePath);
        }

        lock (_lock)
        {
            reply = request.RequestUri!.AbsolutePath switch
            {
                "/parley.v1.Operators/Export" => Export(Wire.ExportRequest.Parser.ParseFrom(sent.AsSpan(5))),
                "/parley.v1.Operators/LocateExchange" => Located(Wire.LocateExchangeRequest.Parser.ParseFrom(sent.AsSpan(5))),
                "/parley.v1.Operators/DescribeRegistry" => Rows(),
                "/parley.v1.Operators/DescribeWaiting" => Waiting(),
                "/parley.v1.Operators/ListSharedFiles" => new Wire.FilesReply { Files = { Files }, TotalFiles = Files.Count },
                "/parley.v1.Operators/ListConversations" => Conversations(Wire.ListConversationsRequest.Parser.ParseFrom(sent.AsSpan(5))),
                "/parley.v1.Operators/PreviewMove" => Preview(Wire.PreviewMoveRequest.Parser.ParseFrom(sent.AsSpan(5))),
                "/parley.v1.Operators/MoveExchanges" => Moved(Wire.MoveExchangesRequest.Parser.ParseFrom(sent.AsSpan(5))),
                "/parley.v1.Operators/SpinOff" => Spun(Wire.SpinOffRequest.Parser.ParseFrom(sent.AsSpan(5))),
                "/parley.v1.Operators/Prune" => new Wire.PruneReply
                {
                    Removed = 2,
                    IdleSeconds = (long)TimeSpan.FromDays(3).TotalSeconds,
                    MaxAgeSeconds = (long)TimeSpan.FromDays(30).TotalSeconds
                },
                "/parley.v1.Operators/Start" => Asked(Wire.StartRequest.Parser.ParseFrom(sent.AsSpan(5))),
                "/parley.v1.Operators/StartMove" => RepositoryMove("start", Wire.AgentRequest.Parser.ParseFrom(sent.AsSpan(5))),
                "/parley.v1.Operators/CancelMove" => RepositoryMove("cancel", Wire.AgentRequest.Parser.ParseFrom(sent.AsSpan(5))),
                _ => null
            };
        }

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
            Content = new ByteArrayContent(framed)
        };

        response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");

        // 12 is UNIMPLEMENTED.
        response.TrailingHeaders.Add("grpc-status", (reply is null ? 12 : 0).ToString(CultureInfo.InvariantCulture));

        return response;
    }

    private Wire.RegistryReply Rows()
    {
        var reply = new Wire.RegistryReply();

        reply.Rows.AddRange(Registry);

        return reply;
    }

    private Wire.ListConversationsReply Conversations(Wire.ListConversationsRequest asked)
    {
        Listings.Add(asked);

        var reply = new Wire.ListConversationsReply();

        if (TwoPages && asked.PageToken.Length > 0)
        {
            reply.Conversations.Add(new Wire.ConversationSummary { ConversationId = "second-page", HasOpenExchange = true });

            return reply;
        }

        reply.NextPageToken = TwoPages ? "next" : string.Empty;
        var row = new Wire.ConversationSummary { ConversationId = "shared", HasOpenExchange = true, Parent = Parent };

        row.Participants.AddRange(Edges.SelectMany(e => new[] { e.Waiter, e.WaitedOn }).Distinct());
        reply.Conversations.Add(row);
        reply.Conversations.AddRange(AlsoListed);

        return reply;
    }

    private Wire.WaitingReply Waiting()
    {
        var reply = new Wire.WaitingReply();

        reply.Edges.AddRange(Edges);

        return reply;
    }

    private Wire.LocateExchangeReply Located(Wire.LocateExchangeRequest asked) =>
        new() { ConversationId = Messages.FirstOrDefault(m => m.ExchangeId == asked.ExchangeId)?.ConversationId ?? string.Empty };

    private Wire.ExportReply Export(Wire.ExportRequest asked)
    {
        Exports++;
        ExportsAsked.Add((asked.ConversationId, asked.LatestOnly));

        var reply = new Wire.ExportReply();

        reply.Messages.AddRange(Messages);
        reply.Exchanges.AddRange(Exchanges);
        reply.Moves.AddRange(Moves);
        reply.SettledElsewhere.AddRange(SettledElsewhere);
        reply.WroteElsewhere.AddRange(WroteElsewhere);
        reply.Reads.AddRange(Reads);
        reply.Parent = Parent;
        reply.ParentByMove = ParentByMove;
        reply.Children.AddRange(Children);

        if (Gone is not null)
        {
            reply.Destroyed = Gone;
            reply.Messages.Clear();
            reply.Exchanges.Clear();
        }

        return reply;
    }

    private Wire.PreviewMoveReply Preview(Wire.PreviewMoveRequest asked)
    {
        if (PreviewRefusal.Length > 0)
        {
            return new Wire.PreviewMoveReply { Refused = PreviewRefusal };
        }

        var reply = new Wire.PreviewMoveReply { FilesStaying = { "deck.md" } };

        reply.Exchanges.AddRange(asked.Exchanges.Select(id => new Wire.MovePreviewExchange
        {
            ExchangeId = id,
            Open = true,
            Requester = "orders@test",
            Receiver = "billing@test",
            Messages = 1,
            FirstWords = "the first words",
            AddedBecause = PreviewAddedBecause,
        }));

        return reply;
    }

    private Wire.MoveExchangesReply Moved(Wire.MoveExchangesRequest asked)
    {
        MovesAsked.Add(asked);

        return string.IsNullOrEmpty(MoveRefusal)
            ? new Wire.MoveExchangesReply { Exchanges = asked.Exchanges.Count, Messages = asked.Exchanges.Count }
            : new Wire.MoveExchangesReply { Refused = MoveRefusal };
    }

    private Wire.SpinOffReply Spun(Wire.SpinOffRequest asked)
    {
        SpinOffs.Add(asked);

        return new Wire.SpinOffReply();
    }
}
