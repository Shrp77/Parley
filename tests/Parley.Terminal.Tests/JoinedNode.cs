using System.Threading.Channels;
using Grpc.Core;
using Grpc.Net.Client;
using Wire = Parley.Transport;

namespace Parley.Terminal.Tests;

/// <summary>A node joined to the fixture's broker for the agents' machine, which keeps what it is sent.</summary>
internal sealed class JoinedNode : IAsyncDisposable
{
    private readonly GrpcChannel _channel;
    private readonly Wire.Nodes.NodesClient _nodes;
    private readonly AsyncServerStreamingCall<Wire.NodeCommand> _stream;
    private readonly CancellationTokenSource _ending = new();
    private readonly Channel<Wire.NodeCommand> _commands = Channel.CreateUnbounded<Wire.NodeCommand>();
    private readonly Task _pump;

    private JoinedNode(GrpcChannel channel, Wire.Nodes.NodesClient nodes, AsyncServerStreamingCall<Wire.NodeCommand> stream)
    {
        _channel = channel;
        _nodes = nodes;
        _stream = stream;
        _pump = Task.Run(PumpAsync);
    }

    /// <summary>Joins as the node on the machine both of the fixture's agents are on.</summary>
    public static async Task<JoinedNode> JoinAsync(string address, CancellationToken cancellationToken)
    {
        var channel = GrpcChannel.ForAddress(address);
        var nodes = new Wire.Nodes.NodesClient(channel);
        var request = new Wire.JoinRequest
        {
            ProtocolVersion = Parley.Core.ProtocolVersion.Current,
            Machine = Seated.Orders.Machine,
            Facts = new Wire.NodeFacts { Os = "test-os" },
            ReportsTurns = true,
        };

        request.StartableRoles.AddRange(["orders", "billing"]);

        var stream = nodes.Join(request, cancellationToken: cancellationToken);

        if (!await stream.ResponseStream.MoveNext(cancellationToken)
            || stream.ResponseStream.Current.CommandCase != Wire.NodeCommand.CommandOneofCase.Joined)
        {
            throw new InvalidOperationException("The first command on the join stream was not an acknowledgement.");
        }

        return new JoinedNode(channel, nodes, stream);
    }

    /// <summary>Attaches an agent as a process this node started: the launch is reported, then the token attached with.</summary>
    public async Task<IDisposable> RunsAsync(string agent, CancellationToken cancellationToken)
    {
        var token = Guid.NewGuid().ToString("N");

        _ = await _nodes.ReportLaunchAsync(
            new Wire.LaunchReport { Machine = Seated.Orders.Machine, Agent = agent, Token = token },
            cancellationToken: cancellationToken);

        return await AttachAsync(agent, token, processId: 0, cancellationToken);
    }

    /// <summary>Reports an agent launched and in a turn, with no session attached.</summary>
    public async Task WaitsForMemoryAsync(string agent, CancellationToken cancellationToken) =>
        _ = await _nodes.ReportTurnAsync(
            new Wire.TurnReport
            {
                Machine = Seated.Orders.Machine,
                Agent = agent,
                Memory = new Wire.MemoryStanding
                {
                    Wait = new Wire.MemoryWait
                    {
                        SinceUtc = DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                        FreeBytes = 2L << 30,
                        NeedsBytes = 8L << 30,
                    },
                    Sequence = 1,
                },
            },
            cancellationToken: cancellationToken);

    public async Task WorksUnattachedAsync(string agent, CancellationToken cancellationToken)
    {
        _ = await _nodes.ReportLaunchAsync(
            new Wire.LaunchReport { Machine = Seated.Orders.Machine, Agent = agent, Token = Guid.NewGuid().ToString("N") },
            cancellationToken: cancellationToken);
        _ = await _nodes.ReportTurnAsync(
            new Wire.TurnReport
            {
                Machine = Seated.Orders.Machine,
                Agent = agent,
                Started = new Wire.TurnStarted { StartedUtc = DateTimeOffset.UtcNow.ToString("O") },
            },
            cancellationToken: cancellationToken);
    }

    /// <summary>Attaches an agent as a process a node that is gone started: a token this node never reported.</summary>
    public Task<IDisposable> LeftRunningAsync(string agent, long processId, CancellationToken cancellationToken) =>
        AttachAsync(agent, "from-a-node-that-is-gone", processId, cancellationToken);

    /// <summary>Answers the broker's next question about this machine's memory.</summary>
    /// <param name="report">The reading, or null to say that the kind it was told to forget is forgotten.</param>
    /// <param name="within">How long to wait for the question.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>What was asked.</returns>
    public async Task<Wire.NodeCommand> AnswersMemoryAsync(Wire.MemoryReport? report, TimeSpan within, CancellationToken cancellationToken)
    {
        var asked = await NextAsync(within, cancellationToken);
        var answer = new Wire.MemoryAnswer { Token = asked.TellMemory?.Token ?? asked.ForgetMemory.Token, Forgot = report is null };

        if (report is not null)
        {
            answer.Report = report;
        }

        _ = await _nodes.AnswerMemoryAsync(answer, cancellationToken: cancellationToken);

        return asked;
    }

    /// <summary>The next command the broker sent, in the order it sent them, but for its word of whom the person has stopped.</summary>
    public async Task<Wire.NodeCommand> NextAsync(TimeSpan within, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(within);

        try
        {
            while (true)
            {
                var command = await _commands.Reader.ReadAsync(deadline.Token);

                if (command.CommandCase != Wire.NodeCommand.CommandOneofCase.Stopped)
                {
                    return command;
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"No command reached the node within {within}.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _ending.CancelAsync();

        try
        {
            await _pump;
        }
        catch (OperationCanceledException)
        {
        }

        _stream.Dispose();
        _ending.Dispose();
        _channel.Dispose();
    }

    private async Task<IDisposable> AttachAsync(string agent, string launchToken, long processId, CancellationToken cancellationToken)
    {
        var stream = new Wire.Agents.AgentsClient(_channel).Attach(
            new Wire.AttachRequest
            {
                Agent = agent,
                Adapter = "mcp",
                Tier = Wire.AgentTier.Pull,
                ProtocolVersion = Parley.Core.ProtocolVersion.Current,
                LaunchToken = launchToken,
                ProcessId = processId,
            },
            cancellationToken: cancellationToken);

        if (!await stream.ResponseStream.MoveNext(cancellationToken)
            || stream.ResponseStream.Current.EventCase != Wire.Event.EventOneofCase.Attached)
        {
            throw new InvalidOperationException("The first event on an attach stream was not the attach result.");
        }

        return stream;
    }

    private async Task PumpAsync()
    {
        try
        {
            await foreach (var command in _stream.ResponseStream.ReadAllAsync(_ending.Token))
            {
                await _commands.Writer.WriteAsync(command, _ending.Token);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (RpcException)
        {
            // The broker went away, which for a test is a teardown.
        }
        finally
        {
            _ = _commands.Writer.TryComplete();
        }
    }
}
