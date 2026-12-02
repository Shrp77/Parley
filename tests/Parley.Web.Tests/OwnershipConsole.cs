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
/// A console whose broker answers the registry with one agent, and records an accepted line.
/// </summary>
/// <remarks>
/// <para>
/// <b>The only ownership fixture here whose broker answers, and that is why it exists.</b> The three tests
/// beside it in <see cref="AskingWhatItOwnsTests"/> are all run against a broker that does not listen, on
/// purpose: each asserts a guard applied before anything is sent. What no such test can reach is the write
/// itself, which needs a workspace out of a registry — and 020's quickstart walk found a defect living in
/// exactly that gap, the console asking for the unnamed launch key on a machine where every repository
/// since 009 is enrolled under <c>parley-&lt;project&gt;</c>.
/// </para>
/// <para>
/// <b>It follows a root of its own</b>, a temporary folder holding the project and this machine's Agents registry, because
/// an accepted line is written into that registry (feature 034) and the console finds it beside the root it reads. A
/// console built from a list of projects has no root, and its registry would be a bare <c>node.json</c> in whatever folder
/// the test host started in.
/// </para>
/// </remarks>
public sealed class OwnershipConsole : WebApplicationFactory<Program>
{
    /// <summary>The project this console is configured for.</summary>
    public const string Project = "alpha";

    /// <summary>Creates the console's root, with its one project in it.</summary>
    /// <param name="shown">
    /// What the console calls its project: <see cref="Project"/>, or the window's name a machine with no project of its
    /// own shows a broker by (<see cref="Parley.Configuration.ProjectManifest.WindowName"/>).
    /// </param>
    public OwnershipConsole(string shown = Project)
    {
        var name = ProjectName.Create(shown);

        Parley.Configuration.ProjectFolder.Write(
            Root,
            new ProjectSettings(name, Parley.Configuration.ProjectFolder.StoreFor(Root, name), "http://127.0.0.1:5412", null));
    }

    /// <summary>The console's deployment root, under the temporary path.</summary>
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "parley-console-owns-root-" + Guid.NewGuid().ToString("N"));

    /// <summary>This machine's Agents registry, as the console finds it beside its root.</summary>
    public string Registry => Path.Combine(Root, Parley.Configuration.NodeCatalogue.DefaultFileName);

    /// <summary>The broker's script.</summary>
    public ScriptedOwnership Broker { get; } = new();

    /// <inheritdoc/>
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<BrokerDirectory>();

            services.AddSingleton(_ => BrokerDirectory.FollowingRoot(
                Root,
                address => GrpcChannel.ForAddress(
                    address, new GrpcChannelOptions { HttpHandler = Broker, DisposeHttpClient = false })));
        });
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Under the temporary path and named for a GUID.
        }
    }
}

/// <summary>
/// The Operators service's registry and <c>RecordOwnership</c>, answered from a script. Anything else is
/// <c>UNIMPLEMENTED</c>.
/// </summary>
public sealed class ScriptedOwnership : HttpMessageHandler
{
    private readonly Lock _lock = new();

    /// <summary>The one agent the registry holds.</summary>
    public string Agent { get; set; } = "orders@test";

    /// <summary>Where that agent says it runs.</summary>
    public string Workspace { get; set; } = string.Empty;

    /// <summary>The repository identifier that agent attached with, or empty when the broker knows none.</summary>
    public string Identity { get; set; } = string.Empty;

    /// <summary>What peers read for it now.</summary>
    public string Owns { get; set; } = string.Empty;

    /// <summary>The person's seat the registry also holds, which says which project the broker is, or null for none.</summary>
    public string? Seat { get; set; }

    /// <summary>What was recorded, in the order it arrived.</summary>
    public List<Wire.RecordOwnershipRequest> Recorded { get; } = [];

    /// <summary>Runs while a record is being answered, as the serve pass could between a surface's write and record.</summary>
    public Action? DuringRecord { get; set; }

    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var body = request.Content is null
            ? []
            : await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);

        IMessage? reply;

        lock (_lock)
        {
            reply = request.RequestUri!.AbsolutePath switch
            {
                "/parley.v1.Operators/DescribeRegistry" => Registry(),
                "/parley.v1.Operators/RecordOwnership" => Record(body),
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
        response.TrailingHeaders.Add(
            "grpc-status", (reply is null ? 12 : 0).ToString(CultureInfo.InvariantCulture));

        return response;
    }

    private Wire.RegistryReply Registry()
    {
        var reply = new Wire.RegistryReply();

        reply.Rows.Add(new Wire.RegistryRow
        {
            Name = Agent,
            Status = Wire.AgentStatus.Active,
            Presence = Wire.AgentPresence.Running,
            Tier = Wire.AgentTier.Pull,
            Adapter = "mcp",
            Workspace = Workspace,
            Identity = Identity,
            Owns = Owns,
            OwnsAccepted = string.Empty
        });

        if (Seat is { } seat)
        {
            reply.Rows.Add(new Wire.RegistryRow
            {
                Name = seat,
                Status = Wire.AgentStatus.Active,
                Presence = Wire.AgentPresence.Running,
                Tier = Wire.AgentTier.Full,
                Adapter = PersonSeat.Adapter,
                Workspace = string.Empty,
                Owns = string.Empty,
                OwnsAccepted = string.Empty
            });
        }

        return reply;
    }

    /// <summary>Records what arrived, so a test can assert on the provenance and not only the file.</summary>
    private Wire.RecordOwnershipReply Record(byte[] framed)
    {
        // The five-byte gRPC frame header comes off before the message does.
        var asked = framed.Length > 5
            ? Wire.RecordOwnershipRequest.Parser.ParseFrom(framed.AsSpan(5).ToArray())
            : new Wire.RecordOwnershipRequest();

        Recorded.Add(asked);
        DuringRecord?.Invoke();

        return new Wire.RecordOwnershipReply
        {
            Recorded = true,
            LiveStatement = Owns,
            Pending = !string.Equals(Owns, asked.Statement, StringComparison.Ordinal)
        };
    }
}
