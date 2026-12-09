using System.Text.RegularExpressions;
using Xunit;
using Wire = Parley.Transport;

namespace Parley.Web.Tests;

/// <summary>
/// That every page draws a message through one partial and takes a person's words in one box with one set of keys.
/// </summary>
/// <remarks>
/// <b>The owner's request, 2026-11-06.</b> The Inbox drew a message's Markdown as plain text while its conversation
/// rendered it, and Enter sent on the conversation page and made a line on the Inbox. Each page had its own copy. These
/// hold the copies to one: <c>_MessageBody</c> for what a message says, <c>_Composer</c> for the box, and one key handler
/// in the frame.
/// </remarks>
[Integration]
public sealed class OneMessageViewAndOneComposerTests
{
    private const string Orders = "orders@test";
    private const string Person = "human-user@" + RoadmapConsole.Project;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IEnumerable<(string Name, string Text)> Pages() =>
        Directory.GetFiles(RepositoryPath("src/Parley.Web/Pages"), "*.cshtml", SearchOption.AllDirectories)
            .Select(path => (Path.GetFileName(path), File.ReadAllText(path)));

    /// <summary>The frame's composer key handler script, as code.</summary>
    /// <returns>The script with its comments taken out and its whitespace folded.</returns>
    private static string ComposerKeys() =>
        ScriptSource.Code(Pages().Single(page => page.Name == "_Layout.cshtml").Text, "hasAttribute(\"data-composer\")");

    [Fact]
    public void Only_the_message_partial_renders_what_a_message_says()
    {
        var drawing = Pages()
            .Where(page => page.Text.Contains("MarkdownText.Render", StringComparison.Ordinal)
                           || page.Text.Contains("class=\"said\"", StringComparison.Ordinal)
                           || page.Text.Contains("class=\"points\"", StringComparison.Ordinal))
            .Select(page => page.Name)
            .ToList();

        Assert.Equal(["_MessageBody.cshtml"], drawing);
    }

    [Fact]
    public void A_messages_payload_reaches_markup_only_through_the_message_partial()
    {
        // The check above asks only that each page contains the partial somewhere, so a page that
        // uses it once and draws another message itself passed. This follows the payload: every
        // place markup reads a message's PayloadJson must hand it, through Payload.Read, to
        // _MessageBody, inline or by a variable the same file passes as the partial's model. The one
        // exception is the first words of a message as a link's text (DetailModel.Start), by name.
        var inline = new Regex("""<partial name="_MessageBody" model="@[A-Za-z.]*Payload\.Read\([A-Za-z.]+\.PayloadJson\)" />""",
            RegexOptions.None, TimeSpan.FromSeconds(1));
        var assigned = new Regex("""var (?<name>\w+) = Payload\.Read\([A-Za-z.]+\.PayloadJson\);""",
            RegexOptions.None, TimeSpan.FromSeconds(1));

        var loose = new List<string>();

        foreach (var (name, text) in Pages().Where(page => page.Name != "_MessageBody.cshtml"))
        {
            foreach (var line in text.Split('\n').Where(line => line.Contains("PayloadJson", StringComparison.Ordinal)))
            {
                if (inline.IsMatch(line)
                    || line.Contains("DetailModel.Start(Parley.Core.PayloadShape.Spoken(", StringComparison.Ordinal))
                {
                    continue;
                }

                if (assigned.Match(line) is { Success: true } match
                    && (text.Contains($"<partial name=\"_MessageBody\" model=\"{match.Groups["name"].Value}\"", StringComparison.Ordinal)
                        || text.Contains($"<partial name=\"_MessageBody\" model=\"@{match.Groups["name"].Value}\"", StringComparison.Ordinal)))
                {
                    continue;
                }

                loose.Add($"{name}: {line.Trim()}");
            }
        }

        Assert.True(loose.Count == 0, "A message drawn outside _MessageBody: " + string.Join(" | ", loose));
    }

    [Fact]
    public void Every_page_that_shows_a_message_uses_the_message_partial()
    {
        foreach (var name in new[] { "_Conversation.cshtml", "Inbox.cshtml", "_InboxRows.cshtml", "Panel.cshtml" })
        {
            var text = Pages().Single(page => page.Name == name).Text;

            Assert.Contains("<partial name=\"_MessageBody\"", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Every_box_a_person_types_in_is_the_composer()
    {
        // The owner, 2026-11-06: "Anywhere where you enter in text should have the same behavior". A page with a textarea of
        // its own has keys of its own. A box that only shows text (readonly) takes no typing and is the one exception.
        var own = Pages()
            .Where(page => page.Name != "_Composer.cshtml")
            .SelectMany(page => Regex.Matches(page.Text, "<textarea[^>]*>").Select(match => (page.Name, Tag: match.Value)))
            .Where(found => !found.Tag.Contains(" readonly", StringComparison.Ordinal))
            .Select(found => $"{found.Name}: {found.Tag}")
            .ToList();

        Assert.Empty(own);
        Assert.Contains("data-composer", Pages().Single(page => page.Name == "_Composer.cshtml").Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_the_composer_draws_an_attachment_area_and_only_the_frame_takes_a_paste_or_a_drop()
    {
        // The owner, 2026-11-13: a screenshot pasted on the conversation page was attached, and in the Inbox nothing
        // happened, because the conversation page carried its own copy. Attaching is the composer's (SPEC.md §5.6).
        var drawing = Pages()
            .Where(page => page.Text.Contains("class=\"attachments\"", StringComparison.Ordinal)
                           || page.Text.Contains("name=\"Attachments\"", StringComparison.Ordinal))
            .Select(page => page.Name)
            .ToList();

        Assert.Equal(["_Composer.cshtml"], drawing);

        var taking = Pages()
            .Where(page => Regex.IsMatch(page.Text, "addEventListener\\(\"(paste|drop)\"", RegexOptions.None, TimeSpan.FromSeconds(1)))
            .Select(page => page.Name)
            .ToList();

        Assert.Equal(["_Layout.cshtml"], taking);
    }

    [Fact]
    public void Every_page_that_sends_a_message_from_the_seat_takes_files_in_its_composer()
    {
        // Drawn by what the page does, not by a list of pages (SPEC.md §5.6): a page model that sends a Request, a reply or
        // a Result in the person's voice is a message box, and a new one is held to this without being named here.
        var sends = new Regex(@"\.(RequestAsync|RequestOpeningAsync|ClarifyAsync|ResultAsync)\(", RegexOptions.None, TimeSpan.FromSeconds(1));
        var models = Directory.GetFiles(RepositoryPath("src/Parley.Web/Pages"), "*.cshtml.cs", SearchOption.AllDirectories)
            .Where(path => sends.IsMatch(File.ReadAllText(path)))
            .ToList();

        Assert.NotEmpty(models);

        foreach (var model in models)
        {
            var page = model[..^".cs".Length];
            var markup = File.ReadAllText(page)
                         + string.Concat(Directory.GetFiles(Path.GetDirectoryName(page)!, "_*.cshtml").Select(File.ReadAllText));

            Assert.True(
                File.ReadAllText(model).Contains("IList<IFormFile> Attachments", StringComparison.Ordinal),
                $"{Path.GetFileName(model)} sends a message and takes no files");
            Assert.True(
                markup.Contains("Attach: true", StringComparison.Ordinal),
                $"{Path.GetFileName(page)} sends a message and its composer takes no files");
            Assert.True(
                markup.Contains("enctype=\"multipart/form-data\"", StringComparison.Ordinal),
                $"{Path.GetFileName(page)} sends a message and its form cannot carry files");
        }
    }

    [Fact]
    public void Only_the_frame_sends_on_enter()
    {
        var sending = Pages()
            .Where(page => page.Text.Contains("requestSubmit", StringComparison.Ordinal))
            .Select(page => page.Name)
            .ToList();

        Assert.Equal(["_Layout.cshtml"], sending);

        // Read as code, comments out, so a line commented out behind a weaker one no longer counts as there.
        var handler = ComposerKeys();

        // Ctrl+Enter makes a line, as in the terminal; it no longer sends.
        Assert.Contains("if (e.ctrlKey) { lineBreak(", handler, StringComparison.Ordinal);
        Assert.Contains("form.requestSubmit()", handler, StringComparison.Ordinal);
    }

    [Fact]
    public void Enter_is_left_alone_with_shift_while_composing_and_when_taken_first()
    {
        // Without e.shiftKey Shift+Enter sends instead of making a line break; without e.isComposing the Enter that
        // confirms an input method's text sends the half-written message, and Safari reports that Enter with isComposing
        // false and keyCode 229 (review, quality lens 0.62.9). No test runs the frame's script, so the
        // handler's early return is read from source and each key it must leave alone is named (review, lens 3 round 33).
        // Read as code, comments out, so a guard commented out behind a weaker line no longer counts as there.
        // Feature 051 gives the handler two paths, one for each choice on Settings, and each has its own guard: the
        // newline path sends on Shift+Enter, so only it leaves e.shiftKey out, and the guards must stay before any key is
        // taken.
        var frame = ComposerKeys();
        var start = frame.IndexOf("hasAttribute(\"data-composer\")", StringComparison.Ordinal);

        Assert.True(start >= 0, "the composer's key handler was not found");

        var newline = frame.IndexOf("getAttribute(\"data-enter\") === \"newline\"", start, StringComparison.Ordinal);

        Assert.True(newline > start, "the handler no longer asks which choice the person made");

        // Each guard comes before the key it guards is taken: newline's guard, its preventDefault, then the send path's.
        var firstTaken = frame.IndexOf("e.preventDefault();", newline, StringComparison.Ordinal);
        var lastTaken = frame.IndexOf("e.preventDefault();", firstTaken + 1, StringComparison.Ordinal);

        Assert.True(firstTaken > newline && lastTaken > firstTaken, "the handler no longer takes the key once on each path");

        var guards = Regex.Matches(frame[newline..lastTaken], """if \((?<condition>e\.key !== "Enter"[^)]*)\) \{ return; \}""");

        Assert.Equal(2, guards.Count);
        Assert.True(newline + guards[0].Index < firstTaken && newline + guards[1].Index > firstTaken, "a guard moved past the key it guards");

        var common = new[] { "e.key !== \"Enter\"", "e.isComposing", "e.keyCode === 229", "e.altKey", "e.metaKey", "e.defaultPrevented" };

        Assert.Equal(new HashSet<string>(common, StringComparer.Ordinal), LeftAlone(guards[0]));
        Assert.Contains("if (!e.shiftKey && !e.ctrlKey) { return; }", frame[newline..firstTaken], StringComparison.Ordinal);
        Assert.Equal(new HashSet<string>([.. common, "e.shiftKey"], StringComparer.Ordinal), LeftAlone(guards[1]));

        static HashSet<string> LeftAlone(Match guard) =>
            guard.Groups["condition"].Value
                .Split("||", StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.Ordinal);
    }

    [Fact]
    public async Task The_inbox_renders_a_messages_markdown_and_its_boxes_are_composers()
    {
        using var console = new RoadmapConsole();

        console.Broker.Seats = true;
        console.Broker.Registry.Add(new Wire.RegistryRow
        {
            Name = Person,
            Adapter = "parley-console",
            Tier = Wire.AgentTier.Full,
            Status = Wire.AgentStatus.Active,
        });
        console.Broker.Conversations.Add(new Wire.ConversationSummary { ConversationId = "shared", HasOpenExchange = true });
        console.Broker.ExportMessages.Add(new Wire.Message
        {
            Id = 1,
            ExchangeId = 1,
            Type = Wire.MessageType.Request,
            From = Orders,
            To = Person,
            ResponderModel = "test",
            PayloadJson = """{"ask":"Use the **new** schema?\n\n- yes\n- no"}""",
            ConversationId = "shared",
            CreatedUtc = "2026-11-06T10:00:00Z",
        });
        console.Broker.ExportExchanges.Add(new Wire.ExchangeSnapshot
        {
            ExchangeId = 1,
            State = Wire.ExchangeState.Open,
            OpenedUtc = "2026-11-06T10:00:00Z",
        });
        console.Broker.Edges.Add(new Wire.WaitingEdge { Waiter = Orders, WaitedOn = Person, ExchangeId = 1 });

        using var client = console.CreateClient();
        var page = await client.GetStringAsync(new Uri("/Inbox", UriKind.Relative), Ct);

        // In the opened message; the row's one-line preview is an excerpt of the words and stays plain.
        var body = page[page.IndexOf("<div class=\"said\">", StringComparison.Ordinal)..];
        body = body[..body.IndexOf("</div>", StringComparison.Ordinal)];

        Assert.Contains("<strong>new</strong>", body, StringComparison.Ordinal);
        Assert.Contains("<li>yes</li>", body, StringComparison.Ordinal);
        Assert.DoesNotContain("**new**", body, StringComparison.Ordinal);
        // One box a row (owner, exchange #133): Ask back and Answer and close send the same words.
        Assert.Single(Regex.Matches(page, "<textarea data-composer ", RegexOptions.None, TimeSpan.FromSeconds(2)));
        Assert.Matches("""<textarea data-composer id="r-1" name="Texts" """, page);

        // It keeps its draft under its own exchange, in its own project: an exchange's number is one store's.
        Assert.Contains($"data-draft=\"{RoadmapConsole.Project}/reply/1\"", page, StringComparison.Ordinal);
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
