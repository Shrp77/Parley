using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Parley.Mcp;

// A Parley MCP server. One process per checkout, one agent, one connection to each project it is in (SPEC.md §4.1.2).
//
// Launched by an MCP client from the checkout's .mcp.json, which says only which agent the checkout is:
//
//   {
//     "mcpServers": { "parley": { "command": "parley-mcp" } },
//     "parleyAgentId": "7f3a1c92-0b4d-4e88-9a15-2c6e0d3b5471"
//   }
//
// Its name and the projects it is in are this machine's Agents registry's, found by that identity: no repository file and
// no variable an entry sets decides them. See ServerOptions.
//
// No database path. This process opens no store and could not if it were told to: SPEC.md §4 gives the file to one broker
// process, and everything else reaches it over the transport.

// Before anything is read, because asking which build this is must not need a launch configuration: the installer asks
// every tool it installed, from a shell that sets nothing.
if (Array.Exists(args, argument => argument is "--version" or "-v"))
{
    var build = System.Reflection.CustomAttributeExtensions
        .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(ServerOptions).Assembly)
        ?.InformationalVersion ?? "unknown";
    var plus = build.IndexOf('+', StringComparison.Ordinal);

    await Console.Out.WriteLineAsync(string.Create(
        System.Globalization.CultureInfo.InvariantCulture,
        $"parley-mcp {(plus < 0 ? build : build[..plus])}, speaking Parley protocol {Parley.Core.ProtocolVersion.Current}"))
        .ConfigureAwait(false);

    return 0;
}

ServerOptions options;

try
{
    options = ServerOptions.FromEnvironment();
}
catch (InvalidOperationException ex)
{
    // Reported to stderr and exited, rather than surfaced through the protocol. A
    // misconfiguration belongs to whoever wrote the launch configuration, not to the model,
    // which can do nothing about it — and a client renders a process that exits with a message
    // far more usefully than a server whose every tool reports the same error.
    await Console.Error.WriteLineAsync(ex.Message).ConfigureAwait(false);
    return 78; // EX_CONFIG, which is what a supervisor reads to tell "wrong" from "broken".
}

// Only on this machine's own disks (the owner's rule, 2026-10-29): an agent whose repository sits on a synced cloud folder,
// a share or a virtual file system would fetch into and place from somebody else's servers. Said and exited, as a bad
// configuration is, before it attaches.
if (Parley.Configuration.LocalStorage.Problem(options.Workspace ?? Environment.CurrentDirectory) is { } notLocal)
{
    await Console.Error.WriteLineAsync(notLocal).ConfigureAwait(false);
    return 78; // EX_CONFIG.
}

// Said to the person as well as to the agent, whose tools say it in words: a checkout nobody enrolled here still starts.
if (options.NotEnrolled is { } notEnrolled)
{
    await Console.Error.WriteLineAsync(notEnrolled).ConfigureAwait(false);
}

// Before serving, so each project's attach has run before the agent's first turn. One project's broker being down, or
// refusing this agent, is that project's; the process carries on in the others (FR-010).
var links = await AdapterLinks.StartAsync(options).ConfigureAwait(false);

foreach (var stopped in links.Projects.Where(project => project.State != LinkState.Attached))
{
    await Console.Error.WriteLineAsync($"Parley is not connected to {stopped.Project}: {stopped.Reason}.")
        .ConfigureAwait(false);
}

try
{
    var builder = Host.CreateApplicationBuilder(args);

    // Logging goes to stderr, and this line is load-bearing rather than tidy. A stdio server speaks
    // JSON-RPC over stdout, so anything else written there corrupts the stream — a single log line
    // on the default console provider desynchronises the client, usually presenting as the server
    // mysteriously failing to respond. It is the classic way to break one of these.
    builder.Logging.ClearProviders();
    builder.Logging.AddConsole(console => console.LogToStandardErrorThreshold = LogLevel.Trace);

    builder.Services.AddSingleton(options);

    // A singleton the host does not own the start of: it was attached above. Every tool call chooses its link from it
    // (ParleyTools' constructor), so a project that connects later is reached without a restart.
    builder.Services.AddSingleton(links);

    // No sweep here: it belongs to the process that owns the store.

    builder.Services
        // Instructions travel with the protocol, which makes this the one way to tell a model what
        // Parley is for that does not depend on which vendor's client it lives in. See
        // ParleyInstructions for what belongs in it and what deliberately does not.
        .AddMcpServer(server =>
        {
            server.ServerInstructions = ParleyInstructions.Text;

            // Declared always. A Claude Code session started with this server as a channel is pushed an event when work
            // arrives, and every other client drops or ignores it -- see ChannelNudges for why that is safe and what the
            // event may carry.
            server.Capabilities = new ModelContextProtocol.Protocol.ServerCapabilities
            {
                Experimental = new Dictionary<string, object> { [ChannelNudges.Capability] = new System.Text.Json.Nodes.JsonObject() }
            };
        })
        .WithStdioServerTransport()
        .WithRequestFilters(filters => filters.AddCallToolFilter(UnknownArguments.Refuse))
        .WithTools<ParleyTools>();

    builder.Services.AddHostedService<ChannelNudges>();

    using var host = builder.Build();

    await host.RunAsync().ConfigureAwait(false);
}
finally
{
    // In a finally, so every connection is closed even when serving ends badly. Closing one is what
    // says this agent has gone from that project (§4.0) — and while an abrupt exit says the same thing by breaking
    // the socket, a clean close says it immediately rather than whenever the broker notices.
    await links.DisposeAsync().ConfigureAwait(false);
}

return 0;
