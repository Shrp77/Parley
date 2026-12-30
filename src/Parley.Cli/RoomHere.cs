using System.Globalization;
using Grpc.Core;
using Grpc.Net.Client;
using Parley.Core;
using Parley.Setup;
using Wire = Parley.Transport;

namespace Parley.Cli;

/// <summary><c>parley room</c>: whether the agent this repository is may start a heavy command now, for the plugin's hook.</summary>
/// <remarks>
/// <b>Anything but a clear no is a yes.</b> No agent here, no broker, an older broker, a slow node: the command runs. A machine has one
/// queue, so the first of the agent's projects to answer settles it.
/// </remarks>
internal static class RoomHere
{
    /// <summary>How long the whole question may take.</summary>
    internal static readonly TimeSpan Within = TimeSpan.FromSeconds(3);

    /// <summary>Says that a sub-agent asks, which never takes the place kept for its agent (SPEC.md §11.6).</summary>
    internal const string SubAgentFlag = "--sub-agent";

    /// <summary>The options only this command takes.</summary>
    internal static readonly string[] OwnOptions = [SubAgentFlag];

    /// <summary>Asks, and prints a line only when the command must wait.</summary>
    /// <param name="here">The repository's agent, or null when the folder is not one.</param>
    /// <param name="output">Where <c>held WOKEN FREE NEEDS</c> goes: 1 when its node gives it a turn once there is room, else 0, then the
    /// two amounts in bytes.</param>
    /// <param name="launchToken">The token of the session that asks, or null for one a person opened.</param>
    /// <param name="subAgent">Whether a sub-agent of that session asks.</param>
    /// <returns>Always 0.</returns>
    public static async Task<int> RunAsync(RepositoryAgent? here, TextWriter output, string? launchToken, bool subAgent = false)
    {
        ArgumentNullException.ThrowIfNull(output);

        var deadline = DateTime.UtcNow.Add(Within);

        foreach (var at in here?.Projects ?? [])
        {
            if (at.Endpoint is not { } configured)
            {
                continue;
            }

            try
            {
                var endpoint = BrokerEndpoint.Read(name => name == BrokerEndpoint.Variable ? configured : null);
                using var channel = GrpcChannel.ForAddress(endpoint);
                var answer = await new Wire.Agents.AgentsClient(channel)
                    .AskRoomAsync(
                        new Wire.AskRoomRequest { Agent = here!.Agent.Value, LaunchToken = launchToken ?? string.Empty, SubAgent = subAgent },
                        deadline: deadline)
                    .ConfigureAwait(false);

                if (answer.Wait is { } wait)
                {
                    await output.WriteLineAsync(string.Create(
                        CultureInfo.InvariantCulture, $"held {(answer.Woken ? 1 : 0)} {wait.FreeBytes} {wait.NeedsBytes}")).ConfigureAwait(false);
                }

                return 0;
            }
            catch (Exception unasked) when (unasked is RpcException or InvalidOperationException)
            {
                // The next project's broker, if there is one.
            }
        }

        return 0;
    }
}
