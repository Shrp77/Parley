using System.Text.Json;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>
/// The conversation page marks an agent's Request done with one press, as the Inbox does (owner, exchanges #133 and #144).
/// </summary>
public sealed partial class AttachingToTheComposerTests
{
    private static JsonElement OnlyEntry(Transport.ResultRequest result)
    {
        using var payload = JsonDocument.Parse(result.PayloadJson);

        return payload.RootElement.GetProperty("outcomes").EnumerateArray().Single().Clone();
    }

    [Fact]
    public async Task Mark_as_done_sends_the_done_result_with_no_words()
    {
        using var console = Seated();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri(Page, UriKind.Relative), Ct);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token().Match(page).Groups[1].Value,
            ["Finishing"] = "12",
            ["Pressed"] = "MarkDone",
        });

        using var response = await client.PostAsync(new Uri(Page + "&handler=MarkDone", UriKind.Relative), form, Ct);
        var after = await response.Content.ReadAsStringAsync(Ct);

        var result = Assert.Single(console.Broker.Resulted);
        var entry = OnlyEntry(result);

        Assert.Equal(12, result.ExchangeId);
        Assert.Equal("done", entry.GetProperty("outcome").GetString());
        Assert.False(entry.TryGetProperty("text", out _), "words were made up for the person");
        Assert.DoesNotContain("Close without answering", after, StringComparison.Ordinal);
        Assert.Empty(console.Broker.ClosedUnanswered);
    }

    [Fact]
    public async Task Mark_as_done_that_went_leaves_the_composer_as_the_person_had_it()
    {
        // Exchange #257: the entry shows how it ended, so a composer forced open to say so again covered where they pressed.
        using var console = Seated();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri(Page, UriKind.Relative), Ct);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token().Match(page).Groups[1].Value,
            ["Finishing"] = "12",
            ["Pressed"] = "MarkDone",
        });

        using var response = await client.PostAsync(new Uri(Page + "&handler=MarkDone", UriKind.Relative), form, Ct);
        var after = await response.Content.ReadAsStringAsync(Ct);

        Assert.Single(console.Broker.Resulted);
        Assert.Contains("data-keep-open=\"false\"", after, StringComparison.Ordinal);
        Assert.Contains("class=\"sent-info\"", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reply_closed_as_done_may_go_with_an_empty_box()
    {
        using var console = Seated();

        await PostAsync(console, string.Empty, [("ReplyTo", "12"), ("Outcome", "done")]);

        Assert.Equal("done", OnlyEntry(Assert.Single(console.Broker.Resulted)).GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Any_other_outcome_still_needs_words()
    {
        using var console = Seated();

        var page = await PostAsync(console, string.Empty, [("ReplyTo", "12"), ("Outcome", "answered")]);

        Assert.Empty(console.Broker.Resulted);
        Assert.Contains("Nothing was written, so nothing was sent.", page, StringComparison.Ordinal);
    }
}
