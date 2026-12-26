using Xunit;

namespace Parley.Client.Tests;

/// <summary>
/// That the timeline beside a transcript leads to its messages, and that what it marks can be told without its colours.
/// </summary>
[Integration]
public sealed class TimelineMarksTests
{
    [Fact]
    public void Every_tick_on_the_timeline_lands_on_a_message()
    {
        // Razor reads `m@message.Id` in an attribute as an email address and emits it literally,
        // so the anchors rendered as the text "m@message.Id" and every tick pointed at nothing.
        // The page still looked right, which is why this is asserted rather than eyeballed.
        var markup = File.ReadAllText(
            RepositoryPath("src/Parley.Web/Pages/Conversations/_Conversation.cshtml"));

        Assert.Contains("id=\"@($\"m{message.Id}\")\"", markup, StringComparison.Ordinal);
        Assert.Contains("href=\"@($\"#m{message.Id}\")\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void An_abandoned_tick_differs_by_shape_and_not_only_by_colour()
    {
        // The rail is how you find an abandoned exchange in a long conversation. If the only
        // difference were the tint, a reader who cannot see it would have no rail at all.
        var layout = File.ReadAllText(
            RepositoryPath("src/Parley.Web/Brand/components.css"));

        var ghosted = layout[layout.IndexOf(".timeline .tick.ghosted", StringComparison.Ordinal)..];

        Assert.Contains("height", ghosted[..200], StringComparison.Ordinal);
        Assert.Contains("border", ghosted[..200], StringComparison.Ordinal);
    }

    [Fact]
    public void Selecting_a_message_can_be_matched_to_its_agent_without_reading_a_colour()
    {
        // The rail groups by hue, which is no grouping at all for a reader who cannot separate
        // the hues. Selecting a message marks the rest from that agent, and every signal that
        // does the marking survives colour blindness: the unmatched are dimmed, the matched are
        // outlined, and a sentence says how many and whose.
        //
        // Matched on the agent's own name rather than its palette slot, so the marking cannot
        // drift from whatever colour it happened to be given.
        // The markup is the partial the page and its follow read both render; the script that marks it stays on the
        // page, because a followed region is replaced and a script inside it would be run again on every swap.
        var markup = File.ReadAllText(
            RepositoryPath("src/Parley.Web/Pages/Conversations/_Conversation.cshtml"));
        var page = File.ReadAllText(
            RepositoryPath("src/Parley.Web/Pages/Conversations/Detail.cshtml"));

        Assert.Contains("data-agent=\"@message.From.Value\"", markup, StringComparison.Ordinal);
        Assert.Contains("'[data-agent=\"' + agent + '\"]'", page, StringComparison.Ordinal);
        Assert.Contains("id=\"kin\"", markup, StringComparison.Ordinal);
        Assert.Contains("role=\"status\"", markup, StringComparison.Ordinal);

        var layout = File.ReadAllText(
            RepositoryPath("src/Parley.Web/Brand/components.css"));

        Assert.Contains(".timeline.focused .tick:not(.kin)", layout, StringComparison.Ordinal);
        Assert.Contains("outline", layout, StringComparison.Ordinal);
    }

    /// <summary>Finds a path in the repository from wherever the tests run.</summary>
    /// <param name="relative">The path, relative to the repository root.</param>
    /// <returns>The absolute path.</returns>
    private static string RepositoryPath(string relative)
    {
        var directory = AppContext.BaseDirectory;

        while (directory is { Length: > 0 }
               && !File.Exists(Path.Combine(directory, "Parley.slnx")))
        {
            directory = Path.GetDirectoryName(directory);
        }

        Assert.NotNull(directory);

        return Path.Combine(directory!, relative);
    }
}
