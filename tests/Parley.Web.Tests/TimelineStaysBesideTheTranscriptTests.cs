using System.Text.RegularExpressions;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>That the minimap stays in the column beside the transcript when a tick is chosen.</summary>
/// <remarks>
/// The conversation is a two-column grid. The note that says whose messages a chosen tick marks is hidden while empty,
/// and when it was a grid cell of its own, filling it moved it into the second column and pushed the rail onto a new
/// row below the whole transcript: to a reader, the timeline vanished. The note and the rail now share one box, and the
/// grid has exactly two children, so nothing the script writes can move the rail. The script is not run here; what is
/// held is the structure it cannot break.
/// </remarks>
[Integration]
public sealed class TimelineStaysBesideTheTranscriptTests
{
    private static readonly Uri PageUri = new(
        $"/Conversations/Detail?project={TranscriptConsole.Project}&id=shared", UriKind.Relative);

    [Fact]
    public async Task The_note_and_the_rail_are_one_box_after_the_transcript()
    {
        using var console = new TranscriptConsole();

        console.Broker.Request(1, "orders@test", "billing@test", "Which rate applies?");

        using var client = console.CreateClient();

        var page = await client.GetStringAsync(PageUri, TestContext.Current.CancellationToken);
        var shape = new Regex(
            """</ol>\s*(?:@?\*[\s\S]*?\*@?\s*)?<div class="minimap">\s*<p id="kin"[^>]*></p>\s*<nav class="timeline"[\s\S]*?</nav>\s*</div>\s*</div>""",
            RegexOptions.None,
            TimeSpan.FromSeconds(5));

        Assert.Matches(shape, page);
        Assert.Single(Regex.Matches(page, "id=\"kin\"", RegexOptions.None, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void The_note_is_solid_over_the_messages_breaks_a_long_name_and_counts_the_entries_alone()
    {
        var css = ScriptSource.Page("src/Parley.Web/Brand/components.css");

        // Above the conversation it lies over the messages, and with nothing behind it both were unreadable. Beside it, one
        // long address widened the page.
        Assert.Matches(@"\.minimap \.kin-note \{[^}]*background: var\(--md-sys-color-surface-container-low\);", css);
        Assert.Matches(@"\n\.kin-note \{[^}]*min-width: 0;[^}]*overflow-wrap: anywhere;", css);

        // Marked as a jump begins too. A wider border broke the words of every marked message into other lines: 480 pixels with a
        // hundred of them, and the jump ended that far from its message.
        Assert.Matches(@"\nli\.turn\.kin \.bubble \{ background-image: linear-gradient\([^}]*\); background-size: 4px 100%; background-repeat: no-repeat; \}", css);
        Assert.Single(Regex.Matches(css, @"li\.turn[^{},]*\.kin[^{},]*\{", RegexOptions.None, TimeSpan.FromSeconds(5)));

        // Filled once a jump has begun, so in the page's flow it pushed the message off the place the jump was going to.
        Assert.Matches(@"\.minimap \.kin-note \{ position: absolute; top: 100%;", css);

        // A tick and a message's Reply to this name the agent too, so counting whatever names it counted buttons.
        ScriptSource.Once(
            ScriptSource.Code(ScriptSource.Page("src/Parley.Web/Pages/Conversations/Detail.cshtml"), "marked in the timeline"),
            "var count = [].filter.call(kin, function (el) { return el.matches(\"li.turn\"); }).length;",
            "the note counts something other than the agent's entries");
    }
}
