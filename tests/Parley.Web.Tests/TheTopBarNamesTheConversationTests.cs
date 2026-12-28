using System.Text.RegularExpressions;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>
/// The top bar names the conversation a page is for, beside its project, and names none on a page that is for none.
/// </summary>
/// <remarks>
/// <b>Feature 042.</b> The name stays in sight however far the transcript is scrolled. Found by review: the guard that draws
/// it could be made never to draw it, and every test passed.
/// </remarks>
[Integration]
public sealed class TheTopBarNamesTheConversationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_conversations_page_names_it_beside_its_project()
    {
        var where = await WhereAsync($"/Conversations/Detail?project={TranscriptConsole.Project}&id=shared");

        // Two lines: small, the project, the build and when the page was read; then the name, and the place for its state.
        Assert.Matches(
            "^<span class=\"where-sub\"><a class=\"crumb\" href=\"/Projects/Agents\\?project=alpha\" title=\"This project\">alpha</a>"
            + $".* · Web {Regex.Escape(WebBuild.Version)}</span><span class=\"as-of\" role=\"status\"> · As of [^<]+\\.</span>",
            where);
        Assert.Contains("<span class=\"crumb-here\" title=\"shared\">shared</span>", where, StringComparison.Ordinal);
        Assert.InRange(
            where.IndexOf("<span class=\"where-state\" id=\"conversation-state\"></span>", StringComparison.Ordinal),
            where.IndexOf("crumb-here", StringComparison.Ordinal),
            where.Length);
        Assert.Contains(".where-state:empty,", ScriptSource.Styles(), StringComparison.Ordinal);
    }

    /// <summary>A phone has no room for a long name at the size of a short one, so it is told which is which.</summary>
    [Theory]
    [InlineData("summer-range-price-lists", "crumb-here")]
    [InlineData("summer-range-price-list-2", "crumb-here long")]
    public async Task A_name_over_24_characters_is_marked_long_and_is_whole_in_its_title(string name, string drawn)
    {
        var where = await WhereAsync($"/Conversations/Detail?project={TranscriptConsole.Project}&id={name}");

        Assert.Contains($"<span class=\"{drawn}\" title=\"{name}\">{name}</span>", where, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_page_for_no_conversation_names_only_its_project()
    {
        var where = await WhereAsync($"/Projects/Agents?project={TranscriptConsole.Project}");

        Assert.Contains("<a class=\"crumb\" href=\"/Projects/Agents?project=alpha\" title=\"This project\">alpha</a>", where, StringComparison.Ordinal);
        Assert.DoesNotContain("crumb-here", where, StringComparison.Ordinal);
    }

    /// <summary>The folder dialog's path has a part of the same name, and its rule once kept a long conversation's name from being cut short.</summary>
    [Fact]
    public async Task Only_the_folder_dialogs_own_path_is_kept_from_shrinking()
    {
        using var console = new TranscriptConsole();
        using var client = console.CreateClient();

        var css = await client.GetStringAsync(new Uri("/brand/components.css", UriKind.Relative), Ct);
        var rules = Regex.Matches(css, "^[ ]*(?<selector>[^\\n{}]*\\.crumb-here) \\{(?<body>[^}]*)\\}", RegexOptions.Multiline, TimeSpan.FromSeconds(2));

        Assert.NotEmpty(rules);
        Assert.All(rules, rule => Assert.True(
            rule.Groups["selector"].Value.StartsWith(".fd-crumbs ", StringComparison.Ordinal) || !rule.Groups["body"].Value.Contains("flex: none", StringComparison.Ordinal),
            rule.Value));
    }

    /// <summary>The top bar's place in the deployment, as drawn.</summary>
    private static async Task<string> WhereAsync(string path)
    {
        using var console = new TranscriptConsole();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri(path, UriKind.Relative), Ct);
        var where = Regex.Match(page, "<header[^>]*>\\s*<span class=\"where\">\\s*(?<where>.*?)<nav aria-label=\"Console\">", RegexOptions.Singleline, TimeSpan.FromSeconds(2));

        Assert.True(where.Success, "the top bar does not say where the page is");
        return where.Groups["where"].Value;
    }
}
