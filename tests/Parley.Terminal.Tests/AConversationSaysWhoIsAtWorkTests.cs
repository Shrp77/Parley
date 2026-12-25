using System.Globalization;
using Grpc.Net.Client;
using Parley.Client.Views;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Terminal.Tests;

/// <summary>That an open Request says, under its own words, which agent is at work on it and with how many helpers (feature 076).</summary>
[Integration]
public sealed class AConversationSaysWhoIsAtWorkTests
{
    private const string Rounding = "invoice-rounding";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task HelpersAsync(Wire.Nodes.NodesClient nodes, long sequence, int helpers)
    {
        var background = new Wire.BackgroundWork { Tasks = helpers, Sequence = sequence };

        for (var at = 1; at <= helpers; at++)
        {
            background.Running.Add(new Wire.RunningTask
            {
                Id = "t" + at.ToString(CultureInfo.InvariantCulture), Kind = Wire.TaskKind.Agent, Label = "check the totals",
            });
        }

        _ = await nodes.ReportTurnAsync(
            new Wire.TurnReport { Machine = Seated.Billing.Machine, Agent = Seated.Billing.Value, Background = background }, cancellationToken: Ct);
    }

    private static List<int> At(Seated seated) =>
        [
            .. seated.Shell.Transcript.Drawn
                .Select((row, at) => (row, at))
                .Where(row => row.row.Contains(WorkHere.IsWorking, StringComparison.Ordinal))
                .Select(row => row.at),
        ];

    [Fact]
    public async Task It_is_said_under_the_newest_Request_the_agent_holds_and_goes_when_the_work_ends()
    {
        await using var seated = await Seated.OpenAsync(Ct);
        using var channel = GrpcChannel.ForAddress(seated.Address);
        var nodes = new Wire.Nodes.NodesClient(channel);
        using var join = nodes.Join(
            new Wire.JoinRequest
            {
                ProtocolVersion = Parley.Core.ProtocolVersion.Current,
                Machine = Seated.Billing.Machine,
                StartableRoles = { Seated.Billing.Role },
                ReportsTurns = true,
            },
            cancellationToken: Ct);
        Assert.True(await join.ResponseStream.MoveNext(Ct));
        _ = await nodes.ReportLaunchAsync(
            new Wire.LaunchReport { Machine = Seated.Billing.Machine, Agent = Seated.Billing.Value, Token = "a-launch" }, cancellationToken: Ct);
        using var attached = new Wire.Agents.AgentsClient(channel).Attach(
            new Wire.AttachRequest
            {
                Agent = Seated.Billing.Value,
                Adapter = "mcp",
                Tier = Wire.AgentTier.Pull,
                ProtocolVersion = Parley.Core.ProtocolVersion.Current,
                LaunchToken = "a-launch",
            },
            cancellationToken: Ct);
        Assert.True(await attached.ResponseStream.MoveNext(Ct));

        var first = await seated.AsksAsync(seated.Person, Seated.Billing, "round the invoice totals", Rounding, Ct);
        _ = await seated.AsksAsync(seated.Person, Seated.Billing, "list the credit notes", Rounding, Ct);
        await seated.CollectsAsync(Seated.Billing, Ct);
        await HelpersAsync(nodes, 1, 2);

        await Walking.GoAsync(seated.Shell, Viewing.Conversation, Rounding);
        await seated.Shell.Settled;

        var transcript = seated.Shell.Transcript;
        var row = Assert.Single(At(seated));
        var drawn = transcript.Drawn;

        Assert.EndsWith("billing is working on this with 2 helpers", drawn[row], StringComparison.Ordinal);
        Assert.StartsWith("    ", drawn[row], StringComparison.Ordinal);
        Assert.Contains("list the credit notes", string.Join('\n', drawn.Take(row).TakeLast(4)), StringComparison.Ordinal);
        Assert.Equal(transcript.Rows[row - 1], transcript.Rows[row]);
        Assert.Equal(
            string.Create(CultureInfo.InvariantCulture, $"It also holds exchange #{first}, above. Parley can’t tell which one it is on."),
            string.Join(' ', drawn.Skip(row + 1).TakeWhile(text => text.Length > 0).Select(text => text.Trim())));

        // It is this surface's, so a copy of the conversation or of the message has none of it.
        Assert.DoesNotContain(WorkHere.IsWorking, transcript.Written, StringComparison.Ordinal);
        Assert.DoesNotContain(WorkHere.IsWorking, transcript.MessageText(transcript.Rows[row]!.Value)!, StringComparison.Ordinal);

        // Folded, the bodies go and who is at work stays under the Request's heading.
        transcript.Fold();
        Assert.Single(At(seated));
        Assert.DoesNotContain(transcript.Drawn, text => text.Contains("list the credit notes", StringComparison.Ordinal));
        transcript.Fold();

        await HelpersAsync(nodes, 2, 0);
        await Walking.GoAsync(seated.Shell, Viewing.Conversation, Rounding);
        await seated.Shell.Settled;

        Assert.Empty(At(seated));
    }

    [Fact]
    public async Task Nothing_is_drawn_for_a_conversation_the_reader_has_left()
    {
        await using var seated = await Seated.OpenAsync(Ct);
        var transcript = seated.Shell.Transcript;
        var request = transcript.Rows.First(row => row is not null)!.Value;
        var line = $"◆ billing {WorkHere.IsWorking}";

        transcript.SayAtWork(Rounding, transcript.OpenIn!, [(request, line)]);
        transcript.SayAtWork(transcript.Open!, "beta", [(request, line)]);
        Assert.Empty(At(seated));

        transcript.SayAtWork(transcript.Open!, transcript.OpenIn!, [(request, line)]);
        Assert.Single(At(seated));

        transcript.Clear();
        Assert.Empty(At(seated));
    }
}
