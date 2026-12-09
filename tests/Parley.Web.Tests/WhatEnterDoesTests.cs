using System.Text.RegularExpressions;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>
/// Feature 051: the person chooses on Settings what Enter does in a message box, Enter sends unless they choose Enter
/// starts a new line, and every button that sends a person's message wears the card's send mark.
/// </summary>
/// <remarks>
/// There is no script engine in these tests, so the frame's scripts are read from source through
/// <see cref="ScriptSource"/>, comments out and whitespace folded. The key handler's guards are held by
/// <see cref="OneMessageViewAndOneComposerTests"/>; what each choice does to a key is checked in a browser during review.
/// </remarks>
[Integration]
public sealed class WhatEnterDoesTests
{
    /// <summary>The pages whose message boxes send a person's words, each with the buttons that send them.</summary>
    private static readonly (string Page, int Buttons)[] Senders =
    [
        ("src/Parley.Web/Pages/Conversations/Detail.cshtml", 1),
        ("src/Parley.Web/Pages/Conversations/SpinOff.cshtml", 1),
        ("src/Parley.Web/Pages/Inbox.cshtml", 1),
        ("src/Parley.Web/Pages/_InboxRows.cshtml", 1),
        ("src/Parley.Web/Pages/Roadmaps/Check.cshtml", 1),
        ("src/Parley.Web/Pages/Roadmaps/Merge.cshtml", 2),
    ];

    [Fact]
    public async Task Settings_offers_the_two_choices_with_enter_sends_chosen_when_nothing_is()
    {
        using var console = new TranscriptConsole();
        using var client = console.CreateClient();

        var page = await client.GetStringAsync(new Uri("/Settings", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Contains("<legend>Enter key</legend>", page, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Matches(page, "name=\"enter\"", RegexOptions.None, TimeSpan.FromSeconds(1)).Count);
        Assert.Contains("name=\"enter\" value=\"send\" checked", page, StringComparison.Ordinal);
        Assert.Contains("name=\"enter\" value=\"newline\" />", page, StringComparison.Ordinal);
        Assert.Contains("The terminal always sends on Enter.", page, StringComparison.Ordinal);
    }

    [Fact]
    public void The_choice_is_read_before_the_first_paint_and_only_newline_changes_anything()
    {
        var head = ScriptSource.Code(ScriptSource.Page("src/Parley.Web/Pages/Shared/_Layout.cshtml"), "parley.enter");

        Assert.Contains(
            "if (localStorage.getItem(\"parley.enter\") === \"newline\") { document.documentElement.setAttribute(\"data-enter\", \"newline\"); }",
            head,
            StringComparison.Ordinal);

        // One line reads the choice and one line sets it, so a second, different copy cannot override it.
        var frame = ScriptSource.Page("src/Parley.Web/Pages/Shared/_Layout.cshtml");

        Assert.Single(Regex.Matches(frame, "parley\\.enter", RegexOptions.None, TimeSpan.FromSeconds(1)));
        Assert.Single(Regex.Matches(frame, "setAttribute\\(\\s*[\"']data-enter", RegexOptions.None, TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void Settings_keeps_the_choice_and_forgets_it_for_enter_sends()
    {
        var script = ScriptSource.Code(ScriptSource.Page("src/Parley.Web/Pages/Settings.cshtml"), "parley.enter");

        Assert.Contains("input[name=enter][value=\" + (read(\"parley.enter\") === \"newline\" ? \"newline\" : \"send\") + \"]\"", script, StringComparison.Ordinal);
        Assert.Contains("} else if (input.name === \"enter\") { var breaks = input.value === \"newline\";", script, StringComparison.Ordinal);
        Assert.Contains("if (breaks) { root.setAttribute(\"data-enter\", \"newline\"); } else { root.removeAttribute(\"data-enter\"); }", script, StringComparison.Ordinal);
        Assert.Contains("kept = write(\"parley.enter\", breaks ? \"newline\" : null);", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_message_box_says_both_keys_and_the_choice_shows_one()
    {
        var keys = ScriptSource.Page("src/Parley.Web/Pages/Shared/_ComposerKeys.cshtml");

        Assert.Equal("Enter sends. Shift+Enter or Ctrl+Enter makes a new line.", ComposerBox.Keys);
        Assert.Equal("Enter makes a new line. Shift+Enter or Ctrl+Enter sends.", ComposerBox.KeysWhenEnterBreaks);

        Assert.Contains("<span class=\"keys-send\">@Parley.Web.ComposerBox.Keys</span>", keys, StringComparison.Ordinal);
        Assert.Contains("<span class=\"keys-newline\">@Parley.Web.ComposerBox.KeysWhenEnterBreaks</span>", keys, StringComparison.Ordinal);

        // The two places that drew the note draw it through the one partial, and no page writes the words itself.
        foreach (var page in new[] { "src/Parley.Web/Pages/Shared/_Composer.cshtml", "src/Parley.Web/Pages/Conversations/Detail.cshtml" })
        {
            var text = ScriptSource.Page(page);

            Assert.Contains("<partial name=\"_ComposerKeys\" />", text, StringComparison.Ordinal);
            Assert.Empty(Regex.Matches(text, @"ComposerBox\.Keys(When|\b)", RegexOptions.None, TimeSpan.FromSeconds(1)));
        }

        var styles = ScriptSource.Styles();

        Assert.Contains(".keys-newline { display: none; }", styles, StringComparison.Ordinal);
        Assert.Contains("html[data-enter=\"newline\"] .keys-send { display: none; }", styles, StringComparison.Ordinal);
        Assert.Contains("html[data-enter=\"newline\"] .keys-newline { display: inline; }", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_choice_sends_through_the_one_send_step_and_it_refuses_an_empty_box()
    {
        var code = ScriptSource.Code(ScriptSource.Page("src/Parley.Web/Pages/Shared/_Layout.cshtml"), "data-composer\")) { return; }");
        var send = ScriptSource.Body(code, "send");

        // However it is spelled, there is one send step: a later declaration would replace it.
        Assert.Single(Regex.Matches(code, @"\bsend\s*(=|\()(?!box\);)", RegexOptions.None, TimeSpan.FromSeconds(1)));

        // An empty box sends nothing unless a file is attached, whichever key sent it.
        Assert.Contains("if (!form || (box.value.trim() === \"\" && !form.querySelector(\".attachment\"))) { return; }", send, StringComparison.Ordinal);
        Assert.Contains("if (form.requestSubmit) { form.requestSubmit(); } else { form.submit(); }", send, StringComparison.Ordinal);

        // The handler reads the choice where the head script puts it, on the root.
        Assert.Contains("if (document.documentElement.getAttribute(\"data-enter\") === \"newline\") {", code, StringComparison.Ordinal);

        // With Enter starts a new line, Shift+Enter or Ctrl+Enter sends, through the same step.
        Assert.Contains(
            "if (!e.shiftKey && !e.ctrlKey) { return; } e.preventDefault(); send(box); return; }",
            code,
            StringComparison.Ordinal);
        Assert.Equal(3, Regex.Matches(code, @"\bsend\(box\);", RegexOptions.None, TimeSpan.FromSeconds(1)).Count);
        Assert.DoesNotContain("requestSubmit", code.Replace(send, string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void A_box_that_holds_one_line_sends_on_enter_whatever_the_choice()
    {
        // The person's rule on exchange 216: a single-line field is not governed by the Enter choice; Enter submits it.
        var code = ScriptSource.Code(ScriptSource.Page("src/Parley.Web/Pages/Shared/_Layout.cshtml"), "data-composer\")) { return; }");
        var oneLine = """if (box.getAttribute("data-one-line") === "true") { if (e.key !== "Enter" || e.isComposing || e.keyCode === 229 || e.altKey || e.metaKey || e.defaultPrevented) { return; } e.preventDefault(); send(box); return; }""";

        var at = ScriptSource.Once(code, oneLine, "a one-line box no longer always sends on Enter");

        Assert.True(at < code.IndexOf("getAttribute(\"data-enter\")", StringComparison.Ordinal), "a one-line box must be settled before the person's choice is read");

        var composer = ScriptSource.Page("src/Parley.Web/Pages/Shared/_Composer.cshtml");

        Assert.Contains("@if (Model.ShowKeys && Model.OneLine) { ", ScriptSource.Fold(composer), StringComparison.Ordinal);
        Assert.Contains("<span class=\"composer-note\">@Parley.Web.ComposerBox.KeysOnOneLine</span>", composer, StringComparison.Ordinal);
        Assert.Equal("Enter sends. This box holds one line.", ComposerBox.KeysOnOneLine);

        // The boxes whose words are held to one line: an ownership line, typed or accepted, and no other box on any page.
        var act = ScriptSource.Page("src/Parley.Web/Pages/Projects/Act.cshtml");

        Assert.Equal(2, Regex.Matches(act, "OneLine: true", RegexOptions.None, TimeSpan.FromSeconds(1)).Count);
        Assert.Matches(new Regex("""Label: "What does it own, and what does it not\?", OneLine: true\)""", RegexOptions.None, TimeSpan.FromSeconds(1)), act);
        Assert.Matches(new Regex("""Label: "The agent's words, on one line\. Edit if wrong:", Required: false, OneLine: true\)""", RegexOptions.None, TimeSpan.FromSeconds(1)), act);

        var pages = Directory.EnumerateFiles(ScriptSource.RepositoryPath("src/Parley.Web/Pages"), "*.cshtml", SearchOption.AllDirectories)
            .Where(page => !page.EndsWith("Act.cshtml", StringComparison.Ordinal) && !page.EndsWith("_Composer.cshtml", StringComparison.Ordinal))
            .Where(page => File.ReadAllText(page).Contains("OneLine", StringComparison.Ordinal));

        Assert.Empty(pages);
    }

    [Fact]
    public async Task Only_a_one_line_box_is_drawn_as_one()
    {
        // Razor writes a data- attribute even when its value is null, so a box is one line only by the value "true".
        using (var console = new OwnershipConsole())
        using (var client = console.CreateClient())
        {
            var page = await client.GetStringAsync(
                new Uri($"/Projects/Act?project={OwnershipConsole.Project}&action=ownership&subject={console.Broker.Agent}", UriKind.Relative),
                TestContext.Current.CancellationToken);

            Assert.Contains("data-one-line=\"true\"", page, StringComparison.Ordinal);
            Assert.Contains(ComposerBox.KeysOnOneLine, page, StringComparison.Ordinal);
            Assert.DoesNotContain("keys-newline", page, StringComparison.Ordinal);
        }

        using var transcript = new TranscriptConsole();
        using var browser = transcript.CreateClient();

        var conversation = await browser.GetStringAsync(
            new Uri($"/Conversations/Detail?project={TranscriptConsole.Project}&id=shared", UriKind.Relative),
            TestContext.Current.CancellationToken);

        Assert.Contains("data-one-line=\"false\"", conversation, StringComparison.Ordinal);
        Assert.DoesNotContain("data-one-line=\"true\"", conversation, StringComparison.Ordinal);
    }

    [Fact]
    public void The_inbox_help_names_the_key_the_choice_sends_with()
    {
        var inbox = ScriptSource.Page("src/Parley.Web/Pages/Inbox.cshtml");
        var follows = """<span class="keys-send"> Enter does this.</span><span class="keys-newline"> Shift+Enter or Ctrl+Enter does this.</span>""";

        Assert.Equal(2, Regex.Matches(inbox, Regex.Escape(follows), RegexOptions.None, TimeSpan.FromSeconds(1)).Count);
        // No other line says plain Enter sends.
        Assert.Equal(2, Regex.Matches(inbox, @"(?<!\+)Enter does this", RegexOptions.None, TimeSpan.FromSeconds(1)).Count);
    }

    [Fact]
    public void Every_button_that_sends_a_persons_message_wears_the_send_mark()
    {
        // The person's ask on exchange 202: the card's picture and the buttons read as one thing.
        var marked = new Regex("""<button type="submit"[^>]*>(?:<span class="ob-idle">)?<partial name="_SendMark" />""", RegexOptions.None, TimeSpan.FromSeconds(2));

        foreach (var (page, buttons) in Senders)
        {
            Assert.Equal(buttons, marked.Matches(ScriptSource.Page(page)).Count);
        }

        Assert.Contains("viewBox=\"0 0 24 24\"", ScriptSource.Page("src/Parley.Web/Pages/Shared/_SendMark.cshtml"), StringComparison.Ordinal);
    }
}
