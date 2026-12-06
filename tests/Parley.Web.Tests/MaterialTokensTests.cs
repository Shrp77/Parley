using System.Net;
using System.Text.RegularExpressions;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>
/// The console's colours, type and fonts come from one set of Material 3 tokens (specs/035-material-3-web-ui), so a rule
/// that names a colour of its own is the console drifting back to looking like several products.
/// </summary>
[Integration]
public sealed partial class MaterialTokensTests
{
    private const string OlderNames = "/* The console's older names,";

    private static readonly string[] Roles =
    [
        "primary", "on-primary", "primary-container", "on-primary-container", "secondary", "on-secondary", "secondary-container",
        "on-secondary-container", "tertiary", "on-tertiary", "error", "on-error", "error-container", "on-error-container",
        "surface", "on-surface", "on-surface-variant", "surface-container-lowest", "surface-container-low", "surface-container",
        "surface-container-high", "surface-container-highest", "outline", "outline-variant", "inverse-surface",
        "inverse-on-surface", "inverse-primary",
    ];

    [GeneratedRegex(@"#[0-9a-fA-F]{3,8}\b|rgba?\(|hsla?\(")]
    private static partial Regex AColour();

    private static string Layout => ScriptSource.Page("src/Parley.Web/Pages/Shared/_Layout.cshtml");

    private static string Light => Layout[..Layout.IndexOf("@@media (prefers-color-scheme: dark)", StringComparison.Ordinal)];

    private static string Dark
    {
        get
        {
            var start = Layout.IndexOf("@@media (prefers-color-scheme: dark)", StringComparison.Ordinal);

            return Layout[start..Layout.IndexOf(OlderNames, start, StringComparison.Ordinal)];
        }
    }

    [Fact]
    public void Every_colour_role_is_defined_for_light_and_for_dark()
    {
        foreach (var role in Roles)
        {
            Assert.Matches($"--md-sys-color-{role}: #[0-9a-f]{{6}};", Light);
            Assert.Matches($"--md-sys-color-{role}: #[0-9a-f]{{6}};", Dark);
        }
    }

    [Fact]
    public void Dark_chosen_on_the_settings_page_is_the_same_dark_the_system_gives()
    {
        static string Tokens(string block) =>
            string.Join('\n', block.Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith("--md-", StringComparison.Ordinal)));

        var system = Dark[..Dark.IndexOf(":root[data-theme=\"dark\"] {", StringComparison.Ordinal)];
        var chosen = Dark[Dark.IndexOf(":root[data-theme=\"dark\"] {", StringComparison.Ordinal)..];
        chosen = chosen[..chosen.IndexOf('}', StringComparison.Ordinal)];

        Assert.Contains(":root:not([data-theme=\"light\"]) {", system, StringComparison.Ordinal);
        Assert.NotEmpty(Tokens(chosen));
        Assert.Equal(Tokens(system), Tokens(chosen));
    }

    [Fact]
    public void The_colours_are_frost_as_the_person_chose()
    {
        // The person chose Direction B, Frost, on 2026-11-24 (specs/042-theme-and-layout-refresh/decision.md), in place of
        // the scheme seeded from #2b5cd9. Its colours come from directions/generate.py; this pins that they landed.
        Assert.Contains("--md-sys-color-primary-container: #cfe5fe;", Light, StringComparison.Ordinal);
        Assert.DoesNotContain("#2b5cd9", Light, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("src/Parley.Web/Pages/Shared/_Layout.cshtml")]
    [InlineData("src/Parley.Web/Pages/Conversations/Detail.cshtml")]
    [InlineData("src/Parley.Web/Pages/Index.cshtml")]
    [InlineData("src/Parley.Web/Pages/Projects/Enrol.cshtml")]
    public void No_rule_outside_the_tokens_names_a_colour_of_its_own(string page)
    {
        var text = ScriptSource.Page(page);
        var rules = page.EndsWith("_Layout.cshtml", StringComparison.Ordinal) ? text[text.IndexOf(OlderNames, StringComparison.Ordinal)..] : text;

        // The one exception: a <select>'s chevron, drawn as an image for browsers that cannot restyle the control, where
        // an image cannot read a custom property. It is a mid grey that reads in both themes.
        var offending = rules
            .Split('\n')
            .Where(line => !line.Contains("url(\"data:image/svg+xml", StringComparison.Ordinal))
            .Where(line => !line.TrimStart().StartsWith("--md-", StringComparison.Ordinal))
            .Where(line => AColour().IsMatch(line.Replace("href=\"#", string.Empty, StringComparison.Ordinal)
                .Replace("#m", string.Empty, StringComparison.Ordinal).Replace("#main", string.Empty, StringComparison.Ordinal)))
            .Where(line => !Regex.IsMatch(line, @"#[a-z][a-z-]*\s*\{|getElementById|querySelector|location\.hash|""#", RegexOptions.None, TimeSpan.FromSeconds(1)))
            .ToList();

        Assert.Empty(offending);
    }

    [Fact]
    public void Text_is_set_in_roboto_flex_on_the_type_scale()
    {
        Assert.Contains("font-family: \"Roboto Flex\";", Layout, StringComparison.Ordinal);
        Assert.Contains("src: url(\"/brand/roboto-flex.woff2\")", Layout, StringComparison.Ordinal);
        Assert.Matches(@"body \{\s*font: var\(--md-sys-typescale-body-medium\);", Layout);
    }

    [Theory]
    [InlineData("/brand/roboto-flex.woff2", "font/woff2")]
    [InlineData("/brand/roboto-flex-license.txt", "text/plain")]
    [InlineData("/brand/tokens.css", "text/css")]
    [InlineData("/brand/components.css", "text/css")]
    public async Task The_typeface_its_licence_and_the_stylesheets_are_served_from_the_console_itself(string path, string type)
    {
        using var console = new TranscriptConsole();
        using var client = console.CreateClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith(type, response.Content.Headers.ContentType!.ToString(), StringComparison.Ordinal);
        Assert.True((await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken)).Length > 1000);
    }

    /// <summary>Each brand route serves its own file, byte for byte: a route pointed at another file of the same type and
    /// size would draw the console with no tokens or the wrong face, and type and length alone cannot tell (lens 3 run 9
    /// on #115).</summary>
    [Theory]
    [InlineData("/brand/icon.png", "icon.png")]
    [InlineData("/brand/wordmark.png", "wordmark.png")]
    [InlineData("/brand/material-symbols.woff2", "material-symbols.woff2")]
    [InlineData("/brand/roboto-flex.woff2", "roboto-flex.woff2")]
    [InlineData("/brand/roboto-flex-license.txt", "RobotoFlex-OFL.txt")]
    [InlineData("/brand/tokens.css", "tokens.css")]
    [InlineData("/brand/components.css", "components.css")]
    public async Task Each_brand_route_serves_its_own_file(string path, string file)
    {
        using var console = new TranscriptConsole();
        using var client = console.CreateClient();

        var served = await client.GetByteArrayAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);
        var expected = await File.ReadAllBytesAsync(InRepository(Path.Combine("src", "Parley.Web", "Brand", file)), TestContext.Current.CancellationToken);

        Assert.True(expected.AsSpan().SequenceEqual(served), $"{path} did not serve {file}");
    }

    private static string InRepository(string relative)
    {
        var directory = AppContext.BaseDirectory;

        while (directory is { Length: > 0 } && !File.Exists(Path.Combine(directory, "Parley.slnx")))
        {
            directory = Path.GetDirectoryName(directory);
        }

        Assert.NotNull(directory);

        return Path.Combine(directory!, relative);
    }

    /// <summary>A table too narrow for its columns becomes cards, measured on the table rather than the screen, so an
    /// upright tablet never scrolls one sideways (the person's Tab S4 on the Inbox, PR #115).</summary>
    /// <remarks>Every table's columns must fit the width the cards take over below: one wider would scroll sideways
    /// between its own width and that bound.</remarks>
    [Fact]
    public void A_table_that_does_not_fit_its_card_is_drawn_as_cards()
    {
        Assert.Contains(".dgrid { container: dgrid / inline-size; }", Layout, StringComparison.Ordinal);
        Assert.Matches(@"@@container dgrid \(max-width: 46rem\) \{\s*\.dgrid-inner \{ min-width: 0; \}", Layout);

        var pages = Directory.EnumerateFiles(InRepository(Path.Combine("src", "Parley.Web", "Pages")), "*.cshtml", SearchOption.AllDirectories);

        foreach (var page in pages)
        {
            foreach (System.Text.RegularExpressions.Match min in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(page), @"--min: ([0-9.]+)rem"))
            {
                Assert.True(
                    double.Parse(min.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) <= 46,
                    $"{Path.GetFileName(page)} draws a table {min.Groups[1].Value}rem wide, past the 46rem the cards take over below");
            }
        }
    }

    /// <summary>Waiting on you's widest layout fits the 46rem below which its narrower one takes over, so it never
    /// scrolls sideways between the two.</summary>
    /// <remarks>The Inbox's grid stays a grid instead of becoming cards, so the page-level <c>--min</c> check above does
    /// not see it. Its tracks' least widths, its gaps and its padding were 49rem once, and a window a little over 46rem
    /// scrolled the Reply column out of sight (gate round 4 on #132).</remarks>
    [Fact]
    public void Waiting_on_you_fits_before_its_narrow_layout_takes_over()
    {
        var css = File.ReadAllText(InRepository(Path.Combine("src", "Parley.Web", "Brand", "components.css")));

        var block = System.Text.RegularExpressions.Regex.Match(css, @"\.inbox-grid \.dgrid-head, \.inbox-grid \.dgrid-line \{([^}]*)\}");
        Assert.True(block.Success, "the inbox grid's widest layout was not found");
        Assert.Contains("@container dgrid (max-width: 46rem)", css, StringComparison.Ordinal);

        static double Rem(string text) => double.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

        var body = block.Groups[1].Value;
        var columns = System.Text.RegularExpressions.Regex.Match(body, @"grid-template-columns: ([^;]+);").Groups[1].Value;
        var tracks = System.Text.RegularExpressions.Regex.Matches(columns, @"minmax\(([0-9.]+)rem, [^)]+\)|([0-9.]+)rem");
        var gap = Rem(System.Text.RegularExpressions.Regex.Match(body, @"column-gap: ([0-9.]+)rem").Groups[1].Value);
        var sides = Rem(System.Text.RegularExpressions.Regex.Match(body, @"padding: [0-9.]+rem ([0-9.]+)rem").Groups[1].Value);

        Assert.Equal(6, tracks.Count);

        var least = tracks.Sum(track => Rem(track.Groups[1].Success ? track.Groups[1].Value : track.Groups[2].Value))
            + (gap * (tracks.Count - 1)) + (sides * 2);

        Assert.True(least <= 46, $"Waiting on you needs {least}rem at its least, past the 46rem its narrow layout takes over below");
    }

    /// <summary>The composer's To line is one line however long the names, so on a phone it never hides the conversation.</summary>
    /// <remarks>A long agent name wrapped a piece at a time, and the line grew until it took the screen (the person's
    /// report, exchange #64). Each name sits in a span the stylesheet cuts with an ellipsis, the chip carries it whole as
    /// its title, and on a phone the button beside the line is its icon alone.</remarks>
    [Fact]
    public void The_to_line_stays_one_line_whatever_the_names()
    {
        var css = File.ReadAllText(InRepository(Path.Combine("src", "Parley.Web", "Brand", "components.css")));
        var page = File.ReadAllText(InRepository(Path.Combine("src", "Parley.Web", "Pages", "Conversations", "Detail.cshtml")));

        Assert.Matches(@"\.composer-bar \.composer-to \{[^}]*flex-wrap: nowrap;[^}]*overflow-x: auto;[^}]*white-space: nowrap;", css);
        Assert.Matches(@"\.composer-to \.to-name \{[^}]*overflow: hidden;[^}]*text-overflow: ellipsis;[^}]*white-space: nowrap;", css);
        Assert.Matches(@"\.composer-to \.to-chip \{[^}]*min-width: 7rem;[^}]*max-width: 16rem;", css);
        Assert.Matches(@"@media \(max-width: 600px\) \{\s*\.composer-bar \.choose-to-label \{[^}]*clip-path: inset\(50%\);", css);

        Assert.Contains("chip.title = name;", page, StringComparison.Ordinal);
        Assert.Contains("label.className = \"to-name\";", page, StringComparison.Ordinal);
        Assert.Contains("<span class=\"choose-to-label\">Choose recipients</span>", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_control_shows_material_3s_focus_indicator()
    {
        Assert.Contains(":focus-visible { outline: 3px solid var(--md-sys-color-secondary); outline-offset: 2px; }", Layout, StringComparison.Ordinal);
    }

    [Fact]
    public void Buttons_hover_press_and_focus_through_state_layers()
    {
        foreach (var state in new[] { "hover", "focus", "pressed" })
        {
            Assert.Contains($"color-mix(in srgb, currentColor var(--md-sys-state-{state}), transparent)", Layout, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("filter: brightness", Layout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("src/Parley.Web/Pages/Conversations/Destroy.cshtml")]
    [InlineData("src/Parley.Web/Pages/Projects/Files.cshtml")]
    public void A_destructive_act_is_filled_in_the_error_colour(string page)
    {
        Assert.Contains("class=\"danger act\"", File.ReadAllText(RepositoryPath(page)), StringComparison.Ordinal);
        Assert.Contains("button.danger.act, .button.danger.act { --md-btn-container: var(--md-sys-color-error);", Layout, StringComparison.Ordinal);
    }

    [Fact]
    public void Labels_are_in_sentence_case()
    {
        var components = Layout[Layout.IndexOf("/* ---- Material 3 components", StringComparison.Ordinal)..];

        Assert.Matches(@"th, \.dgrid-head, \.grid-head[^{]*\{\s*text-transform: none;", components);
    }

    [Fact]
    public void Motion_stops_for_a_person_who_asks_for_less()
    {
        Assert.Matches(@"@@media \(prefers-reduced-motion: reduce\) \{\s*:root \{ --md-sys-motion-duration-short: 0ms;", Layout);
    }

    private static string RepositoryPath(string relative)
    {
        var directory = AppContext.BaseDirectory;

        while (directory is { Length: > 0 } && !File.Exists(Path.Combine(directory, "Parley.slnx")))
        {
            directory = Path.GetDirectoryName(directory);
        }

        Assert.NotNull(directory);

        return Path.Combine(directory!, relative);
    }
}
