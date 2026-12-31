using Parley.Client.Finding;
using Parley.Client.Rendering;
using Parley.Core;
using Parley.Tests;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Client.Tests;

/// <summary>What was typed, whom it is asked, in which order it comes and what is said of it (feature 084).</summary>
[Unit]
public sealed class FindingAcrossProjectsTests
{
    private static readonly Func<string, string?> Names =
        written => new[] { "alpha", "beta" }.FirstOrDefault(name => name.Equals(written, StringComparison.OrdinalIgnoreCase));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FindBrokers Three()
    {
        var brokers = new FindBrokers();
        brokers["alpha"].Lines.Add(FindBrokers.Line(351, "nightly-stock-report", "2026-12-22T16:10:00Z", open: true));
        brokers["beta"].Lines.Add(FindBrokers.Line(351, "first-import", "2026-12-29T14:35:00Z"));
        brokers["storefront"].Lines.Add(FindBrokers.Line(351, "spring-prices", "2026-12-01T10:48:00Z", to: "human-user@storefront", you: true));

        return brokers;
    }

    private static async Task<FindResult> Ask(FindBrokers brokers, string typed, string? within = null, bool asWords = false)
    {
        using var directory = brokers.Directory();

        return await FindReading.AskProjectsAsync(directory, FindQuery.Read(typed, directory.NamesForOneMessage(), within, asWords), cancellationToken: Ct).LastAsync(Ct);
    }

    // ---- what was typed

    [Theory]
    [InlineData("351", "351")]
    [InlineData("  #351 ", "351")]
    [InlineData("exchange 351", "351")]
    [InlineData("Exchange #351", "351")]
    [InlineData("alpha#351", "alpha#351")]
    [InlineData("ALPHA#351", "alpha#351")]
    [InlineData("exchange alpha#351", "alpha#351")]
    [InlineData("exchanges #349, #350 and #351", "349 350 351")]
    [InlineData("#350 beta#7", "350 beta#7")]
    [InlineData("#350, #350", "350")]
    [InlineData("999999999999999999", "999999999999999999")]
    public void A_number_is_read_in_every_form_a_message_uses(string typed, string expected)
    {
        var query = FindQuery.Read(typed, Names);

        Assert.Equal(expected, string.Join(' ', query.Numbers.Select(n => n.Project is null ? $"{n.Exchange}" : $"{n.Project}#{n.Exchange}")));
        Assert.Empty(query.Words);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("007")]
    [InlineData("9999999999999999999")]
    [InlineData("C#1")]
    [InlineData("2026 12")]
    [InlineData("exchange")]
    [InlineData("exchange rate")]
    [InlineData("alpha rounding")]
    [InlineData("#351 rounding")]
    [InlineData("shop/alpha#351")]
    [InlineData("351a")]
    public void Anything_else_is_words(string typed)
    {
        var query = FindQuery.Read(typed, Names);

        Assert.Empty(query.Numbers);
        Assert.Equal(HistoryText.AsciiLower(typed).Split(' '), query.Words);
    }

    [Fact]
    public void A_number_can_be_looked_for_as_a_word() =>
        Assert.Equal(["351"], FindQuery.Read("351", Names, asWords: true).Words);

    [Fact]
    public void Hidden_signs_and_line_breaks_are_spaces() =>
        Assert.Equal(["one", "two"], FindQuery.Read("one\r\n\u200Btwo\u202E", Names).Words);

    [Fact]
    public void Too_much_is_said_and_not_looked_for()
    {
        Assert.Contains("200 characters", FindQuery.Read(new string('a', 201), Names).Problem, StringComparison.Ordinal);
        Assert.Contains("8 different words", FindQuery.Read("a b c d e f g h i", Names).Problem, StringComparison.Ordinal);
        Assert.Null(FindQuery.Read("a A b B c C d D e", Names).Problem);
        Assert.Contains("10 exchanges", FindQuery.Read(string.Join(' ', Enumerable.Range(1, 11).Select(n => $"#{n}")), Names).Problem, StringComparison.Ordinal);
        Assert.True(FindQuery.Read("  ", Names).Empty);
    }

    // ---- the order, and what is marked

    [Fact]
    public async Task What_waits_on_the_person_is_first_then_what_is_open_then_the_rest()
    {
        var result = await Ask(Three(), "351");

        Assert.Equal(["storefront", "alpha", "beta"], result.Hits.Select(hit => hit.Project));
        Assert.Equal("3 projects have an exchange #351", FindWords.Heading(result));
        Assert.False(result.OneMarked);
    }

    [Fact]
    public async Task Several_numbers_come_in_the_order_typed()
    {
        var brokers = Three();
        brokers["alpha"].Lines.Add(FindBrokers.Line(9, "old", "2026-01-01T00:00:00Z"));

        var result = await Ask(brokers, "#9 #351");

        Assert.Equal([9L, 351, 351, 351], result.Hits.Select(hit => hit.Line.ExchangeId));
    }

    [Fact]
    public async Task A_named_project_alone_is_asked_and_its_exchange_marked()
    {
        var brokers = Three();
        var result = await Ask(brokers, "Alpha#351");

        Assert.Equal("alpha", Assert.Single(result.Hits).Project);
        Assert.True(result.OneMarked);
        Assert.Equal("One match", FindWords.Heading(result));
        Assert.Empty(brokers["beta"].Asked);
    }

    [Theory]
    [InlineData("down")]
    [InlineData("older")]
    public async Task One_match_is_not_marked_while_a_project_is_missing(string why)
    {
        var brokers = Three();
        brokers["beta"].Lines.Clear();
        brokers["storefront"].Lines.Clear();
        brokers["beta"].Down = why == "down";
        brokers["beta"].TooOld = why == "older";

        var result = await Ask(brokers, "351");

        Assert.Single(result.Hits);
        Assert.False(result.OneMarked);
    }

    [Fact]
    public async Task Answers_are_given_as_they_come_and_the_late_one_is_named()
    {
        var brokers = Three();
        var late = new TaskCompletionSource();
        brokers["beta"].Until = late.Task;
        using var directory = brokers.Directory();

        var seen = new List<FindResult>();

        await foreach (var result in FindReading.AskProjectsAsync(directory, FindQuery.Read("351", Names), cancellationToken: Ct))
        {
            seen.Add(result);

            if (result.Answers.Count == 2)
            {
                Assert.Equal("Still asking beta", FindWords.Asking(result));
                Assert.False(result.OneMarked);
                late.SetResult();
            }
        }

        Assert.Null(FindWords.Asking(seen[^1]));
        Assert.Equal(3, seen[^1].Hits.Count);
    }

    [Fact]
    public async Task Giving_up_gives_up_every_project()
    {
        var brokers = Three();
        brokers["beta"].Until = new TaskCompletionSource().Task;
        using var directory = brokers.Directory();
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        gone.CancelAfter(200);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await FindReading.AskProjectsAsync(directory, FindQuery.Read("351", Names), cancellationToken: gone.Token).LastAsync(gone.Token));
    }

    // ---- words

    [Fact]
    public async Task Words_bring_conversations_agents_and_messages_the_newest_first()
    {
        var brokers = Three();
        brokers["beta"].Conversations.Add(new Wire.FoundConversation { ConversationId = "price-rounding", AtUtc = "2026-10-17T15:44:00Z", Participants = { "billing@devbox", "human-user@beta", "billing@laptop" } });
        brokers["alpha"].Agents.AddRange(["rounding@devbox", "orders@devbox", "human-user@alpha"]);

        var result = await Ask(brokers, "Rounding");

        Assert.Equal(["beta", "alpha", "storefront"], result.Hits.Select(hit => hit.Project));
        Assert.Equal("rounding@devbox", Assert.Single(result.Agents).Agent.Value);
        Assert.Equal("billing@devbox, billing@laptop and you", FindWords.Who(Assert.Single(result.Conversations).Found));
        Assert.Equal(["rounding"], brokers["alpha"].Asked[0].Words);
    }

    [Fact]
    public async Task Older_messages_are_asked_for_only_where_some_were_not_read()
    {
        var brokers = Three();
        brokers["beta"].NextBefore = 77;
        brokers["beta"].ReadBackTo = "2026-11-12T12:00:00Z";
        brokers["beta"].Older.Add(FindBrokers.Line(3, "first-import", "2026-09-14T14:35:00Z"));
        using var directory = brokers.Directory();
        var query = FindQuery.Read("words", Names);

        var first = await FindReading.AskProjectsAsync(directory, query, cancellationToken: Ct).LastAsync(Ct);

        Assert.Equal("Look further back in beta", FindWords.Further(first));
        Assert.Contains(("beta", "back to Nov 12, 2026"), FindWords.Reach(first, Clocks.LosAngeles));
        Assert.Contains(("alpha", "all messages"), FindWords.Reach(first, Clocks.LosAngeles));
        Assert.False(first.Whole);

        var second = await FindReading.AskProjectsAsync(directory, query, new Dictionary<string, long> { ["beta"] = 77 }, cancellationToken: Ct).LastAsync(Ct);

        Assert.Equal(3, Assert.Single(second.Hits).Line.ExchangeId);
        Assert.Equal(["beta"], second.Asked);
        Assert.Equal(77, brokers["beta"].Asked[^1].Before);
        Assert.Null(FindWords.Further(second));
    }

    // ---- never a plain no

    [Fact]
    public async Task A_plain_no_is_said_only_when_every_project_was_asked()
    {
        var brokers = Three();
        var none = FindWords.None(await Ask(brokers, "9351"))!;

        Assert.Equal("No exchange #9351", none.Title);
        Assert.Equal("All 3 projects were asked.", none.Lines[0]);

        brokers["beta"].Down = true;
        var result = await Ask(brokers, "9351");
        none = FindWords.None(result)!;

        Assert.Equal("No exchange #9351 in 2 projects", none.Title);
        Assert.Equal("beta could not be asked, so it may be there.", Assert.Single(none.Lines));
        Assert.Equal(("beta is not running", "Ask beta again"), (FindWords.Missing(result)!.Title, FindWords.Missing(result)!.Again));
    }

    [Fact]
    public async Task Nothing_found_so_far_is_not_nothing()
    {
        var brokers = new FindBrokers();
        brokers["alpha"].NextBefore = 40;
        brokers["alpha"].ReadBackTo = "2026-11-12T12:00:00Z";
        _ = brokers["beta"];

        var none = FindWords.None(await Ask(brokers, "voucher"))!;

        Assert.Equal("Nothing found so far for “voucher”", none.Title);
        Assert.Equal("Older messages in alpha were not looked through yet, so it may still be there.", Assert.Single(none.Lines));

        brokers["alpha"].NextBefore = 0;
        none = FindWords.None(await Ask(brokers, "voucher"))!;

        Assert.Equal(("Nothing found for “voucher”", "All messages in 2 projects were looked through."), (none.Title, none.Lines[0]));
    }

    [Fact]
    public async Task A_project_that_did_not_answer_leaves_nothing_found_so_far()
    {
        var brokers = new FindBrokers();
        _ = brokers["alpha"];
        brokers["beta"].Down = true;

        Assert.StartsWith("Nothing found so far", FindWords.None(await Ask(brokers, "voucher"))!.Title, StringComparison.Ordinal);
        brokers["alpha"].Down = true;
        Assert.Equal("No project answered", FindWords.None(await Ask(brokers, "voucher"))!.Title);
        Assert.Equal("2 projects did not answer", FindWords.Missing(await Ask(brokers, "voucher"))!.Title);
    }

    [Fact]
    public async Task Looking_further_back_says_only_what_it_looked_through()
    {
        var brokers = new FindBrokers();
        _ = brokers["alpha"];
        _ = brokers["beta"];
        var query = FindQuery.Read("voucher", Names);
        var older = new Dictionary<string, long>(StringComparer.Ordinal) { ["alpha"] = 40, ["beta"] = 77 };

        async Task<FindNone> OlderAsync()
        {
            using var directory = brokers.Directory();
            FindResult? last = null;

            await foreach (var result in FindReading.AskProjectsAsync(directory, query, older, cancellationToken: TestContext.Current.CancellationToken))
            {
                last = result;
            }

            return FindWords.None(last!)!;
        }

        Assert.Equal("All older messages in alpha and beta were looked through now.", Assert.Single((await OlderAsync()).Lines));

        // beta is named beside this as missing, so nothing here may say that all was read.
        brokers["beta"].Down = true;
        Assert.Empty((await OlderAsync()).Lines);
    }

    [Fact]
    public async Task Of_several_numbers_the_one_nobody_has_is_named_once_every_project_answered()
    {
        var brokers = Three();
        var number = brokers["alpha"].Lines[0].ExchangeId;

        Assert.Equal("No exchange #9999.", FindWords.NotThere(await Ask(brokers, $"#{number}, #9999")));
        Assert.Null(FindWords.NotThere(await Ask(brokers, $"#{number}")));

        brokers["beta"].Down = true;
        Assert.Null(FindWords.NotThere(await Ask(brokers, $"#{number}, #9999")));
    }

    [Theory]
    [InlineData("exchange #351.")]
    [InlineData("#351,")]
    [InlineData("(#351)")]
    [InlineData("(exchange #351).")]
    public void The_sign_after_a_copied_number_is_no_part_of_it(string typed) =>
        Assert.Equal(351, Assert.Single(FindQuery.Read(typed, Names).Numbers).Exchange);

    [Theory]
    [InlineData("the rounding is wrong", "the rounding is wrong")]
    [InlineData("I looked at three of the orders, and it is the Rounding of the discount", "… orders, and it is the Rounding of the discount")]
    [InlineData("https://example.com/a-long-address-without-a-single-space/rounding/here", "… rounding/here")]
    [InlineData("nothing of the kind is said anywhere in this one", "nothing of the kind is said anywhere in this one")]
    public void One_line_of_a_message_begins_just_before_the_match(string snippet, string shown) =>
        Assert.Equal(shown, FindWords.Near(snippet, ["rounding"]));

    [Fact]
    public void What_was_refused_ends_in_one_full_stop() =>
        Assert.DoesNotContain("..", FindWords.Status(new FindResult(FindQuery.Read("a1 b1 c1 d1 e1 f1 g1 h1 i1 j1", Names), [], []), opens: false), StringComparison.Ordinal);

    [Fact]
    public async Task Two_named_projects_without_the_numbers_are_named()
    {
        var none = FindWords.None(await Ask(Three(), "alpha#9, beta#8"))!;

        Assert.Equal("alpha and beta were asked.", none.Lines[0]);
    }

    [Fact]
    public void A_project_that_could_not_be_listed_makes_no_plain_no()
    {
        var none = FindWords.None(new FindResult(FindQuery.Read("9351", Names), ["alpha"], [new ProjectFound("alpha", FindMiss.None, FindPage.Nothing, [])], unlisted: "A file could not be read."))!;

        Assert.Equal("No exchange #9351 in 1 project", none.Title);
        Assert.Equal("Some projects could not be asked, so it may be there.", Assert.Single(none.Lines));
    }

    [Fact]
    public async Task An_older_broker_is_said_to_be_older_and_makes_no_plain_no()
    {
        var brokers = Three();
        brokers["beta"].TooOld = true;
        var result = await Ask(brokers, "9351");

        Assert.Equal("beta can’t be searched yet", FindWords.Missing(result)!.Title);
        Assert.Equal("No exchange #9351 in 2 projects", FindWords.None(result)!.Title);
    }

    [Fact]
    public async Task The_named_project_says_that_it_has_none()
    {
        Assert.Equal("alpha has no exchange #9", FindWords.None(await Ask(Three(), "alpha#9"))!.Title);
        Assert.Equal("beta has no exchange #9", FindWords.None(await Ask(Three(), "9", within: "beta"))!.Title);
    }

    [Fact]
    public async Task A_search_calls_nothing_that_could_deliver_mail_or_take_a_seat()
    {
        var brokers = Three();
        await Ask(brokers, "351");
        await Ask(brokers, "words");

        Assert.Equal(["DescribeRegistry", "Find"], brokers.Called.Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_reader_hears_the_count_and_who_is_missing()
    {
        var query = FindQuery.Read("351", Names);
        ProjectFound Found(string name, FindMiss miss, params FoundLine[] lines) => new(name, miss, FindPage.Nothing with { Lines = lines }, []);
        var line = new FoundLine(351, 1, "c", AgentName.Create("orders@devbox"), AgentName.Create("billing@devbox"), default, "", ExchangeState.Open, null, null, false, false);

        Assert.Equal("One match. Enter opens it.", FindWords.Status(new FindResult(query, ["alpha"], [Found("alpha", FindMiss.None, line)]), opens: true));
        Assert.Equal("One result. beta did not answer.", FindWords.Status(new FindResult(query, ["alpha", "beta"], [Found("alpha", FindMiss.None, line), Found("beta", FindMiss.NoAnswer)]), opens: true));
        Assert.Equal("One match.", FindWords.Status(new FindResult(query, ["alpha"], [Found("alpha", FindMiss.None, line)]), opens: false));
    }

    [Theory]
    [InlineData(ExchangeOutcome.Complete, "Done")]
    [InlineData(ExchangeOutcome.Blocked, "Blocked")]
    [InlineData(ExchangeOutcome.Closed, "Closed")]
    [InlineData(ExchangeOutcome.Settled, "Settled in #9")]
    [InlineData(ExchangeOutcome.Accepted, "Closed")]
    [InlineData(ExchangeOutcome.Withdrawn, "Withdrawn")]
    public void Every_way_an_exchange_ends_has_its_word(ExchangeOutcome outcome, string word) =>
        Assert.Equal(word, ExchangeStanding.Of(ExchangeState.Closed, outcome, 9).Word);
}
