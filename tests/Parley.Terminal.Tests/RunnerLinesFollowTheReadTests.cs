using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using Google.Protobuf;
using Grpc.Net.Client;
using Parley.Client;
using Parley.Client.Views;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Terminal.Tests;

/// <summary>
/// That the line above the agents saying Claude cannot take turns follows what the brokers say (feature 049): it goes on the
/// pane's own refresh once Claude works, a read that failed keeps it, and since a sign-in is the machine's it shows in every
/// project's view (FR-005).
/// </summary>
/// <remarks>
/// The pane's refresh runs only from the mail watch, so it is called through reflection, as
/// <see cref="ARenamedBackgroundTaskIsDrawnTests"/> does. The broker is scripted at the HTTP layer the gRPC client sends
/// through, so what the pane is given is what a broker would say.
/// </remarks>
[Integration]
public sealed class RunnerLinesFollowTheReadTests
{
    [Fact]
    public async Task The_line_goes_on_the_panes_own_refresh_once_claude_works_again()
    {
        // Must fail against the refresh redrawing the rows and never the line: it stayed until the person moved.
        var broker = new ScriptedBroker { Registry = Held(signedOut: true) };
        using var driving = Driving.Open();
        using var directory = Directory(("alpha", broker));
        using var shell = new Shell(directory) { MailEvery = null, FollowEvery = null };

        driving.Show(shell);
        await Walking.GoAsync(shell, Viewing.Project);
        await AgentsOnceAsync(shell);
        Assert.Contains(Drawn.Rows(shell.Agents.List), row => row.StartsWith("! Claude is signed out on test", StringComparison.Ordinal));

        // While the graph cannot be read the line is kept: no count is said that was not read.
        broker.AnswersWaiting = false;
        await AgentsOnceAsync(shell);
        Assert.Single(shell.Agents.Holds);

        broker.AnswersWaiting = true;
        broker.Registry = Held(signedOut: false);
        await AgentsOnceAsync(shell);

        Assert.Empty(shell.Agents.Holds);
        Assert.DoesNotContain(Drawn.Rows(shell.Agents.List), row => row.StartsWith('!'));
    }

    [Fact]
    public async Task A_message_arriving_for_a_held_agent_is_counted_on_the_line_though_its_row_says_the_same()
    {
        // Must fail against redrawing only when the rows' words change: the row of a held agent says the same whatever
        // waits for it, so the line kept its old count.
        var broker = new ScriptedBroker { Registry = Held(signedOut: true) };
        using var driving = Driving.Open(width: 200);
        using var directory = Directory(("alpha", broker));
        using var shell = new Shell(directory) { MailEvery = null, FollowEvery = null };

        driving.Show(shell);
        await Walking.GoAsync(shell, Viewing.Project);
        await AgentsOnceAsync(shell);
        Assert.DoesNotContain(Drawn.Rows(shell.Agents.List), row => row.Contains("message is waiting", StringComparison.Ordinal));

        broker.Waiting.Edges.Add(new Wire.WaitingEdge { Waiter = "orders@test", WaitedOn = "billing@test", ExchangeId = 7 });
        await AgentsOnceAsync(shell);

        Assert.Contains(Drawn.Rows(shell.Agents.List), row => row.Contains("1 message is waiting for it", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_machines_line_shows_in_every_projects_view_whether_or_not_that_project_can_be_read()
    {
        // Must fail against reading only the project in view: in beta nothing said Claude was signed out on the machine,
        // though beta's agents there fail their next turn the same way (lens 1 on fedfa432).
        var alpha = new ScriptedBroker { Registry = Held(signedOut: true) };
        var beta = new ScriptedBroker();
        using var driving = Driving.Open();
        using var directory = Directory(("alpha", alpha), ("beta", beta));
        using var shell = new Shell(directory) { MailEvery = null, FollowEvery = null };

        driving.Show(shell);
        await shell.GoAsync(ViewPlace.Into(ProjectName.Create("beta")));
        await shell.Settled;
        await AgentsOnceAsync(shell);

        Assert.Equal("beta", shell.Place.Project?.Value);
        Assert.Single(shell.Agents.Holds);
        Assert.Contains(Drawn.Rows(shell.Agents.List), row => row.StartsWith("! Claude is signed out on test", StringComparison.Ordinal));

        // Beta's own read failing takes nothing away: alpha's was read.
        beta.AnswersRegistry = false;
        await AgentsOnceAsync(shell);

        Assert.Single(shell.Agents.Holds);
    }

    [Fact]
    public async Task A_broker_that_never_answers_in_another_project_holds_the_panes_refresh_no_longer_than_a_glance()
    {
        // Must fail against giving each project the web console's five seconds: the read runs on the terminal's one queue,
        // so one wedged broker anywhere held every key for six seconds of each refresh (lens 1 on 9f844e2b).
        var alpha = new ScriptedBroker { Registry = Held(signedOut: false) };
        var gamma = new ScriptedBroker { Hangs = true };
        using var driving = Driving.Open();
        using var directory = Directory(("alpha", alpha), ("gamma", gamma));
        using var shell = new Shell(directory) { MailEvery = null, FollowEvery = null };

        driving.Show(shell);
        await Walking.GoAsync(shell, Viewing.Project);

        var took = System.Diagnostics.Stopwatch.StartNew();
        await AgentsOnceAsync(shell);
        took.Stop();

        Assert.True(took.Elapsed < TimeSpan.FromSeconds(4), $"one refresh took {took.Elapsed}");
    }

    [Fact]
    public async Task A_slow_broker_shows_its_own_projects_line_though_other_projects_get_only_a_glance()
    {
        // Must fail against giving the project in view a glance too: its rows said Claude could not sign in, and the line
        // and Alt+l never came (lens 1 on de237d79).
        var alpha = new ScriptedBroker { Registry = Held(signedOut: true), Slow = TimeSpan.FromMilliseconds(600) };
        using var driving = Driving.Open();
        using var directory = Directory(("alpha", alpha));
        using var shell = new Shell(directory) { MailEvery = null, FollowEvery = null };

        driving.Show(shell);
        await Walking.GoAsync(shell, Viewing.Project);
        await AgentsOnceAsync(shell);

        Assert.Single(shell.Agents.Holds);
        Assert.Contains(Drawn.Rows(shell.Agents.List), row => row.StartsWith("! Claude is signed out on test", StringComparison.Ordinal));
    }

    private static BrokerDirectory Directory(params (string Name, ScriptedBroker Broker)[] projects)
    {
        var settings = projects
            .Select((project, i) => new ProjectSettings(
                ProjectName.Create(project.Name), string.Empty, $"http://127.0.0.1:{i + 1}", null))
            .ToList();

        return new BrokerDirectory(
            settings,
            address => GrpcChannel.ForAddress(
                address,
                new GrpcChannelOptions
                {
                    HttpHandler = projects[int.Parse(address[^1..], CultureInfo.InvariantCulture) - 1].Broker,
                    DisposeHttpClient = false,
                }));
    }

    private static async Task AgentsOnceAsync(Shell shell)
    {
        var once = typeof(Shell).GetMethod("AgentsOnceAsync", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Shell.AgentsOnceAsync is gone; this test must find the pane's refresh again.");

        await (Task)once.Invoke(shell, [TestContext.Current.CancellationToken])!;
    }

    private static Wire.RegistryReply Held(bool signedOut)
    {
        var now = DateTimeOffset.UtcNow;
        var row = new Wire.RegistryRow
        {
            Name = "billing@test", Adapter = "claude-code", Tier = Wire.AgentTier.Full, Status = Wire.AgentStatus.Active,
            Presence = Wire.AgentPresence.Running, Connected = true, TurnsReported = true, LastTurnClean = !signedOut,
            LastTurnEndedUtc = now.AddMinutes(-1).UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
        };

        if (signedOut)
        {
            row.RunnerProblem = new Wire.RunnerProblem
            {
                Kind = Wire.RunnerProblemKind.SignedOut,
                Message = "OAuth token has expired",
                SinceUtc = now.AddMinutes(-2).UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            };
        }

        var reply = new Wire.RegistryReply();
        reply.Rows.Add(row);

        return reply;
    }

    /// <summary>Answers DescribeRegistry and DescribeWaiting from a script a test can change between reads; anything else, or a
    /// read it is told to refuse, is UNIMPLEMENTED.</summary>
    private sealed class ScriptedBroker : HttpMessageHandler
    {
        public Wire.RegistryReply Registry { get; set; } = new();

        public bool AnswersRegistry { get; set; } = true;

        public bool AnswersWaiting { get; set; } = true;

        public bool Hangs { get; set; }

        public TimeSpan Slow { get; set; }

        public Wire.WaitingReply Waiting { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _ = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);

            if (Hangs)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            await Task.Delay(Slow, cancellationToken);

            IMessage? reply = request.RequestUri!.AbsolutePath switch
            {
                "/parley.v1.Operators/DescribeRegistry" when AnswersRegistry => Registry,
                "/parley.v1.Operators/DescribeWaiting" when AnswersWaiting => Waiting,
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
    }
}
