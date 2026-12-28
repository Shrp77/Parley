using Grpc.Net.Client;
using Parley.Client.Views;
using Terminal.Gui.Input;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Terminal.Tests;

/// <summary>That the end of a conversation says why an agent that is not set up is not answering, and what fixes it (feature 065).</summary>
[Integration]
public sealed class AConversationSaysAnAgentIsNotSetUpTests
{
    private const string Rounding = "invoice-rounding";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task SayAsync(Wire.Nodes.NodesClient nodes, long sequence, Wire.SetupProblem? problem) =>
        _ = await nodes.ReportTurnAsync(
            new Wire.TurnReport
            {
                Machine = "test",
                Agent = Seated.Billing.Value,
                Setup = new Wire.SetupStanding { SetupProblem = problem, Sequence = sequence },
            },
            cancellationToken: Ct);

    private static List<string> End(Seated seated) =>
        [.. seated.Shell.Transcript.Drawn.SkipWhile(row => !row.StartsWith(Activities.StoppedMark, StringComparison.Ordinal))];

    [Fact]
    public async Task One_that_waits_for_memory_says_so_calmly_and_where_to_let_it_through()
    {
        await using var seated = await Seated.OpenAsync(Ct);
        using var channel = GrpcChannel.ForAddress(seated.Address);
        var nodes = new Wire.Nodes.NodesClient(channel);
        using var join = nodes.Join(
            new Wire.JoinRequest
            {
                ProtocolVersion = Parley.Core.ProtocolVersion.Current, Machine = "test", StartableRoles = { "billing" }, ReportsTurns = true,
            },
            cancellationToken: Ct);
        Assert.True(await join.ResponseStream.MoveNext(Ct));

        _ = await nodes.ReportTurnAsync(
            new Wire.TurnReport
            {
                Machine = "test",
                Agent = Seated.Billing.Value,
                Memory = new Wire.MemoryStanding
                {
                    Wait = new Wire.MemoryWait
                    {
                        SinceUtc = DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture), FreeBytes = 2L << 30, NeedsBytes = 8L << 30,
                    },
                    Sequence = 1,
                },
            },
            cancellationToken: Ct);
        await seated.AskAsync(Seated.Billing, Rounding, Ct);

        var drawn = string.Join(' ', seated.Shell.Transcript.Drawn.Select(row => row.Trim()));

        Assert.Contains($"{Activities.RunningMark} billing@test is waiting for memory since", drawn, StringComparison.Ordinal);
        Assert.Contains("2.0 GB is left for new work and it needs 8.0 GB.", drawn, StringComparison.Ordinal);
        Assert.Contains(TranscriptRegion.WaitAct, drawn, StringComparison.Ordinal);
        Assert.Empty(End(seated));
    }

    [Fact]
    public async Task It_says_why_opens_the_steps_copies_the_command_and_goes_once_it_is_right()
    {
        await using var seated = await Seated.OpenAsync(Ct);
        using var channel = GrpcChannel.ForAddress(seated.Address);
        var nodes = new Wire.Nodes.NodesClient(channel);
        using var join = nodes.Join(
            new Wire.JoinRequest
            {
                ProtocolVersion = Parley.Core.ProtocolVersion.Current, Machine = "test", StartableRoles = { "billing" }, ReportsTurns = true,
            },
            cancellationToken: Ct);
        Assert.True(await join.ResponseStream.MoveNext(Ct));

        await SayAsync(nodes, 1, new Wire.SetupProblem { Kind = Wire.SetupProblemKind.OldFormat, Path = "C:/src/billing/.mcp.json" });
        await seated.AskAsync(Seated.Billing, Rounding, Ct);

        var end = End(seated);
        Assert.Equal($"{Activities.StoppedMark} billing@test is not working: its setup is out of date.", end[0]);
        Assert.Contains("It has not collected your message yet. It is kept.", string.Join(' ', end.Select(row => row.Trim())), StringComparison.Ordinal);
        Assert.Equal("What to do (Alt+y)", end[^1].Trim());

        // A copy of the conversation is what was said in it.
        Assert.DoesNotContain("is not working", seated.Shell.Transcript.Written, StringComparison.Ordinal);

        var copied = new List<string>();
        seated.Shell.Copier = (_, text) =>
        {
            copied.Add(text);

            return true;
        };
        seated.Focus<TranscriptRegion>();
        seated.Session.Press(Key.Y.WithAlt);

        var steps = Assert.IsType<RunnerHelpView>(seated.Session.App.TopRunnableView);
        Assert.Equal("Fix billing’s setup on test", steps.Title);

        seated.Session.Press(Key.C.WithAlt);
        Assert.Equal(["parley repair billing"], copied);
        seated.Session.Press(Key.Esc);
        Assert.IsNotType<RunnerHelpView>(seated.Session.App.TopRunnableView);

        // Put right: the line and its command go at the next read.
        await SayAsync(nodes, 2, problem: null);
        await Walking.GoAsync(seated.Shell, Viewing.Conversation, Rounding);
        await seated.Shell.Settled;

        Assert.Empty(End(seated));
        Assert.DoesNotContain(seated.Shell.Actions(), action => action.Label == RunnerHelpView.Heading);
    }
}
