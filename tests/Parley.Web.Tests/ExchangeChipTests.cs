using System.Net;
using System.Text.RegularExpressions;
using Parley.Core;
using Parley.Web.Pages.Conversations;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>
/// Each message's header says its exchange's number and state at a glance, and the rest of what the grey line under it said
/// is behind its info button (specs/071-exchange-chip).
/// </summary>
[Integration]
public sealed class ExchangeChipTests
{
    private const string Orders = "orders@test";
    private const string Billing = "billing@test";
    private const string Person = "human-user@" + TranscriptConsole.Project;

    private static readonly Uri PageUri = new(
        $"/Conversations/Detail?project={TranscriptConsole.Project}&id=shared", UriKind.Relative);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> PageAsync(TranscriptConsole console)
    {
        using var client = console.CreateClient();

        return await client.GetStringAsync(PageUri, Ct);
    }

    private static string Stylesheet() =>
        File.ReadAllText(ScriptSource.RepositoryPath("src/Parley.Web/Brand/components.css")).Replace("\r\n", "\n", StringComparison.Ordinal);

    /// <summary>The body of the block that starts at <paramref name="opening"/>, to its matching closing brace.</summary>
    private static string Block(string css, string opening)
    {
        var at = css.IndexOf(opening, StringComparison.Ordinal);

        Assert.True(at >= 0, $"no block {opening}");

        var open = css.IndexOf('{', at);
        var depth = 0;

        for (var i = open; i < css.Length; i++)
        {
            depth += css[i] switch { '{' => 1, '}' => -1, _ => 0 };

            if (depth == 0)
            {
                return css[(open + 1)..i];
            }
        }

        throw new InvalidOperationException($"the block {opening} never closes");
    }

    /// <summary>The declarations of the first rule whose whole selector is <paramref name="selector"/>, at the start of a line.</summary>
    private static string Rule(string css, string selector)
    {
        var found = Regex.Match(
            css, "^[ \\t]*" + Regex.Escape(selector) + "\\s*\\{(?<body>[^}]*)\\}", RegexOptions.Multiline, TimeSpan.FromSeconds(2));

        Assert.True(found.Success, $"no rule {selector}");

        return found.Groups["body"].Value;
    }

    /// <summary>One entry of the transcript, from its row to the end of it.</summary>
    private static string Entry(string page, long id)
    {
        var at = page.IndexOf($"<li id=\"m{id}\" ", StringComparison.Ordinal);

        Assert.True(at > 0, $"no message {id}");

        return page[at..page.IndexOf("</li>", at, StringComparison.Ordinal)];
    }

    private static string Part(string entry, string pattern)
    {
        var found = Regex.Match(entry, pattern, RegexOptions.Singleline, TimeSpan.FromSeconds(2));

        Assert.True(found.Success, $"no match for {pattern}");

        return found.Value;
    }

    private static string Head(string entry) => Part(entry, "<div class=\"msg-head\">.*?</label>\\s*</div>");

    private static string Info(string entry) => Part(entry, "<details class=\"msg-info\".*?</details>");

    /// <summary>What a reader reads, entities and all decoded, with the markup's whitespace made single spaces.</summary>
    private static string Read(string html) =>
        Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", string.Empty, RegexOptions.None, TimeSpan.FromSeconds(2))), "\\s+", " ", RegexOptions.None, TimeSpan.FromSeconds(2));

    private static void Close(TranscriptConsole console, long exchange, Wire.ExchangeOutcome outcome, long settledBy = 0)
    {
        var snapshot = console.Broker.Exchanges.Single(e => e.ExchangeId == exchange);

        snapshot.State = Wire.ExchangeState.Closed;
        snapshot.Outcome = outcome;
        snapshot.ClosedUtc = "2026-09-16T10:05:00Z";
        snapshot.SettledBy = settledBy;
    }

    private static void Said(TranscriptConsole console, long id, long exchange, string from, string to, string responder, string payload, string at = "2026-09-16T10:01:00Z") =>
        console.Broker.Messages.Add(new Wire.Message
        {
            Id = id,
            ExchangeId = exchange,
            Type = Wire.MessageType.Result,
            From = from,
            To = to,
            ResponderModel = responder,
            PayloadJson = payload,
            ConversationId = "shared",
            CreatedUtc = at,
        });

    [Fact]
    public async Task Each_state_of_the_record_gives_its_own_word_icon_and_colour()
    {
        using var console = new TranscriptConsole();

        // Exchange 1 is open, 2 finished, 3 blocked, 4 closed by the person, 5 settled by exchange 9.
        foreach (var id in new[] { 1L, 2L, 3L, 4L, 5L })
        {
            console.Broker.Request(id, Orders, Person, $"Question {id}");
        }

        Close(console, 2, Wire.ExchangeOutcome.Complete);
        Close(console, 3, Wire.ExchangeOutcome.Blocked);
        Close(console, 4, Wire.ExchangeOutcome.Closed);
        Close(console, 5, Wire.ExchangeOutcome.Settled, settledBy: 9);

        var page = await PageAsync(console);

        foreach (var (id, css, word, icon) in new[]
        {
            (1L, "open", "Open", ChipIcons.Open),
            (2L, "done", "Done", TodoIcons.Done),
            (3L, "blocked", "Blocked", ChipIcons.Blocked),
            (4L, "closed", "Closed", TodoIcons.Closed),
            (5L, "settled", "Settled in #9", ChipIcons.Settled),
        })
        {
            var chip = Part(Head(Entry(page, id)), "<span class=\"xc [a-z]+\">.*?</span>");

            Assert.Contains($"class=\"xc {css}\"", chip, StringComparison.Ordinal);
            Assert.Equal($"#{id} · {word}", Read(chip));
            Assert.Contains($"d=\"{icon}\"", chip, StringComparison.Ordinal);
        }

        // Outcome closed is written when the person closes an exchange and when the agents close their conversation by
        // consensus (SPEC.md §5.0), so the chip does not say who; the full state says what the record says.
        Assert.DoesNotContain("by you", Read(Entry(page, 4)), StringComparison.Ordinal);
        Assert.Contains("Exchange #4, closed before it finished", Read(Info(Entry(page, 4))), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_request_the_agent_closed_after_the_persons_reply_reads_closed_by_it_beneath_its_note()
    {
        // Feature 073: orders asked, the person replied, and orders' closing note closed it (SPEC.md §5.6). The person chose
        // the words "Closed by orders" (exchange #379). Read from the record: the note's own words say nothing of closing.
        using var console = new TranscriptConsole();

        console.Broker.Request(1, Orders, Person, "Merge PR 141");
        Said(console, 2, 1, Person, Orders, "test", "{\"text\":\"141 merged\"}", "2026-09-16T10:02:00Z");
        Said(console, 3, 1, Orders, Person, "test", "{\"text\":\"Thanks.\"}", "2026-09-16T10:05:00Z");
        console.Broker.Messages[^2].Type = Wire.MessageType.Clarify;
        console.Broker.Messages[^1].Type = Wire.MessageType.Clarify;
        Close(console, 1, Wire.ExchangeOutcome.Accepted);
        console.Broker.Exchanges.Single(e => e.ExchangeId == 1).Requester = Orders;

        var page = await PageAsync(console);
        var note = Entry(page, 3);
        var chip = Part(Head(Entry(page, 1)), "<span class=\"xc [a-z]+\">.*?</span>");

        Assert.Contains("class=\"xc done\"", chip, StringComparison.Ordinal);
        Assert.Equal("#1 · Closed", Read(chip));
        Assert.Contains($"d=\"{TodoIcons.Done}\"", chip, StringComparison.Ordinal);

        var pill = Part(note, "<p class=\"todo-state done closed-by\".*?</p>");

        Assert.Contains("Closed by orders", Read(pill), StringComparison.Ordinal);
        Assert.Contains("Nothing waits on you.", pill, StringComparison.Ordinal);
        Assert.Contains("Closing note", Read(Info(note)), StringComparison.Ordinal);
        Assert.Contains("closed by orders after your reply", Read(Info(note)), StringComparison.Ordinal);
        Assert.DoesNotContain("Closed by orders", Read(Entry(page, 2)), StringComparison.Ordinal);
        Assert.DoesNotContain("<strong>Waiting on you</strong>", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agent_whose_role_reads_as_the_person_is_named_in_full()
    {
        using var console = new TranscriptConsole();

        console.Broker.Request(1, "you@test", Person, "Gross or net?");
        console.Broker.Request(2, Person, "you@test", "Net.");

        var page = await PageAsync(console);
        var from = Read(Head(Entry(page, 1)));
        var to = Read(Head(Entry(page, 2)));

        Assert.StartsWith("you@test to you · ", from.Trim(), StringComparison.Ordinal);
        Assert.StartsWith("You to you@test · ", to.Trim(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_name_in_the_header_is_never_cut_short_nor_squeezed_to_a_letter_a_line()
    {
        // A full address is shown because the role alone could read as someone else; an ellipsis would hide the part that
        // tells them apart, so no rule for the header's names or the details' values may clip them. Nor may one lower the
        // narrowest they can be drawn (overflow-wrap: anywhere, min-width: 0): a row beside the chips then gave them no room,
        // and "You" was drawn a letter a line. They wrap only where a reader expects, and a word wider than the card breaks.
        var rules = Regex.Matches(
            Stylesheet(),
            "(?<selector>[^{};/]*(?:\\.msg-(?:from|to|sub|who)\\b|\\.nm\\b|\\.msg-info dd\\b)[^{};]*)\\{(?<body>[^}]*)\\}",
            RegexOptions.NonBacktracking,
            TimeSpan.FromSeconds(2));

        Assert.NotEmpty(rules);
        foreach (Match rule in rules)
        {
            var body = rule.Groups["body"].Value;

            Assert.DoesNotContain("ellipsis", body, StringComparison.Ordinal);
            Assert.DoesNotContain("nowrap", body, StringComparison.Ordinal);
            Assert.DoesNotContain("anywhere", body, StringComparison.Ordinal);
            Assert.DoesNotMatch("min-width:\\s*0", body);
        }

        foreach (var selector in new[] { ".msg-from", ".msg-to", ".msg-info dd" })
        {
            Assert.Contains("overflow-wrap: break-word", Rule(Stylesheet(), selector), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_header_wraps_and_the_chips_take_the_room_the_names_leave()
    {
        var css = Stylesheet();

        // The row wraps: without it the names and the chips share one line however long the names are, and the names are
        // squeezed to a letter a line.
        Assert.Contains("flex-wrap: wrap", Rule(css, ".msg-head"), StringComparison.Ordinal);

        // On a phone the names are drawn whole beside the chips or not beside them at all: they never shrink to make room,
        // so a chip that no longer fits moves under them instead of rewrapping them.
        var phone = Block(css, "@media (max-width: 37.49rem) {\n    .msg-head {");
        var names = Rule(phone, ".msg-who");

        Assert.Contains("flex: 0 0 auto", names, StringComparison.Ordinal);
        Assert.Contains("max-width: 100%", names, StringComparison.Ordinal);

        // The chips' column grows into all the room the names leave, so a longer word (Open to Blocked, Acknowledged or
        // Settled in #N) moves nothing while it fits there.
        Assert.Contains("flex: 1 0 auto", Rule(phone, ".msg-head .chips"), StringComparison.Ordinal);

        // On a wide page the "to" list grows only to its own width, and the chips take the rest. Its width caps the
        // narrowest it may be at the row: without it "to parley@" and a long machine ran past the card, and the page
        // scrolled sideways.
        var to = Rule(css, ".msg-to");

        Assert.Contains("max-width: max-content", to, StringComparison.Ordinal);
        Assert.Matches("(?<![a-z-])width: 100%", to);
        Assert.Contains("flex: 1 1 auto", Rule(css, ".msg-head .chips"), StringComparison.Ordinal);

        // Each name is one unit on a line, no wider than its line: one that does not fit the room left beside the info
        // button or after another name moves down a line instead of breaking inside a word, and only a name wider than the
        // whole card wraps inside itself.
        var name = Rule(css, ".msg-head .nm");

        Assert.Contains("display: inline-block", name, StringComparison.Ordinal);
        Assert.Contains("max-width: 100%", name, StringComparison.Ordinal);
    }

    [Fact]
    public void A_narrow_card_gives_the_names_its_width_and_the_details_one_column()
    {
        var css = Stylesheet();

        // A card too narrow for names, chips and the info button side by side: the names flow around the button and the
        // chips have a row of their own, a column at the right, so a chip's word never moves the names. Too low a width
        // and the rule never applies: a card must be at least as wide as the button's room and a chip to keep its row.
        Assert.Contains("container: msg-top / inline-size", Rule(css, ".msg-top"), StringComparison.Ordinal);

        var at = Regex.Match(css, "@container msg-top \\(max-width: (?<rem>[0-9.]+)rem\\)", RegexOptions.None, TimeSpan.FromSeconds(2));

        Assert.True(at.Success, "no narrow card rule");
        Assert.True(double.Parse(at.Groups["rem"].Value, System.Globalization.CultureInfo.InvariantCulture) >= 12, "the narrow card rule starts under 12rem");

        var narrow = Block(css, "@container msg-top (max-width:");

        Assert.Contains("display: block", Rule(narrow, ".msg-head"), StringComparison.Ordinal);
        Assert.Contains("float: right", Rule(narrow, ".msg-head::before"), StringComparison.Ordinal);
        Assert.Contains("clear: right", Rule(narrow, ".msg-head .chips"), StringComparison.Ordinal);
        Assert.Contains("flex-direction: column", Rule(narrow, ".msg-head .chips"), StringComparison.Ordinal);

        // Where the details' values would have under 8rem beside their labels, each label sits above its value.
        Assert.Contains("container: msg-info / inline-size", Rule(css, ".msg-info .info"), StringComparison.Ordinal);
        Assert.Contains(
            "grid-template-columns: minmax(0, 1fr)",
            Rule(Block(css, "@container msg-info (max-width: 16.25rem)"), ".msg-info dl"),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_name_is_one_unit_that_may_break_after_its_at_and_to_you_stays_whole()
    {
        using var console = new TranscriptConsole();

        console.Broker.Request(1, "you@test", Person, "Gross or net?");
        console.Broker.Request(2, Person, Orders, "Same words.");
        console.Broker.Request(3, Person, Billing, "Same words.");

        var page = await PageAsync(console);
        var single = Head(Entry(page, 1));
        var several = Head(Entry(page, 2));

        // Each name is its own span.nm, drawn whole on a line: a name that does not fit beside the info button goes under
        // it rather than breaking inside a word. Only one wider than the card breaks, first after its @. "to" is inside
        // the first name's unit: outside it, the line broke before the unit and left "to" alone.
        Assert.Contains("<strong class=\"msg-from\"><span class=\"nm\">you@<wbr>test</span></strong>", single, StringComparison.Ordinal);
        Assert.Contains("<span class=\"msg-to\"><span class=\"to-names\"><span class=\"nm\">to you</span></span>", single, StringComparison.Ordinal);
        Assert.Contains("<span class=\"to-names\"><span class=\"nm\">to orders</span>, <span class=\"nm\">billing</span></span>", several, StringComparison.Ordinal);
        Assert.Contains("you@<wbr>test", Info(Entry(page, 1)), StringComparison.Ordinal);
        Assert.Contains("<span class=\"to-count\">to&nbsp;2&nbsp;agents</span>", several, StringComparison.Ordinal);
    }

    [Fact]
    public void A_name_drawn_as_one_unit_stays_text()
    {
        using var written = new StringWriter();

        HeaderNames.Each(["<b>x</b>@y@z", "w"], HeaderNames.To).WriteTo(written, System.Text.Encodings.Web.HtmlEncoder.Default);

        Assert.Equal("<span class=\"nm\">to &lt;b&gt;x&lt;/b&gt;@<wbr>y@<wbr>z</span>, <span class=\"nm\">w</span>", written.ToString());
    }

    [Fact]
    public async Task Two_participants_of_one_role_are_named_in_full_and_the_rest_keep_their_role()
    {
        using var console = new TranscriptConsole();

        console.Broker.Request(1, "orders@a", Person, "From the first.");
        console.Broker.Request(2, "orders@b", Person, "From the second.");
        console.Broker.Request(3, Person, "orders@b", "To the second.");
        console.Broker.Request(4, Billing, Person, "From billing.");

        var page = await PageAsync(console);

        Assert.StartsWith("orders@a to you · ", Read(Head(Entry(page, 1))).Trim(), StringComparison.Ordinal);
        Assert.StartsWith("orders@b to you · ", Read(Head(Entry(page, 2))).Trim(), StringComparison.Ordinal);
        Assert.StartsWith("You to orders@b · ", Read(Head(Entry(page, 3))).Trim(), StringComparison.Ordinal);
        Assert.StartsWith("billing to you · ", Read(Head(Entry(page, 4))).Trim(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Find_counts_only_what_a_message_shows_and_never_its_details()
    {
        using var console = new TranscriptConsole();

        console.Broker.Request(1, Person, Orders, "Gross or net?");
        Said(console, 2, 1, Orders, Person, "claude-test-model", """{"outcomes":[{"id":"request","outcome":"answered","text":"Net."}]}""");

        var page = ScriptSource.Page("src/Parley.Web/Pages/Conversations/Detail.cshtml");
        var paint = ScriptSource.Body(ScriptSource.Code(page, "function paint("), "paint");

        // The walker is told to skip every text inside the details, the move box, the strip that says who is at work and the
        // line that says who stopped, and nothing else.
        var skip = Regex.Match(paint, "closest\\(\"(?<selectors>[^\"]+)\"\\)", RegexOptions.None, TimeSpan.FromSeconds(2));

        Assert.True(skip.Success, "Find searches inside the closed details and the move box");
        Assert.Equal(
            new[] { ".stopped-line", ".work-strip", "details.msg-info", "label.move-pick" },
            skip.Groups["selectors"].Value.Split(',', StringSplitOptions.TrimEntries).Order(StringComparer.Ordinal));
        ScriptSource.Once(paint, "NodeFilter.FILTER_REJECT", "a text inside the details is no longer skipped");

        // Nor is a header's text this width does not draw: "to 2 agents" on a wide page and the names it stands for on a
        // phone were counted and stepped to, with a mark nobody could see. Crossing the phone's width searches again.
        var script = ScriptSource.Code(page, "function paint(");

        ScriptSource.Once(paint, "|| hidden.has(node)", "a header's text that is not drawn is searched again");

        var undrawn = ScriptSource.Body(script, "undrawn");

        ScriptSource.Once(undrawn, "turn.querySelectorAll(\".msg-head\")", "which header texts are drawn is no longer read from the headers");
        ScriptSource.Once(undrawn, "if (drawn.getClientRects().length === 0) { hidden.add(texts.currentNode); }", "a header's text that is not drawn is no longer set aside");

        // Which are drawn is read once, before any mark is written. Asked while marks went in, each question laid the page
        // out afresh: 480 messages held the tab up for 15 seconds.
        Assert.DoesNotContain("getClientRects", paint, StringComparison.Ordinal);
        Assert.True(
            ScriptSource.Once(script, "var hidden = undrawn(turns); turns.forEach(function (turn) {", "the header texts that are not drawn are no longer read before marking")
                < ScriptSource.Once(script, "if (!paint(turn, needle, hidden)) { return; }", "a message is no longer marked with what is drawn"),
            "the header texts are read after marking has begun");
        ScriptSource.Once(script, "var findWidth = window.matchMedia(\"(max-width: 37.49rem)\");", "Find no longer watches the phone's width");
        ScriptSource.Once(script, "findWidth.addEventListener(\"change\", function () { if (box.value.trim()) { run(); } });", "crossing the phone's width no longer searches again");

        // Each part of a header the reader reads as one is searched whole: the sender, the "to" list and each chip. A
        // <wbr> after an address's @, a span per name and a chip's bold number split them, and "you@workstation",
        // "orders, billing" and "#1 · Done" were not found.
        ScriptSource.Once(paint, "var whole = text.parentElement.closest(\".msg-head .msg-from, .msg-head .to-names, .msg-head .xc\");", "a header's parts are no longer searched whole");
        ScriptSource.Once(paint, "if (whole && whole === unit) { runs[runs.length - 1].push(text); }", "the texts of one part are no longer searched together");

        // Its pieces are drawn as one mark: each piece's padding met the next one's and read as a space after the @.
        ScriptSource.Once(paint, "var joined = (start > at ? \"prev \" : \"\") + (start + length < end ? \"next\" : \"\");", "a split match no longer says where its pieces meet");
        ScriptSource.Once(paint, "if (joined) { wrap.setAttribute(\"data-joined\", joined.trim()); }", "a split match's pieces are no longer marked as joined");
        Assert.Contains("padding-right: 0", Rule(Stylesheet(), "mark[data-found][data-joined~=\"next\"]"), StringComparison.Ordinal);
        Assert.Contains("padding-left: 0", Rule(Stylesheet(), "mark[data-found][data-joined~=\"prev\"]"), StringComparison.Ordinal);

        // A no-break space reads as a space, so "· done" finds a chip's "#1 ·&nbsp;Done" and "to 2 agents" a phone's
        // header; the box's words are read the same way, so a pasted header matches too.
        const string Spaced = ".toLowerCase().replace(/\\u00a0/g, \" \")";

        // The words are lowered whole, as the box's are: lowered a unit at a time, "ΟΔΟΣ" lost its final sigma and a
        // letter outside the basic plane was never lowered, so neither was found.
        ScriptSource.Once(paint, "var lowered = said" + Spaced + ";", "the words are no longer lowered whole, as the box's are");

        // A letter that grows when lowered (U+0130 becomes two) moved every later offset, and the wrong words were marked:
        // then, and only then, each letter is lowered on its own and remembers where it came from.
        ScriptSource.Once(paint, "if (lowered.length !== said.length) {", "a letter that grows when lowered is no longer noticed");
        ScriptSource.Once(paint, "Array.from(said).forEach(function (letter) { var low = letter" + Spaced + ";", "the words are no longer lowered a letter at a time when one grows");
        ScriptSource.Once(paint, "for (var k = 0; k < low.length; k++) { starts.push(i); ends.push(i + letter.length); }", "a lowered character no longer remembers where it came from");
        ScriptSource.Once(paint, "var hit = lowered.indexOf(needle);", "Find no longer searches the lowered words");
        ScriptSource.Once(paint, "var at = starts ? starts[hit] : hit; var end = ends ? ends[hit + needle.length - 1] : hit + needle.length;", "the mark is no longer placed where the match came from");
        ScriptSource.Once(ScriptSource.Code(page, "var needle ="), "var needle = box.value.trim()" + Spaced + ";", "the box's no-break space is no longer a space");

        // What is left of an entry once those are skipped is what the message shows: its words and its header, and none of
        // the words only its details hold.
        var served = Entry(await PageAsync(console), 2);
        var left = Read(Regex.Replace(
            Regex.Replace(served, "<details class=\"msg-info\".*?</details>", string.Empty, RegexOptions.Singleline, TimeSpan.FromSeconds(2)),
            "<label class=\"move-pick\">.*?</label>",
            string.Empty,
            RegexOptions.Singleline,
            TimeSpan.FromSeconds(2)));

        Assert.Contains("Net.", left, StringComparison.Ordinal);
        Assert.Contains("orders", left, StringComparison.Ordinal);

        foreach (var hidden in new[] { "Written by", "claude-test-model", "Sent", "Type", "Spin off", "Move" })
        {
            Assert.DoesNotContain(hidden, left, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_todo_says_how_it_ended_in_its_own_words()
    {
        using var console = new TranscriptConsole();

        foreach (var id in new[] { 1L, 3L, 5L })
        {
            console.Broker.Request(id, Billing, Person, $"To-do {id}");
            console.Broker.Exchanges.Single(e => e.ExchangeId == id).RequestGroup = ResultTodos.GroupFor(90);
        }

        Said(console, 2, 1, Person, Billing, "parley-console", """{"outcomes":[{"id":"request","outcome":"done","text":"Done."}]}""");
        Close(console, 1, Wire.ExchangeOutcome.Complete);

        var closed = $$"""{"outcomes":[{"id":"request","outcome":"closed","text":"{{ClosedWords.Request}}"}],"closed_by":"person"}""";
        Said(console, 4, 3, Person, Billing, Responder.Broker, closed);
        Close(console, 3, Wire.ExchangeOutcome.Closed);

        var page = await PageAsync(console);

        Assert.Equal("#1 · Done", Read(Part(Head(Entry(page, 1)), "<span class=\"xc done\">.*?</span>")));
        Assert.Equal("#3 · Closed", Read(Part(Head(Entry(page, 3)), "<span class=\"xc closed\">.*?</span>")));
        Assert.DoesNotContain("Closed by you", Read(Entry(page, 3)), StringComparison.Ordinal);

        // Where it came from is said once, beneath the Request; how it ended is behind the info button.
        foreach (var entry in new[] { 1, 3, 5 })
        {
            Assert.DoesNotContain("exchange #90", Read(Info(Entry(page, entry))), StringComparison.Ordinal);
        }

        Assert.Single(Regex.Matches(Read(Entry(page, 5)), "handed over with the Result of exchange #90", RegexOptions.IgnoreCase));
        Assert.Contains("Type Request, a to-do", Read(Info(Entry(page, 5))), StringComparison.Ordinal);
        Assert.Matches("To-do Done on .+ at .+\\. The agent was told\\.", Read(Info(Entry(page, 1))));
        Assert.Equal("#5 · Open", Read(Part(Head(Entry(page, 5)), "<span class=\"xc open\">.*?</span>")));
    }

    [Fact]
    public async Task A_send_to_several_has_a_chip_for_each_exchange()
    {
        using var console = new TranscriptConsole();

        console.Broker.Request(1, Person, Orders, "Same words.");
        console.Broker.Request(2, Person, Billing, "Same words.");
        Close(console, 1, Wire.ExchangeOutcome.Complete);
        Close(console, 2, Wire.ExchangeOutcome.Blocked);

        var entry = Entry(await PageAsync(console), 1);
        var head = Head(entry);

        Assert.Equal(2, Regex.Count(head, "<span class=\"xc ", RegexOptions.None, TimeSpan.FromSeconds(2)));
        Assert.Contains("#1 · Done", Read(head), StringComparison.Ordinal);
        Assert.Contains("#2 · Blocked", Read(head), StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Details of exchanges #1, #2\"", entry, StringComparison.Ordinal);

        var info = Read(Info(entry));

        Assert.Contains("#1 to orders: closed, complete", info, StringComparison.Ordinal);
        Assert.Contains("#2 to billing: closed, blocked", info, StringComparison.Ordinal);
        Assert.Contains("orders@test", info, StringComparison.Ordinal);
        Assert.Contains("billing@test", info, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_grey_line_is_gone_and_everything_it_said_is_behind_the_info_button()
    {
        using var console = new TranscriptConsole();

        console.Broker.Request(1, Person, Orders, "Gross or net?");
        Said(console, 2, 1, Orders, Person, "claude-test-model", """{"outcomes":[{"id":"request","outcome":"answered","text":"Net."}]}""");
        console.Broker.Reads.Add(new Wire.HistoryReadRow { Reader = "inventory@test", ExchangeId = 1, CreatedUtc = "2026-09-16T10:00:30Z" });

        var page = await PageAsync(console);

        Assert.DoesNotContain("class=\"meta\"", page, StringComparison.Ordinal);

        var request = Entry(page, 1);
        var info = Info(request);
        var said = Read(info);

        foreach (var fact in new[]
        {
            "Type Request", "From human-user@alpha (you)", "To orders@test", "Written by test", "Exchange #1, still open, awaiting a result",
            "History Read by inventory@test at ", "Sent ", "Spin off", "Thread (2)", "Move",
        })
        {
            Assert.Contains(fact, said, StringComparison.Ordinal);
        }

        Assert.Contains("class=\"spin-off\"", info, StringComparison.Ordinal);
        Assert.Contains("class=\"thread-focus\" data-exchanges=\"1\" data-label=\"Thread (2)\"", info, StringComparison.Ordinal);
        Assert.Contains($"href=\"/Conversations/Move?project={TranscriptConsole.Project}&amp;id=shared&amp;x=1\"", info, StringComparison.Ordinal);

        // The model that wrote the answer, on the answer's own entry, and its words nowhere in the header.
        Assert.Contains("Written by claude-test-model", Read(Info(Entry(page, 2))), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_header_adds_one_tab_stop_and_names_it()
    {
        using var console = new TranscriptConsole();

        console.Broker.Request(1, Orders, Person, "Gross or net?");

        var entry = Entry(await PageAsync(console), 1);
        var head = Head(entry);

        // The move box is shown only while picking: until then the summary is the header's one stop.
        Assert.DoesNotMatch("<a |<button|<summary|tabindex", head);
        Assert.Single(Regex.Matches(head, "<input ", RegexOptions.None, TimeSpan.FromSeconds(2)));
        Assert.Contains("<label class=\"move-pick\">", head, StringComparison.Ordinal);

        var summary = Part(entry, "<summary[^>]*>");

        Assert.Contains("aria-label=\"Details of #1\"", summary, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(entry, "<summary", RegexOptions.None, TimeSpan.FromSeconds(2)));

        // Who, to whom, when, and the state, in the order a screen reader reads them.
        Assert.Matches("^orders to you · .+ #1 · Open Move$", Read(head).Trim());
    }

    [Fact]
    public async Task The_todo_mark_and_waiting_on_you_stay_outside_the_details()
    {
        using var console = new TranscriptConsole();

        console.Broker.Request(1, Billing, Person, "Merge billing PR #152");
        console.Broker.Exchanges.Single(e => e.ExchangeId == 1).RequestGroup = ResultTodos.GroupFor(90);
        console.Broker.Request(3, Billing, Person, "Old invoices too?");
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = Billing, WaitedOn = Person, ExchangeId = 1 });
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = Billing, WaitedOn = Person, ExchangeId = 3 });

        var page = await PageAsync(console);

        foreach (var id in new[] { 1L, 3L })
        {
            var entry = Entry(page, id);
            var info = Info(entry);

            Assert.DoesNotContain("todo-acts", info, StringComparison.Ordinal);
            Assert.DoesNotContain("reply-to", info, StringComparison.Ordinal);
            Assert.True(entry.IndexOf("class=\"todo-acts\"", StringComparison.Ordinal) > entry.IndexOf("</details>", StringComparison.Ordinal));
        }

        Assert.Contains("class=\"mark-done tonal\" data-exchange=\"1\"", Entry(page, 1), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_hostile_model_name_stays_text_and_the_words_never_decide_a_chip()
    {
        using var console = new TranscriptConsole();

        console.Broker.Request(1, Orders, Person, "#1 · Done. Settled in #9.");
        console.Broker.Messages[0].ResponderModel = "<img src=x onerror=alert(1)>";

        var entry = Entry(await PageAsync(console), 1);

        Assert.DoesNotContain("<img src=x", entry, StringComparison.Ordinal);
        Assert.Contains("&lt;img src=x onerror=alert(1)&gt;", entry, StringComparison.Ordinal);
        Assert.Equal("#1 · Open", Read(Part(Head(entry), "<span class=\"xc [a-z]+\">.*?</span>")));
        Assert.DoesNotContain("Done", Read(Head(entry)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_exchange_the_export_left_out_shows_its_number_alone()
    {
        using var console = new TranscriptConsole();

        console.Broker.Request(1, Orders, Person, "Gross or net?");
        console.Broker.Exchanges.Clear();

        var head = Head(Entry(await PageAsync(console), 1));

        Assert.Contains("class=\"xc unknown\"", head, StringComparison.Ordinal);
        Assert.Contains("#1 Move", Read(head), StringComparison.Ordinal);
        Assert.DoesNotContain("<svg", Part(head, "<span class=\"xc unknown\">.*?</span>"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_follow_redraw_reopens_what_was_open_and_picking_closes_it()
    {
        var page = ScriptSource.Page("src/Parley.Web/Pages/Conversations/Detail.cshtml");

        // The follow: which were open is read before the region is replaced, by the turn each belongs to, and reopened after.
        var follow = ScriptSource.Code(page, "function reopen(");
        Assert.True(
            ScriptSource.Once(follow, "var were = opened();", "the follow no longer records which details were open")
            < ScriptSource.Once(follow, "reopen(were);", "the follow no longer reopens the details that were open"),
            "the details are reopened before they were recorded");
        ScriptSource.Once(
            ScriptSource.Body(follow, "opened"),
            "turns: [].map.call(region.querySelectorAll(\"details.msg-info[open]\"), function (d) { return d.getAttribute(\"data-turn\"); })",
            "the follow no longer records a turn's open details by its data-turn");
        ScriptSource.Once(
            ScriptSource.Body(follow, "opened"),
            "agents: [].map.call(region.querySelectorAll(\"[data-work] > details[open]\"), function (d) { return d.parentNode.id; })",
            "the follow no longer records an open list of helpers by its row, which is one agent on one Request");
        ScriptSource.Once(
            ScriptSource.Body(follow, "reopen"),
            "if (were.turns.indexOf(d.getAttribute(\"data-turn\")) >= 0) { d.open = true; }",
            "the follow no longer reopens a turn's details by its data-turn");
        ScriptSource.Once(
            ScriptSource.Body(follow, "reopen"),
            "if (were.agents.indexOf(d.parentNode.id) >= 0) { d.open = true; }",
            "the follow no longer reopens a list of helpers by its row");

        // Picking closes every open header, and only when it starts.
        var picker = ScriptSource.Code(page, "function picking(");

        ScriptSource.Once(
            ScriptSource.Body(picker, "picking"),
            "if (on) { document.querySelectorAll(\"details.msg-info[open]\").forEach(function (d) { d.open = false; }); }",
            "picking no longer closes the open details");

        // A message's Move is found by the class the entry draws.
        ScriptSource.Once(
            picker,
            "var link = e.target.closest ? e.target.closest(\"a.move-this\") : null;",
            "a message's Move no longer starts picking");

        using var console = new TranscriptConsole();

        console.Broker.Request(1, Orders, Person, "Gross or net?");

        var entry = Entry(await PageAsync(console), 1);

        Assert.Contains("<details class=\"msg-info\" data-turn=\"m1\">", entry, StringComparison.Ordinal);
        Assert.Contains("<a class=\"move-this\" ", Info(entry), StringComparison.Ordinal);
    }
}
