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
using Parley.Web.AddComputer;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>
/// A console of two projects, <c>storefront</c> and <c>catalogue</c>, that share <c>devbox</c>. Each broker answers from a script which
/// agents it has and how the memory of a computer stands; <c>catalogue</c> has <c>buildbox</c> and <c>laptop</c> as well.
/// </summary>
public sealed class MemoryConsole : WebApplicationFactory<Program>
{
    /// <summary>The first project's port, by which its broker is told from the other's.</summary>
    public const int Storefront = 5411;

    /// <summary>The second's.</summary>
    public const int Catalogue = 5412;

    private readonly Script _script;

    /// <summary>A console with the computers of the approved drawing: work waits on devbox, buildbox has room, laptop has no node.</summary>
    public MemoryConsole()
    {
        _script = new Script(this);
        At = DateTimeOffset.UtcNow;

        var helper = Waits("billing@devbox", At.AddMinutes(-14), string.Empty, 77, 30, learnt: false);
        var tests = Waits("orders@devbox", At.AddMinutes(-7), "dotnet test", 78, 31, learnt: true);

        Reports[(Storefront, "devbox")] = Windows(At.AddSeconds(-1), Unnamed(helper), tests);
        Reports[(Catalogue, "devbox")] = Windows(At, helper, Unnamed(tests));
        Reports[(Catalogue, "buildbox")] = new Wire.MemoryReport
        {
            AtUtc = Said(At),
            Count = Wire.MemoryCount.AvailableAndSwap,
            LimitBytes = Tenths(342),
            LeftBytes = Tenths(112),
            RamBytes = Tenths(312),
            AvailableBytes = Tenths(82),
            HoldBelowBytes = Tenths(40),
            ReleaseAtBytes = Tenths(55),
            GuessBytes = Tenths(30),
            RunsNeeded = 3,
        };
    }

    /// <summary>When everything was read.</summary>
    public DateTimeOffset At { get; }

    /// <summary>What each project's broker says of each computer. One that is not here has no node.</summary>
    public Dictionary<(int Port, string Machine), Wire.MemoryReport> Reports { get; } = [];

    /// <summary>Which agents each project has.</summary>
    public Dictionary<int, string[]> Agents { get; } = new()
    {
        [Storefront] = ["orders@devbox"],
        [Catalogue] = ["billing@devbox", "inventory@buildbox", "inventory@laptop"],
    };

    /// <summary>Changes the row of an agent, such as that its node is there.</summary>
    public Dictionary<string, Action<Wire.RegistryRow>> Rows { get; } = [];

    /// <summary>The computer the console runs on.</summary>
    public PretendComputer Computer { get; } = new();

    /// <summary>What was forgotten.</summary>
    public List<Wire.ForgetMemoryRequest> Forgot { get; } = [];

    /// <summary>The port of a broker that does not answer, if any.</summary>
    public int Down { get; set; }

    /// <summary>An amount.</summary>
    /// <param name="tenths">In tenths of a GB.</param>
    /// <returns>In bytes.</returns>
    public static long Tenths(int tenths) => tenths * (1L << 30) / 10;

    /// <inheritdoc/>
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<ThisComputer>();
            services.AddSingleton<ThisComputer>(Computer);
            services.RemoveAll<BrokerDirectory>();
            services.AddSingleton(_ => new BrokerDirectory(
                [
                    new ProjectSettings(ProjectName.Create("storefront"), "storefront.db", $"http://127.0.0.1:{Storefront}", null),
                    new ProjectSettings(ProjectName.Create("catalogue"), "catalogue.db", $"http://127.0.0.1:{Catalogue}", null),
                ],
                address => GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpHandler = _script, DisposeHttpClient = false })));
        });
    }

    private static string Said(DateTimeOffset at) => at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static Wire.MemoryWaiter Waits(string agent, DateTimeOffset since, string kind, int needs, int expects, bool learnt) => new()
    {
        Agent = agent,
        SinceUtc = Said(since),
        NeedsBytes = Tenths(needs),
        Kind = kind,
        ExpectsBytes = Tenths(expects),
        Learnt = learnt,
        Command = true,
    };

    // As a node tells a broker of another project's work: that it waits, and not whose it is.
    private static Wire.MemoryWaiter Unnamed(Wire.MemoryWaiter waiter) => new(waiter) { Agent = string.Empty };

    private static Wire.MemoryReport Windows(DateTimeOffset at, params Wire.MemoryWaiter[] waiting)
    {
        var report = new Wire.MemoryReport
        {
            AtUtc = Said(at),
            Count = Wire.MemoryCount.Promised,
            LimitBytes = Tenths(616),
            LeftBytes = Tenths(76),
            RamBytes = Tenths(616),
            AvailableBytes = Tenths(255),
            HoldBelowBytes = Tenths(62),
            ReleaseAtBytes = Tenths(77),
            GuessBytes = Tenths(30),
            RunsNeeded = 3,
        };

        report.Waiting.AddRange(waiting);
        report.Holders.AddRange(
        [
            new Wire.MemoryHolder { Program = "vmmemWSL", Processes = 1, Bytes = Tenths(90) },
            new Wire.MemoryHolder { Program = "opera", Processes = 40, Bytes = Tenths(49) },
            new Wire.MemoryHolder { Program = "claude", Processes = 3, Bytes = Tenths(17), OfAnAgent = true },
            new Wire.MemoryHolder { Program = "claude", Processes = 2, Bytes = Tenths(10) },
            new Wire.MemoryHolder { Program = "dotnet", Processes = 6, Bytes = Tenths(15) },
            new Wire.MemoryHolder { Program = "VBCSCompiler", Processes = 1, Bytes = Tenths(10) },
            new Wire.MemoryHolder { Program = "MsMpEng", Processes = 1, Bytes = Tenths(16) },
        ]);
        report.Kinds.AddRange(
        [
            new Wire.MemoryKind { Kind = "dotnet test", Repository = "orders", SetsAsideBytes = Tenths(31), Runs = 10, Known = true },
            new Wire.MemoryKind { Kind = "npm test", Repository = "billing", SetsAsideBytes = Tenths(30), Runs = 2 },
        ]);

        // An hour of half minutes, with ten of them unread, and held twice.
        for (var half = 120; half >= 0; half--)
        {
            if (half is > 70 and < 81)
            {
                continue;
            }

            var held = half is < 101 and > 81 or < 29;
            report.Points.Add(new Wire.MemoryPoint
            {
                AtUtc = Said(at.AddSeconds(-30 * half)),
                LeftBytes = Tenths(half == 0 ? 76 : held ? 55 + (half % 7) : 110 + (half % 9)),
                AvailableBytes = Tenths(half == 0 ? 255 : 240 + (half % 11)),
                Held = held,
            });
        }

        return report;
    }

    /// <summary>A computer that says what a test wants.</summary>
    public sealed class PretendComputer : ThisComputer
    {
        /// <summary>Its system.</summary>
        public ComputerSystem Is { get; set; } = ComputerSystem.Windows;

        /// <summary>The account.</summary>
        public string Who { get; set; } = "you";

        /// <summary>Whether SSH is on.</summary>
        public SshState Ssh { get; set; } = SshState.Off;

        /// <inheritdoc/>
        public override string Name => "devbox";

        /// <inheritdoc/>
        public override string Host => "devbox";

        /// <inheritdoc/>
        public override string Account => Who;

        /// <inheritdoc/>
        public override ComputerSystem System => Is;

        /// <inheritdoc/>
        public override bool KeysNeedAdministrator => Is == ComputerSystem.Windows;

        /// <inheritdoc/>
        public override Task<SshState> LookForSshAsync(CancellationToken cancellationToken) => Task.FromResult(Ssh);
    }

    private sealed class Script(MemoryConsole console) : HttpMessageHandler
    {
        private readonly Lock _lock = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            var asked = body.Length > 5 ? body[5..] : [];
            var reply = Answer(request.RequestUri!.Port, request.RequestUri.AbsolutePath, asked);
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
            response.TrailingHeaders.Add("grpc-status", reply is null ? "14" : "0");

            return response;
        }

        private IMessage? Answer(int port, string path, byte[] asked)
        {
            lock (_lock)
            {
                if (port == console.Down)
                {
                    return null;
                }

                switch (path)
                {
                    case "/parley.v1.Operators/DescribeRegistry":
                        var rows = new Wire.RegistryReply();
                        rows.Rows.AddRange(console.Agents[port].Select(name =>
                        {
                            var row = new Wire.RegistryRow
                            {
                                Name = name,
                                Adapter = "claude",
                                Tier = Wire.AgentTier.Full,
                                Status = Wire.AgentStatus.Active,
                            };

                            console.Rows.GetValueOrDefault(name)?.Invoke(row);

                            return row;
                        }));

                        return rows;
                    case "/parley.v1.Operators/DescribeMemory":
                        var report = console.Reports.GetValueOrDefault((port, Wire.DescribeMemoryRequest.Parser.ParseFrom(asked).Machine));

                        return report is null ? new Wire.DescribeMemoryReply() : new Wire.DescribeMemoryReply { Answered = true, Report = report };
                    case "/parley.v1.Operators/ForgetMemory":
                        var forget = Wire.ForgetMemoryRequest.Parser.ParseFrom(asked);
                        var its = console.Reports.GetValueOrDefault((port, forget.Machine));
                        var known = its?.Kinds.Any(kind => kind.Kind == forget.Kind && kind.Repository == forget.Repository) == true;

                        if (known)
                        {
                            console.Forgot.Add(forget);
                        }

                        return new Wire.ForgetMemoryReply { Answered = its is not null, Forgot = known };
                    default:
                        return null;
                }
            }
        }
    }
}
