using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Parley.Mcp;

/// <summary>
/// Tells a Claude Code session that Parley has work waiting, through a channel, so the session takes a turn without
/// anybody typing.
/// </summary>
/// <remarks>
/// <para>
/// <b>What this does.</b> The broker pushes a count down the attach stream the moment mail arrives (SPEC.md §4).
/// Claude Code channels let an MCP server push an event into a running session —
/// <c>notifications/claude/channel</c>, behind the <c>claude/channel</c> capability — and the session reacts to it,
/// so an open session learns of mail without anybody typing.
/// </para>
/// <para>
/// <b>Counts, never words.</b> §4: a notice carries how much is waiting and the adapter drains to learn what. A channel
/// event reaches the model outside the envelope §13 puts around a peer's words, so what it carries is this adapter's
/// sentence and two numbers — never a sender, a subject or a payload. The model calls <c>parley_inbox</c>, and the words
/// arrive the way they always have.
/// </para>
/// <para>
/// <b>Once per rise.</b> An event is sent when the count of messages and closure polls waiting in any one project goes up
/// (each project is counted apart, so a fall in one cannot hide a rise in another), and not again
/// until it has gone down — which only a collection does. Claude Code queues events that arrive while it is busy and
/// hands them over together, so this bounds the events and the queue bounds the turns: sixty Requests in a burst are
/// one event, which is §5.4's coalescing reached from the other side. File notices never count: §9.5 says a notice
/// wakes nobody, and this is a wake.
/// </para>
/// <para>
/// <b>Harmless where it is not wanted.</b> A client that did not load this server as a channel drops the event
/// silently, per the channels reference, and any other MCP client ignores a notification it does not know. So the
/// capability is always declared and no launch configuration has to say anything; the person opts in by how they start
/// Claude Code.
/// </para>
/// <para>
/// <b>Nothing is sent before the client has initialised.</b> A notification ahead of the handshake is a protocol
/// violation, and the broker's first notice arrives during the attach, which runs before the transport is up. The loop
/// looks again every few seconds, so a count that rose before the session was ready is still told once it is.
/// </para>
/// </remarks>
public sealed partial class ChannelNudges(AdapterLinks links, McpServer server, ILogger<ChannelNudges> logger)
    : BackgroundService
{
    /// <summary>The Claude Code notification that pushes an event into a session.</summary>
    public const string Method = "notifications/claude/channel";

    /// <summary>The experimental capability that makes Claude Code register a listener for <see cref="Method"/>.</summary>
    public const string Capability = "claude/channel";

    /// <summary>How long the loop waits for a notice before looking again.</summary>
    public static readonly TimeSpan LookAgainEvery = TimeSpan.FromSeconds(5);

    // Every project's link, each counted on its own (SPEC.md §4.1.2).
    private readonly AdapterLinks _links = links ?? throw new ArgumentNullException(nameof(links));
    private readonly McpServer _server = server ?? throw new ArgumentNullException(nameof(server));
    private readonly ILogger<ChannelNudges> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly Lock _gate = new();
    private Dictionary<string, int> _lowestSinceLook = new(StringComparer.Ordinal);

    /// <summary>Decides whether a count is worth an event.</summary>
    /// <param name="told">The count last told, or last seen falling.</param>
    /// <param name="waiting">Messages and closure polls waiting now.</param>
    /// <returns>Whether to tell, and the count to remember.</returns>
    /// <remarks>
    /// A fall is remembered as well as a rise, so that mail arriving after a collection is told even when the new count
    /// is no higher than one told before it.
    /// </remarks>
    public static (bool Tell, int Remember) Decide(int told, int waiting) =>
        waiting > told ? (true, waiting) : (false, Math.Min(told, waiting));

    /// <summary>The event for what is waiting, in this adapter's words, a count per project.</summary>
    /// <param name="agent">The agent this server speaks for.</param>
    /// <param name="waiting">What is waiting in each project; a project with nothing waiting is left out.</param>
    /// <returns>The notification's parameters.</returns>
    /// <remarks>
    /// <b>A count per project and no words</b> (SPEC.md §4.1.2), so the agent knows where to collect, as
    /// <c>acme: 2, beta: 1</c>. A project's name was already shown to this agent; nothing a participant wrote is here.
    /// </remarks>
    public static JsonObject Event(string agent, IReadOnlyList<WaitingIn> waiting)
    {
        ArgumentNullException.ThrowIfNull(waiting);

        var counted = waiting.Where(each => each.Messages + each.ClosurePolls > 0).ToList();
        var said = counted.Select(each =>
        {
            var what = new List<string>();

            if (each.Messages > 0)
            {
                what.Add(string.Create(CultureInfo.InvariantCulture, $"{each.Messages} message(s)"));
            }

            if (each.ClosurePolls > 0)
            {
                what.Add(string.Create(CultureInfo.InvariantCulture, $"{each.ClosurePolls} closure poll(s)"));
            }

            return $"{each.Project}: {string.Join(" and ", what)}";
        });

        return new JsonObject
        {
            ["content"] =
                $"Parley has work waiting for {agent}, in {string.Join("; ", said)}. Call parley_inbox to collect it; " +
                "what it says arrives there, marked as another participant's words, and not here.",
            ["meta"] = new JsonObject
            {
                ["agent"] = agent,
                ["messages_waiting"] = counted.Sum(each => each.Messages).ToString(CultureInfo.InvariantCulture),
                ["closure_polls_waiting"] = counted.Sum(each => each.ClosurePolls).ToString(CultureInfo.InvariantCulture),
                ["projects"] = string.Join(
                    ", ",
                    counted.Select(each => string.Create(
                        CultureInfo.InvariantCulture, $"{each.Project}: {each.Messages + each.ClosurePolls}"))),
            },
        };
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        _links.NoticeReceived -= OnNotice;
        _links.Collected -= OnCollected;
        _signal.Dispose();
        base.Dispose();
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _links.NoticeReceived += OnNotice;
        _links.Collected += OnCollected;

        // Per project: a fall in one project must not hide a rise in another, as one summed count would.
        var told = new Dictionary<string, int>(StringComparer.Ordinal);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _signal.WaitAsync(LookAgainEvery, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            // ClientInfo rather than ClientCapabilities: every client names itself in the handshake, and one that declares no
            // capabilities leaves the other null for ever.
            if (_server.ClientInfo is null)
            {
                continue;
            }

            var waiting = _links.WaitingByProject;
            Dictionary<string, int> lowest;

            lock (_gate)
            {
                lowest = _lowestSinceLook;
                _lowestSinceLook = new Dictionary<string, int>(StringComparer.Ordinal);
            }

            // The lowest count any notice carried since the last look, and not only the latest: a collection and new mail
            // both landing between two looks would otherwise read as a count that never fell, and the new mail as told.
            var tell = false;
            var remember = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (var project in waiting)
            {
                var before = Math.Min(
                    told.GetValueOrDefault(project.Project),
                    lowest.TryGetValue(project.Project, out var low) ? low : int.MaxValue);
                var (rose, kept) = Decide(before, project.Messages + project.ClosurePolls);

                tell |= rose;
                remember[project.Project] = kept;
            }

            if (!tell)
            {
                told = remember;
                continue;
            }

            try
            {
                await _server.SendNotificationAsync(
                    Method,
                    Event(_links.Agent.Value, waiting),
                    cancellationToken: stoppingToken).ConfigureAwait(false);

                told = remember;
            }
            catch (OperationCanceledException)
            {
                return;
            }
#pragma warning disable CA1031 // Do not catch general exception types
            catch (Exception failed)
#pragma warning restore CA1031
            {
                // A client gone, or a transport closing under the send. The count is not remembered, so the next look
                // tries again; a nudge that never arrives costs a delay, and the hooks still say what is waiting.
                LogNotSent(failed);
            }
        }
    }

    private void OnCollected(object? sender, EventArgs e)
    {
        // A collection took what it could, so whatever is counted from here is new or left behind, and either is worth
        // a turn. Zero rather than what is left: mail landing between the drain and the read of what
        // remains is indistinguishable from mail that was left, and both should be told.
        // Per project: the sender is the link that collected.
        if (sender is BrokerLink link)
        {
            lock (_gate)
            {
                _lowestSinceLook[link.Project] = 0;
            }
        }

        Look();
    }

    private void OnNotice(object? sender, EventArgs e)
    {
        if (sender is BrokerLink link)
        {
            var count = link.Waiting.MessagesWaiting + link.Waiting.ClosurePollsWaiting;

            lock (_gate)
            {
                _lowestSinceLook[link.Project] =
                    Math.Min(_lowestSinceLook.TryGetValue(link.Project, out var low) ? low : int.MaxValue, count);
            }
        }

        Look();
    }

    private void Look()
    {
        // Released at most to one: several notices before the loop looks are one look, which reads the latest count.
        if (_signal.CurrentCount == 0)
        {
            try
            {
                _signal.Release();
            }
            catch (SemaphoreFullException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "A channel event could not be sent")]
    private partial void LogNotSent(Exception failure);
}
