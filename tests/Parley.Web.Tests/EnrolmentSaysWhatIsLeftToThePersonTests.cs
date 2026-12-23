using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Parley.Client;
using Parley.Configuration;
using Parley.Core;
using Parley.Setup;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>
/// That registering or including from the console says, on the page that shows what came of it, what is left to the person
/// in the repository: an older Peers section for <c>/parley:write-peers</c> to move, and a <c>.parley</c> left alone.
/// </summary>
/// <remarks>
/// <para>
/// <b>Found in review of feature 072.</b> Spec FR-006 has enrolment say to run the command when it leaves an older section,
/// and SPEC.md §4.1.2 gives a declined <c>.parley</c> write a sentence. <c>parley enroll</c> printed both to standard output,
/// which the console's run throws away; it showed only the errors, and with none it went straight back to the agents.
/// </para>
/// <para>
/// <b>The whole round trip</b>: the form is posted, the run is waited for as the page waits for it, and the result page is
/// read. A console of its own follows a root in a temp folder, so the registry written is this test's. The project's broker
/// is the scripted one behind a loopback port (<see cref="Relay"/>), and it lists the agent as registered: the run is then a
/// whole success, the case in which the page used to go straight back to the agents.
/// </para>
/// </remarks>
[Integration]
public sealed class EnrolmentSaysWhatIsLeftToThePersonTests : IDisposable
{
    private const string OlderSection = "# Orders\n\n## Peers\n\n- `billing` says it owns invoices.\n";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "parley-left-to-the-person-" + Guid.NewGuid().ToString("N"));

    public EnrolmentSaysWhatIsLeftToThePersonTests()
    {
        // The console reads this machine's registry from the environment when one is named there, and this writes.
        Assert.SkipWhen(
            Environment.GetEnvironmentVariable(NodeCatalogue.PathVariable) is { Length: > 0 },
            $"{NodeCatalogue.PathVariable} is set, so the console would write into that registry, not this test's.");

        Directory.CreateDirectory(Path.Combine(Workspace, ".git"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Workspace => Path.Combine(_root, "checkouts", "orders");

    private string Registry => Path.Combine(_root, NodeCatalogue.DefaultFileName);

    [Fact]
    public async Task Registering_a_repository_with_an_older_peers_section_says_to_run_write_peers()
    {
        File.WriteAllText(Path.Combine(Workspace, "CLAUDE.md"), OlderSection);

        var page = await RunAsync(new() { ["Workspace"] = Workspace, ["Role"] = "orders" });

        Assert.Contains($"orders: {EnrollmentPlan.OlderPeersNote}", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Registering_a_repository_whose_parley_is_a_file_says_it_was_left_alone()
    {
        File.WriteAllText(Path.Combine(Workspace, ".parley"), "not a folder");

        var page = await RunAsync(new() { ["Workspace"] = Workspace, ["Role"] = "orders" });

        Assert.Contains(".parley: left alone,", page, StringComparison.Ordinal);
        Assert.Contains("is not a folder Parley can open", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Including_an_agent_with_an_older_peers_section_says_to_run_write_peers()
    {
        File.WriteAllText(Path.Combine(Workspace, "CLAUDE.md"), OlderSection);

        var page = await RunAsync(new() { ["Agent"] = await EnrolledAsync() });

        Assert.Contains($"orders: {EnrollmentPlan.OlderPeersNote}", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Including_an_agent_whose_parley_is_a_file_says_it_was_left_alone()
    {
        File.WriteAllText(Path.Combine(Workspace, ".parley"), "not a folder");

        var page = await RunAsync(new() { ["Agent"] = await EnrolledAsync() });

        Assert.Contains(".parley: left alone,", page, StringComparison.Ordinal);
        Assert.Contains("is not a folder Parley can open", page, StringComparison.Ordinal);
    }

    /// <summary>Enrols the repository in no project, so it is an agent on this machine to include; its identity.</summary>
    private async Task<string> EnrolledAsync()
    {
        var code = await EnrollCommand.EnrolAsync(
            [new EnrollmentEntry(Workspace, "orders", null, Unattended: true) { Enroll = true }],
            describe: false,
            new Resolved(Registry, ValueSource.Argument),
            TextWriter.Null,
            TextWriter.Null,
            manifestPath: _root,
            cancellationToken: Ct);

        Assert.Equal(0, code);

        return Assert.Single(EnrollCommand.Registered(Registry), agent => agent.Row is not null).Identity.ToString();
    }

    /// <summary>Posts the Enrol page's form, waits for the run as the page does, and reads what it came to.</summary>
    private async Task<string> RunAsync(Dictionary<string, string> fields)
    {
        // A broker that answers, and lists the agent once it is started, so the run is a success.
        var broker = new ScriptedExport();

        broker.Registry.Add(new Wire.RegistryRow { Name = $"orders@{MachineName.Current}" });

        await using var relay = await Relay.StartAsync(broker);

        ProjectManifest.Write(
            _root, [new ProjectSettings(ProjectName.Create("alpha"), Path.Combine(_root, "a.db"), relay.Address, null)]);

        using var console = new RootConsole(_root);
        using var client = console.CreateClient();

        var query = string.Join('&', fields.Select(pair => $"{pair.Key.ToLowerInvariant()}={Uri.EscapeDataString(pair.Value)}"));
        var opening = await client.GetAsync(new Uri($"/Projects/Enrol?project=alpha&{query}", UriKind.Relative), Ct);
        var html = await opening.Content.ReadAsStringAsync(Ct);

        var token = Regex.Match(
            html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"", RegexOptions.None, TimeSpan.FromSeconds(2)).Groups[1].Value;

        Assert.NotEmpty(token);

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/Projects/Enrol?handler=Apply", UriKind.Relative))
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>(fields)
            {
                ["Project"] = "alpha",
                ["__RequestVerificationToken"] = token,
            }),
        };

        if (opening.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            request.Headers.Add("Cookie", string.Join("; ", cookies.Select(c => c.Split(';')[0])));
        }

        using var posted = await client.SendAsync(request, Ct);

        // Redirected to the page that watches the run, which names it.
        var run = Regex.Match(
            posted.RequestMessage!.RequestUri!.Query, "[?&]run=([0-9a-f]+)", RegexOptions.None, TimeSpan.FromSeconds(2)).Groups[1].Value;

        Assert.NotEmpty(run);

        for (var wait = 0; wait < 600; wait++)
        {
            using var progress = JsonDocument.Parse(
                await client.GetStringAsync(new Uri($"/Projects/Enrol?handler=Progress&run={run}", UriKind.Relative), Ct));

            if (progress.RootElement.GetProperty("done").GetBoolean())
            {
                break;
            }

            await Task.Delay(100, Ct);
        }

        using var result = await client.GetAsync(
            new Uri($"/Projects/Enrol?handler=Result&run={run}&project=alpha", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, result.StatusCode);

        var page = WebUtility.HtmlDecode(await result.Content.ReadAsStringAsync(Ct));

        // Started and registered, so nothing else on the page is what kept it from going back to the agents.
        Assert.Contains("Registered and ready to be asked: orders.", page, StringComparison.Ordinal);

        return page;
    }

    /// <summary>
    /// The scripted broker on a real loopback port, because enrolment dials the project's address itself, not through the
    /// console's channels.
    /// </summary>
    /// <remarks>
    /// gRPC over cleartext HTTP/2, each call handed to <see cref="ScriptedExport"/> as the client would have sent it and its
    /// reply and trailers copied back. Bound to loopback only.
    /// </remarks>
    private sealed class Relay : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private Relay(WebApplication app, string address)
        {
            _app = app;
            Address = address;
        }

        /// <summary>Where the broker answers.</summary>
        public string Address { get; }

        public static async Task<Relay> StartAsync(ScriptedExport broker)
        {
            var builder = WebApplication.CreateSlimBuilder();

            builder.Logging.ClearProviders();

            builder.WebHost.ConfigureKestrel(kestrel =>
                kestrel.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http2));

            var app = builder.Build();

            app.Run(async context =>
            {
                using var body = new MemoryStream();

                await context.Request.Body.CopyToAsync(body, context.RequestAborted);

                using var call = new HttpRequestMessage(HttpMethod.Post, new Uri($"http://broker{context.Request.Path}"))
                {
                    Version = HttpVersion.Version20,
                    Content = new ByteArrayContent(body.ToArray()),
                };

                using var invoker = new HttpMessageInvoker(broker, disposeHandler: false);
                using var reply = await invoker.SendAsync(call, context.RequestAborted);

                context.Response.StatusCode = (int)reply.StatusCode;
                context.Response.ContentType = "application/grpc";

                await context.Response.Body.WriteAsync(
                    await reply.Content.ReadAsByteArrayAsync(context.RequestAborted), context.RequestAborted);

                foreach (var trailer in reply.TrailingHeaders)
                {
                    context.Response.AppendTrailer(trailer.Key, string.Join(',', trailer.Value));
                }
            });

            await app.StartAsync(Ct);

            return new Relay(app, app.Urls.Single());
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync(CancellationToken.None);
            await _app.DisposeAsync();
        }
    }

    private sealed class RootConsole(string root) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            ArgumentNullException.ThrowIfNull(builder);

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<BrokerDirectory>();
                services.AddSingleton(_ => BrokerDirectory.FollowingRoot(
                    root,
                    address => GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpHandler = new ScriptedExport(), DisposeHttpClient = true })));
            });
        }
    }
}
