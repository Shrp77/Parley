using Xunit;

namespace Parley.Web.Tests;

/// <summary>A page whose icon font did not arrive asks for it again, rather than showing pieces of words until it is reloaded.</summary>
/// <remarks>The person's report, exchange #413. That the browser then draws the icons was checked in a browser with the font's requests refused.</remarks>
[Integration]
public sealed class TheIconFontIsAskedForAgainTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_page_asks_again_for_the_font_its_icons_are_drawn_with()
    {
        using var console = new TranscriptConsole();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri("/", UriKind.Relative), Ct);
        var css = await client.GetStringAsync(new Uri("/brand/components.css", UriKind.Relative), Ct);
        var at = page.IndexOf("<script data-icon-font>", StringComparison.Ordinal);

        // After the stylesheet that names the font: before it, the browser knows of no font to ask about.
        Assert.True(at > page.IndexOf("/brand/components.css", StringComparison.Ordinal));
        Assert.Contains("family = \"Material Symbols Outlined\"", page[at..], StringComparison.Ordinal);
        Assert.Contains("font-family: \"Material Symbols Outlined\"", css, StringComparison.Ordinal);

        // The address it asks again at is one the console answers with the font.
        using var font = await client.GetAsync(new Uri("/brand/material-symbols.woff2?again=1", UriKind.Relative), Ct);

        Assert.Contains("/brand/material-symbols.woff2?again=", page[at..], StringComparison.Ordinal);
        Assert.Equal("font/woff2", font.Content.Headers.ContentType?.MediaType);
    }
}
