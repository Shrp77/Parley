using Xunit;

namespace Parley.Web.Tests;

/// <summary>The navigation rail ends with Parley's settings and then the collapse button, always at the bottom.</summary>
/// <remarks>
/// <b>The owner, 2026-11-13:</b> collapsed, the expand button sat just under the last item instead of at the bottom where
/// the collapse button is when expanded, and Parley's Settings sat between the console's items and a project's, which
/// looked wrong inside a project. Put the button at the bottom always, with Settings just above it.
/// <b>The owner, 2026-11-25 (feature 042):</b> in a large window the button is drawn on the drawer's edge instead, part way
/// down. It stays last in the rail's markup, after the foot, so it is still the last thing a keyboard reaches in the rail.
/// </remarks>
[Integration]
public sealed class TheRailsFootTests
{
    [Fact]
    public async Task Inside_a_project_settings_and_the_toggle_come_after_the_projects_items()
    {
        using var console = new TranscriptConsole();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri("/?tab=agents&project=alpha", UriKind.Relative), TestContext.Current.CancellationToken);

        var foot = page.IndexOf("<nav class=\"rail-foot\"", StringComparison.Ordinal);
        // The rail's own item, the last before the foot: the folded project list draws the same link earlier (feature 042).
        var lastProjectItem = foot < 0 ? -1 : page.LastIndexOf("href=\"/Projects/Settings?project=alpha\"", foot, StringComparison.Ordinal);
        // The foot's own link: a phone's More, inside the sections above the foot, offers Settings too (feature 042).
        var settings = foot < 0 ? -1 : page.IndexOf("href=\"/Settings\"", foot, StringComparison.Ordinal);
        var toggle = page.IndexOf("id=\"rail-toggle\"", StringComparison.Ordinal);

        Assert.True(lastProjectItem >= 0 && foot >= 0 && settings >= 0 && toggle >= 0, "the rail's items, foot, settings or toggle were not drawn");
        Assert.True(lastProjectItem < foot, "the foot no longer comes after the project's items");
        Assert.True(foot < settings && settings < toggle, "Settings is no longer in the foot, just above the toggle");
        Assert.Equal(settings, page.LastIndexOf("href=\"/Settings\"", StringComparison.Ordinal));
    }

    [Fact]
    public void The_foot_is_pushed_to_the_bottom_and_nothing_pulls_the_toggle_up()
    {
        // Collapsed, the items' rule gave the toggle a margin of its own, which undid the margin that pushed it down.
        // The foot holds the push now, on a rule the collapsed one does not touch.
        var layout = ScriptSource.Page("src/Parley.Web/Pages/Shared/_Layout.cshtml");

        const string push = ".rail nav.rail-foot { flex: none; margin-top: auto;";
        // On a conversation its five buttons are above the foot and hold the push instead (feature 075).
        const string conversation = ".rail:has(.rail-conversation) > .rail-foot { margin-top: 0; }";

        Assert.Contains(push, layout, StringComparison.Ordinal);
        Assert.Contains(conversation, layout, StringComparison.Ordinal);
        Assert.Contains(".rail > .rail-conversation { flex: none; gap: 0; margin-top: auto; }", layout, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "rail-foot {",
            layout.Replace(push, string.Empty, StringComparison.Ordinal).Replace(conversation, string.Empty, StringComparison.Ordinal),
            StringComparison.Ordinal);
        Assert.Contains("<nav class=\"rail-foot\"", layout, StringComparison.Ordinal);
        Assert.True(
            layout.IndexOf("<nav class=\"rail-foot\"", StringComparison.Ordinal) < layout.IndexOf("id=\"rail-toggle\"", StringComparison.Ordinal),
            "the toggle no longer comes after the foot");
    }

    [Fact]
    public void A_low_window_takes_its_room_from_the_rows_spacing_and_never_from_their_names()
    {
        // In a window 720 high the folded rows were pressed together until the names lost the foot of their letters
        // (feature 075). They give up padding instead, all alike, and a menu that is still too long scrolls.
        var styles = ScriptSource.Styles();

        Assert.Matches(@"\.rail nav > a \{[^}]*flex: none;", styles);
        Assert.Matches(@"@@media \(max-height: 48rem\) \{ :root \{[^}]*--rail-pad-folded: 0\.125rem;", styles);
        Assert.Equal(2, styles.Split("min-height: var(--rail-row-folded); margin: 0; padding: var(--rail-pad-folded) 0;").Length - 1);
    }
}
