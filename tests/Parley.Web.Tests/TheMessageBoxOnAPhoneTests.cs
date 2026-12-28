using System.Text.RegularExpressions;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>
/// The message box on a phone (feature 080): one row that is always there, which grows when it is tapped, and gives the
/// bar of pages and the timeline's room to the words while they are written.
/// </summary>
/// <remarks>
/// How it looks and what a tap does is looked at in a browser. What is held here is what the page carries, the
/// stylesheet's rules and, there being no script engine, the statements that keep it true, read as code
/// (<see cref="ScriptSource"/>).
/// </remarks>
[Integration]
public sealed class TheMessageBoxOnAPhoneTests
{
    private const string Typing =
        "html:is([data-typing=\"box\"], :not([data-commands]):has(#composer > :not(.followed-work) :focus))";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private static string Script =>
        ScriptSource.Code(ScriptSource.Page("src/Parley.Web/Pages/Conversations/Detail.cshtml"), "parley:compose");

    private static string Css => ScriptSource.Fold(ScriptSource.Page("src/Parley.Web/Brand/components.css"));

    [Fact]
    public async Task The_page_of_a_conversation_shrinks_when_the_keyboard_opens()
    {
        // Without it the keyboard lay over the box, which is pinned to the bottom of a page it did not shorten.
        using var console = new TranscriptConsole();
        using var client = console.CreateClient();

        console.Broker.Request(1, "orders@test", "billing@test", "Which rate applies?");

        async Task<string> ViewportAsync(string path) => Regex.Match(
            await client.GetStringAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken),
            "<meta name=\"viewport\" content=\"([^\"]*)\"",
            RegexOptions.None,
            Patience).Groups[1].Value;

        Assert.Equal(
            "width=device-width, initial-scale=1, interactive-widget=resizes-content",
            await ViewportAsync($"/Conversations/Detail?project={TranscriptConsole.Project}&id=shared"));

        // Another page keeps its bar of pages at the bottom, which would stand on the keyboard.
        Assert.Equal("width=device-width, initial-scale=1", await ViewportAsync("/Notifications"));
    }

    [Fact]
    public void While_it_is_written_in_the_bar_of_pages_and_the_timeline_give_their_room()
    {
        const string Either = "html:is([data-typing], :not([data-commands]):has(#composer > :not(.followed-work) :focus))";

        Assert.Contains(Either + " { --bar-h: 0px; }", Css, StringComparison.Ordinal);
        Assert.Contains(Either + " .rail { display: none; }", Css, StringComparison.Ordinal);

        // Out of sight and still in its place, or every message would jump by its height at the tap.
        Assert.Contains(Typing + " { & .minimap { visibility: hidden; }", Css, StringComparison.Ordinal);

        // Who it goes to is said while it is written, and only then.
        Assert.Contains("html:not([data-typing=\"box\"]) #to-line { display: none; }", Css, StringComparison.Ordinal);
    }

    [Fact]
    public void It_is_the_focus_that_says_so_and_never_the_height_of_the_window()
    {
        Assert.Equal(
            "var at = document.activeElement; if (at && at.id === \"find\") { return \"find\"; } "
            + "return at && at !== form && form.contains(at) && !at.closest(\".followed-work\") ? \"box\" : null;",
            ScriptSource.Body(Script, "typing"));
        ScriptSource.Once(
            Script,
            "if (now) { root.setAttribute(\"data-typing\", now); } else { root.removeAttribute(\"data-typing\"); }",
            "the page does not say that somebody is writing");
    }

    [Fact]
    public void A_tap_on_Send_or_the_paper_clip_does_not_move_it_from_under_the_finger()
    {
        // The press would take the focus out of the box, and the box would drop a row before the finger is up.
        ScriptSource.Once(
            Script,
            "form.addEventListener(\"mousedown\", function (e) { if (phone.matches && e.target.closest && e.target.closest(\"button, summary\")) { e.preventDefault(); } });",
            "pressing a button in the box takes the focus out of it");

        // A press anywhere else: the box goes back to one row a moment after, not under the finger.
        ScriptSource.Once(Script, "leaving = window.setTimeout(draw, 250);", "the page moves as the finger comes down");
    }

    [Fact]
    public void Send_with_nothing_to_send_goes_into_the_box()
    {
        ScriptSource.Once(
            Script,
            "if (box.value.trim() !== \"\" || form.querySelector(\".attachment\") || document.getElementById(\"reply-to\").value) { return; } e.preventDefault(); box.focus({ preventScroll: true });",
            "a send with something to send is stopped, or one with nothing is sent");
    }

    [Fact]
    public void The_message_being_answered_stays_above_the_box_as_the_keyboard_rises()
    {
        var keeps = ScriptSource.Body(Script, "keepPlace");

        ScriptSource.Once(keeps, "root.style.setProperty(\"--composer-h\", form.offsetHeight + \"px\");", "what keeps clear of the box no longer knows its height");
        ScriptSource.Once(
            keeps,
            "else if (shift !== 0 && phone.matches && now.wide === was.wide && performance.now() - movedAt > 100) { to = was.y + shift; }",
            "the conversation moves under the reader when the box or the keyboard does");
        ScriptSource.Once(Script, "window.addEventListener(\"resize\", keepPlace);", "the keyboard is not noticed");
        ScriptSource.Once(Script, "document.addEventListener(\"parley:typing\", keepPlace);", "the bar of pages going is not noticed");
    }

    [Fact]
    public void At_rest_it_is_one_line_and_written_in_it_grows_to_five()
    {
        Assert.Matches(@"\.composer > \.composer-box > textarea \{[^}]* height: 3rem; min-height: 3rem;[^}]*overflow: hidden;", Css);
        Assert.Matches(
            @"& \.composer > \.composer-box > textarea \{ height: auto; max-height: calc\(8\.75rem \+ 4px\);[^}]*overflow: hidden auto;[^}]*field-sizing: content; \}",
            Css);

        // A browser without field-sizing is told the height, or the words would be written in one line.
        ScriptSource.Once(
            Script,
            "if (phone.matches && typing() === \"box\") { box.style.height = box.scrollHeight + box.offsetHeight - box.clientHeight + \"px\"; }",
            "the box does not grow where the stylesheet cannot make it");
    }

    [Fact]
    public void Hiding_the_box_is_not_a_phones_and_a_reply_a_trouble_and_a_file_are_always_in_view()
    {
        // A choice to hide it, kept by a wider window of the same browser, would leave a phone with no box and no handle.
        var closed = ScriptSource.Once(Css, ".composer-closed > :not(.composer-bar, .followed-work) { display: none; }", "hiding hides nothing");

        Assert.StartsWith("@media (min-width: 37.5rem) {", Css[Css.LastIndexOf("@media", closed, StringComparison.Ordinal)..], StringComparison.Ordinal);
        Assert.Contains(".composer .composer-toggle, .composer > .composer-send > .composer-note { display: none; }", Css, StringComparison.Ordinal);

        // Nothing else in the box is ever put out of sight at rest: only the To line and the key notes are.
        Assert.DoesNotMatch(@"html:not\(\[data-typing[^{]*(composer-bar|replying|unreachable|sent|attach)[^{]*\{ display: none", Css);
    }

    [Fact]
    public void Its_words_say_who_they_go_to_while_it_is_empty()
    {
        ScriptSource.Once(Script, "box.placeholder = phone.matches ? window.parleyTree.invites() : example;", "an empty box does not say who it writes to");
        ScriptSource.Once(Script, "document.addEventListener(\"parley:addressed\", invite);", "it goes on naming who was chosen before");

        var invites = ScriptSource.Body(ScriptSource.Code(ScriptSource.Page("src/Parley.Web/Pages/Conversations/Detail.cshtml"), "window.parleyTree = (function () {"), "invites");

        Assert.Contains("\"Write to \"", invites, StringComparison.Ordinal);
        Assert.Contains("\"Choose who to write to\"", invites, StringComparison.Ordinal);
    }

    [Fact]
    public void The_bar_over_the_box_starts_and_ends_where_the_box_does()
    {
        var bar = Regex.Match(Css, @"\.work-bar \{ (?<body>[^}]*)\}", RegexOptions.None, Patience).Groups["body"].Value;

        // No ground of its own, which had to be set in from its edges.
        Assert.Contains("padding: 0 0 0.5rem;", bar, StringComparison.Ordinal);
        Assert.DoesNotContain("background", bar, StringComparison.Ordinal);

        // A phone says who is at work in its top bar. The way back from showing only that work stays.
        Assert.Contains("body:not(.embed) .work-bar[data-work-bar=\"all\"] { display: none; }", Css, StringComparison.Ordinal);
        Assert.DoesNotContain(".work-bar[data-work-bar=\"working\"] { display: none; }", Css, StringComparison.Ordinal);
    }

    [Fact]
    public void What_a_message_asks_of_the_person_has_buttons_of_one_height()
    {
        Assert.Contains(".reply-line .todo-acts :is(button, .button) { min-height: 2.5rem; margin: 0; }", Css, StringComparison.Ordinal);
        Assert.Contains("@media (max-width: 64rem) { .reply-line .todo-acts :is(button, .button) { min-height: 2.75rem; } }", Css, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\.todo-open button\.(tonal|quiet)[^{]*\{[^}]*min-height", Css);
    }
}
