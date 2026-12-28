using Parley.Client.Views;
using Parley.Core;
using Xunit;

namespace Parley.Client.Tests.Views;

/// <summary>The words for a conversation's state, and for what archiving left (FR-004, FR-009).</summary>
[Unit]
public sealed class StateTagsTests
{
    private static readonly AgentName Orders = AgentName.Create("orders@here");

    private static AgentName[] Agents(string names) => [.. names.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(AgentName.Create)];

    [Theory]
    [InlineData("", false, false, "")]
    [InlineData("", false, true, "Open")]
    [InlineData("", true, true, "Waiting on you")]
    [InlineData("orders@here", false, true, "Working: orders")]
    [InlineData("orders@here", false, false, "Working: orders")]
    [InlineData("orders@here", true, true, "Working: orders|Waiting on you")]
    [InlineData("orders@here billing@here", false, false, "Working: orders and billing")]
    [InlineData("orders@here billing@here inventory@here sales@here", false, false, "Working: orders, billing and 2 more")]
    [InlineData("orders@here orders@there", false, false, "Working: orders@here and orders@there")]
    public void The_tags_say_who_works_then_that_it_waits_on_you_and_open_only_alone(string working, bool waits, bool open, string says) =>
        Assert.Equal(says, string.Join('|', StateTags.Of(Agents(working), waits, open, [Orders]).Select(tag => tag.Words)));

    [Fact]
    public void An_agent_that_shares_its_role_with_another_in_the_conversation_is_named_in_full() =>
        Assert.Equal("Working: orders@here", Assert.Single(StateTags.Of([Orders], false, false, Agents("orders@here orders@there"))).Words);

    [Fact]
    public void A_row_and_its_description_say_the_same()
    {
        ConversationSummary listed = new(
            "prices", [Orders], 2, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, HasOpenExchange: true, Archived: false, Working: [Orders], WaitsOnPerson: true);
        var row = Assert.Single(ConversationsView.Rows([listed]));

        Assert.Equal(StateTags.Of(listed), row.Tags);
        Assert.Equal(["Working: orders", "Waiting on you"], ConversationsView.Describe(row).Skip(3));
    }

    private static ConversationLeft Left(string id, bool unknown = false, string agents = "orders@here") => new(id, Agents(agents), unknown);

    [Fact]
    public void Archiving_says_what_it_did_and_names_what_it_left()
    {
        Assert.Equal(
            "2 conversations archived. spring-prices was left, because orders is working on it.",
            ArchiveWords.Say(new ArchiveOutcome(2, 0, 0, [Left("spring-prices")])));
        Assert.Equal("1 conversation archived. It was agent-to-agent.", ArchiveWords.Say(new ArchiveOutcome(1, 1, 0, [])));
        Assert.Equal("3 conversations archived. 2 of them were agent-to-agent.", ArchiveWords.Say(new ArchiveOutcome(3, 2, 0, [])));
        Assert.Equal("Nothing was archived.", ArchiveWords.Say(new ArchiveOutcome(0, 0, 0, [])));
    }

    [Fact]
    public void Each_of_three_left_is_named_with_why_and_more_are_counted()
    {
        Assert.Equal(
            [
                "a was left, because orders and billing are working on it.",
                "b was left, because orders is working on it.",
                "c was left, because Parley can’t tell whether orders is working on it.",
            ],
            ArchiveWords.Left([Left("a", agents: "orders@here billing@here"), Left("b"), Left("c", unknown: true)]));
        Assert.Equal(
            ["4 were left, because agents are working on them."], ArchiveWords.Left([Left("a"), Left("b"), Left("c"), Left("d")]));
        Assert.Equal(
            ["1 was left, because an agent is working on it.", "3 were left, because Parley can’t tell whether agents are working on them."],
            ArchiveWords.Left([Left("a"), Left("b", true), Left("c", true), Left("d", true)]));
    }
}
