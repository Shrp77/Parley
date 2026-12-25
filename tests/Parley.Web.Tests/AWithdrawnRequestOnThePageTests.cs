using System.Net;
using System.Text.RegularExpressions;
using Parley.Core;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>
/// A request its agent withdrew shows who, when and why on its own entry, in a conversation and in the Inbox's Closed list
/// (SPEC.md §5.6, specs/074-withdraw-own-request).
/// </summary>
/// <remarks>The reasons never say "withdrawn", so a page that read the words rather than the record could not pass.</remarks>
[Integration]
public sealed class AWithdrawnRequestOnThePageTests
{
    private const string Orders = "orders@test";
    private const string Person = "human-user@" + TranscriptConsole.Project;

    private static readonly Uri PageUri = new(
        $"/Conversations/Detail?project={TranscriptConsole.Project}&id=shared", UriKind.Relative);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Exchange 1 is a to-do and 3 an ordinary question; orders withdrew both.</summary>
    private static TranscriptConsole Withdrawn()
    {
        var console = new TranscriptConsole();

        foreach (var (id, ask, reason) in new[] { (1L, "Merge PR 152", "It is **merged**."), (3L, "Old invoices too?", "The import covers them.") })
        {
            console.Broker.Request(id, Orders, Person, ask);
            console.Broker.Messages.Add(new Wire.Message
            {
                Id = id + 1,
                ExchangeId = id,
                Type = Wire.MessageType.Clarify,
                From = Orders,
                To = Person,
                ResponderModel = "test",
                PayloadJson = $$"""{"text":"{{reason}}"}""",
                ConversationId = "shared",
                CreatedUtc = "2026-09-16T10:05:00Z",
            });

            var snapshot = console.Broker.Exchanges.Single(e => e.ExchangeId == id);

            snapshot.State = Wire.ExchangeState.Closed;
            snapshot.Outcome = Wire.ExchangeOutcome.Withdrawn;
            snapshot.ClosedUtc = "2026-09-16T10:05:00Z";
            snapshot.Requester = Orders;
        }

        console.Broker.Exchanges.Single(e => e.ExchangeId == 1).RequestGroup = ResultTodos.GroupFor(90);

        return console;
    }

    private static async Task<string> PageAsync(TranscriptConsole console)
    {
        using var client = console.CreateClient();

        return await client.GetStringAsync(PageUri, Ct);
    }

    private static string Entry(string page, long id)
    {
        var at = page.IndexOf($"<li id=\"m{id}\" ", StringComparison.Ordinal);

        Assert.True(at > 0, $"no message {id}");

        return page[at..page.IndexOf("</li>", at, StringComparison.Ordinal)];
    }

    private static string Read(string html) => Regex.Replace(
        WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", string.Empty, RegexOptions.None, TimeSpan.FromSeconds(2))),
        "\\s+",
        " ",
        RegexOptions.None,
        TimeSpan.FromSeconds(2));

    [Theory]
    [InlineData(1L, "It is merged.")]
    [InlineData(3L, "The import covers them.")]
    public async Task The_request_says_who_when_and_why_and_its_chip_says_withdrawn(long id, string reason)
    {
        using var console = Withdrawn();

        var entry = Entry(await PageAsync(console), id);
        var pill = Regex.Match(entry, "<p class=\"todo-state closed-by\".*?</p>", RegexOptions.Singleline, TimeSpan.FromSeconds(2)).Value;

        Assert.Contains("Withdrawn by orders ·", Read(pill), StringComparison.Ordinal);
        Assert.Contains($"d=\"{TodoIcons.Undo}\"", pill, StringComparison.Ordinal);
        Assert.Contains("Nothing waits on you.", pill, StringComparison.Ordinal);
        Assert.DoesNotContain("The agent was told", entry, StringComparison.Ordinal);

        Assert.Contains("class=\"xc settled\"", entry, StringComparison.Ordinal);
        Assert.Contains($"#{id} · Withdrawn", Read(entry), StringComparison.Ordinal);
        Assert.Contains($"#{id}, withdrawn by orders", Read(entry), StringComparison.Ordinal);

        // Drawn as a message is, beneath the ending, with the anchor a link to the exchange's last message uses.
        var why = entry[entry.IndexOf($"<div class=\"withdrawn-why\" id=\"m{id + 1}\">", StringComparison.Ordinal)..];

        Assert.Contains(reason, Read(why), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_reason_is_no_entry_of_its_own_and_nothing_waits_on_the_person()
    {
        using var console = Withdrawn();

        var page = await PageAsync(console);

        foreach (var note in new[] { 2, 4 })
        {
            Assert.DoesNotContain($"<li id=\"m{note}\"", page, StringComparison.Ordinal);
            Assert.DoesNotContain($"href=\"#m{note}\"", page, StringComparison.Ordinal);
            Assert.Single(Regex.Matches(page, $"id=\"m{note}\""));
        }

        Assert.DoesNotContain("<strong>Waiting on you</strong>", page, StringComparison.Ordinal);
        Assert.Contains("<dt>To-do</dt>", Entry(page, 1), StringComparison.Ordinal);
        Assert.DoesNotContain("<dt>To-do</dt>", Entry(page, 3), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reason_that_outlived_its_request_is_an_entry_with_the_ending_on_it()
    {
        using var console = Withdrawn();

        console.Broker.Messages.Remove(console.Broker.Messages.Single(m => m.Id == 3));

        var entry = Entry(await PageAsync(console), 4);

        Assert.Contains("Withdrawn by orders ·", Read(entry), StringComparison.Ordinal);
        Assert.Contains("Reason for withdrawing", Read(entry), StringComparison.Ordinal);
        Assert.DoesNotContain("withdrawn-why", entry, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(entry, "The import covers them\\."));
    }
}
