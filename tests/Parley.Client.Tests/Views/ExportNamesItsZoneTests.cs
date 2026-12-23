using Parley.Client.Rendering;
using Parley.Core;
using Xunit;

namespace Parley.Client.Tests.Views;

/// <summary>
/// That an exported file says which zone its times are in, and writes them in the one it says, as its reader's device does.
/// </summary>
/// <remarks>
/// A screen is read by the person in front of it. A file is read later and by other people, and one saying <c>2:52 PM</c>
/// without saying whose is worse than one saying it in UTC (specs/060-local-time, exchange #239).
/// </remarks>
[Unit]
public sealed class ExportNamesItsZoneTests
{
    private static readonly DateTimeOffset Sent = new(2026, 12, 14, 22, 52, 10, TimeSpan.Zero);

    [Fact]
    public void My_time_is_written_in_the_devices_format_and_named()
    {
        var written = Write(Clocks.LosAngeles, Message(Sent));

        Assert.Contains("\nTimes are Pacific Standard Time (PST, UTC-08:00).", written.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("[12/14/2026 2:52:10 PM] ", written, StringComparison.Ordinal);
        Assert.Contains("collected 12/14/2026 2:52:31 PM", written, StringComparison.Ordinal);
        Assert.DoesNotContain("2026-12-14", written, StringComparison.Ordinal);
    }

    [Fact]
    public void Utc_is_written_in_the_devices_format_too()
    {
        var written = Write(Clocks.LosAngeles.InUtc(), Message(Sent));

        Assert.Contains("Times are UTC.", written, StringComparison.Ordinal);
        Assert.Contains("[12/14/2026 10:52:10 PM] ", written, StringComparison.Ordinal);
        Assert.DoesNotContain("2026-12-14", written, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_that_crosses_a_clock_change_names_both()
    {
        var written = Write(Clocks.LosAngeles, Message(Sent.AddMonths(-3)), Message(Sent));

        Assert.Contains(
            "Times are Pacific Daylight Time (PDT, UTC-07:00) and Pacific Standard Time (PST, UTC-08:00), each by its own date.",
            written,
            StringComparison.Ordinal);
        Assert.Contains("[9/14/2026 3:52:10 PM] ", written, StringComparison.Ordinal);
    }

    [Fact]
    public void Everything_else_the_file_dates_is_in_the_same_time()
    {
        var export = new ConversationExport(
            [Message(Sent)], [], Moves: [new MoveRecord(1, "alpha", "beta", "human-user@test", Sent, null, 1, [1])]);

        Assert.Contains("on 12/14/2026 2:52:10 PM.", Transcript.Write("alpha", "shop", export, Clocks.LosAngeles), StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_nobody_chose_a_time_for_is_utc()
    {
        var written = Transcript.Write("alpha", "shop", [Message(Sent)], []);

        Assert.Contains("Times are UTC.", written, StringComparison.Ordinal);
        Assert.Contains("[2026-12-14 22:52:10] ", written, StringComparison.Ordinal);
    }

    private static string Write(PersonClock clock, params Message[] messages) =>
        Transcript.Write("alpha", "shop", new ConversationExport(messages, []), clock);

    private static Message Message(DateTimeOffset sent) =>
        new(
            1, 1, MessageType.Request, AgentName.Create("orders@test"), AgentName.Create("billing@test"), "some-model-9",
            """{"ask":"a question"}""", "alpha", sent, sent.AddSeconds(21));
}
