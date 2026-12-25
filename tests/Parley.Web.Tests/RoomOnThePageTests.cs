using System.Text.RegularExpressions;
using Parley.Client.Rendering;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>
/// That a message on the conversation page can go to every agent of the project, and that the page says which of them took
/// part, as the terminal's room does (specs/026).
/// </summary>
/// <remarks>
/// Both surfaces read <see cref="RoomRoster"/> — one rule for who is offered — so they agree by construction; the room's
/// drawn rows are pinned by the terminal's tests and this pins the page: the others can be chosen in the message box and in
/// Choose recipients, and a retired agent, a console's seat and Parley's own are not among them.
/// </remarks>
[Integration]
public sealed partial class RoomOnThePageTests
{
    private const string Orders = "orders@test";
    private const string Billing = "billing@test";
    private const string Inventory = "inventory@test";
    private const string Ledger = "ledger@test";
    private const string Archive = "archive@test";

    private const string Others = $"aria-label=\"Others in {TranscriptConsole.Project}, not in it yet\"";

    private static readonly Uri PageUri = new(
        $"/Conversations/Detail?project={TranscriptConsole.Project}&id=shared", UriKind.Relative);

    [GeneratedRegex("data-for=\"([^\"]+)\"")]
    private static partial Regex Offered();

    private static Wire.RegistryRow Row(string name, Wire.AgentStatus status = Wire.AgentStatus.Active, string adapter = "claude-code") =>
        new()
        {
            Name = name,
            Adapter = adapter,
            Tier = Wire.AgentTier.Full,
            Status = status,
            Presence = Wire.AgentPresence.Running,
        };

    private static TranscriptConsole Project()
    {
        var console = new TranscriptConsole();

        console.Broker.Request(1, Orders, Billing, "Reconcile the September invoices.");

        console.Broker.Registry.AddRange(
        [
            Row(Orders), Row(Billing), Row(Inventory), Row(Ledger),
            Row(Archive, Wire.AgentStatus.Retired),
            Row("human-user@alpha", adapter: Parley.Core.PersonSeat.Adapter),
            Row("parley-facilitator@alpha", adapter: "parley-facilitator"),
        ]);

        return console;
    }

    private static async Task<string> PageAsync(TranscriptConsole console)
    {
        using var client = console.CreateClient();

        return await client.GetStringAsync(PageUri, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task The_agents_that_have_not_taken_part_can_be_ticked_and_stand_in_a_group_of_their_own()
    {
        using var console = Project();
        var page = await PageAsync(console);
        var from = page.IndexOf(Others, StringComparison.Ordinal);

        Assert.True(from > 0, "the agents not in it yet have no group");

        // Exactly those, so an agent that took part is never offered as one that did not.
        Assert.Equal(
            [Inventory, Ledger],
            Offered().Matches(page[from..page.IndexOf("</section>", from, StringComparison.Ordinal)]).Select(match => match.Groups[1].Value));

        foreach (var agent in new[] { Orders, Billing, Inventory, Ledger })
        {
            Assert.Contains($"name=\"Targets\" value=\"{agent}\"", page, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_retired_agent_the_persons_seat_and_Parley_are_not_offered()
    {
        using var console = Project();
        var page = await PageAsync(console);

        foreach (var agent in new[] { Archive, "human-user@alpha", "parley-facilitator@alpha" })
        {
            Assert.DoesNotContain($"value=\"{agent}\"", page, StringComparison.Ordinal);
            Assert.DoesNotContain($"data-for=\"{agent}\"", page, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_project_whose_agents_all_took_part_offers_nobody_else()
    {
        using var console = new TranscriptConsole();
        console.Broker.Request(1, Orders, Billing, "Reconcile the September invoices.");
        console.Broker.Registry.AddRange([Row(Orders), Row(Billing)]);

        Assert.DoesNotContain("not in it yet", await PageAsync(console), StringComparison.Ordinal);
    }
}
