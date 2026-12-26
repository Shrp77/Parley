using System.Text.RegularExpressions;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>
/// The message box's one To line (feature 075, User Story 3): the boxes the form sends, in the form and nowhere else, and the
/// script that draws them as names, or gives way to a reply.
/// </summary>
/// <remarks>
/// How the line looks and wraps is looked at in a browser. What is held here is what the page carries, and, there being no
/// script engine, the statements that keep the line true, read as code (<see cref="ScriptSource"/>).
/// </remarks>
[Integration]
public sealed partial class TheToLineTests
{
    private const string Seen = "data-seen=\"([0-9A-Fa-f]{64})\"";

    private static readonly Uri PageUri = new(
        $"/Conversations/Detail?project={TranscriptConsole.Project}&id=shared", UriKind.Relative);

    [GeneratedRegex("""<form method="post" id="composer"[\s\S]*?</form>""")]
    private static partial Regex Composer();

    [GeneratedRegex("""name="Targets" value="([^"]+)"( checked="checked")? data-name="([^"]+)" """)]
    private static partial Regex Boxes();

    private static string Detail => ScriptSource.Page("src/Parley.Web/Pages/Conversations/Detail.cshtml");

    private static string Line => ScriptSource.Code(Detail, "window.parleyTree = (function () {");

    private static string Css => ScriptSource.Page("src/Parley.Web/Brand/components.css");

    private static Wire.RegistryRow Row(string name, string adapter = "claude-code") =>
        new()
        {
            Name = name,
            Adapter = adapter,
            Tier = Wire.AgentTier.Full,
            Status = Wire.AgentStatus.Active,
            Presence = Wire.AgentPresence.Running,
        };

    /// <summary>One agent in the conversation, and two more in the project.</summary>
    private static TranscriptConsole Project()
    {
        var console = new TranscriptConsole();

        console.Broker.Request(1, "orders@beta", "human-user@alpha", "Which month do you want?");
        console.Broker.Registry.AddRange(
        [
            Row("orders@beta"), Row("billing@beta"), Row("ledger@gamma"),
            Row("human-user@alpha", Parley.Core.PersonSeat.Adapter),
        ]);

        return console;
    }

    private static async Task<string> ReadAsync(TranscriptConsole console, string more = "")
    {
        using var client = console.CreateClient();

        return await client.GetStringAsync(new Uri(PageUri + more, UriKind.Relative), TestContext.Current.CancellationToken);
    }

    private static string[] Ticked(string page) =>
        [.. Boxes().Matches(Composer().Match(page).Value).Where(box => box.Groups[2].Success).Select(box => box.Groups[1].Value)];

    [Fact]
    public async Task Every_box_the_form_sends_is_in_the_form_once_and_nowhere_else_on_the_page()
    {
        using var console = Project();
        var page = await ReadAsync(console);
        var form = Composer().Match(page).Value;

        // In the box itself, so a browser with no script can still say who a message goes to (US1.5).
        Assert.Equal(
            ["human-user@alpha", "orders@beta", "billing@beta", "ledger@gamma"],
            Boxes().Matches(form).Select(box => box.Groups[1].Value));

        // A second box for an agent, tied to the form from elsewhere, would send what the line does not say.
        Assert.Equal(4, Regex.Count(page, "name=\"Targets\"[^\\]]value=", RegexOptions.None, TimeSpan.FromSeconds(2)));
        Assert.DoesNotContain("form=\"composer\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_panel_has_no_list_of_who_to_write_to()
    {
        using var console = Project();
        var page = await ReadAsync(console);
        var from = page.IndexOf("id=\"convo-panel\"", StringComparison.Ordinal);
        var panel = page[from..page.IndexOf("class=\"convo-main\"", from, StringComparison.Ordinal)];

        Assert.Contains("id=\"followed-side\"", panel, StringComparison.Ordinal);
        Assert.DoesNotContain("Targets", panel, StringComparison.Ordinal);
        Assert.DoesNotContain("Who to write to", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Who to talk to", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_script_the_boxes_are_in_view_and_the_line_is_not()
    {
        using var console = Project();
        var page = await ReadAsync(console);

        // The line and its button work only with the script, so both wait for it. The boxes go only once it runs, and come
        // back in a browser that opens no dialog, where the line's one button would do nothing.
        Assert.Matches("""<div class="composer-to" id="to-line"[^>]* hidden>""", page);
        Assert.Matches("""<details class="to-boxes" id="to-list" open data-new="(true|false)">\s*<summary>To</summary>""", page);
        Assert.Contains("html[data-commands]:not([data-no-dialog]) .to-boxes { display: none; }", Css, StringComparison.Ordinal);
        ScriptSource.Once(
            ScriptSource.Code(Detail, "data-no-dialog"),
            "{ choose.hidden = true; document.documentElement.setAttribute(\"data-no-dialog\", \"\"); return; }",
            "a browser that opens no dialog is left with no way to choose");
    }

    [Fact]
    public async Task One_agent_in_the_conversation_is_ticked_to_start_with_so_an_answer_needs_no_choosing()
    {
        // Owner, 2026-11-20: a spin-off was answered and the reply box had nobody ticked. One other party is unambiguous.
        using var console = Project();

        Assert.Equal(["orders@beta"], Ticked(await ReadAsync(console)));
    }

    [Fact]
    public async Task Two_agents_in_it_tick_nobody_and_a_link_that_names_who_wins()
    {
        using var console = Project();
        console.Broker.Request(2, "billing@beta", "human-user@alpha", "And which year?");

        Assert.Empty(Ticked(await ReadAsync(console)));
        Assert.Equal(["billing@beta"], Ticked(await ReadAsync(console, "&with=billing@beta")));
    }

    [Fact]
    public async Task Who_is_ticked_to_start_with_does_not_redraw_the_page_at_the_first_read()
    {
        // The page ticks the one agent in it and a followed read ticks nobody. With the ticks in the digest, every such
        // conversation was drawn again three seconds after it opened, with nothing changed.
        using var console = Project();
        var page = await ReadAsync(console);
        var read = await ReadAsync(console, "&handler=Follow");

        Assert.Equal(["orders@beta"], Ticked(page));
        Assert.DoesNotContain("checked=\"checked\"", read, StringComparison.Ordinal);
        Assert.Equal(Regex.Match(page, Seen).Groups[1].Value, Regex.Match(read, Seen).Groups[1].Value);
        Assert.NotEmpty(Regex.Match(page, Seen).Groups[1].Value);
    }

    [Fact]
    public async Task An_agent_enrolled_while_the_page_is_open_is_drawn_at_the_next_read()
    {
        using var console = Project();
        var before = await ReadAsync(console, "&handler=Follow");

        console.Broker.Registry.Add(Row("inventory@gamma"));

        var after = await ReadAsync(console, "&handler=Follow");

        Assert.NotEqual(Regex.Match(before, Seen).Groups[1].Value, Regex.Match(after, Seen).Groups[1].Value);
        Assert.Contains("name=\"Targets\" value=\"inventory@gamma\"", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_agent_is_named_on_the_line_as_its_messages_name_it()
    {
        // Two participants with one role, so the role alone names neither. The rest go by their role.
        using var console = Project();
        console.Broker.Request(2, "orders@gamma", "human-user@alpha", "And which year?");
        console.Broker.Registry.Add(Row("orders@gamma"));

        var names = Boxes().Matches(await ReadAsync(console)).ToDictionary(box => box.Groups[1].Value, box => box.Groups[3].Value, StringComparer.Ordinal);

        Assert.Equal("orders@beta", names["orders@beta"]);
        Assert.Equal("orders@gamma", names["orders@gamma"]);
        Assert.Equal("billing", names["billing@beta"]);

        // Two that share a role with only one of them in the conversation: the script gives both whole once both are chosen.
        ScriptSource.Once(
            Line,
            "ticked.forEach(function (b) { if (times[says[b.value]] > 1) { says[b.value] = b.value; } });",
            "two agents with one role are drawn under one name");
    }

    [Fact]
    public void The_line_names_every_ticked_agent_the_last_added_first()
    {
        ScriptSource.Once(
            Line,
            "order = chosen.filter(function (name) { return order.indexOf(name) < 0; }) .concat(order.filter(function (name) { return chosen.indexOf(name) >= 0; }));",
            "a new name no longer comes first, or a name taken out stays");
        ScriptSource.Once(Line, "var ticked = boxes().filter(function (b) { return b.checked; });", "the line is not drawn from what the form sends");

        // A name is an agent's own words, so it is never markup, and it is whole in the title.
        ScriptSource.Once(Line, "label.textContent = says[name];", "a name is not written as text");
        ScriptSource.Once(Line, "chip.title = name;", "a name cut short is nowhere given whole");
    }

    [Fact]
    public void A_name_is_taken_out_by_a_button_that_says_whose_it_is_and_unticks_its_box()
    {
        ScriptSource.Once(Line, "x.type = \"button\";", "taking a name out would send the form");
        ScriptSource.Once(Line, "x.setAttribute(\"aria-label\", \"Remove \" + name);", "the x does not say whose it is");
        ScriptSource.Once(
            Line,
            "if (b.name === \"Targets\" && b.value === name && b.checked) { b.checked = false; b.dispatchEvent(new Event(\"change\", { bubbles: true })); }",
            "taking a name off the line leaves its box ticked, so the words still go to it");
    }

    [Fact]
    public void Names_past_two_rows_are_counted_on_the_line_the_button_and_Send()
    {
        var fit = ScriptSource.Body(Line, "fit");

        // Measured and not a number of names, because a name's width and the window's differ.
        ScriptSource.Once(fit, "if (!shown || !width || rowOf(choose) <= 2) { return; }", "names that fit in two rows are left out");
        ScriptSource.Once(fit, "} while (shown > 1 && rowOf(choose) > 2);", "the names take more than two rows");
        ScriptSource.Once(fit, "more.textContent = \"+\" + (drawn.length - shown) + \" more\";", "how many are left out is not said");
        ScriptSource.Once(fit, "label.textContent = \"To \" + drawn.length + \" agents\";", "how many it goes to is not said on the line");
        ScriptSource.Once(fit, "send.textContent = \" to \" + drawn.length;", "how many it goes to is not said on Send");

        // Read by its value: every box carries the attribute, empty for an agent, and read by its presence it said "To 0 agents".
        // The person's own box can be ticked, and the send leaves it out, so 24 ticked with it are 23 messages. It has no chip, or
        // the names and "+N more" would be one more than the count.
        ScriptSource.Once(Line, "sentTo().forEach(function (name) { var chip = document.createElement(\"span\");", "the person has a name on the line that nothing is sent to");
        Assert.Equal(
            "var own = boxes().filter(function (b) { return b.getAttribute(\"data-you\") === \"you\"; }).map(function (b) { return b.value; }); " +
            "return order.filter(function (name) { return own.indexOf(name) < 0; });",
            ScriptSource.Body(Line, "sentTo"));
        ScriptSource.Once(Line, "say(sentTo().map(function (name) { return says[name]; }));", "the person is told their message goes to themselves");

        // Each time it is drawn it starts from all of them, or a line that has room again would go on leaving some out.
        ScriptSource.Once(fit, "drawn.forEach(function (chip) { chip.hidden = false; });", "a name left out stays out");
        ScriptSource.Once(fit, "if (send) { send.textContent = \"\"; }", "Send goes on saying a number that is no longer true");
        ScriptSource.Once(
            Line,
            "new ResizeObserver(function () { if (line.clientWidth !== width) { fit(); } }).observe(line);",
            "a window made narrower keeps names on more than two rows");
        Assert.Matches("""<button type="submit"><partial name="_SendMark" /> <span>Send<span id="send-to"></span></span></button>""", Detail);
    }

    [Fact]
    public void While_a_reply_is_written_the_line_names_only_the_agent_it_goes_to()
    {
        // The names give way, because the send reads ReplyTo first and reaches nobody else. The ticks stay for afterwards.
        ScriptSource.Once(Line, "line.hidden = replying();", "the names stay beside a reply that does not reach them");
        ScriptSource.Once(ScriptSource.Body(Line, "replying"), "return !!(reply && reply.value);", "a reply is not what the send reads");

        var main = ScriptSource.Code(Detail, "document.getElementById(\"reply-cancel\")");

        ScriptSource.Once(
            main,
            "said.textContent = \"Reply to \" + button.getAttribute(\"data-name\") + \", #\" + field.value; said.title = button.getAttribute(\"data-agent\"); bar.hidden = false; window.parleyTree.refresh();",
            "the reply is not named, or the names are not put away");
        ScriptSource.Once(
            main,
            "function clear() { field.value = \"\"; bar.hidden = true; outcome.value = \"\"; outcome.hidden = true; window.parleyTree.refresh(); }",
            "calling a reply off does not bring back who was chosen");
        ScriptSource.Once(
            main,
            "window.parleyReplySteps = function () { var button = field.value && document.querySelector('button.reply-to[data-exchange=\"' + CSS.escape(field.value) + '\"]'); "
            + "steps.textContent = (button && button.getAttribute(\"data-steps-\" + outcome.options[outcome.selectedIndex].getAttribute(\"data-steps\"))) || \"\"; "
            + "steps.hidden = !steps.textContent; }; window.parleyReplySteps(); outcome.addEventListener(\"change\", window.parleyReplySteps); "
            + "document.addEventListener(\"parley:followed\", window.parleyReplySteps);",
            "the reply box does not say what the choice selected does to the steps after it");
        ScriptSource.Once(main, "outcome.value = \"\"; window.parleyReplySteps();", "a reply chosen says nothing of its steps");
        ScriptSource.Once(main, "outcome.value = snap.outcome; window.parleyReplySteps();", "an unsent reply put back says nothing of its steps");
        ScriptSource.Once(main, "outcome.hidden = !snap.outcomeShown; window.parleyTree.refresh();", "an unsent reply put back leaves the names in view");
    }

    [Fact]
    public async Task A_reply_that_was_refused_still_says_which_agent_it_goes_to()
    {
        // The page that answers the post is drawn by the server, and the script names a reply only when it is chosen.
        const string Person = "human-user@" + RoadmapConsole.Project;

        using var console = new RoadmapConsole();
        console.Broker.Seats = true;
        console.Broker.Registry.Add(Row(Person, Parley.Core.PersonSeat.Adapter));
        console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = "shared", HasOpenExchange = true });
        console.Broker.ExportMessages.Add(new Wire.Message
        {
            Id = 3,
            ExchangeId = 3,
            Type = Wire.MessageType.Request,
            From = "orders@test",
            To = Person,
            ResponderModel = "test",
            PayloadJson = """{"ask":"Which invoice schema?"}""",
            ConversationId = "shared",
            CreatedUtc = "2026-12-25T10:00:00Z",
        });
        console.Broker.ExportExchanges.Add(new Wire.ExchangeSnapshot
        {
            ExchangeId = 3,
            State = Wire.ExchangeState.Open,
            OpenedUtc = "2026-12-25T10:00:00Z",
            Requester = "orders@test",
        });
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = "orders@test", WaitedOn = Person, ExchangeId = 3 });

        using var client = console.CreateClient();
        var address = new Uri($"/Conversations/Detail?project={RoadmapConsole.Project}&id=shared", UriKind.Relative);
        var page = await client.GetStringAsync(address, TestContext.Current.CancellationToken);
        var token = Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)", RegexOptions.None, TimeSpan.FromSeconds(2)).Groups[1].Value;

        Assert.Matches("""<div class="composer-replying" id="replying" role="status" hidden="hidden">""", page);

        // The person's own box is marked, and only that one, so the counts can leave it out.
        Assert.Contains($"value=\"{Person}\"", Assert.Single(Regex.Matches(page, "<input[^>]*data-you=\"you\"[^>]*>", RegexOptions.None, TimeSpan.FromSeconds(2))).Value, StringComparison.Ordinal);

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Says"] = string.Empty,
            ["ReplyTo"] = "3",
        });
        using var response = await client.PostAsync(address, form, TestContext.Current.CancellationToken);
        var after = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Contains("Nothing was written, so nothing was sent.", after, StringComparison.Ordinal);
        Assert.Contains("<span id=\"replying-text\" title=\"orders@test\">Reply to orders, #3</span>", after, StringComparison.Ordinal);
        Assert.Matches("""<div class="composer-replying" id="replying" role="status">""", after);
    }

    [Fact]
    public void Names_wrap_beside_the_label_and_a_long_one_is_cut()
    {
        Assert.Matches(@"\.to-chips \{[^}]*min-width: 0;[^}]*flex-wrap: wrap;", Css);
        Assert.Matches(@"\.to-chip \{[^}]*max-width: 100%;[^}]*min-width: 0;", Css);
        Assert.Matches(@"\.to-chip \.to-name \{[^}]*overflow: hidden;[^}]*text-overflow: ellipsis;[^}]*white-space: nowrap;", Css);
        Assert.Contains(".to-chip[hidden] { display: none; }", Css, StringComparison.Ordinal);
        Assert.Contains(".composer-to[hidden] { display: none; }", Css, StringComparison.Ordinal);
    }

    [Fact]
    public void A_box_that_grows_does_not_cover_the_newest_message_for_a_reader_at_the_end()
    {
        // A second row of names pushed the newest message's buttons behind the box.
        ScriptSource.Once(
            ScriptSource.Body(ScriptSource.Code(Detail, "parley:compose"), "measure"),
            "if (grew > 0 && document.documentElement.scrollHeight - window.scrollY - window.innerHeight <= grew + 24) { window.scrollTo({ top: document.documentElement.scrollHeight, left: 0, behavior: \"instant\" }); }",
            "the box grows over the message a reader at the end is reading");
    }

    [Fact]
    public void Who_is_chosen_is_said_aloud_once_for_each_change()
    {
        ScriptSource.Once(
            Line,
            "if (spoken !== null && spoken !== words) { document.getElementById(\"to-said\").textContent = words; } spoken = words;",
            "a redraw is read aloud, or a change is not");
        Assert.Contains("<span id=\"to-said\" class=\"visually-hidden\" role=\"status\"></span>", Detail, StringComparison.Ordinal);
    }
}
