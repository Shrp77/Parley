using System.Globalization;
using System.Text.RegularExpressions;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>
/// Guards in the conversation page's scripts: hiding the composer, following one thread, attaching files and the chips
/// that say who a message goes to.
/// </summary>
/// <remarks>
/// There is no script engine in these tests, so each guard is read from the page's source with its comments taken out and
/// its whitespace folded (<see cref="ScriptSource"/>), and held to the whole statement or the exact set of conditions it
/// is, so taking the guard out, or keeping a fragment of it, fails here.
/// </remarks>
[Integration]
public sealed class TheConversationScriptsKeepTheirGuardsTests
{
    private static string Detail => ScriptSource.Page("src/Parley.Web/Pages/Conversations/Detail.cshtml");

    /// <summary>The page's main script, which holds the composer, the filter, attaching and the chips.</summary>
    private static string Main => ScriptSource.Code(Detail, "parley:compose");

    /// <summary>
    /// The frame's attaching script, which every message box runs (SPEC.md §5.6): pasting, dropping and the chips.
    /// </summary>
    private static string Attach =>
        ScriptSource.Code(ScriptSource.Page("src/Parley.Web/Pages/Shared/_Layout.cshtml"), "holder.parleyAttach = addAll;");

    /// <summary>The script that draws the To line and its chips from the boxes the form sends.</summary>
    private static string Tree => ScriptSource.Code(Detail, "window.parleyTree = (function () {");

    [Fact]
    public void A_refused_send_keeps_the_composer_open()
    {
        // Without the guard a composer the person had hidden came back hidden after a refused send, hiding what went wrong
        // and the words still to be sent (review, lens 3 round 37).
        var code = ScriptSource.Code(Detail, "data-keep-open");

        ScriptSource.Once(
            code,
            "if (document.getElementById(\"composer\").getAttribute(\"data-keep-open\") !== \"true\" " +
            "&& window.localStorage.getItem(\"parley-convo-composer\") === \"closed\") { " +
            "document.getElementById(\"composer\").classList.add(\"composer-closed\"); }",
            "the composer is hidden from the stored choice without asking whether the page must keep it open");

        // And the server marks a refused send as one to keep open.
        Assert.Contains(
            "data-keep-open=\"@(Model.SendProblem is { Length: > 0 } ||",
            Detail,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Attached_files_count_as_a_kept_draft()
    {
        // Without the attachments in the count a hidden composer holding only files said "Write", as if nothing were waiting
        // in it (review, lens 3 round 37).
        var kept = Regex.Match(Main, @"var kept = (?<condition>[^;]*); toggle\.setAttribute\(""aria-expanded""", RegexOptions.None, TimeSpan.FromSeconds(1));

        Assert.True(kept.Success, "the composer no longer works out whether a draft is kept");
        Assert.Equal(
            new HashSet<string>(StringComparer.Ordinal)
            {
                "box.value.trim() !== \"\"", "reply.value !== \"\"", "form.querySelector(\".attachment\") !== null",
            },
            ScriptSource.Terms(kept.Groups["condition"].Value, "||"));

        ScriptSource.Once(
            Main,
            "words.textContent = closed() ? (kept ? \"Write (draft kept)\" : \"Write\") : \"Hide\";",
            "the hidden composer's button no longer says a draft is kept");
    }

    [Fact]
    public void Replying_or_pasting_opens_a_hidden_composer()
    {
        // Without the guard "Reply to this" or a paste into a hidden composer chose a reply or attached a file nobody could
        // see (review, lens 3 round 37).
        ScriptSource.Once(
            Main,
            "document.addEventListener(\"parley:compose\", function () { if (closed()) { set(false); } });",
            "a reply or an attachment no longer opens a hidden composer");

        // And both say so: a reply chosen, and every file added.
        ScriptSource.Once(
            Main,
            "outcome.hidden = button.getAttribute(\"data-request\") !== \"1\"; document.dispatchEvent(new CustomEvent(\"parley:compose\"));",
            "choosing a reply no longer asks for the composer to open");
        ScriptSource.Once(
            Attach,
            "function addAll(chosen) { say(\"\"); chosen.forEach(add); sync(); document.dispatchEvent(new CustomEvent(\"parley:compose\")); }",
            "adding files no longer asks for the composer to open");
    }

    [Fact]
    public void Hiding_the_composer_is_remembered_as_hidden()
    {
        // Without the guard the choice was stored as "open" whichever way it went, so a hidden composer came back open on
        // the next page (review, lens 3 round 37).
        ScriptSource.Once(
            Main,
            "try { window.localStorage.setItem(\"parley-convo-composer\", hide ? \"closed\" : \"open\"); } catch (e) { }",
            "the composer's hidden state is no longer stored as the person chose it");
        ScriptSource.Once(
            Main,
            "toggle.addEventListener(\"click\", function () { var hide = !closed(); set(hide);",
            "the toggle no longer stores the state it turns the composer to");
    }

    [Fact]
    public void A_second_press_on_a_thread_shows_the_whole_conversation_again()
    {
        // Without the guard a second press on a thread set the same thread again, and only the filter's Clear led back to
        // the whole conversation (review, lens 3 round 37).
        ScriptSource.Once(
            Main,
            "choose(function () { thread = thread.length > 0 ? [] : (button.getAttribute(\"data-exchanges\") || \"\").split(\" \"); }, button.closest(\"li.turn[id]\"));",
            "a press on a thread no longer returns to the whole conversation when a thread is shown");
    }

    [Fact]
    public void A_thread_shown_keeps_only_its_exchanges()
    {
        // Without the branch a press on a thread changed nothing in the transcript (review, lens 3 round 37).
        var branch = ScriptSource.Once(
            Main,
            "if (thread.length > 0) { return (turn.getAttribute(\"data-exchanges\") || \"\").split(\" \").some(function (x) { return thread.indexOf(x) >= 0; }); }",
            "the transcript filter no longer keeps only the thread's exchanges");
        var agents = ScriptSource.Once(
            Main,
            "if (only.checked && from !== human && to.indexOf(human) < 0) { return false; }",
            "the filter's own test was not found");

        Assert.True(branch < agents, "the thread is no longer decided before the other filters");
    }

    [Fact]
    public void The_thread_button_reads_show_everything_while_a_thread_is_shown()
    {
        // Without the guard the button kept saying "Thread (N)" while the thread was shown, so the way back was not named
        // (review, lens 3 round 37).
        ScriptSource.Once(
            Main,
            "b.textContent = thread.length > 0 ? \"Show everything\" : b.getAttribute(\"data-label\");",
            "the thread button no longer says how to see everything");
        Assert.Contains("class=\"thread-focus\"", ScriptSource.Page("src/Parley.Web/Pages/Conversations/_Conversation.cshtml"), StringComparison.Ordinal);
        Assert.Contains("data-label=\"Thread (@threadSize)\"", ScriptSource.Page("src/Parley.Web/Pages/Conversations/_Conversation.cshtml"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_thread_shown_counts_as_a_filter()
    {
        // Without the thread in the count a thread hid most of the transcript with no "Showing N of M" and no Clear
        // (review, lens 3 round 37).
        var active = Regex.Match(Main, @"var active = (?<condition>[^;]*);", RegexOptions.None, TimeSpan.FromSeconds(1));

        Assert.True(active.Success, "the filter no longer works out whether it is active");
        Assert.Equal(
            new HashSet<string>(StringComparer.Ordinal) { "only.checked", "working.checked", "picked.length > 0", "thread.length > 0" },
            ScriptSource.Terms(active.Groups["condition"].Value, "||"));
    }

    [Fact]
    public void The_bar_does_not_say_the_filter_is_in_force_while_a_thread_is_shown()
    {
        // A thread is shown whole, whatever is ticked, so the bar names who is at work again (feature 076).
        ScriptSource.Once(Main, "var onlyWork = working.checked && thread.length === 0;", "a thread no longer comes before Being worked on");
        ScriptSource.Once(
            Main,
            "b.hidden = (b.getAttribute(\"data-work-bar\") === \"working\") !== onlyWork;",
            "the bar no longer asks whether the filter is in force");
    }

    [Fact]
    public void Being_worked_on_is_not_remembered_for_a_later_visit()
    {
        // A person who came back found a new question to them hidden by a choice made days before (feature 076). The address keeps it.
        ScriptSource.Once(
            Main,
            "window.localStorage.setItem(memory, JSON.stringify({ only: only.checked, chosen: chosen }));",
            "what is remembered of the filter changed");
        Assert.DoesNotContain("saved.working", Main, StringComparison.Ordinal);
        ScriptSource.Once(
            Main,
            "working.checked = bar.getAttribute(\"data-working\") === \"true\";",
            "the page no longer takes the server's word for what the address says");
    }

    [Fact]
    public void A_follow_holds_the_entry_being_read_and_not_the_one_whose_foot_grows()
    {
        // Measured in a headless browser at 1280, 800 and 390 pixels (2026-12-25): with the first entry that had any part on screen
        // held, a strip that came to that entry's foot moved the message below it 46 to 383 pixels (feature 076).
        var follow = ScriptSource.Code(Detail, "window.parleyFollowNow =");

        Assert.Equal(
            "var turns = document.querySelectorAll(\"#followed li.turn[id]:not(.filtered-out)\"); var through = null; var starts = []; " +
            "if (!turns.length) { return starts; } " +
            "var clear = parseFloat(getComputedStyle(turns[0]).scrollMarginTop) - parseFloat(getComputedStyle(document.documentElement).fontSize); " +
            "var foot = edge(); " +
            "for (var i = 0; i < turns.length; i++) { var box = turns[i].getBoundingClientRect(); " +
            "var entry = { id: turns[i].id, top: box.top }; " +
            "if (box.bottom <= clear) { continue; } " +
            "if (box.top < clear) { through = entry; continue; } " +
            "if (box.top >= foot && (through || starts.length)) { break; } " +
            "starts.push(entry); } " +
            "if (!through) { return starts; } " +
            "return starts.length && starts[0].top <= (clear + foot) / 2 ? starts.concat(through) : [through].concat(starts);",
            ScriptSource.Body(follow, "entries"));

        // One the filter has just hidden has no place to go back to.
        Assert.Equal(
            "var again = document.getElementById(entry.id); if (!again || !again.offsetParent) { return false; } " +
            "window.scrollTo({ top: window.scrollY + again.getBoundingClientRect().top - entry.top, left: 0, behavior: \"instant\" }); return true;",
            ScriptSource.Body(follow, "put"));

        // Every entry in view is held: with only the first, a Request that finished under Being worked on left the filter and took the
        // reader's place with it, 311 to -815 on a phone.
        Assert.Equal(
            "if (held.some(put)) { return; } " +
            "var was = held.map(function (entry) { return document.getElementById(entry.id); }).filter(Boolean)[0]; " +
            "var next = was && [].find.call(document.querySelectorAll(\"#followed li.turn[id]:not(.filtered-out)\"), function (turn) { " +
            "return was.compareDocumentPosition(turn) & Node.DOCUMENT_POSITION_FOLLOWING; }); " +
            "if (next) { next.scrollIntoView({ block: \"start\", behavior: \"instant\" }); } " +
            "else { window.scrollTo({ top: document.documentElement.scrollHeight, left: 0, behavior: \"instant\" }); }",
            ScriptSource.Body(follow, "back"));
        ScriptSource.Once(follow, "var held = window.parleyReading.entries(); var kept =", "a follow no longer asks what is in view before it draws");
        ScriptSource.Once(follow, "if (bottom) { arrived.hidden = false; } window.parleyReading.back(held);", "a follow no longer puts the reader back");

        // The page that answers Mark as done, whose filter may hide the entry pressed.
        Assert.Equal("window.parleyReading.back([kept]);", ScriptSource.Body(follow, "stay"));
    }

    [Fact]
    public void A_refresh_waits_for_a_jump_to_land()
    {
        // Measured in a headless browser at 1280, 800 and 390 pixels (2026-12-25): a refresh that landed while the page was gliding
        // to a message stopped it there, up to 18099 pixels short on a phone (feature 076). A time without a scroll did not do: on a
        // device four times slower the scrolls of one glide are up to 562 ms apart. Frames are as far apart as the device draws them.
        var follow = ScriptSource.Code(Detail, "window.parleyFollowNow =");

        ScriptSource.Once(
            follow,
            "[\"click\", \"hashchange\", \"popstate\"].forEach(function (starts) { window.addEventListener(starts, begin, true); });",
            "a jump no longer says that the page may glide");
        Assert.Equal(
            "var now = performance.now(); if (!moving) { window.requestAnimationFrame(watch); } " +
            "moving = { y: window.scrollY, since: now, frames: 0 };",
            ScriptSource.Body(follow, "begin"));

        // Opened with a message in its address the page glides too, and begins only after it has loaded (six times slower, on a phone:
        // up to 1530 pixels short). With none in it nothing is watched, so the first refresh comes when it did.
        ScriptSource.Once(
            follow,
            "var opening = location.hash.length > 1 && region.contains(document.getElementById(location.hash.slice(1))); " +
            "if (opening) { begin(); window.addEventListener(\"load\", function () { opening = false; limit = limit && performance.now() + most; begin(); }); }",
            "a page opened at a message is refreshed while it glides there");
        Assert.Equal(
            "var now = performance.now(); " +
            "if (window.scrollY !== moving.y) { moving.y = window.scrollY; moving.since = now; moving.frames = 0; } else { moving.frames++; } " +
            "if (opening || moving.frames < stillFrames || now - moving.since < stillFor) { window.requestAnimationFrame(watch); } else { moving = null; } " +
            "if (owed === null || holding()) { return; } var chained = owed; owed = null; read(chained);",
            ScriptSource.Body(follow, "watch"));

        // No read while the page moves, and one that was on its way is not drawn. Each is made once, when the page is still.
        ScriptSource.Once(follow, "if (holding()) { hold(chained); return; } reading = true;", "the page is read again and again while it glides");
        ScriptSource.Once(follow, "if (holding()) { hold(chained); return; } apply(", "a refresh is drawn while the page glides");

        // Pressed again and again, the page never stands still, so a refresh is held for so long from the first time and no longer. The
        // limit is the refresh's and not a press's: with frames a second apart, a press took over the spent limit of the one before.
        Assert.Equal("return moving !== null && (limit === 0 || performance.now() < limit);", ScriptSource.Body(follow, "holding"));
        Assert.Equal("owed = owed === true || chained; limit = limit || performance.now() + most;", ScriptSource.Body(follow, "hold"));
        // It ends when the read owed is drawn or finds nothing new. Ended when the page stood still, a click every 500 ms with reads that
        // take 300 ms held the refresh again each time, and nothing was drawn in 16 seconds; never ended, it stops the next glide.
        ScriptSource.Once(follow, "reading = false; if (owed === null) { limit = 0; } if (chained && owed !== true) { next(); }", "the loop goes on twice, or not at all, after a read held back");
    }

    [Fact]
    public void Stepping_through_the_list_keeps_the_focus_on_the_button()
    {
        // A jump to a message took it to the page's body, behind a phone's sheet (measured in Edge at 390 pixels, 2026-12-26).
        ScriptSource.Once(
            ScriptSource.Code(Detail, "data-waiting-step"),
            "go(links[next].getAttribute(\"href\")); button.focus({ preventScroll: true }); });",
            "a press of Next leaves the keyboard on the page behind the list");
    }

    [Fact]
    public void Choosing_what_to_show_holds_the_entry_being_read()
    {
        // Measured in a headless browser with 40 entries at 1280, 800 and 390 pixels (2026-12-25): Show put the entry being read 499 pixels
        // above the screen of a phone, and Show everything put it 5241 pixels below (feature 076). One rule with the follow's.
        Assert.Equal(
            "var held = window.parleyReading.entries(); " +
            "if (first) { held.unshift({ id: first.id, top: first.getBoundingClientRect().top }); } " +
            "set(); run(); unname(); addressed(); window.parleyReading.back(held);",
            ScriptSource.Body(Main, "choose"));

        // Every choice goes through it.
        ScriptSource.Once(Main, "only.addEventListener(\"change\", function () { choose(", "Only between me and an agent no longer holds the page");
        ScriptSource.Once(Main, "working.addEventListener(\"change\", function () { choose(", "Being worked on no longer holds the page");
        ScriptSource.Once(Main, "choose(function () { chosen[e.target.value] = e.target.checked; });", "the list of agents no longer holds the page");
        ScriptSource.Once(Main, "choose(function () { thread = []; working.checked = true; });", "the bar's Show no longer holds the page");
        Assert.StartsWith("choose(function () { thread = []; only.checked = false; working.checked = false;", ScriptSource.Body(Main, "everything"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_send_that_went_shows_everything_so_the_new_message_is_seen()
    {
        // The new message has no strip, so under Being worked on it was stored and never drawn, as if it had not gone (feature 076).
        ScriptSource.Once(
            Main,
            "document.addEventListener(\"parley:sent\", function (e) { if (working.checked || !keeps(e.detail, wanted())) { everything(); } });",
            "a send no longer turns off what would hide it");
        ScriptSource.Once(Main, "p.state = \"landed\"; showSent(p);", "a send everybody took no longer says so to the filter");
        ScriptSource.Once(Main, "if (went === \"some\") { showSent(p); }", "a send some took no longer says so to the filter");
        ScriptSource.Once(
            Main,
            "var refused = failure.status < 500; p.label = refused ? \"Not sent\" : \"May not have been sent\";",
            "a send with no answer is said not to have gone, when the console may have taken it");
        ScriptSource.Once(Main, "if (!refused) { showSent(p); }", "a send that may have gone is looked for behind a filter");

        // The filter judges it as the entry it will be, so an agent ticked under Any agent hid a message to another one.
        Assert.Equal(
            "var entry = document.createElement(\"li\"); entry.setAttribute(\"data-agent\", person); " +
            "entry.setAttribute(\"data-to\", p.snap.replyTo ? p.snap.to : p.snap.targets.join(\" \")); " +
            "entry.setAttribute(\"data-exchanges\", p.snap.replyTo); " +
            "document.dispatchEvent(new CustomEvent(\"parley:sent\", { detail: entry })); end();",
            ScriptSource.Body(Main, "showSent"));

        // A send with files is a plain post, and its page starts with the choice the browser remembered.
        ScriptSource.Once(
            Main,
            "if (mine && mine.classList.contains(\"filtered-out\")) { everything(); }",
            "the page that answers a send may hide what was sent");

        // On its way, or not sent, it is shown under any filter.
        ScriptSource.Once(
            Main,
            "items.forEach(function (li) { if (li.hasAttribute(\"data-pending\")) { return; }",
            "a filter hides a message on its way");
    }

    [Fact]
    public void The_address_is_put_right_whatever_case_it_was_written_in()
    {
        var addressed = ScriptSource.Body(Main, "addressed");

        ScriptSource.Once(addressed, "return key.toLowerCase() === \"working\";", "working in another case stays in the address, and the server reads it");
        ScriptSource.Once(
            addressed,
            "if (carried) { carried.value = working.checked ? \"true\" : \"false\"; }",
            "a send no longer says what the page shows");
    }

    [Fact]
    public void The_filter_the_address_and_the_history_agree_after_every_move()
    {
        // Closing a phone's Find, or Back from a link that showed everything, left the address saying one thing and the page showing
        // another, and Mark as done then posted to the address (feature 076).
        ScriptSource.Once(
            Main,
            "window.parleyMoved = function (sheet) { " +
            "var asked = new URLSearchParams(location.search).get(\"working\") === \"true\"; " +
            "if (sheet) { unname(); } else if (asked !== working.checked) { thread = []; working.checked = asked; run(); " +
            "void document.documentElement.offsetHeight; } " +
            "addressed(); };",
            "a move through the history no longer puts the filter and the address in step");

        // Whether a sheet's entry was left is the sheets' to say. Told by when the choice was made, a sheet closed long ago still
        // counted, and Back showed the wrong choice; and the message the entry under it named came back and undid the choice.
        ScriptSource.Once(
            Main,
            "window.addEventListener(\"popstate\", function () { if (jumping) { return; } " +
            "if (marked()) { if (!entry) { unmark(); moved(true); } return; } " +
            "var sheet = over; over = false; " +
            "if (entry && popped()) { entry = false; close(); } " +
            "moved(sheet); if (!sheet) { window.setTimeout(function () { reveal(); " +
            "document.dispatchEvent(new CustomEvent(\"parley:named\")); }, 0); } settleSheet(); });",
            "a sheet that closes is taken for Back, or Back for a sheet that closes");
        ScriptSource.Once(Main, "entry = true; over = true;", "a sheet's entry is not known for one");
        Assert.StartsWith("over = false;", ScriptSource.Body(Main, "unmark"), StringComparison.Ordinal);

        // A message a choice hides is not left in the address, where a second press of a link to it changed nothing.
        Assert.Equal(
            "var named = location.hash.length > 1 ? document.getElementById(location.hash.slice(1)) : null; " +
            "if (!named || !named.closest(\".filtered-out\")) { return; } " +
            "history.replaceState(history.state, \"\", location.pathname + location.search); document.dispatchEvent(new CustomEvent(\"parley:named\"));",
            ScriptSource.Body(Main, "unname"));

        // A refresh hides one too, when its Request is no longer worked on. And no hashchange follows a move between two entries that
        // differ in more than the message: the marks, the note and "1 of 2" stayed with the message before.
        ScriptSource.Once(Main, "document.addEventListener(\"parley:followed\", function () { run(); unname(); });", "a refresh leaves a hidden message in the address");
        ScriptSource.Once(Main, "document.addEventListener(\"parley:named\", function () { if (marked !== location.hash) { mark(); } });", "the marks stay with a message the address left");
        ScriptSource.Once(Main, "document.addEventListener(\"parley:named\", show);", "the place in the list stays with a message the address left");
        ScriptSource.Once(
            Main,
            "if (at && at.closest(\".filtered-out\")) { landed = null; }",
            "closing a sheet goes to a message a choice made in it has hidden, which shows everything again");
    }

    [Fact]
    public void The_keyboards_place_goes_to_the_agents_row_when_what_had_it_is_gone()
    {
        // An agent that stops has no list of helpers any more, and the focus fell to the page's body; a link to #6 whose place #9 took lost
        // it to #9; and a row or a bar that went altogether lost it to the body too (feature 076).
        var follow = ScriptSource.Code(Detail, "window.parleyFollowNow =");

        ScriptSource.Once(
            follow,
            "return [].find.call(again.querySelectorAll(\"summary, a\"), function (el) { " +
            "return el.tagName === at.tagName && el.getAttribute(\"href\") === at.getAttribute(\"href\"); }) || takesFocus(again);",
            "focus no longer goes to the same link, or else to the agent's row");
        ScriptSource.Once(
            follow,
            "return turn && turn.offsetParent ? takesFocus(turn) : work ? besideTheBox() : null;",
            "focus no longer falls back to the entry, or else beside the message box");

        // The form and never its text box, which would open a phone's keyboard. Nor a bar a low window does not draw, which takes no focus.
        Assert.Equal(
            "var link = document.querySelector(\"#followed-work .work-bar:not([hidden]) a\"); " +
            "return link && link.offsetParent ? link : takes(document.getElementById(\"composer\"));",
            ScriptSource.Body(follow, "besideTheBox"));

        // Show everything takes its own bar away when nothing is at work.
        ScriptSource.Once(
            Main,
            "else { everything(); } window.parleyFocus.besideTheBox().focus({ preventScroll: true });",
            "the bar's links no longer hand the keyboard's place on");
    }

    [Fact]
    public void Only_a_file_of_a_kind_that_may_be_placed_is_attached()
    {
        // Without the guard a file of any kind was attached, and the send was refused with every file to choose again
        // (review, lens 3 round 37).
        var check = ScriptSource.Once(
            Attach,
            "if (types.indexOf(extension(file.name)) < 0) { say(file.name + \" was not attached. Only \" + list.getAttribute(\"data-types-in-words\") + \" files can be.\"); return; }",
            "a file of a kind that may not be placed is attached");

        Assert.True(check < Attach.IndexOf("files.push(file);", StringComparison.Ordinal), "the kind is no longer checked before the file is kept");
        ScriptSource.Once(Attach, "var types = (list.getAttribute(\"data-types\") || \"\").split(\" \");", "the kinds are no longer read from the page");
    }

    [Fact]
    public void A_files_kind_is_read_from_the_end_of_its_name()
    {
        // Held whole: an extension() that returned ".md" whatever the name let a file of any kind through the pinned check
        // above, and the send was refused (review, lens 3 round 38).
        Assert.Equal(
            "var at = name.lastIndexOf(\".\"); return at < 0 ? \"\" : name.slice(at).toLowerCase();",
            ScriptSource.Body(Attach, "extension"));
    }

    [Fact]
    public void Only_a_drag_that_carries_files_is_taken()
    {
        // Held whole: a carriesFiles() that answered true for every drag stopped text being dragged into the box, with the
        // pinned drag handlers untouched (review, lens 3 round 38).
        Assert.Equal(
            "return e.dataTransfer && [].indexOf.call(e.dataTransfer.types || [], \"Files\") >= 0;",
            ScriptSource.Body(Attach, "carriesFiles"));
    }

    [Fact]
    public void A_second_file_of_the_same_name_is_not_attached()
    {
        // Without the guard two files of one name were attached and the second replaced the first when placed (review,
        // lens 3 round 37).
        var check = ScriptSource.Once(
            Attach,
            "if (files.some(function (f) { return f.name === file.name; })) { say(file.name + \" is already attached.\"); return; }",
            "a file whose name is already attached is attached again");

        Assert.True(check < Attach.IndexOf("files.push(file);", StringComparison.Ordinal), "the name is no longer checked before the file is kept");
    }

    [Fact]
    public void The_box_is_not_required_when_files_are_attached()
    {
        // Without the guard the browser refused to send files with no words, saying the box must be filled in (review,
        // lens 3 round 37). A box the page drew as not required never becomes required.
        ScriptSource.Once(
            Attach,
            "box.required = needed && list.querySelector(\".attachment\") === null;",
            "the box no longer stops being required when files are attached");
        ScriptSource.Once(Attach, "var needed = box.required;", "whether the page drew the box required is no longer read");
    }

    [Fact]
    public void Files_chosen_with_Add_files_pass_the_same_checks_and_reach_the_send()
    {
        // A phone can neither drop nor, often, paste a picture (the person's report, 2026-11-26). What the picker gives goes
        // through addAll, so its kind and name are checked and every waiting file is put back in the input for the send.
        ScriptSource.Once(
            Attach,
            "input.addEventListener(\"change\", function () { addAll(fresh([].slice.call(input.files || []))); });",
            "files chosen with Add files no longer go through the checks and back into the send");
        ScriptSource.Once(Attach, "input.addEventListener(\"cancel\", sync);", "a picker closed with nothing chosen no longer puts back what waits");
    }

    [Fact]
    public void A_long_paste_becomes_a_file_over_the_servers_threshold()
    {
        // Without the guard a paste of any length went into the box as words, past what the page says becomes a file
        // (review, lens 3 round 37).
        ScriptSource.Once(
            Attach,
            "if (text.length > limit) { e.preventDefault(); addAll([new File([text], pastedName(\".txt\"), { type: \"text/plain\" })]); return; }",
            "a paste over the threshold no longer becomes a file");
        ScriptSource.Once(
            Attach,
            "var limit = Number(list.getAttribute(\"data-paste-limit\"));",
            "the threshold is no longer read from the page");

        // The composer carries the server's number, and the operating guide says the same number.
        Assert.Contains(
            "data-paste-limit=\"@Parley.Web.ComposerBox.PasteBecomesAFileOver\"",
            ScriptSource.Page("src/Parley.Web/Pages/Shared/_Composer.cshtml"),
            StringComparison.Ordinal);

        var guide = Regex.Replace(ScriptSource.Page("docs/operating.md"), @"\s+", " ", RegexOptions.None, TimeSpan.FromSeconds(1));

        Assert.Contains(
            $"Pasted text longer than {ComposerBox.PasteBecomesAFileOver.ToString("N0", CultureInfo.InvariantCulture)} characters becomes a file too",
            guide,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Words_come_first_when_the_clipboard_holds_text_and_an_image()
    {
        // Without the guard a spreadsheet's cells pasted as a picture of themselves rather than as the words (review, lens 3
        // round 37).
        var words = ScriptSource.Once(Attach, "if (text.length > 0) { return; }", "a paste holding words no longer stops before its files");
        var limit = Attach.IndexOf("if (text.length > limit)", StringComparison.Ordinal);
        var files = Attach.IndexOf("var pasted = [].slice.call(clip.files || []);", StringComparison.Ordinal);

        Assert.True(limit >= 0 && files >= 0, "the paste handler was not found");
        Assert.True(limit < words && words < files, "the words are no longer taken before the clipboard's files");
    }

    [Fact]
    public void A_pasted_image_gets_a_fresh_name()
    {
        // Without the guard every pasted image kept the clipboard's own name, "image.png", and the second was refused as
        // already attached (review, lens 3 round 37).
        ScriptSource.Once(
            Attach,
            "addAll(pasted.map(function (f) { return images[f.type] ? new File([f], pastedName(images[f.type]), { type: f.type }) : f; }));",
            "a pasted image no longer gets a name of its own");
        ScriptSource.Once(
            Attach,
            "return \"pasted-\" + now.getFullYear() + two(now.getMonth() + 1) + two(now.getDate()) + \"-\" + two(now.getHours()) + two(now.getMinutes()) + two(now.getSeconds()) + \"-\" + random + ext;",
            "a pasted file's name no longer carries its time and a random part");
    }

    [Fact]
    public void Files_with_nobody_picked_are_not_sent()
    {
        // Without the guard a send with files and nobody picked was refused by the server, and the files had to be chosen
        // again (review, lens 3 round 37).
        ScriptSource.Once(
            Main,
            "var picked = document.querySelector('input[name=\"Targets\"]:checked');",
            "who is picked is no longer read before a send");
        ScriptSource.Once(
            Main,
            "if (form.querySelector(\".attachment\") && !picked && !(reply && reply.value)) { e.preventDefault(); if (note) { note.textContent = \"Nobody is picked, so nothing was sent. Your files are still here.\"; note.hidden = false; } }",
            "a send with files and nobody picked is no longer stopped");
    }

    [Fact]
    public void A_removed_chips_file_is_not_sent()
    {
        // Without the guard the chip went from the page and its file was still sent (review, lens 3 round 37).
        ScriptSource.Once(
            Attach,
            "files = files.filter(function (f) { return f !== item.parleyFile; }); item.remove(); sync();",
            "a removed chip's file is still among the files sent");
        ScriptSource.Once(Attach, "item.parleyFile = file;", "a chip no longer knows its file");
        ScriptSource.Once(
            Attach,
            "files.forEach(function (f) { carried.items.add(f); }); input.files = carried.files;",
            "what the form sends is no longer the files kept");
    }

    [Fact]
    public void A_file_dragged_over_the_page_does_not_make_the_browser_leave_it()
    {
        // Without the guard a file let fall outside the box opened in the browser, and the conversation and its draft were
        // gone (review, lens 3 round 37).
        ScriptSource.Once(
            Attach,
            "document.addEventListener(\"dragover\", function (e) { if (!carriesFiles(e)) { return; } e.preventDefault();",
            "dragging a file over the page no longer stops the browser opening it");
        ScriptSource.Once(
            Attach,
            "document.addEventListener(\"drop\", function (e) { unmark(); if (!carriesFiles(e)) { return; } e.preventDefault();",
            "dropping a file on the page no longer stops the browser opening it");
    }

    [Fact]
    public void A_drop_goes_to_the_box_it_lands_on_then_the_one_being_written_in_then_the_only_one()
    {
        // With several message boxes on a page (the Inbox), a drop with no rule would attach to whichever box the script
        // found first, under a row the person was not answering.
        Assert.Equal(
            "var at = e.target instanceof Element ? e.target.closest(\"form\") : null; "
            + "var inForm = at ? at.querySelector(\"[data-attach]\") : null; "
            + "var focused = document.activeElement instanceof Element ? document.activeElement.closest(\"[data-attach]\") : null; "
            + "return inForm || focused || (holders.length === 1 ? holders[0] : null);",
            ScriptSource.Body(Attach, "holderFor"));
    }

    [Fact]
    public void The_to_line_is_drawn_from_the_ticked_agents_alone()
    {
        // The Everyone box is gone (exchange 128: the person dropped it from Choose recipients), so the tree's script reads
        // only the agents' boxes and says nothing of everyone. A leftover branch would say "everyone" for a box nobody draws.
        ScriptSource.Once(Tree, "return [].slice.call(document.querySelectorAll('input[name=\"Targets\"]'));", "the boxes the To line reads changed");
        Assert.DoesNotContain("Everyone", Tree, StringComparison.Ordinal);
        Assert.DoesNotContain("everyone in this conversation", Tree, StringComparison.Ordinal);
    }

    [Fact]
    public void Backspace_on_a_chip_removes_it()
    {
        // Without the guard Backspace and Delete on a focused chip did nothing, the keys an input chip takes (review, lens 3
        // round 37).
        ScriptSource.Once(
            Tree,
            "summary.addEventListener(\"keydown\", function (e) { var x = e.target.closest ? e.target.closest(\"[data-remove]\") : null; " +
            "if (x && (e.key === \"Backspace\" || e.key === \"Delete\")) { e.preventDefault(); untick(x.getAttribute(\"data-remove\")); } });",
            "Backspace and Delete on a chip no longer remove it");
    }

    [Fact]
    public void Removing_a_chip_unticks_only_its_agent()
    {
        // Without the name in the test removing one chip unticked every agent, and without the checked test it sent a
        // change for boxes that were already clear (review, lens 3 round 37).
        var untick = Assert.Single(Regex.Matches(
            Tree,
            """boxes\(\)\.forEach\(function \(b\) \{ if \((?<condition>[^)]*)\) \{ b\.checked = false; b\.dispatchEvent\(new Event\("change", \{ bubbles: true \}\)\); \} \}\);""",
            RegexOptions.None,
            TimeSpan.FromSeconds(1)));

        Assert.Equal(
            new HashSet<string>(StringComparer.Ordinal) { "b.name === \"Targets\"", "b.value === name", "b.checked" },
            ScriptSource.Terms(untick.Groups["condition"].Value, "&&"));
    }
}
